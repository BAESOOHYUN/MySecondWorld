using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace MySecondWorld.UI
{
    // 화면 상단 알림 배너. 메시지를 쌓아 두고 하나씩 보여 준 뒤 스스로 꺼진다.
    // GraphicRaycaster가 없는 캔버스라 터치·클릭을 가로채지 않는다
    public class ToastBannerUI : MonoBehaviour
    {
        #region 필드
        [SerializeField] private CanvasGroup _group;
        [SerializeField] private TMP_Text _message;

        [Header("시간(초)")]
        [SerializeField] private float _fadeInTime = 0.2f;
        [SerializeField] private float _holdTime = 2.2f;
        [SerializeField] private float _fadeOutTime = 0.35f;

        private readonly Queue<string> _queue = new();
        private bool _isPlaying;
        #endregion

        #region 공개 메서드
        public void Show(string message)
        {
            if (string.IsNullOrEmpty(message)) return;

            _queue.Enqueue(message);
            gameObject.SetActive(true);
            if (!_isPlaying) StartCoroutine(Play());
        }
        #endregion

        #region 내부
        // 로비로 돌아가면 UIManager가 끄므로, 남은 메시지도 함께 버린다
        private void OnDisable()
        {
            _queue.Clear();
            _isPlaying = false;
        }

        private IEnumerator Play()
        {
            _isPlaying = true;
            while (_queue.Count > 0)
            {
                _message.text = _queue.Dequeue();
                yield return Fade(0f, 1f, _fadeInTime);
                yield return new WaitForSecondsRealtime(_holdTime);
                yield return Fade(1f, 0f, _fadeOutTime);
            }
            _isPlaying = false;
            gameObject.SetActive(false);
        }

        private IEnumerator Fade(float from, float to, float duration)
        {
            for (float t = 0f; t < duration; t += Time.unscaledDeltaTime)
            {
                _group.alpha = Mathf.Lerp(from, to, t / duration);
                yield return null;
            }
            _group.alpha = to;
        }
        #endregion
    }
}
