using Mirror;
using MySecondWorld.Combat.Monster;
using Stateless;
using UnityEngine;
using UnityEngine.AI;

namespace MySecondWorld.Combat.AI
{
    // 몬스터·컴패니언 AI의 두뇌 (2026-12-12 전투 개편 5단계, 결정 D8·S5-1~4).
    // [서버] 큰 흐름은 Stateless 상태머신: 대기 → 추격 → 전투 ⇄ 추격 → 복귀 → 대기, 어디서든 사망.
    // 전투 중 무엇을 쓸지는 CombatAITableSO 표가 고르고, 실제 공격은 플레이어와 같은 행동 실행기(ActionRunner.ServerTryStart)가 한다.
    // 행동(공격·피격 반응) 중에는 멈춰 선다. 이동은 서버의 NavMeshAgent, 다른 화면은 NetworkTransform이 따라간다.
    [RequireComponent(typeof(ActionRunner), typeof(NavMeshAgent), typeof(Health))]
    public class CombatAIBrain : NetworkBehaviour, IAttackTokenHolder
    {
        public enum State { Idle, Chase, Combat, Return, Dead }
        private enum Trigger { TargetFound, InRange, OutOfRange, GiveUp, ArrivedHome, Died, Revived }

        // 보스 페이즈 한 칸: HP 비율이 이 값 이하로 떨어지면 표를 통째로 바꾸고, 들어서는 행동을 쓴다 (D8, 2026-12-12 5단계)
        [System.Serializable]
        public class Phase
        {
            [Tooltip("체력이 이 비율 아래로 떨어지면 이 페이즈가 됩니다 (0.5 = 절반). 큰 값부터 적으세요")]
            [Range(0f, 1f)] [SerializeField] private float _hpBelow = 0.5f;
            [Tooltip("이 페이즈에서 쓰는 행동 방식")]
            [SerializeField] private CombatAITableSO _table;
            [Tooltip("페이즈가 바뀌는 순간 바로 쓸 행동 번호 (-1이면 없음). 예: 포효")]
            [SerializeField] private int _enterActionIndex = -1;

            public float HpBelow => _hpBelow;
            public CombatAITableSO Table => _table;
            public int EnterActionIndex => _enterActionIndex;
        }

        [Tooltip("기본 행동 방식 (보스는 1페이즈)")]
        [SerializeField] private CombatAITableSO _table;
        [Tooltip("보스의 페이즈. 비우면 일반 몬스터")]
        [SerializeField] private System.Collections.Generic.List<Phase> _phases = new();
        [Tooltip("몇 초마다 주위를 살필지")]
        [Min(0.05f)] [SerializeField] private float _thinkInterval = 0.2f;
        [Tooltip("켜면 행동이 바뀔 때마다 콘솔에 적습니다 (시험용)")]
        [SerializeField] private bool _logTransitions;

        [Header("동료 — 주인 따라다니기 (끄면 일반 몬스터)")]
        [Tooltip("켜면 주인을 따라다니며 주인 곁의 적과 싸웁니다")]
        [SerializeField] private bool _followOwner;
        [Tooltip("주인과 이만큼 가까우면 멈춥니다(m)")]
        [Min(1f)] [SerializeField] private float _followDistance = 3.5f;
        [Tooltip("주인과 이보다 멀어지면 달려갑니다(m)")]
        [Min(2f)] [SerializeField] private float _catchUpDistance = 8f;
        [Tooltip("주인과 이보다 멀어지면 순간이동합니다(m)")]
        [Min(5f)] [SerializeField] private float _warpDistance = 25f;
        [Tooltip("되살아날 때 주인이 이 거리 안이면 그 자리에서, 멀면 주인 곁에서 일어납니다(m)")]
        [Min(0f)] [SerializeField] private float _reviveInPlaceRange = 12f;
        [Tooltip("주인과 싸운 적을 이 시간 동안 같이 노립니다(초)")]
        [Min(0.5f)] [SerializeField] private float _assistWindow = 4f;

        // [서버] 모든 AI 멈춤 (시험 씬 P키)
        public static bool Paused { get; set; }

        // Domain Reload를 꺼 둔 에디터에서 플레이를 다시 시작하면 static 값이 남으므로 매번 되돌린다
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Paused = false;

        private const float ArriveDistance = 0.3f;
        private const float HoldArriveDistance = 0.8f;       // 컴패니언: 대기 자리에 이만큼 가까우면 도착
        private const float SwitchToOwnerTargetDelay = 2f;   // 컴패니언: 주인이 다른 적을 이만큼 때리고 있으면 갈아탄다
        private const float OwnerHitFreshSeconds = 1f;       // 컴패니언: 주인이 이 시간 안에 때린 적을 '지금 때리는 적'으로 본다
        private const float WaitLeaveMargin = 1.5f;   // 맴돌다가 이만큼 더 멀어지면 다시 추격
        private const float CircleStep = 1.2f;        // 맴돌 때 한 번에 내다보는 옆 거리(m)
        private const float BackOffProbe = 2f;        // 뒷걸음 방향이 트였는지 길찾기 바닥을 미리 재 보는 거리(m)
        private static readonly float[] BackOffAngles = { 0f, 45f, -45f, 90f, -90f };
        private static readonly int SpeedParam = Animator.StringToHash("Speed");
        private static readonly int StrafeParam = Animator.StringToHash("Strafe");
        private static readonly int MoveXParam = Animator.StringToHash("MoveX");
        private static readonly int MoveYParam = Animator.StringToHash("MoveY");

