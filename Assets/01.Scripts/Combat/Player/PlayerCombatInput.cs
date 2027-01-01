using System;
using Mirror;
using Cysharp.Threading.Tasks;
using MySecondWorld.Customization;
using MySecondWorld.Foundation;
using MySecondWorld.Inventory;
using MySecondWorld.Interaction;
using MySecondWorld.Move;
using MySecondWorld.Combat.Monster;
using R3;
using UnityEngine;
using UnityEngine.InputSystem;

namespace MySecondWorld.Combat.Player
{
    // 스킬 칸(1~5) 말고 화면에 따로 있는 전투 버튼
    public enum ActionButtonKind { Basic, Heavy, Dodge }

    // 본게임 플레이어의 새 전투 입력 (2026-12-13 본게임 교체 1단계).
    //   모든 화면: 손에 든 무기 종류에 맞춰 행동 목록(검·활·마법)을 바꾼다 (애니메이터는 NetworkWeaponEquip이 바꾼다)
    //   내 화면: E 평타(모바일 공격 버튼), R 강공, Shift 구르기, Tab 타겟 바꾸기, 1~5 스킬, H 회복 포션, Alt+H 컴패니언 포션(2026-12-19 Q→H, Ctrl→Alt), ` 무기 바꾸기, 적 탭 = 타겟 고정.
    //            행동 중에는 이동을 멈추거나(활 평타는 천천히 걸으며) 타겟을 본다
    [RequireComponent(typeof(ActionRunner))]
    public class PlayerCombatInput : NetworkBehaviour, ICombatant
    {
        public const int SlotCount = 5;       // 숫자키 1~5
        private const int BasicIndex = 0;     // 평타
        private const int HeavyIndex = 1;     // 강공
        private const int SkillStartIndex = 3; // 숫자키 1 = 행동 목록 3번

        private static readonly int StrafeParam = Animator.StringToHash("Strafe");
        private static readonly int MoveXParam = Animator.StringToHash("MoveX");
        private static readonly int MoveYParam = Animator.StringToHash("MoveY");
        private const float MoveParamDamp = 0.1f;   // 8방향 값이 튀지 않게 부드럽게 따라가는 시간(초)
        private const float StrafeHoldTime = 0.25f; // 연사 사이 잠깐 행동이 끊겨도 옆걸음을 유지하는 시간(초)

        [Header("무기 종류별 행동 목록")]
        [Tooltip("검·단검·도끼·창, 그리고 맨손")]
        [SerializeField] private ActionProfileSO _meleeProfile;
        [SerializeField] private ActionProfileSO _bowProfile;
        [Tooltip("반지·팔찌·목걸이")]
        [SerializeField] private ActionProfileSO _casterProfile;

        [Header("입력·참조")]
        [Tooltip("평타 (E 키, 모바일 공격 버튼)")]
        [SerializeField] private InputActionReference _attackAction;
        [SerializeField] private MovementController _movement;
        [SerializeField] private Animator _animator;
        [Tooltip("'싸우는 중'으로 보는 시간을 여기서 읽습니다")]
        [SerializeField] private PlayerCombatStatsSO _stats;

        [Header("싸우면서 움직이기")]
        [SerializeField] private float _turnSpeed = 720f;
        [Tooltip("걸을 수 있는 행동 중에 걷는 속도 (평소의 몇 배)")]
        [Range(0f, 1f)] [SerializeField] private float _moveWhileActingScale = 0.6f;

        // 내 캐릭터 (스킬 칸 UI가 찾는 통로)
        public static PlayerCombatInput Local { get; private set; }
        public static event Action<PlayerCombatInput> LocalReady;

        // Domain Reload OFF — 지난 플레이의 참조를 비운다
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Local = null;
            LocalReady = null;
        }

