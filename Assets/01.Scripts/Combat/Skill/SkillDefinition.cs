using Cysharp.Threading.Tasks;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // 스킬 하나 = 타임라인. 언제·누구에게·무엇을은 타임라인의 클립이 정한다.
    // 새 스킬을 만들 때 코드가 늘어나지 않는다 — 에셋에서 부품을 골라 끼우고 시간에 배치하면 끝.
    [CreateAssetMenu(fileName = "Skill_", menuName = "Combat/Skill Definition")]
    public class SkillDefinition : SlotSkill
    {
        // 이름·아이콘·쿨다운 필드는 부모(SlotSkill)에 있다.
        [Header("구성")]
        // 시퀀스: 스킬 안의 시간 배치
        [SerializeReference] private System.Collections.Generic.List<SkillClip> _timeline = new();

        [Header("세기")]
        [Tooltip("이 스킬의 모든 피해와 회복에 곱합니다. 2면 두 배입니다")]
        [Min(0f)] [SerializeField] private float _powerScale = 1f;

        [Tooltip("'조준 없이 바로'는 버튼을 누르면 곧바로 타겟에게 씁니다. 나머지는 버튼을 누른 채 마우스로 고르고, 떼면 씁니다")]
        [SerializeField] private SkillAimShape _aimShape = SkillAimShape.None;
        [Tooltip("얼마나 멀리까지 조준할 수 있는지(m). 행동 목록의 'Max Aim Reach'보다 길게 하지 마세요")]
        [Min(0.5f)] [SerializeField] private float _aimRange = 8f;
        [Tooltip("바닥 위치: 원의 반지름 / 방향: 직선 폭의 절반(m)")]
        [Min(0.1f)] [SerializeField] private float _aimRadius = 2f;
        [Tooltip("부채꼴이 벌어지는 각도. 부채꼴일 때만 씁니다")]
        [Range(5f, 180f)] [SerializeField] private float _aimAngle = 30f;

        // 피해 배율 (행동 실행기가 서버 판정 컨텍스트의 공격력에 곱한다)
        public float PowerScale => _powerScale;

        // 조준 방식·사거리·크기 (입력이 조준 표시를 그리고, 실행기가 조준 지점을 사거리 안으로 자르고 검증한다)
        public SkillAimShape AimShape => _aimShape;
        public float AimRange => _aimRange;
        public float AimRadius => _aimRadius;
        public float AimAngle => _aimAngle;

        // 타임라인 툴이 클립 종류·시작 시간·길이를 읽는 통로(읽기 전용).
        public System.Collections.Generic.IReadOnlyList<SkillClip> Timeline => _timeline;

        // 스킬이 끝나는 시각(초): 가장 늦게 끝나는 클립 기준. 스킬 툴이 전체 길이를 보여줄 때 쓴다.
        public float TotalDuration
        {
            get
            {
                float end = 0f;
                foreach (var clip in _timeline)
                    if (clip != null) end = Mathf.Max(end, clip.StartTime + clip.Duration);
                return end;
            }
        }

        // 행동이 캐릭터를 붙잡는 시간(초): 이펙트가 화면에 남는 시간은 뺀다. 행동 실행기가 쓴다
        // (TotalDuration으로 재면 2~3초짜리 이펙트가 남은 동안 다음 행동을 못 한다).
        public float ActionLength
        {
            get
            {
                float end = 0f;
                foreach (var clip in _timeline)
                    if (clip != null && clip is not VfxClip && clip is not CameraPullClip)
                        end = Mathf.Max(end, clip.StartTime + clip.Duration);
                return end;
            }
        }

        // 서버는 GameplayOnly, 각 클라이언트는 CosmeticOnly로 같은 타임라인을 나눠 실행한다.
        // ct: 행동 실행기가 이 스킬을 중간에 끊을 때 쓰는 신호(끊기면 OperationCanceledException). 기본값이면 끝까지.
        public async UniTask Play(SkillContext ctx, ClipFilter filter,
            System.Threading.CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            // 타격은 타임라인의 판정 클립(JudgeClip)이 자기 시각에 실행한다.
            await SkillTimelinePlayer.Play(_timeline, ctx, filter, ct);
        }
    }
}