        private ActionRunner _runner;
        private NavMeshAgent _agent;
        private float _baseSpeed; // 상태가 정한 속도 (배율 곱하기 전)
        private Health _health;
        private Animator _animator;
        private bool _hasSpeedParam;
        private bool _hasStrafeParams;

        private StateMachine<State, Trigger> _sm;
        private Transform _target;
        private Health _targetHealth;
        private Vector3 _home;
        private Quaternion _homeRotation;
        private float[] _readyAt = System.Array.Empty<float>();
        private float _nextThinkAt;
        private float _nextAttackAt;
        private bool _wasBusy;
        private bool _waiting;          // 순번표를 못 받아 맴도는 중
        private bool _attacked;         // 방금 시작한 행동이 표에서 고른 공격인가 (끝나면 순번표를 넘긴다)
        private float _tokenRetryAt;    // 순번표를 넘긴 뒤 이 시각까지는 다시 받지 않는다
        private const float TokenRetryDelay = 1f;
        private bool _backingOff;       // 대상이 너무 가까워 뒷걸음질하는 중
        private int _circleSign = 1;    // 맴도는 방향 (+1 = 오른쪽, -1 = 왼쪽)
        private float _circleFlipAt;    // 이 시각이 되면 맴도는 방향을 다시 고른다
        private CombatAITableSO _active; // 지금 쓰는 표 (페이즈마다 바뀐다)
        private int _phaseIndex;        // 0 = 기본 표, n = _phases[n-1]
        private Transform _owner;       // 컴패니언의 주인 (서버)
        private Health _ownerHealth;
        private Transform _assistTarget; // 주인을 때린 적
        private float _assistUntil;
        private Health _switchCandidate; // 주인이 때리는 중인데 내 대상이 아닌 적 (2초 넘게 이어지면 갈아탄다)
        private float _switchSince;
        private float _nextSwitchCheckAt;
        private bool _returningToOwner; // 지금 복귀가 컴패니언의 복귀인가 (주인 곁·대기 자리. 끝날 때 일반 복귀 처리를 건너뛰려고)
        private bool _holding;          // 컴패니언: 대기 중 (따라가지 않고 그 자리를 지킨다)
        private Vector3 _holdSpot;      // 대기 자리

        // 모든 화면에 알리는 페이즈 번호 (보스 HP바 표시용)
        [SyncVar] private int _syncedPhase;

        // 지금 상태 (시험·디버그용, 서버에서만 의미 있음)
        public State Current => _sm?.State ?? State.Idle;
        // [서버] 상태가 바뀌었다 (바뀐 뒤의 상태). 매 프레임 Current를 물어보지 않고 바뀔 때만 받으려는 쪽이 듣는다 (2026-12-19)
        public event System.Action<State> StateChanged;
        // 지금 페이즈 번호 (0 = 기본 표). 모든 화면에서 읽을 수 있다
        public int PhaseIndex => isServer ? _phaseIndex : _syncedPhase;
        // 페이즈 경계 HP 비율들 (HP바에 눈금을 긋는 데 쓴다)
        public System.Collections.Generic.IEnumerable<float> PhaseThresholds
        {
            get { foreach (var p in _phases) yield return p.HpBelow; }
        }
        // 순번표를 기다리며 맴도는 중인가 (시험·디버그용)
        public bool IsWaitingForToken => _waiting;
        // 뒷걸음질로 거리를 벌리는 중인가 (시험·디버그용)
        public bool IsBackingOff => _backingOff;
        // 지금 노리는 대상
        public Transform Target => _target;
        // 주인 (컴패니언 모드일 때만 의미 있음)
        public Transform Owner => _owner;
        // 컴패니언 모드로 설정돼 있는가
        public bool FollowsOwner => _followOwner;
        // 주인이 있고 따라다닐 수 있는 상태인가
        private bool Owned => _followOwner && _owner != null && _owner.gameObject.activeInHierarchy;
        // 지금 주인을 따라다니는 중인가 (대기 중이면 아니다)
        private bool Following => Owned && !_holding;

        // 부품을 찾아 둔다. 길찾기는 서버만 하므로 일단 꺼 둔다
        private void Awake()
        {
            _runner = GetComponent<ActionRunner>();
            _agent = GetComponent<NavMeshAgent>();
            _health = GetComponent<Health>();
            _animator = GetComponentInChildren<Animator>();
            _agent.enabled = false;
            if (_animator != null)
            {
                bool strafe = false, moveX = false, moveY = false;
                foreach (var p in _animator.parameters)
                {
                    if (p.nameHash == SpeedParam && p.type == AnimatorControllerParameterType.Float) _hasSpeedParam = true;
                    if (p.nameHash == StrafeParam && p.type == AnimatorControllerParameterType.Bool) strafe = true;
                    if (p.nameHash == MoveXParam && p.type == AnimatorControllerParameterType.Float) moveX = true;
                    if (p.nameHash == MoveYParam && p.type == AnimatorControllerParameterType.Float) moveY = true;
                }
                _hasStrafeParams = strafe && moveX && moveY;
            }
        }

        // [서버] 스폰: 제자리를 기억하고, 길찾기를 켜고, 상태머신을 만든다
        public override void OnStartServer()
        {
            if (_table == null) { Debug.LogError($"[CombatAIBrain] 표(CombatAITableSO)가 비어 있음 — {name}", this); return; }
            _home = transform.position;
            _homeRotation = transform.rotation;
            _phaseIndex = 0;
            _syncedPhase = 0;
            _active = _table;
            _readyAt = new float[_active.Rows.Count];
            _agent.enabled = true;
            SetSpeed(_active.MoveSpeed);
            _agent.Warp(_home);
            ClearPreviousLife();
            _health.OnDamagedWithAttacker += HandleDamaged;
            BuildStateMachine();
        }

