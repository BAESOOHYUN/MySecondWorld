using UnityEngine;

namespace MySecondWorld.Combat
{
    [System.Serializable]
    [SkillClipInfo("애니", SkillClipRole.Motion)]
    public class AnimClip : SkillClip
    {
        [AnimTrigger("애니 트리거")] [SerializeField] private string _trigger;

        // 스킬 툴 미리보기가 어떤 애니 상태를 틀지 찾는 데 쓴다 (2026-12-11 F8)
        public string Trigger => _trigger;

        public override bool IsCosmetic => true;

        public override void Execute(SkillContext ctx)
        {
            if (string.IsNullOrEmpty(_trigger)) return;
            if (ctx.PlayAnimation != null) { ctx.PlayAnimation(_trigger); return; }
            if (ctx.CasterAnimator != null) ctx.CasterAnimator.SetTrigger(_trigger);
        }
    }
}