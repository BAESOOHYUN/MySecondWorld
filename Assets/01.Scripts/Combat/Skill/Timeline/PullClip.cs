using System;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.AI;

namespace MySecondWorld.Combat
{
    // 끌어당기기 클립 (2026-12-11 전투 개편 3-③, 결정 S3-28 회오리 '묶어 두기'):
    // 이 구간 동안 중심 둘레 _radius 안의 적을 계속 가운데로 끌어당긴다.
    // 서버만 위치를 옮긴다 — 적의 위치 동기화(NetworkTransform)가 모든 화면에 보여준다.
    // 길찾기(NavMeshAgent)가 켜진 적은 길찾기 이동으로 밀어 서로 싸우지 않게 한다.
    // 아직 플레이어는 못 끌어당긴다 (플레이어 위치는 주인 화면이 정하므로, 적이 쓰려면 따로 만들어야 함).
    [Serializable]
    [SkillClipInfo("끌어당기기", SkillClipRole.Hit, Order = 1,
        Description = "잠시 동안 범위 안의 적을 가운데로 끌어당깁니다. 피해는 주지 않습니다.")]
    public class PullClip : SkillClip
    {
        [FieldLabel("길이(초)")] [Min(0.05f)] [SerializeField] private float _duration = 2f;
        [FieldLabel("끌어당기는 반경(m)")] [Min(0.5f)] [SerializeField] private float _radius = 5f;
        [FieldLabel("당기는 빠르기(1초에 몇 m)")] [Min(0.1f)] [SerializeField] private float _speed = 4f;
        [FieldLabel("멈추는 거리(m)")] [Tooltip("가운데에서 이 거리까지만 끌어옵니다. 적끼리 겹치지 않게 합니다")]
        [Min(0f)] [SerializeField] private float _stopDistance = 0.8f;
        [FieldLabel("내 주위로 끌기")] [Tooltip("끄면 조준한 곳으로, 켜면 나에게로 끌어옵니다")]
        [SerializeField] private bool _aroundCaster;

        public override float Duration => _duration;
        // 툴 미리보기용
        public float Radius => _radius;

        // 서버(판정 실행)에서만 끌어당기기를 시작한다
        public override void Execute(SkillContext ctx)
        {
            if (!ctx.IsJudge || ctx.Caster == null) return;
            Pull(ctx).Forget();
        }

        // 구간 동안 매 프레임 범위 안 적을 가운데로 옮긴다. 시전자가 사라지거나 타임라인이 끊기면 멈춘다
        private async UniTaskVoid Pull(SkillContext ctx)
        {
            var caster = ctx.Caster;
            var token = ctx.Cancellation;
            float end = Time.time + _duration;
            while (Time.time < end)
            {
                if (caster == null || token.IsCancellationRequested) return;
                var center = _aroundCaster || !ctx.Epicenter.HasValue ? caster.transform.position : ctx.Epicenter.Value;
                foreach (var d in SphereAttackResolver.QueryCandidates(caster, center, _radius, ctx.TargetLayers))
                    if (d is Component c && MySecondWorld.Network.MatchScope.Same(caster, c.gameObject))
                        PullOne(c.transform, center);
                await UniTask.Yield(PlayerLoopTiming.Update);
            }
        }

        // 한 대상을 이번 프레임만큼 가운데로 (높이는 그대로)
        private void PullOne(Transform t, Vector3 center)
        {
            var to = center - t.position;
            to.y = 0f;
            float dist = to.magnitude;
            if (dist <= _stopDistance) return;
            var step = to / dist * Mathf.Min(_speed * Time.deltaTime, dist - _stopDistance);
            if (t.TryGetComponent(out NavMeshAgent agent) && agent.enabled && agent.isOnNavMesh) agent.Move(step);
            else t.position += step;
        }
    }
}
