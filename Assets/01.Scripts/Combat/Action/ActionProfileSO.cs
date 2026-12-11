using System.Collections.Generic;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // 행동 실행기 한 종류(플레이어, 골렘, 컴패니언…)의 설정 묶음.
    // 같은 종류의 몬스터 여럿이 한 에셋을 같이 쓴다.
    [CreateAssetMenu(fileName = "ActionProfile_", menuName = "Combat/Action Profile")]
    public class ActionProfileSO : ScriptableObject
    {
        // 모으기 한 단계 (2026-12-11 결정 S2-22): 이 시간(초) 이상 누르고 있다 떼면 이 스킬
        [System.Serializable]
        public struct ChargeStage
        {
            [Min(0f)] public float Time;
            public SkillDefinition Skill;
        }

        [System.Serializable]
        public struct Entry
        {
            public SkillDefinition Skill;
            public ActionKind Kind;
            [Tooltip("채우면 Skill 대신 이 콤보의 단계를 순서대로 쓴다 (2026-12-11 2단계). 같은 키를 이어 누르면 다음 단계")]
            public ComboDefinition Combo;
            [Tooltip("이 행동 중에도 걸을 수 있다 (2026-12-11 결정 S2-20: 활 평타). 끄면 행동 중엔 멈춘다")]
            public bool AllowMove;
            [Tooltip("버튼을 누르고 있으면 계속 반복한다 (2026-12-11 결정 S2-18: 활 평타는 누르면 한 발, 누르고 있으면 연사)")]
            public bool RepeatWhileHeld;
            [Tooltip("채우면 누르고 있는 동안 힘을 모으고, 떼면 모은 단계의 스킬을 쓴다 (2026-12-11 결정 S2-22). 첫 단계 시간 전에 떼면 Skill. 시간은 짧은 것부터")]
            public ChargeStage[] ChargeStages;
            [Tooltip("모으는 동안 재생할 연출(자세 애니·이펙트). 길이는 상관없다 — 뗄 때까지 자세가 유지되게 애니메이터 쪽에서 멈춰 둔다")]
            public SkillDefinition ChargeHold;

            // 콤보인가 (단계가 하나라도 있어야 콤보로 본다)
            public bool IsCombo => Combo != null && Combo.Steps != null && Combo.Steps.Count > 0;

            // 모으기 행동인가 (콤보와 함께 쓰지 않는다 — 콤보가 우선)
            public bool IsCharge => !IsCombo && ChargeStages != null && ChargeStages.Length > 0;

            // 단계 수: 콤보는 콤보 단계 수, 모으기는 1(안 모음) + 모으기 단계 수, 그 밖엔 1
            public int StepCount => IsCombo ? Combo.Steps.Count : IsCharge ? 1 + ChargeStages.Length : 1;

            // step번째 단계의 스킬. 콤보는 콤보 단계, 모으기는 0 = Skill·1부터 = 모으기 단계. 범위 밖이면 null
            public SkillDefinition GetStep(int step)
            {
                if (IsCombo) return step >= 0 && step < Combo.Steps.Count ? Combo.Steps[step] : null;
                if (step == 0) return Skill;
                return IsCharge && step >= 1 && step <= ChargeStages.Length ? ChargeStages[step - 1].Skill : null;
            }

            // held초 동안 모았을 때의 단계 (0 = 안 모음). 스킬이 빈 단계는 건너뛴다
            public int ChargeLevelAt(float held)
            {
                if (!IsCharge) return 0;
                int level = 0;
                for (int i = 0; i < ChargeStages.Length; i++)
                    if (held >= ChargeStages[i].Time && ChargeStages[i].Skill != null) level = i + 1;
                return level;
            }

            // 쿨타임을 재는 열쇠: 콤보면 콤보 에셋(마지막 단계 뒤에 Cooldown), 아니면 스킬
            public SlotSkill CooldownKey => IsCombo ? Combo : Skill;

            // 이전 단계가 끝난 뒤 다음 단계로 이어 누를 수 있는 시간(초)
            public float ComboWindow => IsCombo ? Combo.ComboWindow : 0f;
        }

        [Header("쓸 수 있는 행동 (배열 번호 = 네트워크로 보내는 번호)")]
        [Tooltip("서버는 이 목록에 있는 행동만 실행한다. 클라가 목록 밖 번호를 보내면 거부")]
        [SerializeField] private Entry[] _actions = new Entry[0];

        [Header("피격 반응 스킬 (비우면 반응 없이 행동만 끊김)")]
        [SerializeField] private SkillDefinition _flinch;     // 흔들림: 하던 행동 위에 연출만 얹는다
        [SerializeField] private SkillDefinition _stagger;    // 비틀거림
        [SerializeField] private SkillDefinition _knockdown;  // 넘어짐 (일어날 때 무적 구간 클립을 넣는다)

        [Header("버티는 힘 (초안 수치, 2026-12-11)")]
        [Min(1f)] [SerializeField] private float _maxPoise = 100f;
        [Tooltip("마지막으로 맞은 뒤 이 시간(초)이 지나면 회복을 시작")]
        [Min(0f)] [SerializeField] private float _poiseRegenDelay = 2f;
        [Tooltip("초당 회복량")]
        [Min(0f)] [SerializeField] private float _poiseRegenPerSecond = 50f;
        [Tooltip("비틀거림·넘어짐 반응이 끝난 뒤 이 시간(초) 동안은 흔들림까지만 받는다(무한 경직 차단)")]
        [Min(0f)] [SerializeField] private float _immunityAfterStagger = 1f;

        [Header("입력·판정")]
        [Tooltip("행동 중에 누른 버튼을 기억하는 시간(초)")]
        [Min(0f)] [SerializeField] private float _inputBuffer = 0.2f;
        [Tooltip("서버가 클라 요청을 판단할 때 봐주는 시간(초). 클라가 서버보다 지연만큼 먼저 시작했기 때문")]
        [Min(0f)] [SerializeField] private float _serverTolerance = 0.2f;
        [Tooltip("스킬 대상 후보를 찾는 반경(m). 중심은 조준 지점")]
        [Min(0.1f)] [SerializeField] private float _castRadius = 3f;
        [Tooltip("시전자와 조준 지점의 최대 거리(m). 넘으면 서버가 거부")]
        [Min(0.1f)] [SerializeField] private float _maxAimReach = 12f;
        [Tooltip("후보로 찾을 레이어 (플레이어 → Monster, 몬스터 → Player 등)")]
        [SerializeField] private LayerMask _targetLayers;

        [Header("타겟 선택 (2026-12-11 2단계, 결정 D7)")]
        [Tooltip("고정한 타겟이 없을 때 자동으로 고를 범위(m). 근접은 짧게, 활은 길게 — 무기 = 평타 세트(D1)가 되면 무기 쪽으로 옮긴다")]
        [Min(0.5f)] [SerializeField] private float _autoTargetRange = 6f;
        [Tooltip("이미 잡은 타겟(고정·자동 모두)이 이보다 멀어지면 놓는다(m). 자동 선택 범위보다 넉넉히(경계에서 깜빡임 방지), 서버 최대 조준 거리(MaxAimReach) 이하로")]
        [Min(1f)] [SerializeField] private float _lockBreakRange = 10f;
        [Tooltip("공격력을 줄 곳(무기·스탯)이 없을 때 쓰는 값")]
        [Min(0f)] [SerializeField] private float _basePower = 10f;

        [Header("전투 이동 (2026-12-12 4단계, 결정 D12)")]
        [Tooltip("걸을 수 있는 행동(활 평타 등) 중에 걸으면 몸은 타겟을 보고 다리는 누른 방향으로 8방향 걷는다. 끄면 앞으로 걷는 동작 그대로 — 근접이 어색하면 이것만 끈다")]
        [SerializeField] private bool _strafeWhileActing = true;

        public IReadOnlyList<Entry> Actions => _actions;
        public bool StrafeWhileActing => _strafeWhileActing;
        public float MaxPoise => _maxPoise;
        public float PoiseRegenDelay => _poiseRegenDelay;
        public float PoiseRegenPerSecond => _poiseRegenPerSecond;
        public float ImmunityAfterStagger => _immunityAfterStagger;
        public float InputBuffer => _inputBuffer;
        public float ServerTolerance => _serverTolerance;
        public float CastRadius => _castRadius;
        public float MaxAimReach => _maxAimReach;
        public LayerMask TargetLayers => _targetLayers;
        public float AutoTargetRange => _autoTargetRange;
        public float LockBreakRange => _lockBreakRange;
        public float BasePower => _basePower;
        public SkillDefinition Flinch => _flinch;

        // 번호가 목록 안이고 첫 단계 스킬이 비어 있지 않은가
        public bool TryGetAction(int index, out Entry entry)
        {
            entry = default;
            if (index < 0 || index >= _actions.Length || _actions[index].GetStep(0) == null) return false;
            entry = _actions[index];
            return true;
        }

        // 비틀거림·넘어짐에 쓸 반응 스킬. 넘어짐이 비어 있으면 비틀거림으로 대신한다
        public SkillDefinition GetReaction(HitLevel level) => level switch
        {
            HitLevel.Knockdown => _knockdown != null ? _knockdown : _stagger,
            HitLevel.Stagger => _stagger,
            _ => null,
        };
    }
}
