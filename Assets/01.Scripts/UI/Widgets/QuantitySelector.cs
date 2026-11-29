using System;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace MySecondWorld.UI
{
    // [-10] [-1] N개 [+1] [+10] : 1부터 max까지 고른다
    public class QuantitySelector : MonoBehaviour
    {
        [SerializeField] private Button _minus10Button;
        [SerializeField] private Button _minus1Button;
        [SerializeField] private Button _plus1Button;
        [SerializeField] private Button _plus10Button;
        [SerializeField] private TMP_Text _quantityText;

        private int _max = 1;
        private Action<int> _onChanged;

        public int Value { get; private set; } = 1;

        private void Awake()
        {
            _minus10Button.onClick.AddListener(() => SetValue(Value - 10));
            _minus1Button.onClick.AddListener(() => SetValue(Value - 1));
            _plus1Button.onClick.AddListener(() => SetValue(Value + 1));
            _plus10Button.onClick.AddListener(() => SetValue(Value + 10));
        }

        public void Show(int max, Action<int> onChanged)
        {
            gameObject.SetActive(true);
            _max = Mathf.Max(1, max);
            _onChanged = onChanged;
            SetValue(1); // 열 때마다 1개부터
        }

        public void Hide()
        {
            _onChanged = null;
            gameObject.SetActive(false);
        }

        private void SetValue(int value)
        {
            Value = Mathf.Clamp(value, 1, _max);
            _quantityText.SetText("{0}개", Value);
            _minus10Button.interactable = _minus1Button.interactable = Value > 1;
            _plus10Button.interactable = _plus1Button.interactable = Value < _max;
            _onChanged?.Invoke(Value);
        }
    }
}