        // ActionMap("Player")에서 꺼내 쓰는 전투 입력 액션 (Keyboard.current 직접 폴링 대신 New Input System 통일)
        private InputAction _heavyAction;
        private InputAction _dodgeAction;
        private InputAction _targetNextAction;
        private InputAction _potionAction;
        private InputAction _companionPotionAction;
        private InputAction _weaponSwapAction;
        private readonly InputAction[] _skillActions = new InputAction[SlotCount];

        // 누르고 있기가 필요한 화면 버튼의 상태: 0~4 = 스킬 칸, 5 = 강공
        private const int ScreenHeavy = SlotCount;
        private const int ScreenCount = SlotCount + 1;
        private readonly bool[] _screenPressed = new bool[ScreenCount];  // 이번에 누르기 시작
        private readonly bool[] _screenHeld = new bool[ScreenCount];     // 누르고 있음
        private readonly bool[] _screenReleased = new bool[ScreenCount]; // 이번에 뗌
        private bool _dodgePressed; // 화면의 회피 버튼을 눌렀다

        private ActionRunner _runner;
        private CombatTargeting _targeting;
        private CombatKeyActions _keys;
        private IWeaponEquipActionsProvider _weaponEquip;
        private IInventoryActionsProvider _inventoryActions;
        private ICompanionPotionUser _companionPotion;
        private PlayerHealth _health;
        private ArrowNockPoint _nockPoint;
        private float _strafeUntil;

        bool ICombatant.IsInCombat => _stats != null && Time.time - _runner.LastActiveAt < _stats.CombatStateDuration; // 마지막 행동 시각을 그때 물어본다 (2026-12-19, 예전엔 매 프레임 기록)
        bool ICombatant.IsAttacking => _runner != null && _runner.IsBusyLocal;
        CombatFaction ICombatant.Faction => CombatFaction.Player;

        // 같은 오브젝트의 부품을 찾는다
        private void Awake()
        {
            _runner = GetComponent<ActionRunner>();
            _targeting = GetComponent<CombatTargeting>();
            _keys = new CombatKeyActions(_runner, _targeting, GetComponent<SkillAimIndicator>());
            _weaponEquip = GetComponent<IWeaponEquipActionsProvider>();
            _inventoryActions = GetComponent<IInventoryActionsProvider>();
            _companionPotion = GetComponent<ICompanionPotionUser>();
            _health = GetComponent<PlayerHealth>();
            _nockPoint = GetComponent<ArrowNockPoint>();
            _runner.ProfileSource = PickWeaponProfile; // 남의 화면·서버는 요청이 들어올 때만 무기를 확인한다
        }

        // 내 캐릭터가 아니면 Update를 끈다 — 입력·이동은 내 화면에서만 한다 (2026-12-19, 예전엔 모든 사본에서 매 프레임)
        private void Start()
        {
            if (!isLocalPlayer) enabled = false;
        }

        // [내 화면] ActionMap("Player") 전투 액션을 켜고, 적 탭을 듣고, UI에 알린다
        public override void OnStartLocalPlayer()
        {
            BindCombatActions();

            var resolver = FindAnyObjectByType<TapTargetResolver>();
            if (resolver == null) Debug.LogError("[PlayerCombatInput] TapTargetResolver를 찾지 못했습니다.", this);
            else resolver.OnTargetTapped.Subscribe(HandleTargetTapped).AddTo(destroyCancellationToken);

            Local = this;
            LocalReady?.Invoke(this);
        }

        private void BindCombatActions()
        {
            if (_attackAction == null) return;
            _attackAction.action.Enable();

            var map = _attackAction.asset?.FindActionMap("Player", throwIfNotFound: false);
            if (map == null) return;

            _heavyAction = EnableAction(map, "Heavy");
            _dodgeAction = EnableAction(map, "Dodge");
            _targetNextAction = EnableAction(map, "TargetNext");
            _potionAction = EnableAction(map, "Potion");
            _companionPotionAction = EnableAction(map, "CompanionPotion");
            _weaponSwapAction = EnableAction(map, "WeaponSwap");
            for (int i = 0; i < SlotCount; i++)
                _skillActions[i] = EnableAction(map, $"Skill{i + 1}");
        }

