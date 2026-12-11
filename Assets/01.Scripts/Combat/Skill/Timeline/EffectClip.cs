using UnityEngine;

namespace MySecondWorld.Combat
{
    // 기존 축2+축3을 그 시각에 발동하는 클립
    // 축2(누구를: TargetSelectorSO) + 축3(무슨 효과: SkillEffectSO)을 묶어 StartTime 시각에 발동하는 클립.
    // 축1(언제)는 SkillDefinition이 타임라인 시작 전에 한 번 대기하므로 여기에 없다.

    // 대상 후보를 어디서 찾을지.
    public enum HitBasis
    {
        [InspectorName("조준 지점")] AimPoint,    // 시전 순간 정해진 조준 지점(마법·범위기). 기존 동작.
        [InspectorName("시전자 몸 앞 (근접)")] CasterFront, // 이 클립이 실행되는 순간 시전자 몸 앞(근접). 닿아야 맞는다.
        [InspectorName("폭심지 주변 (스플래시·장판)")] AroundEpicenter, // 폭심지(화살이 맞은 지점 등) 주변을 이 순간 다시 훑는다 — 스플래시 (2026-12-11 3단계, 사용자 "튕길 때 주변 몹한테 스플래시")
        [InspectorName("조준 방향 줄 따라 (균열)")] AlongAim,        // 시전자에서 조준 지점 쪽으로 _hitForward m 지점을 이 순간 훑는다 — 땅 균열처럼 줄을 따라 차례로 (2026-12-11 3단계)
        [InspectorName("시전자 둘레 (퍼지는 고리)")] AroundCaster,    // 이 순간 시전자 둘레 _hitRadius m를 훑는다 — 반경을 키운 클립 여러 개 = 퍼지는 고리 (2026-12-11 3단계, 검 4번)
    }

    [System.Serializable]
    [SkillClipInfo("타격", SkillClipRole.Hit)]
    public class EffectClip : SkillClip
    {
        [FieldLabel("누구를 맞히나")] [SerializeField] private TargetSelectorSO _targetSelector;
        [SerializeField] private SkillEffectSO[] _effects;

        [FieldLabel("판정 기준")] [Header("판정 기준")]
        [SerializeField] private HitBasis _hitBasis = HitBasis.AimPoint;
        [FieldLabel("앞 거리(m)")] [Tooltip("시전자 몸 앞: 몸 앞 몇 m / 조준 방향 줄 따라: 조준 방향으로 몇 m 지점을 중심으로 판정할지")]
        [SerializeField] private float _hitForward = 1.5f;
        [FieldLabel("판정 반경(m)")] [Tooltip("조준 지점이 아닐 때의 판정 반경(m). 조준 지점은 스킬의 조준 크기를 쓴다")]
        [SerializeField] private float _hitRadius = 1.5f;

        [FieldLabel("피격 단계")] [Header("피격 반응 (행동 실행기가 붙은 대상에게만 적용)")]
        [Tooltip("맞은 쪽의 기본 반응 세기. 버티는 힘이 바닥나면 한 단계 세진다")]
        [SerializeField] private HitLevel _hitLevel = HitLevel.Flinch;
        [FieldLabel("끊는 힘")] [Tooltip("맞은 쪽의 버티는 힘을 이만큼 깎는다")]
        [Min(0f)] [SerializeField] private float _poiseDamage = 20f;

        [FieldLabel("타격감")] [Header("타격감 (히트스톱·흔들림·번쩍임·숫자·전용 이펙트)")]
        [SerializeField] private Feel.HitFeelOptions _feel = new();

        // 스킬 툴 미리보기가 판정 범위를 그리는 데 쓴다 (2026-12-11 F8)
        public HitBasis Basis => _hitBasis;
        public float HitForward => _hitForward;
        public float HitRadius => _hitRadius;

        private static int _monsterMask = -1;
        private static int MonsterMask => _monsterMask != -1 ? _monsterMask : (_monsterMask = LayerMask.GetMask("Monster"));

