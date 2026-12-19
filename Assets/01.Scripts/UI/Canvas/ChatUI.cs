using System;
using Cysharp.Text;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Mirror;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

namespace MySecondWorld.Network.Chat
{
    public class ChatUI : MonoBehaviour
    {
        public event Action<string> OnSubmitListener;

        private UnityEngine.Events.UnityAction<string> _onSelectHandler;

        [SerializeField] private GameObject _scrollView;  // ScrollView
        [SerializeField] private Transform _messageContainer;  // ScrollView > Viewport > Content
        [SerializeField] private TMP_InputField _messageInput;
        [SerializeField] private TMP_Text _messageTextPrefab;
        [SerializeField] private Button _exitButton;

        // ESC로 대화창 닫기 (2026-12-19). 키 알림으로 받는다 — 매 프레임 확인하지 않는다
        private InputAction _closeKey;

        private void Start()
        {
            _messageInput.interactable = false;
            _scrollView.SetActive(false);
            _exitButton.onClick.AddListener(CloseChatScrollView);
            _onSelectHandler = _ => _scrollView.SetActive(true);
            _messageInput.onSelect.AddListener(_onSelectHandler);

            _closeKey = new InputAction("ChatClose", InputActionType.Button, "<Keyboard>/escape");
            _closeKey.started += OnCloseKey;
            _closeKey.Enable();

            ChatPlayer.LocalReady += OnLocalPlayerReady;
            ChatPlayer.LocalStopped += OnLocalPlayerStopped;
            ChatPlayer.MessageReceived += CreateMessagePrefab;

            // UI보다 ChatPlayer가 먼저 스폰됐을 경우 대비
            if (ChatPlayer.Local != null)
                OnLocalPlayerReady();
        }

        private void OnDestroy()
        {
            if (_closeKey != null)
            {
                _closeKey.started -= OnCloseKey;
                _closeKey.Dispose();
            }

            ChatPlayer.LocalReady -= OnLocalPlayerReady;
            ChatPlayer.LocalStopped -= OnLocalPlayerStopped;
            ChatPlayer.MessageReceived -= CreateMessagePrefab;

            if (_messageInput != null)
            {
                _messageInput.onSubmit.RemoveListener(OnSubmit);
                if (_onSelectHandler != null)
                    _messageInput.onSelect.RemoveListener(_onSelectHandler);
            }
            if (_exitButton != null)
                _exitButton.onClick.RemoveListener(CloseChatScrollView);
        }
        
        public void OnLocalPlayerReady()
        {
            if (_messageInput == null) return;
            _messageInput.interactable = true;
            _messageInput.onSubmit.AddListener(OnSubmit);
        }

        public void OnLocalPlayerStopped()
        {
            if (_messageInput == null) return;
            _messageInput.interactable = false;
            _messageInput.onSubmit.RemoveListener(OnSubmit);
        }

        private void OnSubmit(string msg)
        {
            msg = msg.Trim();
            if (string.IsNullOrWhiteSpace(msg)) return;

            ChatPlayer.Local?.SendChatMessage(msg);
            _messageInput.text = string.Empty;
            ReactivateInputFieldAsync().Forget();
        }

        // TMP InputField는 Enter 제출 후 자체 deselect → 다음 프레임에 재활성화해야 이동 입력 차단 유지
        private async UniTaskVoid ReactivateInputFieldAsync()
        {
            await UniTask.NextFrame();
            if (_messageInput != null && _messageInput.interactable)
                _messageInput.ActivateInputField();
        }

        public void CreateMessagePrefab(string playerName, string message)
        {
            if (_messageTextPrefab == null || _messageContainer == null)
            {

                Debug.LogWarning("prefab or container is null");
                return;
            }

            TMP_Text entry = Instantiate(_messageTextPrefab, _messageContainer);

            string color = playerName == PlayerSession.LocalPlayerName
                ? (NetworkServer.active ? "red" : "blue")
                : "green";

            using var sb = ZString.CreateStringBuilder();
            sb.Append("<color=");
            sb.Append(color);
            sb.Append(">");
            sb.Append(playerName);
            sb.Append(":</color> ");
            sb.Append(message);
            entry.text = sb.ToString();
        }

        // 채팅 입력칸에 커서를 놓는다 (C 단축키, 2026-12-19). 입력칸을 고르면 대화창도 열린다
        public void FocusInput()
        {
            if (_messageInput == null || !_messageInput.interactable) return;
            _messageInput.Select();
            _messageInput.ActivateInputField();
        }

        // ESC: 대화창이 열려 있거나 입력 중이면 입력을 끝내고 대화창을 닫는다 (캐릭터가 다시 움직일 수 있게)
        private void OnCloseKey(InputAction.CallbackContext _)
        {
            if (_scrollView == null || _messageInput == null) return;
            if (!_scrollView.activeSelf && !_messageInput.isFocused) return;
            _messageInput.DeactivateInputField();
            if (EventSystem.current != null && EventSystem.current.currentSelectedGameObject == _messageInput.gameObject)
                EventSystem.current.SetSelectedGameObject(null);
            _scrollView.SetActive(false);
        }

        public void CloseChatScrollView()
        {
            _scrollView.SetActive(!_scrollView.activeSelf);
        }

    }
}