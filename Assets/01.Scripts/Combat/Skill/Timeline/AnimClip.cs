using UnityEngine;

namespace MySecondWorld.Combat
{
    [System.Serializable]
    [SkillClipInfo("애니", SkillClipRole.Motion)]
    public class AnimClip : SkillClip
    {
        [AnimTrigger("애니 트리거")] [SerializeField] private string _trigger;
        [Tooltip("채우면 씨앗 번호가 홀수인 행동에선 이 트리거를 대신 건다 — 연사를 왼손·오른손 번갈아 (2026-12-12 캐스터 Z). 비우면 늘 위 트리거")]
        [AnimTrigger("홀수 번째 트리거")] [SerializeField] private string _oddTrigger;

        // 스킬 툴 미리보기가 어떤 애니 상태를 틀지 찾는 데 쓴다 (2026-12-11 F8)
        public string Trigger => _trigger;

        public override bool IsCosmetic => true;

        // 트리거를 건다. 홀수 번째 트리거가 있고 씨앗이 홀수면 그것을 (모든 화면이 같은 씨앗이라 같은 손)
        public override void Execute(SkillContext ctx)
        {
            var trigger = !string.IsNullOrEmpty(_oddTrigger) && (ctx.Seed & 1) == 1 ? _oddTrigger : _trigger;
            if (string.IsNullOrEmpty(trigger)) return;
            if (ctx.PlayAnimation != null) { ctx.PlayAnimation(trigger); return; }
            if (ctx.CasterAnimator != null) ctx.CasterAnimator.SetTrigger(trigger);
        }
    }
}