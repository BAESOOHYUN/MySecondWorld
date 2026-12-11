using System;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // 떠다니는 이펙트 클립 (2026-12-11 전투 개편 3-③ 캐스터 모으기): 시전자 둘레를 빙글빙글 돌며 둥둥 떠다니고, 시간이 갈수록 커진다.
    // 모으기 자세 스킬에 넣으면 모을수록 불덩이가 커지는 연출이 된다. 모으기를 놓거나 끊기면(타임라인 끊김 신호) 바로 사라진다.
    // 보여주기만 하므로 각 화면이 각자 재생한다.
    [Serializable]
    [SkillClipInfo("떠다니는 이펙트", SkillClipRole.Presentation)]
    public class OrbitVfxClip : SkillClip
    {
        [FieldLabel("이펙트")] [SerializeField] private GameObject _prefab;
        [FieldLabel("도는 반지름(m)")] [Min(0f)] [SerializeField] private float _radius = 0.9f;
        [FieldLabel("높이(m)")] [SerializeField] private float _height = 1.5f;
        [FieldLabel("도는 속도(도/초)")] [SerializeField] private float _turnSpeed = 140f;
        [FieldLabel("둥둥 폭(m)")] [Tooltip("위아래로 흔들리는 폭")]
        [Min(0f)] [SerializeField] private float _bob = 0.12f;
        [FieldLabel("처음 크기")] [Min(0.01f)] [SerializeField] private float _startScale = 0.3f;
        [FieldLabel("최대 크기")] [Min(0.01f)] [SerializeField] private float _endScale = 1.6f;
        [FieldLabel("다 커지는 시간(초)")] [Tooltip("이 시간 동안 처음 크기 → 최대 크기로 커진다 (모으기 마지막 단계 시간에 맞추면 좋다)")]
        [Min(0.01f)] [SerializeField] private float _growTime = 1.2f;
        [FieldLabel("최대 유지 시간(초)")] [Tooltip("끊김 신호가 없어도 이 시간이 지나면 사라진다 (안전장치)")]
        [Min(0.1f)] [SerializeField] private float _maxLifetime = 10f;

        public override bool IsCosmetic => true;
        public override float Duration => _growTime;
        public GameObject Prefab => _prefab;

        // 이펙트를 만들고 따라다니기를 시작한다
        public override void Execute(SkillContext ctx)
        {
            if (_prefab == null || ctx.Caster == null || !Application.isPlaying) return;
            var instance = UnityEngine.Object.Instantiate(_prefab, PositionAt(ctx.Caster.transform, 0f), Quaternion.identity);
            foreach (var ps in instance.GetComponentsInChildren<ParticleSystem>(true))
            {
                var main = ps.main;
                main.scalingMode = ParticleSystemScalingMode.Hierarchy; // 부모 크기를 따라 커지게
            }
            Follow(instance, ctx).Forget();
        }

        // 매 프레임 시전자 둘레로 옮기고 키운다. 끊기거나 시전자가 사라지면 치운다
        private async UniTaskVoid Follow(GameObject instance, SkillContext ctx)
        {
            var caster = ctx.Caster;
            var token = ctx.Cancellation;
            var baseScale = _prefab.transform.localScale;
            float elapsed = 0f;
            try
            {
                while (instance != null && caster != null && !token.IsCancellationRequested && elapsed < _maxLifetime)
                {
                    instance.transform.position = PositionAt(caster.transform, elapsed);
                    instance.transform.localScale = baseScale * Mathf.Lerp(_startScale, _endScale, elapsed / _growTime);
                    await UniTask.Yield(PlayerLoopTiming.Update);
                    elapsed += Time.deltaTime;
                }
            }
            finally
            {
                if (instance != null)
                {
                    if (Application.isPlaying) UnityEngine.Object.Destroy(instance);
                    else UnityEngine.Object.DestroyImmediate(instance); // 플레이 종료 도중이면 바로 (남은 물체 방지, 분홍 장판 사건과 같은 이유)
                }
            }
        }

        // elapsed초째 위치: 시전자 둘레 각도 + 높이 + 둥둥
        private Vector3 PositionAt(Transform caster, float elapsed)
        {
            var around = Quaternion.Euler(0f, caster.eulerAngles.y + 90f + elapsed * _turnSpeed, 0f) * Vector3.forward * _radius;
            return caster.position + around + Vector3.up * (_height + Mathf.Sin(elapsed * 4f) * _bob);
        }
    }
}
