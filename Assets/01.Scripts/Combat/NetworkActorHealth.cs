using System;
using Cysharp.Threading.Tasks;
using Mirror;
using UnityEngine;
using MySecondWorld.Foundation;

namespace MySecondWorld.Combat
{
    // Player/Companion/Monster 체력 동기화의 공통 부모. 혼자서는 쓰지 않아 abstract.
    // 서버의 Health(진짜 HP 계산)를 클라에 보여주기 위한 복사본을 들고 있다.
    [RequireComponent(typeof(ActorCombatVisual))] // 이 컴포넌트를 붙이면 ActorCombatVisual도 자동으로 붙는다
    public abstract class NetworkActorHealth : NetworkBehaviour, IHealthView
    {
        // 현재 HP 복사본. 서버가 바꾸면 클라에 자동 전송되고, 클라에서 OnHPValueChanged가 불린다
        [SyncVar(hook = nameof(OnHPValueChanged))]
        private float _currentHP;

        // 최대 HP 복사본. 0이면 UI의 나눗셈이 터져서 1로 시작한다
        [SyncVar(hook = nameof(OnHPValueChanged))]
        private float _maxHP = 1f;

        // 자연 회복: 초당 최대 체력의 몇 %를 저절로 채우는가. 플레이어·몬스터·컴패니언 모두, 맞은 뒤 RegenDelayAfterHit초가 지나야 찬다 (2026-12-20 사용자 결정, 0이면 안 참)
        [SerializeField] private float _regenPercentPerSecond = 0.5f;

        // 자연 회복을 몇 초마다 한 번씩 넣는가 (매 프레임 아님)
        private const float RegenInterval = 1f;

        // 맞은 뒤 이 시간 동안은 자연 회복을 하지 않는다 (2026-12-20 사용자 결정: 싸우는 중에 차면 보스가 안 죽는다)
        private const float RegenDelayAfterHit = 10f;

        // [서버] 마지막으로 맞은 시각
        private float _lastDamagedAt = float.NegativeInfinity;

        // [서버] 자연 회복 반복이 돌고 있는가 (두 번 시작하지 않게)
        private bool _regenerating;

        // 생사 상태. 서버가 바꾸면 클라에 자동 전송되고, 클라에서 OnAliveValueChanged가 불린다
        [SyncVar(hook = nameof(OnAliveValueChanged))]
        private bool _isAlive = true;

        // IHealthView.HPChanged 구독자를 실제로 담아두는 곳 (명시적 구현 이벤트는 자기 저장소가 없다)
        private event Action _hpChanged;

        #region IHealthView 구현부

        // HP바가 따라다닐 기준점
        Transform IHealthView.Anchor => transform;

        // HP바가 읽는 현재 HP
        float IHealthView.CurrentHP => _currentHP;

        // HP바가 읽는 최대 HP
        float IHealthView.MaxHP => _maxHP;

        // HP가 바뀌었다는 알림. HP바가 구독하면 _hpChanged에 담긴다
        event Action IHealthView.HPChanged
        {
            add => _hpChanged += value;
            remove => _hpChanged -= value;
        }
        #endregion

        // 살아 있는가 (클라에서도 읽을 수 있는 동기화된 값)
        public bool IsAlive => _isAlive;

        // 생사가 바뀌었다는 알림 (true = 살아남, false = 죽음)
        public event Action<bool> AliveChanged;

        // 연출 담당. 서버·클라 모두에서 Awake 때 찾아 둔다
        protected ActorCombatVisual Visual { get; private set; }

        // 피격·사망 이펙트를 띄울 위치. 기본은 발밑(피벗)
        // 몬스터는 몸통 중심으로 바꾼다 (슬라임·드래곤마다 키가 달라서)
        protected virtual Vector3 VfxPosition => transform.position;

        // 같은 오브젝트의 ActorCombatVisual을 찾아 둔다
        // 자식이 Awake를 쓰면 override하고 base.Awake()를 먼저 불러야 한다
        protected virtual void Awake() => Visual = GetComponent<ActorCombatVisual>();


        // [SyncVar 훅] 현재·최대 HP 중 하나가 바뀌면 HP바에 알린다
        private void OnHPValueChanged(float oldValue, float newValue) => _hpChanged?.Invoke();

