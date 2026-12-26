using System;
using System.Collections.Generic;
using UnityEngine;
using EnhancedUI.EnhancedScroller;
using Cleverous.VaultInventory;
using MySecondWorld.Customization;

namespace MySecondWorld.UI
{
    public readonly struct InventorySlotEntry
    {
        public readonly int SlotIndex;
        public readonly RootItem Item;
        public readonly int StackSize;
        public readonly bool IsEquippable;
        public readonly bool IsConsumable;
        public readonly bool IsEquipped;
        public readonly bool IsShopMode;
        public readonly Gender? Gender;

        public InventorySlotEntry(
            int slotIndex,
            RootItem item,
            int stackSize,
            bool isEquippable,
            bool isConsumable,
            bool isEquipped,
            bool isShopMode,
            Gender? gender)
        {
            SlotIndex = slotIndex;
            Item = item;
            StackSize = stackSize;
            IsEquippable = isEquippable;
            IsConsumable = isConsumable;
            IsEquipped = isEquipped;
            IsShopMode = isShopMode;
            Gender = gender;
        }
    }

    // InventoryUI의 EnhancedScroller 1행(최대 4슬롯) 셀 뷰 (Demo 10b 패턴).
    public class InventoryRowCellView : EnhancedScrollerCellView
    {
        [SerializeField] private InventorySlotButton[] _slots;

        public int ColumnsPerRow => _slots != null && _slots.Length > 0 ? _slots.Length : 4;

        public void SetData(
            IReadOnlyList<InventorySlotEntry> entries,
            int startIndex,
            Action<InventorySlotEntry> onDiscard,
            Action<InventorySlotEntry> onAction)
        {
            if (_slots == null) return;

            for (int i = 0; i < _slots.Length; i++)
            {
                var slot = _slots[i];
                if (slot == null) continue;

                int dataIndex = startIndex + i;
                bool hasItem = entries != null && dataIndex < entries.Count && entries[dataIndex].Item != null;
                slot.gameObject.SetActive(hasItem);
                if (!hasItem) continue;

                var entry = entries[dataIndex];
                slot.Setup(
                    entry.Item.UiIcon,
                    entry.StackSize,
                    entry.IsEquippable,
                    entry.IsConsumable,
                    entry.IsEquipped,
                    onDiscard: () => onDiscard?.Invoke(entry),
                    onAction: () => onAction?.Invoke(entry),
                    isShopMode: entry.IsShopMode);

                // 셀 뷰가 재사용되므로 장비가 아닌 아이템에서도 null을 넘겨 이전 성별 배지를 끈다.
                slot.SetGenderBadge(entry.Gender);
            }
        }
    }
}
