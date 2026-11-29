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
        private CharacterCustomizerBase _customizer; //컴패니언 외형 담당 컴포넌트를 기억

        private Health _health;

        public Transform Anchor => transform;
        public float CurrentHP => _currentHP;
        public float MaxHP => _maxHP;
        public bool IsAlive => _isAlive;
        public bool IsDown => _health.IsDead || !_isAlive; // 쓰러졌는가 (사망 모션 중 포함)
        public bool IsPresent => _isPresent;

        public event Action HPChanged;
        public event Action<bool> AliveChanged;
        public event Action<bool> OnPresenceChanged; // 소환/소환해제 상태가 바뀔 때마다 알림 (AI 쪽 NPCBrain 등이 구독)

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

        #region ICompanionServerState — 서버 전용 조작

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

        // 디버그 키 전용 즉사 — Health 데미지 → 사망 애니메이션까지 다 거치는 "진짜 죽음"
        [Server]
        public void DebugKill() => GetComponent<Health>().TakeDamage(99999f);

        // CompanionAI.PlayDeathSequence()가 사망 애니메이션 재생 완료 후 호출 — 실전투 사망.
        // 재접속 시 "죽은 채로 재소환"을 재현할 때도 재사용한다(애니메이션 없이 즉시).
        // 부르는 곳이 두 군데다
        // ① 전투 사망(CompanionAI.PlayDeathSequence): 애니메이션이 끝난 뒤 호출. HP는 이미 0
        // ② 재소환·재접속(ServerSessionService.RecruitCompanion): 
        //    애니메이션·이펙트 없이 바로 사망 처리한다. 새로 만들면 풀피라서, HP를 0으로 맞춘다
        [Server]
        public void MarkDead()
        {
            // 재소환 때 조용히 죽이는 경로는 HP가 남아 있으므로 0으로 맞춘다 (전투 사망은 이미 0)
            _health.SetCurrentHP(0f);
            _currentHP = 0f;
            SetAlive(false);
        }

        // 서버에서 생사를 바꾸는 통로. 전용 서버는 SyncVar 훅이 안 불려서 직접 부른다
        [Server]
        private void SetAlive(bool alive)
        {
            if (_isAlive == alive) return;
            _isAlive = alive;// 바뀐 값은 클라에 전송되고, 클라에서는 훅(OnAliveChanged)이 불린다

            // 서버 쪽 처리(AliveChanged 알림, AI·히트박스 켜고 끄기)를 실행한다.
            // 전용 서버: 위 대입으로는 훅이 안 불리므로 직접 호출
            // 호스트   : 위 대입에서 이미 불렸으므로 건너뜀 (또 부르면 두 번 실행)
            if (!NetworkServer.activeHost)
                OnAliveChanged(!alive, alive);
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
            // _health.IsDead : HP는 0인데 사망 애니메이션 중이라 _isAlive가 아직 true인 구간
            // !_isAlive      : 재접속 때 MarkDead()로 죽여서 Health의 HP는 남아 있는 경우
            if (_health.IsDead || !_isAlive) return false;
            if (_currentHP >= _health.MaxHP) return false;      // 이미 가득 참
            _health.SetCurrentHP(_health.CurrentHP + amount);   // 최대치 넘는 값은 Health가 잘라 준다
            _currentHP = _health.CurrentHP;                     // SyncVar → 클라 HP바 갱신
            return true;
        }

        // 부활 아이템(ReviveEffectSO)이 부른다. 죽어 있을 때만 주인 곁에서 부활
        [Server]
        public bool TryRevive()
        {
            if (_isAlive) return false; // 컴패니언이 죽었나 체크
            if (!NetworkServer.spawned.TryGetValue(_ownerNetId, out var owner)) return false;

            Revive(owner.transform.position);
            return true;
        }

        // 부활 — 생사를 되돌리고 HP를 가득 채운다
        [Server]
        public void Revive(Vector3 position)
        {
            if (_isAlive) return;

            var ai = GetComponent<CompanionAI>();
            ai.Warp(position);
            ai.ResetForRevive();

            _health.ReviveFull();          // 실제 Health 내부 HP도 복구
            _currentHP = _health.CurrentHP; // SyncVar는 그 결과를 그대로 반영
            SetAlive(true);

            ResetDeathAnimation(); // 서버 Animator
            RpcOnRevive();         // 클라 Animator
        }

        [ClientRpc]
        private void RpcOnRevive() => ResetDeathAnimation();


        // 포탈/낙하 구조 시 서버 AI 이동 + 네트워크 텔레포트 + 클라이언트 스냅 동기화
        [Server]
        public void Warp(Vector3 position)
        {
            // 1. 서버 AI 네비메시 워프 (CompanionAI.Warp 내부에서 GetSafeOffsetPosition 계산)
            if (TryGetComponent(out CompanionAI ai))
                ai.Warp(position);
            // 2. Mirror NetworkTransform 텔레포트 (보간 버퍼 리셋)
            if (TryGetComponent(out NetworkTransformBase netTransform))
                netTransform.ServerTeleport(position, transform.rotation);
            // 3. 클라이언트 위치 스냅 RPC
            RpcWarp(position);
        }

        [Server]
        public void ToggleFollowPaused()
        {
            var ai = GetComponent<CompanionAI>();
            if (ai.IsFollowPaused) ai.ResumeFollow();
            else ai.PauseFollow();
        }

        // 모든 관전 클라이언트에게 즉시 위치 강제 스냅
        [ClientRpc]
        private void RpcWarp(Vector3 position)
        {
            transform.position = position;
        }

        [Server]
        private void HandleDamaged(float newCurrentHP)
        {
            _currentHP = newCurrentHP;
            if (_health.IsDead) return;
            RpcPlayHitAnimation();
        }

        [ClientRpc]
        private void RpcPlayHitAnimation()
        {
            if (_vfxDefaults != null && _vfxDefaults.HitVfxPrefab != null)
                CombatVfxSpawner.Spawn(_vfxDefaults.HitVfxPrefab, transform.position, Quaternion.identity);

            if (TryGetComponent(out Animator anim))
            {
                // 컴패니언도 공격 중 슈퍼아머
                if (TryGetComponent(out ICombatant combatant) && combatant.IsAttacking) return;
                if (anim.GetCurrentAnimatorStateInfo(0).IsTag("Attack")) return;
                anim.SetTrigger(Animator.StringToHash("HitTrigger"));
            }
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

        // 생사만 담당 — 화면에서 감추는 건 OnPresentChanged 몫이다.
        // 죽으면 그 자리에 쓰러진 채 남아있어야 하므로 여기선 렌더러/콜라이더를 건드리지 않는다.
        private void OnAliveChanged(bool oldValue, bool newValue)
        {
            AliveChanged?.Invoke(newValue);

            if (!newValue) ShowDeadPose(); // 클라에서도 실행돼야 해서 isServer 검사보다 위에 둔다

            if (!isServer) return; // AI 판단은 서버 전용

            var ai = GetComponent<CompanionAI>();
            var hitbox = GetComponent<CompanionHitbox>();
            bool activeState = newValue && _isPresent;
            if (ai != null) ai.enabled = activeState;
            if (hitbox != null) hitbox.enabled = activeState;
        }

        // 내 컴패니언인가?? (아닐 경우 상대쪽은 내 컴패니언을 모르게 해야함)
        private bool IsMine => _ownerNetId != 0 && NetworkClient.localPlayer != null
                       && _ownerNetId == NetworkClient.localPlayer.netId;

        // 이 컴퓨터에서 컴패니언을 보이게 하고 만질 수 있게 할지를 지금 상태에 맞춰 켜고 끈다
        // 부르는 곳: OnStartClient(첫 적용), OnPresentChanged(값 변경), TryMarkLocal(주인 확정), HandleAppearanceApplied(파츠 로딩 끝)
        private void ApplyPresenceVisual(bool present)
        {
            // 클라에서는 '소환상태이면서 내 것' 일때에만 내 눈에 보임
            // 서버는 판정에 써야 하니까 present 값을 그대로 따라가게 한다.
            bool visibleHere = isClient ? present && IsMine : present;

            // 클라에서는 "소환됐고 내 것"일 때만 켜고, 나머지는 다 꺼도 됨
            // 서버는 visibleHere = present라서 렌더러가 켜지긴 하지만 서버에게 화면이 없으니 상관없음.
            foreach (var r in GetComponentsInChildren<Renderer>(true))
                r.enabled = visibleHere;

            // isServer 실행되는 곳 EC2 서버. 
            // 서버에서 어느 클라의 컴패니언이든 소환된 상태면 무조건 콜라이더가 켜져 있어야 충돌 연산 가능
            // 클라에서는 자기와 컴패니언의 몸 충돌, 컴패니언 클릭 때문에 알아야 함. 전투 판정은 서버가 하고 클라는 결과(HP·애니메이션)만 받는다
            foreach (var c in GetComponentsInChildren<Collider>(true))
                c.enabled = isServer ? present : visibleHere;

            if (_health == null) _health = GetComponent<Health>();
            _health.SetTargetable(present);
        }

        // 화면 표시만 담당 — gameObject는 항상 active로 유지한다.
        // SetActive(false)로 껐다 켜면 Health.OnEnable()이 HP를 리셋해버려서 "죽은 채 재소환"이 깨진다.
        private void OnPresentChanged(bool oldValue, bool newValue)
        {
            ApplyPresenceVisual(newValue); // 서버/클라 상관없이 즉시 반영

            if (!isServer) return;

            var ai = GetComponent<CompanionAI>();
            var hitbox = GetComponent<CompanionHitbox>();
            bool activeState = newValue && _isAlive;
            if (ai != null) ai.enabled = activeState;
            if (hitbox != null) hitbox.enabled = activeState;

            OnPresenceChanged?.Invoke(activeState);
        }

        private void OnOwnerChanged(uint oldValue, uint newValue) => TryMarkLocal();

        #endregion

        #region "내 컴패니언" 판정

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
            }
        }

        // 외형 파츠는 비동기로 늦게 붙고, 새 렌더러는 켜진 채로 생긴다
        // → 다 붙은 뒤 표시 상태와 죽은 자세를 다시 맞춘다
        private void HandleAppearanceApplied()
        {
            ApplyPresenceVisual(_isPresent);
            if (!_isAlive) ShowDeadPose();
        }

        // "이 컴패니언 주인이 누군지 알게 되는 순간" 불리는 함수
        private void TryMarkLocal()
        {
            // _ownerNetId (컴패니언 주인) 정보는 서버가 Spawn 다음에 Initialize에서 값을 넣고,
            // 그래서 스폰할 때는 0이고, 다음 동기화 때 들어온다.
            // 따라서 OnStartClient 시점에는 IsMine이 거짓으로 나와서 숨겨질 수 있으므로,
            // 주인 정보가 늦게 와도 여기서 다시 _ownerNetId을 확인한 순간에 IsMine이 적용하게 한다.
            ApplyPresenceVisual(_isPresent);    
            if (LocalCompanion == this) return;
            if (_ownerNetId == 0 || NetworkClient.localPlayer == null) return;
            if (_ownerNetId != NetworkClient.localPlayer.netId) return;

            LocalCompanion = this;
            LocalCompanionReady?.Invoke(this);
        }

        #endregion
    }
}