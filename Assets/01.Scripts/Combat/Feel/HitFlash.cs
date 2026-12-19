using System.Collections.Generic;
using UnityEngine;

namespace MySecondWorld.Combat.Feel
{
    // 맞은 몸이 잠깐 하얗게 번쩍이는 연출 (2026-12-12 6단계).
    // 머티리얼을 복사하지 않고 렌더러별 MaterialPropertyBlock으로 기본 색만 밝게 덮었다가 되돌린다.
    // 맞은 쪽 ActionRunner 오브젝트에 필요할 때 자동으로 붙는다.
    // 번쩍이는 동안만 컴포넌트를 켜 둔다 — 평소엔 Update가 아예 불리지 않는다 (2026-12-19)
    public class HitFlash : MonoBehaviour
    {
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");

        private const float Strength = 3f; // 번쩍일 때 기본 색에 곱하는 밝기 (1보다 크면 텍스처가 하얗게 날아간다)

        private readonly List<Renderer> _renderers = new();
        private MaterialPropertyBlock _block;
        private float _duration;
        private float _until;
        private bool _active;

        // 번쩍인다: duration초 동안 가장 밝게 시작해 서서히 원래대로
        public void Flash(float duration)
        {
            if (_renderers.Count == 0) CollectRenderers();
            _block ??= new MaterialPropertyBlock();
            _duration = Mathf.Max(0.02f, duration);
            _until = Time.unscaledTime + _duration;
            _active = true;
            enabled = true; // 번쩍이는 동안만 Update를 돌린다
        }

        // 몸에 붙은 메시 렌더러를 모아 둔다 (파티클·선·글자 렌더러는 제외)
        private void CollectRenderers()
        {
            foreach (var r in GetComponentsInChildren<Renderer>(true))
                if (r is SkinnedMeshRenderer || r is MeshRenderer) _renderers.Add(r);
        }

        // 남은 시간에 따라 밝기를 줄이고, 끝나면 덮어쓴 값을 걷어낸다
        private void Update()
        {
            if (!_active) return;
            float left = _until - Time.unscaledTime;
            if (left <= 0f) { Clear(); return; }

            float k = left / _duration; // 1 → 0
            var color = Color.white * Mathf.Lerp(1f, Strength, k);
            color.a = 1f;
            foreach (var r in _renderers)
            {
                if (r == null) continue;
                r.GetPropertyBlock(_block);
                _block.SetColor(BaseColorId, color);
                _block.SetColor(ColorId, color);
                r.SetPropertyBlock(_block);
            }
        }

        // 덮어쓴 값을 지운다
        private void Clear()
        {
            _active = false;
            foreach (var r in _renderers) if (r != null) r.SetPropertyBlock(null);
            enabled = false; // 다음 번쩍임까지 Update를 멈춘다
        }

        private void OnDisable() { if (_active) Clear(); }
    }
}
