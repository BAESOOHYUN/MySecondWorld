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
            [Tooltip("여기에 콤보를 넣으면 'Skill' 칸 대신 씁니다. 같은 버튼을 이어서 누르면 다음 공격이 나갑니다")]
            public ComboDefinition Combo;
            [Tooltip("켜면 이 동작을 하면서 걸을 수 있습니다. 끄면 멈춰 섭니다")]
            public bool AllowMove;
            [Tooltip("버튼을 누르고 있는 동안 계속 반복합니다")]
            public bool RepeatWhileHeld;
            [Tooltip("버튼을 누르고 있으면 힘을 모으고, 떼면 모은 만큼의 스킬을 씁니다. 아주 짧게 누르면 'Skill' 칸의 것을 씁니다. 시간은 짧은 것부터 적으세요")]
            public ChargeStage[] ChargeStages;
            [Tooltip("힘을 모으는 동안 보여줄 자세와 이펙트입니다. 버튼을 뗄 때까지 유지됩니다")]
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

        [Header("쓸 수 있는 행동 목록")]
        [Tooltip("여기에 있는 행동만 쓸 수 있습니다. 순서를 바꾸면 번호를 쓰는 다른 설정도 함께 바꿔야 합니다")]
        [SerializeField] private Entry[] _actions = new Entry[0];

        [Header("맞았을 때 할 동작 (비우면 동작 없이 하던 것만 끊깁니다)")]
        [SerializeField] private SkillDefinition _flinch;     // 흔들림: 하던 행동 위에 연출만 얹는다
        [SerializeField] private SkillDefinition _stagger;    // 비틀거림
        [SerializeField] private SkillDefinition _knockdown;  // 넘어짐 (일어날 때 무적 구간 클립을 넣는다)

        [Header("버티는 힘")]
        [Min(1f)] [SerializeField] private float _maxPoise = 100f;
        [Tooltip("마지막으로 맞은 뒤 이 시간이 지나면 다시 차오르기 시작합니다(초)")]
        [Min(0f)] [SerializeField] private float _poiseRegenDelay = 2f;
        [Tooltip("1초에 차오르는 양")]
        [Min(0f)] [SerializeField] private float _poiseRegenPerSecond = 50f;
        [Tooltip("비틀거리거나 넘어진 뒤 이 시간 동안은 살짝 흔들리기만 합니다(초). 계속 넘어지기만 하는 일을 막습니다")]
        [Min(0f)] [SerializeField] private float _immunityAfterStagger = 1f;

        [Header("버튼 입력과 조준")]
        [Tooltip("동작 중에 미리 누른 버튼을 이 시간 동안 기억합니다(초)")]
        [Min(0f)] [SerializeField] private float _inputBuffer = 0.2f;
        [Tooltip("온라인 지연을 감안해 서버가 눈감아 주는 시간(초)")]
        [Min(0f)] [SerializeField] private float _serverTolerance = 0.2f;
        [Tooltip("조준한 곳에서 이 거리 안에 있는 대상을 찾습니다(m)")]
        [Min(0.1f)] [SerializeField] private float _castRadius = 3f;
        [Tooltip("조준할 수 있는 가장 먼 거리(m). 이보다 멀면 쓸 수 없습니다")]
        [Min(0.1f)] [SerializeField] private float _maxAimReach = 12f;
        [Tooltip("누구를 적으로 볼지 (플레이어는 Monster, 몬스터는 Player)")]
        [SerializeField] private LayerMask _targetLayers;

        [Header("타겟 잡기")]
        [Tooltip("타겟을 직접 고르지 않았을 때, 이 거리 안의 적을 알아서 잡습니다(m). 근접은 짧게, 활은 길게")]
        [Min(0.5f)] [SerializeField] private float _autoTargetRange = 6f;
        [Tooltip("잡은 타겟이 이보다 멀어지면 놓습니다(m). 위의 값보다 넉넉하게, 'Max Aim Reach'보다는 작게 하세요")]
        [Min(1f)] [SerializeField] private float _lockBreakRange = 10f;
        [Tooltip("무기나 능력치가 없을 때 쓰는 공격력")]
        [Min(0f)] [SerializeField] private float _basePower = 10f;

        [Header("싸우면서 걷기")]
        [Tooltip("켜면 쏘면서 걸을 때 몸은 타겟을 보고, 다리는 누른 쪽으로 걷습니다. 근접에서 어색하면 끄세요")]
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
