using System;
using System.Collections.Generic;
using System.Globalization;
using Cleverous.VaultInventory;

namespace MySecondWorld.Inventory.Items
{
    // 장비 스탯(EquipmentItem.Stats)과 소모품 효과(ConsumableItem.Effects)를 한 줄 요약 문자열로 정리한다.
    public static class ItemStatFormatter
    {
        public static string FormatStatSummary(RootItem item)
        {
            if (item is EquipmentItem eq && eq.Stats != null && eq.Stats.Count > 0)
            {
                var parts = new List<string>(eq.Stats.Count);
                foreach (var mod in eq.Stats)
                {
                    string name = GetStatName(mod.Type);
                    string sign = mod.Value >= 0f ? "+" : "";
                    string value = mod.Value.ToString("0.##", CultureInfo.InvariantCulture);
                    string unit = mod.ModifierType == ModifierType.Percent ? "%" : "";
                    parts.Add($"{name} {sign}{value}{unit}");
                }
                return string.Join(" · ", parts);
            }

            if (item is ConsumableItem consumable && consumable.Effects != null && consumable.Effects.Count > 0)
            {
                var parts = new List<string>(consumable.Effects.Count);
                foreach (var effect in consumable.Effects)
                {
                    if (effect == null) continue;
                    string summary = effect.GetSummary();
                    if (!string.IsNullOrWhiteSpace(summary))
                        parts.Add(summary);
                }
                return string.Join(" · ", parts);
            }

            return string.Empty;
        }

        // 무기 설명 끝의 " — 공격력 +15 ..." 중복 구간을 잘라낸다.
        public static string TrimStatSuffix(string description)
        {
            if (string.IsNullOrEmpty(description)) return string.Empty;
            int idx = description.IndexOf(" — ", StringComparison.Ordinal);
            return idx >= 0 ? description.Substring(0, idx).TrimEnd() : description.Trim();
        }

        private static string GetStatName(StatType type) => type switch
        {
            StatType.Attack => "공격력",
            StatType.MagicAttack => "마법공격력",
            StatType.Defense => "방어력",
            StatType.MagicDefense => "마법방어력",
            StatType.MoveSpeed => "이동속도",
            StatType.AttackSpeed => "공격속도",
            StatType.Luck => "행운",
            StatType.HpRegen => "초당 체력 재생",
            StatType.CastSpeed => "시전속도",
            StatType.CooldownReduction => "쿨다운 감소",
            StatType.MaxHP => "최대 체력",
            _ => type.ToString(),
        };
    }
}
