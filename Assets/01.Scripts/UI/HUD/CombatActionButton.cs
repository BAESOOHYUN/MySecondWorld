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

        // 손가락이 닿았다
        public void OnPointerDown(PointerEventData eventData)
        {
            var input = PlayerCombatInput.Local;
            if (input == null) return;
            _pressed = true;
            input.PressAction(_kind);
        }

        // 손을 뗐다
        public void OnPointerUp(PointerEventData eventData) => Release();

        // 누른 채로 화면이 닫혀도 모으기가 남지 않게
        private void OnDisable() => Release();

        // 눌러 둔 것을 푼다
        private void Release()
        {
            if (!_pressed) return;
            _pressed = false;
            var input = PlayerCombatInput.Local;
            if (input != null) input.ReleaseAction(_kind);
        }

        // 무기가 바뀌면 그림을 바꾸고, 남은 대기 시간을 그린다
        private void Update()
        {
            var input = PlayerCombatInput.Local;
            var skill = input != null ? input.GetActionSkill(_kind) : null;
            ShowArt(skill != null ? skill.Icon : null);
            ShowCooldown(skill, skill != null ? input.GetActionCooldown(_kind) : 0f);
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