        // [SyncVar 훅] 생사가 바뀌면 구독자에게 알리고, 자식 클래스의 반응을 실행한다
        private void OnAliveValueChanged(bool oldValue, bool newValue)
        {
            AliveChanged?.Invoke(newValue);
            OnAliveStateChanged(newValue);
        }

        // 자식 클래스가 생사 변화에 반응하는 자리. 부모는 아무것도 하지 않는다
        // (예: 몬스터는 탭 판정 끄기, 컴패니언은 AI·공격 판정 끄기)
        protected virtual void OnAliveStateChanged(bool isAlive) { }


        #region 서버 구독

        // ---------서버가 값을 바꾸는 통로 2개----------------

        // [서버] 서버의 Health 컴포넌트. 진짜 HP 계산은 여기서 한다 (OnStartServer에서 채움)
        protected Health ServerHealth { get; private set; }

        // [서버] Health의 현재·최대 HP를 SyncVar 복사본에 옮겨 담는다 → 클라 HP바 갱신
        // 회복·복원·부활처럼 Health 값을 직접 바꾼 뒤에 부른다
        [Server]
        protected void SyncHPFromHealth()
        {
            _maxHP = ServerHealth.MaxHP;
            _currentHP = ServerHealth.CurrentHP;
        }

        // [서버] 생사를 바꾼다
        // 전용 서버에는 클라가 없어 SyncVar 훅이 안 불리므로 직접 불러 서버 쪽 반응도 실행한다
        [Server]
        protected void SetAlive(bool alive)
        {
            if (_isAlive == alive) return;
            _isAlive = alive;
            if (!isClient) OnAliveValueChanged(!alive, alive);
        }

        // -----------자식이 끼어드는 자리 2개--------------------
        // 맞았을 때 누가(클라, 서버AI) 그 일을 실행하느냐,
        // 그리고 죽은 다음에 무엇을 하느냐(사망화면, 부활 대기, 풀로 반환)는 셋이 서로 다르다.

        // [서버] 데미지를 받아 HP 복사본이 갱신된 직후 불린다. 자식이 피격 반응을 넣는 자리
        [Server]
        protected virtual void OnServerDamaged() { }

        // [서버] Health의 HP가 0이 된 순간 불린다. 자식이 사망 처리를 넣는 자리
        [Server]
        protected virtual void OnServerDied() { }


        // --------Health 이벤트를 받는 메서드 2개----------------

        // [서버] Health.OnDamaged 수신 → HP 복사본을 원본에서 다시 복사  → (살아 있으면) 피격 이펙트 + 자식의 피격 반응
        [Server]
        private void HandleServerDamaged()
        {
            SyncHPFromHealth();
            _lastDamagedAt = Time.time;
            if (ServerHealth.IsDead) return;  // 죽는 타격은 사망 쪽(사망 이펙트)이 처리
            RpcPlayHitVfx(VfxPosition);
            OnServerDamaged();
            StartRegen(); // 체력이 줄었으니 저절로 차기 시작
        }

        // [서버] Health.OnDied 수신 → 자식의 사망 처리 실행
        [Server]
        private void HandleServerDied() => OnServerDied();


        // ------구독 시작·해제 (위 메서드들을 실제로 연결)------

        // [서버] 스폰될 때: Health를 찾아 HP를 맞추고 이벤트 구독
        public override void OnStartServer()
        {
            ServerHealth = GetComponent<Health>();
            if (ServerHealth == null)
            {
                Debug.LogError($"[NetworkActorHealth] Health를 찾지 못했습니다 — {name}", this);
                return;
            }

            SetAlive(true);      // 풀 재사용 시 직전 생애의 '죽음'을 되돌린다
            SyncHPFromHealth();  // Health.OnEnable이 채운 HP를 복사본에 옮긴다
            ServerHealth.OnDamaged += HandleServerDamaged;
            ServerHealth.OnDied += HandleServerDied;
            StartRegen(); // 덜 찬 채로 나왔으면(재접속 복원 등) 저절로 차기 시작
        }

