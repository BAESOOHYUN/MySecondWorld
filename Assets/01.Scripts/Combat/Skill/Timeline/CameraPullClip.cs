using System;
using Mirror;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // 화면 뒤로 빼기 (2026-12-13 8단계): 큰 기술에서 내 화면의 시점만 잠깐 멀어진다. 다른 사람 화면·판정에는 영향이 없다.
    [Serializable]
    [SkillClipInfo("화면 뒤로 빼기", SkillClipRole.Presentation, Order = 3,
        Description = "내 화면의 시점을 잠깐 뒤로 뺐다가 돌아옵니다. 큰 기술에 씁니다. 다른 사람 화면에는 안 보입니다.")]
    public class CameraPullClip : SkillClip
    {
        [FieldLabel("뒤로 빼는 거리(m)")] [Min(0f)] [SerializeField] private float _distance = 6f;
        [FieldLabel("빠지는 시간(초)")] [Min(0.01f)] [SerializeField] private float _inTime = 0.8f;
        [FieldLabel("머무는 시간(초)")] [Min(0f)] [SerializeField] private float _holdTime = 2f;
        [FieldLabel("돌아오는 시간(초)")] [Min(0.01f)] [SerializeField] private float _outTime = 0.6f;
        [FieldLabel("모으기가 끝날 때까지 머물기")] [Tooltip("모으는 자세에서 씁니다. 켜면 '머무는 시간'과 상관없이 손을 떼거나 끊길 때까지 빠진 채로 있습니다")]
        [SerializeField] private bool _keepUntilCancel;

        // 타임라인 블록의 길이
        public override float Duration => _inTime + _holdTime + _outTime;

        public override bool IsCosmetic => true;

        // 내 캐릭터가 쓴 기술일 때만 내 카메라를 뺀다
        public override void Execute(SkillContext ctx)
        {
            if (!Application.isPlaying || ctx.Caster == null) return;
            if (!ctx.Caster.TryGetComponent(out NetworkIdentity identity) || !identity.isLocalPlayer) return;
            Feel.CombatCameraPull.Play(_distance, _inTime, _keepUntilCancel ? 600f : _holdTime, _outTime, ctx.Cancellation);
        }
    }
}
