using UnityEngine;
using MySecondWorld.Combat;

namespace MySecondWorld.UI
{
    // 초상화 전용 카메라 1개를 재사용한다. 상시 렌더 금지 — 필요한 시점(스폰/장비 변경 등)에만 Capture() 호출.
    // 다른 스크립트(CompanionHUDController 등)의 OnEnable보다 Instance가 먼저 세팅되도록 강제
    [DefaultExecutionOrder(-100)]
    public class PortraitCapture : MonoBehaviour
    {
        public static PortraitCapture Instance { get; private set; }

        [SerializeField] private Camera _camera;
        [SerializeField] private float _fieldOfView = 25f;

        private void Awake()
        {
            Instance = this;
            if (_camera == null) _camera = GetComponent<Camera>();
            _camera.enabled = false;
            _camera.fieldOfView = _fieldOfView;
        }

        public void Capture(Transform subject, RenderTexture destination, float faceHeight, float distance)
        {
            if (subject == null || destination == null) return;

            Vector3 facePos = subject.position + Vector3.up * faceHeight;
            _camera.transform.position = facePos + subject.forward * distance;
            _camera.transform.LookAt(facePos);

            // 자세와 상관없이 찍는 순간만 선 자세로 계산해 찍고 되돌린다 (이미 서 있으면 결과가 같다)
            // 연출 컴포넌트가 없는 대상은 그대로 찍는다
            if (subject.TryGetComponent(out ActorCombatVisual visual))
                visual.RenderInStandingPose(() => RenderTo(destination));
            else
                RenderTo(destination);
        }

        // 초상화 카메라로 destination에 한 장 그린다
        private void RenderTo(RenderTexture destination)
        {
            _camera.targetTexture = destination;
            _camera.Render();
            _camera.targetTexture = null;
        }
    }
}