        // [서버] 풀에서 다시 나온 몬스터는 지난 생애의 대상·쉬는 시간·걸음 상태를 지우고 시작한다
        private void ClearPreviousLife()
        {
            _target = null;
            _targetHealth = null;
            _waiting = false;
            _backingOff = false;
            _wasBusy = false;
            _attacked = false;
            _tokenRetryAt = 0f;
            _nextAttackAt = 0f;
            _nextThinkAt = 0f;
        }

        // [클라] 판단은 서버만 한다 — 순수 클라의 사본에서는 Update가 아예 불리지 않게 끈다 (2026-12-19, Host는 서버라 켜진 채)
        public override void OnStartClient()
        {
            if (!isServer) enabled = false;
        }

        // [서버] 디스폰: 구독 해제·토큰 반납
        public override void OnStopServer()
        {
            _health.OnDamagedWithAttacker -= HandleDamaged;
            if (_ownerHealth != null) _ownerHealth.OnDamagedWithAttacker -= HandleOwnerDamaged;
            ReleaseToken();
            _sm = null;
        }

        #region 상태머신

        // [서버] 상태와 상태 사이의 길을 정한다
        private void BuildStateMachine()
        {
            _sm = new StateMachine<State, Trigger>(State.Idle, FiringMode.Queued);

            _sm.Configure(State.Idle)
                .OnEntry(EnterIdle)
                .Permit(Trigger.TargetFound, State.Chase)
                .Permit(Trigger.Died, State.Dead);

            _sm.Configure(State.Chase)
                .OnEntry(EnterChase)
                .Permit(Trigger.InRange, State.Combat)
                .Permit(Trigger.GiveUp, State.Return)
                .Permit(Trigger.Died, State.Dead);

            _sm.Configure(State.Combat)
                .OnEntry(EnterCombat)
                .OnExit(ExitCombat)
                .Permit(Trigger.OutOfRange, State.Chase)
                .Permit(Trigger.GiveUp, State.Return)
                .Permit(Trigger.Died, State.Dead);

            _sm.Configure(State.Return)
                .OnEntry(EnterReturn)
                .OnExit(ExitReturn)
                .Permit(Trigger.ArrivedHome, State.Idle)
                .Permit(Trigger.Died, State.Dead);

            _sm.Configure(State.Dead)
                .OnEntry(EnterDead)
                .Permit(Trigger.Revived, State.Idle);

            _sm.OnUnhandledTrigger((state, trigger) => { }); // 지금 상태에 없는 신호는 무시
            _sm.OnTransitioned(t =>
            {
                if (_logTransitions) Debug.Log($"[CombatAIBrain] {name}: {t.Source} → {t.Destination} ({t.Trigger})");
                StateChanged?.Invoke(t.Destination);
            });
        }

        // [서버] 신호를 보낸다 (상태머신이 아직 없으면 무시)
        private void Fire(Trigger trigger) => _sm?.Fire(trigger);

        // [서버] 대기: 멈춰 서서 대상을 잊는다
        private void EnterIdle()
        {
            Halt();
            SetTarget(null);
        }

        // [서버] 추격: 몸은 걷는 쪽으로, 걷는 속도로
        private void EnterChase()
        {
            _agent.updateRotation = true;
            SetSpeed(_active.MoveSpeed);
        }

        // [서버] 전투: 걷기를 멈추고, 몸 돌리기는 직접 한다
        private void EnterCombat()
        {
            Halt();
            _agent.updateRotation = false;
        }

        // [서버] 전투 끝: 맴돌기를 그만두고 순번표 반납
        private void ExitCombat()
        {
            StopWaiting();
            StopBackOff();
            if (!_active.ReserveAttackSeat) ReleaseToken(); // 보스는 쫓아가는 동안에도 자리를 놓지 않는다 (놓았다 다시 뺏으면 셋이 겹친다)
        }

        // [서버] 복귀: 대상을 놓고, 맞지 않게 하고, 빠르게 제자리로 (S5-3)
        private void EnterReturn()
        {
            SetTarget(null);
            if (_followOwner) // 컴패니언: 맞지 않게 하지 않고, 주인 곁(대기 중이면 대기 자리)으로
            {
                _returningToOwner = true;
                _agent.updateRotation = true;
                SetSpeed(_active.MoveSpeed * _active.ReturnSpeedScale);
                _nextThinkAt = 0f;
                if (_holding) MoveTo(_holdSpot);
                return;
            }
            _returningToOwner = false;
            _health.SetTargetable(false);
            _agent.updateRotation = true;
            SetSpeed(_active.MoveSpeed * _active.ReturnSpeedScale);
            MoveTo(_home);
        }

        // [서버] 복귀 끝: 다시 맞을 수 있게, 속도·방향 되돌린다
        private void ExitReturn()
        {
            if (_returningToOwner) { _returningToOwner = false; SetSpeed(_active.MoveSpeed); return; } // 컴패니언은 체력·방향을 건드리지 않는다
            // 체력은 한 번에 채우지 않는다 — 자연 회복으로 천천히 찬다 (2026-12-19 사용자 결정, S5-3 바꿈). 그래서 페이즈도 되돌리지 않는다
            SetSpeed(_active.MoveSpeed);
            _health.SetTargetable(true);
            transform.rotation = _homeRotation;
        }

        // [서버] 사망: 멈추고 대상을 놓는다 (부활은 체력 쪽이 하고, 살아나면 대기로)
        private void EnterDead()
        {
            Halt();
            SetTarget(null);
        }

        #endregion

        #region 매 프레임 (서버)

