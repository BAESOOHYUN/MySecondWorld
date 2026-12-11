using Mirror;
using MySecondWorld.Combat.Monster;
using Stateless;
using UnityEngine;
using UnityEngine.AI;

namespace MySecondWorld.Combat.AI
{
    // 복귀했을 때 체력을 가득 채워 주는 체력 동기화 (SandboxActorHealth, 이후 몬스터 체력)
    public interface IServerHealthRestore
    {
        // [서버] 살아 있으면 체력을 가득 채운다
        void ServerRestoreFull();
    }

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
            [Tooltip("HP 비율(0~1)이 이 값 이하로 떨어지면 이 페이즈. 위에서부터 큰 값 → 작은 값 순서로")]
            [Range(0f, 1f)] [SerializeField] private float _hpBelow = 0.5f;
            [Tooltip("이 페이즈에서 쓰는 표 (이동 속도·공격 간격도 표마다 다르게)")]
            [SerializeField] private CombatAITableSO _table;
            [Tooltip("들어설 때 하던 행동을 끊고 바로 쓸 행동 번호 (-1 = 없음). 예: 무적 포효")]
            [SerializeField] private int _enterActionIndex = -1;

            public float HpBelow => _hpBelow;
            public CombatAITableSO Table => _table;
            public int EnterActionIndex => _enterActionIndex;
        }

        [Tooltip("기본 표 (보스면 첫 페이즈)")]
        [SerializeField] private CombatAITableSO _table;
        [Tooltip("보스 페이즈. 비워 두면 일반 몬스터")]
        [SerializeField] private System.Collections.Generic.List<Phase> _phases = new();
        [Tooltip("대기 중 주변을 살피는 간격(초)")]
        [Min(0.05f)] [SerializeField] private float _thinkInterval = 0.2f;
        [Tooltip("상태가 바뀔 때마다 콘솔에 남긴다 (시험용)")]
        [SerializeField] private bool _logTransitions;

        // [서버] 모든 AI 멈춤 (시험 씬 P키)
        public static bool Paused { get; set; }

        // Domain Reload를 꺼 둔 에디터에서 플레이를 다시 시작하면 static 값이 남으므로 매번 되돌린다
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Paused = false;

        private const float ArriveDistance = 0.3f;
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
        private Health _health;
        private Animator _animator;
        private bool _hasSpeedParam;
        private bool _hasStrafeParams;
        private IServerHealthRestore _restore;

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
        private bool _backingOff;       // 대상이 너무 가까워 뒷걸음질하는 중
        private int _circleSign = 1;    // 맴도는 방향 (+1 = 오른쪽, -1 = 왼쪽)
        private float _circleFlipAt;    // 이 시각이 되면 맴도는 방향을 다시 고른다
        private CombatAITableSO _active; // 지금 쓰는 표 (페이즈마다 바뀐다)
        private int _phaseIndex;        // 0 = 기본 표, n = _phases[n-1]

        // 모든 화면에 알리는 페이즈 번호 (보스 HP바 표시용)
        [SyncVar] private int _syncedPhase;

        // 지금 상태 (시험·디버그용, 서버에서만 의미 있음)
        public State Current => _sm?.State ?? State.Idle;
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

        // 부품을 찾아 둔다. 길찾기는 서버만 하므로 일단 꺼 둔다
        private void Awake()
        {
            _runner = GetComponent<ActionRunner>();
            _agent = GetComponent<NavMeshAgent>();
            _health = GetComponent<Health>();
            _restore = GetComponent<IServerHealthRestore>();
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
            _agent.speed = _active.MoveSpeed;
            _agent.Warp(_home);
            _health.OnDamagedWithAttacker += HandleDamaged;
            BuildStateMachine();
        }

        // [서버] 디스폰: 구독 해제·토큰 반납
        public override void OnStopServer()
        {
            _health.OnDamagedWithAttacker -= HandleDamaged;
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
            _agent.speed = _active.MoveSpeed;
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
            ReleaseToken();
        }

        // [서버] 복귀: 대상을 놓고, 맞지 않게 하고, 빠르게 제자리로 (S5-3)
        private void EnterReturn()
        {
            SetTarget(null);
            _health.SetTargetable(false);
            _agent.updateRotation = true;
            _agent.speed = _active.MoveSpeed * _active.ReturnSpeedScale;
            MoveTo(_home);
        }

        // [서버] 복귀 끝: 다시 맞을 수 있게, 속도·방향 되돌리고 체력 가득
        private void ExitReturn()
        {
            ResetPhase(); // 체력을 다 채우니 첫 페이즈부터 다시 (속도도 첫 표 기준으로 바로 아래에서)
            _agent.speed = _active.MoveSpeed;
            _health.SetTargetable(true);
            transform.rotation = _homeRotation;
            _restore?.ServerRestoreFull();
        }

        // [서버] 사망: 멈추고 대상을 놓는다 (부활은 체력 쪽이 하고, 살아나면 대기로)
        private void EnterDead()
        {
            Halt();
            SetTarget(null);
        }

        #endregion

        #region 매 프레임 (서버)

        // [서버] 지금 상태의 일을 한다
        [ServerCallback]
        private void Update()
        {
            if (_sm == null) return;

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
            var found = FindNearestEnemy(_active.DetectRange);
            if (found == null) return;
            SetTarget(found);
            Fire(Trigger.TargetFound);
        }

        // [서버] 추격: 대상 쪽으로 걷다가 전투 거리에 들면 전투
        private void TickChase()
        {
            if (ShouldGiveUp()) { Fire(Trigger.GiveUp); return; }
            float distance = DistanceToTarget();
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
            if (ShouldGiveUp()) { Fire(Trigger.GiveUp); return; }
            float distance = DistanceToTarget();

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
                _readyAt[row] = Time.time + entry.Cooldown;
        }

        // [서버] 복귀: 제자리에 닿으면 대기
        private void TickReturn()
        {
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
            if (Current != State.Return) _agent.speed = table.MoveSpeed;
        }

        #endregion

        #region 맴돌기 (순번표 대기)

        // [서버] 대상을 바라보며 맴도는 반지름을 유지하고 옆으로 돈다. 방향은 몇 초마다 무작위로 다시 고른다
        private void Circle(float distance)
        {
            if (!_waiting)
            {
                _waiting = true;
                _agent.speed = _active.CircleSpeed;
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
            _agent.speed = _active.MoveSpeed;
        }

        // [서버] 대상을 바라본 채 대상 반대쪽으로 뒷걸음질한다 (원거리 몬스터의 거리 유지)
        private void BackOff()
        {
            if (!_backingOff)
            {
                _backingOff = true;
                _agent.speed = _active.BackOffSpeed;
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
            _agent.speed = _active.MoveSpeed;
        }

        #endregion

        #region 도움 함수

        // [서버] 대상을 놓칠까: 대상이 없거나 죽었거나 너무 멀거나, 내가 제자리에서 너무 끌려왔다
        private bool ShouldGiveUp()
        {
            if (_target == null || !_target.gameObject.activeInHierarchy) return true;
            if (_targetHealth != null && (_targetHealth.IsDead || !_targetHealth.IsTargetable)) return true;
            if (DistanceToTarget() > _active.LoseRange) return true;
            return FlatDistance(transform.position, _home) > _active.LeashRange;
        }

        // [서버] 감지 거리 안 가장 가까운 적 (진영·레이어는 행동 설정의 대상 레이어로 거른다)
        private Transform FindNearestEnemy(float range)
        {
            if (_runner.Profile == null) return null;
            var candidates = SphereAttackResolver.QueryCandidates(gameObject, transform.position, range, _runner.Profile.TargetLayers);
            Transform nearest = null;
            float best = float.MaxValue;
            foreach (var c in candidates)
            {
                if (c is not Component comp) continue;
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
        private bool TryAcquireToken()
        {
            if (!_target.TryGetComponent(out AttackTokenPool pool))
                pool = _target.gameObject.AddComponent<AttackTokenPool>();
            return pool.TryAcquire(this);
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
