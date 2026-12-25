using Cysharp.Threading.Tasks;
using MySecondWorld.Combat;
using MySecondWorld.Combat.Player;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace MySecondWorld.UI
{
    // 평타·강공·회피 화면 버튼: 손에 든 무기에 맞는 그림과 남은 대기 시간을 보여주고, 강공·회피는 누름을 전달한다.
    // 평타의 누름은 같은 오브젝트의 OnScreenButton이 보낸다.
    public class CombatActionButton : MonoBehaviour, IPointerDownHandler, IPointerUpHandler
    {
        [SerializeField] private ActionButtonKind _kind;
        [Tooltip("스킬에 그림이 없을 때 보이는 기본 기호")]
        [SerializeField] private GameObject _placeholder;
        [Tooltip("스킬의 그림을 둥글게 잘라 보여주는 Image")]
        [SerializeField] private Image _art;
        [Tooltip("Image Type을 Filled / Radial 360으로 설정")]
        [SerializeField] private Image _cooldownOverlay;

        private bool _pressed; // 누르고 있다
        private PlayerCombatInput _input; // 알림을 받고 있는 내 캐릭터
        private bool _cooling;            // 쿨타임 그리기 반복이 돌고 있다

        // 내 캐릭터에 연결한다 (HUD가 먼저 켜졌으면 캐릭터가 생길 때)
        private void OnEnable()
        {
            PlayerCombatInput.LocalReady += Bind;
            if (PlayerCombatInput.Local != null) Bind(PlayerCombatInput.Local);
        }

        // 무기가 바뀔 때·쿨타임이 걸릴 때만 다시 그리도록 알림을 받는다 (2026-12-19, 예전엔 매 프레임 확인)
        private void Bind(PlayerCombatInput input)
        {
            Unbind();
            _input = input;
            _input.ActionsChanged += HandleActionsChanged;
            _input.CooldownChanged += HandleCooldownChanged;
            HandleActionsChanged();
        }

        // 알림을 끊는다
        private void Unbind()
        {
            if (_input == null) return;
            _input.ActionsChanged -= HandleActionsChanged;
            _input.CooldownChanged -= HandleCooldownChanged;
            _input = null;
        }

        // 무기가 바뀌었다: 그림을 바꾸고 쿨타임을 다시 본다
        private void HandleActionsChanged()
        {
            var skill = _input != null ? _input.GetActionSkill(_kind) : null;
            ShowArt(skill != null ? skill.Icon : null);
            if (_cooldownOverlay != null) _cooldownOverlay.enabled = false;
            HandleCooldownChanged();
        }

        // 쿨타임이 걸렸다: 끝날 때까지만 매 프레임 그린다
        private void HandleCooldownChanged()
        {
            if (_input == null) return;
            if (_cooling) { DrawCooldown(); return; }
            if (_input.GetActionCooldown(_kind) <= 0f) return;
            CooldownLoopAsync().Forget();
        }

        // 남은 쿨타임이 0이 될 때까지 매 프레임 덮개를 그린다
        private async UniTaskVoid CooldownLoopAsync()
        {
            _cooling = true;
            var ct = destroyCancellationToken;
            while (_input != null && isActiveAndEnabled && DrawCooldown() > 0f)
                if (await UniTask.NextFrame(ct).SuppressCancellationThrow()) break;
            _cooling = false;
        }

        // 지금 남은 쿨타임을 그리고 그 값을 돌려준다
        private float DrawCooldown()
        {
            var skill = _input != null ? _input.GetActionSkill(_kind) : null;
            float remaining = skill != null ? _input.GetActionCooldown(_kind) : 0f;
            ShowCooldown(skill, remaining);
            return remaining;
        }

        // 손가락이 닿았다
        public void OnPointerDown(PointerEventData eventData)
        {
            if (PlayerHealth.IsLocalDown) return;
            var input = PlayerCombatInput.Local;
            if (input == null) return;
            _pressed = true;
            input.PressAction(_kind);
        }

        // 손을 뗐다
        public void OnPointerUp(PointerEventData eventData) => Release();

        // 누른 채로 화면이 닫혀도 모으기가 남지 않게. 알림도 끊는다
        private void OnDisable()
        {
            Release();
            PlayerCombatInput.LocalReady -= Bind;
            Unbind();
        }

        // 눌러 둔 것을 푼다
        private void Release()
        {
            if (!_pressed) return;
            _pressed = false;
            var input = PlayerCombatInput.Local;
            if (input != null) input.ReleaseAction(_kind);
        }

        // 그림이 있으면 그림을, 없으면 기본 기호를 보여준다
        private void ShowArt(Sprite art)
        {
            bool hasArt = art != null;
            if (_art == null || (_art.sprite == art && _art.enabled == hasArt)) return;
            _art.sprite = art;
            _art.enabled = hasArt;
            if (_placeholder != null) _placeholder.SetActive(!hasArt);
        }

        // 남은 대기 시간만큼 어둡게 덮는다
        private void ShowCooldown(SlotSkill skill, float remaining)
        {
            if (_cooldownOverlay == null) return;
            bool cooling = remaining > 0f;
            _cooldownOverlay.enabled = cooling;
            if (cooling) _cooldownOverlay.fillAmount = Mathf.Clamp01(remaining / Mathf.Max(skill.Cooldown, 0.01f));
        }
    }
}