        // 상태가 정한 걷는 속도를 기억하고, 버프·디버프 배율을 곱해 넣는다
        private void SetSpeed(float speed)
        {
            _baseSpeed = speed;
            _agent.speed = speed * _runner.MoveScale;
        }

        // [서버] 지금 상태의 일을 한다
        [ServerCallback]
        private void Update()
        {
            if (_sm == null) return;
            if (_agent.enabled) _agent.speed = _baseSpeed * _runner.MoveScale; // 상태 중간에 걸린 둔화·가속도 바로

            if (_health.IsDead)
            {
                if (Current != State.Dead) Fire(Trigger.Died);
                UpdateAnimation();
                return;
            }
            if (Current == State.Dead) { ResetPhase(); Fire(Trigger.Revived); return; }

            CheckPhase(); // 행동 중이어도 본다 (들어서는 행동이 하던 행동을 끊는다)

            // 행동(공격·피격 반응) 중엔 그 자리에 선다. 끝나면 잠깐 쉬고 다음 공격
            if (_runner.IsBusyServer)
            {
                Halt();
                _wasBusy = true;
                UpdateAnimation();
                return;
            }
            if (_wasBusy)
            {
                _wasBusy = false;
                _nextAttackAt = Mathf.Max(_nextAttackAt, Time.time + _active.AttackGap);
                if (_attacked) PassToken();
                _attacked = false;
            }

            if (Paused && Current != State.Return) { Halt(); UpdateAnimation(); return; }

            switch (Current)
            {
                case State.Idle: TickIdle(); break;
                case State.Chase: TickChase(); break;
                case State.Combat: TickCombat(); break;
                case State.Return: TickReturn(); break;
            }
            UpdateAnimation();
        }

        // [서버] 대기: 주기마다 감지 거리 안 가장 가까운 적을 찾는다
        private void TickIdle()
        {
            if (Time.time < _nextThinkAt) return;
            _nextThinkAt = Time.time + _thinkInterval;
            var found = FindNextTarget();
            if (found == null)
            {
                if (Following) FollowOwner(); // 싸울 상대가 없으면 주인 곁에서 따라다닌다
                else if (_holding && FlatDistance(transform.position, _holdSpot) > HoldArriveDistance) MoveTo(_holdSpot);
                return;
            }
            SetTarget(found);
            Fire(Trigger.TargetFound);
        }

        // [서버] 추격: 대상 쪽으로 걷다가 전투 거리에 들면 전투
        private void TickChase()
        {
            KeepCompanionTarget();
            if (ShouldGiveUp()) { Fire(Trigger.GiveUp); return; }
            float distance = DistanceToTarget();
            if (_active.ReserveAttackSeat) ReserveToken(); // 보스: 쫓기 시작할 때부터 자리를 차지한다
            if (distance <= _active.EngageRange) { Fire(Trigger.InRange); return; }
            // 붙기 전이라도 지금 거리에서 닿는 공격(도미노 장판 등)이 준비됐으면 멈춰 서서 쓴다
            if (Time.time >= _nextAttackAt && _active.HasCandidate(distance, Time.time, _readyAt)) { Fire(Trigger.InRange); return; }
            // 순번표 자리가 없으면 공격 거리까지 붙지 않고 맴도는 거리에서 전투로 들어가 둘레를 돈다
            if (_active.UseAttackToken && distance <= _active.WaitRadius && !TryAcquireToken()) { Fire(Trigger.InRange); return; }
            if (Time.time < _nextThinkAt) return;
            _nextThinkAt = Time.time + _thinkInterval;
            MoveTo(_target.position);
        }

        // [서버] 전투: 대상을 바라보고, 순번표를 받았으면 표에서 고른 행동을 쓴다
        private void TickCombat()
        {
            KeepCompanionTarget();
            if (ShouldGiveUp()) { Fire(Trigger.GiveUp); return; }
            float distance = DistanceToTarget();

            if (_active.ReserveAttackSeat) ReserveToken(); // 보스: 기다리지 않고 자리만 차지한다

            // 순번표 자리가 없으면 대상을 바라보며 둘레를 옆걸음으로 돈다 (S5-4)
            if (_active.UseAttackToken && !TryAcquireToken())
            {
                if (distance > _active.WaitRadius + WaitLeaveMargin) { Fire(Trigger.OutOfRange); return; }
                Circle(distance);
                return;
            }
            if (_waiting) StopWaiting(); // 자리가 났다 → 맴돌기 끝, 공격하러 붙는다

            if (distance > _active.MaxReach) { Fire(Trigger.OutOfRange); return; }

            Face(_target.position, _active.TurnSpeed * Time.deltaTime);
            int row = Time.time >= _nextAttackAt ? _active.Pick(distance, Time.time, _readyAt) : -1;
            if (row < 0)
            {
                // 쓸 게 없는 동안 대상이 너무 가까우면 뒷걸음질로 거리를 벌린다 (원거리: 쏘고 → 물러나고 → 쏘고)
                if (_active.KeepAwayRange > 0f && distance < _active.KeepAwayRange) { BackOff(); return; }
                StopBackOff();
                // 쉬는 시간이 끝났는데도 쓸 줄이 없고 가장 가까운 공격 거리보다 멀면 더 붙는다 (아니면 쿨타임을 기다린다)
                if (Time.time >= _nextAttackAt && distance > _active.EngageRange) Fire(Trigger.OutOfRange);
                return;
            }

            StopBackOff();
            Face(_target.position, 360f); // 휘두르는 순간엔 정확히 바라본다
            var entry = _active.Rows[row];
            if (_runner.ServerTryStart(entry.ActionIndex, _target.position, _target))
            {
                _readyAt[row] = Time.time + entry.Cooldown;
                _attacked = true;
            }
        }

