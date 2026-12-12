using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // 판정 클립 (2026-12-12 스킬 구조 개편 R1): [언제] [누구에게] [무엇을].
    //   언제 = 시작 시간 + 반복(N초 간격 M번)
    //   누구에게 = JudgeTarget (중심·모양·크기·몇 명)
    //   무엇을 = JudgeEffect 목록 (피해·경직 …)
    // 옛 타격 클립(EffectClip)과 나란히 동작한다. 자동 변환(R2)이 끝나면 옛 것을 지운다. 서버(판정)에서만 실행된다.
    [Serializable]
    [SkillClipInfo("판정", SkillClipRole.Hit, Order = 0,
        Description = "이 순간 범위 안에 있는 대상에게 효과를 줍니다. 피해·회복·버프는 모두 이것으로 합니다. '누구에게'와 '무엇을'을 정하세요.")]
    public class JudgeClip : SkillClip
    {
        [FieldLabel("반복 횟수")] [Tooltip("여러 번 연달아 때릴 때 숫자를 올리세요")] [Min(1)] [SerializeField] private int _repeatCount = 1;
        [FieldLabel("반복 간격(초)")] [Tooltip("몇 초마다 한 번씩 때릴지")] [Min(0.05f)] [SerializeField] private float _repeatInterval = 0.3f;
        [SerializeField] private JudgeTarget _target = new();
        [SerializeReference] private List<JudgeEffect> _effects = new();
        [SerializeField] private Feel.HitFeelOptions _feel = new();

        // 툴·미리보기가 읽는 값
        public JudgeTarget Target => _target;
        public IReadOnlyList<JudgeEffect> Effects => _effects;
        public int RepeatCount => Mathf.Max(1, _repeatCount);
        public float RepeatInterval => _repeatInterval;

        // 반복하는 동안 행동이 이어진다
        public override float Duration => (Mathf.Max(1, _repeatCount) - 1) * _repeatInterval;

        public override void Execute(SkillContext ctx)
        {
            Judge(ctx);
            if (_repeatCount > 1) Repeat(ctx).Forget();
        }

        // 남은 횟수를 간격마다 판정한다. 행동이 끊기면 같이 멈춘다. 처음 시각 기준으로 재서 밀리지 않게
        private async UniTaskVoid Repeat(SkillContext ctx)
        {
            var token = ctx.Cancellation;
            float start = Time.time;
            try
            {
                for (int i = 1; i < _repeatCount; i++)
                {
                    float wait = start + i * _repeatInterval - Time.time;
                    if (wait > 0f) await UniTask.Delay(TimeSpan.FromSeconds(wait), cancellationToken: token);
                    if (ctx.Caster == null) return;
                    Judge(ctx);
                }
            }
            catch (OperationCanceledException) { }
        }

        // 한 번의 판정: 대상을 고르고 효과를 순서대로 준 뒤 타격감을 알린다
        private void Judge(SkillContext ctx)
        {
            var effects = new List<JudgeEffect>(_effects);
            effects.RemoveAll(e => e == null);
            effects.Sort((a, b) => a.Order.CompareTo(b.Order));

            foreach (var target in _target.Resolve(ctx, out var center, out var radius))
            {
                var health = target is Component body ? body.GetComponentInParent<Health>() : null;
                float hpBefore = health != null ? health.CurrentHP : 0f;
                foreach (var effect in effects) effect.Apply(target, ctx, center, radius);
                HitFeedbackSender.Send(ctx, target, health, hpBefore, _feel);
            }
        }
    }
}
