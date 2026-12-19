using System.Collections.Generic;
using Mirror;
using UnityEngine;
using UnityEngine.InputSystem;

namespace MySecondWorld.Combat.Sandbox
{
    // 전투 시험용 씬 전용 입력 (2026-12-11 전투 개편). PC 키보드만.
    //   화살표 또는 WASD 이동 (행동 중에는 멈춤, 목록 칸 AllowMove인 행동은 천천히 걸으며 타겟을 본다) — 결정 S2-8·S2-17·S2-20
    //          타겟을 보며 걸을 땐 다리는 누른 방향으로 8방향 옆걸음 (4단계 D12, 행동 프로필의 StrafeWhileActing)
    //   Z      행동 목록 0번 (평타) / X 1번 (강공격). 목록 칸 RepeatWhileHeld면 누르고 있는 동안 반복 (S2-18: 활 연사)
    //          목록 칸에 모으기 단계가 있으면 누르고 있는 동안 제자리에서 모으고, 떼면 모은 단계로 발동 (S2-22~25: X 차지)
    //   Q      무기 바꾸기 (검 ↔ 활): 행동 목록과 애니메이터를 통째로 바꾼다. 서버가 정하고 모두에게 동기화 (S2-21)
    //   1~5    스킬 칸 = 행동 목록 3~7번 (0~2번은 Z·X·Shift). 조준 스킬(AimShape)은 누른 채 마우스로 조준하고 떼면 발동,
    //          0.2초 안에 톡 치면 타겟에게 자동, 조준 중 오른쪽 클릭 = 취소 (2026-12-11 결정 S3-1·S3-2)
    //   Shift  목록에서 첫 번째 '구르기(Dodge)' 행동 — 누르고 있는 이동 키 방향, 없으면 바라보는 앞쪽 (결정 S2-2: Space는 본 게임 점프)
    //   마우스 왼쪽 클릭  그 적으로 고정(다른 적 클릭 = 바꾸기, 고정한 적 다시 클릭 = 해제),  Tab  범위 안 적을 가까운 순으로 돌아가며 고정 (결정 D7)
    // 조준: 타겟 선택(CombatTargeting)의 대상 → 없으면 캐릭터 앞 2m.
    [RequireComponent(typeof(ActionRunner))]
    public class SandboxCombatInput : NetworkBehaviour
    {
        [SerializeField] private float _moveSpeed = 4f;
        [SerializeField] private float _turnSpeed = 720f;
        [Tooltip("쏘면서 걸을 때의 걷는 빠르기 (1 = 평소)")]
        [Range(0f, 1f)] [SerializeField] private float _moveWhileActingScale = 0.6f;

        // 무기 하나 = 직업 하나. 직업이 늘면 목록에 칸을 더한다
        [System.Serializable]
        public class WeaponSet
        {
            [Tooltip("스킬 툴의 '무기' 칸에 보이는 이름")]
            public string Name;
            [Tooltip("이 무기의 행동 목록")]
            public ActionProfileSO Profile;
            [Tooltip("비우면 처음 애니메이터 그대로")]
            public RuntimeAnimatorController Animator;
            [Tooltip("손에 드는 모델 (캐릭터 손 뼈 아래에 둔다). 비우면 맨손입니다")]
            public GameObject Model;
        }

        [Header("무기 (Q로 바꿈)")]
        [Tooltip("첫 칸이 처음 든 무기")]
        [SerializeField] private List<WeaponSet> _weapons = new();
        public IReadOnlyList<WeaponSet> Weapons => _weapons;

        [SyncVar(hook = nameof(OnWeaponChanged))] private int _weapon;
        private RuntimeAnimatorController _baseAnimator;

        private static readonly int SpeedParam = Animator.StringToHash("Speed");
        private static readonly int StrafeParam = Animator.StringToHash("Strafe");
        private static readonly int MoveXParam = Animator.StringToHash("MoveX");
        private static readonly int MoveYParam = Animator.StringToHash("MoveY");
        private const float MoveParamDamp = 0.1f;   // 8방향 값이 튀지 않게 부드럽게 따라가는 시간(초)
        private const float StrafeHoldTime = 0.25f; // 연사 사이 잠깐 행동이 끊겨도 옆걸음을 유지하는 시간(초)

        private ActionRunner _runner;
        private CombatTargeting _targeting;
        private Animator _animator;
        private bool _hasSpeedParam;
        private bool _hasStrafeParams;
        private float _strafeUntil;

        private const int SkillSlotStart = 3;  // 숫자키 1 = 행동 목록 3번
        private CombatKeyActions _keys;       // 버튼 → 행동 요청 (본게임과 같이 쓰는 부분)

