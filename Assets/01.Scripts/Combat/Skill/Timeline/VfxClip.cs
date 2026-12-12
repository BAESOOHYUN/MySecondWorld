
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // 이펙트를 어디에 붙일지 정하는 enum
    public enum VfxAnchor
    {
        [InspectorName("내 자리")] Caster,     // 시전자 위치 (버프, 기모으기)
        [InspectorName("조준한 곳·맞은 곳")] Epicenter,  // 폭심지 (폭발, 스플래시)
    }

    // 이펙트가 생긴 뒤 어떻게 움직이는가
    public enum VfxMotion
    {
        [InspectorName("생긴 자리에 그대로")] Stay,
        [InspectorName("나를 따라다니기")] Follow,
        [InspectorName("내 주위 돌기")] Orbit,     // 힘을 모으는 불덩이. 행동이 끊기면 사라진다
    }

    // 이펙트를 생성하는 클립 (Visual Effect (시각))

    [System.Serializable]
    [SkillClipInfo("이펙트", SkillClipRole.Presentation, Order = 0,
        Description = "이펙트를 보여줍니다. 생긴 자리에 두거나, 나를 따라다니거나, 내 주위를 돌게 할 수 있습니다. 보이기만 합니다.")]
    public class VfxClip : SkillClip
    {
        [FieldLabel("이펙트")] [SerializeField] private GameObject _prefab;
        [FieldLabel("움직임")] [Tooltip("'생긴 자리'는 '어디에'에서 고른 곳(내 자리 또는 조준한 곳·맞은 곳)입니다. 그대로 두면 내가 움직여도 거기 남습니다. '내 주위 돌기'는 행동이 끊기면 바로 사라집니다")]
        [SerializeField] private VfxMotion _motion;
        [FieldLabel("어디에")] [SerializeField] private VfxAnchor _anchor;
        [FieldLabel("위치 옮기기")] [SerializeField] private Vector3 _offset;
        [FieldLabel("보이는 시간(초)")] [SerializeField] private float _lifetime = 2f;
        [FieldLabel("모으기가 끝날 때까지 남기")] [Tooltip("모으는 자세에서 씁니다. 켜면 '보이는 시간'과 상관없이 남아 있다가, 손을 떼거나 끊기면 바로 사라집니다")]
        [SerializeField] private bool _keepUntilCancel;
        [FieldLabel("크기(몇 배)")] [Tooltip("1이 원래 크기입니다")]
        [Min(0.01f)] [SerializeField] private float _scale = 1f;
        [FieldLabel("색 바꾸기")] [Tooltip("흰색이면 원래 색 그대로입니다. 다른 색을 고르면 그 색으로 바꿉니다 (예: 나뭇잎을 분홍으로 하면 꽃잎)")]
        [SerializeField] private Color _tint = Color.white;
        [FieldLabel("원래 기울기 살리기")] [Tooltip("바닥 장판이나 회오리가 옆으로 누워 보이면 켜세요")]
        [SerializeField] private bool _keepPrefabTilt;
        [FieldLabel("돌려 놓기(도)")] [Tooltip("Y는 좌우로 돌리기, Z는 뒤집기(반대 방향 베기)입니다")]
        [SerializeField] private Vector3 _rotation;

        [FieldLabel("몸에서 떨어진 거리(m)")] [Min(0f)] [SerializeField] private float _orbitRadius = 0.9f;
        [FieldLabel("높이(m)")] [SerializeField] private float _orbitHeight = 1.5f;
        [FieldLabel("도는 빠르기(1초에 몇 도)")] [SerializeField] private float _orbitSpeed = 140f;
        [FieldLabel("위아래 흔들림(m)")] [Tooltip("돌면서 위아래로 오르내리는 정도입니다. 0이면 같은 높이로 돕니다")]
        [Min(0f)] [SerializeField] private float _orbitBob = 0.12f;
        [FieldLabel("점점 커지기")] [Tooltip("켜면 '크기'에서 '다 컸을 때 크기'까지 서서히 커집니다")]
        [SerializeField] private bool _grow;
        [FieldLabel("다 컸을 때 크기(몇 배)")] [Min(0.01f)] [SerializeField] private float _endScale = 1.6f;
        [FieldLabel("다 커지는 시간(초)")] [Tooltip("힘을 끝까지 모으는 시간과 맞추면 자연스럽습니다")]
        [Min(0.01f)] [SerializeField] private float _growTime = 1.2f;

        private const float KeepLimit = 600f; // '끝날 때까지 남기'의 안전 상한(초)

        // 타임라인 블록의 길이. 돌면서 커지는 것은 다 커지는 데까지만 (최대 유지 시간은 길게 잡아 두므로)
        public override float Duration => _motion == VfxMotion.Orbit && _grow ? _growTime : _lifetime;

        public float Lifetime => _lifetime;      // 화면에 남는 시간
        public VfxMotion Motion => _motion;
        public bool Grows => _grow;

        // 스킬 툴의 미리보기가 읽는 통로(읽기 전용).
        public GameObject Prefab => _prefab;
        public VfxAnchor Anchor => _anchor;
        public Vector3 Offset => _offset;

        public override bool IsCosmetic => true;

        // 이펙트를 만들고, 움직임과 커지기를 건다
        public override void Execute(SkillContext ctx)
        {
            if (_prefab == null || ctx.Caster == null) return;
            var caster = ctx.Caster.transform;
            bool orbit = _motion == VfxMotion.Orbit;
            if (orbit && !Application.isPlaying) return; // 도는 것은 매 프레임 옮겨야 해서 플레이 중에만

            var position = orbit ? OrbitPosition(caster.position, caster.eulerAngles.y, 0f) : ResolvePosition(ctx);
            var instance = Object.Instantiate(_prefab, position, RotationFor(caster.rotation));
            ApplyLook(instance);
            if (_motion == VfxMotion.Follow) instance.transform.SetParent(caster, true);

            if (orbit) { Circle(instance, ctx).Forget(); return; }
            if (_grow) Grow(instance).Forget();
            if (_keepUntilCancel && Application.isPlaying) RemoveOnCancel(instance, ctx.Cancellation);
            else Object.Destroy(instance, _lifetime);
        }

        // 행동(모으기)이 끝나는 순간 치운다. 끝 신호가 없는 곳에 잘못 켜도 남지 않게 아주 긴 시간 뒤에는 치운다
        private static void RemoveOnCancel(GameObject instance, System.Threading.CancellationToken token)
        {
            Object.Destroy(instance, KeepLimit);
            token.Register(() => { if (instance != null) Object.Destroy(instance); });
        }

        // 다 커질 때까지 크기를 키운다
        private async UniTaskVoid Grow(GameObject instance)
        {
            for (float t = 0f; instance != null && t < _growTime; t += Time.deltaTime)
            {
                instance.transform.localScale = ScaleAt(t);
                await UniTask.Yield(PlayerLoopTiming.Update);
            }
            if (instance != null) instance.transform.localScale = ScaleAt(_growTime);
        }

        // 시전자 둘레를 돌린다. 행동이 끊기거나 시간이 다 되거나 시전자가 사라지면 치운다
        private async UniTaskVoid Circle(GameObject instance, SkillContext ctx)
        {
            var caster = ctx.Caster;
            var token = ctx.Cancellation;
            float elapsed = 0f;
            try
            {
                float limit = _keepUntilCancel ? KeepLimit : _lifetime;
                while (instance != null && caster != null && !token.IsCancellationRequested && elapsed < limit)
                {
                    instance.transform.position = OrbitPosition(caster.transform.position, caster.transform.eulerAngles.y, elapsed);
                    instance.transform.localScale = ScaleAt(elapsed);
                    await UniTask.Yield(PlayerLoopTiming.Update);
                    elapsed += Time.deltaTime;
                }
            }
            finally
            {
                if (instance != null)
                {
                    if (Application.isPlaying) Object.Destroy(instance);
                    else Object.DestroyImmediate(instance); // 플레이를 끄는 도중이면 바로 (물체가 남지 않게)
                }
            }
        }

        // 돌 때 elapsed초째 위치: 시전자 둘레 각도 + 높이 + 흔들림 (게임과 스킬 툴 미리보기가 같이 쓴다)
        public Vector3 OrbitPosition(Vector3 casterPosition, float casterYaw, float elapsed)
        {
            var around = Quaternion.Euler(0f, casterYaw + 90f + elapsed * _orbitSpeed, 0f) * Vector3.forward * _orbitRadius;
            return casterPosition + around + Vector3.up * (_orbitHeight + Mathf.Sin(elapsed * 4f) * _orbitBob);
        }

        // elapsed초째 크기 (커지지 않으면 늘 '크기')
        public Vector3 ScaleAt(float elapsed) =>
            _prefab.transform.localScale * (_grow ? Mathf.Lerp(_scale, _endScale, elapsed / _growTime) : _scale);

        // 이펙트를 놓을 회전: 시전자 방향 + 회전 보정, (켜져 있으면) 거기에 프리팹 원래 기울기를 더한다 (게임과 툴 미리보기가 같이 쓴다)
        public Quaternion RotationFor(Quaternion casterRotation)
        {
            var rotation = casterRotation * Quaternion.Euler(_rotation);
            return _keepPrefabTilt && _prefab != null ? rotation * _prefab.transform.localRotation : rotation;
        }

        // 크기 배율·색 바꾸기를 instance에 입힌다 (게임과 스킬 툴 미리보기가 같이 쓴다, 2026-12-11 F8)
        public void ApplyLook(GameObject instance)
        {
            if (_grow || !Mathf.Approximately(_scale, 1f)) Scale(instance, _scale);
            if (_tint != Color.white) Tint(instance, _tint);
        }

        // 이펙트 전체 크기를 scale배로. 파티클은 기본으로 부모 크기를 무시해서, 부모 크기를 따르게(Hierarchy) 바꾼다
        private static void Scale(GameObject instance, float scale)
        {
            instance.transform.localScale *= scale;
            foreach (var ps in instance.GetComponentsInChildren<ParticleSystem>(true))
            {
                var main = ps.main;
                main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            }
        }

        // 이펙트 안 모든 파티클의 시작 색을 tint로 바꾼다. 투명도는 원래 값을 두고, 두 색 사이 무작위면 어두운 쪽을 조금 어둡게 해 색 차이를 남긴다.
        // 곱하기가 아니라 바꾸기인 이유: 원래 색이 진하면(초록 나뭇잎) 곱해도 원래 색이 남는다 (2026-12-11 꽃잎 시험)
        private static void Tint(GameObject instance, Color tint)
        {
            foreach (var ps in instance.GetComponentsInChildren<ParticleSystem>(true))
            {
                var main = ps.main;
                var c = main.startColor;
                if (c.mode == ParticleSystemGradientMode.Color) main.startColor = WithAlpha(tint, c.color.a);
                else if (c.mode == ParticleSystemGradientMode.TwoColors)
                    main.startColor = new ParticleSystem.MinMaxGradient(WithAlpha(tint * 0.8f, c.colorMin.a), WithAlpha(tint, c.colorMax.a));
            }
        }

        // color의 투명도만 alpha로 바꾼 색
        private static Color WithAlpha(Color color, float alpha) => new(color.r, color.g, color.b, alpha);

        private Vector3 ResolvePosition(SkillContext ctx)
        {
            Vector3 basePos = _anchor == VfxAnchor.Epicenter && ctx.Epicenter.HasValue
                ? ctx.Epicenter.Value
                : ctx.Caster.transform.position;

            return basePos + _offset;
        }
    }
}