using Cysharp.Threading.Tasks;
using MySecondWorld.Combat;
using MySecondWorld.Combat.Player;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace MySecondWorld.UI
{
    // 스킬 슬롯 1칸: 아이콘 + 원형 쿨다운 오버레이 + 키 번호. 누르면(터치/클릭) 해당 슬롯을 시전한다.
    // 모으기 스킬은 누르고 있는 동안 모으고, 손을 떼면 나간다.
    // 씬에서는 Button이 붙은 오브젝트 아래에 Image들을 두고 이 컴포넌트에 연결한다.
    [RequireComponent(typeof(Button))]
    public class SkillSlotButton : MonoBehaviour, IPointerDownHandler, IPointerUpHandler
    {
        [SerializeField] private Image _icon;
        [Tooltip("Image Type을 Filled / Radial 360으로 설정. 쿨다운 동안 차오르며 줄어든다.")]
        [SerializeField] private Image _cooldownOverlay;
        [SerializeField] private TMP_Text _keyLabel;
        [SerializeField] private TMP_Text _cooldownText;

        private PlayerCombatInput _input;
        private int _slotIndex;
        private SlotSkill _shown;       // 지금 그려 둔 스킬 (무기를 바꾸면 달라진다)
        private float _cooldownTotal;   // 이번 쿨타임의 전체 길이(오버레이 비율 계산용)
        private float _lastRemaining;
        private Button _button;
        private bool _holding;          // 모으기 스킬을 누르고 있었다 (뗄 때 오는 '누름' 신호는 무시한다)
        private bool _cooling;          // 쿨타임 그리기 반복이 돌고 있다 (두 번 시작하지 않게)

        private void Awake()
        {
            _button = GetComponent<Button>();
            _button.onClick.AddListener(OnClick);
        }

        // 버튼 연결 정리
        private void OnDestroy()
        {
            if (_button != null) _button.onClick.RemoveListener(OnClick);
            Unbind();
        }

        // 스킬 칸 slotIndex를 내 캐릭터에 연결한다
        public void Bind(PlayerCombatInput input, int slotIndex)
        {
            Unbind();
            _input = input;
            _slotIndex = slotIndex;
            gameObject.SetActive(true);
            if (_keyLabel != null)
            {
                _keyLabel.text = (slotIndex + 1).ToString();
                _keyLabel.gameObject.SetActive(Keyboard.current != null);
            }
            _cooldownTotal = 0f;
            _lastRemaining = 0f;
            input.ActionsChanged += HandleActionsChanged;
            input.CooldownChanged += HandleCooldownChanged;
            HandleActionsChanged();
        }

        // 연결을 푼다
        public void Unbind()
        {
            if (_input == null) return;
            _input.ActionsChanged -= HandleActionsChanged;
            _input.CooldownChanged -= HandleCooldownChanged;
            _input = null;
        }

        // 무기가 바뀌었다: 그림을 바꾸고, 새 스킬의 쿨타임이 남아 있으면 그린다
        private void HandleActionsChanged()
        {
            if (_input == null) return;
            ShowSkill(_input.GetSlotSkill(_slotIndex));
            _cooldownTotal = 0f;
            _lastRemaining = 0f;
            SetCooldownVisual(0f);
            HandleCooldownChanged();
        }

        // 쿨타임이 걸렸다(또는 돌려받았다): 끝날 때까지만 매 프레임 그린다
        private void HandleCooldownChanged()
        {
            if (_input == null) return;
            if (_cooling) { DrawCooldown(); return; } // 이미 돌고 있으면 지금 값만 반영 (돌려받아 0이 됐을 때)
            if (_input.GetSlotCooldown(_slotIndex) <= 0f) return;
            CooldownLoopAsync().Forget();
        }

        // 남은 쿨타임이 0이 될 때까지 매 프레임 덮개·숫자를 그린다
        private async UniTaskVoid CooldownLoopAsync()
        {
            _cooling = true;
            var ct = destroyCancellationToken;
            while (_input != null && DrawCooldown() > 0f)
                if (await UniTask.NextFrame(ct).SuppressCancellationThrow()) break;
            _cooling = false;
        }

        // 지금 남은 쿨타임을 그리고 그 값을 돌려준다
        private float DrawCooldown()
        {
            float remaining = _input != null ? _input.GetSlotCooldown(_slotIndex) : 0f;
            if (remaining > _lastRemaining + 0.05f) _cooldownTotal = remaining; // 새 쿨타임이 시작됐다
            _lastRemaining = remaining;
            SetCooldownVisual(remaining);
            return remaining;
        }

        // 칸을 누르면 그 스킬을 타겟에게 바로 쓴다 (모으기 스킬은 누르고 떼는 쪽에서 처리)
        private void OnClick()
        {
            if (PlayerHealth.IsLocalDown) return;
            if (_input != null && !_holding) _input.CastSlot(_slotIndex);
        }

        // 모으기 스킬 칸을 누르기 시작했다
        public void OnPointerDown(PointerEventData eventData)
        {
            if (PlayerHealth.IsLocalDown) { _holding = false; return; }
            _holding = _input != null && _input.IsHoldSlot(_slotIndex);
            if (_holding) _input.PressSlot(_slotIndex);
        }

        // 손을 뗐다 → 모은 만큼 나간다
        public void OnPointerUp(PointerEventData eventData)
        {
            if (_holding && _input != null) _input.ReleaseSlot(_slotIndex);
        }

        // 스킬 그림을 그린다. 그림이 없는 스킬은 이름을 글로 보여준다
        private void ShowSkill(SlotSkill skill)
        {
            _shown = skill;
            if (_icon == null) return;
            _icon.sprite = skill != null ? skill.Icon : null;
            _icon.enabled = _icon.sprite != null;
        }

        private void SetCooldownVisual(float remaining)
        {
            bool cooling = remaining > 0f;
            if (_cooldownOverlay != null)
            {
                _cooldownOverlay.enabled = cooling;
                if (cooling) _cooldownOverlay.fillAmount = Mathf.Clamp01(remaining / Mathf.Max(_cooldownTotal, 0.01f));
            }
            if (_cooldownText != null)
            {
                string idle = _shown != null && _shown.Icon == null ? _shown.DisplayName : string.Empty;
                _cooldownText.text = cooling ? remaining.ToString(remaining >= 1f ? "0" : "0.0") : idle;
            }
        }
    }
}