        // 같은 오브젝트의 부품을 찾는다
        private void Awake()
        {
            _runner = GetComponent<ActionRunner>();
            _targeting = GetComponent<CombatTargeting>();
            _keys = new CombatKeyActions(_runner, _targeting, GetComponent<SkillAimIndicator>());
            _animator = GetComponentInChildren<Animator>();
            if (_animator != null) _baseAnimator = _animator.runtimeAnimatorController;
            if (_animator != null)
                foreach (var p in _animator.parameters)
                {
                    if (p.nameHash == SpeedParam && p.type == AnimatorControllerParameterType.Float) _hasSpeedParam = true;
                    if (p.nameHash == StrafeParam && p.type == AnimatorControllerParameterType.Bool) _hasStrafeParams = true;
                }
        }

        // [서버] 처음 무기를 입힌다
        public override void OnStartServer() => ApplyWeapon(_weapon);

        // [내 화면] 내 캐릭터가 생기면 메인 카메라가 따라오게 한다 (시험 씬 전용, 2026-12-12)
        public override void OnStartLocalPlayer()
        {
            var cam = Camera.main;
            if (cam == null) return;
            if (!cam.TryGetComponent(out SandboxCameraFollow follow)) follow = cam.gameObject.AddComponent<SandboxCameraFollow>();
            follow.Follow(transform);
        }

        // [각 화면] 들어올 때 지금 무기를 입힌다 (SyncVar 훅은 처음 값엔 안 불린다)
        public override void OnStartClient() => ApplyWeapon(_weapon);

        // [주인 클라] 키 입력 → 이동·행동 요청
        private void Update()
        {
            if (!isOwned) return;
            var keyboard = Keyboard.current;
            if (keyboard == null) return;

            if (keyboard.qKey.wasPressedThisFrame && _weapons.Count > 1) CmdNextWeapon();
            if (keyboard.pKey.wasPressedThisFrame) CmdToggleDummyAttack();
            HandleTargetInput(keyboard);
            HandleActionKeys(keyboard);
            HandleMove(keyboard);
        }

        private bool _dummyPausedShown; // 화면 왼쪽 위 표시용 (서버가 알려 준 값)

        // [서버] 시험 씬 허수아비 공격을 멈추거나 다시 켜고, 누른 사람 화면에 상태를 알린다 (F2)
        [Command]
        private void CmdToggleDummyAttack()
        {
            SandboxDummyAttacker.Paused = !SandboxDummyAttacker.Paused;
            AI.CombatAIBrain.Paused = SandboxDummyAttacker.Paused;
            TargetDummyAttackState(SandboxDummyAttacker.Paused);
        }

        // [주인] 허수아비 공격 상태를 받아 둔다
        [TargetRpc]
        private void TargetDummyAttackState(bool paused) => _dummyPausedShown = paused;

        // [주인] 왼쪽 위에 허수아비 공격 상태와 키를 띄운다
        private void OnGUI()
        {
            if (!isOwned) return;
            GUI.Label(new Rect(10, 10, 300, 24), _dummyPausedShown ? "허수아비 공격: 꺼짐 (P)" : "허수아비 공격: 켜짐 (P)");
        }

        // 클릭한 적으로 고정하고, Tab으로 다음 적에 고정한다
        private void HandleTargetInput(Keyboard keyboard)
        {
            if (_targeting == null || _runner.Profile == null) return;
            if (keyboard.tabKey.wasPressedThisFrame) _targeting.CycleNext();

            var mouse = Mouse.current;
            var cam = Camera.main;
            if (mouse == null || cam == null || !mouse.leftButton.wasPressedThisFrame) return;
            var ray = cam.ScreenPointToRay(mouse.position.ReadValue());
            if (Physics.Raycast(ray, out var hit, 100f, _runner.Profile.TargetLayers, QueryTriggerInteraction.Ignore))
                _targeting.LockOn(hit.transform);
        }

        // [서버] 다음 무기로. 서버에서 바꾸고 SyncVar로 모든 화면에 퍼진다
        [Command]
        private void CmdNextWeapon()
        {
            if (_weapons.Count == 0) return;
            _weapon = (_weapon + 1) % _weapons.Count;
            ApplyWeapon(_weapon); // 호스트·서버는 여기서 바로 (훅이 서버에선 안 불릴 수 있음)
        }

        // [각 화면] 무기 번호가 바뀌었다
        private void OnWeaponChanged(int _, int weapon) => ApplyWeapon(weapon);

        // 행동 목록과 애니메이터를 그 무기 것으로 바꾼다 (같은 무기면 아무것도 안 함)
        private void ApplyWeapon(int weapon)
        {
            if (weapon < 0 || weapon >= _weapons.Count || _weapons[weapon].Profile == null) return;
            var set = _weapons[weapon];
            if (_runner.Profile == set.Profile) return;
            _runner.SetProfile(set.Profile); // 모으던 중이면 여기서 끝난다
            _keys.Cancel();
            ShowWeaponModel(weapon);
            if (_animator == null) return;
            var controller = set.Animator != null ? set.Animator : _baseAnimator;
            if (_animator.runtimeAnimatorController != controller) _animator.runtimeAnimatorController = controller;
        }

