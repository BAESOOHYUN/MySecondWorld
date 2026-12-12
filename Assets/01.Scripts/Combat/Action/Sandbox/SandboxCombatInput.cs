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
    //   1~4    스킬 칸 = 행동 목록 3~6번 (0~2번은 Z·X·Shift). 조준 스킬(AimShape)은 누른 채 마우스로 조준하고 떼면 발동,
    //          0.2초 안에 톡 치면 타겟에게 자동, 조준 중 오른쪽 클릭 = 취소 (2026-12-11 결정 S3-1·S3-2)
    //   Shift  목록에서 첫 번째 '구르기(Dodge)' 행동 — 누르고 있는 이동 키 방향, 없으면 바라보는 앞쪽 (결정 S2-2: Space는 본 게임 점프)
    //   마우스 왼쪽 클릭  그 적으로 고정(다른 적 클릭 = 바꾸기, 고정한 적 다시 클릭 = 해제),  Tab  범위 안 적을 가까운 순으로 돌아가며 고정 (결정 D7)
    // 조준: 타겟 선택(CombatTargeting)의 대상 → 없으면 캐릭터 앞 2m.
    [RequireComponent(typeof(ActionRunner))]
    public class SandboxCombatInput : NetworkBehaviour
    {
        [SerializeField] private float _moveSpeed = 4f;
        [SerializeField] private float _turnSpeed = 720f;
        [Tooltip("걸을 수 있는 행동(활 평타) 중의 이동 속도 배율")]
        [Range(0f, 1f)] [SerializeField] private float _moveWhileActingScale = 0.6f;

        [Header("무기 (Q로 순서대로 바꿈, 2026-12-11 시험 씬 전용)")]
        [Tooltip("무기별 행동 목록. 0번이 처음 무기")]
        [SerializeField] private ActionProfileSO[] _weaponProfiles = new ActionProfileSO[0];
        [Tooltip("무기별 애니메이터 (같은 번호). 비우면 처음 애니메이터 그대로")]
        [SerializeField] private RuntimeAnimatorController[] _weaponAnimators = new RuntimeAnimatorController[0];
        [Tooltip("무기별 손에 드는 모델 (같은 번호). 적힌 모델을 모두 끈 뒤 지금 무기 것만 켠다. 비운 칸 = 아무것도 안 듦 (장신구 캐스터)")]
        [SerializeField] private GameObject[] _weaponModels = new GameObject[0];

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

        // 모으기 키: 지금 누르고 있는 모으기 키와 그 행동 번호, 그리고 이번 누름에서 모으기가 시작됐는지
        private UnityEngine.InputSystem.Controls.KeyControl _chargeKey;
        private int _chargeIndex = -1;
        private bool _chargeBegan;

        // 조준 키: 지금 누르고 있는 조준 스킬 키, 누른 시각, 오른쪽 클릭으로 취소했는지
        private const float AimTapTime = 0.2f; // 이보다 짧게 누르면 조준 없이 타겟에게 자동 (S3-1)
        private const int SkillSlotStart = 3;  // 숫자키 1 = 행동 목록 3번
        private UnityEngine.InputSystem.Controls.KeyControl _aimKey;
        private float _aimPressedAt;
        private bool _aimCancelled;
        private SkillAimIndicator _aimIndicator;

        // 같은 오브젝트의 부품을 찾는다
        private void Awake()
        {
            _aimIndicator = GetComponent<SkillAimIndicator>();
            _runner = GetComponent<ActionRunner>();
            _targeting = GetComponent<CombatTargeting>();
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

            if (keyboard.qKey.wasPressedThisFrame && _weaponProfiles.Length > 1) CmdNextWeapon();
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
            if (_weaponProfiles.Length == 0) return;
            _weapon = (_weapon + 1) % _weaponProfiles.Length;
            ApplyWeapon(_weapon); // 호스트·서버는 여기서 바로 (훅이 서버에선 안 불릴 수 있음)
        }

        // [각 화면] 무기 번호가 바뀌었다
        private void OnWeaponChanged(int _, int weapon) => ApplyWeapon(weapon);

        // 행동 목록과 애니메이터를 그 무기 것으로 바꾼다 (같은 무기면 아무것도 안 함)
        private void ApplyWeapon(int weapon)
        {
            if (weapon < 0 || weapon >= _weaponProfiles.Length || _weaponProfiles[weapon] == null) return;
            if (_runner.Profile == _weaponProfiles[weapon]) return;
            _runner.SetProfile(_weaponProfiles[weapon]); // 모으던 중이면 여기서 끝난다
            _chargeKey = null;
            EndAim();
            ShowWeaponModel(weapon);
            if (_animator == null) return;
            var controller = weapon < _weaponAnimators.Length && _weaponAnimators[weapon] != null ? _weaponAnimators[weapon] : _baseAnimator;
            if (_animator.runtimeAnimatorController != controller) _animator.runtimeAnimatorController = controller;
        }

        // 지금 무기의 손 모델만 보이게 한다 (같은 모델을 여러 무기가 쓰면 그 무기들에서 보인다)
        private void ShowWeaponModel(int weapon)
        {
            var current = weapon < _weaponModels.Length ? _weaponModels[weapon] : null;
            foreach (var model in _weaponModels)
                if (model != null) model.SetActive(false);
            if (current != null) current.SetActive(true);
        }

        // 숫자키·Z·X·Shift를 행동 번호로 바꿔 실행기에 요청한다
        private void HandleActionKeys(Keyboard keyboard)
        {
            Key[] digits = { Key.Digit1, Key.Digit2, Key.Digit3, Key.Digit4 };
            for (int i = 0; i < digits.Length; i++) PressOrHold(keyboard[digits[i]], SkillSlotStart + i);
            PressOrHold(keyboard.zKey, 0);
            PressOrHold(keyboard.xKey, 1);

            if (keyboard.leftShiftKey.wasPressedThisFrame || keyboard.rightShiftKey.wasPressedThisFrame)
            {
                int dodge = FindFirstDodge();
                if (dodge >= 0) Request(dodge, ReadMoveInput(keyboard));
            }
        }

        // 방금 눌렀으면 요청, 누르고 있고 그 행동이 '누르는 동안 반복'이면 매 프레임 요청 (실행기가 선입력으로 다음 차례에 낸다).
        // 모으기 행동이면 누름·뗌을 모으기로 처리한다
        private void PressOrHold(UnityEngine.InputSystem.Controls.KeyControl key, int index)
        {
            if (_runner.Profile == null || !_runner.Profile.TryGetAction(index, out var entry)) return;
            if (entry.IsCharge) { HandleChargeKey(key, index); return; }
            if (IsAimed(entry)) { HandleAimKey(key, index, entry.GetStep(0)); return; }
            if (key.wasPressedThisFrame) { Request(index); return; }
            if (key.isPressed && entry.RepeatWhileHeld) Request(index);
            else if (key.wasReleasedThisFrame && entry.RepeatWhileHeld) _runner.CancelBufferedRequest(index); // 떼면 바로 멈춘다
        }

        // 모으기 키: 누르면 모으기 시작(행동 중이라 못 하면 누르고 있는 동안 계속 시도), 떼면 모은 단계로 발동.
        // 끝내 모으기를 시작 못 하고 뗐으면(짧게 톡) 보통 요청으로 — 실행기가 선입력으로 기억했다가 안 모은 단계로 낸다.
        // 모으다가 구르기·피격으로 끊겼으면 떼도 아무것도 안 나간다
        private void HandleChargeKey(UnityEngine.InputSystem.Controls.KeyControl key, int index)
        {
            if (key.wasPressedThisFrame && _chargeKey == null)
            {
                _chargeKey = key;
                _chargeIndex = index;
                _chargeBegan = false;
            }
            if (_chargeKey != key) return;

            if (key.isPressed)
            {
                if (!_chargeBegan && !_runner.IsChargingLocal)
                {
                    ResolveAim(index, default, out _, out _); // 모으기 전에 타겟 쪽으로 돌아선다
                    _chargeBegan = _runner.TryBeginCharge(index);
                }
                return;
            }

            // 뗐다
            _chargeKey = null;
            if (_chargeBegan)
            {
                if (_runner.ChargingIndexLocal == index && ResolveAim(index, default, out var aim, out var netId))
                    _runner.ReleaseCharge(aim, netId);
            }
            else Request(index);
        }

        // 조준 스킬인가 (콤보·모으기가 아니고 첫 단계 스킬에 조준 방식이 있다)
        private static bool IsAimed(ActionProfileSO.Entry entry) =>
            !entry.IsCombo && !entry.IsCharge && entry.GetStep(0) != null && entry.GetStep(0).AimShape != SkillAimShape.None;

        // 조준 키 (결정 S3-1): 누르고 0.2초가 지나면 조준 표시가 마우스를 따라간다(사거리 밖이면 사거리 끝, S3-2).
        // 떼면 그 지점으로 발동, 0.2초 안에 뗐으면 타겟에게 자동. 조준 중 오른쪽 클릭이면 취소(떼도 안 나감)
        private void HandleAimKey(UnityEngine.InputSystem.Controls.KeyControl key, int index, SkillDefinition skill)
        {
            if (key.wasPressedThisFrame && _aimKey == null)
            {
                _aimKey = key;
                _aimPressedAt = Time.time;
                _aimCancelled = false;
            }
            if (_aimKey != key) return;

            bool aiming = Time.time - _aimPressedAt >= AimTapTime;
            if (key.isPressed)
            {
                if (_aimCancelled) return;
                var mouse = Mouse.current;
                if (aiming && mouse != null && mouse.rightButton.wasPressedThisFrame) { _aimCancelled = true; HideAim(); return; }
                if (aiming && _aimIndicator != null) _aimIndicator.Show(skill, MouseAim(skill), _runner.LocalCooldownRemaining(index));
                return;
            }

            // 뗐다
            bool cancelled = _aimCancelled;
            EndAim();
            if (cancelled) return;
            if (!aiming) { Request(index); return; }
            if (_runner.LocalCooldownRemaining(index) > 0f) return; // 회색(쿨타임)일 때 뗐다 — 표시로 이미 알렸으니 조용히 끝 (S3-16)

            var aim = MouseAim(skill);
            var flat = aim - transform.position;
            flat.y = 0f;
            if (flat.sqrMagnitude > 0.01f) transform.rotation = Quaternion.LookRotation(flat);
            _runner.TryRequest(index, aim, 0); // 직접 조준한 곳으로 — 타겟 유도 없음
        }

        // 마우스가 가리키는 바닥(캐릭터 높이의 평면) 지점을 그 스킬의 조준 지점으로 (사거리 안으로 자름)
        private Vector3 MouseAim(SkillDefinition skill)
        {
            var desired = transform.position + transform.forward * skill.AimRange;
            var mouse = Mouse.current;
            var cam = Camera.main;
            if (mouse != null && cam != null)
            {
                var ray = cam.ScreenPointToRay(mouse.position.ReadValue());
                var ground = new Plane(Vector3.up, transform.position);
                if (ground.Raycast(ray, out float enter)) desired = ray.GetPoint(enter);
            }
            return SkillAim.Clamp(skill, transform.position, desired, transform.forward);
        }

        // 조준을 끝내고 표시를 숨긴다
        private void EndAim()
        {
            _aimKey = null;
            _aimCancelled = false;
            HideAim();
        }

        // 조준 표시만 숨긴다
        private void HideAim()
        {
            if (_aimIndicator != null) _aimIndicator.Hide();
        }

        // 조준 지점을 정하고, 그쪽을 바라본 뒤 요청한다.
        // dodgeDir: 구르기 방향(이동 키). 비어 있으면 바라보는 앞쪽 — 실행기가 조준 지점 쪽으로 굴린다
        private void Request(int index, Vector3 dodgeDir = default)
        {
            if (ResolveAim(index, dodgeDir, out var aim, out var netId)) _runner.TryRequest(index, aim, netId);
        }

        // 행동 index의 조준 지점과 타겟 네트워크 번호를 정하고, 타겟이 있으면 그쪽으로 돌아선다. 목록에 없는 행동이면 false
        private bool ResolveAim(int index, Vector3 dodgeDir, out Vector3 aim, out uint netId)
        {
            aim = default;
            netId = 0;
            var profile = _runner.Profile;
            if (profile == null || !profile.TryGetAction(index, out var entry)) return false;

            Vector3 forward = dodgeDir.sqrMagnitude > 0.01f ? dodgeDir.normalized : transform.forward;
            aim = transform.position + forward * 2f;
            Transform target = null;
            if (entry.Kind != ActionKind.Dodge)
            {
                if (_targeting != null) target = _targeting.Current;
                else TryFindNearestTarget(profile, out target);
            }
            if (target != null)
            {
                var flat = target.position - transform.position;
                flat.y = 0f;
                if (flat.sqrMagnitude > 0.01f) transform.rotation = Quaternion.LookRotation(flat);
                // 서버가 허용하는 조준 거리 안이면 대상 위치, 너무 멀면 그쪽 방향으로 2m (헛스윙)
                aim = flat.magnitude <= profile.MaxAimReach ? target.position : transform.position + transform.forward * 2f;
                var identity = target.GetComponentInParent<NetworkIdentity>();
                if (identity != null) netId = identity.netId;
            }
            // 조준 스킬을 톡 쳐서 자동으로 쓸 때도 사거리 규칙은 같다 (땅: 사거리 끝까지 / 방향: 그쪽으로 사거리 끝까지)
            if (IsAimed(entry)) aim = SkillAim.Clamp(entry.GetStep(0), transform.position, aim, transform.forward);
            return true;
        }

        // 목록에서 첫 구르기 행동 번호 (없으면 -1)
        private int FindFirstDodge()
        {
            var actions = _runner.Profile != null ? _runner.Profile.Actions : null;
            if (actions == null) return -1;
            for (int i = 0; i < actions.Count; i++)
                if (actions[i].Kind == ActionKind.Dodge && actions[i].Skill != null) return i;
            return -1;
        }

        // 사거리 안 가장 가까운 살아 있는 대상
        private bool TryFindNearestTarget(ActionProfileSO profile, out Transform nearest)
        {
            nearest = null;
            var candidates = SphereAttackResolver.QueryCandidates(gameObject, transform.position, profile.MaxAimReach, profile.TargetLayers);
            float best = float.MaxValue;
            foreach (var c in candidates)
            {
                if (c is not Component comp) continue;
                float d = (comp.transform.position - transform.position).sqrMagnitude;
                if (d < best) { best = d; nearest = comp.transform; }
            }
            return nearest != null;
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
