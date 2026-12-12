using UnityEngine;

namespace MySecondWorld.Combat
{
    // 캔슬 가능 구간 (툴 이름 2026-12-11 '다음행동' → '캔슬 가능'): 이 구간에 들어오면 지금 행동을 끊고 다음 행동(콤보 다음 단계·스킬·구르기)을 시작할 수 있다.
    // 구간 전에 누른 버튼은 행동 실행기가 잠깐(선입력 시간) 기억했다가 구간이 열리는 순간 꺼낸다.
    [System.Serializable]
    [SkillClipInfo("다음 행동 가능", SkillClipRole.Window, Order = 0,
        Description = "여기부터는 하던 동작을 멈추고 다음 행동(다음 연속 공격·스킬·구르기)을 할 수 있습니다. 조금 일찍 누른 버튼은 기억했다가 이때 실행합니다.")]
    public class CancelWindowClip : WindowClip
    {
        public enum Allow
        {
            [InspectorName("아무 행동이나 (기본 공격·스킬·구르기)")] Any,  // 평타·스킬·구르기 모두
            [InspectorName("구르기만")] DodgeOnly,             // 구르기만 (타격 직후 ~ 후딜 앞부분처럼)
        }

        [FieldLabel("할 수 있는 다음 행동")] [Tooltip("이때부터 할 수 있는 행동을 고릅니다. 이 클립이 시작되기 전에는 아무것도 할 수 없습니다")]
        [SerializeField] private Allow _allow = Allow.Any;

        // 스킬 툴 미리보기 표시용: 구르기만 허용인가 (2026-12-11 F8)
        public bool DodgeOnly => _allow == Allow.DodgeOnly;

        // 이 구간이 kind 행동에게 열려 있는가
        public bool Allows(ActionKind kind) =>
            _allow == Allow.Any ? kind != ActionKind.Reaction : kind == ActionKind.Dodge;
    }
}
