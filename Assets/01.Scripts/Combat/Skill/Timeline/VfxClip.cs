
using UnityEngine;

namespace MySecondWorld.Combat
{
    // 이펙트를 어디에 붙일지 정하는 enum
    public enum VfxAnchor
    {
        [InspectorName("시전자")] Caster,     // 시전자 위치 (버프, 기모으기)
        [InspectorName("폭심지 (조준·맞은 지점)")] Epicenter,  // 폭심지 (폭발, 스플래시)
    }

    // 이펙트를 생성하는 클립 (Visual Effect (시각))

    [System.Serializable]
    [SkillClipInfo("VFX", SkillClipRole.Presentation)]
    public class VfxClip : SkillClip
    {
        [FieldLabel("이펙트")] [SerializeField] private GameObject _prefab;
        [FieldLabel("위치 기준")] [SerializeField] private VfxAnchor _anchor;
        [FieldLabel("위치 보정")] [SerializeField] private Vector3 _offset;
        [FieldLabel("남는 시간(초)")] [SerializeField] private float _lifetime = 2f;
        [FieldLabel("크기 배율")] [Tooltip("크기 배율 (2026-12-11 3단계). 같은 이펙트를 고리마다 키울 때")]
        [Min(0.01f)] [SerializeField] private float _scale = 1f;
        [FieldLabel("색 바꾸기")] [Tooltip("색 바꾸기 (2026-12-11 3단계). 흰색 = 원래 색. 그 밖엔 파티클의 시작 색을 이 색으로 바꾼다(투명도는 원래 값 유지) — 예) 나뭇잎 이펙트 + 분홍 = 꽃잎")]
        [SerializeField] private Color _tint = Color.white;
        [FieldLabel("프리팹 기울기 유지")] [Tooltip("켜면 프리팹에 들어 있는 기울기(예: 바닥에 눕힌 장판·세운 회오리)를 살린 채 시전자 방향만 돌린다. 끄면 예전처럼 시전자 방향 그대로 (2026-12-11 장판·회오리가 옆으로 눕던 문제)")]
        [SerializeField] private bool _keepPrefabTilt;
        [FieldLabel("회전 보정(도)")] [Tooltip("시전자 방향을 기준으로 더 돌리는 각도. Y = 좌우로 돌리기, Z = 뒤집기(반대로 베기) (2026-12-12 검 궤적)")]
        [SerializeField] private Vector3 _rotation;
        [FieldLabel("시전자 따라가기")] [Tooltip("켜면 이펙트가 시전자에 붙어 같이 움직인다 (순간이동의 빛 꼬리·버프)")]
        [SerializeField] private bool _followCaster;

        public override float Duration => _lifetime;

        // 스킬 툴의 미리보기가 읽는 통로(읽기 전용).
        public GameObject Prefab => _prefab;
        public VfxAnchor Anchor => _anchor;
        public Vector3 Offset => _offset;

        public override bool IsCosmetic => true;

        public override void Execute(SkillContext ctx)
        {
            if (_prefab == null) return;

            var position = ResolvePosition(ctx);
            var instance = Object.Instantiate(_prefab, position, RotationFor(ctx.Caster.transform.rotation));
            ApplyLook(instance);
            if (_followCaster && ctx.Caster != null) instance.transform.SetParent(ctx.Caster.transform, true);
            Object.Destroy(instance, _lifetime);
        }

        // 이펙트를 놓을 회전: 시전자 방향 + 회전 보정, (켜져 있으면) 거기에 프리팹 원래 기울기를 더한다 (게임과 툴 미리보기가 같이 쓴다)
        public Quaternion RotationFor(Quaternion casterRotation)
        {
            var rotation = casterRotation * Quaternion.Euler(_rotation);
            return _keepPrefabTilt && _prefab != null ? rotation * _prefab.transform.localRotation : rotation;
        }

        // 크기 배율·색 바꾸기를 instance에 입힌다 (게임과 스킬 툴 미리보기가 같이 쓴다, 2026-12-11 F8)
        public void ApplyLook(GameObject instance)
        {
            if (!Mathf.Approximately(_scale, 1f)) Scale(instance, _scale);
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