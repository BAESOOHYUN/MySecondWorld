using System;
using Cysharp.Threading.Tasks;
using Mirror;
using UnityEngine;
using MySecondWorld.Foundation;
using MySecondWorld.Move;
using MySecondWorld.Customization;

namespace MySecondWorld.Combat.Player
{
    /// <summary>
    /// 플레이어 HP·생사를 클라이언트로 동기화한다. PlayerBase 프리팹에 부착.
    /// 공통 동기화는 부모 NetworkActorHealth, 연출은 ActorCombatVisual이 맡고
    /// 여기서는 플레이어만의 일(피격 경직·사망 화면·부활)을 한다.
    /// </summary>
    [RequireComponent(typeof(Health))]
    [DisallowMultipleComponent]
    public class PlayerHealth : NetworkActorHealth, IStunnable, IHealable, ISavableHealth, IRevivable
    {
        #region Constants & Statics

        private const float DeathAnimationTimeoutSeconds = 1.5f; // Animation Event 배선 누락 시 안전장치 (1.5초)
        private const float HitCooldown = 2.0f; // 피격 모션·경직은 2초에 한 번까지
        public static PlayerHealth Local { get; private set; }
        public static event Action<NetworkConnectionToClient, bool> OnServerRespawnRequested;
        public static event Action<NetworkConnectionToClient> OnServerTeleportToNpcRequested;
        public static event Action<PlayerHealth> LocalReady;   // "내 캐릭터가 생겼다"는 알림
        public static event Action LocalDeathStarted;               // 내 캐릭터의 사망 모션이 시작됨
        public static bool IsLocalDown => Local != null && Local.IsDown;

        // Mirror를 참조하지 않는 어셈블리(AI/Camera)용 접근자.
        // Local.transform처럼 NetworkBehaviour 상속 체인을 타면 Mirror 미참조 어셈블리에서 CS0012("참조되지 않은 'Mirror' 필요") 에러가 난다.
        public static Transform LocalTransform => Local != null ? Local.transform : null;

        // Domain Reload OFF — static이 플레이 세션을 넘어 살아남으면 파괴된 객체를 가리킨다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Local = null;
            LocalReady = null;
            LocalDeathStarted = null;
            OnServerRespawnRequested = null;
            OnServerTeleportToNpcRequested = null;
        }

        #endregion

        #region Inspector Fields

        [Header("스탯")]
        [SerializeField] private PlayerCombatStatsSO _stats;

        [Header("사망 처리")]
        [SerializeField] private MovementController _movement;
        [SerializeField] private Animator _animator; // 피격 시 '공격 중인가' 검사용 (모션 재생은 Visual이 한다)
        [SerializeField] private Collider _playerCollider;

        #endregion

        #region Private Fields
        
        private UniTaskCompletionSource _deathAnimationTcs;
        private float _lastHitTime = -999f;
        private bool _isStunned;
        private bool _isDying; // 서버: 사망 모션이 끝나기 전 (이 동안 부활 요청을 막는다)

        #endregion

        #region Properties & Events

        // 죽었는가. HP 0인 순간 서버가 SetAlive(false)를 하므로 사망 모션 중도 포함 (클라에서도 판정 가능)
        public bool IsDead => !IsAlive;

        // IRevivable용 이름 "쓰러져 있어서 부활시킬 수 있는 상태인가"
        public bool IsDown => IsDead;

        // 피격 경직 중인가 (공격 입력을 막는 데 쓴다)
        public bool IsStunned => _isStunned;

        // 세이브가 읽는 HP. 저장은 서버에서 하므로 서버의 진짜 HP를 준다
        float ISavableHealth.CurrentHP => ServerHealth.CurrentHP;

        // [주인 클라] 사망 화면을 띄우라는 알림
        public event Action OnLocalDied;

        // [주인 클라] 사망 화면을 닫으라는 알림 (부활)
        public event Action OnLocalRespawned;

        #endregion

        #region Unity Lifecycle & Network Callbacks

        // 부모(Visual 찾기) 다음에 비워 둔 참조를 채우고, 스탯의 최대 HP로 Health를 준비한다 (서버·클라 모두)
        protected override void Awake()
        {
            base.Awake();
            if (_movement == null) _movement = GetComponent<MovementController>();
            if (_animator == null) _animator = GetComponentInChildren<Animator>();
            if (_playerCollider == null) _playerCollider = GetComponent<Collider>();
            if (_stats != null)
                GetComponent<Health>().Initialize(_stats.MaxHP);
            else
                Debug.LogError("PlayerCombatStatsSO가 비어 있음", this);
        }

        public override void OnStartLocalPlayer()
        {
            Local = this;              // 내 캐릭터를 기억해 두고
            LocalReady?.Invoke(this);  // 등록해 둔 함수들을 지금 한 번 부른다
        }

        public override void OnStopClient()
        {
            if (Local == this) Local = null;
        }

        #endregion

        #region 피격 및 데미지 처리

