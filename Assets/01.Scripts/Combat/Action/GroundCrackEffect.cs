using UnityEngine;

namespace MySecondWorld.Combat
{
    // 땅 균열 이펙트 (2026-12-11 툴 재정비 S3-17: 균열 클립을 없애고 VFX 프리팹으로).
    // 프리팹에 붙여 두면 VFX 클립이 생성할 때 발밑에서 갈라진 금이 사방으로 자라나고, 잠시 남았다가 흐려진다.
    // 첫 갈래는 이 오브젝트의 앞쪽(VFX 클립이 시전자 방향으로 돌려 놓음), 나머지는 둘레에 고르게.
    // 길이·폭·꺾임은 이 오브젝트 크기를 따른다 → VFX 클립의 크기 배율로 작은 균열(도약 착지)·큰 균열(검 4번)을 같은 프리팹으로.
    // 색은 기본 주황·금색 — 빨강은 적 예고 장판 전용 (2026-12-11 F1)
    public class GroundCrackEffect : MonoBehaviour
    {
        [Tooltip("갈라지는 줄의 수. 1이면 앞으로 한 줄")]
        [Min(1)] [SerializeField] private int _branches = 6;
        [Tooltip("가운데에서 몇 m 떨어져 시작할지")]
        [Min(0f)] [SerializeField] private float _startForward = 0.4f;
        [Tooltip("한 줄의 길이(m)")]
        [Min(0.5f)] [SerializeField] private float _length = 6f;
        [Tooltip("끝까지 갈라지는 시간(초)")]
        [Min(0.01f)] [SerializeField] private float _growTime = 0.3f;
        [Tooltip("다 갈라진 뒤 사라지는 시간(초). '이펙트' 클립의 '보이는 시간'은 갈라지는 시간과 이 시간을 더한 것보다 길게 하세요")]
        [Min(0f)] [SerializeField] private float _fadeTime = 0.9f;
        [Tooltip("지그재그로 꺾이는 정도(m)")]
        [Min(0f)] [SerializeField] private float _jitter = 0.25f;
        [SerializeField] private Color _color = new(1f, 0.62f, 0.12f, 1f);
        [Tooltip("선 굵기(m)")]
        [Min(0.01f)] [SerializeField] private float _width = 0.18f;

        private const int Points = 16;

        private LineRenderer[] _lines;
        private Vector3[][] _points;
        private float _age;

        // 갈래마다 지그재그 점을 정하고 선을 만든다 (생성된 그 자리·방향·크기 기준)
        private void Start() => Build();

        // 스킬 툴 미리보기: 에디터에선 Start·Update가 안 돌아서, 그 나이(초)의 모습을 직접 그린다 (2026-12-11 F8)
        public void PreviewAt(float age)
        {
            if (_lines == null) Build();
            _age = age;
            Draw(age);
        }

        // 선을 만든다 (한 번만)
        private void Build()
        {
            if (_lines != null) return;
            float scale = transform.lossyScale.x;
            var origin = transform.position;
            var forward = transform.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.0001f) forward = Vector3.forward;
            forward.Normalize();

            _lines = new LineRenderer[_branches];
            _points = new Vector3[_branches][];
            for (int b = 0; b < _branches; b++)
            {
                var dir = Quaternion.Euler(0f, 360f * b / _branches, 0f) * forward;
                var side = Vector3.Cross(Vector3.up, dir);
                var points = new Vector3[Points];
                for (int i = 0; i < Points; i++)
                {
                    float d = (_startForward + _length * i / (Points - 1)) * scale;
                    float offset = i == 0 ? 0f : Random.Range(-_jitter, _jitter) * scale;
                    points[i] = origin + dir * d + side * offset + Vector3.up * 0.06f;
                }
                _points[b] = points;

                var line = GroundShapeLines.Create(transform, "Crack", null);
                line.loop = false;
                line.widthMultiplier = _width * scale;
                line.startColor = line.endColor = _color;
                line.enabled = true;
                _lines[b] = line;
            }
            Draw(_age);
        }

        // 매 프레임: 자라는 동안은 점을 앞에서부터 드러내고, 다 자란 뒤엔 흐려진다
        private void Update()
        {
            if (_lines == null) return;
            _age += Time.deltaTime;
            Draw(_age);
        }

        // 나이 age(초)에 맞게 선을 그린다
        private void Draw(float age)
        {
            int shown = Mathf.Clamp(Mathf.CeilToInt(Points * age / _growTime), 2, Points);
            var color = _color;
            if (age > _growTime && _fadeTime > 0f) color.a *= Mathf.Clamp01(1f - (age - _growTime) / _fadeTime);
            for (int b = 0; b < _lines.Length; b++)
            {
                var line = _lines[b];
                line.positionCount = shown;
                for (int i = 0; i < shown; i++) line.SetPosition(i, _points[b][i]);
                line.startColor = line.endColor = color;
            }
        }
    }
}
