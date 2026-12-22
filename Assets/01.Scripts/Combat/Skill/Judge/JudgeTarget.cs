using System;
using System.Collections.Generic;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // 판정의 '누구에게'. 중심 + 모양 + 크기 + 몇 명을 여기 한 곳에서 정한다.
    // 편(적·아군·나)도 여기서 정한다.
    public enum JudgeSide
    {
        [InspectorName("적")] Enemy,               // 시전자가 때릴 수 있는 레이어
        [InspectorName("아군 (나 포함)")] Ally,     // 시전자와 같은 진영
        [InspectorName("나")] Self,                // 영역과 상관없이 시전자만
    }

    public enum JudgeCenter
    {
        [InspectorName("내 자리")] Caster,               // 이 순간 시전자 자리 (앞 거리만큼 몸 앞)
        [InspectorName("조준한 곳·맞은 곳")] Point,      // 땅에 조준한 곳, 소환체 안에서는 맞은 자리
        [InspectorName("조준한 쪽 앞")] AlongAim, // 시전자에서 조준 쪽으로 앞 거리만큼
    }

    public enum JudgeShape
    {
        [InspectorName("원")] Circle,
        [InspectorName("부채꼴")] Fan,   // 중심에서 조준(몸) 방향으로 벌어진다
        [InspectorName("직선")] Line,    // 중심에서 조준(몸) 방향으로 뻗는다
    }

    public enum JudgeCount
    {
        [InspectorName("범위 안 모두")] All,
        [InspectorName("한 명 (타겟 먼저)")] One,
        [InspectorName("타겟만 (발사체는 맞은 적만)")] DirectOnly,
    }

    [Serializable]
    public class JudgeTarget
    {
        [FieldLabel("누구 편")]
        [Tooltip("적에게 줄지, 아군(나 포함)에게 줄지, 나에게만 줄지")]
        [SerializeField] private JudgeSide _side = JudgeSide.Enemy;

        [FieldLabel("범위의 가운데")]
        [Tooltip("원이나 부채꼴이 어디에서 시작하는지")]
        [SerializeField] private JudgeCenter _center = JudgeCenter.Caster;

        [FieldLabel("앞으로 옮기기(m)")]
        [Tooltip("가운데를 이만큼 앞으로 옮깁니다. 음수면 뒤로 옮깁니다")]
        [SerializeField] private float _forward;

        [FieldLabel("모양")]
        [Tooltip("원, 부채꼴, 직선 중에 고릅니다. 부채꼴과 직선은 바라보는 쪽으로 뻗습니다")]
        [SerializeField] private JudgeShape _shape = JudgeShape.Circle;

        [FieldLabel("조준 표시 크기 그대로")] [Tooltip("켜면 조준할 때 바닥에 보이는 표시만큼 맞습니다")]
        [SerializeField] private bool _useAimSize;

        [FieldLabel("반지름·길이(m)")] [Min(0.1f)] [SerializeField] private float _radius = 2f;

        [FieldLabel("길이를 조준한 곳까지")] [Tooltip("직선 모양일 때 켜면, 위의 길이 대신 조준한 곳까지만 맞습니다. 방향도 조준한 쪽입니다")]
        [SerializeField] private bool _lengthToAim;

        [FieldLabel("부채꼴 각도")] [Range(5f, 360f)] [SerializeField] private float _angle = 90f;

        [FieldLabel("직선 폭(m)")] [Min(0.1f)] [SerializeField] private float _width = 1.5f;

        [FieldLabel("몇 명")]
        [Tooltip("'한 명'은 고른 타겟을 먼저, 없으면 가까운 적이나 가장 많이 다친 아군을 고릅니다")]
        [SerializeField] private JudgeCount _count = JudgeCount.All;

        [FieldLabel("한 번 맞은 적은 빼기")] [Tooltip("이 스킬에 이미 맞은 적은 다시 맞지 않습니다. 퍼져 나가는 공격에 씁니다")]
        [SerializeField] private bool _excludeAlreadyHit;

        // 몸 크기를 못 잴 때 쓰는 값(m)
        private const float DefaultBodyRadius = 0.4f;

        // 툴·미리보기가 읽는 값
        public JudgeSide Side => _side;
        public JudgeShape Shape => _shape;
        public JudgeCount Count => _count;
        public bool ExcludeAlreadyHit => _excludeAlreadyHit;

        // 이 순간의 판정 영역. casterForward: 몸 앞, point: 조준점·맞은 점. 게임 판정과 스킬 툴 미리보기가 같이 쓴다
        public void Area(Vector3 casterPosition, Vector3 casterForward, Vector3 point, SkillDefinition skill,
            out Vector3 center, out Vector3 direction, out float radius, out float angle, out float width)
        {
            var forward = Flat(casterForward);
            var toPoint = Flat(point - casterPosition);
            var aim = toPoint.sqrMagnitude > 0.0001f ? toPoint.normalized : forward;

            direction = _center == JudgeCenter.Caster ? forward : aim;
            center = _center switch
            {
                JudgeCenter.Point => point + direction * _forward,
                _ => casterPosition + direction * _forward,
            };

            radius = _radius;
            angle = _angle;
            width = _width;
            if (_useAimSize && skill != null && skill.AimShape != SkillAimShape.None)
            {
                radius = _shape == JudgeShape.Circle ? skill.AimRadius : skill.AimRange;
                angle = skill.AimAngle;
                width = skill.AimRadius * 2f;
            }
            // 조준한 곳까지만 뻗는 직선 (뚫고 날아가는 화살, 앞으로 내려치는 빛)
            if (_lengthToAim && _shape == JudgeShape.Line && toPoint.sqrMagnitude > 0.0001f)
            {
                direction = aim;
                radius = toPoint.magnitude;
            }
        }

        // 지금 이 순간 맞는 대상을 고른다. center·radius: 고른 영역 (거리 감쇠에 쓴다)
        public List<IDamageable> Resolve(SkillContext ctx, out Vector3 center, out float radius)
        {
            var result = new List<IDamageable>();
            center = default;
            radius = _radius;
            if (ctx.Caster == null) return result;

            if (_side == JudgeSide.Self)
            {
                center = ctx.Caster.transform.position;
                if (ctx.Caster.TryGetComponent(out IDamageable self) && !self.IsDead) result.Add(self);
                return result;
            }

            var casterPosition = ctx.Caster.transform.position;
            Area(casterPosition, ctx.Caster.transform.forward, ctx.Epicenter ?? casterPosition, ctx.Skill,
                out center, out var direction, out radius, out var angle, out var width);

            // 직선은 가운데를 중심으로 넉넉한 원을 훑고 아래에서 거른다
            var queryCenter = _shape == JudgeShape.Line ? center + direction * (radius * 0.5f) : center;
            var queryRadius = _shape == JudgeShape.Line ? (radius + width) * 0.5f : radius;
            var found = _side == JudgeSide.Ally
                ? QueryAllies(ctx.Caster, queryCenter, queryRadius)
                : SphereAttackResolver.QueryCandidates(ctx.Caster, queryCenter, queryRadius, ctx.TargetLayers,
                    ctx.Target);
            foreach (var target in found)
            {
                if (target is not Component body
                    || !MySecondWorld.Network.MatchScope.Same(ctx.Caster, body.gameObject))
                    continue;
                var position = body.transform.position;
                float bodyRadius = BodyRadius(body);
                if (_shape == JudgeShape.Fan && !InFan(center, direction, angle, position, bodyRadius)) continue;
                if (_shape == JudgeShape.Line && !InLine(center, direction, radius, width, position, bodyRadius))
                    continue;
                if (_excludeAlreadyHit && ctx.SequenceHits.Contains(target)) continue;
                result.Add(target);
            }

            if (_count != JudgeCount.All) KeepOne(result, ctx.Target, center);
            if (_excludeAlreadyHit)
                foreach (var target in result) ctx.SequenceHits.Add(target);
            return result;
        }

        // 영역 안에서 시전자와 같은 진영(자신 포함). 레이어는 가리지 않고 진영으로 고른다
        private static List<IDamageable> QueryAllies(GameObject caster, Vector3 point, float radius)
        {
            var allies = new List<IDamageable>();
            if (!caster.TryGetComponent(out IDamageable self) || self.Faction == CombatFaction.None) return allies;
            foreach (var collider in Physics.OverlapSphere(point, radius, ~0, QueryTriggerInteraction.Ignore))
            {
                var found = collider.GetComponentInParent<IDamageable>();
                if (found != null && !found.IsDead && found.IsTargetable && found.Faction == self.Faction
                    && !allies.Contains(found))
                    allies.Add(found);
            }
            return allies;
        }

        // 남은 체력 비율 (작을수록 많이 다침). 체력을 못 읽으면 멀쩡한 것으로 본다
        private static float HealthRatio(Component body)
        {
            var health = body.GetComponentInParent<Health>();
            return health != null && health.MaxHP > 0f ? health.CurrentHP / health.MaxHP : 1f;
        }

        // 1명만 남긴다: 고른 타겟(맞힌 적)이 있으면 그 대상, 없으면 One은 적이면 중심에서 가장 가까운 적, 아군이면 가장 다친 아군
        private void KeepOne(List<IDamageable> targets, Transform preferred, Vector3 center)
        {
            IDamageable chosen = null;
            float best = float.MaxValue;
            foreach (var target in targets)
            {
                var t = ((Component)target).transform;
                if (preferred != null && (t == preferred || t.IsChildOf(preferred)
                    || preferred.IsChildOf(t))) { chosen = target; break; }
                if (_count == JudgeCount.DirectOnly) continue;
                float score = _side == JudgeSide.Ally
                    ? HealthRatio((Component)target) : Flat(t.position - center).sqrMagnitude;
                if (score < best) { best = score; chosen = target; }
            }
            targets.Clear();
            if (chosen != null) targets.Add(chosen);
        }

        // 부채꼴 안인가: 꼭짓점 apex에서 direction 좌우 angle/2. 몸이 걸치면 안으로 본다
        public static bool InFan(Vector3 apex, Vector3 direction, float angle, Vector3 point, float bodyRadius)
        {
            var to = Flat(point - apex);
            float distance = to.magnitude;
            if (distance <= bodyRadius) return true; // 겹쳐 서 있으면 방향과 상관없이
            float slack = Mathf.Asin(Mathf.Clamp01(bodyRadius / distance)) * Mathf.Rad2Deg;
            return Vector3.Angle(Flat(direction), to) <= angle * 0.5f + slack;
        }

        // 직선 안인가: start에서 direction으로 length, 폭 width. 몸이 걸치면 안으로 본다
        public static bool InLine(Vector3 start, Vector3 direction, float length, float width, Vector3 point,
            float bodyRadius)
        {
            var to = Flat(point - start);
            var along = Flat(direction).normalized;
            float forward = Vector3.Dot(to, along);
            float side = (to - along * forward).magnitude;
            return forward >= -bodyRadius && forward <= length + bodyRadius && side <= width * 0.5f + bodyRadius;
        }

        // 대상 몸의 수평 반지름
        private static float BodyRadius(Component body) =>
            body.TryGetComponent(out Collider collider)
                ? Mathf.Max(collider.bounds.extents.x, collider.bounds.extents.z)
                : DefaultBodyRadius;

        private static Vector3 Flat(Vector3 v) => new(v.x, 0f, v.z);
    }
}
