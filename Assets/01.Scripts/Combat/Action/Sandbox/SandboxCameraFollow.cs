using UnityEngine;
using UnityEngine.InputSystem;

namespace MySecondWorld.Combat.Sandbox
{
    // 전투 시험용 씬 전용 카메라 (2026-12-12): 내 캐릭터를 따라가며 위에서 내려다본다. 마우스 휠로 거리 조절.
    // 고정 카메라는 도망가면 캐릭터가 화면 밖으로 나가고, 몬스터가 쫓아오는 거리에 비해 좁았다.
    // 씬 파일을 고치지 않도록 SandboxCombatInput이 내 캐릭터가 생길 때 메인 카메라에 붙인다. 본 게임 카메라와는 상관없다.
    public class SandboxCameraFollow : MonoBehaviour
    {
        private const float Pitch = 50f;          // 내려다보는 각도 (씬의 기존 카메라와 같게)
        private const float DefaultDistance = 18f; // 처음 거리(m). 기존 고정 카메라는 약 13m
        private const float MinDistance = 10f;
        private const float MaxDistance = 28f;
        private const float ZoomStep = 2f;        // 휠 한 칸에 바뀌는 거리(m)
        private const float SmoothTime = 0.08f;   // 따라붙는 부드러움(초)

        private Transform _target;
        private float _distance = DefaultDistance;
        private Vector3 _focus;    // 지금 화면 가운데가 보고 있는 바닥 지점
        private Vector3 _velocity; // SmoothDamp용

        // 따라갈 대상을 정하고, 처음에는 바로 그 자리로 옮긴다
        public void Follow(Transform target)
        {
            _target = target;
            _focus = target.position;
            Place();
        }

        // 캐릭터가 움직인 뒤에 카메라를 옮긴다 (휠 = 거리 조절)
        private void LateUpdate()
        {
            if (_target == null) return;
            var mouse = Mouse.current;
            if (mouse != null)
            {
                float wheel = mouse.scroll.ReadValue().y;
                if (wheel != 0f)
                    _distance = Mathf.Clamp(_distance - Mathf.Sign(wheel) * ZoomStep, MinDistance, MaxDistance);
            }
            _focus = Vector3.SmoothDamp(_focus, _target.position, ref _velocity, SmoothTime);
            Place();
        }

        // 보는 지점에서 각도·거리만큼 뒤로 물러난 자리에 둔다
        private void Place()
        {
            var rotation = Quaternion.Euler(Pitch, 0f, 0f);
            transform.SetPositionAndRotation(_focus - rotation * Vector3.forward * _distance, rotation);
        }
    }
}
