using UnityEngine;
using MySecondWorld.Foundation;

namespace MySecondWorld.Inventory.Items
{
    // 부활 아이템
    [CreateAssetMenu(menuName = "Item/Effect/Revive")]
    public class ReviveEffectSO : ItemEffectSO
    {
        public override bool TryApply(GameObject target)
        {
            // 1) 대상이 쓰러졌으면 대상만 살려 본다. 실패해도 컴패니언으로 넘어가지 않는다
            if (target.TryGetComponent(out IRevivable targetRevivable) && targetRevivable.IsDown)
                return targetRevivable.TryRevive();

            // 2) 대상이 멀쩡하면 대상의 컴패니언을 살려 본다
            return target.TryGetComponent(out ICompanionOwner owner)
                && owner.TryGetCompanion(out var companion)
                && companion.TryGetComponent(out IRevivable companionRevivable)
                && companionRevivable.TryRevive();
        }

        public override string GetSummary() => "대상/동료 1회 부활";
    }
}
