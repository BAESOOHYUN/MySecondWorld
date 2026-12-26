using TMPro;
using UnityEngine;
using UnityEngine.UI;
using EnhancedUI.EnhancedScroller;

namespace MySecondWorld.UI
{
    // ChatUI의 EnhancedScroller에서 재활용되는 채팅 메시지 1줄 셀.
    public class ChatMessageCellView : EnhancedScrollerCellView
    {
        [SerializeField] private TMP_Text _messageText;
        [SerializeField] private LayoutElement _layoutElement;

        public TMP_Text MessageText => _messageText;

        public void SetData(string formattedText, float cellHeight)
        {
            if (_messageText != null)
                _messageText.text = formattedText;

            // TMP_Text 자체의 ILayoutElement(priority 0)가 EnhancedScroller가 지정한 minHeight와 어긋나지 않도록
            // LayoutElement(priority 1)의 preferredHeight를 셀 높이와 동일하게 맞춘다.
            if (_layoutElement != null)
                _layoutElement.preferredHeight = cellHeight;
        }
    }
}
