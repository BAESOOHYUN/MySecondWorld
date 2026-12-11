using UnityEngine;

namespace MySecondWorld.Combat.Feel
{
    // 애니메이터 하나를 잠깐 멈춰 세우는 히트스톱 (2026-12-12 6단계, 결정: 때린 쪽·맞은 쪽 몸만 멈춘다).
    // 전체 시간(Time.timeScale)을 건드리지 않으므로 다른 캐릭터·투사체·다른 사람 화면은 그대로다.
    // 멈추는 동안 길이는 '멈추기 전' 실제 시간으로 잰다(unscaled). 애니메이터 오브젝트에 자동으로 붙는다.
    public class HitStopHold : MonoBehaviour
    {
        private Animator _animator;
        private float _savedSpeed = 1f;
        private float _until;
        private bool _holding;

        // 이 애니메이터를 duration초 멈춘다. 이미 멈춰 있으면 더 긴 쪽으로 늘린다
        public static void Hold(Animator animator, float duration)
        {
            if (animator == null || duration <= 0f) return;
            if (!animator.TryGetComponent(out HitStopHold hold)) hold = animator.gameObject.AddComponent<HitStopHold>();
            hold.Begin(animator, duration);
        }

        // 멈춘다 (처음이면 원래 속도를 기억)
        private void Begin(Animator animator, float duration)
        {
            _animator = animator;
            if (!_holding)
            {
                _savedSpeed = animator.speed;
                _holding = true;
            }
            animator.speed = 0f;
            _until = Mathf.Max(_until, Time.unscaledTime + duration);
        }

        // 시간이 되면 원래 속도로 되돌린다
        private void Update()
        {
            if (_holding && Time.unscaledTime >= _until) Release();
        }

        // 원래 속도로
        private void Release()
        {
            _holding = false;
            if (_animator != null) _animator.speed = _savedSpeed;
        }

        private void OnDisable() { if (_holding) Release(); }
    }
}
