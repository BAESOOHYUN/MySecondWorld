using System;
using MySecondWorld.Foundation;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // 판정의 '무엇을'. 판정 클립 안에 여러 개 넣고, 각자 자기 수치를 갖는다
    // (효과를 SO 에셋으로 함께 쓰면 스킬마다 다른 숫자를 줄 수 없어 여기에 담는다).
    // 새 효과는 이 클래스를 상속해 하나씩 늘린다.
    [Serializable]
    public abstract class JudgeEffect
    {
        // 낮은 것부터 적용한다 (피해를 준 뒤에 몸의 반응)
        public virtual int Order => 0;

        // center·radius: 판정 영역 (거리 감쇠에 쓴다)
        public abstract void Apply(IDamageable target, SkillContext ctx, Vector3 center, float radius);

        // 때리는 쪽의 해로운 효과를 걸 수 있는가: 적이 무적(회피·기상) 중이면 못 건다. 아군에게는 언제나 걸린다
        protected static bool CanAfflict(IDamageable target, SkillContext ctx)
        {
            if (target is not Component body) return false;
            if (ctx.Caster == null || ctx.Caster.TryGetComponent(out IDamageable self)
                && self.Faction == target.Faction)
                return true;
            return !(body.TryGetComponent(out IDamageFilter filter) && filter.BlocksDamage(ctx.Caster));
        }

        // 같은 스킬의 같은 효과를 알아보는 이름 (다시 걸면 시간만 새로)
        protected static string KeyOf(SkillContext ctx, string effect) =>
            $"{(ctx.Skill != null ? ctx.Skill.name : "?")}:{effect}";
    }

    // 회복: 시전자 공격력 × 배율
    [Serializable]
    public class JudgeHeal : JudgeEffect
    {
        [FieldLabel("회복량(공격력의 몇 배)")] [Tooltip("1이면 내 공격력만큼 회복합니다. 스킬의 '위력'도 곱해집니다")]
        [Min(0f)] [SerializeField] private float _multiplier = 1f;

        // 살아 있고 회복을 받을 수 있는 몸만 채운다
        public override void Apply(IDamageable target, SkillContext ctx, Vector3 center, float radius)
        {
            if (!target.IsDead && target is Component body && body.TryGetComponent(out IHealable healable))
                healable.TryHeal(ctx.Power * _multiplier);
        }
    }

    // 버프·디버프: 몇 초 동안 능력치를 %로 바꾼다
    [Serializable]
    public class JudgeBuff : JudgeEffect
    {
        [FieldLabel("무엇을 바꾸나")] [SerializeField] private StatusStat _stat = StatusStat.Attack;

        [FieldLabel("몇 % 바꾸나")] [Tooltip("+는 올리고 -는 내립니다. '받는 피해'는 -가 좋은 효과, +가 나쁜 효과입니다")]
        [SerializeField] private float _percent = 30f;

        [FieldLabel("지속(초)")] [Min(0.1f)] [SerializeField] private float _duration = 8f;

        public override void Apply(IDamageable target, SkillContext ctx, Vector3 center, float radius)
        {
            if (target.IsDead || !CanAfflict(target, ctx)) return;
            var body = (Component)target;
            CombatStatus.Of(body.gameObject).ApplyStat(KeyOf(ctx, $"{_stat}{(_percent < 0f ? "-" : "+")}"),
                _stat, _percent, _duration);
        }
    }

    // 지속 피해(독·화상)와 지속 회복(재생)
    [Serializable]
    public class JudgeOverTime : JudgeEffect
    {
        [FieldLabel("회복으로 쓰기")] [Tooltip("끄면 계속 피해를 주고, 켜면 계속 회복합니다")]
        [SerializeField] private bool _heal;

        [FieldLabel("한 번에(공격력의 몇 배)")] [Tooltip("한 번마다 내 공격력의 몇 배인지. 스킬의 '위력'도 곱해집니다")]
        [Min(0f)] [SerializeField] private float _multiplier = 0.2f;

        [FieldLabel("몇 초마다")] [Min(0.1f)] [SerializeField] private float _interval = 1f;

        [FieldLabel("지속(초)")] [Min(0.1f)] [SerializeField] private float _duration = 5f;

        public override void Apply(IDamageable target, SkillContext ctx, Vector3 center, float radius)
        {
            if (target.IsDead || !_heal && !CanAfflict(target, ctx)) return;
            var body = (Component)target;
            CombatStatus.Of(body.gameObject).ApplyOverTime(KeyOf(ctx, _heal ? "regen" : "dot"), _heal,
                ctx.Power * _multiplier, _interval, _duration, ctx.Caster);
        }
    }

    [Serializable]
    public class JudgeDamage : JudgeEffect
    {
        [FieldLabel("피해량(공격력의 몇 배)")] [Tooltip("1이면 내 공격력만큼입니다. 스킬의 '위력'도 곱해집니다")]
        [Min(0f)] [SerializeField] private float _multiplier = 1f;

        [FieldLabel("멀수록 약하게")] [Tooltip("켜면 가운데는 그대로, 끝으로 갈수록 약해져 맨 끝에서는 0이 됩니다")]
        [SerializeField] private bool _falloff;

        // 피해를 준다
        public override void Apply(IDamageable target, SkillContext ctx, Vector3 center, float radius)
        {
            float damage = ctx.Power * _multiplier;
            if (_falloff && radius > 0f && target is Component body)
            {
                var offset = body.transform.position - center;
                offset.y = 0f;
                damage *= 1f - Mathf.Clamp01(offset.magnitude / radius);
            }
            target.TakeDamage(damage, ctx.Caster);
        }
    }

    // 경직·끊김. 이 효과를 안 넣으면 맞은 몸이 반응하지 않는다 (힐을 받고 움찔하는 일이 없게)
    [Serializable]
    public class JudgeStagger : JudgeEffect
    {
        [FieldLabel("맞는 반응")] [SerializeField] private HitLevel _level = HitLevel.Flinch;

        [FieldLabel("버티는 힘 깎기")]
        [Tooltip("상대의 버티는 힘을 이만큼 깎습니다. 다 깎이면 한 단계 더 세게 휘청입니다")]
        [Min(0f)] [SerializeField] private float _poiseDamage = 20f;

        public override int Order => 10;

        // 맞은 몸의 반응을 정한다. 이 타격으로 죽었으면 사망 쪽이 처리한다
        public override void Apply(IDamageable target, SkillContext ctx, Vector3 center, float radius)
        {
            if (!target.IsDead && target is Component body && body.TryGetComponent(out IHitReceiver receiver))
                receiver.ReceiveHit(_level, _poiseDamage, ctx.Caster);
        }
    }
}
