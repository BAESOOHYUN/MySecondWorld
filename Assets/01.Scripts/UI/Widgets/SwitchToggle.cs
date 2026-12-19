using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

[RequireComponent(typeof(Toggle))]
public class SwitchToggle : MonoBehaviour
{
    // 좌우로 미는 토글
    // 값이 바뀐 뒤 손잡이가 미끄러지는 동안만 프레임마다 움직인다 — 평소엔 아무것도 안 돈다 (2026-12-19, 예전엔 Update 상시)
    [SerializeField] private RectTransform _handle;
    [SerializeField] private Image _background;
    [SerializeField] private Color _onColor = new Color(0.3f, 0.8f, 0.4f);
    [SerializeField] private Color _offColor = new Color(0.6f, 0.6f, 0.6f);
    [SerializeField] private float _speed = 10f;

    private Toggle _toggle;
    private float _t;   // 0 = 꺼짐(왼쪽), 1 = 켜짐(오른쪽)
    private bool _sliding; // 미끄러지는 반복이 돌고 있는가 (두 번 시작하지 않게)

    // 토글을 찾고, 값이 바뀌면 미끄러지기를 시작하게 한다
    private void Awake()
    {
        _toggle = GetComponent<Toggle>();
        _toggle.onValueChanged.AddListener(_ => SlideAsync().Forget());
    }

    // 켜질 때 현재 상태로 바로 맞춘다 (밀리는 연출 없이)
    private void OnEnable()
    {
        _t = TargetT;
        Apply();
    }

    // 지금 값에 맞는 손잡이 위치 (0.1 = 왼쪽, 0.9 = 오른쪽)
    private float TargetT => _toggle.isOn ? 0.9f : 0.1f;

    // 손잡이가 목표 위치에 닿을 때까지만 프레임마다 움직인다
    private async UniTaskVoid SlideAsync()
    {
        if (_sliding) return;
        _sliding = true;
        var ct = destroyCancellationToken;
        while (isActiveAndEnabled && !Mathf.Approximately(_t, TargetT))
        {
            _t = Mathf.MoveTowards(_t, TargetT, _speed * Time.unscaledDeltaTime);
            Apply();
            if (await UniTask.NextFrame(ct).SuppressCancellationThrow()) break;
        }
        _sliding = false;
    }

    // 손잡이 위치와 배경색을 _t에 맞춘다
    private void Apply()
    {
        float range = _background.rectTransform.rect.width - _handle.rect.width;
        _handle.anchoredPosition = new Vector2(range * _t, 0f);
        _background.color = Color.Lerp(_offColor, _onColor, _t);
    }
}
