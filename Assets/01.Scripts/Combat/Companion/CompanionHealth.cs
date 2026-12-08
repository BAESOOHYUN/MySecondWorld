using System;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;
using Mirror;
using MySecondWorld.Foundation;
using MySecondWorld.Network;
using MySecondWorld.Combat.Vfx;
using MySecondWorld.Customization;

namespace MySecondWorld.Combat.Companion
{
    [RequireComponent(typeof(NetworkIdentity))]
    [RequireComponent(typeof(NetworkMatch))]
    public class CompanionHealth : NetworkActorHealth, ICompanionServerState, IHealable, IRevivable
    {
        #region 필드·프로퍼티·이벤트

        public static CompanionHealth LocalCompanion { get; private set; }
        public static event Action<CompanionHealth> LocalCompanionReady;
        public static event Action LocalCompanionLost;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            LocalCompanion = null;
            LocalCompanionReady = null;
            LocalCompanionLost = null;
        }

        // 소환/소환해제 — 생사와 별개다. 죽은 채로 소환해제하면 다음에 다시 불러도 죽은 채로 나온다.
        [SyncVar(hook = nameof(OnPresentChanged))]
        private bool _isPresent = true;

        [SyncVar(hook = nameof(OnOwnerChanged))]
        private uint _ownerNetId;

        [SyncVar(hook = nameof(OnCombatChanged))]
        private bool _isInCombat;   // 서버가 적고 클라가 읽는다

        private CharacterCustomizerBase _customizer; // 컴패니언 외형 담당 컴포넌트를 기억
        public Transform Anchor => transform;

        // 현재 HP. ICompanionServerState가 공개로 요구해서, 부모의 IHealthView 값을 꺼내 준다
        public float CurrentHP => ((IHealthView)this).CurrentHP;

        // 쓰러져 있어서 부활시킬 수 있는 상태인가? (사망 모션 중 포함)
        // ServerHealth.IsDead : HP가 0. 서버에만 있다 (클라에선 null)
        // !IsAlive            : 사망이 확정되고 동기화된 상태. 클라에서도 읽힘
        public bool IsDown => (ServerHealth != null && ServerHealth.IsDead) || !IsAlive;
        public bool IsInCombat => _isInCombat;
        public bool IsPresent => _isPresent;

        // 내 컴패니언인가
        private bool IsMine => _ownerNetId != 0 && NetworkClient.localPlayer != null
            && _ownerNetId == NetworkClient.localPlayer.netId;

        public event Action<bool> CombatChanged;
        public event Action<bool> OnPresenceChanged; // 소환/소환해제 상태가 바뀔 때마다 알림 (AI 쪽 NPCBrain 등이 구독)

        #endregion

        #region 생명주기

        public override void OnStartClient()
        {
            // 목적지 씬 활성화 이벤트 구독
            SceneSyncEvents.OnDestinationSceneActivated += HandleDestinationSceneActivated;
            SceneSyncEvents.OnAdditiveSceneUnloading += HandleAdditiveSceneUnloading;
            WaitForLocalPlayerThenMark().Forget();

            if (TryGetComponent(out _customizer))
                _customizer.AppearanceApplied += HandleAppearanceApplied;

            // 첫 적용 — 늦게 접속한 클라는 SyncVar 훅이 안 불리므로 직접 한 번 맞춘다.
            // 주인 정보·외형 파츠는 이보다 늦게 올 수 있어 TryMarkLocal·HandleAppearanceApplied에서 다시 맞춘다.
            ApplyPresenceVisual(_isPresent);
        }

        public override void OnStopClient()
        {
            if (_customizer != null)
                _customizer.AppearanceApplied -= HandleAppearanceApplied;

            // 구독 해제
            SceneSyncEvents.OnDestinationSceneActivated -= HandleDestinationSceneActivated;
            SceneSyncEvents.OnAdditiveSceneUnloading -= HandleAdditiveSceneUnloading;
            if (LocalCompanion != this) return;
            LocalCompanion = null;
            LocalCompanionLost?.Invoke();
        }

        #endregion

        #region 서버: 초기화·이동

        [Server]
        public void Initialize(Transform ownerTransform)
        {
            if (ownerTransform != null && ownerTransform.TryGetComponent(out NetworkIdentity owner))
                _ownerNetId = owner.netId;

            GetComponent<CompanionAI>().Initialize(ownerTransform);
        }

        [Server]
        public void ResetCombatState()
        {
            if (TryGetComponent(out CompanionAI ai))
                ai.ResetToFollow();
        }

        [Server]
        public void SetInCombat(bool value) => _isInCombat = value;

        [Server]
        public void ToggleFollowPaused()
        {
            var ai = GetComponent<CompanionAI>();
            if (ai.IsFollowPaused) ai.ResumeFollow();
            else ai.PauseFollow();
        }

