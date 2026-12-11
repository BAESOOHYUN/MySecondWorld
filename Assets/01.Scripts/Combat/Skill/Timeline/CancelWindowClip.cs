using UnityEngine;

namespace MySecondWorld.Combat
{
    // 캔슬 가능 구간 (툴 이름 2026-12-11 '다음행동' → '캔슬 가능'): 이 구간에 들어오면 지금 행동을 끊고 다음 행동(콤보 다음 단계·스킬·구르기)을 시작할 수 있다.
    // 구간 전에 누른 버튼은 행동 실행기가 잠깐(선입력 시간) 기억했다가 구간이 열리는 순간 꺼낸다.
    [System.Serializable]
    [SkillClipInfo("캔슬 가능", SkillClipRole.Window)]
    public class CancelWindowClip : WindowClip
    {
        public enum Allow
        {
            [InspectorName("모두 (평타·스킬·구르기)")] Any,  // 평타·스킬·구르기 모두
            [InspectorName("구르기만")] DodgeOnly,             // 구르기만 (타격 직후 ~ 후딜 앞부분처럼)
        }

        [FieldLabel("끊고 넘어갈 수 있는 행동")] [Tooltip("이 구간부터 어떤 행동으로 끊고 넘어갈 수 있나. 구간 전에는 아무 행동도 못 함(후딜) — 구간 시작 = 후딜이 끝나는 시각 (2026-12-11 툴 재정비 S3-19)")]
        [SerializeField] private Allow _allow = Allow.Any;

        // 스킬 툴 미리보기 표시용: 구르기만 허용인가 (2026-12-11 F8)
        public bool DodgeOnly => _allow == Allow.DodgeOnly;

        // 이 구간이 kind 행동에게 열려 있는가
        public bool Allows(ActionKind kind) =>
            _allow == Allow.Any ? kind != ActionKind.Reaction : kind == ActionKind.Dodge;
    }
}
