using UnityEngine;

namespace MySecondWorld.Combat
{
    // 안 끊김 구간(슈퍼아머): 이 구간 동안은 _resistUpTo 단계까지의 공격을 맞아도 몸만 흔들리고 행동이 이어진다.
    [System.Serializable]
    [SkillClipInfo("슈퍼아머", SkillClipRole.Window)]
    public class SuperArmorClip : WindowClip
    {
        [FieldLabel("버티는 최대 단계")] [Tooltip("이 단계까지의 피격은 '흔들림'으로 낮춘다. 넘어짐까지 막으려면 '넘어짐'")]
        [SerializeField] private HitLevel _resistUpTo = HitLevel.Stagger;

        // 버틸 수 있는 최대 피격 단계
        public HitLevel ResistUpTo => _resistUpTo;
    }
}
