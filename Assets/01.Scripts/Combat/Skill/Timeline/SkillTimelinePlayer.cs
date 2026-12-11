using UnityEngine;
using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;

namespace MySecondWorld.Combat
{
    // 어떤 클립을 실행할지: 전부 / 서버용(타격 판정 등) / 클라용(이펙트·사운드·애니)
    public enum ClipFilter { All, GameplayOnly, CosmeticOnly }

    public static class SkillTimelinePlayer
    {
        // 클립 목록을 시간순으로 훑으면서, 각 클립의 시각이 될 때까지 기다렸다가 실행
        // ct: 행동 실행기가 행동을 끊을 때(다음 행동·피격·사망) 남은 클립을 실행하지 않게 멈추는 신호.
        //     끊기면 OperationCanceledException이 나가므로 부르는 쪽이 잡는다. 기본값이면 끝까지 재생(예전 동작).
        public static async UniTask Play(IReadOnlyList<SkillClip> clips, SkillContext ctx, ClipFilter filter = ClipFilter.All,
            System.Threading.CancellationToken ct = default)
        {
            var sorted = new List<SkillClip>(clips);
            sorted.RemoveAll(c => c == null
                || (filter == ClipFilter.GameplayOnly && c.IsCosmetic)
                || (filter == ClipFilter.CosmeticOnly && !c.IsCosmetic && !c.RunsOnBothSides));
            // 애니메이션 클립은 제때(0초) 재생하고, 나머지는 타격 프레임까지의 시간(TimeOffset)만큼 늦춘다.
            float Start(SkillClip c) => c is AnimClip ? c.StartTime : c.StartTime + ctx.TimeOffset;
            sorted.Sort((a,b) => Start(a).CompareTo(Start(b)));

            // elapsed(경과시간)로 "지난 시간"을 직접 추적하는 이유는
            // 클립마다 처음부터 기다리면 시간이 누적돼서 밀리기 때문
            if (ct.CanBeCanceled) ctx.Cancellation = ct; // 오래 이어지는 클립이 끊김을 알 수 있게

            float elapsed = 0f;
            foreach (var clip in sorted)
            {
                float start = Start(clip);
                float wait = start - elapsed;
                if (wait > 0f)
                {
                    await UniTask.Delay(TimeSpan.FromSeconds(wait), cancellationToken: ct);
                    elapsed = start;
                }
                ct.ThrowIfCancellationRequested();
                clip.Execute(ctx);
            }
        }
    }
}

// StartTime
//모션 시작: 0.0초
//폭발 이펙트: 0.4초
//데미지: 0.4초

// "다음 클립 시각까지 남은 시간만큼 자고, 깨어나면 실행"

//시간축(초)   0.0 ─────────────── 0.4 ───────────────
//정렬된 clips[모션]              [이펙트][데미지]
//                │                  │        │
//elapsed       0.0                   0.4      0.4
//wait          0.0 - 0.0 = 0         0.4-0.0  0.4-0.4
//              = 0                   = 0.4초  = 0
//동작          바로 실행 ▶         0.4초 잠듦 → 실행 ▶ → (잠 안 자고) 바로 실행 ▶