        // 지금 무기의 손 모델만 보이게 한다 (같은 모델을 여러 무기가 쓰면 그 무기들에서 보인다)
        private void ShowWeaponModel(int weapon)
        {
            var current = _weapons[weapon].Model;
            foreach (var set in _weapons)
                if (set.Model != null) set.Model.SetActive(false);
            if (current != null) current.SetActive(true);
        }

        // 숫자키·Z·X·Shift를 행동 번호로 바꿔 요청한다
        private void HandleActionKeys(Keyboard keyboard)
        {
            Key[] digits = { Key.Digit1, Key.Digit2, Key.Digit3, Key.Digit4, Key.Digit5 };
            for (int i = 0; i < digits.Length; i++) _keys.Handle(SkillSlotStart + i, ButtonState.From(keyboard[digits[i]]));
            _keys.Handle(0, ButtonState.From(keyboard.zKey));
            _keys.Handle(1, ButtonState.From(keyboard.xKey));

            if (keyboard.leftShiftKey.wasPressedThisFrame || keyboard.rightShiftKey.wasPressedThisFrame)
                _keys.Dodge(ReadMoveInput(keyboard));
        }

        // 누르고 있는 이동 키(화살표 또는 WASD)를 월드 축 방향으로 (정규화 전)
        private static Vector3 ReadMoveInput(Keyboard keyboard)
        {
            Vector3 input = Vector3.zero;
            if (keyboard.upArrowKey.isPressed || keyboard.wKey.isPressed) input.z += 1f;
            if (keyboard.downArrowKey.isPressed || keyboard.sKey.isPressed) input.z -= 1f;
            if (keyboard.rightArrowKey.isPressed || keyboard.dKey.isPressed) input.x += 1f;
            if (keyboard.leftArrowKey.isPressed || keyboard.aKey.isPressed) input.x -= 1f;
            return input;
        }

        // 화살표·WASD 이동 (월드 축 기준). 행동 중에는 멈추고, 걸을 수 있는 행동(활 평타) 중엔 천천히 걸으며 타겟을 본다
        private void HandleMove(Keyboard keyboard)
        {
            Vector3 input = ReadMoveInput(keyboard);
            bool acting = _runner.IsBusyLocal;
            if (!_runner.CanMoveLocal) input = Vector3.zero;

            // 모으는 중엔 제자리에서 타겟 쪽으로만 돈다 (결정 S2-24)
            var chargeTarget = _runner.IsChargingLocal && _targeting != null ? _targeting.Current : null;
            if (chargeTarget != null)
            {
                var toTarget = chargeTarget.position - transform.position;
                toTarget.y = 0f;
                if (toTarget.sqrMagnitude > 0.01f)
                    transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(toTarget), _turnSpeed * Time.deltaTime);
            }

            var target = acting && _targeting != null ? _targeting.Current : null;
            float speed = 0f;
            Vector3 velocity = Vector3.zero;
            if (input.sqrMagnitude > 0.01f)
            {
                input.Normalize();
                speed = (acting ? _moveSpeed * _moveWhileActingScale : _moveSpeed) * _runner.MoveScale;
                velocity = input * speed;
                transform.position += velocity * Time.deltaTime;
                var face = input;
                if (target != null) { face = target.position - transform.position; face.y = 0f; }
                if (face.sqrMagnitude > 0.01f)
                    transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(face), _turnSpeed * Time.deltaTime);
            }

            bool strafe = target != null && _runner.Profile != null && _runner.Profile.StrafeWhileActing;
            if (strafe) _strafeUntil = Time.time + StrafeHoldTime;
            UpdateLocomotion(speed, velocity, Time.time < _strafeUntil);
        }

        // 걷기 애니 값을 넣는다. 평소엔 속력(Speed)만, 옆걸음 중엔 몸 기준 이동 방향(MoveX 옆·MoveY 앞, m/s)까지
        private void UpdateLocomotion(float speed, Vector3 velocity, bool strafe)
        {
            if (_hasSpeedParam) _animator.SetFloat(SpeedParam, speed);
            if (!_hasStrafeParams) return;
            var local = transform.InverseTransformDirection(velocity);
            if (_animator.GetBool(StrafeParam) != strafe) _animator.SetBool(StrafeParam, strafe);
            _animator.SetFloat(MoveXParam, local.x, MoveParamDamp, Time.deltaTime);
            _animator.SetFloat(MoveYParam, local.z, MoveParamDamp, Time.deltaTime);
        }
    }
}
