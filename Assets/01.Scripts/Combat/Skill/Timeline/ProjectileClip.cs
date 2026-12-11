using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using Mirror;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // 소환체 쏘는 방식 (2026-12-11 툴 재정비 S3-17: 화살비 클립을 소환체의 한 방식으로 합침)
    public enum ProjectileLaunch
    {
        [InspectorName("앞으로 쏘기")] Forward,          // 시전자 앞에서 겨눈 쪽으로 (화살·마법탄). 맞으면 '타격 시 타임라인'
        [InspectorName("하늘에서 떨어뜨리기")] FromSky,  // 조준 지점 원 안에 위에서 여러 개 (화살비·운석). 보여주기만 — 피해는 타격 클립이 준다
    }

    // 소환체 클립 — 날아가는 물체 (2026-12-11 전투 개편 2단계, 결정 D4·S2-1).
    // 그 시각에 시전자 앞에서 물체(화살 등)를 쏘고, 맞으면 '맞았을 때 타임라인'(_onHit)을 그 대상에게 실행한다.
    //   서버(IsJudge): 판정용 화살을 날려 실제로 맞는 순간을 기다린 뒤 _onHit을 돌린다 (네트워크 객체를 만들지 않는다)
    //   각 화면: 같은 화살을 보여주기만 한다. 유도 대상의 몸에 닿으면 사라진다
    //   호스트: 서버 화살이 곧 보이는 화살이라 화면용은 따로 만들지 않는다
    // 기존 Projectile·ProjectileLauncher(풀·스윕 판정)를 그대로 쓴다. 장판·낙하물은 같은 틀로 나중에 종류를 늘린다.
    [Serializable]
    [SkillClipInfo("소환체", SkillClipRole.Spawn)]
    public class ProjectileClip : SkillClip
    {
        [FieldLabel("쏘는 방식")] [Tooltip("앞으로 쏘기 = 겨눈 쪽으로 한 발(맞으면 타격 시 타임라인) / 하늘에서 떨어뜨리기 = 조준 원 안에 여러 개(보여주기만, 피해는 같은 스킬의 타격 클립 여러 개로)")]
        [SerializeField] private ProjectileLaunch _launch = ProjectileLaunch.Forward;
        [FieldLabel("날릴 물체")] [Tooltip("날릴 물체. Projectile 컴포넌트가 붙은 프리팹 (예: Projectile_Arrow_01)")]
        [SerializeField] private GameObject _prefab;
        [FieldLabel("출발 위치")] [Tooltip("시전자 기준 출발 위치 (오른쪽 x, 위 y, 앞 z)")]
        [SerializeField] private Vector3 _spawnOffset = new(0f, 1.4f, 0.6f);
        [FieldLabel("속도(m/초)")] [Min(0.1f)] [SerializeField] private float _speed = 30f;
        [FieldLabel("사라지는 시간(초)")] [Tooltip("이 시간(초)이 지나도 못 맞히면 사라진다")]
        [Min(0.1f)] [SerializeField] private float _lifetime = 1.2f;
        [FieldLabel("판정 굵기(m)")] [Tooltip("판정 굵기(m)")]
        [Min(0.01f)] [SerializeField] private float _sweepRadius = 0.15f;
        [FieldLabel("유도 (초당 꺾는 각도)")] [Tooltip("타겟 쪽으로 초당 꺾이는 각도(도). 0 = 직선, 크면 반드시 맞음. 결정 S2-19: 살짝 유도")]
        [Min(0f)] [SerializeField] private float _homingTurnRate = 120f;
        [FieldLabel("좌우 각도(도)")] [Tooltip("겨눈 방향에서 좌우로 틀 각도(도, +는 오른쪽). 같은 시각에 각도만 다른 클립 여러 개 = 부채꼴 다발 사격 (2026-12-11 3단계)")]
        [SerializeField] private float _yawOffset;
        [FieldLabel("막히는 레이어")] [Tooltip("막히는 레이어 (벽·지형). 맞으면 피해 없이 사라진다")]
        [SerializeField] private LayerMask _blockMask;

        [Tooltip("타격 시 타임라인: 맞았을 때 그 대상에게 실행할 클립들 (보통 타격 클립 — 피해·피격 반응). 시각은 맞은 순간 기준. 앞으로 쏘기 전용")]
        [SerializeReference] private List<SkillClip> _onHit = new();

        [FieldLabel("개수")] [Header("하늘에서 떨어뜨리기 전용")]
        [Tooltip("떨어뜨릴 개수 (구간 동안 고르게 나눠 떨어진다)")]
        [Min(1)] [SerializeField] private int _skyCount = 24;
        [FieldLabel("떨어뜨리는 시간(초)")] [Tooltip("떨어뜨리는 구간 길이(초)")]
        [Min(0f)] [SerializeField] private float _skyDuration = 1.2f;
        [FieldLabel("높이(m)")] [Tooltip("출발 높이(m). 조준 지점 위에서 떨어진다")]
        [Min(1f)] [SerializeField] private float _skyHeight = 8f;
        [FieldLabel("기울기(m)")] [Tooltip("기울기(m). 출발점을 이만큼 시전자 쪽으로 당겨 비스듬히 꽂히게 한다")]
        [Min(0f)] [SerializeField] private float _skySlant = 2f;

        public override bool RunsOnBothSides => true;
        public override float Duration => _launch == ProjectileLaunch.FromSky ? _skyDuration : 0f;

        // 쏘는 방식 (툴이 칸을 골라 보여주는 데 쓴다)
        public ProjectileLaunch Launch => _launch;
        // 스킬 툴 미리보기가 소환체 비행을 그리는 데 쓴다 (2026-12-11 F8)
        public GameObject Prefab => _prefab;
        public Vector3 SpawnOffset => _spawnOffset;
        public float Speed => _speed;
        public float Lifetime => _lifetime;
        public float YawOffset => _yawOffset;
        public int SkyCount => _skyCount;
        public float SkyDuration => _skyDuration;
        public float SkyHeight => _skyHeight;
        public float SkySlant => _skySlant;
        // 타격 시 타임라인 (각 화면이 연출만 골라 재생할 때 읽는다)
        public IReadOnlyList<SkillClip> OnHit => _onHit;
        // 판정 굵기 — 타격 시 연출의 폭심지 반경으로도 쓴다
        public float SweepRadius => _sweepRadius;

        // 앞으로 쏘기: 시전자 앞에서 쏜다. 서버면 맞는 순간을 기다렸다가 _onHit을 실행한다.
        // 하늘에서 떨어뜨리기: 각 화면(호스트 포함)이 조준 원 안에 떨어뜨리기만 한다 — 서버 판정 없음
        public override void Execute(SkillContext ctx)
        {
            if (_prefab == null || ctx.Caster == null) return;
            if (_launch == ProjectileLaunch.FromSky)
            {
                if (!ctx.IsJudge && ctx.Epicenter.HasValue)
                    RainFromSky(ctx.Caster, ctx.Epicenter.Value, Mathf.Max(0.5f, ctx.SplashRadius)).Forget();
                return;
            }
            if (!ctx.IsJudge && NetworkServer.active) return; // 호스트: 서버 화살이 이미 보인다

            var caster = ctx.Caster.transform;
            var origin = caster.position + caster.rotation * _spawnOffset;
            var direction = AimPoint(ctx, origin) - origin;
            if (direction.sqrMagnitude < 0.0001f) direction = caster.forward;
            if (_yawOffset != 0f) direction = Quaternion.Euler(0f, _yawOffset, 0f) * direction;

            var request = new ProjectileRequest
            {
                Prefab = _prefab,
                Origin = origin,
                Direction = direction.normalized,
                Speed = _speed,
                SweepRadius = _sweepRadius,
                MaxLifetime = _lifetime,
                HitMask = ctx.IsJudge ? ctx.TargetLayers : (LayerMask)0,
                BlockMask = _blockMask,
                Owner = ctx.Caster,
                HomingTarget = ctx.Target,
                HomingTurnRateDegPerSec = _homingTurnRate,
                StopAtHomingTarget = !ctx.IsJudge,
            };
            var projectile = ProjectileLauncher.Launch(request, ctx.Caster.scene);
            if (ctx.IsJudge && projectile != null && _onHit.Count > 0)
                RunOnHitWhenResolved(projectile, ctx).Forget();
        }

        // 겨눌 곳: 타겟이 있으면 몸 중심, 없으면 조준 지점을 출발 높이로 (없으면 앞쪽 10m)
        private static Vector3 AimPoint(SkillContext ctx, Vector3 origin)
        {
            if (ctx.Target != null)
            {
                var monster = ctx.Target.GetComponentInParent<Monster.MonsterHealth>();
                return monster != null ? monster.BodyCenterWorld : ctx.Target.position + Vector3.up * 1.0f;
            }
            var point = ctx.Epicenter ?? origin + ctx.Caster.transform.forward * 10f;
            point.y = origin.y;
            return point;
        }

        // 하늘에서 하나씩 간격을 두고 원 안에 떨어뜨린다 (아무것도 맞히지 않음). 시전자가 사라지면(씬 전환·사망 정리) 멈춘다
        private async UniTaskVoid RainFromSky(GameObject caster, Vector3 center, float radius)
        {
            float interval = _skyCount > 1 ? _skyDuration / (_skyCount - 1) : 0f;
            var towardCaster = caster.transform.position - center;
            towardCaster.y = 0f;
            var back = towardCaster.sqrMagnitude > 0.01f ? towardCaster.normalized * _skySlant : Vector3.zero;

            for (int i = 0; i < _skyCount; i++)
            {
                if (caster == null) return;
                var p = UnityEngine.Random.insideUnitCircle * radius;
                var landing = center + new Vector3(p.x, 0f, p.y);
                var origin = landing + Vector3.up * _skyHeight + back;
                var travel = landing - origin;
                ProjectileLauncher.Launch(new ProjectileRequest
                {
                    Prefab = _prefab,
                    Origin = origin,
                    Direction = travel.normalized,
                    Speed = _speed,
                    SweepRadius = 0.1f,
                    MaxLifetime = travel.magnitude / _speed, // 땅에 닿는 순간 사라진다
                    HitMask = 0,                              // 보여주기만
                    Owner = caster,
                }, caster.scene);
                if (interval > 0f) await UniTask.Delay(TimeSpan.FromSeconds(interval));
            }
        }

        // [서버] 화살이 맞거나 사라질 때까지 기다렸다가, 맞았으면 그 대상에게 _onHit 타임라인을 돌린다
        private async UniTaskVoid RunOnHitWhenResolved(Projectile projectile, SkillContext ctx)
        {
            var target = await projectile.HitTask;
            if (target == null) return;
            var hitPoint = projectile.LastHitPoint; // 반납 전에 동기적으로 이어져서 아직 맞은 지점이다

            var hitCtx = new SkillContext(ctx.Caster, new[] { target }, ctx.Power, null, ctx.CasterAnimator)
            {
                Target = target is Component c ? c.transform : null,
                TargetLayers = ctx.TargetLayers,
                IsJudge = true,
            };
            hitCtx.SetEpicenter(hitPoint, _sweepRadius);
            // 연출(VFX·SFX)은 모든 화면에 맞은 자리를 알려 각자 재생 (판정 타임라인은 연출을 건너뛴다, F3)
            var runner = ctx.Caster != null ? ctx.Caster.GetComponent<ActionRunner>() : null;
            if (runner != null) runner.ServerShowOnHit(this, hitPoint, hitCtx.Target);
            try { await SkillTimelinePlayer.Play(_onHit, hitCtx, ClipFilter.GameplayOnly); }
            catch (OperationCanceledException) { }
            catch (Exception e) { Debug.LogException(e); }
        }
    }
}