        private static InputAction EnableAction(InputActionMap map, string actionName)
        {
            var action = map.FindAction(actionName, throwIfNotFound: false);
            action?.Enable();
            return action;
        }

        // [내 화면] 내 캐릭터가 사라진다
        public override void OnStopLocalPlayer()
        {
            if (Local == this) Local = null;
        }

        // 적을 탭하면 그 적으로 고정(같은 적을 다시 탭하면 해제), NPC 같은 다른 대상을 탭하면 고정 해제. 빈 곳은 무시
        private void HandleTargetTapped(ITapTargetable target)
        {
            if (target == null || _targeting == null) return;
            if (target is MonsterTapTarget monster) _targeting.LockOn(monster.Anchor);
            else _targeting.ClearLock();
        }

        // [내 화면] 매 프레임: 무기에 맞는 행동 목록(HUD 그림이 바로 바뀌게) → 입력 → 이동·방향·옆걸음
        private void Update()
        {
            ApplyWeaponProfile();
            if (!isLocalPlayer) return;

            if (IsBlocked) { ClearScreenButtons(); _keys.Cancel(); }
            else HandleInput();
            UpdateMovement();
        }

        // 쓰러짐·경직·대화창·글 입력 중에는 입력을 받지 않는다
        private bool IsBlocked =>
            (_health != null && (_health.IsDown || _health.IsStunned)) || OnUIChecker.IsGameplayBlockedByUI;

        // 손에 든 무기 종류에 맞는 행동 목록으로 바꾼다 (같으면 아무것도 안 함)
        private void ApplyWeaponProfile()
        {
            var profile = PickWeaponProfile();
            if (profile == null || _runner.Profile == profile) return;
            _keys.Cancel();
            _runner.SetProfile(profile);
        }

        // 손에 든 무기 종류에 맞는 행동 목록 (무기 정보가 없으면 null = 그대로)
        private ActionProfileSO PickWeaponProfile()
        {
            if (_weaponEquip == null) return null;
            return MainHandRules.StyleOf(_weaponEquip.GetMainHandCategory()) switch
            {
                WeaponStyle.Bow => _bowProfile,
                WeaponStyle.Caster => _casterProfile,
                _ => _meleeProfile,
            };
        }

        // 버튼·키를 행동 요청으로 (모든 키 입력은 ActionMap("Player") 경유)
        private void HandleInput()
        {
            if (_attackAction != null) _keys.Handle(BasicIndex, ButtonState.From(_attackAction.action));

            HandleSlots();

            bool dodge = _dodgePressed;
            _dodgePressed = false;

            if (_targeting != null && _targetNextAction != null && _targetNextAction.WasPressedThisFrame())
                _targeting.CycleNext();

            // Alt+H(CompanionPotion)와 H(Potion)가 동시에 눌릴 때 컴패니언 포션만 우선 처리한다
            if (_companionPotionAction != null && _companionPotionAction.WasPressedThisFrame())
                DrinkPotion(true);
            else if (_potionAction != null && _potionAction.WasPressedThisFrame())
                DrinkPotion(false);

            if (_weaponSwapAction != null && _weaponSwapAction.WasPressedThisFrame())
                _weaponEquip?.EquipNextWeapon();

            var heavyKey = _heavyAction != null ? ButtonState.From(_heavyAction) : default;
            if (_dodgeAction != null && _dodgeAction.WasPressedThisFrame())
                dodge = true;

            _keys.Handle(HeavyIndex, MergeScreen(heavyKey, ScreenHeavy));
            if (dodge) _keys.Dodge(_movement != null ? _movement.InputWorldDirection : Vector3.zero);
        }

        // H: 내가 회복 포션을 마신다. Alt+H: 컴패니언에게 먹인다. 체력이 가득하면 서버가 쓰지 않는다
        private void DrinkPotion(bool forCompanion)
        {
            if (forCompanion) _companionPotion?.RequestUsePotion();
            else _inventoryActions?.UseHealItem();
        }

