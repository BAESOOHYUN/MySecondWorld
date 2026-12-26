using System;
using System.Collections.Generic;
using UnityEngine;
using EnhancedUI.EnhancedScroller;
using Cleverous.VaultInventory;
using MySecondWorld.Customization;

namespace MySecondWorld.UI
{
    // ShopUI의 EnhancedScroller 1행(최대 4슬롯) 셀 뷰 (Demo 10b 패턴).
    public class ShopRowCellView : EnhancedScrollerCellView
    {
        [SerializeField] private ShopSlotButton[] _slots;

        public int ColumnsPerRow => _slots != null && _slots.Length > 0 ? _slots.Length : 4;

        public void SetData(
            IReadOnlyList<RootItem> items,
            int startIndex,
            Func<RootItem, Gender?> getGender,
            Action<RootItem> onBuy)
        {
            if (_slots == null) return;

            for (int i = 0; i < _slots.Length; i++)
            {
                var slot = _slots[i];
                if (slot == null) continue;

                int dataIndex = startIndex + i;
                bool hasItem = items != null && dataIndex < items.Count && items[dataIndex] != null;
                slot.gameObject.SetActive(hasItem);
                if (!hasItem) continue;

                var item = items[dataIndex];
                slot.Setup(item.UiIcon, () => onBuy?.Invoke(item));
                slot.SetGenderBadge(getGender?.Invoke(item));
            }
        }
    }
}
