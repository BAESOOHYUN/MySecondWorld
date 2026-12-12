using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // 남는 효과 클립 (2026-12-11 전투 개편 3-③ 마법 세트): 그 자리에 '따로 도는 타임라인'을 남긴다.
    // 얼음 장판(몇 초 동안 반복 피해)·회오리(끌어당기기)·운석(예고 뒤 낙하)처럼 시전자가 다음 행동을 해도 끝까지 이어져야 하는 것에 쓴다.
    // 본 타임라인 안의 클립은 시전자가 다음 행동·피격으로 끊으면 같이 멈추지만, 여기 넣은 클립은 시전자가 사라질 때만 멈춘다.
    //   서버(판정): 안쪽 타임라인의 판정 클립(타격·끌어당기기)을 돌린다
    //   각 화면(연출): 안쪽 타임라인의 연출 클립(VFX·SFX·예고 장판)을 돌린다
    // 시간은 이 클립의 시작 시간 기준. 본 스킬의 길이(행동이 이어지는 시간)에는 들어가지 않는다.
    [Serializable]
    [SkillClipInfo("설치 효과", SkillClipRole.Spawn, Order = 1,
        Description = "조준한 곳에 얼음 장판, 회오리, 운석 같은 것을 설치합니다. 내가 다른 행동을 해도 끝까지 계속됩니다.")]
    public class LingerClip : SkillClip
    {
        [Tooltip("설치한 곳에서 일어나는 일입니다. 내가 다른 행동을 해도 끝까지 계속됩니다")]
        [SerializeReference] private List<SkillClip> _timeline = new();

        public override bool RunsOnBothSides => true;
        // 안쪽 타임라인 (툴이 읽는다)
        public IReadOnlyList<SkillClip> Timeline => _timeline;

        // 안쪽 타임라인이 끝나는 시각(초, 이 클립 시작 기준). 툴 표시용 — 본 스킬 길이에는 안 들어간다
        public float LingerLength
        {
            get
            {
                float end = 0f;
                foreach (var clip in _timeline)
                    if (clip != null) end = Mathf.Max(end, clip.StartTime + clip.Duration);
                return end;
            }
        }

        // 본 타임라인의 끊김과 상관없는 새 컨텍스트로 안쪽 타임라인을 띄운다 (판정 실행이면 판정만, 화면 실행이면 연출만)
        public override void Execute(SkillContext ctx)
        {
            if (ctx.Caster == null || _timeline.Count == 0) return;
            var own = new SkillContext(ctx.Caster, ctx.Candidates, ctx.Power)
            {
                Target = ctx.Target,
                TargetLayers = ctx.TargetLayers,
                IsJudge = ctx.IsJudge,
                Seed = ctx.Seed,
                Skill = ctx.Skill,
            };
            if (ctx.Epicenter.HasValue) own.SetEpicenter(ctx.Epicenter.Value, ctx.SplashRadius);
            Run(own, ctx.IsJudge ? ClipFilter.GameplayOnly : ClipFilter.CosmeticOnly).Forget();
        }

        // 시전자가 파괴될 때(씬 전환·접속 끊김)까지만 재생한다
        private async UniTaskVoid Run(SkillContext ctx, ClipFilter filter)
        {
            var token = ctx.Caster.GetCancellationTokenOnDestroy();
            try { await SkillTimelinePlayer.Play(_timeline, ctx, filter, token); }
            catch (OperationCanceledException) { }
            catch (Exception e) { Debug.LogException(e); }
        }
    }
}
