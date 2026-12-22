using UnityEngine;

namespace MySecondWorld.Combat
{
    // 슬롯에 넣을 수 있는 것의 공통 부모: 단일 스킬(SkillDefinition) 또는 콤보(ComboDefinition).
    // 슬롯 UI가 필요로 하는 이름·아이콘·쿨다운은 여기에 둔다.
    public abstract class SlotSkill : ScriptableObject
    {
        [Header("스킬 칸에 보이는 것")]
        [SerializeField] private string _displayName;   // 슬롯 UI에 보일 이름. 비우면 에셋 이름을 쓴다
        [SerializeField] private Sprite _icon;          // 슬롯 UI 아이콘
        [Min(0f)] [SerializeField] private float _cooldown = 1f; // 재사용 대기(초). 콤보는 마지막 단계 뒤에 적용된다

        public string DisplayName => string.IsNullOrEmpty(_displayName) ? name : _displayName;
        public Sprite Icon => _icon;
        public float Cooldown => _cooldown;
    }
}
