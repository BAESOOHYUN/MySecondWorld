using UnityEngine;

namespace MySecondWorld.Combat
{
    [System.Serializable]
    [SkillClipInfo("캐릭터 애니메이션", SkillClipRole.Motion, Order = 0,
        Description = "캐릭터가 정해 둔 애니메이션(휘두르기·던지기·뛰어오르기 등)을 재생합니다. 보여주기만 하고 피해는 없습니다.")]
    public class AnimClip : SkillClip
    {
        [AnimTrigger("할 애니메이션")] [SerializeField] private string _trigger;
        [Tooltip("비워 두면 늘 위의 것만 나옵니다. 채우면 쓸 때마다 두 애니메이션이 번갈아 나옵니다 (예: 왼손으로 던지고, 다음엔 오른손). 중간에 구르기 같은 다른 행동을 하면 순서가 어긋날 수 있습니다")]
        [AnimTrigger("번갈아 쓸 애니메이션")] [SerializeField] private string _oddTrigger;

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