        // 포탈/낙하 구조 시 서버 AI 이동 + 네트워크 텔레포트 + 클라이언트 스냅 동기화
        [Server]
        public void Warp(Vector3 position)
        {
            // 1. 서버에서 자리 결정 (주인 옆 NavMesh 위)
            // CompanionAI.Warp 내부에서 GetSafeOffsetPosition 계산
            if (TryGetComponent(out CompanionAI ai))
                ai.Warp(position);

            // 2. 결정된 자리를 클라에 알림
            // Mirror NetworkTransform 텔레포트 (보간 버퍼 리셋)
            if (TryGetComponent(out NetworkTransformBase netTransform))
                netTransform.ServerTeleport(transform.position, transform.rotation);
        }

        #endregion

        #region 서버: HP·피격

        // [서버] 재소환 때 세션에 적어 둔 HP를 되돌려 넣는다
        [Server]
        public void RestoreHP(float hp) => RestoreHPCore(hp);

        // [서버] 포션 회복. 회복했으면 true, 못 했으면 false(false면 포션을 소모하지 않는다)
        [Server]
        public bool TryHeal(float amount) => TryHealCore(amount);
       
        #endregion

        #region 생사: 사망

        // 디버그 키 전용 즉사 — Health 데미지 → 사망 애니메이션까지 다 거치는 "진짜 죽음"
        [Server]
        public void DebugKill() => GetComponent<Health>().TakeDamage(99999f);

        // [서버] 사망 모션이 끝나면 죽음을 '확정'하고, 모든 화면에 사망 이펙트 (CompanionAI.PlayDeathSequence가 부름)
        // HP는 이미 0이다. 몬스터 OnServerDied와 같은 일을 '모션이 끝난 뒤'에 할 뿐이다
        [Server]
        public void ConfirmDeath()
        {
            SetAlive(false);
            PlayDeathVfxForAll();
        }

        // [서버] 마지막 기록이 '죽음'인 컴패니언을 '소환 직후 죽은 상태로' 되돌린다 (ServerSessionService.RecruitCompanion)
        // 사망 모션·이펙트 없이: HP 0 → 죽음 → 쓰러진 자세(트리거로 모든 화면에)
        [Server]
        public void RestoreDead()
        {
            RestoreHPCore(0f);
            SetAlive(false);
            Visual.ShowDeadPoseSynced();
        }

        #endregion

        #region 생사: 부활

        // 부활 아이템(ReviveEffectSO)이 부른다. 죽어 있을 때만 주인 곁에서 부활
        [Server]
        public bool TryRevive()
        {
            if (IsAlive) return false; // 컴패니언이 죽었나 체크
            if (!NetworkServer.spawned.TryGetValue(_ownerNetId, out var owner)) return false;

            Revive(owner.transform.position);
            return true;
        }

        // position 근처(주인이 있으면 주인 옆)로 옮긴 뒤 생사·HP·AI·애니메이션을 되돌린다
        // 부르는 곳: TryRevive(부활 아이템), ServerZoneService(필드 복귀)
        [Server]
        public void Revive(Vector3 position)
        {
            if (IsAlive) return;

            var ai = GetComponent<CompanionAI>();
            ai.Warp(position);
            ai.ResetForRevive();

            // 위치를 옮겼으니 클라에도 보간 없이 순간이동시킨다 (안 하면 죽은 자세로 끌려온다)
            if (TryGetComponent(out NetworkTransformBase netTransform))
                netTransform.ServerTeleport(transform.position, transform.rotation);

            ReviveHealthFull();            // HP 가득 + 복사본 갱신 + 살아남 (부모)
            Visual.ResetToMoveBlendTree(); // 서버가 권한자라 NetworkAnimator가 모든 화면에 퍼뜨린다
        }

        #endregion

        #region SyncVar 훅

        // [서버] 생사가 바뀌면 AI·공격 판정을 켜고 끈다 (자세는 ConfirmDeath·RestoreDead·Revive가 각자 맞춘다)
        protected override void OnAliveStateChanged(bool isAlive)
        {
            if (!isServer) return;
            var ai = GetComponent<CompanionAI>();
            var hitbox = GetComponent<CompanionHitbox>();
            bool activeState = isAlive && IsPresent;
            if (ai != null) ai.enabled = activeState;
            if (hitbox != null) hitbox.enabled = activeState;
        }

        private void OnCombatChanged(bool oldValue, bool newValue) => CombatChanged?.Invoke(newValue);

