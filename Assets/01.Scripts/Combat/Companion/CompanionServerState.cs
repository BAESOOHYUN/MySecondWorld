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
    public class CompanionServerState : NetworkBehaviour, ICompanionServerState, IHealthView, IHealable, IRevivable
    {
        #region 필드·프로퍼티·이벤트

        public static CompanionServerState LocalCompanion { get; private set; }
        public static event Action<CompanionServerState> LocalCompanionReady;
        public static event Action LocalCompanionLost;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            LocalCompanion = null;
            LocalCompanionReady = null;
            LocalCompanionLost = null;
        }

        [Header("VFX")]
        [SerializeField] private CombatVfxDefaultsSO _vfxDefaults;

        [SyncVar(hook = nameof(OnHPChanged))]
        private float _currentHP;

        [SyncVar(hook = nameof(OnHPChanged))]
        private float _maxHP = 1f;

        [SyncVar(hook = nameof(OnAliveChanged))]
        private bool _isAlive = true;

        // 소환/소환해제 — 생사와 별개다. 죽은 채로 소환해제하면 다음에 다시 불러도 죽은 채로 나온다.
        [SyncVar(hook = nameof(OnPresentChanged))]
        private bool _isPresent = true;

        [SyncVar(hook = nameof(OnOwnerChanged))]
        private uint _ownerNetId;

        [SyncVar(hook = nameof(OnCombatChanged))]
        private bool _isInCombat;   // 서버가 적고 클라가 읽는다

        [Server]
        public void SetInCombat(bool value) => _isInCombat = value;


        private CharacterCustomizerBase _customizer; // 컴패니언 외형 담당 컴포넌트를 기억
        private Health _health;

        public Transform Anchor => transform;
        public float CurrentHP => _currentHP;
        public float MaxHP => _maxHP;
        public bool IsAlive => _isAlive;

        // 쓰러져 있어서 부활시킬 수 있는 상태인가? (사망 모션 중 포함)
        // _health.IsDead	Health의 HP가 0. 주로 서버에서 맞는 값
        // !_isAlive 사망이 확정되고 동기화된 상태. 클라에서도 읽힘
        public bool IsDown => _health.IsDead || !_isAlive;
        public bool IsInCombat => _isInCombat;
        public bool IsPresent => _isPresent;

        // 내 컴패니언인가
        private bool IsMine => _ownerNetId != 0 && NetworkClient.localPlayer != null
            && _ownerNetId == NetworkClient.localPlayer.netId;

        public event Action HPChanged;
        public event Action<bool> AliveChanged;
        public event Action<bool> CombatChanged;
        public event Action<bool> OnPresenceChanged; // 소환/소환해제 상태가 바뀔 때마다 알림 (AI 쪽 NPCBrain 등이 구독)

        #endregion

        #region 생명주기

        public override void OnStartServer()
        {
            _health = GetComponent<Health>();
            _maxHP = _health.MaxHP;
            _currentHP = _health.CurrentHP;

            _health.OnDamaged += HandleDamaged;
        }

        public override void OnStopServer()
        {
            if (_health != null)
                _health.OnDamaged -= HandleDamaged;
        }

        public override void OnStartClient()
        {
            // 목적지 씬 활성화 이벤트 구독
            ClientSceneSyncService.OnDestinationSceneActivated += HandleDestinationSceneActivated;
            ClientSceneSyncService.OnAdditiveSceneUnloading += HandleAdditiveSceneUnloading;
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
            ClientSceneSyncService.OnDestinationSceneActivated -= HandleDestinationSceneActivated;
            ClientSceneSyncService.OnAdditiveSceneUnloading -= HandleAdditiveSceneUnloading;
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

        [Server]
        private void HandleDamaged(float newCurrentHP)
        {
            _currentHP = newCurrentHP;// Health(서버)의 새 HP를 SyncVar에 넣는다 → 클라에 동기화, HP바 갱신
            if (_health.IsDead) return;
            RpcPlayHitVfx();
        }

        // 맞을 때마다 이펙트를 보여준다. 피격 모션은 CompanionAI.HandleDamaged가 NetworkAnimator로 재생
        [ClientRpc]
        private void RpcPlayHitVfx()
        {
            if (_vfxDefaults != null && _vfxDefaults.HitVfxPrefab != null)
                CombatVfxSpawner.Spawn(_vfxDefaults.HitVfxPrefab, transform.position, Quaternion.identity);
        }

        // 재소환 때 세션에 적어 둔 HP를 되돌려 넣는다
        [Server]
        public void RestoreHP(float hp)
        {
            _health.SetCurrentHP(hp);
            _currentHP = _health.CurrentHP;
        }

        // 포션 회복. 회복했으면 true, 못 했으면 false(false면 포션을 소모하지 않는다)
        [Server]
        public bool TryHeal(float amount)
        {
            // 죽음 검사가 두 개인 이유:
            // _health.IsDead : HP가 0 (사망 애니메이션 중이라 _isAlive가 아직 true인 구간 포함)
            // !_isAlive      : 죽음 상태 확인. 지금은 IsDead와 겹치지만 안전하게 같이 본다
            if (_health.IsDead || !_isAlive) return false;
            if (_currentHP >= _health.MaxHP) return false;      // 이미 가득 참
            _health.SetCurrentHP(_health.CurrentHP + amount);   // 최대치 넘는 값은 Health가 잘라 준다
            _currentHP = _health.CurrentHP;                     // SyncVar → 클라 HP바 갱신
            return true;
        }

        #endregion

        #region 생사: 사망

        // 디버그 키 전용 즉사 — Health 데미지 → 사망 애니메이션까지 다 거치는 "진짜 죽음"
        [Server]
        public void DebugKill() => GetComponent<Health>().TakeDamage(99999f);

        // 사망 확정: HP를 0으로 맞추고 죽음 상태로 바꾼다. 부르는 곳은 두 군데
        // ① 전투 사망(CompanionAI.PlayDeathSequence): 사망 애니메이션 이벤트나 DeathDuration 중 먼저 오는 때. HP는 이미 0
        // ② 소환(ServerSessionService.RecruitCompanion): 마지막 기록이 죽음일 때만 (재접속 후 첫 소환 포함).
        //    사망 모션·이펙트 없이 바로 처리한다. 새로 만든 컴패니언은 풀피라서 HP를 0으로 맞춰야 한다
        [Server]
        public void MarkDead()
        {
            _health.SetCurrentHP(0f);
            _currentHP = 0f;
            SetAlive(false);
        }

        // 서버에서 생사를 바꾸는 통로. 전용 서버는 SyncVar 훅이 안 불려서 직접 부른다
        [Server]
        private void SetAlive(bool alive)
        {
            if (_isAlive == alive) return;
            _isAlive = alive; // 바뀐 값은 클라에 전송되고, 클라에서는 훅(OnAliveChanged)이 불린다

            // 서버 쪽 처리(AliveChanged 알림, AI·히트박스 켜고 끄기)를 실행한다.
            // 전용 서버: 위 대입으로는 훅이 안 불리므로 직접 호출
            // 호스트   : 위 대입에서 이미 불렸으므로 건너뜀 (또 부르면 두 번 실행)
            if (!NetworkServer.activeHost)
                OnAliveChanged(!alive, alive);
        }

        // CompanionAI(NetworkBehaviour 아님)가 PlayDeathSequence()에서 대신 호출하는 진입점.
        // MarkDead()와 절대 합치지 말 것 — MarkDead()는 재접속 시 "죽은 채 무음 재소환" 경로에서도
        // 재사용되므로, 거기에 VFX를 넣으면 재접속마다 사망 이펙트가 오발동한다.
        [Server]
        public void PlayDeathVfx(Vector3 position) => RpcPlayDeathVfx(position);

        [ClientRpc]
        private void RpcPlayDeathVfx(Vector3 position)
        {
            if (_vfxDefaults == null || _vfxDefaults.DeathVfxPrefab == null) return;
            CombatVfxSpawner.Spawn(_vfxDefaults.DeathVfxPrefab, position, Quaternion.identity);
        }

        #endregion

        #region 생사: 부활

        // 부활 아이템(ReviveEffectSO)이 부른다. 죽어 있을 때만 주인 곁에서 부활
        [Server]
        public bool TryRevive()
        {
            if (_isAlive) return false; // 컴패니언이 죽었나 체크
            if (!NetworkServer.spawned.TryGetValue(_ownerNetId, out var owner)) return false;

            Revive(owner.transform.position);
            return true;
        }

        // position 근처(주인이 있으면 주인 옆)로 옮긴 뒤 생사·HP·AI·애니메이션을 되돌린다
        // 부르는 곳: TryRevive(부활 아이템), ServerZoneService(필드 복귀)
        [Server]
        public void Revive(Vector3 position)
        {
            if (_isAlive) return;

            var ai = GetComponent<CompanionAI>();
            ai.Warp(position);
            ai.ResetForRevive();

            // 위치를 옮겼으니 클라에도 보간 없이 순간이동시킨다 (안 하면 죽은 자세로 끌려온다)
            if (TryGetComponent(out NetworkTransformBase netTransform))
                netTransform.ServerTeleport(transform.position, transform.rotation);

            _health.ReviveFull();           // 서버 Health 내부 HP도 복구
            _currentHP = _health.CurrentHP; // SyncVar는 그 결과를 그대로 반영
            SetAlive(true);

            ResetDeathAnimation(); // 서버 Animator
            RpcOnRevive();         // 클라 Animator
        }

        [ClientRpc]
        private void RpcOnRevive() => ResetDeathAnimation();

        #endregion

        #region 생사: 애니메이션 자세

        // 쓰러진 마지막 자세를 보여준다.
        // 재소환은 MarkDead()로 애니메이션 없이 죽이기 때문에, 이게 없으면 죽은 채로 서 있다
        private void ShowDeadPose()
        {
            if (!TryGetComponent(out Animator anim)) return;

            // 전투 중 사망이라 이미 쓰러지는 중이면 건드리지 않는다
            if (anim.GetCurrentAnimatorStateInfo(0).IsName("Death")
                || anim.GetNextAnimatorStateInfo(0).IsName("Death")) return;

            anim.ResetTrigger("DeathTrigger");
            anim.ResetTrigger("HitTrigger");
            anim.Play("Death", 0, 1f); // 1f = 마지막 프레임
        }

        // Death 상태는 나가는 전환이 없어서 직접 되돌린다
        private void ResetDeathAnimation()
        {
            if (!TryGetComponent(out Animator anim)) return;
            anim.ResetTrigger("DeathTrigger");
            anim.ResetTrigger("HitTrigger");
            anim.Play("MoveBlendTree", 0, 0f);
        }

        #endregion

        #region SyncVar 훅

        private void OnHPChanged(float oldValue, float newValue) => HPChanged?.Invoke();

        // 생사만 담당. 죽으면 그 자리에 쓰러진 채 남아야 해서 렌더러·콜라이더는 건드리지 않는다.
        private void OnAliveChanged(bool oldValue, bool newValue)
        {
            AliveChanged?.Invoke(newValue);

            if (!newValue) ShowDeadPose(); // 클라에서도 실행돼야 해서 isServer 검사보다 위에 둔다

            if (!isServer) return;

            // AI 판단은 서버 전용
            var ai = GetComponent<CompanionAI>();
            var hitbox = GetComponent<CompanionHitbox>();
            bool activeState = newValue && _isPresent;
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
            bool activeState = newValue && _isAlive;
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

            if (_health == null) _health = GetComponent<Health>();
            _health.SetTargetable(present);
        }

        // 외형 파츠는 비동기로 늦게 붙고, 새 렌더러는 켜진 채로 생긴다
        // → 다 붙은 뒤 표시 상태와 죽은 자세를 다시 맞춘다
        private void HandleAppearanceApplied()
        {
            ApplyPresenceVisual(_isPresent);
            if (!_isAlive) ShowDeadPose();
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