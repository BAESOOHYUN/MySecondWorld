using UnityEngine;

namespace MySecondWorld.Combat
{
    // '이동'이 가는 곳
    public enum MoveGoal
    {
        [InspectorName("돌진·구르기 (조준한 쪽으로)")] Forward,
        [InspectorName("뒤로 빠지기 (조준 반대쪽으로)")] Backward,
        [InspectorName("뛰어들기 (조준한 곳까지)")] ToAimPoint,
    }

    // 이동 구간 (2026-12-11 전투 개편 2단계): 이 구간 동안 행동을 시작할 때 정한 방향으로 _distance만큼 고르게 미끄러진다.
    // 구르기·돌진·뒤로 빠지기처럼 "몸이 움직이는 행동"에 쓴다.
    // 실제로 움직이는 건 위치 권한자 한 곳(플레이어 = 주인 화면, 몬스터 = 서버)의 행동 실행기(ActionRunner)다.
    // 다른 화면은 NetworkTransform이 위치를 받아 따라간다.
    [System.Serializable]
    [SkillClipInfo("이동", SkillClipRole.Motion, Order = 1,
        Description = "캐릭터의 위치를 옮깁니다 (돌진·구르기·뒤로 빠지기·뛰어들기). 어떤 모습으로 움직일지는 애니메이션이 정합니다.")]
    public class MoveClip : WindowClip
    {
        [FieldLabel("움직이는 방식")] [Tooltip("돌진과 구르기는 움직임이 같고, 보이는 모습(애니메이션)만 다릅니다. 뛰어들기는 거리를 쓰지 않습니다")]
        [SerializeField] private MoveGoal _goal;

        [FieldLabel("거리(m)")] [Tooltip("이 동안 움직이는 거리입니다. 조준한 쪽으로 갑니다")]
        [Min(0f)] [SerializeField] private float _distance = 3f;

        [FieldLabel("가는 쪽으로 몸 돌리기")] [Tooltip("켜면 움직이는 쪽을 바라봅니다. 끄면 보던 쪽을 그대로 봅니다")]
        [SerializeField] private bool _faceMoveDirection = true;

        // 거리 대신 조준 지점까지 움직이는가
        public bool ToAimPoint => _goal == MoveGoal.ToAimPoint;

        // 이번 행동의 초당 이동 거리. aimDistance: 시작할 때 조준 지점까지의 거리 (조준 지점까지 가는 구간만 쓴다)
        public float SpeedFor(float aimDistance) =>
            Duration > 0f ? (ToAimPoint ? aimDistance : _distance) / Duration : 0f;

        // 조준 지점 반대쪽으로 움직이는가
        public bool Backward => _goal == MoveGoal.Backward;

        // 움직일 거리(m)
        public float Distance => _distance;

        // 움직이는 방향으로 몸을 돌리는가
        public bool FaceMoveDirection => _faceMoveDirection;

        // 초당 이동 거리 (구간 길이가 0이면 움직이지 않는다)
        public float Speed => Duration > 0f ? _distance / Duration : 0f;
    }
}
