using UnityEngine;

namespace MySecondWorld.Combat
{
    // 콤보 = 스킬 여러 개를 순서대로 잇는 슬롯 항목. 같은 키를 누를 때마다 다음 단계가 나간다.
    // 단계 사이 판정: 이전 단계가 끝난 뒤 _comboWindow초 안에 눌러야 이어지고, 늦으면 1단계로 돌아간다.
    // 여기는 데이터만 담는다. 몇 타째인지 기억하고 다음 단계를 내는 일은 ActionRunner가 한다.
    [CreateAssetMenu(fileName = "Combo_", menuName = "Combat/Combo Definition")]
    public class ComboDefinition : SlotSkill
    {
        [SerializeField] private SkillDefinition[] _steps;
        [Tooltip("앞 공격이 끝나고 이 시간 안에 다시 누르면 다음 공격이 나갑니다(초)")]
        [Min(0f)] [SerializeField] private float _comboWindow = 0.8f;
        public System.Collections.Generic.IReadOnlyList<SkillDefinition> Steps => _steps;
        public float ComboWindow => _comboWindow;
    }
}