        // 소환 상태가 바뀌면 표시·충돌을 맞추고, 서버에서는 AI·히트박스도 켜고 끈다.
        // 지금은 _isPresent를 false로 바꾸는 코드가 없어서 이 훅은 불리지 않는다.
        // 해제는 오브젝트를 Destroy하고, HP·생사는 서버 세션이 기억했다가 재소환 때 되돌린다.
        private void OnPresentChanged(bool oldValue, bool newValue)
        {
            ApplyPresenceVisual(newValue); // 서버/클라 상관없이 즉시 반영

            if (!isServer) return;

            // AI 판단은 서버 전용
            var ai = GetComponent<CompanionAI>();
            var hitbox = GetComponent<CompanionHitbox>();
            bool activeState = newValue && IsAlive;
            if (ai != null) ai.enabled = activeState;
            if (hitbox != null) hitbox.enabled = activeState;

            OnPresenceChanged?.Invoke(activeState);
        }

        private void OnOwnerChanged(uint oldValue, uint newValue) => TryMarkLocal();

        #endregion

        #region "내 컴패니언" 판정·표시

        private async UniTaskVoid WaitForLocalPlayerThenMark()
        {
            try
            {
                await UniTask.WaitUntil(() => NetworkClient.localPlayer != null,
                    cancellationToken: this.GetCancellationTokenOnDestroy());
                TryMarkLocal();
            }
            catch (OperationCanceledException)
            {
                // 대기 중 오브젝트가 파괴됨 — 정상 흐름
            }
        }

        // _ownerNetId는 Spawn 뒤에 서버가 넣어서 클라에 늦게 올 수 있다 → 알게 되는 시점마다 다시 맞춘다
        private void TryMarkLocal()
        {
            ApplyPresenceVisual(_isPresent);

            if (LocalCompanion == this || !IsMine) return;

            LocalCompanion = this;
            LocalCompanionReady?.Invoke(this);
        }

        // 렌더러·콜라이더·타겟 가능 여부를 지금 상태에 맞춘다
        // 부르는 곳: OnStartClient, OnPresentChanged, TryMarkLocal, HandleAppearanceApplied
        private void ApplyPresenceVisual(bool present)
        {
            // 클라: 소환됐고 내 것일 때만 보인다 / 서버: present를 그대로 따른다
            bool visibleHere = isClient ? present && IsMine : present;

            foreach (var childRenderer in GetComponentsInChildren<Renderer>(true))
                childRenderer.enabled = visibleHere;

            // 서버: 소환 중이면 충돌 판정에 필요 / 클라: 내 것만 몸 충돌·클릭에 필요
            foreach (var childCollider in GetComponentsInChildren<Collider>(true))
                childCollider.enabled = isServer ? present : visibleHere;

            // 타겟 가능 여부는 같은 오브젝트의 Health가 들고 있다 (서버·클라 모두)
            if (TryGetComponent(out Health health)) health.SetTargetable(present);
        }

        // 외형 파츠는 비동기로 늦게 붙고, 새 렌더러는 켜진 채로 생긴다
        // → 다 붙은 뒤 표시 상태와 죽은 자세를 다시 맞춘다
        private void HandleAppearanceApplied()
        {
            ApplyPresenceVisual(_isPresent);
            if (!IsAlive) Visual.ShowDeadPoseLocal();
        }

        #endregion

        #region 클라: 씬 이동

        // 목적지 씬이 활성화되면 컴패니언 스스로 새 씬으로 이사
        private void HandleDestinationSceneActivated(Scene newScene)
        {
            if (this == null) return;

            if (LocalCompanion == this && gameObject.scene != newScene && newScene.IsValid() && newScene.isLoaded)
            {
                if (transform.parent != null)
                    transform.SetParent(null);
                SceneManager.MoveGameObjectToScene(gameObject, newScene);
                Debug.Log($"[Companion] 로컬 컴패니언이 {newScene.name}으로 안전하게 이사 완료");
            }
        }

        // 언로드 직전 긴급 대피 — HandleDestinationSceneActivated로 새 씬 이동이 안 끝난 채
        // 이전 씬이 언로드되면 컴패니언 GameObject가 통째로 파괴되는 것을 막는 마지막 방어선
        private void HandleAdditiveSceneUnloading(Scene unloadingScene)
        {
            if (this == null) return;
            if (LocalCompanion != this) return;
            if (gameObject.scene != unloadingScene) return;

            var permanentScene = SceneManager.GetSceneAt(0);
            if (!permanentScene.IsValid() || !permanentScene.isLoaded || permanentScene == unloadingScene)
            {
                Debug.LogError($"[Companion] '{unloadingScene.name}' 언로드 직전 대피 실패 — 안전한 영구 씬을 찾지 못함(permanentScene={(permanentScene.IsValid() ? permanentScene.name : "invalid")})");
                return;
            }

            if (transform.parent != null)
                transform.SetParent(null);
            SceneManager.MoveGameObjectToScene(gameObject, permanentScene);
            Debug.LogWarning($"[Companion] '{unloadingScene.name}' 언로드 직전 로컬 컴패니언을 MainScene으로 긴급 대피 — 정상 경로였다면 이미 새 씬으로 옮겨져 있어야 함");
        }

        #endregion
    }
}