        // 숫자키 1~5(ActionMap Skill1~5)를 화면의 스킬 칸과 합쳐 처리한다
        private void HandleSlots()
        {
            for (int i = 0; i < SlotCount; i++)
            {
                var action = _skillActions[i];
                var key = action != null ? ButtonState.From(action) : default;
                _keys.Handle(SkillStartIndex + i, MergeScreen(key, i));
            }
        }

        // 키와 화면 버튼(누르고 있기)을 합쳐 한 버튼의 상태로 만든다.
        // 따로 처리하면 안 누른 키보드 쪽이 '뗐다'로 읽혀 화면에서 모으던 힘이 바로 나간다
        private ButtonState MergeScreen(ButtonState key, int screen)
        {
            bool pressed = key.Pressed || _screenPressed[screen];
            bool held = key.Held || _screenHeld[screen];
            bool released = (key.Released || _screenReleased[screen]) && !held;
            _screenPressed[screen] = _screenReleased[screen] = false;
            return new ButtonState(pressed, held, released);
        }

        // 화면의 스킬 칸(0~4)이 누르고 있어야 하는 칸(모으기 스킬)인가
        public bool IsHoldSlot(int slot) =>
            _runner.Profile != null && _runner.Profile.TryGetAction(SkillStartIndex + slot, out var entry) && entry.IsCharge;

        // 화면의 스킬 칸(0~4)을 누르기 시작했다
        public void PressSlot(int slot)
        {
            if (slot >= 0 && slot < SlotCount) PressScreen(slot);
        }

        // 화면의 스킬 칸(0~4)에서 손을 뗐다
        public void ReleaseSlot(int slot)
        {
            if (slot >= 0 && slot < SlotCount) ReleaseScreen(slot);
        }

        // 화면의 강공·회피 버튼을 누르기 시작했다. 평타는 화면 버튼이 입력 액션(E 키와 같은 것)으로 보낸다
        public void PressAction(ActionButtonKind kind)
        {
            if (kind == ActionButtonKind.Heavy) PressScreen(ScreenHeavy);
            else if (kind == ActionButtonKind.Dodge && isLocalPlayer && !IsBlocked) _dodgePressed = true;
        }

        // 화면의 강공 버튼에서 손을 뗐다
        public void ReleaseAction(ActionButtonKind kind)
        {
            if (kind == ActionButtonKind.Heavy) ReleaseScreen(ScreenHeavy);
        }

        // 화면의 무기 교체 버튼: ` 키와 같이 가방의 다음 종류 무기로 바꿔 든다
        public void SwapWeapon()
        {
            if (isLocalPlayer && !IsBlocked) _weaponEquip?.EquipNextWeapon();
        }

        // 화면의 평타·강공·회피 버튼에 지금 들어 있는 스킬. 없으면 null
        // [내 화면] 무기가 바뀌어 버튼 그림이 달라졌다 / 쿨타임이 걸렸다 — HUD가 이때만 다시 그린다 (2026-12-19)
        public event Action ActionsChanged
        {
            add => _runner.ProfileChanged += value;
            remove => _runner.ProfileChanged -= value;
        }
        public event Action CooldownChanged
        {
            add => _runner.LocalCooldownChanged += value;
            remove => _runner.LocalCooldownChanged -= value;
        }

        public SlotSkill GetActionSkill(ActionButtonKind kind) =>
            _runner.Profile != null && _runner.Profile.TryGetAction(ActionIndex(kind), out var entry) ? entry.CooldownKey : null;

        // 화면의 평타·강공·회피 버튼의 남은 쿨타임(초)
        public float GetActionCooldown(ActionButtonKind kind)
        {
            int index = ActionIndex(kind);
            return index < 0 ? 0f : _runner.LocalCooldownRemaining(index);
        }

