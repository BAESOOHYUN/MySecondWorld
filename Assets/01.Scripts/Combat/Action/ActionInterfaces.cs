using UnityEngine;

namespace MySecondWorld.Combat
{
    // [서버] 공격의 피격 단계와 '끊는 힘'을 받아 반응을 정하는 쪽 (ActionRunner).
    // 판정의 경직 효과(JudgeStagger)나 옛 타격 클립이 피해를 준 직후 부른다.
    public interface IHitReceiver
    {
        void ReceiveHit(HitLevel level, float poiseDamage, GameObject attacker);
    }

    // [서버] 맞은 쪽: 타격감 재료를 모든 화면에 퍼뜨린다 (ActionRunner, 6단계 타격감)
    public interface IHitFeedbackReceiver
    {
        // 마지막 ReceiveHit이 정한 최종 피격 단계 (없었으면 None)
        HitLevel LastHitResult { get; }
        void ServerShowHit(Feel.HitFeedbackData data);
    }

    // [서버] Health가 피해를 깎기 전에 묻는 문지기. true면 피해를 통째로 무시한다(무적 구간).
    public interface IDamageFilter
    {
        bool BlocksDamage(GameObject attacker);
    }

    // [각 화면] 이 화면에 안 보이는 캐릭터(남의 컴패니언)는 행동 연출(장판·이펙트)도 그리지 않는다
    public interface ILocalVisibility
    {
        bool IsVisibleHere { get; }
    }

    // [서버] 행동 실행기가 스킬 공격력을 물어보는 곳. 무기·몬스터 스탯 쪽이 구현한다.
    public interface IActionPowerSource
    {
        float AttackPower { get; }
    }
}
