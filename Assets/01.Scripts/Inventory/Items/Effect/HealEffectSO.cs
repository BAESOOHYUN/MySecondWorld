using UnityEngine;
using MySecondWorld.Foundation;

namespace MySecondWorld.Inventory.Items
{
    // 회복 아이템
    [CreateAssetMenu(menuName = "Item/Effect/Heal")]
    public class HealEffectSO : ItemEffectSO
    {
        [SerializeField] private float _amount;
        // Item Baker가 CSV 값을 넣을 때 쓴다
        public void Setup(float amount) => _amount = amount;

        public override bool TryApply(GameObject target)
            => _amount > 0f && target.TryGetComponent(out IHealable healable) && healable.TryHeal(_amount);

        public override string GetSummary()
            => _amount > 0f ? $"체력 +{_amount.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} 회복" : string.Empty;
    }
}