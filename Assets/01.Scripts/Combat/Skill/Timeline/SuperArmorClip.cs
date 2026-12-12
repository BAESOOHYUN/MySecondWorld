using UnityEngine;

namespace MySecondWorld.Combat
{
    // 안 끊김 구간(슈퍼아머): 이 구간 동안은 _resistUpTo 단계까지의 공격을 맞아도 몸만 흔들리고 행동이 이어진다.
    [System.Serializable]
    [SkillClipInfo("안 끊김", SkillClipRole.Window, Order = 2,
        Description = "이 동안은 맞아도 동작이 끊기지 않습니다. 체력은 깎입니다. 흔히 '슈퍼아머'라고 부릅니다.")]
    public class SuperArmorClip : WindowClip
    {
        [FieldLabel("어디까지 버티나")] [Tooltip("고른 세기까지의 공격은 몸이 살짝 흔들리기만 합니다. 넘어지는 공격도 버티려면 '넘어짐'을 고르세요")]
        [SerializeField] private HitLevel _resistUpTo = HitLevel.Stagger;

        // 버틸 수 있는 최대 피격 단계
        public HitLevel ResistUpTo => _resistUpTo;
    }
}