        public override void Execute(SkillContext ctx)
        {
            // 툴에서 막 추가한 빈 클립은 슬롯이 비어 있다 — 예외 대신 조용히 건너뛴다.
            if (_targetSelector == null || _effects == null) return;

            // 근접: 시전 때 모아 둔 후보를 쓰지 않고, 지금 이 순간 몸 앞을 다시 훑는다.
            if (_hitBasis == HitBasis.CasterFront && ctx.Caster != null)
            {
                var t = ctx.Caster.transform;
                var point = t.position + t.forward * _hitForward;
                // 시전자의 공격 레이어로 찾는다 (몬스터가 쓰면 Player). 공격 레이어가 없는 옛 호출부는 예전처럼 Monster (2026-12-12 5단계)
                var mask = ctx.TargetLayers.value != 0 ? (int)ctx.TargetLayers : MonsterMask;
                ctx.SetCandidates(SphereAttackResolver.QueryCandidates(ctx.Caster, point, _hitRadius, mask));
                ctx.SetEpicenter(point, _hitRadius);
            }
            // 줄 따라: 시전자 → 조준 지점 방향으로 _hitForward m 지점 (조준 지점은 그대로 두고 판정 중심만 옮긴다)
            else if (_hitBasis == HitBasis.AlongAim && ctx.Caster != null && ctx.Epicenter.HasValue)
            {
                var origin = ctx.Caster.transform.position;
                var dir = ctx.Epicenter.Value - origin;
                dir.y = 0f;
                if (dir.sqrMagnitude < 0.0001f) dir = ctx.Caster.transform.forward;
                var point = origin + dir.normalized * _hitForward;
                ctx.SetCandidates(FirstHitsOnly(ctx, point)); // 앞 지점에서 이미 맞은 대상은 뺀다 (한 줄에 한 번)
            }
            // 퍼지는 고리: 지금 시전자 둘레. 안쪽 고리에서 이미 맞은 대상은 뺀다
            else if (_hitBasis == HitBasis.AroundCaster && ctx.Caster != null)
            {
                ctx.SetCandidates(FirstHitsOnly(ctx, ctx.Caster.transform.position));
            }
            // 스플래시: 맞은 지점 주변의 적 전원 (맞은 대상 포함). 시전자의 공격 레이어로 찾는다
            else if (_hitBasis == HitBasis.AroundEpicenter && ctx.Caster != null && ctx.Epicenter.HasValue)
            {
                var point = ctx.Epicenter.Value;
                ctx.SetCandidates(SphereAttackResolver.QueryCandidates(ctx.Caster, point, _hitRadius, ctx.TargetLayers));
                ctx.SetEpicenter(point, _hitRadius);
            }

            foreach (var target in _targetSelector.GetTargets(ctx))
            {
                var health = target is Component hc ? hc.GetComponentInParent<Health>() : null;
                float hpBefore = health != null ? health.CurrentHP : 0f;

                foreach (var effect in _effects)
                    effect.Apply(target, ctx);

                // 피해를 준 뒤 반응을 정한다. 이 타격으로 죽었으면 사망 쪽이 처리하므로 건너뛴다.
                // 행동 실행기가 없는 대상(옛 전투 프리팹)은 그대로 — 예전 동작과 같다.
                if (!target.IsDead && target is Component c && c.TryGetComponent(out IHitReceiver receiver))
                    receiver.ReceiveHit(_hitLevel, _poiseDamage, ctx.Caster);

                // 실제로 깎인 피해가 있으면 모든 화면에 타격감을 알린다 (무적이라 0이면 없음)
                float dealt = health != null ? hpBefore - health.CurrentHP : 0f;
                if (dealt > 0f && target is Component tc && tc.TryGetComponent(out IHitFeedbackReceiver feedback))
                    feedback.ServerShowHit(BuildFeedback(ctx, tc.transform, dealt, target.IsDead ? HitLevel.None : feedback.LastHitResult));
            }
        }

        // 타격감 재료: 맞은 자리는 맞은 몸 가슴 높이에서 때린 쪽으로 살짝 당긴 곳
        private Feel.HitFeedbackData BuildFeedback(SkillContext ctx, Transform victim, float dealt, HitLevel result)
        {
            var point = victim.position + Vector3.up * 1f;
            if (ctx.Caster != null) point = Vector3.Lerp(point, ctx.Caster.transform.position + Vector3.up * 1f, 0.2f);
            uint attackerId = ctx.Caster != null && ctx.Caster.TryGetComponent(out Mirror.NetworkIdentity id) ? id.netId : 0u;
            return new Feel.HitFeedbackData
            {
                Damage = dealt,
                Point = point,
                Level = result,
                AttackerNetId = attackerId,
                Style = Feel.DamageNumberStyle.Normal, // 치명타·허약이 생기면 여기서 정한다
                StopScale = _feel.HitStopScale,
                ShakeScale = _feel.ShakeScale,
                Flash = _feel.Flash,
                Number = _feel.DamageNumber,
                FxHash = _feel.FxHash,
            };
        }

        // point 둘레 _hitRadius 안의 후보 중 이번 스킬 실행에서 아직 차례 판정에 안 맞은 대상만 (맞은 것으로 기록한다)
        private System.Collections.Generic.List<IDamageable> FirstHitsOnly(SkillContext ctx, Vector3 point)
        {
            var fresh = new System.Collections.Generic.List<IDamageable>();
            foreach (var c in SphereAttackResolver.QueryCandidates(ctx.Caster, point, _hitRadius, ctx.TargetLayers))
                if (ctx.SequenceHits.Add(c)) fresh.Add(c);
            return fresh;
        }
    }
}