        // [서버] 살아 있는 채로 맞았을 때 (HP 복사·피격 이펙트는 부모가 이미 했다)
        protected override void OnServerDamaged()
        {
            // 피격 모션·경직은 2초에 한 번만
            if (Time.time - _lastHitTime < HitCooldown) return;
            _lastHitTime = Time.time;
            // 주인 클라에게 시킨다(플레이어 애니메이터 권한자 = 주인 클라)
            TargetPlayHitAnimation(connectionToClient);
        }


        [TargetRpc]
        private void TargetPlayHitAnimation(NetworkConnection target)
        {
            bool wasCharging = false;
            // 조준 중이었다면 피격으로 인해 조준 강제 취소 (슈퍼아머 취소)
            if (TryGetComponent(out PlayerAttackController attackController))
            {
                wasCharging = attackController.IsCharging;
                attackController.CancelAimCharge();
            }

            // [슈퍼아머] 조준 중이 아니었고, 실제 타격 공격(근접 공격 또는 화살 발사 프레임) 중일 때만 피격 캔슬 방지
            if (!wasCharging)
            {
                if (TryGetComponent(out ICombatant combatant) && combatant.IsAttacking)
                    return;
                if (_animator != null && (
                    _animator.GetCurrentAnimatorStateInfo(0).IsTag("Attack") ||
                    (_animator.layerCount > 1 && _animator.GetCurrentAnimatorStateInfo(1).IsTag("Attack"))
                ))
                    return;
            }

            Visual.PlayHitAnimation(); // 주인 클라 = 권한자 → NetworkAnimator가 모든 화면에 퍼뜨림

            // [피격 경직] 0.35초 동안 플레이어 조작/이동 잠금 (조작 탈출감 개선)
            ApplyHitStun().Forget();
        }

        /// <summary>
        /// IStunnable 구현 — 외부 CC기 및 피격 경직 공통 진입점
        /// </summary>
        public void ApplyStun(float duration = 0.35f) => ApplyHitStun(duration).Forget();

        private System.Threading.CancellationTokenSource _stunCts;

        private async UniTaskVoid ApplyHitStun(float duration = 0.35f)
        {
            if (_movement == null) _movement = GetComponent<MovementController>();
            if (_movement == null) return;

            _stunCts?.Cancel();
            _stunCts?.Dispose();
            _stunCts = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(this.GetCancellationTokenOnDestroy());
            var ct = _stunCts.Token;

            _isStunned = true;
            _movement.MovementLocked = true;
            try
            {
                await UniTask.Delay(TimeSpan.FromSeconds(duration), cancellationToken: ct);
                _isStunned = false;
                // 사망 상태가 아닐 때만 이동 락 해제
                if (_movement != null && !IsDead)
                    _movement.MovementLocked = false;
            }
            catch (OperationCanceledException) { }
        }

        // [서버] 포션 회복. 회복했으면 true, 못 했으면 false(false면 포션을 소모하지 않는다)
        [Server]
        public bool TryHeal(float amount) => TryHealCore(amount);

        // [서버] 접속할 때 저장해 둔 HP를 되돌려 넣는다. 죽은 채로 끊었으면 다시 사망 상태로 (사망 이펙트 없이)
        [Server]
        public void RestoreHP(float hp)
        {
            RestoreHPCore(hp);
            if (!ServerHealth.IsDead) return;
            SetAlive(false);

            LockDeadBody();
            TargetShowDeadPose();      // 쓰러지는 모션 없이 바로 누운 자세
            TargetShowDeathScreen();   // 기다릴 모션이 없으니 사망 화면도 바로
        }

        #endregion

        #region 사망 시퀀스

        // Death 클립 마지막 프레임 근처에 Animation Event로 연결
        public void OnDeathAnimationEnd()
        {
            if (isServer)
                _deathAnimationTcs?.TrySetResult();
            else if (isClient)
                CmdOnDeathAnimationEnd();
        }

        [Command]
        private void CmdOnDeathAnimationEnd() => _deathAnimationTcs?.TrySetResult();
                
        // [서버] HP가 0이 된 순간: 모든 화면에 사망 이펙트 → 죽음 확정 → 사망 처리(모션·사망 화면)
        protected override void OnServerDied()
        {
            PlayDeathVfxForAll();
            SetAlive(false);
            EnterDeadState();
        }

        // [서버] 죽은 몸을 묶는다: 이동 잠금 + 충돌 끄기 (전투 사망·죽은 채 재접속 공통)
        [Server]
        private void LockDeadBody()
        {
            if (_movement != null) _movement.MovementLocked = true;
            if (_playerCollider != null) _playerCollider.enabled = false;
        }

        // [서버] 전투 중 사망: 몸 묶기 → 사망 모션 → (모션 끝) 사망 화면
        [Server]
        private void EnterDeadState()
        {
            LockDeadBody();
            PlayDeathSequence().Forget();
        }

