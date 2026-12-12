using Mirror;
using MySecondWorld.Combat.Monster;
using UnityEngine;

namespace MySecondWorld.Combat.Sandbox
{
    // 전투 시험용 씬 전용 허수아비 공격 (2026-12-11 전투 개편).
    // [서버] 일정 간격으로 사거리 안 가장 가까운 대상을 바라보고 행동 번호 _actionIndex를 쓴다.
    // 플레이어 쪽의 피격 반응·무적(구르기)·안 끊김 구간을 시험하려고 둔다. 5단계에서 진짜 AI로 대체.
    // ※ 허수아비 스킬의 효과 클립은 '판정 기준 = AimPoint'로 둘 것 (CasterFront는 아직 Monster 레이어만 찾는다)
    [RequireComponent(typeof(ActionRunner))]
    public class SandboxDummyAttacker : NetworkBehaviour, IAttackTokenHolder
    {
        [Tooltip("공격 간격(초)")]
        [Min(0.2f)] [SerializeField] private float _interval = 2.5f;
        [Tooltip("이 거리(m) 안에 대상이 있을 때만 공격")]
        [Min(0.5f)] [SerializeField] private float _range = 3f;
        [Tooltip("ActionProfile의 행동 목록 번호")]
        [Min(0)] [SerializeField] private int _actionIndex;
        [Tooltip("강한 공격(예고 장판 있음)의 행동 목록 번호. -1이면 안 쓴다 (2026-12-11 3단계 예고 장판 시험)")]
        [SerializeField] private int _heavyActionIndex = -1;
        [Tooltip("몇 번째 공격마다 강한 공격을 쓸지 (2 = 약·강 번갈아)")]
        [Min(1)] [SerializeField] private int _heavyEvery = 2;

        // [서버] 시험 씬 전체 허수아비 공격 멈춤 (P키, 2026-12-11 F2: 내 스킬을 볼 때 허수아비 공격이 섞여 헷갈리지 않게)
        public static bool Paused { get; set; }

        // Domain Reload를 꺼 둔 에디터에서 플레이를 다시 시작하면 static 값이 남으므로 매번 되돌린다
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Paused = false;

        private ActionRunner _runner;
        private float _nextAttackAt;
        private int _attackCount;
        private Health _health;
        private Transform _target; // 지금 순번표 자리를 쓰는 상대

        // 실행기·체력을 찾아 둔다
        private void Awake()
        {
            _runner = GetComponent<ActionRunner>();
            _health = GetComponent<Health>();
        }

        // 순번표 회수 판단: 살아 있고, 멈추지 않았고, 그 상대가 아직 사거리 근처에 있는가 (여유 1m = 판정은 몸 가장자리, 여기는 중심 거리)
        public bool IsEngaging(Transform target) =>
            isActiveAndEnabled && !Paused && !_health.IsDead && _target == target &&
            Vector3.Distance(transform.position, target.position) <= _range + 1f;

        // [서버] 간격마다 가까운 대상에게 공격을 시도한다
        [ServerCallback]
        private void Update()
        {
            if (Paused || Time.time < _nextAttackAt || _runner.Profile == null) return;
            _nextAttackAt = Time.time + _interval;

            var candidates = SphereAttackResolver.QueryCandidates(gameObject, transform.position, _range, _runner.Profile.TargetLayers);
            Transform nearest = null;
            float best = float.MaxValue;
            foreach (var c in candidates)
            {
                if (c is not Component comp) continue;
                float d = (comp.transform.position - transform.position).sqrMagnitude;
                if (d < best) { best = d; nearest = comp.transform; }
            }
            if (nearest == null || _health.IsDead) return;

            // 몬스터들과 같은 순번표를 쓴다: 자리가 없으면 이번 차례는 건너뛴다 (2026-12-12)
            if (_target != nearest)
            {
                if (_target != null && _target.TryGetComponent(out AttackTokenPool old)) old.Release(this);
                _target = nearest;
            }
            if (!nearest.TryGetComponent(out AttackTokenPool pool)) pool = nearest.gameObject.AddComponent<AttackTokenPool>();
            if (!pool.TryAcquire(this)) return;
            _attackCount++;

            var flat = nearest.position - transform.position;
            flat.y = 0f;
            if (flat.sqrMagnitude > 0.01f) transform.rotation = Quaternion.LookRotation(flat);
            _runner.ServerTryStart(NextActionIndex(), nearest.position, nearest);
        }

        // 이번에 쓸 행동 번호: 강한 공격이 설정돼 있으면 _heavyEvery번째마다 강한 공격, 나머지는 약한 공격
        private int NextActionIndex()
            => _heavyActionIndex >= 0 && _attackCount % _heavyEvery == 0 ? _heavyActionIndex : _actionIndex;
    }
}
