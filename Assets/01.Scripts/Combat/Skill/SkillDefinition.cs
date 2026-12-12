using Cysharp.Threading.Tasks;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // 스킬 하나 = 축1(발동 타이밍) + 타임라인(시퀀스).
    // 축2(타겟팅)·축3(효과)는 타임라인의 효과 클립(EffectClip) 안에 있다 — 때리는 순간마다 한 벌씩.
    // 새 스킬을 만들 때 코드가 늘어나지 않는다 — 에셋에서 부품을 골라 끼우고 시간에 배치하면 끝.
    [CreateAssetMenu(fileName = "Skill_", menuName = "Combat/Skill Definition")]
    public class SkillDefinition : SlotSkill, ISkill
    {
        // 이름·아이콘·쿨다운 필드는 부모(SlotSkill)에 있다.
        [Header("구성")]
        [SerializeField] private CastTimingSO _castTiming; // 축1
        [SerializeReference] private System.Collections.Generic.List<SkillClip> _timeline = new(); // 시퀀스: 스킬 안의 시간 배치

        [Header("수치 (2026-12-11 2단계)")]
        [Tooltip("피해 배율. 시전자 공격력에 곱한다 (행동 실행기로 쓸 때만). 모으기 단계별로 세게 할 때 쓴다")]
        [Min(0f)] [SerializeField] private float _powerScale = 1f;

        [Header("조준 (2026-12-11 3단계, 결정 S3-1·S3-2)")]
        [Tooltip("조준 없음 = 누르면 타겟에게 자동. 방향 = 누른 채 방향을 정한다(직선). 땅 위치 = 누른 채 땅 위치를 정한다(원). 부채꼴 = 방향처럼 정하고 부채꼴로 보인다(다발 사격)")]
        [SerializeField] private SkillAimShape _aimShape = SkillAimShape.None;
        [Tooltip("조준할 수 있는 최대 거리(m). 더 멀리 가리키면 사거리 끝. 행동 목록의 최대 조준 거리(MaxAimReach)를 넘지 않게")]
        [Min(0.5f)] [SerializeField] private float _aimRange = 8f;
        [Tooltip("땅 위치: 판정·표시 원의 반지름(m) / 방향: 표시 직선의 반쪽 폭(m)")]
        [Min(0.1f)] [SerializeField] private float _aimRadius = 2f;
        [Tooltip("부채꼴 전용: 벌어지는 전체 각도(도). 화살을 좌우로 튼 각도(소환체의 좌우 각도)보다 조금 넓게")]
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

        // 스킬이 끝나는 시각(초): 가장 늦게 끝나는 클립 기준. 콤보가 "이전 단계가 끝났나"를 잴 때 쓴다.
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

        // 행동이 캐릭터를 붙잡는 시간(초): 이펙트가 화면에 남는 시간은 뺀다. 새 전투의 행동 실행기가 쓴다
        // (TotalDuration으로 재면 2~3초짜리 이펙트가 남은 동안 다음 행동을 못 했다, 2026-12-12).
        public float ActionLength
        {
            get
            {
                float end = 0f;
                foreach (var clip in _timeline)
                    if (clip != null && clip is not VfxClip) end = Mathf.Max(end, clip.StartTime + clip.Duration);
                return end;
            }
        }

        // 단일 스킬은 쿨다운만 본다.
        public override SkillDefinition TryAdvance(ref SlotCursor cursor, float now, float cooldownScale)
        {
            if (now < cursor.ReadyAt) return null;
            cursor.ReadyAt = now + Cooldown * cooldownScale;
            return this;
        }

        // 타임라인에 이펙트·사운드·애니 클립이 하나라도 있는가(평타가 옛 이펙트 맵과 중복되지 않게 확인용).
        public bool HasCosmeticClips
        {
            get
            {
                foreach (var c in _timeline) if (c != null && c.IsCosmetic) return true;
                return false;
            }
        }

        public UniTask Execute(SkillContext ctx) => Play(ctx, ClipFilter.All);

        // 서버는 GameplayOnly, 각 클라이언트는 CosmeticOnly로 같은 타임라인을 나눠 실행한다.
        // ct: 행동 실행기가 이 스킬을 중간에 끊을 때 쓰는 신호(끊기면 OperationCanceledException). 기본값이면 끝까지.
        public async UniTask Play(SkillContext ctx, ClipFilter filter, System.Threading.CancellationToken ct = default)
        {
            // ★ 축1이 반드시 먼저다.
            //   투사체처럼 "도착하는 순간에야 대상이 정해지는" 스킬은,
            //   타겟팅을 먼저 하면 발사 시점의 낡은 후보를 때리게 된다.
            //   즉시발동(InstantCast)은 대기가 없어 순서가 결과에 영향을 주지 않는다.
            //   비어 있으면(구르기·피격 반응처럼 대기가 필요 없는 행동) 바로 타임라인으로 간다.
            if (_castTiming != null) await _castTiming.WaitBeforeExecute(ctx);
            ct.ThrowIfCancellationRequested();

            // 타격(축2+축3)은 타임라인의 효과 클립이 자기 시각에 실행한다.
            await SkillTimelinePlayer.Play(_timeline, ctx, filter, ct);
        }
    }
}