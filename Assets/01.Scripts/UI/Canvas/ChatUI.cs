using System;
using System.Collections.Generic;
using Cysharp.Text;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Mirror;
using UnityEngine.EventSystems;
using EnhancedUI.EnhancedScroller;
using MySecondWorld.UI;
using MySecondWorld.Combat.Player;

namespace MySecondWorld.Network.Chat
{
    public class ChatUI : MonoBehaviour, IEnhancedScrollerDelegate
    {
        private const int DeathOverlayChatSortingOrder = 91; // DeathCanvas(90) 위, ConfirmCanvas(99)·ScreenFade(100) 아래
        private const int MaxMessages = 100;
        private const float FallbackScrollerWidth = 376f;
        private const float MinCellHeight = 24f;

        private struct ChatEntry
        {
            public string FormattedText;
            public float Height;
        }

        public event Action<string> OnSubmitListener;

        private UnityEngine.Events.UnityAction<string> _onSelectHandler;
        private Canvas _canvas;
        private int _defaultSortingOrder;
        private PlayerHealth _boundPlayer;

        private readonly List<ChatEntry> _messages = new();
        private TMP_Text _measureText;
        private float _measuredWidth = -1f;
        private int _basePaddingTop = 6;
        private bool _dirty;

        [SerializeField] private GameObject _scrollView;  // ScrollView
        [SerializeField] private EnhancedScroller _scroller;
        [SerializeField] private ChatMessageCellView _cellViewPrefab;
        [SerializeField] private TMP_InputField _messageInput;
        [SerializeField] private Button _exitButton;

        private void Start()
        {
            _canvas = GetComponent<Canvas>();
            if (_canvas != null) _defaultSortingOrder = _canvas.sortingOrder;

            _messageInput.interactable = false;

            if (_scroller != null)
            {
                _scroller.Delegate = this;
                if (_scroller.padding != null)
                    _basePaddingTop = _scroller.padding.top;
            }

            if (_cellViewPrefab != null && _cellViewPrefab.MessageText != null)
            {
                _measureText = Instantiate(_cellViewPrefab.MessageText, transform);
                _measureText.name = "__ChatHeightMeasure";
                _measureText.gameObject.SetActive(false);
            }

            _scrollView.SetActive(false);
            _exitButton.onClick.AddListener(CloseChatScrollView);
            _onSelectHandler = _ => OpenChat();
            _messageInput.onSelect.AddListener(_onSelectHandler);

            ChatPlayer.LocalReady += OnLocalPlayerReady;
            ChatPlayer.LocalStopped += OnLocalPlayerStopped;
            ChatPlayer.MessageReceived += CreateMessagePrefab;

            // UI보다 ChatPlayer가 먼저 스폰됐을 경우 대비
            if (ChatPlayer.Local != null)
                OnLocalPlayerReady();

            if (PlayerHealth.Local != null) BindPlayerHealth(PlayerHealth.Local);
            PlayerHealth.LocalReady += BindPlayerHealth;
        }

        private void OnDestroy()
        {
            EscapeStack.Remove(CloseChat);
            UnbindPlayerHealth();
            PlayerHealth.LocalReady -= BindPlayerHealth;
            RestoreSortingOrder();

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

            if (_scroller != null)
                _scroller.Delegate = null;

            if (_measureText != null)
                Destroy(_measureText.gameObject);
        }
        
        public void OnLocalPlayerReady()
        {
            if (_messageInput == null) return;
            _messageInput.interactable = true;
            _messageInput.onSubmit.AddListener(OnSubmit);
        }

        public void OnLocalPlayerStopped()
        {
            RestoreSortingOrder();
            if (_messageInput == null) return;
            _messageInput.interactable = false;
            _messageInput.onSubmit.RemoveListener(OnSubmit);
        }

        private void BindPlayerHealth(PlayerHealth player)
        {
            UnbindPlayerHealth();
            _boundPlayer = player;
            _boundPlayer.LocalDied += RaiseAboveDeathCanvas;
            _boundPlayer.LocalRespawned += RestoreSortingOrder;
            if (_boundPlayer.IsDown) RaiseAboveDeathCanvas();
        }