        // 버튼 종류 → 행동 목록 번호
        private int ActionIndex(ActionButtonKind kind) => kind switch
        {
            ActionButtonKind.Heavy => HeavyIndex,
            ActionButtonKind.Dodge => _keys.DodgeIndex,
            _ => BasicIndex,
        };

        // 화면 버튼을 누르기 시작했다
        private void PressScreen(int screen)
        {
            if (!isLocalPlayer || IsBlocked) return;
            _screenPressed[screen] = _screenHeld[screen] = true;
        }

        // 화면 버튼에서 손을 뗐다
        private void ReleaseScreen(int screen)
        {
            if (!_screenHeld[screen]) return;
            _screenHeld[screen] = false;
            _screenReleased[screen] = true;
        }

        // 입력을 못 받게 되면 누르던 화면 버튼도 잊는다
        private void ClearScreenButtons()
        {
            Array.Clear(_screenPressed, 0, ScreenCount);
            Array.Clear(_screenHeld, 0, ScreenCount);
            Array.Clear(_screenReleased, 0, ScreenCount);
            _dodgePressed = false;
        }

        // 화면의 스킬 칸(0~4)을 눌렀다
        public void CastSlot(int slot)
        {
            if (!isLocalPlayer || slot < 0 || slot >= SlotCount || IsBlocked) return;
            _keys.Tap(SkillStartIndex + slot);
        }

        // 스킬 칸(0~4)에 지금 들어 있는 스킬. 비었으면 null
        public SlotSkill GetSlotSkill(int slot) =>
            _runner.Profile != null && _runner.Profile.TryGetAction(SkillStartIndex + slot, out var entry) ? entry.CooldownKey : null;

        // 스킬 칸(0~4)의 남은 쿨타임(초)
        public float GetSlotCooldown(int slot) => _runner.LocalCooldownRemaining(SkillStartIndex + slot);

        // [내 화면] 행동 중 이동 잠금·감속, 타겟 쪽 보기, 옆걸음 애니
        private void UpdateMovement()
        {
            if (_movement == null) return;
            bool acting = _runner.IsBusyLocal;
            var target = acting && _targeting != null ? _targeting.Current : null;

            _movement.ActionLocked = !_runner.CanMoveLocal;
            _movement.JumpLocked = acting;
            _movement.SpeedScale = _runner.MoveScale * (acting ? _moveWhileActingScale : 1f);
            _movement.RotationLocked = target != null;

            // 걷거나 모으는 동안 타겟을 따라 돈다
            var velocity = _movement.HorizontalVelocity;
            if (target != null && (_runner.IsChargingLocal || velocity.sqrMagnitude > 0.01f))
            {
                var to = target.position - transform.position;
                to.y = 0f;
                if (to.sqrMagnitude > 0.01f)
                    transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(to), _turnSpeed * Time.deltaTime);
            }

            if (_animator == null) return;
            if (target != null && _runner.Profile != null && _runner.Profile.StrafeWhileActing) _strafeUntil = Time.time + StrafeHoldTime;
            bool strafe = Time.time < _strafeUntil;
            var local = transform.InverseTransformDirection(velocity);
            if (_animator.GetBool(StrafeParam) != strafe) _animator.SetBool(StrafeParam, strafe);
            _animator.SetFloat(MoveXParam, local.x, MoveParamDamp, Time.deltaTime);
            _animator.SetFloat(MoveYParam, local.z, MoveParamDamp, Time.deltaTime);
        }

        // 애니메이션 클립에 박힌 이벤트 받기: 타격 판정은 스킬 타임라인이 하므로 손에 든 화살 표시만 맞춘다
        public void OnAttackHit() { }

        // 시위를 당기는 프레임: 손에 화살을 끼운다
        public void OnAttackNock()
        {
            if (_nockPoint != null) _nockPoint.Nock();
        }

        // 화살을 놓는 프레임: 손의 화살을 치운다 (날아가는 화살은 스킬이 만든다)
        public void OnAttackRelease()
        {
            if (_nockPoint != null) _nockPoint.ReleaseNocked();
        }
    }
}
