using UnityEngine;

namespace MySecondWorld.Combat
{
    // 맞았다는 사실을 모든 화면에 알리는 곳 (타격감, 전투 개편 6단계). 옛 타격 클립과 새 판정 클립이 같이 쓴다
    public static class HitFeedbackSender
    {
        // hpBefore: 효과를 적용하기 전 체력. 실제로 깎인 피해가 있을 때만 알린다 (무적이라 0이면 없음)
        public static void Send(SkillContext ctx, IDamageable target, Health health, float hpBefore, Feel.HitFeelOptions feel)
        {
            float dealt = health != null ? hpBefore - health.CurrentHP : 0f;
            if (dealt <= 0f || target is not Component body || !body.TryGetComponent(out IHitFeedbackReceiver receiver)) return;
            var level = target.IsDead ? HitLevel.None : receiver.LastHitResult;
            receiver.ServerShowHit(Build(ctx, body.transform, dealt, level, feel));
        }

        // 타격감 재료: 맞은 자리는 맞은 몸 가슴 높이에서 때린 쪽으로 살짝 당긴 곳
        private static Feel.HitFeedbackData Build(SkillContext ctx, Transform victim, float dealt, HitLevel result, Feel.HitFeelOptions feel)
        {
            var point = victim.position + Vector3.up * 1f;
            if (ctx.Caster != null) point = Vector3.Lerp(point, ctx.Caster.transform.position + Vector3.up * 1f, 0.2f);
            uint attackerId = ctx.Caster != null && ctx.Caster.TryGetComponent(out Mirror.NetworkIdentity id) ? id.netId : 0u;
            return new Feel.HitFeedbackData
            {
                Damage = dealt,
                Point = point,
                Level = result,
                AttackerNetId = attackerId,
                Style = Feel.DamageNumberStyle.Normal, // 치명타·허약이 생기면 여기서 정한다
                StopScale = feel.HitStopScale,
                ShakeScale = feel.ShakeScale,
                Flash = feel.Flash,
                Number = feel.DamageNumber,
                FxHash = feel.FxHash,
            };
        }
    }
}