        // [서버] 디스폰될 때: 구독 해제 ((몬스터만)풀 재사용 시 중복 구독 방지)
        public override void OnStopServer()
        {
            if (ServerHealth == null) return;
            ServerHealth.OnDamaged -= HandleServerDamaged;
            ServerHealth.OnDied -= HandleServerDied;
        }

        #endregion


        #region 회복·복원·부활 (서버)

        // (회복)
        // [서버] 살아 있고 HP가 덜 찼으면 amount만큼 회복한다.
        //  회복했으면 true
        //  false면 포션을 소모하지 않도록 호출한 쪽이 판단한다
        [Server]
        protected bool TryHealCore(float amount)
        {
            // 죽었으면 회복하지 않는다.
            // ServerHealth.IsDead : HP가 0
            // !_isAlive          : 죽음이 확정된 상태 (SetAlive(false) 뒤)
            // 2026-12-10 사망 확정 시점 통일 뒤로는 셋 다 HP 0 순간 OnServerDied에서 바로 SetAlive(false)를 하므로
            // 두 조건이 사실상 같은 상태를 본다. 둘 다 두는 건 순서가 어긋날 때를 대비한 안전장치
            if (ServerHealth.IsDead || !_isAlive) return false;
            if (ServerHealth.CurrentHP >= ServerHealth.MaxHP) return false;
            ServerHealth.SetCurrentHP(ServerHealth.CurrentHP + amount); // 최대치 초과분은 Health가 잘라 준다
            SyncHPFromHealth();
            return true;
        }

        // (복원)
        // [서버] 저장해 둔 HP를 그대로 넣는다 (재접속·재소환). 살아 있는지는 따지지 않는다
        // 넣은 HP가 0이면 죽은 상태 처리는 호출한 자식이 한다
        [Server]
        protected void RestoreHPCore(float hp)
        {
            ServerHealth.SetCurrentHP(hp);
            SyncHPFromHealth();
            StartRegen();
        }

        // (부활)
        // [서버] HP를 가득 채우고 살아 있는 상태로 되돌린다 (부활)
        // 위치 이동·애니메이션 복구는 호출한 자식이 한다
        [Server]
        protected void ReviveHealthFull()
        {
            ServerHealth.ReviveFull();
            SyncHPFromHealth();
            SetAlive(true);
        }

        // (자연 회복)
        // [서버] 체력이 덜 찼으면 자연 회복 반복을 시작한다. 이미 돌고 있으면 아무것도 안 한다
        [Server]
        protected void StartRegen()
        {
            if (_regenerating || _regenPercentPerSecond <= 0f || ServerHealth == null) return;
            RegenLoopAsync().Forget();
        }

        // [서버] 가득 차거나 죽을 때까지 RegenInterval초마다 조금씩 채운다. 가득 차면 멈춘다 (매 프레임 도는 코드 없음)
        private async UniTaskVoid RegenLoopAsync()
        {
            _regenerating = true;
            var ct = destroyCancellationToken;
            while (isServer && _isAlive && !ServerHealth.IsDead && ServerHealth.CurrentHP < ServerHealth.MaxHP)
            {
                if (await UniTask.Delay(TimeSpan.FromSeconds(RegenInterval), cancellationToken: ct).SuppressCancellationThrow()) break;
                if (!isServer) break; // 풀로 돌아가 디스폰됐다
                if (Time.time - _lastDamagedAt < RegenDelayAfterHit) continue; // 싸우는 중
                TryHealCore(ServerHealth.MaxHP *_regenPercentPerSecond / 100f * RegenInterval);
            }
            _regenerating = false;
        }

        #endregion

        #region 이펙트 (서버 → 모든 클라)

        // [모든 클라] 피격 이펙트를 띄운다
        [ClientRpc]
        private void RpcPlayHitVfx(Vector3 position) => Visual.PlayHitVfx(position);

        // [모든 클라] 사망 이펙트를 띄운다
        [ClientRpc]
        private void RpcPlayDeathVfx(Vector3 position) => Visual.PlayDeathVfx(position);

        // [서버] 모든 화면에 사망 이펙트를 띄운다
        // 자식이 OnServerDied(HP 0 순간)에서 부른다. 셋 다 죽는 순간에 띄운다
        [Server]
        protected void PlayDeathVfxForAll() => RpcPlayDeathVfx(VfxPosition);

        #endregion

    }
}