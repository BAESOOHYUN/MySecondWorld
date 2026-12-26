using UnityEngine;

namespace MySecondWorld.Inventory.Items
{
    // 아이템이 자기 효과를 들고 있어야 한다.
    // 효과 하나의 공통 부모. 새 효과는 이걸 상속해서 추가한다
    public abstract class ItemEffectSO : ScriptableObject
    {
        // target에게 적용한다. 적용했으면 true
        public abstract bool TryApply(GameObject target);

        // UI·상점 표시용 한 줄 요약 (복합 효과는 호출부에서 합쳐서 표시)
        public abstract string GetSummary();
    }
}