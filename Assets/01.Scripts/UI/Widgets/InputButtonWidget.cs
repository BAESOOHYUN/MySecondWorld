using TMPro;
using MySecondWorld.Combat.Player;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace MySecondWorld.UI
{
    /// <summary>
    /// ActionMap.inputactions의 InputActionReference를 받아 화면 버튼의 UI 표현과 클릭 중계를 담당하는 위젯.
    ///   1) 포인터 터치/클릭 또는 연결된 입력 액션이 눌리는 동안 버튼을 살짝 축소하는 눌림 연출
    ///   2) 모서리 힌트 라벨(_label)에 단축키 표시 (키보드 없는 모바일에서는 자동 숨김)
    ///   3) _clickButton이 켜져 있으면 입력 시 같은 오브젝트의 Button.onClick을 중계 (전투 키는 PlayerCombatInput이 직접 처리하므로 연출·힌트만 담당)
    /// </summary>
    public class InputButtonWidget : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerExitHandler
    {
        public enum AxisDirection { None, Up, Down, Left, Right }

        [Tooltip("ActionMap.inputactions에서 연결할 입력 액션 (비우면 키 없이 누름 모양만)")]
        [SerializeField] private InputActionReference _actionRef;
        [Tooltip("Vector2 이동 액션(Player/Move)의 한 방향만 반응시킬 때 지정 (일반 버튼은 None)")]
        [SerializeField] private AxisDirection _axisDirection = AxisDirection.None;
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

        private Button _button;
        private Vector3 _baseScale;
        private Vector2 _basePosition; // 누르기 직전 자리 (뗄 때 되돌린다)
        private bool _pressed;

        private void Awake()
        {
            _button = GetComponent<Button>();
            _baseScale = transform.localScale;

            if (_label != null)
            {
                _label.text = _hint;
                _label.gameObject.SetActive(!string.IsNullOrEmpty(_hint) && Keyboard.current != null);
            }
        }

        // 공유 InputActionAsset의 액션이므로 Enable만 보장하고, OnDisable에서 Disable()은 부르지 않는다(다른 구독자 보호).
        private void OnEnable()
        {
            var action = _actionRef != null ? _actionRef.action : null;
            if (action == null) return;

            action.Enable();
            if (_axisDirection != AxisDirection.None)
            {
                action.performed += OnAxisChanged;
                action.canceled += OnAxisChanged;
            }
            else
            {
                action.started += OnKeyDown;
                action.canceled += OnKeyUp;
            }
        }

        private void OnDisable()
        {
            var action = _actionRef != null ? _actionRef.action : null;
            if (action != null)
            {
                if (_axisDirection != AxisDirection.None)
                {
                    action.performed -= OnAxisChanged;
                    action.canceled -= OnAxisChanged;
                }
                else
                {
                    action.started -= OnKeyDown;
                    action.canceled -= OnKeyUp;
                }
            }
            SetPressed(false);
        }

        private bool IsInputBlocked =>
            OnUIChecker.IsGameplayBlockedByUI || (!_allowWhileDead && PlayerHealth.IsLocalDown);

        // Vector2 이동 액션(WASD/방향키)의 특정 방향 눌림 연출
        private void OnAxisChanged(InputAction.CallbackContext ctx)
        {
            if (IsInputBlocked)
            {
                SetPressed(false);
                return;
            }

            Vector2 v = ctx.ReadValue<Vector2>();
            bool active = _axisDirection switch
            {
                AxisDirection.Up => v.y > 0.5f,
                AxisDirection.Down => v.y < -0.5f,
                AxisDirection.Left => v.x < -0.5f,
                AxisDirection.Right => v.x > 0.5f,
                _ => false,
            };
            SetPressed(active);
        }

        // 단축키를 눌렀다: NPC 대화·메뉴·상점 중이거나 글자 입력 중이면 무시 (이동·공격이 막히는 조건과 같다).
        private void OnKeyDown(InputAction.CallbackContext _)
        {
            if (IsInputBlocked) return;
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