        // [서버] 복귀: 제자리에 닿으면 대기
        private void TickReturn()
        {
            if (_returningToOwner)
            {
                if (_holding)
                {
                    if (FlatDistance(transform.position, _holdSpot) <= HoldArriveDistance) Fire(Trigger.ArrivedHome);
                    else if (Time.time >= _nextThinkAt) { _nextThinkAt = Time.time + _thinkInterval; MoveTo(_holdSpot); }
                    return;
                }
                if (!Owned) { Fire(Trigger.ArrivedHome); return; }
                if (FlatDistance(transform.position, _owner.position) <= _followDistance) { Fire(Trigger.ArrivedHome); return; }
                if (Time.time < _nextThinkAt) return;
                _nextThinkAt = Time.time + _thinkInterval;
                FollowOwner();
                return;
            }
            if (_agent.pathPending) return;
            if (_agent.remainingDistance <= ArriveDistance) Fire(Trigger.ArrivedHome);
        }

        #endregion

        #region 보스 페이즈 (D8)

        // [서버] HP 비율이 다음 페이즈 경계를 넘었으면 그 페이즈로 (한 번에 여러 칸 넘으면 마지막 칸으로). 되돌아가지는 않는다
        private void CheckPhase()
        {
            if (_phases.Count == 0 || Current == State.Return || _health.MaxHP <= 0f) return;
            float ratio = _health.CurrentHP / _health.MaxHP;
            int next = _phaseIndex;
            for (int i = _phaseIndex; i < _phases.Count; i++)
                if (ratio <= _phases[i].HpBelow) next = i + 1;
            if (next != _phaseIndex) EnterPhase(next);
        }

        // [서버] 페이즈 index로 들어선다: 표를 바꾸고, 들어서는 행동이 있으면 하던 행동을 끊고 쓴다
        private void EnterPhase(int index)
        {
            _phaseIndex = index;
            _syncedPhase = index;
            var phase = _phases[index - 1];
            SetActiveTable(phase.Table != null ? phase.Table : _table);
            if (_logTransitions) Debug.Log($"[CombatAIBrain] {name}: 페이즈 {index + 1} (HP {_health.CurrentHP:0}/{_health.MaxHP:0})");

            if (phase.EnterActionIndex < 0) return;
            _runner.ServerInterrupt();
            // 조준 지점 = 자기 자리 (포효·충격파처럼 자기 둘레에 쓰는 행동)
            _runner.ServerTryStart(phase.EnterActionIndex, transform.position, _target);
        }

        // [서버] 첫 페이즈로 되돌린다 (복귀해 체력이 다 찼을 때·부활했을 때)
        private void ResetPhase()
        {
            if (_phaseIndex == 0) return;
            _phaseIndex = 0;
            _syncedPhase = 0;
            SetActiveTable(_table);
        }

        // [서버] 쓰는 표를 바꾼다: 쿨타임 기록을 새로 만들고, 맴돌기·뒷걸음을 멈춘 뒤 새 표의 걷는 속도로
        private void SetActiveTable(CombatAITableSO table)
        {
            StopWaiting();
            StopBackOff();
            _active = table;
            _readyAt = new float[table.Rows.Count];
            if (Current != State.Return) SetSpeed(table.MoveSpeed);
        }

        #endregion

        #region 맴돌기 (순번표 대기)

        // [서버] 대상을 바라보며 맴도는 반지름을 유지하고 옆으로 돈다. 방향은 몇 초마다 무작위로 다시 고른다
        private void Circle(float distance)
        {
            if (!_waiting)
            {
                _waiting = true;
                SetSpeed(_active.CircleSpeed);
                _circleFlipAt = 0f;
            }
            Face(_target.position, _active.TurnSpeed * Time.deltaTime);

            if (Time.time >= _circleFlipAt)
            {
                _circleSign = Random.value < 0.5f ? -1 : 1;
                _circleFlipAt = Time.time + Random.Range(1.5f, 3.5f);
            }
            if (Time.time < _nextThinkAt) return;
            _nextThinkAt = Time.time + _thinkInterval;

            var radial = transform.position - _target.position;
            radial.y = 0f;
            radial = radial.sqrMagnitude > 0.01f ? radial.normalized : -_target.forward;
            var tangent = Vector3.Cross(Vector3.up, radial) * _circleSign;
            float pushOut = Mathf.Clamp(_active.WaitRadius - distance, -1f, 1f); // 가까우면 물러나고 멀면 다가간다
            MoveTo(transform.position + tangent * CircleStep + radial * pushOut);
        }

        // [서버] 맴돌기를 그만둔다 (멈춰 서고 걷는 속도로 되돌림)
        private void StopWaiting()
        {
            if (!_waiting) return;
            _waiting = false;
            Halt();
            SetSpeed(_active.MoveSpeed);
        }

        // [서버] 대상을 바라본 채 대상 반대쪽으로 뒷걸음질한다 (원거리 몬스터의 거리 유지)
        private void BackOff()
        {
            if (!_backingOff)
            {
                _backingOff = true;
                SetSpeed(_active.BackOffSpeed);
                _nextThinkAt = 0f;
            }
            if (Time.time < _nextThinkAt) return;
            _nextThinkAt = Time.time + _thinkInterval;

            var away = transform.position - _target.position;
            away.y = 0f;
            away = away.sqrMagnitude > 0.01f ? away.normalized : -transform.forward;
            MoveTo(PickBackOffPoint(away));
        }