        private void UnbindPlayerHealth()
        {
            if (_boundPlayer == null) return;
            _boundPlayer.LocalDied -= RaiseAboveDeathCanvas;
            _boundPlayer.LocalRespawned -= RestoreSortingOrder;
            _boundPlayer = null;
        }

        private void RaiseAboveDeathCanvas()
        {
            if (_canvas != null) _canvas.sortingOrder = DeathOverlayChatSortingOrder;
        }

        private void RestoreSortingOrder()
        {
            if (_canvas != null) _canvas.sortingOrder = _defaultSortingOrder;
        }

        private void OnSubmit(string msg)
        {
            msg = msg.Trim();
            if (string.IsNullOrWhiteSpace(msg))
            {
                _messageInput.text = string.Empty;
                CloseChat();
                return;
            }

            ChatPlayer.Local?.SendChatMessage(msg);
            _messageInput.text = string.Empty;
            ReactivateInputFieldAsync().Forget();
        }

        // TMP InputField는 Enter 제출 후 자체 deselect → 다음 프레임에 재활성화해야 이동 입력 차단 유지
        private async UniTaskVoid ReactivateInputFieldAsync()
        {
            await UniTask.NextFrame();
            if (_messageInput != null && _messageInput.interactable && _scrollView != null && _scrollView.activeSelf)
                _messageInput.ActivateInputField();
        }

        public void CreateMessagePrefab(string playerName, string message)
        {
            if (_cellViewPrefab == null || _scroller == null)
            {
                Debug.LogWarning("[ChatUI] _cellViewPrefab 또는 _scroller가 연결되지 않았습니다.");
                return;
            }

            bool isSelf = playerName == PlayerSession.LocalPlayerName;
            string color = isSelf
                ? (NetworkServer.active ? "red" : "blue")
                : "green";

            using var sb = ZString.CreateStringBuilder();
            sb.Append("<color=");
            sb.Append(color);
            sb.Append(">");
            sb.Append(playerName);
            sb.Append(":</color> ");
            sb.Append(message);
            string formatted = sb.ToString();

            float width = GetCellTextWidth();
            float height = MeasureCellHeight(formatted, width);

            bool isOpen = _scrollView != null && _scrollView.activeInHierarchy;
            bool stickToBottom = isSelf || (isOpen && (_scroller.ScrollSize <= 0f || _scroller.NormalizedScrollPosition >= 0.95f));
            float prevScrollPos = isOpen ? _scroller.ScrollPosition : 0f;

            float removedHeight = 0f;
            if (_messages.Count >= MaxMessages)
            {
                removedHeight = _messages[0].Height + _scroller.spacing;
                _messages.RemoveAt(0);
            }
            _messages.Add(new ChatEntry { FormattedText = formatted, Height = height });

            if (!isOpen)
            {
                _dirty = true;
                return;
            }

            EnsureHeightsMatchWidth();
            UpdateBottomAlignedPadding();
            if (stickToBottom)
            {
                _scroller.ReloadData(1f);
            }
            else
            {
                _scroller.ReloadData();
                _scroller.ScrollPosition = Mathf.Clamp(prevScrollPos - removedHeight, 0f, _scroller.ScrollSize);
            }
        }

        private float GetCellTextWidth()
        {
            float scrollerWidth = _scroller != null ? ((RectTransform)_scroller.transform).rect.width : FallbackScrollerWidth;
            if (scrollerWidth <= 0f) scrollerWidth = FallbackScrollerWidth;
            int padH = _scroller != null && _scroller.padding != null
                ? _scroller.padding.left + _scroller.padding.right
                : 20;
            return Mathf.Max(100f, scrollerWidth - padH);
        }

