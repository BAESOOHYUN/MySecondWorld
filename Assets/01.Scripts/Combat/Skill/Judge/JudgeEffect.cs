using System;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // 판정의 '무엇을' (2026-12-12 스킬 구조 개편 R1). 판정 클립 안에 여러 개 넣고, 각자 자기 수치를 갖는다
    // (옛 효과 부품은 SO 에셋을 함께 써서 스킬마다 다른 숫자를 줄 수 없었다).
    // 새 효과(힐·버프·디버프)는 이 클래스를 상속해 하나씩 늘린다 (R3).
    [Serializable]
    public abstract class JudgeEffect
    {
        // 낮은 것부터 적용한다 (피해를 준 뒤에 몸의 반응)
        public virtual int Order => 0;

        // center·radius: 판정 영역 (거리 감쇠에 쓴다)
        public abstract void Apply(IDamageable target, SkillContext ctx, Vector3 center, float radius);
    }

    [Serializable]
    public class JudgeDamage : JudgeEffect
    {
        [FieldLabel("피해 배율")] [Tooltip("시전자 공격력 × 스킬 피해 배율에 곱한다")]
        [Min(0f)] [SerializeField] private float _multiplier = 1f;
        [FieldLabel("멀수록 약하게")] [Tooltip("중심 100% → 영역 끝 0% (옛 '스플래시')")]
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
        [FieldLabel("피격 단계")] [SerializeField] private HitLevel _level = HitLevel.Flinch;
        [FieldLabel("끊는 힘")] [Min(0f)] [SerializeField] private float _poiseDamage = 20f;

        public override int Order => 10;

        // 맞은 몸의 반응을 정한다. 이 타격으로 죽었으면 사망 쪽이 처리한다
        public override void Apply(IDamageable target, SkillContext ctx, Vector3 center, float radius)
        {
            if (!target.IsDead && target is Component body && body.TryGetComponent(out IHitReceiver receiver))
                receiver.ReceiveHit(_level, _poiseDamage, ctx.Caster);
        }
    }
}
