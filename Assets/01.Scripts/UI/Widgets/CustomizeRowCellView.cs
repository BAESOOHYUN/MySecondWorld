using System;
using System.Collections.Generic;
using UnityEngine;
using EnhancedUI.EnhancedScroller;
using MySecondWorld.Customization;

namespace MySecondWorld.UI
{
    public sealed class CustomizeThumbnailEntry
    {
        public readonly PartType Part;
        public readonly int Index;
        public readonly bool IsOtherGender;
        public readonly Gender Gender;
        public readonly Sprite Sprite;
        public readonly PartStatus Status;
        public readonly Gender? GenderBadge;
        public readonly string Label;
        public readonly Color RarityColor;
        public bool Selected;

        public CustomizeThumbnailEntry(
            PartType part,
            int index,
            bool isOtherGender,
            Gender gender,
            Sprite sprite,
            PartStatus status,
            Gender? genderBadge,
            string label,
            Color rarityColor,
            bool selected)
        {
            Part = part;
            Index = index;
            IsOtherGender = isOtherGender;
            Gender = gender;
            Sprite = sprite;
            Status = status;
            GenderBadge = genderBadge;
            Label = label;
            RarityColor = rarityColor;
            Selected = selected;
        }
    }

    // CharacterCustomizeUI의 EnhancedScroller 1행(최대 6슬롯) 셀 뷰 (Demo 10b Grid Selection 패턴).
    public class CustomizeRowCellView : EnhancedScrollerCellView
    {
        [SerializeField] private PartThumbnailButton[] _slots;

        private IReadOnlyList<CustomizeThumbnailEntry> _entries;
        private int _startIndex;

        public int ColumnsPerRow => _slots != null && _slots.Length > 0 ? _slots.Length : 6;

        public void SetData(
            IReadOnlyList<CustomizeThumbnailEntry> entries,
            int startIndex,
            Action<CustomizeThumbnailEntry> onClicked)
        {
            _entries = entries;
            _startIndex = startIndex;

            if (_slots == null) return;

            for (int i = 0; i < _slots.Length; i++)
            {
                var slot = _slots[i];
                if (slot == null) continue;

                int dataIndex = startIndex + i;
                bool hasItem = entries != null && dataIndex < entries.Count && entries[dataIndex] != null;
                slot.gameObject.SetActive(hasItem);
                if (!hasItem) continue;

                var entry = entries[dataIndex];
                slot.Setup(entry.Part, entry.Index, entry.Sprite, (p, idx) => onClicked?.Invoke(entry));
                slot.SetSelected(entry.Selected);
                slot.SetStatus(entry.Status);
                slot.SetGenderBadge(entry.GenderBadge);
                slot.SetLabel(entry.Label);
                // 셀 뷰가 재사용되므로 일반/해제 항목에서도 Color.clear를 넘겨 이전 등급 테두리를 끈다.
                slot.SetRarity(entry.RarityColor);
            }
        }

        // Demo 10b 패턴: 전체 ReloadData 없이 현재 화면에 보이는 행의 선택 강조 테두리만 갱신한다.
        public override void RefreshCellView()
        {
            if (_slots == null || _entries == null) return;

            for (int i = 0; i < _slots.Length; i++)
            {
                var slot = _slots[i];
                if (slot == null || !slot.gameObject.activeSelf) continue;

                int dataIndex = _startIndex + i;
                if (dataIndex < _entries.Count && _entries[dataIndex] != null)
                    slot.SetSelected(_entries[dataIndex].Selected);
            }
        }
    }
}
