using UnityEngine;

namespace MySecondWorld.Combat.Monster
{
    [CreateAssetMenu(fileName = "MonsterStatsSO", menuName = "Combat/Monster Stats")]
    public class MonsterStatsSO : CombatantStatsSO
    {
        // 순수 프리팹엔 Collider/Animator가 없어서(전부 팩토리가 동적 부착) 몸통 크기·리그 참조를 데이터로 들고 있는다.
        [Header("몸통 크기 (부딪히는 범위)")]
        [SerializeField] private Vector3 _bodyColliderCenter = new Vector3(0f, 0.95f, 0f);
        [SerializeField] private float _bodyColliderRadius = 0.2f;
        [SerializeField] private float _bodyColliderHeight = 1.9f;

        [Header("어디까지 쫓아오나")]
        [SerializeField] private float _leashRange = 15f; // 스폰 지점 기준 이 거리 이상 벌어지면 추격 포기하고 귀환

        #region Property

        public Vector3 BodyColliderCenter => _bodyColliderCenter;
        public float BodyColliderRadius => _bodyColliderRadius;
        public float BodyColliderHeight => _bodyColliderHeight;
        public float LeashRange => _leashRange;

        #endregion
    }
}