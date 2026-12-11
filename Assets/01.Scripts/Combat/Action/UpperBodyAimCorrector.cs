using UnityEngine;

namespace MySecondWorld.Combat
{
    // 걸으며 쏠 때 상체를 비틀어 조준 팔이 몸 정면(= 타겟)을 가리키게 한다 (2026-12-12 4단계, 결정 D12).
    // 왜: 상체 레이어 마스크에서 골반(Root)을 빼서 다리가 걷는 방향으로 곧게 걷게 했더니(골반 틀어짐 해결),
    //     활 자세가 원래 골반을 40°쯤 돌려 서는 동작이라 팔이 그만큼 왼쪽을 가리키게 됐다. 그 차이를 척추에서 메운다.
    // 애니메이터와 같은 오브젝트에 붙인다. 각 화면이 자기 애니메이터 결과를 보고 계산하므로 네트워크 동기화가 필요 없다.
    [RequireComponent(typeof(Animator))]
    public class UpperBodyAimCorrector : MonoBehaviour
    {
        [Tooltip("조준 자세가 재생되는 레이어 번호 (PlayerAnimator는 1 = 상체)")]
        [SerializeField] private int _layer = 1;
        [Tooltip("이 태그 중 하나가 붙은 상태에서만 비튼다. 활 당기기·쏘기 = AimCorrect, 옛 조준 놓기(Aim_Release)는 본 게임이 쓰는 Attack 태그라 그대로 둔다")]
        [SerializeField] private string[] _stateTags = { "AimCorrect", "Attack" };
        [Tooltip("조준 팔의 어깨 쪽 뼈 (활은 왼팔)")]
        [SerializeField] private HumanBodyBones _aimFrom = HumanBodyBones.LeftUpperArm;
        [Tooltip("조준 팔의 손 쪽 뼈")]
        [SerializeField] private HumanBodyBones _aimTo = HumanBodyBones.LeftHand;
        [Tooltip("비틀 뼈 (여기서부터 위가 통째로 돈다)")]
        [SerializeField] private HumanBodyBones _twistBone = HumanBodyBones.Spine;
        [Tooltip("한 번에 비트는 최대 각도(°)")]
        [Range(0f, 90f)] [SerializeField] private float _maxAngle = 60f;
        [Tooltip("켜지고 꺼지는 빠르기 (초당 가중치)")]
        [Min(0.1f)] [SerializeField] private float _blendSpeed = 8f;

        private const float MinArmLength = 0.25f; // 팔이 이보다 접혀 있으면 방향을 믿지 않는다(m)

        private Animator _animator;
        private Transform _from, _to, _twist;
        private int[] _tagHashes;
        private float _weight;

        // 뼈를 찾아 둔다
        private void Awake()
        {
            _animator = GetComponent<Animator>();
            _tagHashes = new int[_stateTags.Length];
            for (int i = 0; i < _stateTags.Length; i++) _tagHashes[i] = Animator.StringToHash(_stateTags[i]);
            if (_animator.isHuman)
            {
                _from = _animator.GetBoneTransform(_aimFrom);
                _to = _animator.GetBoneTransform(_aimTo);
                _twist = _animator.GetBoneTransform(_twistBone);
            }
        }

        // 애니메이션이 자세를 정한 뒤, 조준 팔이 정면에서 벗어난 만큼 척추를 돌린다
        private void LateUpdate()
        {
            if (_from == null || _to == null || _twist == null || _layer >= _animator.layerCount) return;

            float goal = IsAiming() ? 1f : 0f;
            _weight = Mathf.MoveTowards(_weight, goal, _blendSpeed * Time.deltaTime);
            if (_weight <= 0f) return;

            var arm = _to.position - _from.position;
            arm.y = 0f;
            if (arm.magnitude < MinArmLength) return;

            var forward = transform.forward;
            forward.y = 0f;
            float error = Mathf.Clamp(Vector3.SignedAngle(arm, forward, Vector3.up), -_maxAngle, _maxAngle);
            _twist.rotation = Quaternion.AngleAxis(error * _weight, Vector3.up) * _twist.rotation;
        }

        // 지금(또는 넘어가는 중인 다음) 상체 상태가 조준 태그 중 하나인가
        private bool IsAiming()
        {
            if (_animator.GetLayerWeight(_layer) <= 0f) return false;
            if (HasAimTag(_animator.GetCurrentAnimatorStateInfo(_layer).tagHash)) return true;
            return _animator.IsInTransition(_layer) && HasAimTag(_animator.GetNextAnimatorStateInfo(_layer).tagHash);
        }

        // 조준 태그 목록에 있는 태그인가
        private bool HasAimTag(int tagHash)
        {
            foreach (var h in _tagHashes) if (h == tagHash) return true;
            return false;
        }
    }
}
