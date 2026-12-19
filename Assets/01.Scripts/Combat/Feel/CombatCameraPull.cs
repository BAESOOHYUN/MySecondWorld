using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace MySecondWorld.Combat.Feel
{
    // 내 화면 카메라를 잠깐 뒤로 뺐다가 되돌린다 (2026-12-13 8단계, 애월의 심판).
    // 흔들림(CombatCameraShake)과 같은 방식: 그릴 때만 위치를 뒤로 밀고 바로 되돌려서, 카메라 추적 코드(시네머신·시험 씬)와 부딪히지 않는다.
    public class CombatCameraPull : MonoBehaviour
    {
        private Camera _camera;
        private float _distance;            // 가장 많이 빠졌을 때(m)
        private float _from;                // 빠지기 시작할 때 거리(m)
        private float _inTime, _holdTime, _outTime;
        private float _startedAt = float.NegativeInfinity;
        private CancellationTokenRegistration _cancelReg; // 기술이 끊기는 순간 불릴 콜백 등록 (2026-12-19: 매 프레임 확인하던 Update 대신)
        private Vector3 _applied;           // 이번 프레임 그릴 때 밀어 둔 만큼

        // 지금 뒤로 빠진 거리(m) — 0이면 평소 시점 (시험·디버그용)
        public float CurrentOffset => Evaluate(Time.time - _startedAt);

        // 뒤로 뺀다. 이미 진행 중이면 새 값으로 바꾼다
        public static void Play(float distance, float inTime, float holdTime, float outTime, CancellationToken cancel)
        {
            var cam = Camera.main;
            if (cam == null || distance <= 0f) return;
            if (!cam.TryGetComponent(out CombatCameraPull pull)) pull = cam.gameObject.AddComponent<CombatCameraPull>();
            pull._from = pull.CurrentOffset; // 이미 빠져 있으면 거기서 이어 간다 (모으기 → 내려치기에서 화면이 튀지 않게)
            pull._distance = distance;
            pull._inTime = Mathf.Max(0.01f, inTime);
            pull._holdTime = Mathf.Max(0f, holdTime);
            pull._outTime = Mathf.Max(0.01f, outTime);
            pull._startedAt = Time.time;
            pull._cancelReg.Dispose(); // 이전 기술의 끊김 콜백은 버린다
            pull._cancelReg = cancel.CanBeCanceled ? cancel.Register(pull.JumpToReturn) : default;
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

        // 끊김 콜백 등록을 정리한다
        private void OnDestroy() => _cancelReg.Dispose();

        // 기술이 끊기는 순간(토큰 취소) 불린다: 지금 위치에서 돌아오는 구간으로 건너뛴다
        private void JumpToReturn()
        {
            if (this == null) return; // 카메라가 이미 사라졌으면 무시
            float elapsed = Time.time - _startedAt;
            if (elapsed < _inTime + _holdTime)
            {
                _distance = Evaluate(elapsed);
                _startedAt = Time.time - _inTime - _holdTime;
            }
        }

        // 시작 후 t초의 거리: 부드럽게 빠짐 → 머묾 → 부드럽게 돌아옴
        private float Evaluate(float t)
        {
            if (t < 0f) return 0f;
            if (t < _inTime) return Mathf.Lerp(_from, _distance, Mathf.SmoothStep(0f, 1f, t / _inTime));
            if (t < _inTime + _holdTime) return _distance;
            float back = (t - _inTime - _holdTime) / _outTime;
            return back >= 1f ? 0f : _distance * Mathf.SmoothStep(1f, 0f, back);
        }

        // 그리기 직전: 보는 방향의 반대로 민다
        private void OnBeginRender(ScriptableRenderContext context, Camera cam)
        {
            if (cam != _camera) return;
            _applied = transform.forward * -CurrentOffset;
            transform.position += _applied;
        }

        // 그린 직후 되돌린다
        private void OnEndRender(ScriptableRenderContext context, Camera cam)
        {
            if (cam != _camera || _applied == Vector3.zero) return;
            transform.position -= _applied;
            _applied = Vector3.zero;
        }
    }
}
