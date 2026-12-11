using UnityEngine;

namespace MySecondWorld.Combat.Feel
{
    // 피해 숫자의 모양 (2026-12-12 전투 개편 6단계). 지금은 보통만 쓰고, 치명타·허약은 나중에 쓸 자리다.
    public enum DamageNumberStyle : byte
    {
        Normal = 0,   // 흰색
        Crit = 1,     // 노란색 (치명타, 럽딥 방식)
        Weak = 2,     // 무지개색 (허약 상태에서 맞춤)
    }

    // 맞았을 때 모든 화면에 퍼뜨리는 '타격감 재료' (2026-12-12 6단계).
    // 서버가 피해 직후 만들어 맞은 쪽 ActionRunner의 RPC로 보내고, 각 화면이 자기 몫(번쩍임·멈칫·흔들림·숫자·이펙트)을 재생한다.
    public struct HitFeedbackData
    {
        public float Damage;             // 실제로 깎인 피해
        public Vector3 Point;            // 맞은 자리 (이펙트·숫자 위치)
        public HitLevel Level;           // 최종 피격 단계 (멈칫·흔들림 세기의 기준)
        public uint AttackerNetId;       // 때린 쪽 (0 = 모름). '내가 때렸나'를 각 화면이 판단
        public DamageNumberStyle Style;  // 숫자 모양
        public float StopScale;          // 히트스톱 배율 (0 = 끔)
        public float ShakeScale;         // 카메라 흔들림 배율 (0 = 끔)
        public bool Flash;               // 맞은 몸 번쩍임
        public bool Number;              // 피해 숫자
        public int FxHash;               // 스킬 전용 피격 이펙트 번호 (0 = 맞은 쪽 기본 이펙트)
    }
}