        // [서버] 물러날 지점: 정반대 → 대각선 → 옆 순으로 길찾기 바닥이 이어진 쪽을 고른다 (벽·바닥 끝에 몰리면 옆으로 빠진다)
        private Vector3 PickBackOffPoint(Vector3 away)
        {
            var from = transform.position;
            var best = from;
            float bestReach = 0f;
            foreach (float angle in BackOffAngles)
            {
                var dir = Quaternion.AngleAxis(angle * _circleSign, Vector3.up) * away;
                var to = from + dir * BackOffProbe;
                float reach = NavMesh.Raycast(from, to, out var hit, NavMesh.AllAreas) ? hit.distance : BackOffProbe;
                if (reach >= BackOffProbe - 0.01f) return from + dir * CircleStep; // 막힘 없음 → 이 방향
                if (reach > bestReach) { bestReach = reach; best = from + dir * Mathf.Min(reach, CircleStep); }
            }
            if (bestReach < 0.3f) _circleSign = -_circleSign; // 어디로도 못 빠지면 다음엔 반대쪽부터 본다
            return best;
        }

        // [서버] 뒷걸음질을 그만둔다
        private void StopBackOff()
        {
            if (!_backingOff) return;
            _backingOff = false;
            Halt();
            SetSpeed(_active.MoveSpeed);
        }

        #endregion

        #region 컴패니언 (주인 따라다니기)

        // [서버] 주인을 정한다 (이전 주인 구독은 풀고, 새 주인이 맞을 때마다 때린 적을 알아 두도록 구독)
        [Server]
        public void ServerSetOwner(Transform owner)
        {
            if (_ownerHealth != null) _ownerHealth.OnDamagedWithAttacker -= HandleOwnerDamaged;
            _owner = owner;
            _ownerHealth = owner != null ? owner.GetComponentInParent<Health>() : null;
            if (_ownerHealth != null) _ownerHealth.OnDamagedWithAttacker += HandleOwnerDamaged;
            _assistTarget = null;
        }

        // [서버] 대기시키기 / 다시 따라오게 하기. 대기 중에도 가까운 적과는 싸우고, 끝나면 대기 자리로 돌아온다
        [Server]
        public void ServerSetHold(bool hold)
        {
            if (_holding == hold) return;
            _holding = hold;
            _nextThinkAt = 0f;
            if (!hold)
            {
                // 싸우던 중이면 싸움을 접고 주인에게 돌아간다
                if (Current == State.Chase || Current == State.Combat) Fire(Trigger.GiveUp);
                return;
            }
            _holdSpot = transform.position;
            if (Current == State.Idle || Current == State.Return) Halt();
        }

        // [서버] 대상을 잊고 대기 상태부터 다시 (다른 구역으로 옮겨진 뒤·되살아난 뒤). 대기 중이었으면 새 자리에서 대기
        [Server]
        public void ServerForgetTarget()
        {
            if (_sm == null) return;
            var previous = Current;
            StopWaiting();
            StopBackOff();
            SetTarget(null);
            _assistTarget = null;
            _switchCandidate = null;
            _returningToOwner = false;
            _holdSpot = transform.position;
            _wasBusy = false;
            _nextThinkAt = 0f;
            if (_agent.enabled && _agent.isOnNavMesh) { _agent.ResetPath(); _agent.updateRotation = true; }
            BuildStateMachine();
            // BuildStateMachine()은 OnTransitioned를 타지 않고 바로 Idle로 교체하므로,
            // Chase/Combat 중 포탈·낙하·리스폰으로 리셋되면 CompanionHealth._isInCombat이 true에 고착된다.
            if (previous != State.Idle) StateChanged?.Invoke(State.Idle);
        }

        // [서버] 지금 노릴 만한 적: 따라다니는 컴패니언은 주인 기준, 그 밖(몬스터·대기 중 컴패니언)은 내 주변
        private Transform FindNextTarget() => Following ? FindAssistTarget() : FindNearestEnemy(_active.DetectRange);

        // [서버] 컴패니언: 대상이 쓰러지면 바로 다음 적, 따라다니는 중이면 주인이 때리는 적으로 갈아타기
        private void KeepCompanionTarget()
        {
            if (!_followOwner) return;
            RetargetIfInvalid();
            if (Following) ConsiderSwitchToOwnerTarget();
        }

        // [서버] 주인이 맞았다: 때린 쪽이 우리가 싸울 수 있는 대상 레이어면 잠깐 '주인의 적'으로 기억
        private void HandleOwnerDamaged(float hp, GameObject attacker)
        {
            if (attacker == null || _runner.Profile == null) return;
            if ((_runner.Profile.TargetLayers.value & (1 << attacker.layer)) == 0) return;
            _assistTarget = attacker.transform;
            _assistUntil = Time.time + _assistWindow;
        }

        // [서버] 도울 적: ① 주인을 방금 때린 적 ② 주인이 최근 때린 적 ③ 주인 곁 가장 가까운 적 (감지 거리는 주인 기준)
        private Transform FindAssistTarget()
        {
            if (_runner.Profile == null || !Owned) return null;
            if (_assistTarget != null && Time.time < _assistUntil && SameRoom(_assistTarget) && IsLiveEnemy(_assistTarget.GetComponentInParent<Health>())
                && FlatDistance(_owner.position, _assistTarget.position) <= _active.DetectRange + 2f)
                return _assistTarget;

            var candidates = SphereAttackResolver.QueryCandidates(gameObject, _owner.position, _active.DetectRange, _runner.Profile.TargetLayers);
            Transform best = null;
            float bestScore = float.MaxValue;
            foreach (var c in candidates)
            {
                if (c is not Component comp || !SameRoom(comp)) continue;
                var health = comp.GetComponentInParent<Health>();
                if (!IsLiveEnemy(health)) continue;
                float score = (comp.transform.position - _owner.position).sqrMagnitude;
                bool ownerHit = health.LastAttacker != null && health.LastAttacker.transform.root == _owner.root
                                && Time.time - health.LastDamagedAt <= _assistWindow;
                if (ownerHit) score -= 10000f; // 주인이 때리는 적이 가장 우선
                if (score < bestScore) { bestScore = score; best = comp.transform; }
            }
            return best;
        }

