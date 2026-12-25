using TMPro;
using MySecondWorld.Combat.Player;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace MySecondWorld.UI
{
    // 화면 버튼에 붙이는 단축키 도우미 (2026-12-19 사용자 요청: "눌렸다"가 보이게, 무슨 키인지 안내)
    //   1) 손가락·마우스로 누르거나 키보드 단축키를 누르는 동안 버튼이 살짝 작아진다
    //   2) 버튼 모서리 글자(_label)에 단축키를 적는다 (키보드가 없는 폰에서는 숨긴다)
    //   3) _clickButton이면 단축키로 같은 오브젝트의 Button을 누른 것처럼 한다 (인벤토리 I·꾸미기 U·컴패니언 부활 Alt+J·소환 Alt+P·따라오기 Alt+F)
    //      전투 키(E·R·Shift·1~5·H)는 PlayerCombatInput이 이미 처리하므로 모양만 바꾼다
    // 매 프레임 도는 코드 없음 — 키는 InputAction의 started/canceled 알림으로 받는다
    public class KeyShortcut : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerExitHandler
    {
        [Tooltip("단축키 경로. 예: <Keyboard>/e, <Keyboard>/leftShift. 여러 개는 쉼표로 (<Keyboard>/w,<Keyboard>/upArrow). 비우면 키 없이 누름 모양만")]
        [SerializeField] private string _binding;
        [Tooltip("함께 눌러야 하는 키. 예: <Keyboard>/alt (Alt+H). 비우면 없음")]
        [SerializeField] private string _modifier;
        [Tooltip("버튼에 적을 글자. 예: E, Shift, Alt+H")]
        [SerializeField] private string _hint;
        [SerializeField] private TMP_Text _label;
        [Tooltip("단축키로 이 오브젝트의 Button을 누른다 (전투 키처럼 다른 곳이 처리하면 끈다)")]
        [SerializeField] private bool _clickButton;
        [Tooltip("단축키를 눌렀을 때 더 할 일 (채팅 입력칸 열기 등)")]
        [SerializeField] private UnityEvent _onKey;
        [Tooltip("키를 뗄 때 실행한다 (채팅칸 열기: 누르는 순간 열면 그 글자가 칸에 찍힐 수 있다)")]
        [SerializeField] private bool _fireOnRelease;
        [SerializeField] private float _pressedScale = 0.88f;
        [Tooltip("사망 상태에서도 허용할 단축키인가 (채팅·시스템 메뉴 등)")]
        [SerializeField] private bool _allowWhileDead;

        private InputAction _action;
        private Button _button;
        private Vector3 _baseScale;
        private Vector2 _basePosition; // 누르기 직전 자리 (뗄 때 되돌린다)
        private bool _pressed;

        // 단축키 알림을 만들고, 버튼 글자를 적는다
        private void Awake()
        {
            _button = GetComponent<Button>();
            _baseScale = transform.localScale;

            if (_label != null)
            {
                _label.text = _hint;
                _label.gameObject.SetActive(!string.IsNullOrEmpty(_hint) && Keyboard.current != null);
            }

            if (string.IsNullOrEmpty(_binding)) return;
            _action = new InputAction(name: name, type: InputActionType.Button);
            if (string.IsNullOrEmpty(_modifier))
                foreach (var path in _binding.Split(','))
                    _action.AddBinding(path.Trim());
            else _action.AddCompositeBinding("OneModifier").With("Modifier", _modifier).With("Binding", _binding);
            _action.started += OnKeyDown;
            _action.canceled += OnKeyUp;
        }

        // 켜져 있는 동안만 단축키를 듣는다
        private void OnEnable() => _action?.Enable();

        // 꺼지면 단축키를 끊고 눌린 모양을 푼다
        private void OnDisable()
        {
            _action?.Disable();
            SetPressed(false);
        }

        // 알림 정리
        private void OnDestroy()
        {
            if (_action == null) return;
            _action.started -= OnKeyDown;
            _action.canceled -= OnKeyUp;
            _action.Dispose();
        }

        // 단축키를 눌렀다: NPC 대화·메뉴·상점 중이거나 글자 입력 중이면 무시 (이동·공격이 막히는 조건과 같다, 2026-12-19).
        // 누른 모양 + (설정했으면) 버튼 누르기·추가 일
        private void OnKeyDown(InputAction.CallbackContext _)
        {
            if (OnUIChecker.IsGameplayBlockedByUI || (!_allowWhileDead && PlayerHealth.IsLocalDown)) return;
            SetPressed(true);
            if (!_fireOnRelease) Fire();
        }

        // 단축키를 뗐다: 눌린 모양을 풀고, (설정했으면) 이때 실행
        private void OnKeyUp(InputAction.CallbackContext _)
        {
            bool wasPressed = _pressed;
            SetPressed(false);
            if (_fireOnRelease && wasPressed) Fire();
        }

        // 버튼 누르기 + 추가 일
        private void Fire()
        {
            if (_clickButton && _button != null && _button.IsActive() && _button.interactable) _button.onClick.Invoke();
            _onKey?.Invoke();
        }

        // 손가락·마우스가 닿았다 / 뗐다 / 밖으로 나갔다
        public void OnPointerDown(PointerEventData eventData)
        {
            if (!_allowWhileDead && PlayerHealth.IsLocalDown) return;
            SetPressed(true);
        }
        public void OnPointerUp(PointerEventData eventData) => SetPressed(false);
        public void OnPointerExit(PointerEventData eventData) => SetPressed(false);

        // 눌린 동안 살짝 작게. 기준점(pivot)이 모서리여도 버튼 중앙을 향해 줄어들게 자리를 같이 옮긴다
        private void SetPressed(bool pressed)
        {
            if (_pressed == pressed) return;
            _pressed = pressed;
            var rt = transform as RectTransform;
            if (pressed)
            {
                transform.localScale = _baseScale * _pressedScale;
                if (rt == null) return;
                _basePosition = rt.anchoredPosition;
                // 기준점에서 중앙까지의 거리만큼, 줄어든 비율로 옮기면 중앙이 제자리에 남는다
                var toCenter = Vector2.Scale(new Vector2(0.5f, 0.5f) - rt.pivot, rt.rect.size);
                rt.anchoredPosition = _basePosition + Vector2.Scale(toCenter, (Vector2)_baseScale) * (1f - _pressedScale);
            }
            else
            {
                transform.localScale = _baseScale;
                if (rt != null && _pressedScale != 1f) rt.anchoredPosition = _basePosition;
            }
        }
    }
}
