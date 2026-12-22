using UnityEngine;

namespace MySecondWorld.Combat
{
    // 맞았을 때 반응의 세기 (2026-12-11 개편 결정 D3).
    // 공격(JudgeStagger)이 기본 단계를 정하고, 맞는 쪽의 버티는 힘·면역·안 끊김 구간이 최종 단계를 깎거나 올린다.
    public enum HitLevel
    {
        [InspectorName("반응 없음 (피해만)")] None = 0,       // 피해 숫자·번쩍임만. 몸은 반응하지 않는다
        [InspectorName("움찔 (동작은 계속)")] Flinch = 1,     // 몸이 살짝 흔들린다. 하던 행동은 계속한다
        [InspectorName("비틀거림 (동작 끊김)")] Stagger = 2,    // 비틀거린다. 하던 행동이 끊긴다
        [InspectorName("넘어짐 (일어날 때는 무적)")] Knockdown = 3,  // 넘어진다. 하던 행동이 끊기고, 일어날 때 무적(반응 스킬의 무적 구간 클립)
    }

    // 행동의 종류. '다음 행동 가능' 구간이 어떤 행동에게 열려 있는지 가를 때 쓴다.
    public enum ActionKind
    {
        Normal,   // 평타·스킬
        Dodge,    // 구르기
        Reaction, // 피격 반응 (입력으로 시작하지 않는다)
    }
}
