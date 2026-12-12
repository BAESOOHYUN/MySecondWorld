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
    [SkillClipInfo("발사체", SkillClipRole.Spawn, Order = 0,
        Description = "화살이나 마법 구슬처럼 날아가는 것을 쏩니다. 맞았을 때 일어날 일은 '맞은 뒤에 할 일'에 넣습니다. '하늘에서 떨어뜨리기'는 보여주기만 합니다.")]
    public class ProjectileClip : SkillClip
    {
        [FieldLabel("쏘는 방식")] [Tooltip("'앞으로 쏘기'는 조준한 쪽으로 날아가고, 맞으면 '맞은 뒤에 할 일'을 합니다. '하늘에서 떨어뜨리기'는 조준한 곳에 여러 개가 떨어지는 모습만 보여주니, 피해는 '판정' 클립을 따로 넣으세요")]
        [SerializeField] private ProjectileLaunch _launch = ProjectileLaunch.Forward;
        [FieldLabel("날릴 물체")] [Tooltip("날아갈 모습입니다. Projectile이 붙은 프리팹을 넣습니다 (예: Projectile_Arrow_01)")]
        [SerializeField] private GameObject _prefab;
        [FieldLabel("출발 위치")] [Tooltip("내 몸 기준으로 어디에서 날아가기 시작하는지 (x 오른쪽, y 위, z 앞)")]
        [SerializeField] private Vector3 _spawnOffset = new(0f, 1.4f, 0.6f);
        [FieldLabel("빠르기(1초에 몇 m)")] [Min(0.1f)] [SerializeField] private float _speed = 30f;
        [FieldLabel("최대 비행 시간(초)")] [Tooltip("이 시간 동안 아무것도 못 맞히면 사라집니다")]
        [Min(0.1f)] [SerializeField] private float _lifetime = 1.2f;
        [FieldLabel("맞는 폭(m)")] [Tooltip("클수록 살짝 비껴가도 맞은 것으로 칩니다")]
        [Min(0.01f)] [SerializeField] private float _sweepRadius = 0.15f;
        [FieldLabel("잡은 적 따라가기")] [Tooltip("내가 타겟으로 잡은 적을 쫓습니다('누구에게'와 상관없음). 1초에 몇 도까지 방향을 틀지입니다. 0이면 똑바로 갑니다. 포물선·옆으로 휘기를 켜면 쫓지 않습니다")]
        [Min(0f)] [SerializeField] private float _homingTurnRate = 120f;
        [FieldLabel("옆으로 틀어 쏘기(도)")] [Tooltip("조준한 방향에서 옆으로 틀어 쏩니다. 양수는 오른쪽입니다. 각도만 다르게 여러 개를 같은 시각에 놓으면 부채 모양으로 나갑니다")]
        [SerializeField] private float _yawOffset;
        [FieldLabel("포물선 높이(m)")] [Tooltip("0이면 똑바로 날아갑니다. 숫자를 넣으면 위로 솟았다가 타겟 발밑(타겟이 없으면 조준한 곳)에 떨어집니다")]
        [Min(0f)] [SerializeField] private float _arcHeight;
        [FieldLabel("옆으로 휘기(m)")] [Tooltip("0이면 안 휩니다. 숫자를 넣으면 왼쪽, 오른쪽으로 번갈아 휘면서 날아갑니다")]
        [Min(0f)] [SerializeField] private float _arcSide;
        [FieldLabel("떨어지는 곳 흩뿌리기(m)")] [Tooltip("휘어서 날아갈 때만 씁니다. 여러 발이 한 점에 겹치지 않게, 도착하는 자리를 이 거리 안에서 흩어 놓습니다")]
        [Min(0f)] [SerializeField] private float _scatter;
        [FieldLabel("빗나가도 터지기")] [Tooltip("켜면 아무도 못 맞혀도 땅이나 벽에 닿은 자리에서 '맞은 뒤에 할 일'을 합니다. 폭발 마법에 씁니다")]
        [SerializeField] private bool _explodeOnMiss;
        [FieldLabel("조준한 곳까지 뚫고 가기")] [Tooltip("켜면 적에게 닿아도 멈추지 않고 조준한 곳까지 날아갑니다. '빗나가도 터지기'를 같이 켜면 그 자리에서 '맞은 뒤에 할 일'을 합니다. 지나가는 길의 피해는 '판정' 클립(직선)으로 줍니다")]
        [SerializeField] private bool _flyThroughToAim;
        [FieldLabel("막는 레이어 (벽·바닥)")] [Tooltip("여기에 고른 것에 닿으면 막혀서 피해 없이 사라집니다. 안 고른 것은 뚫고 지나갑니다")]
        [SerializeField] private LayerMask _blockMask;

        [Tooltip("맞은 자리에서 할 일입니다. 보통 '판정'을 넣습니다. 시간은 맞은 순간부터 셉니다")]
        [SerializeReference] private List<SkillClip> _onHit = new();

        [FieldLabel("개수")] [Header("하늘에서 떨어뜨릴 때만")]
        [Tooltip("몇 개를 떨어뜨릴지")]
        [Min(1)] [SerializeField] private int _skyCount = 24;
        [FieldLabel("떨어뜨리는 시간(초)")] [Tooltip("이 시간에 걸쳐 나눠서 떨어집니다")]
        [Min(0f)] [SerializeField] private float _skyDuration = 1.2f;
        [FieldLabel("높이(m)")] [Tooltip("얼마나 높은 곳에서 떨어지는지")]
        [Min(1f)] [SerializeField] private float _skyHeight = 8f;
        [FieldLabel("비스듬히(m)")] [Tooltip("클수록 내 쪽에서 비스듬히 날아와 꽂힙니다")]
        [Min(0f)] [SerializeField] private float _skySlant = 2f;

        [FieldLabel("튕기는 횟수")] [Header("튕기기 (연쇄 번개처럼)")]
        [Tooltip("맞은 뒤 가까운 다른 적에게 몇 번 더 날아가는지. 0이면 안 튕깁니다")]
        [Min(0)] [SerializeField] private int _bounceCount;
        [FieldLabel("튕기는 거리(m)")] [Tooltip("맞은 자리에서 이 거리 안의, 아직 안 맞은 적에게 튕깁니다")]
        [Min(0.5f)] [SerializeField] private float _bounceRange = 6f;
        [FieldLabel("튕길 때마다 피해(몇 배)")] [Tooltip("0.8이면 튕길 때마다 피해가 80%로 줄어듭니다")]
        [Range(0.1f, 1f)] [SerializeField] private float _bounceFalloff = 0.8f;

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
        public int BounceCount => _bounceCount;
        public float ArcHeight => _arcHeight;
        public float ArcSide => _arcSide;
        // 곡선으로 날아가는가 (위로든 옆으로든)
        private bool HasArc => _arcHeight > 0f || _arcSide > 0f;
        public float BounceRange => _bounceRange;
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
            var arcDestination = HasArc ? ArcDestinationOf(ctx, origin) : Vector3.zero;
            var direction = (HasArc ? arcDestination : AimPoint(ctx, origin)) - origin;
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
            if (HasArc)
            {
                request.ArcHeight = _arcHeight;
                request.ArcSide = SideOf(ctx.Seed);
                request.ArcDestination = arcDestination;
                request.MaxLifetime = Mathf.Max(0.1f, (arcDestination - origin).magnitude / _speed); // 그 순간 땅에 닿는다
                request.HomingTarget = null;
            }
            if (_flyThroughToAim) FlyThroughTo(ref request, ctx);
            var projectile = ProjectileLauncher.Launch(request, ctx.Caster.scene);
            if (ctx.IsJudge && projectile != null && _onHit.Count > 0)
                RunOnHitWhenResolved(projectile, ctx, ctx.Power, _bounceCount, new HashSet<IDamageable>()).Forget();
        }

        // 뚫고 가기: 아무것도 맞히지 않고 조준한 곳까지만 똑바로 날아간다 (도착하면 '빗나가도 터지기'가 그 자리에서 터뜨린다)
        private static void FlyThroughTo(ref ProjectileRequest request, SkillContext ctx)
        {
            var caster = ctx.Caster.transform;
            var point = ctx.Epicenter ?? (ctx.Target != null ? ctx.Target.position : caster.position + caster.forward * 10f);
            point.y = request.Origin.y;
            var travel = point - request.Origin;
            if (travel.sqrMagnitude < 0.0001f) travel = caster.forward;
            request.Direction = travel.normalized;
            request.MaxLifetime = Mathf.Max(0.05f, travel.magnitude / request.Speed);
            request.HitMask = 0;
            request.HomingTarget = null;
            request.StopAtHomingTarget = false;
        }

        // [각 화면] 서버가 알려 준 튕김을 보여주기만 한다 (호스트는 서버 화살이 이미 보여서 건너뛴다)
        public void ShowBounce(GameObject caster, Vector3 from, Transform next)
        {
            if (_prefab == null || caster == null || next == null || NetworkServer.active) return;
            ProjectileLauncher.Launch(BounceRequest(caster, from, next, 0, false), caster.scene);
        }

        // 튕겨 나가는 물체의 발사 정보: from에서 next의 몸 중심으로, 강하게 유도해서 반드시 닿게
        private ProjectileRequest BounceRequest(GameObject caster, Vector3 from, Transform next, LayerMask hitMask, bool judge)
        {
            var travel = BodyCenter(next) - from;
            return new ProjectileRequest
            {
                Prefab = _prefab,
                Origin = from,
                Direction = travel.sqrMagnitude > 0.0001f ? travel.normalized : caster.transform.forward,
                Speed = _speed,
                SweepRadius = _sweepRadius,
                MaxLifetime = travel.magnitude / _speed + 0.5f,
                HitMask = judge ? hitMask : (LayerMask)0,
                BlockMask = _blockMask,
                Owner = caster,
                HomingTarget = next,
                HomingTurnRateDegPerSec = 720f,
                StopAtHomingTarget = !judge,
            };
        }

        // [서버] from에서 튕길 거리 안의, 이번 사슬에서 아직 안 맞은 가장 가까운 적 (없으면 null)
        private Transform FindBounceTarget(SkillContext ctx, Vector3 from, HashSet<IDamageable> hit)
        {
            Transform best = null;
            float bestSqr = float.MaxValue;
            foreach (var d in SphereAttackResolver.QueryCandidates(ctx.Caster, from, _bounceRange, ctx.TargetLayers))
            {
                if (hit.Contains(d) || d is not Component c) continue;
                if (!MySecondWorld.Network.MatchScope.Same(ctx.Caster, c.gameObject)) continue;
                float sqr = (c.transform.position - from).sqrMagnitude;
                if (sqr < bestSqr) { bestSqr = sqr; best = c.transform; }
            }
            return best;
        }

        // 몸 중심 (몬스터는 몸 중심 값, 그 밖엔 발밑에서 1m 위)
        private static Vector3 BodyCenter(Transform t)
        {
            var monster = t.GetComponentInParent<Monster.MonsterHealth>();
            return monster != null ? monster.BodyCenterWorld : t.position + Vector3.up * 1.0f;
        }

        // 곡선의 도착점: 위로 휘면 땅(GroundPoint), 옆으로만 휘면 겨눌 곳(몸 중심). 흩어짐이 있으면 씨앗으로 고른 만큼 비킨다
        private Vector3 ArcDestinationOf(SkillContext ctx, Vector3 origin)
        {
            var point = _arcHeight > 0f ? GroundPoint(ctx) : AimPoint(ctx, origin);
            if (_scatter > 0f)
            {
                float angle = Hash01(ctx.Seed, 1) * Mathf.PI * 2f;
                float dist = Mathf.Sqrt(Hash01(ctx.Seed, 2)) * _scatter; // 원 안에 고르게
                point += new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * dist;
            }
            return point;
        }

        // 옆으로 휘는 양: 씨앗이 짝수면 오른쪽, 홀수면 왼쪽. 크기는 설정값의 60~100%
        private float SideOf(int seed)
        {
            if (_arcSide <= 0f) return 0f;
            float sign = (seed & 1) == 0 ? 1f : -1f;
            return sign * _arcSide * Mathf.Lerp(0.6f, 1f, Hash01(seed, 3));
        }

        // 씨앗과 번호로 0~1 사이 값을 만든다 (모든 화면에서 같은 값)
        private static float Hash01(int seed, int salt)
        {
            unchecked
            {
                uint h = (uint)seed * 747796405u + (uint)salt * 2891336453u;
                h ^= h >> 16; h *= 0x7feb352du; h ^= h >> 15; h *= 0x846ca68bu; h ^= h >> 16;
                return (h & 0xFFFFFF) / 16777216f;
            }
        }

        // 곡선으로 떨어질 땅 지점: 타겟 발밑, 없으면 조준 지점, 그것도 없으면 앞쪽 10m (높이는 시전자 발밑)
        private static Vector3 GroundPoint(SkillContext ctx)
        {
            var caster = ctx.Caster.transform;
            var point = ctx.Target != null ? ctx.Target.position : ctx.Epicenter ?? caster.position + caster.forward * 10f;
            if (ctx.Target == null) point.y = caster.position.y;
            return point;
        }

        // 겨눌 곳: 타겟이 있으면 몸 중심, 없으면 조준 지점을 출발 높이로 (없으면 앞쪽 10m)
        private static Vector3 AimPoint(SkillContext ctx, Vector3 origin)
        {
            if (ctx.Target != null) return BodyCenter(ctx.Target);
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
                var p = _skyCount == 1 ? Vector2.zero : UnityEngine.Random.insideUnitCircle * radius; // 하나면 한가운데 (운석)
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

        // [서버] 화살이 맞거나 사라질 때까지 기다렸다가, 맞았으면 그 대상에게 _onHit 타임라인을 돌린다.
        // 튕길 횟수가 남았으면 가까운 다른 적에게 다시 쏜다 (power: 이번 물체의 공격력, hit: 이번 사슬에서 이미 맞은 대상)
        private async UniTaskVoid RunOnHitWhenResolved(Projectile projectile, SkillContext ctx, float power, int bouncesLeft, HashSet<IDamageable> hit)
        {
            var target = await projectile.HitTask;
            if (ctx.Caster == null || projectile == null) return;
            if (target == null)
            {
                if (_explodeOnMiss) RunOnHit(ctx, null, projectile.LastHitPoint, power, null).Forget(); // 땅·벽에 닿은 자리에서 터진다
                return;
            }
            if (!hit.Add(target)) return; // 튕겨 가다 이미 맞은 적에 걸렸으면 사슬이 끝난다 (같은 적 두 번 안 맞음)
            var hitPoint = projectile.LastHitPoint; // 반납 전에 동기적으로 이어져서 아직 맞은 지점이다

            var next = bouncesLeft > 0 ? FindBounceTarget(ctx, hitPoint, hit) : null;
            if (next != null)
            {
                var bounced = ProjectileLauncher.Launch(BounceRequest(ctx.Caster, hitPoint, next, ctx.TargetLayers, true), ctx.Caster.scene);
                if (bounced != null)
                    RunOnHitWhenResolved(bounced, ctx, power * _bounceFalloff, bouncesLeft - 1, hit).Forget();
            }

            RunOnHit(ctx, target, hitPoint, power, next).Forget();
        }

        // [서버] 맞은 자리(target: 맞은 대상, 빗나가 터질 땐 null)에서 _onHit 타임라인을 돌리고, 모든 화면에 연출을 알린다
        private async UniTaskVoid RunOnHit(SkillContext ctx, IDamageable target, Vector3 hitPoint, float power, Transform next)
        {
            var hitCtx = new SkillContext(ctx.Caster, target != null ? new[] { target } : Array.Empty<IDamageable>(), power, null, ctx.CasterAnimator)
            {
                Target = target is Component c ? c.transform : null,
                TargetLayers = ctx.TargetLayers,
                IsJudge = true,
                Skill = ctx.Skill,
            };
            hitCtx.SetEpicenter(hitPoint, _sweepRadius);
            // 연출(VFX·SFX)은 모든 화면에 맞은 자리를 알려 각자 재생 (판정 타임라인은 연출을 건너뛴다, F3)
            var runner = ctx.Caster != null ? ctx.Caster.GetComponent<ActionRunner>() : null;
            if (runner != null) runner.ServerShowOnHit(this, hitPoint, hitCtx.Target, next);
            try { await SkillTimelinePlayer.Play(_onHit, hitCtx, ClipFilter.GameplayOnly); }
            catch (OperationCanceledException) { }
            catch (Exception e) { Debug.LogException(e); }
        }
    }
}