        private async UniTaskVoid PlayDeathSequence()
        {
            var ct = this.GetCancellationTokenOnDestroy();
            try
            {
                _isDying = true;
                _deathAnimationTcs = new UniTaskCompletionSource();

                // 1. 주인 클라이언트에게 사망 애니메이션 트리거 위임
                TargetPlayDeathAnimation(connectionToClient);

                // 2. 애니메이션 종료 또는 1.5초 타임아웃 대기
                await UniTask.WhenAny(
                    _deathAnimationTcs.Task,
                    UniTask.Delay(TimeSpan.FromSeconds(DeathAnimationTimeoutSeconds), cancellationToken: ct));
                _isDying = false; // 사망 화면 띄우기 직전

                // 3. 사망 화면 UI 팝업 요청
                TargetShowDeathScreen();
            }
            catch (OperationCanceledException)
            {
                // 대기 중 오브젝트가 파괴됨 — 정상 흐름
            }
        }

        // 주인 클라이언트가 NetworkAnimator를 구동하여 Mirror가 전체에 릴레이하도록 함
        [TargetRpc]
        private void TargetPlayDeathAnimation(NetworkConnection target)
        {
            LocalDeathStarted?.Invoke();

            if (_movement != null) _movement.MovementLocked = true; // 죽었을 때 내 이동 조작 락

            // 조준 또는 공격 진행 중이었다면 강제 취소 (사망 모션 덮어쓰기 및 벌떡 일어남 방지)
            if (TryGetComponent(out PlayerAttackController attackController))
            {
                attackController.CancelAimCharge();
                attackController.AbortAttack();
            }

            Visual.PlayDeathAnimation(); // 남은 피격 트리거를 끄고 사망 트리거 → 모든 화면에서 쓰러짐
        }

        [TargetRpc]
        private void TargetShowDeathScreen() => OnLocalDied?.Invoke();

        // [주인 클라] 모션 없이 바로 쓰러진 마지막 자세 (죽은 채 재접속). 내 이동도 잠근다
        // 주인 클라 = 권한자라서 트리거가 NetworkAnimator로 모든 화면에 퍼진다
        [TargetRpc]
        private void TargetShowDeadPose()
        {
            if (_movement != null) _movement.MovementLocked = true;
            Visual.ShowDeadPoseSynced();
        }

        #endregion

        #region 부활 시퀀스 (Respawn Sequence)

        [Command]
        public void CmdRequestRespawn(bool toTown)
        {
            // !IsDead  : 살아있는데 리스폰 요청은 무시(조작 방지)
            // _isDying : 사망 모션 중에는 마을 부활 요청도 막는다.
            if (!ServerHealth.IsDead || _isDying) return;

            // 마을에서 부활
            if (toTown)
            {
                Respawn(true);
                return;
            }

            // 제자리 부활 = 부활 아이템을 나에게 쓰기
            if (!(TryGetComponent(out IInventoryActionsProvider inventory) && inventory.TryUseReviveItemOn(gameObject)))
                TargetShowDeathScreen(); // 거절: 버튼을 다시 누를 수 있게 화면 갱신
        }

        [Server]
        public bool TryRevive()
        {
            if (!ServerHealth.IsDead || _isDying) return false;
            Respawn(false);
            return true;
        }

        [Server]
        private void Respawn(bool toTown)
        {
            ReviveHealthFull(); // HP 가득 + 클라 복사본 갱신 + 살아 있음으로 되돌리기

            // 1. 스폰 구역으로 텔레포트 (마을 부활 여부 전달)
            OnServerRespawnRequested?.Invoke(connectionToClient, toTown);

            // 2. 물리 엔진에 텔레포트 위치 즉시 반영 (1프레임 간극 방지)
            Physics.SyncTransforms();

            // 3. 콜라이더 및 이동 락 해제
            if (_playerCollider != null) _playerCollider.enabled = true;
            if (_movement != null) _movement.MovementLocked = false;
            TargetHideDeathScreen();
        }

        // [주인 클라] 부활: 이동 잠금 풀기
        // → 이동 블렌드트리로 복귀(NetworkAnimator가 모든 화면에 퍼뜨림)
        // → 사망 화면 닫기
        [TargetRpc]
        private void TargetHideDeathScreen()
        {
            if (_movement != null) _movement.MovementLocked = false;
            Visual.ResetToMoveBlendTree();
            OnLocalRespawned?.Invoke();
        }

        // 지형 갇힘 등 탈출 리스폰: 현재 체력 그대로 마을 스폰 장소로 이동
        [Command]
        public void CmdRequestEscape()
        {
            OnServerRespawnRequested?.Invoke(connectionToClient, true);
            Physics.SyncTransforms();
            if (_playerCollider != null) _playerCollider.enabled = true;
            if (_movement != null) _movement.MovementLocked = false;
        }

        // NPC 앞으로 순간이동. 목적지 좌표는 서버(GameNetworkManager)가 들고 있다 —
        // 클라가 좌표를 실어 보내면 어디든 갈 수 있는 치트가 된다.
        [Command]
        public void CmdTeleportToNpc()
        {
            OnServerTeleportToNpcRequested?.Invoke(connectionToClient);
        }

        #endregion
    }
}