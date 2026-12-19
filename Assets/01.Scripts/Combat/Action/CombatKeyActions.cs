using Mirror;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace MySecondWorld.Combat
{
    // 버튼 하나의 이번 프레임 상태. 키보드 키든 InputAction(모바일 화면 버튼 포함)이든 같은 모양으로 넘긴다
    public readonly struct ButtonState
    {
        public readonly bool Pressed;   // 이번 프레임에 눌렀다
        public readonly bool Held;      // 누르고 있다
        public readonly bool Released;  // 이번 프레임에 뗐다

        public ButtonState(bool pressed, bool held, bool released)
        {
            Pressed = pressed;
            Held = held;
            Released = released;
        }

        // 키보드 키에서 읽는다
        public static ButtonState From(KeyControl key) =>
            new(key.wasPressedThisFrame, key.isPressed, key.wasReleasedThisFrame);

        // InputAction에서 읽는다
        public static ButtonState From(InputAction action) =>
            new(action.WasPressedThisFrame(), action.IsPressed(), action.WasReleasedThisFrame());
    }

    // [주인 클라] 버튼 입력 → 행동 요청 (시험 씬과 본게임이 같이 쓴다, 2026-12-13 본게임 교체).
    // 누르면 바로 / 누르는 동안 반복 / 모으기 / 마우스 조준을 행동 목록의 설정에 따라 가르고,
    // 조준 지점과 타겟을 정해 ActionRunner에 요청한다.
    public class CombatKeyActions
    {
        private const float AimTapTime = 0.2f; // 이보다 짧게 누르면 조준 없이 타겟에게 자동 (S3-1)

        private readonly ActionRunner _runner;
        private readonly CombatTargeting _targeting;
        private readonly SkillAimIndicator _aimIndicator;
        private readonly Transform _transform;

        // 모으기: 지금 누르고 있는 모으기 행동 번호(-1 = 없음)와, 이번 누름에서 모으기가 시작됐는지
        private int _chargeIndex = -1;
        private bool _chargeBegan;

        // 조준: 지금 누르고 있는 조준 행동 번호(-1 = 없음), 누른 시각, 오른쪽 클릭으로 취소했는지
        private int _aimIndex = -1;
        private float _aimPressedAt;
        private bool _aimCancelled;

        // targeting·aimIndicator는 없어도 된다
        public CombatKeyActions(ActionRunner runner, CombatTargeting targeting, SkillAimIndicator aimIndicator)
        {
            _runner = runner;
            _targeting = targeting;
            _aimIndicator = aimIndicator;
            _transform = runner.transform;
        }

        // 행동 index에 연결된 버튼의 이번 프레임 상태를 처리한다
        public void Handle(int index, ButtonState button)
        {
            if (_runner.Profile == null || !_runner.Profile.TryGetAction(index, out var entry)) return;
            if (entry.IsCharge) { HandleCharge(index, button, entry.GetStep(0)); return; }
            if (IsAimed(entry)) { HandleAim(index, button, entry.GetStep(0)); return; }
            if (button.Pressed) { Request(index); return; }
            // 누르고 있고 '누르는 동안 반복'이면 매 프레임 요청 (실행기가 선입력으로 다음 차례에 낸다)
            if (button.Held && entry.RepeatWhileHeld) Request(index);
            else if (button.Released && entry.RepeatWhileHeld) _runner.CancelBufferedRequest(index); // 떼면 바로 멈춘다
        }

        // 화면 버튼 톡 누르기: 조준·모으기 없이 타겟에게 바로
        public void Tap(int index) => Request(index);

        // 구르기. direction: 누른 이동 방향 (비어 있으면 바라보는 앞쪽)
        public void Dodge(Vector3 direction)
        {
            int dodge = FindFirstDodge();
            if (dodge >= 0) Request(dodge, direction);
        }

        // 구르기(순간이동) 행동의 번호. 없으면 -1 — 화면 버튼이 그림과 대기 시간을 읽는다
        public int DodgeIndex => FindFirstDodge();

        // 조준 표시와 모으기를 모두 그만둔다 (무기 교체·스턴·대화창 등)
        public void Cancel()
        {
            _chargeIndex = -1;
            EndAim();
            _runner.CancelCharge();
        }

        // 모으기 버튼: 누르면 모으기 시작(행동 중이라 못 하면 누르고 있는 동안 계속 시도), 떼면 모은 단계로 발동.
        // 끝내 모으기를 시작 못 하고 뗐으면(짧게 톡) 보통 요청으로 — 실행기가 선입력으로 기억했다가 안 모은 단계로 낸다.
        // 모으다가 구르기·피격으로 끊겼으면 떼도 아무것도 안 나간다
        private void HandleCharge(int index, ButtonState button, SkillDefinition first)
        {
            if (button.Pressed && _chargeIndex < 0)
            {
                _chargeIndex = index;
                _chargeBegan = false;
                _aimPressedAt = Time.time;
                _aimCancelled = false;
            }
            if (_chargeIndex != index) return;

            // 조준 방식이 있는 모으기 스킬(활 1·2번)은 누르는 동안 장판을 보여 주고, 떼면 마우스 쪽으로 쏜다
            bool aiming = first != null && first.AimShape != SkillAimShape.None && Time.time - _aimPressedAt >= AimTapTime;

            if (button.Held)
            {
                if (_aimCancelled) return;
                if (!_chargeBegan && !_runner.IsChargingLocal)
                {
                    ResolveAim(index, default, out _, out _); // 모으기 전에 타겟 쪽으로 돌아선다
                    _chargeBegan = _runner.TryBeginCharge(index);
                }
                if (!aiming) return;

                var mouse = Mouse.current;
                if (mouse != null && mouse.rightButton.wasPressedThisFrame)
                {
                    _aimCancelled = true;
                    HideAim();
                    _runner.CancelCharge();
                }
                else if (_chargeBegan && !_runner.IsChargingLocal) HideAim(); // 구르기·피격으로 끊김
                else if (_aimIndicator != null) _aimIndicator.Show(first, MouseAim(first), _runner.LocalCooldownRemaining(index));
                return;
            }

            // 뗐다
            _chargeIndex = -1;
            HideAim();
            if (_aimCancelled) return;
            if (!_chargeBegan) { if (!aiming) Request(index); return; }
            if (_runner.ChargingIndexLocal != index) return;

            if (aiming)
            {
                var aim = MouseAim(first);
                var flat = aim - _transform.position;
                flat.y = 0f;
                if (flat.sqrMagnitude > 0.01f) _transform.rotation = Quaternion.LookRotation(flat);
                _runner.ReleaseCharge(aim, 0); // 직접 조준한 곳으로 — 타겟 유도 없음
            }
            else if (ResolveAim(index, default, out var autoAim, out var netId)) _runner.ReleaseCharge(autoAim, netId);
        }

        // 조준 스킬인가 (콤보·모으기가 아니고 첫 단계 스킬에 조준 방식이 있다)
        private static bool IsAimed(ActionProfileSO.Entry entry) =>
            !entry.IsCombo && !entry.IsCharge && entry.GetStep(0) != null && entry.GetStep(0).AimShape != SkillAimShape.None;

        // 조준 버튼 (결정 S3-1): 누르고 0.2초가 지나면 조준 표시가 마우스를 따라간다(사거리 밖이면 사거리 끝, S3-2).
        // 떼면 그 지점으로 발동, 0.2초 안에 뗐으면 타겟에게 자동. 조준 중 오른쪽 클릭이면 취소(떼도 안 나감)
        private void HandleAim(int index, ButtonState button, SkillDefinition skill)
        {
            if (button.Pressed && _aimIndex < 0)
            {
                _aimIndex = index;
                _aimPressedAt = Time.time;
                _aimCancelled = false;
            }
            if (_aimIndex != index) return;

            bool aiming = Time.time - _aimPressedAt >= AimTapTime;
            if (button.Held)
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
            var flat = aim - _transform.position;
            flat.y = 0f;
            if (flat.sqrMagnitude > 0.01f) _transform.rotation = Quaternion.LookRotation(flat);
            _runner.TryRequest(index, aim, 0); // 직접 조준한 곳으로 — 타겟 유도 없음
        }

        // 마우스가 가리키는 바닥(캐릭터 높이의 평면) 지점을 그 스킬의 조준 지점으로 (사거리 안으로 자름)
        private Vector3 MouseAim(SkillDefinition skill)
        {
            var desired = _transform.position + _transform.forward * skill.AimRange;
            var mouse = Mouse.current;
            var cam = Camera.main;
            if (mouse != null && cam != null)
            {
                var ray = cam.ScreenPointToRay(mouse.position.ReadValue());
                var ground = new Plane(Vector3.up, _transform.position);
                if (ground.Raycast(ray, out float enter)) desired = ray.GetPoint(enter);
            }
            return SkillAim.Clamp(skill, _transform.position, desired, _transform.forward);
        }

        // 조준을 끝내고 표시를 숨긴다
        private void EndAim()
        {
            _aimIndex = -1;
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

            Vector3 forward = dodgeDir.sqrMagnitude > 0.01f ? dodgeDir.normalized : _transform.forward;
            aim = _transform.position + forward * 2f;
            Transform target = entry.Kind != ActionKind.Dodge && _targeting != null ? _targeting.Current : null;
            if (target != null)
            {
                var flat = target.position - _transform.position;
                flat.y = 0f;
                if (flat.sqrMagnitude > 0.01f) _transform.rotation = Quaternion.LookRotation(flat);
                // 서버가 허용하는 조준 거리 안이면 대상 위치, 너무 멀면 그쪽 방향으로 2m (헛스윙)
                aim = flat.magnitude <= profile.MaxAimReach ? target.position : _transform.position + _transform.forward * 2f;
                var identity = target.GetComponentInParent<NetworkIdentity>();
                if (identity != null) netId = identity.netId;
            }
            // 조준 스킬을 톡 쳐서 자동으로 쓸 때도 사거리 규칙은 같다 (땅: 사거리 끝까지 / 방향: 그쪽으로 사거리 끝까지)
            // 모으기 스킬도 조준 방식이 있으면 같다 (사거리 밖 타겟에게 떼면 서버가 거부해 버린다)
            var first = entry.GetStep(0);
            if (IsAimed(entry) || (entry.IsCharge && first != null && first.AimShape != SkillAimShape.None))
                aim = SkillAim.Clamp(first, _transform.position, aim, _transform.forward);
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
    }
}
