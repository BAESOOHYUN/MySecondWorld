using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // 모으기 단계 신호 (2026-12-11 결정 S2-23·S2-26): 각 화면에서 행동 실행기의 단계 알림만 듣고 발밑에 원을 그린다 — 판정과 무관.
    //   단계에 닿는 순간: 그 단계 색 원이 크게 퍼지며 사라진다 (1단 노랑, 2단 주황)
    //   풀 게이지(마지막 단계)에서 계속 누르고 있으면: 파문처럼 원이 일정 간격으로 계속 퍼져 나간다
    // 원 그리기는 임시 연출이다. 몸 발광·웅웅 소리는 6단계(타격감)에서 바꾼다.
    // 원이 퍼지는 동안(또는 풀 게이지 동안)만 프레임마다 그린다 — 평소엔 아무것도 안 돈다 (2026-12-19, 예전엔 모든 캐릭터에서 LateUpdate 상시)
    [RequireComponent(typeof(ActionRunner))]
    public class ChargeFlashView : MonoBehaviour
    {
        [Tooltip("원의 재질. 비워도 됩니다")]
        [SerializeField] private Material _material;
        [Tooltip("모으기 단계별 색. 첫 칸이 1단계입니다")]
        [SerializeField] private Color[] _stageColors = { new(1f, 0.9f, 0.3f, 0.9f), new(1f, 0.45f, 0.1f, 1f) };

        [Header("한 단계 모였을 때 번쩍임")]
        [Tooltip("퍼지는 데 걸리는 시간(초)")]
        [Min(0.05f)] [SerializeField] private float _flashDuration = 0.3f;
        [Tooltip("번쩍임이 처음 크기에서 마지막 크기까지 커집니다(m). 단계가 오를수록 더 커집니다")]
        [SerializeField] private float _startRadius = 0.3f;
        [SerializeField] private float _endRadius = 1.4f;

        [Header("다 모였을 때 퍼지는 물결")]
        [Tooltip("몇 초마다 물결이 하나씩 나올지")]
        [Min(0.1f)] [SerializeField] private float _rippleInterval = 0.35f;
        [Tooltip("물결 하나가 퍼졌다 사라지는 시간(초)")]
        [Min(0.1f)] [SerializeField] private float _rippleDuration = 0.8f;
        [Tooltip("물결이 퍼지는 크기(m)")]
        [SerializeField] private float _rippleEndRadius = 2.2f;
        [Tooltip("물결의 진하기")]
        [Range(0f, 1f)] [SerializeField] private float _rippleAlpha = 0.7f;

        private const int Segments = 40;
        private const int PoolSize = 4; // 번쩍임 1 + 겹치는 파문 최대 3

        // 퍼지는 원 하나
        private class Ring
        {
            public LineRenderer Line;
            public float StartedAt = -1f;
            public float Duration;
            public float StartRadius, EndRadius, StartWidth;
            public Color Color;
            public bool Busy => StartedAt >= 0f;
        }

        private ActionRunner _runner;
        private Transform _root;
        private readonly Ring[] _rings = new Ring[PoolSize];
        private bool _full;           // 풀 게이지라 파문을 내보내는 중
        private float _nextRippleAt;
        private Color _fullColor;
        private bool _animating;      // 그리기 반복이 돌고 있는가 (두 번 시작하지 않게)

        // 실행기를 찾고, 원 그릴 선들을 미리 만든다 (캐릭터와 따로 — 회전을 따라가지 않게)
        private void Awake()
        {
            _runner = GetComponent<ActionRunner>();
            _root = new GameObject("[ChargeFlash]").transform;
            // DontSave를 붙이지 않는다: 붙이면 플레이를 멈춰도 안 지워져 다음 플레이까지 남는다 (2026-12-11 예고 장판 잔상 버그)
            var mat = _material != null ? _material : new Material(Shader.Find("Sprites/Default")); // 비우면 타겟 원과 같은 기본 셰이더
            for (int i = 0; i < PoolSize; i++)
            {
                var go = new GameObject("Ring" + i);
                go.transform.SetParent(_root, false);
                var line = go.AddComponent<LineRenderer>();
                line.loop = true;
                line.useWorldSpace = true;
                line.positionCount = Segments;
                line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                line.receiveShadows = false;
                line.sharedMaterial = mat;
                line.enabled = false;
                _rings[i] = new Ring { Line = line };
            }
        }

        // 단계 알림을 듣는다
        private void OnEnable() => _runner.ChargeLevelChanged += HandleLevel;

        // 듣기를 멈추고 원을 모두 숨긴다
        private void OnDisable()
        {
            _runner.ChargeLevelChanged -= HandleLevel;
            _full = false;
            foreach (var r in _rings) Hide(r);
        }

        // 원을 그리던 오브젝트를 치운다
        private void OnDestroy()
        {
            if (_root != null) Destroy(_root.gameObject);
        }

        // 단계 알림: 1 이상이면 번쩍임, 마지막 단계면 파문 시작, -1(끝)이면 파문 멈춤 (이미 퍼지던 원은 마저 사라진다)
        private void HandleLevel(int level)
        {
            if (level < 0) { _full = false; return; }
            if (level < 1) return;

            var color = ColorOf(level);
            Spawn(_flashDuration, _startRadius, _endRadius + 0.4f * (level - 1), 0.12f, color);

            if (level >= _runner.ChargeMaxLevelLocal)
            {
                _full = true;
                _fullColor = color;
                _fullColor.a *= _rippleAlpha;
                _nextRippleAt = Time.time + _flashDuration; // 번쩍임이 끝날 즈음부터 파문
            }
        }

        // 단계 색 (단계가 색 수보다 많으면 마지막 색)
        private Color ColorOf(int level) =>
            _stageColors.Length > 0 ? _stageColors[Mathf.Min(level - 1, _stageColors.Length - 1)] : Color.white;

        // 놀고 있는 원 하나에 퍼지기를 시작시킨다 (다 바쁘면 가장 오래된 것을 다시 쓴다)
        private void Spawn(float duration, float startRadius, float endRadius, float width, Color color)
        {
            Ring pick = null;
            foreach (var r in _rings)
            {
                if (!r.Busy) { pick = r; break; }
                if (pick == null || r.StartedAt < pick.StartedAt) pick = r;
            }
            pick.StartedAt = Time.time;
            pick.Duration = duration;
            pick.StartRadius = startRadius;
            pick.EndRadius = endRadius;
            pick.StartWidth = width;
            pick.Color = color;
            pick.Line.enabled = true;
            if (!_animating) AnimateAsync(destroyCancellationToken).Forget(); // 그릴 게 생겼으니 그리기 반복을 시작한다
        }

        // 그릴 것(퍼지는 원·풀 게이지)이 남아 있는 동안만 프레임마다 그리고, 다 끝나면 멈춘다
        private async UniTaskVoid AnimateAsync(CancellationToken ct)
        {
            _animating = true;
            try
            {
                // 예전 LateUpdate와 같은 시점(캐릭터가 움직인 뒤)에 그린다
                while (Draw())
                    if (await UniTask.NextFrame(PlayerLoopTiming.PreLateUpdate, ct).SuppressCancellationThrow()) return;
            }
            finally { _animating = false; }
        }

        // 원을 숨기고 놀게 한다
        private static void Hide(Ring r)
        {
            r.StartedAt = -1f;
            if (r.Line != null) r.Line.enabled = false;
        }

        // 한 프레임 그리기: 풀 게이지면 간격마다 파문을 내보내고, 퍼지는 원들을 그린다 (반지름은 커지고 투명해진다)
        // 아직 그릴 것이 남았으면 true
        private bool Draw()
        {
            if (_full && Time.time >= _nextRippleAt)
            {
                Spawn(_rippleDuration, _startRadius, _rippleEndRadius, 0.08f, _fullColor);
                _nextRippleAt = Time.time + _rippleInterval;
            }

            bool anyBusy = false;
            var center = transform.position + Vector3.up * 0.05f;
            foreach (var r in _rings)
            {
                if (!r.Busy) continue;
                float t = (Time.time - r.StartedAt) / r.Duration;
                if (t >= 1f) { Hide(r); continue; }
                anyBusy = true;

                float eased = 1f - (1f - t) * (1f - t);
                float radius = Mathf.Lerp(r.StartRadius, r.EndRadius, eased);
                var c = r.Color;
                c.a *= 1f - t;
                r.Line.startColor = r.Line.endColor = c;
                r.Line.widthMultiplier = Mathf.Lerp(r.StartWidth, 0.02f, t);
                for (int i = 0; i < Segments; i++)
                {
                    float a = i * Mathf.PI * 2f / Segments;
                    r.Line.SetPosition(i, center + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * radius);
                }
            }
            return anyBusy || _full;
        }
    }
}
