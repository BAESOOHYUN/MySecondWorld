using UnityEngine;

namespace MySecondWorld.Combat
{
    // 하늘로 뻗는 빛 기둥 (2026-12-13 8단계, 애월의 심판). 프리팹에 붙여 두면 '이펙트' 클립이 만들 때
    // 이 오브젝트 자리에서 위로 솟고, 일렁이다가, 앞(시전자가 보는 타겟 쪽)으로 쿵 내려친 뒤 가늘어지며 사라진다. 따라다니기면 빛도 같이 움직인다.
    public class LightBeamEffect : MonoBehaviour
    {
        [Tooltip("다 솟았을 때 높이(m)")] [Min(1f)] [SerializeField] private float _height = 30f;
        [Tooltip("솟아오르는 시간(초)")] [Min(0.01f)] [SerializeField] private float _riseTime = 0.35f;
        [Tooltip("빛이 남아 있는 시간(초). '이펙트' 클립의 '보이는 시간'과 맞추세요")]
        [Min(0.1f)] [SerializeField] private float _life = 2.4f;
        [Tooltip("사라지는 시간(초)")] [Min(0.01f)] [SerializeField] private float _fadeTime = 0.3f;
        [Header("앞으로 내려치기")]
        [Tooltip("생긴 뒤 몇 초에 내려치기 시작할지. 0보다 작으면 내려치지 않습니다")] [SerializeField] private float _swingAt = 2.47f;
        [Tooltip("내려치는 데 걸리는 시간(초). 짧을수록 세게 느껴집니다")] [Min(0.01f)] [SerializeField] private float _swingTime = 0.18f;
        [Tooltip("내려친 뒤 바닥에 눕는 빛의 길이(m)")] [Min(1f)] [SerializeField] private float _slamLength = 12f;
        [Tooltip("내려치면서 손 위치가 내려가는 높이(m)")] [Min(0f)] [SerializeField] private float _handDrop = 1f;
        [Tooltip("이 빛이 생기는 높이(m). 내려친 끝이 바닥에 닿게 하는 데 씁니다")] [Min(0f)] [SerializeField] private float _spawnHeight = 2f;
        [Tooltip("보는 쪽 앞으로 옮기는 거리(m). 치켜든 칼 위치에 맞춥니다")] [SerializeField] private float _forwardOffset;
        [SerializeField] private float _outerWidth = 0.9f;
        [SerializeField] private float _innerWidth = 0.3f;
        [SerializeField] private Color _outerColor = new(1f, 0.55f, 0.1f, 0.55f);
        [SerializeField] private Color _innerColor = new(1f, 0.95f, 0.8f, 1f);

        private LineRenderer _outer, _inner;
        private float _age;

        // 선을 만들고 처음 모습을 그린다
        private void Start() => Draw(0f);

        // 스킬 툴 미리보기: 그 나이(초)의 모습을 직접 그린다
        public void PreviewAt(float age)
        {
            _age = age;
            Draw(age);
        }

        // 매 프레임: 솟고, 일렁이고, 사라진다
        private void LateUpdate()
        {
            _age += Time.deltaTime;
            Draw(_age);
        }

        // 선 하나를 만든다
        private LineRenderer Create(string name)
        {
            var line = GroundShapeLines.Create(transform, name, null);
            line.loop = false;
            line.positionCount = 2;
            line.enabled = true;
            return line;
        }

        // 나이 age(초)에 맞게 그린다
        private void Draw(float age)
        {
            if (_outer == null)
            {
                _outer = Create("BeamOuter");
                _inner = Create("BeamInner");
            }
            float rise = Mathf.SmoothStep(0f, 1f, age / _riseTime);
            float left = Mathf.Clamp01((_life - age) / _fadeTime);       // 1 → 0: 사라지는 중
            float flicker = 1f + Mathf.Sin(age * 40f) * 0.08f;
            Set(_outer, _outerWidth * left * flicker, _outerColor, left, rise);
            Set(_inner, _innerWidth * left, _innerColor, left, rise);
        }

        // 지금 빛의 두 끝: 솟아 있다가, 내려치는 동안 위 → 앞쪽 바닥으로 점점 빠르게 기운다
        private void Ends(float rise, out Vector3 from, out Vector3 to)
        {
            float swing = _swingAt < 0f ? 0f : Mathf.Clamp01((_age - _swingAt) / _swingTime);
            swing *= swing;
            var forward = transform.forward;
            forward.y = 0f;
            from = transform.position + forward.normalized * _forwardOffset + Vector3.down * (_handDrop * swing);
            var down = forward.normalized * _slamLength + Vector3.down * Mathf.Max(0f, _spawnHeight - _handDrop - 0.15f);
            var direction = Vector3.Slerp(Vector3.up, down.normalized, swing);
            to = from + direction * Mathf.Lerp(_height * rise, down.magnitude, swing);
        }

        // 선 하나의 위치·굵기·색
        private void Set(LineRenderer line, float width, Color color, float alpha, float rise)
        {
            Ends(rise, out var from, out var to);
            line.SetPosition(0, from);
            line.SetPosition(1, to);
            line.widthMultiplier = width;
            color.a *= alpha;
            line.startColor = color;
            color.a *= 0.3f; // 위로 갈수록 옅게
            line.endColor = color;
        }
    }
}
