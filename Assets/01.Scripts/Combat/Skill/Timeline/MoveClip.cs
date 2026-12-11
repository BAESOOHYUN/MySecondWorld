using UnityEngine;

namespace MySecondWorld.Combat
{
    // 이동 구간 (2026-12-11 전투 개편 2단계): 이 구간 동안 행동을 시작할 때 정한 방향으로 _distance만큼 고르게 미끄러진다.
    // 구르기·돌진·뒤로 빠지기처럼 "몸이 움직이는 행동"에 쓴다.
    // 실제로 움직이는 건 위치 권한자 한 곳(플레이어 = 주인 화면, 몬스터 = 서버)의 행동 실행기(ActionRunner)다.
    // 다른 화면은 NetworkTransform이 위치를 받아 따라간다.
    [System.Serializable]
    [SkillClipInfo("이동", SkillClipRole.Motion)]
    public class MoveClip : WindowClip
    {
        [FieldLabel("거리(m)")] [Tooltip("구간 동안 움직일 거리(m). 방향은 행동을 시작할 때의 조준 지점 쪽")]
        [Min(0f)] [SerializeField] private float _distance = 3f;

        [FieldLabel("가는 쪽으로 몸 돌리기")] [Tooltip("켜면 움직이는 방향으로 몸을 돌린다 (구르기)")]
        [SerializeField] private bool _faceMoveDirection = true;

        [FieldLabel("뒤로 물러나기")] [Tooltip("켜면 조준 지점의 반대쪽으로 움직인다 (물러나며 사격, 2026-12-11 3단계). 보통 '움직이는 방향으로 몸 돌리기'는 끈다")]
        [SerializeField] private bool _backward;

        [FieldLabel("조준 지점까지 가기")] [Tooltip("켜면 거리 대신 조준 지점까지 움직인다 (도약 내려찍기, 2026-12-11 3단계). 조준 지점이 서버 사거리 검증을 거친 값이라 그만큼만 간다")]
        [SerializeField] private bool _toAimPoint;

        // 거리 대신 조준 지점까지 움직이는가
        public bool ToAimPoint => _toAimPoint;

        // 이번 행동의 초당 이동 거리. aimDistance: 시작할 때 조준 지점까지의 거리 (조준 지점까지 가는 구간만 쓴다)
        public float SpeedFor(float aimDistance) =>
            Duration > 0f ? (_toAimPoint ? aimDistance : _distance) / Duration : 0f;

        // 조준 지점 반대쪽으로 움직이는가
        public bool Backward => _backward;

        // 움직일 거리(m)
        public float Distance => _distance;

        // 움직이는 방향으로 몸을 돌리는가
        public bool FaceMoveDirection => _faceMoveDirection;

        // 초당 이동 거리 (구간 길이가 0이면 움직이지 않는다)
        public float Speed => Duration > 0f ? _distance / Duration : 0f;
    }
}