        // 살아 있고 맞을 수 있는 적인가
        private static bool IsLiveEnemy(Health health) => health != null && !health.IsDead && health.IsTargetable;

        // [서버] 대상이 죽었거나 사라졌으면 바로 다음 적을 찾는다 (복귀하지 않고 이어서 싸운다)
        private void RetargetIfInvalid()
        {
            bool invalid = _target == null || !_target.gameObject.activeInHierarchy
                           || (_targetHealth != null && (_targetHealth.IsDead || !_targetHealth.IsTargetable));
            if (!invalid) return;
            var next = FindNextTarget();
            if (next != null) SetTarget(next);
        }

        // [서버] 주인이 지금 때리고 있는 적이 내 대상이 아닌 채로 2초 넘게 이어지면 그쪽으로 갈아탄다 (번갈아 때려도 왔다 갔다 하지 않게)
        private void ConsiderSwitchToOwnerTarget()
        {
            if (Time.time < _nextSwitchCheckAt) return;
            _nextSwitchCheckAt = Time.time + _thinkInterval;

            var hit = FindOwnerHitEnemy();
            if (hit == null || hit == _targetHealth) { _switchCandidate = null; return; }
            if (hit != _switchCandidate) { _switchCandidate = hit; _switchSince = Time.time; return; }
            if (Time.time - _switchSince < SwitchToOwnerTargetDelay) return;

            _switchCandidate = null;
            SetTarget(hit.transform);
        }

        // [서버] 주인이 방금(1초 안) 때린 적 중 가장 최근에 맞은 적. 없으면 null
        private Health FindOwnerHitEnemy()
        {
            if (_runner.Profile == null || !Owned) return null;
            var candidates = SphereAttackResolver.QueryCandidates(gameObject, _owner.position, _active.DetectRange, _runner.Profile.TargetLayers);
            Health best = null;
            foreach (var c in candidates)
            {
                if (c is not Component comp || !SameRoom(comp)) continue;
                var health = comp.GetComponentInParent<Health>();
                if (!IsLiveEnemy(health) || health.LastAttacker == null || health.LastAttacker.transform.root != _owner.root) continue;
                if (Time.time - health.LastDamagedAt > OwnerHitFreshSeconds) continue;
                if (best == null || health.LastDamagedAt > best.LastDamagedAt) best = health;
            }
            return best;
        }

        // [서버] 주인 곁으로: 너무 멀면 순간이동, 멀면 달려서, 가까우면 걸어서, 안이면 멈춤
        private void FollowOwner()
        {
            float distance = FlatDistance(transform.position, _owner.position);
            if (distance > _warpDistance) { WarpNearOwner(); return; }
            if (distance <= _followDistance) { Halt(); return; }

            _agent.updateRotation = true;
            SetSpeed(distance > _catchUpDistance ? _active.MoveSpeed * _active.ReturnSpeedScale : _active.MoveSpeed);
            var fromOwner = transform.position - _owner.position;
            fromOwner.y = 0f;
            fromOwner = fromOwner.sqrMagnitude > 0.01f ? fromOwner.normalized : -_owner.forward;
            MoveTo(_owner.position + fromOwner * (_followDistance * 0.7f)); // 주인 쪽으로 오되 딱 붙지는 않는다
        }

        // [서버] 주인 곁 걸을 수 있는 바닥으로 순간이동 (다른 화면은 보간 없이 바로 옮겨지도록 알린다)
        private void WarpNearOwner()
        {
            var around = Random.insideUnitCircle.normalized * (_followDistance * 0.7f);
            var wanted = _owner.position + new Vector3(around.x, 0f, around.y);
            if (!NavMesh.SamplePosition(wanted, out var hit, 3f, NavMesh.AllAreas)) return; // 주인 곁에 걸을 바닥이 없으면 옮기지 않는다
            _agent.Warp(hit.position);
            if (TryGetComponent(out NetworkTransformBase net)) net.ServerTeleport(transform.position, transform.rotation);
            Halt();
        }

        // [서버] 죽었다 살아나기 직전에 불린다: 주인과 멀면 주인 곁에서, 가까우면 그 자리에서 살아난다
        [Server]
        public void ServerPlaceForRevive()
        {
            if (!Owned) return;
            if (FlatDistance(transform.position, _owner.position) > _reviveInPlaceRange) WarpNearOwner();
        }

        #endregion

        #region 도움 함수

        // [서버] 대상을 놓칠까: 대상이 없거나 죽었거나 너무 멀거나, 내가 제자리에서 너무 끌려왔다
        private bool ShouldGiveUp()
        {
            if (_target == null || !_target.gameObject.activeInHierarchy) return true;
            if (_targetHealth != null && (_targetHealth.IsDead || !_targetHealth.IsTargetable)) return true;
            if (DistanceToTarget() > _active.LoseRange) return true;
            // 컴패니언은 주인에게서, 일반 몬스터는 제자리에서 너무 끌려왔나
            var anchor = Following ? _owner.position : _followOwner && _holding ? _holdSpot : _home;
            return FlatDistance(transform.position, anchor) > _active.LeashRange;
        }

