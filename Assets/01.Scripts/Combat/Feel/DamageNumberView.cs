using TMPro;
using UnityEngine;

namespace MySecondWorld.Combat.Feel
{
    // 떠오르는 피해 숫자 하나 (2026-12-12 6단계). 월드에 놓인 글자가 카메라를 바라보며 위로 떠올라 사라진다.
    // 내가 준 피해는 흰색(치명타 노랑·허약 무지개 자리 있음), 내가 받은 피해는 빨강. 세게 맞은 타격은 더 크게.
    public class DamageNumberView : MonoBehaviour
    {
        private const float Lifetime = 1.1f;
        private const float RiseSpeed = 1.2f;   // m/s
        private const float MinScale = 0.4f;     // 가까이서 볼 때의 크기
        private const float ScalePerMeter = 0.12f; // 카메라가 멀어질수록 이만큼씩 키워 화면에서 읽을 크기를 지킨다
        private const float MaxScale = 2f;

        private TextMeshPro _text;
        private float _born;
        private DamageNumberStyle _style;
        private bool _taken;
        private Color _baseColor;

        // 숫자 하나를 만들어 띄운다. strong = 세게 맞은 타격(크게)
        public static void Spawn(Vector3 point, float damage, DamageNumberStyle style, bool taken, bool strong)
        {
            var go = new GameObject("DamageNumber");
            go.transform.position = point + new Vector3(Random.Range(-0.3f, 0.3f), 0.7f, Random.Range(-0.3f, 0.3f)); // 몸통이 아니라 머리 위쪽에서 뜬다
            var view = go.AddComponent<DamageNumberView>();
            view.Setup(Mathf.RoundToInt(damage).ToString(), style, taken, strong);
        }

        // 글자·색·크기를 정한다
        private void Setup(string text, DamageNumberStyle style, bool taken, bool strong)
        {
            _style = style;
            _taken = taken;
            _born = Time.unscaledTime;
            _text = gameObject.AddComponent<TextMeshPro>();
            _text.text = text;
            _text.alignment = TextAlignmentOptions.Center;
            _text.fontSize = strong ? 6f : 4.2f;
            _text.fontStyle = FontStyles.Bold;
            _text.enableWordWrapping = false;
            _text.outlineWidth = 0.25f;
            _text.outlineColor = new Color32(0, 0, 0, 255);
            _text.fontMaterial.SetInt("unity_GUIZTestMode", (int)UnityEngine.Rendering.CompareFunction.Always); // 몸에 가려지지 않고 항상 위에 그린다
            _text.renderer.sortingOrder = 100;
            _baseColor = taken ? new Color(1f, 0.25f, 0.2f) : style == DamageNumberStyle.Crit ? new Color(1f, 0.9f, 0.15f) : Color.white;
            _text.color = _baseColor;
        }

        // 카메라를 바라보고, 위로 뜨고, 끝에서 사라진다 (허약은 색이 돌아가며 변한다)
        private void Update()
        {
            float age = Time.unscaledTime - _born;
            if (age >= Lifetime) { Destroy(gameObject); return; }

            var cam = Camera.main;
            if (cam != null) transform.rotation = cam.transform.rotation;
            transform.position += Vector3.up * (RiseSpeed * (1f - age / Lifetime) * Time.unscaledDeltaTime);

            var color = (_style == DamageNumberStyle.Weak && !_taken) ? Color.HSVToRGB(Mathf.Repeat(age * 2f, 1f), 0.8f, 1f) : _baseColor;
            float fade = age < Lifetime * 0.6f ? 1f : 1f - (age - Lifetime * 0.6f) / (Lifetime * 0.4f);
            float pop = age < 0.08f ? Mathf.Lerp(1.5f, 1f, age / 0.08f) : 1f; // 뜰 때 살짝 커졌다 줄어든다
            color.a = fade;
            _text.color = color;
            float distance = cam != null ? Vector3.Distance(cam.transform.position, transform.position) : 0f;
            transform.localScale = Vector3.one * (Mathf.Clamp(distance * ScalePerMeter, MinScale, MaxScale) * pop);
        }
    }
}