        private float MeasureCellHeight(string formattedText, float width)
        {
            if (_measureText == null) return MinCellHeight;
            Vector2 pref = _measureText.GetPreferredValues(formattedText, width, 0f);
            return Mathf.Max(MinCellHeight, Mathf.Ceil(pref.y));
        }

        // 메시지가 뷰포트 높이보다 적을 때는 상단 padding을 채워 아래에서 위로 쌓이게 하고,
        // 뷰포트를 넘치면 원래 상단 padding으로 돌려 일반 스크롤로 전환한다.
        private void UpdateBottomAlignedPadding()
        {
            if (_scroller == null || _scroller.padding == null) return;

            float viewportHeight = _scroller.ScrollRectSize;
            if (viewportHeight <= 0f)
                viewportHeight = ((RectTransform)_scroller.transform).rect.height;
            if (viewportHeight <= 0f) return;

            float totalContent = 0f;
            for (int i = 0; i < _messages.Count; i++)
            {
                totalContent += _messages[i].Height;
                if (i > 0) totalContent += _scroller.spacing;
            }

            int extraTop = Mathf.Max(0, Mathf.FloorToInt(viewportHeight - (totalContent + _basePaddingTop + _scroller.padding.bottom)));
            int targetTop = _basePaddingTop + extraTop;
            if (_scroller.padding.top != targetTop)
            {
                _scroller.padding.top = targetTop;
                if (_scroller.Container != null)
                    LayoutRebuilder.MarkLayoutForRebuild(_scroller.Container);
            }
        }

        private void EnsureHeightsMatchWidth()
        {
            float width = GetCellTextWidth();
            if (Mathf.Approximately(_measuredWidth, width)) return;
            _measuredWidth = width;
            for (int i = 0; i < _messages.Count; i++)
            {
                var entry = _messages[i];
                entry.Height = MeasureCellHeight(entry.FormattedText, width);
                _messages[i] = entry;
            }
        }

        public int GetNumberOfCells(EnhancedScroller scroller) => _messages.Count;

        public float GetCellViewSize(EnhancedScroller scroller, int dataIndex) => _messages[dataIndex].Height;

        public EnhancedScrollerCellView GetCellView(EnhancedScroller scroller, int dataIndex, int cellIndex)
        {
            var cellView = (ChatMessageCellView)scroller.GetCellView(_cellViewPrefab);
            var entry = _messages[dataIndex];
            cellView.SetData(entry.FormattedText, entry.Height);
            return cellView;
        }

        // 채팅 입력칸에 커서를 놓는다 (Enter 단축키, 2026-12-26). 입력칸을 고르면 대화창도 열린다
        public void FocusInput()
        {
            if (_messageInput == null || !_messageInput.interactable) return;
            _messageInput.Select();
            _messageInput.ActivateInputField();
        }

        // 대화창을 연다 (입력칸을 고르면). ESC 줄에 올린다
        private void OpenChat()
        {
            _scrollView.SetActive(true);
            EscapeStack.Push(CloseChat);
            if (_dirty && _scroller != null)
            {
                _dirty = false;
                EnsureHeightsMatchWidth();
                UpdateBottomAlignedPadding();
                _scroller.ReloadData(1f);
            }
        }

        // ESC: 입력을 끝내고 대화창을 닫는다 (캐릭터가 다시 움직일 수 있게, 2026-12-19)
        private void CloseChat()
        {
            EscapeStack.Remove(CloseChat);
            if (_scrollView == null || _messageInput == null) return;
            _messageInput.DeactivateInputField();
            if (EventSystem.current != null && !EventSystem.current.alreadySelecting)
            {
                var selected = EventSystem.current.currentSelectedGameObject;
                if (selected == _messageInput.gameObject || (_exitButton != null && selected == _exitButton.gameObject))
                    EventSystem.current.SetSelectedGameObject(null);
            }
            _scrollView.SetActive(false);
        }

        // 닫기 버튼: 대화창을 열고 닫는다
        public void CloseChatScrollView()
        {
            if (_scrollView.activeSelf) CloseChat();
            else OpenChat();
        }

    }
}