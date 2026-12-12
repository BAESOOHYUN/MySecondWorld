using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace MySecondWorld.Combat.EditorTools
{
    // 부품 보관함 VFX 탭 맨 위의 작은 미리보기 (2026-12-11 F7: "VFX 창고의 이펙트를 미리볼 수 없다").
    // 카드를 클릭하면 그 이펙트를 바닥 위에 띄워 계속 반복 재생한다. 끌어서 클립 칸에 넣는 것은 그대로.
    internal class VfxPalettePreview : VisualElement
    {
        private const float ViewHeight = 170f;

        private readonly PreviewRenderUtility _pru;
        private readonly IMGUIContainer _view;
        private readonly Label _title;
        private readonly GameObject _floor;
        private GameObject _instance;
        private float _loop = 2f;
        private float _t;
        private double _lastTime;
        private bool _ticking;
        private float _yaw = 30f, _pitch = 25f, _distance = 7f;

        // 빈 미리보기 화면을 만든다
        public VfxPalettePreview()
        {
            style.marginTop = 6;
            style.marginBottom = 4;
            _title = new Label("이펙트 카드를 클릭하면 여기서 미리 봅니다") { style = { fontSize = 11, opacity = 0.7f } };
            Add(_title);

            _pru = new PreviewRenderUtility();
            var cam = _pru.camera;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.12f, 0.13f, 0.16f);
            cam.fieldOfView = 35f;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 100f;
            _pru.lights[0].intensity = 1.2f;
            _pru.lights[0].transform.rotation = Quaternion.Euler(50f, -30f, 0f);
            PlaceCamera();

            _floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
            Object.DestroyImmediate(_floor.GetComponent<Collider>());
            _pru.AddSingleGO(_floor);

            _view = new IMGUIContainer(DrawView) { style = { height = ViewHeight, marginTop = 2 } };
            Add(_view);
            RegisterCallback<DetachFromPanelEvent>(_ => Cleanup());
        }

        // prefab을 띄워 반복 재생을 시작한다
        public void Show(GameObject prefab)
        {
            if (_instance != null) Object.DestroyImmediate(_instance);
            _instance = Object.Instantiate(prefab);
            _pru.AddSingleGO(_instance);
            SkillPreviewView.FixSeeds(_instance);
            _loop = LoopLength(_instance);
            _t = 0f;
            _title.text = $"{prefab.name}  ({_loop:0.0}초 반복 · 끌면 회전, 휠로 확대)";
            if (_ticking) return;
            _ticking = true;
            _lastTime = EditorApplication.timeSinceStartup;
            EditorApplication.update += Tick;
        }

        // 반복 길이: 파티클 재생 시간 + 수명 중 가장 긴 것 (1~4초)
        private static float LoopLength(GameObject instance)
        {
            float longest = 0f;
            foreach (var ps in instance.GetComponentsInChildren<ParticleSystem>())
                longest = Mathf.Max(longest, ps.main.duration + ps.main.startLifetime.constantMax);
            if (instance.GetComponentInChildren<GroundCrackEffect>() != null) longest = Mathf.Max(longest, 1.5f);
            return Mathf.Clamp(longest, 1f, 4f);
        }

        // 매 에디터 틱: 시간을 흘려 그 시각의 이펙트를 그린다 (끝나면 처음부터)
        private void Tick()
        {
            if (_instance == null) return;
            double now = EditorApplication.timeSinceStartup;
            _t = (_t + (float)(now - _lastTime)) % _loop;
            _lastTime = now;
            foreach (var ps in _instance.GetComponentsInChildren<ParticleSystem>())
                ps.Simulate(_t, false, true, true);
            foreach (var crack in _instance.GetComponentsInChildren<GroundCrackEffect>())
                crack.PreviewAt(_t);
            _view.MarkDirtyRepaint();
        }

        // 카메라를 원점 위를 보게 둔다
        private void PlaceCamera()
        {
            var target = new Vector3(0f, 0.8f, 0f);
            var cam = _pru.camera;
            cam.transform.position = target + Quaternion.Euler(_pitch, _yaw, 0f) * new Vector3(0f, 0f, -_distance);
            cam.transform.LookAt(target);
        }

        // 화면을 그리고 마우스로 회전·확대한다
        private void DrawView()
        {
            var e = Event.current;
            var rect = _view.contentRect;
            if (new Rect(0, 0, rect.width, rect.height).Contains(e.mousePosition))
            {
                if (e.type == EventType.MouseDrag)
                {
                    _yaw += e.delta.x * 0.5f;
                    _pitch = Mathf.Clamp(_pitch + e.delta.y * 0.5f, 3f, 85f);
                    PlaceCamera();
                    e.Use();
                }
                else if (e.type == EventType.ScrollWheel)
                {
                    _distance = Mathf.Clamp(_distance + e.delta.y * 0.4f, 1.5f, 30f);
                    PlaceCamera();
                    e.Use();
                }
            }
            if (e.type != EventType.Repaint || rect.width < 4f || rect.height < 4f) return;
            _pru.BeginPreview(new Rect(0, 0, rect.width, rect.height), GUIStyle.none);
            _pru.camera.Render();
            GUI.DrawTexture(new Rect(0, 0, rect.width, rect.height), _pru.EndPreview(), ScaleMode.StretchToFill, false);
        }

        // 탭을 떠나면 장면을 지운다
        private void Cleanup()
        {
            if (_ticking) EditorApplication.update -= Tick;
            _ticking = false;
            if (_instance != null) Object.DestroyImmediate(_instance);
            if (_floor != null) Object.DestroyImmediate(_floor);
            _pru.Cleanup();
        }
    }
}
