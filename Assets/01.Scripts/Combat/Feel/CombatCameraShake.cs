using UnityEngine;
using UnityEngine.Rendering;

namespace MySecondWorld.Combat.Feel
{
    // 내 화면 카메라 흔들림 (2026-12-12 6단계, 결정: 내가 때릴 때·세게 맞을 때만).
    // 카메라를 누가 움직이든(시네머신·직접 추적) 상관없이, 그릴 때만 위치를 살짝 밀었다가 그린 뒤 되돌린다.
    // 그래서 카메라 추적 코드와 부딪히지 않는다. 메인 카메라에 필요할 때 자동으로 붙는다 (URP 전용).
    public class CombatCameraShake : MonoBehaviour
    {
        private Camera _camera;
        private float _amplitude;   // 시작 세기(m)
        private float _duration;
        private float _until;
        private float _seed;
        private Vector3 _applied;   // 이번 프레임 그릴 때 밀어 둔 만큼 (되돌릴 때 뺀다)

        // 지금 흔들리는 세기(m) — 0이면 가만히 있음 (시험·디버그용)
        public float CurrentOffset => CurrentStrength();

        // 흔든다: 이미 흔들리는 중이면 더 센 쪽으로
        public static void Shake(float amplitude, float duration)
        {
            if (amplitude <= 0f || duration <= 0f) return;
            var cam = Camera.main;
            if (cam == null) return;
            if (!cam.TryGetComponent(out CombatCameraShake shake)) shake = cam.gameObject.AddComponent<CombatCameraShake>();
            shake.Begin(amplitude, duration);
        }

        // 세기·시간을 받는다
        private void Begin(float amplitude, float duration)
        {
            float remaining = CurrentStrength();
            if (amplitude < remaining) return; // 더 센 흔들림이 아직 남아 있으면 무시
            _amplitude = amplitude;
            _duration = duration;
            _until = Time.unscaledTime + duration;
            _seed = Random.value * 100f;
        }

        private void OnEnable()
        {
            _camera = GetComponent<Camera>();
            RenderPipelineManager.beginCameraRendering += OnBeginRender;
            RenderPipelineManager.endCameraRendering += OnEndRender;
        }

        private void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering -= OnBeginRender;
            RenderPipelineManager.endCameraRendering -= OnEndRender;
        }

        // 남은 세기: 시간이 갈수록 제곱으로 줄어든다
        private float CurrentStrength()
        {
            float left = _until - Time.unscaledTime;
            if (left <= 0f || _duration <= 0f) return 0f;
            float k = left / _duration;
            return _amplitude * k * k;
        }

        // 이 카메라를 그리기 직전: 위치를 흔든 만큼 민다
        private void OnBeginRender(ScriptableRenderContext context, Camera cam)
        {
            if (cam != _camera) return;
            float strength = CurrentStrength();
            if (strength <= 0f) { _applied = Vector3.zero; return; }
            float t = Time.unscaledTime * 40f + _seed;
            float x = (Mathf.PerlinNoise(t, 0.37f) - 0.5f) * 2f;
            float y = (Mathf.PerlinNoise(0.91f, t) - 0.5f) * 2f;
            _applied = (transform.right * x + transform.up * y) * strength;
            transform.position += _applied;
        }

        // 그린 직후: 밀었던 만큼 되돌린다
        private void OnEndRender(ScriptableRenderContext context, Camera cam)
        {
            if (cam != _camera || _applied == Vector3.zero) return;
            transform.position -= _applied;
            _applied = Vector3.zero;
        }
    }
}
