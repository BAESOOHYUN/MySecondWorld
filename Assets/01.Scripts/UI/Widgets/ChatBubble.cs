using UnityEngine;
using UnityEngine.UI;
using TMPro;
using EnhancedUI.EnhancedScroller;

namespace MySecondWorld.UI
{
    public class ChatBubble : EnhancedScrollerCellView
    {
        [SerializeField] private TextMeshProUGUI _text;
        [SerializeField] private LayoutElement _layoutElement;

        public TextMeshProUGUI Text => _text;

        public void SetData(string text, float cellHeight)
        {
            if (_text != null)
                _text.text = text;

            // 내부 VerticalLayoutGroup(ILayoutElement priority 0)보다 높은 priority 1로 셀 높이를 고정한다.
            if (_layoutElement != null)
                _layoutElement.preferredHeight = cellHeight;
        }

        public void SetText(string text)
        {
            if (_text != null)
                _text.text = text;
        }

        public void AppendText(string text)
        {
            if (_text != null)
                _text.text += text;
        }
    }
}