        // 같은 방에 있는가 — 던전은 방마다 같은 좌표에 겹쳐 있어, 안 거르면 남의 방 사람을 쫓는다.
        // 컴패니언은 씬도 같아야 한다 (필드와 던전 좌표가 겹쳐, 안 거르면 다른 씬 몬스터에게 달려간다)
        private bool SameRoom(Component other) => MySecondWorld.Network.MatchScope.Same(gameObject, other.gameObject)
                                                  && (!_followOwner || other.gameObject.scene == gameObject.scene);

        // [서버] 감지 거리 안 가장 가까운 적 (진영·레이어는 행동 설정의 대상 레이어로 거른다)
        private Transform FindNearestEnemy(float range)
        {
            if (_runner.Profile == null) return null;
            var candidates = SphereAttackResolver.QueryCandidates(gameObject, transform.position, range, _runner.Profile.TargetLayers);
            Transform nearest = null;
            float best = float.MaxValue;
            foreach (var c in candidates)
            {
                if (c is not Component comp || !SameRoom(comp)) continue;
                float d = (comp.transform.position - transform.position).sqrMagnitude;
                if (d < best) { best = d; nearest = comp.transform; }
            }
            return nearest;
        }

        // [서버] 맞았을 때: 쉬고 있었으면 때린 쪽을 쫓는다
        private void HandleDamaged(float hp, GameObject attacker)
        {
            if (_sm == null || attacker == null || Current != State.Idle) return;
            SetTarget(attacker.transform);
            Fire(Trigger.TargetFound);
        }

        // [서버] 대상을 바꾼다 (바꾸면 순번표는 반납)
        private void SetTarget(Transform target)
        {
            if (_target == target) return;
            ReleaseToken();
            _target = target;
            _targetHealth = target != null ? target.GetComponentInParent<Health>() : null;
        }

        // 대상까지의 수평 거리
        private float DistanceToTarget() => _target == null ? float.MaxValue : FlatDistance(transform.position, _target.position);

        // 두 점의 수평 거리
        private static float FlatDistance(Vector3 a, Vector3 b)
        {
            a.y = 0f; b.y = 0f;
            return Vector3.Distance(a, b);
        }

        // [서버] point 쪽으로 최대 maxDegrees만큼 돈다
        private void Face(Vector3 point, float maxDegrees)
        {
            var flat = point - transform.position;
            flat.y = 0f;
            if (flat.sqrMagnitude < 0.0001f) return;
            transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(flat), maxDegrees);
        }

        // [서버] 길찾기로 destination에 간다
        private void MoveTo(Vector3 destination)
        {
            if (!_agent.isOnNavMesh) return;
            _agent.isStopped = false;
            _agent.SetDestination(destination);
        }

        // [서버] 그 자리에 선다
        private void Halt()
        {
            if (!_agent.enabled || !_agent.isOnNavMesh) return;
            _agent.isStopped = true;
            _agent.velocity = Vector3.zero;
        }

        // [서버] 걷는 속도·옆걸음을 애니메이터에 (서버가 애니메이터 권한자, NetworkAnimator가 퍼뜨린다)
        // 맴도는 동안은 4단계의 8방향 옆걸음(Strafe + 몸 기준 속도 MoveX/MoveY)을 쓴다
        private void UpdateAnimation()
        {
            if (!_hasSpeedParam || !_agent.enabled) return;
            var velocity = _agent.velocity;
            _animator.SetFloat(SpeedParam, velocity.magnitude, 0.1f, Time.deltaTime);
            if (!_hasStrafeParams) return;

            bool strafe = _waiting || _backingOff; // 대상을 바라보며 옆·뒤로 걷는 동안
            if (_animator.GetBool(StrafeParam) != strafe) _animator.SetBool(StrafeParam, strafe);
            var local = transform.InverseTransformDirection(velocity);
            _animator.SetFloat(MoveXParam, local.x, 0.1f, Time.deltaTime);
            _animator.SetFloat(MoveYParam, local.z, 0.1f, Time.deltaTime);
        }

        #endregion

        #region 공격 순번표 (S5-4)

        // 이 대상과 아직 싸우는 중인가 (토큰 회수 판단)
        public bool IsEngaging(Transform target) =>
            isActiveAndEnabled && !_health.IsDead && _target == target &&
            (Current == State.Chase || Current == State.Combat);

        // [서버] 대상의 순번표에서 자리를 받는다
        private bool TryAcquireToken() => Time.time >= _tokenRetryAt && TargetPool().TryAcquire(this);

        // [서버] 공격을 마쳤다: 기다리는 몬스터가 있으면 순번표를 넘기고 잠깐 빠진다 (보스는 자리를 유지)
        private void PassToken()
        {
            if (!_active.UseAttackToken || _active.ReserveAttackSeat || _target == null) return;
            if (_target.TryGetComponent(out AttackTokenPool pool) && pool.TryPass(this))
                _tokenRetryAt = Time.time + TokenRetryDelay;
        }

        // [서버] 대상의 순번표에서 자리 하나를 차지한다 (기다리지 않는 보스용)
        private void ReserveToken() => TargetPool().Reserve(this);

        // [서버] 대상의 순번표 (없으면 붙인다)
        private AttackTokenPool TargetPool()
        {
            if (!_target.TryGetComponent(out AttackTokenPool pool))
                pool = _target.gameObject.AddComponent<AttackTokenPool>();
            return pool;
        }

        // [서버] 자리를 돌려준다
        private void ReleaseToken()
        {
            if (_target != null && _target.TryGetComponent(out AttackTokenPool pool))
                pool.Release(this);
        }

        #endregion
    }
}
