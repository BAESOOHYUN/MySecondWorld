using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;
using WeaponSet = MySecondWorld.Combat.Sandbox.SandboxCombatInput.WeaponSet;

namespace MySecondWorld.Combat.EditorTools
{
    // 스킬 미리보기 (2026-12-11 F8 재작성): 조합한 타임라인이 실제로 어떤 행동이 되는지 시간 순서대로 보여 준다. 서버·데미지는 돌리지 않는다.
    //  - 동작: 시전자·적은 실제 캐릭터 모델. 애니 클립의 트리거로 애니메이터 상태를 찾아 그 시각의 자세를 그린다. 이동 클립은 실제로 앞뒤로 움직인다
    //  - 타격: 판정 범위를 잠깐 빨간 원으로 그리고, 적이 그 안이면 적이 맞는 애니를 한다
    //  - 소환체: 앞으로 쏘기 = 적에게 날아가 맞은 순간 '타격 시 타임라인'의 연출·타격까지 / 하늘에서 떨어뜨리기 = 적 주변 원 안에 떨어진다
    //  - 연출: VFX(크기·색 포함)·SFX·예고 장판(테두리 + 차오름)
    //  - 구간: 슈퍼아머·무적·캔슬 가능·후딜을 아래 글자로
    // 시전자는 원점에서 +Z를 보고, 적(= 조준 지점·폭심지)은 앞쪽 '적 거리' m에 서서 시전자를 본다.
    internal class SkillPreviewView : VisualElement
    {
        private const string CharacterPrefabPath = "Assets/03.Prefab/Sandbox/SB_Player.prefab"; // 이 프리팹 안의 애니메이터 모델을 빌려 쓴다
        private const string HitTrigger = "HitTrigger";
        private const float DefaultEnemyDistance = 3f;
        private const float HitRingShowTime = 0.3f;
        private const float ViewHeight = 260f;
        private const int RingPool = 8;

        private readonly SkillDefinition _skill;
        private readonly PreviewRenderUtility _pru;
        private readonly List<Object> _scenery = new();
        private readonly List<Material> _materials = new();
        private readonly Dictionary<string, GameObject> _spawned = new(); // 이번 시각에 살아 있는 VFX·소환체 (열쇠 = 어느 클립의 몇 번째)
        private readonly HashSet<string> _aliveNow = new();
        private readonly List<LineRenderer> _rings = new();
        private readonly Dictionary<(Animator, string), (int layer, int hash, float offset)> _stateCache = new();

        private readonly IMGUIContainer _view;
        private readonly Slider _slider;
        private readonly Label _timeLabel;
        private readonly Label _events;
        private readonly Label _status;
        private readonly Button _playButton;

        private float _enemyDistance = DefaultEnemyDistance;
        private GameObject _caster, _enemy, _disc, _sceneRoot;
        private Animator _casterAnimator, _enemyAnimator;
        private LineRenderer _telegraphEdge;
        private LineRenderer _casterMark, _enemyMark; // 발밑 원: 시전자 파랑·적 빨강 (같은 모델이라 구분용)
        private MeshRenderer _telegraphFill;
        private MeshFilter _telegraphFillMesh;

        private float _end;
        private float _t;
        private bool _playing;
        private double _lastTime;

        private readonly List<WeaponSet> _weapons = new(); // SB_Player의 무기 목록 (게임과 같은 것)
        private int _weapon;

        // 클립을 고를 때마다 창이 미리보기를 새로 만들어서, 보던 시각·각도·적 거리·무기는 여기에 남겨 둔다
        private static SkillDefinition s_skill;
        private static float s_time, s_yaw = 35f, s_pitch = 28f, s_distance = 11f, s_enemy = DefaultEnemyDistance;
        private static int s_weapon;

        // 이번 시각을 만들며 모은 일들 (타격 = 판정 원, 연출 = VFX)
        private readonly struct HitEvent
        {
            public readonly float Time; public readonly Vector3 Center; public readonly float Radius; // 직선이면 길이
            public readonly bool Sequence; // 줄 따라·퍼지는 고리·이미 맞은 대상 제외: 한 번만 맞는다 (게임의 SkillContext.SequenceHits와 같게)
            public readonly JudgeShape Shape; public readonly Vector3 Direction; public readonly float Angle, Width;
            public readonly bool Friendly;  // 아군·나에게 거는 판정 (초록으로 그리고 적은 안 맞는다)
            public readonly bool Harmless;  // 적에게 걸지만 피해·경직이 없음 (디버프만) — 적이 움찔하지 않는다

            public HitEvent(float time, Vector3 center, float radius, bool sequence,
                JudgeShape shape = JudgeShape.Circle, Vector3 direction = default, float angle = 0f, float width = 0f,
                bool friendly = false, bool harmless = false)
            {
                Time = time; Center = center; Radius = radius; Sequence = sequence;
                Shape = shape; Direction = direction; Angle = angle; Width = width; Friendly = friendly; Harmless = harmless;
            }
        }
        private readonly struct VfxEvent
        {
            public readonly string Key; public readonly VfxClip Clip; public readonly float Start; public readonly Vector3 Position;
            public VfxEvent(string key, VfxClip clip, float start, Vector3 position) { Key = key; Clip = clip; Start = start; Position = position; }
        }

        // 화면을 만들고 장면을 짓는다
        public SkillPreviewView(SkillDefinition skill)
        {
            _skill = skill;
            LoadWeapons();
            bool same = s_skill == skill;
            s_skill = skill;
            _weapon = same ? Mathf.Clamp(s_weapon, 0, Mathf.Max(0, _weapons.Count - 1)) : WeaponFor(skill);
            _enemyDistance = s_enemy;
            _yaw = s_yaw;
            _pitch = s_pitch;
            _distance = s_distance;

            style.marginTop = 12;
            style.paddingLeft = 8;
            style.paddingRight = 8;
            style.paddingTop = 6;
            style.paddingBottom = 8;
            style.backgroundColor = SkillEditorWindow.PanelColor;

            Add(new Label("미리보기") { style = { unityFontStyleAndWeight = FontStyle.Bold, fontSize = 13 } });
            var hint = new Label("타임라인을 캐릭터로 재생해 봅니다. 실제 피해는 없습니다. 파란 원 = 나, 빨간 원 = 적, 노란 점 = 조준한 곳. 이 스킬을 쓰는 무기가 자동으로 골라집니다. " +
                                 "때리는 순간에는 범위가 빨간 선으로 보이고, 그 안에 적이 있으면 맞는 동작을 합니다. '적 거리'로 적을 옮겨 보세요. 화면을 끌면 돌아가고, 휠로 확대합니다.");
            hint.style.fontSize = 11;
            hint.style.opacity = 0.6f;
            hint.style.whiteSpace = WhiteSpace.Normal;
            Add(hint);

            if (_weapons.Count > 0)
            {
                var names = _weapons.Select((w, i) => string.IsNullOrEmpty(w.Name) ? $"무기 {i + 1}" : w.Name).ToList();
                var picker = new PopupField<string>("무기", names, _weapon);
                picker.RegisterValueChangedCallback(_ => ChangeWeapon(picker.index));
                Add(picker);
            }

            _pru = new PreviewRenderUtility();
            BuildScene();
            _end = Mathf.Max(0.5f, ComputeEnd());

            _view = new IMGUIContainer(DrawView);
            _view.style.height = ViewHeight;
            _view.style.marginTop = 6;
            Add(_view);

            var controls = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginTop = 4 } };
            _playButton = new Button(TogglePlay) { text = "▶ 재생" };
            controls.Add(_playButton);
            _slider = new Slider(0f, _end) { value = 0f };
            _slider.style.flexGrow = 1;
            _slider.style.marginLeft = 8;
            _slider.RegisterValueChangedCallback(e => Scrub(e.newValue));
            controls.Add(_slider);
            _timeLabel = new Label();
            _timeLabel.style.width = 90;
            _timeLabel.style.unityTextAlign = TextAnchor.MiddleRight;
            controls.Add(_timeLabel);
            Add(controls);

            var enemyRow = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center, marginTop = 4 } };
            enemyRow.Add(new Label("적 거리 (m)") { style = { width = 90 } });
            var enemySlider = new Slider(0.8f, 14f) { value = _enemyDistance, showInputField = true };
            enemySlider.style.flexGrow = 1;
            enemySlider.RegisterValueChangedCallback(e => MoveEnemy(e.newValue));
            enemyRow.Add(enemySlider);
            Add(enemyRow);

            _status = new Label { style = { marginTop = 4, unityFontStyleAndWeight = FontStyle.Bold, whiteSpace = WhiteSpace.Normal } };
            Add(_status);
            _events = new Label { style = { fontSize = 11, whiteSpace = WhiteSpace.Normal, marginTop = 2 } };
            Add(_events);

            if (same) _t = Mathf.Min(s_time, _end);
            Apply();
            RegisterCallback<DetachFromPanelEvent>(_ => Cleanup());
        }

        // 스킬 값이 바뀌면 창이 부른다: 만들어 둔 이펙트를 버리고 지금 값으로 다시 그린다
        public void Refresh()
        {
            ClearSpawned();
            _end = Mathf.Max(0.5f, ComputeEnd());
            _slider.highValue = _end;
            _t = Mathf.Min(_t, _end);
            PlaceCamera();
            Apply();
        }

        // ── 무기 ───────────────────────────────────────────────

        private void LoadWeapons()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(CharacterPrefabPath);
            if (prefab != null && prefab.TryGetComponent(out MySecondWorld.Combat.Sandbox.SandboxCombatInput input))
                _weapons.AddRange(input.Weapons);
        }

        // 이 스킬을 (콤보·모으기 포함) 행동 목록에 담고 있는 첫 무기. 없으면 첫 무기
        private int WeaponFor(SkillDefinition skill)
        {
            var path = AssetDatabase.GetAssetPath(skill);
            int found = _weapons.FindIndex(w => w.Profile != null &&
                AssetDatabase.GetDependencies(AssetDatabase.GetAssetPath(w.Profile), true).Contains(path));
            return Mathf.Max(0, found);
        }

        // 무기를 바꾸면 시전자를 다시 세운다
        private void ChangeWeapon(int weapon)
        {
            _weapon = weapon;
            _scenery.Remove(_caster);
            Object.DestroyImmediate(_caster);
            _stateCache.Clear();
            _caster = SpawnCharacter(out _casterAnimator, CasterColor, _weapon);
            Apply();
        }

        // 복사한 모델에 무기의 애니메이터를 넣고, 무기 모델 중 그것만 보이게 한다 (게임의 SandboxCombatInput과 같게)
        private void Equip(Animator source, GameObject model, Animator animator, int weapon)
        {
            if (weapon >= _weapons.Count) return;
            var set = _weapons[weapon];
            if (set.Animator != null) animator.runtimeAnimatorController = set.Animator;
            foreach (var other in _weapons)
            {
                if (other.Model == null) continue;
                var part = model.transform.Find(AnimationUtility.CalculateTransformPath(other.Model.transform, source.transform));
                if (part != null) part.gameObject.SetActive(false);
            }
            if (set.Model == null) return;
            var held = model.transform.Find(AnimationUtility.CalculateTransformPath(set.Model.transform, source.transform));
            if (held != null) held.gameObject.SetActive(true);
        }

        // ── 장면 ───────────────────────────────────────────────

        // 끝 시각: 타임라인 클립 + 소환체가 날아가 맞은 뒤의 타격 시 타임라인까지
        private float ComputeEnd()
        {
            float end = 0f;
            foreach (var (clip, start) in AllClips(_skill.Timeline))
                end = Mathf.Max(end, start + clip.Duration);
            foreach (var v in CollectVfx()) end = Mathf.Max(end, v.Start + v.Clip.Duration);
            foreach (var h in CollectHits()) end = Mathf.Max(end, h.Time + HitRingShowTime);
            return end + 0.3f; // 끝난 뒤 자세가 돌아오는 것까지 조금 더
        }

        // 바닥·캐릭터 둘·폭심지 원판·판정 원·예고 장판을 미리 만든다
        private void BuildScene()
        {
            var cam = _pru.camera;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.16f, 0.17f, 0.2f);
            cam.fieldOfView = 35f;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 200f;
            // 일렁임·부드러운 입자 셰이더는 깊이·화면 텍스처가 없으면 안 보인다
            if (!cam.TryGetComponent(out UniversalAdditionalCameraData data)) data = cam.gameObject.AddComponent<UniversalAdditionalCameraData>();
            data.requiresDepthTexture = true;
            data.requiresColorTexture = true;
            PlaceCamera();
            _pru.lights[0].intensity = 1.2f;
            _pru.lights[0].transform.rotation = Quaternion.Euler(50f, -30f, 0f);

            AddScenery(GameObject.CreatePrimitive(PrimitiveType.Plane), Vector3.zero, new Vector3(3f, 1f, 3f));
            _sceneRoot = AddScenery(new GameObject("[PreviewRoot]"), Vector3.zero, Vector3.one);

            _caster = SpawnCharacter(out _casterAnimator, CasterColor, _weapon);
            _enemy = SpawnCharacter(out _enemyAnimator, new Color(1f, 0.45f, 0.4f), 0);

            _disc = AddScenery(GameObject.CreatePrimitive(PrimitiveType.Cylinder), Vector3.zero, new Vector3(0.6f, 0.005f, 0.6f));
            Tint(_disc, new Color(1f, 0.85f, 0.2f));

            for (int i = 0; i < RingPool; i++)
                _rings.Add(GroundShapeLines.Create(_sceneRoot.transform, "HitRing", null));

            _casterMark = GroundShapeLines.Create(_sceneRoot.transform, "CasterMark", null);
            _enemyMark = GroundShapeLines.Create(_sceneRoot.transform, "EnemyMark", null);
            _telegraphEdge = GroundShapeLines.Create(_sceneRoot.transform, "TelegraphEdge", null);
            _telegraphFill = GroundShapeLines.CreateFill(_sceneRoot.transform, "TelegraphFill", null, GroundShapeLines.UnitDisc);
            _telegraphFillMesh = _telegraphFill.GetComponent<MeshFilter>();
            _telegraphFill.enabled = false;

            PlaceEnemy();
        }

        // 캐릭터 모델 하나를 장면에 세운다. 모델을 못 찾으면 색 캡슐로 대신한다
        private GameObject SpawnCharacter(out Animator animator, Color fallbackColor, int weapon)
        {
            animator = null;
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(CharacterPrefabPath);
            var source = prefab != null ? prefab.GetComponentInChildren<Animator>(true) : null;
            if (source == null)
            {
                var capsule = AddScenery(GameObject.CreatePrimitive(PrimitiveType.Capsule), Vector3.up, new Vector3(0.7f, 1f, 0.7f));
                Tint(capsule, fallbackColor);
                return capsule;
            }

            var model = Object.Instantiate(source.gameObject);
            AddScenery(model, Vector3.zero, source.transform.lossyScale);
            animator = model.GetComponent<Animator>();
            Equip(source, model, animator, weapon);
            animator.applyRootMotion = false; // 위치는 이동 클립이 정한다
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.Rebind();
            return model;
        }

        // 적과 폭심지 원판을 시전자 앞 '적 거리'에 둔다 (적은 시전자를 본다)
        private void PlaceEnemy()
        {
            _enemy.transform.SetPositionAndRotation(EnemyPosition, Quaternion.Euler(0f, 180f, 0f));
            _disc.transform.position = EnemyPosition + Vector3.up * 0.01f;
        }

        private Vector3 EnemyPosition => new(0f, 0f, _enemyDistance);
        private static readonly Color CasterColor = new(0.45f, 0.7f, 1f);

        // 기본 머티리얼을 복사해 색만 바꾼다
        private void Tint(GameObject go, Color color)
        {
            if (!go.TryGetComponent(out Renderer renderer) || renderer.sharedMaterial == null) return;
            var material = new Material(renderer.sharedMaterial) { color = color };
            renderer.sharedMaterial = material;
            _materials.Add(material);
        }

        // 카메라는 시전자와 적 사이를 중심으로 회전·확대한다
        private float _yaw, _pitch, _distance;

        // 카메라 중심: 시전자가 움직이는 범위(물러나기 포함)와 적 사이 가운데
        private void PlaceCamera()
        {
            float near = 0f, far = _enemyDistance;
            if (_skill != null)
                foreach (var move in _skill.Timeline.OfType<MoveClip>())
                {
                    float z = CasterPositionAt(move.StartTime + move.Duration).z;
                    near = Mathf.Min(near, z);
                    far = Mathf.Max(far, z);
                }
            var target = new Vector3(0f, 1f, (near + far) * 0.5f);
            var rotation = Quaternion.Euler(_pitch, _yaw, 0f);
            var cam = _pru.camera;
            cam.transform.position = target + rotation * new Vector3(0f, 0f, -_distance);
            cam.transform.LookAt(target);
        }

        // 장면에 오브젝트를 넣는다 (충돌체는 뺀다)
        private GameObject AddScenery(GameObject go, Vector3 position, Vector3 scale)
        {
            go.transform.position = position;
            go.transform.localScale = scale;
            foreach (var collider in go.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(collider);
            _pru.AddSingleGO(go);
            _scenery.Add(go);
            return go;
        }

        // 미리보기 화면을 그리고 마우스로 회전·확대한다
        private void DrawView()
        {
            var e = Event.current;
            var rect = _view.contentRect;
            var local = new Rect(0, 0, rect.width, rect.height);

            if (local.Contains(e.mousePosition))
            {
                if (e.type == EventType.MouseDrag)
                {
                    _yaw += e.delta.x * 0.5f;
                    _pitch = Mathf.Clamp(_pitch + e.delta.y * 0.5f, 3f, 85f);
                    PlaceCamera();
                    e.Use();
                    _view.MarkDirtyRepaint();
                }
                else if (e.type == EventType.ScrollWheel)
                {
                    _distance = Mathf.Clamp(_distance + e.delta.y * 0.4f, 2f, 30f);
                    PlaceCamera();
                    e.Use();
                    _view.MarkDirtyRepaint();
                }
            }

            if (e.type != EventType.Repaint) return;
            if (rect.width < 4f || rect.height < 4f) return;

            _pru.BeginPreview(new Rect(0, 0, rect.width, rect.height), GUIStyle.none);
            _pru.camera.Render();
            var tex = _pru.EndPreview();
            GUI.DrawTexture(new Rect(0, 0, rect.width, rect.height), tex, ScaleMode.StretchToFill, false);
        }

        // ── 재생 ───────────────────────────────────────────────

        // 재생·정지 단추
        private void TogglePlay()
        {
            if (_playing) { Stop(); return; }

            if (_t >= _end) _t = 0f;
            if (_t <= 0f) FireAudio(-1f, 0f);
            _playing = true;
            _playButton.text = "■ 정지";
            _lastTime = EditorApplication.timeSinceStartup;
            EditorApplication.update += Tick;
        }

        // 재생을 멈춘다
        private void Stop()
        {
            _playing = false;
            _playButton.text = "▶ 재생";
            EditorApplication.update -= Tick;
            AssetPaletteView.StopPreview();
        }

        // 재생 중 매 에디터 틱: 시간을 흘리고 그 시각을 그린다
        private void Tick()
        {
            double now = EditorApplication.timeSinceStartup;
            float prev = _t;
            _t += (float)(now - _lastTime);
            _lastTime = now;

            bool finished = _t >= _end;
            if (finished) _t = _end;

            FireAudio(prev, _t);
            Apply();
            if (finished) Stop();
        }

        // 슬라이더를 직접 움직일 때: 소리는 내지 않고 그 시각의 장면만 보여 준다
        private void Scrub(float t)
        {
            if (_playing) Stop();
            AssetPaletteView.StopPreview();
            _t = t;
            Apply();
        }

        // from~to 사이에 시작하는 SFX를 낸다
        private void FireAudio(float from, float to)
        {
            foreach (var (clip, start) in AllClips(_skill.Timeline))
                if (clip is SfxClip sfx && sfx.Sound != null && from < start && start <= to)
                    AssetPaletteView.PlayPreview(sfx.Sound);
        }

        // 현재 시각 _t의 장면을 만든다
        private void Apply()
        {
            _aliveNow.Clear();

            var casterPos = CasterPositionAt(_t);
            _caster.transform.SetPositionAndRotation(casterPos, CasterRotationAt(_t));
            GroundShapeLines.Circle(_casterMark, casterPos + Vector3.up * 0.02f, 0.5f, 0.07f, new Color(0.3f, 0.6f, 1f, 1f));
            GroundShapeLines.Circle(_enemyMark, EnemyPosition + Vector3.up * 0.02f, 0.5f, 0.07f, new Color(1f, 0.3f, 0.25f, 1f));
            PoseCaster();

            var hits = CollectHits();
            PoseEnemy(hits);
            DrawHitRings(hits);
            DrawTelegraph();
            DrawProjectiles();
            DrawVfx();
            DrawOrbit();

            // 이번 시각에 안 살아 있는 것은 지운다
            foreach (var key in _spawned.Keys.Where(k => !_aliveNow.Contains(k)).ToList())
            {
                if (_spawned[key] != null) Object.DestroyImmediate(_spawned[key]);
                _spawned.Remove(key);
            }

            _timeLabel.text = $"{_t:0.00} / {_end:0.00}초";
            _slider.SetValueWithoutNotify(_t);
            _status.text = BuildStatusText();
            _events.text = BuildEventText();
            _view.MarkDirtyRepaint();
        }

        // ── 동작: 이동·애니 ─────────────────────────────────────

        // 시각 t의 시전자 위치: 이동 클립들이 지금까지 옮긴 만큼 (앞 = 적 쪽 +Z)
        private Vector3 CasterPositionAt(float t)
        {
            float z = 0f;
            foreach (var move in _skill.Timeline.OfType<MoveClip>())
            {
                float moved = Mathf.Clamp(t - move.StartTime, 0f, move.Duration);
                z += (move.Backward ? -1f : 1f) * move.SpeedFor(_enemyDistance) * moved;
            }
            return new Vector3(0f, 0f, z);
        }

        // 시각 t의 시전자 방향: 뒤로 물러나며 이동 방향을 보는 구간이면 뒤를 본다
        private Quaternion CasterRotationAt(float t)
        {
            foreach (var move in _skill.Timeline.OfType<MoveClip>())
                if (move.Backward && move.FaceMoveDirection && t >= move.StartTime && t <= move.StartTime + move.Duration)
                    return Quaternion.Euler(0f, 180f, 0f);
            return Quaternion.identity;
        }

        // 지금까지 시작한 마지막 애니 클립의 상태를 그 시각만큼 재생한 자세로
        private void PoseCaster()
        {
            if (_casterAnimator == null) return;
            var last = _skill.Timeline.OfType<AnimClip>()
                .Where(a => a.StartTime <= _t && !string.IsNullOrEmpty(a.Trigger) && FindState(_casterAnimator, a.Trigger, out _))
                .OrderBy(a => a.StartTime).LastOrDefault();
            Pose(_casterAnimator, last?.Trigger, last != null ? _t - last.StartTime : _t);
        }

        // 적: 마지막으로 맞은 순간부터 맞는 애니, 아니면 가만히
        private void PoseEnemy(List<HitEvent> hits)
        {
            if (_enemyAnimator == null) return;
            float lastHit = -1f;
            foreach (var (h, lands, _) in Resolve(hits))
                if (h.Time <= _t && lands && !h.Harmless) lastHit = Mathf.Max(lastHit, h.Time);
            Pose(_enemyAnimator, lastHit >= 0f ? HitTrigger : null, lastHit >= 0f ? _t - lastHit : _t);
        }

        // 애니메이터를 처음 자세로 되돌린 뒤 trigger의 상태를 elapsed초 재생한 모습으로 (trigger가 없으면 기본 상태)
        private void Pose(Animator animator, string trigger, float elapsed)
        {
            animator.Rebind();
            if (trigger != null && FindState(animator, trigger, out var state))
                animator.Play(state.hash, state.layer, state.offset); // 게임처럼 전이가 정한 지점부터
            animator.Update(0f);
            if (elapsed > 0f) animator.Update(elapsed);
        }

        // 층의 상태 전부 (검·마법 같은 묶음 안에 든 것까지)
        internal static IEnumerable<ChildAnimatorState> AllStates(AnimatorStateMachine machine)
            => machine.states.Concat(machine.stateMachines.SelectMany(child => AllStates(child.stateMachine)));

        // trigger로 들어가는 애니메이터 상태(층·이름 해시)를 찾는다 (아무 상태에서·다른 상태에서 들어가는 전이 모두)
        private bool FindState(Animator animator, string trigger, out (int layer, int hash, float offset) state)
        {
            if (_stateCache.TryGetValue((animator, trigger), out state)) return state.hash != 0;
            state = default;
            var controller = animator.runtimeAnimatorController as AnimatorController
                ?? (animator.runtimeAnimatorController as AnimatorOverrideController)?.runtimeAnimatorController as AnimatorController;
            if (controller != null)
            {
                for (int layer = 0; layer < controller.layers.Length && state.hash == 0; layer++)
                {
                    var machine = controller.layers[layer].stateMachine;
                    var transitions = machine.anyStateTransitions.Cast<AnimatorTransitionBase>()
                        .Concat(AllStates(machine).SelectMany(s => s.state.transitions));
                    foreach (var tr in transitions)
                    {
                        if (tr.destinationState == null || !tr.conditions.Any(c => c.parameter == trigger)) continue;
                        state = (layer, tr.destinationState.nameHash, tr is AnimatorStateTransition st ? st.offset : 0f);
                        break;
                    }
                }
            }
            _stateCache[(animator, trigger)] = state;
            return state.hash != 0;
        }

        // ── 타격 ───────────────────────────────────────────────

        // 이 스킬의 모든 타격(판정) 순간: 타임라인의 판정·옛 타격 클립 + 남는 효과 안 + 소환체가 맞은 뒤의 타격 시 타임라인
        private List<HitEvent> CollectHits()
        {
            var list = new List<HitEvent>();
            AddHits(list, _skill.Timeline, 0f, EnemyPosition);
            foreach (var (shot, hitTime, hitPoint) in ProjectileHits())
                AddHits(list, shot.OnHit, hitTime, Flat(hitPoint));
            list.Sort((a, b) => a.Time.CompareTo(b.Time));
            return list;
        }

        // clips의 판정을 offset초 뒤로 밀어 모은다. point: 조준점 또는 맞은 점
        private void AddHits(List<HitEvent> list, IReadOnlyList<SkillClip> clips, float offset, Vector3 point)
        {
            foreach (var clip in clips)
            {
                if (clip is EffectClip hit)
                    list.Add(new HitEvent(offset + hit.StartTime, HitCenter(hit, offset + hit.StartTime, point), RadiusOf(hit), IsSequence(hit)));
                else if (clip is JudgeClip judge)
                    for (int i = 0; i < judge.RepeatCount; i++)
                        list.Add(JudgeHit(judge, offset + judge.StartTime + i * judge.RepeatInterval, point));
                else if (clip is LingerClip linger)
                    AddHits(list, linger.Timeline, offset + linger.StartTime, point);
            }
        }

        // 판정 클립의 그 순간 영역 — 게임과 같은 계산(JudgeTarget.Area)을 쓴다
        private HitEvent JudgeHit(JudgeClip judge, float time, Vector3 point)
        {
            var target = judge.Target;
            var caster = CasterPositionAt(time);
            if (target.Side == JudgeSide.Self)
                return new HitEvent(time, caster, 0.7f, false, friendly: true);

            target.Area(caster, CasterRotationAt(time) * Vector3.forward, point, _skill,
                out var center, out var direction, out var radius, out var angle, out var width);
            bool harmless = !judge.Effects.Any(e => e is JudgeDamage or JudgeStagger);
            return new HitEvent(time, center, radius, target.ExcludeAlreadyHit, target.Shape, direction, angle, width,
                target.Side == JudgeSide.Ally, harmless);
        }

        private static bool IsSequence(EffectClip hit) => hit.Basis is HitBasis.AlongAim or HitBasis.AroundCaster;

        // 판정마다 적이 실제로 맞는가: 원 안이어도 줄 따라·고리 판정은 이미 한 번 맞았으면 안 맞는다
        private List<(HitEvent hit, bool lands, bool already)> Resolve(List<HitEvent> hits)
        {
            var result = new List<(HitEvent, bool, bool)>();
            bool sequenceHit = false;
            foreach (var h in hits)
            {
                bool inside = EnemyInside(h);
                bool already = inside && h.Sequence && sequenceHit;
                if (inside && h.Sequence) sequenceHit = true;
                result.Add((h, inside && !already, already));
            }
            return result;
        }

        // 판정 기준별 그 순간의 판정 원 중심 (epicenter = 조준 지점 또는 화살이 맞은 지점)
        private Vector3 HitCenter(EffectClip hit, float time, Vector3 epicenter)
        {
            var caster = CasterPositionAt(time);
            var toward = epicenter - caster;
            toward.y = 0f;
            var dir = toward.sqrMagnitude > 0.0001f ? toward.normalized : Vector3.forward;
            return hit.Basis switch
            {
                HitBasis.CasterFront => caster + CasterRotationAt(time) * Vector3.forward * hit.HitForward,
                HitBasis.AroundCaster => caster,
                HitBasis.AlongAim => caster + dir * hit.HitForward,
                _ => epicenter, // AimPoint·AroundEpicenter
            };
        }

        // 판정 반경: 조준 지점 판정은 스킬의 조준 크기(있으면), 나머지는 클립의 반경
        private float RadiusOf(EffectClip hit) =>
            hit.Basis == HitBasis.AimPoint ? SkillAim.HitRadius(_skill, hit.HitRadius) : hit.HitRadius;

        // 적이 판정 영역 안인가 (몸 두께 0.4m 감안). 아군·나 판정은 적과 상관없다
        private bool EnemyInside(HitEvent h) => !h.Friendly && h.Shape switch
        {
            JudgeShape.Fan => Vector3.Distance(Flat(h.Center), EnemyPosition) <= h.Radius + 0.4f
                && JudgeTarget.InFan(h.Center, h.Direction, h.Angle, EnemyPosition, 0.4f),
            JudgeShape.Line => JudgeTarget.InLine(h.Center, h.Direction, h.Radius, h.Width, EnemyPosition, 0.4f),
            _ => Vector3.Distance(Flat(h.Center), EnemyPosition) <= h.Radius + 0.4f,
        };

        // 판정 순간부터 잠깐 영역을 그린다: 적 = 빨강(맞으면 진하게), 아군·나 = 초록
        private void DrawHitRings(List<HitEvent> hits)
        {
            int used = 0;
            foreach (var (h, lands, _) in Resolve(hits))
            {
                if (used >= _rings.Count) break;
                float age = _t - h.Time;
                if (age < 0f || age > HitRingShowTime) continue;
                var color = h.Friendly ? new Color(0.35f, 1f, 0.45f, 1f)
                    : lands ? new Color(1f, 0.25f, 0.2f, 1f) : new Color(1f, 0.6f, 0.5f, 0.6f);
                color.a *= 1f - age / HitRingShowTime * 0.6f;
                var line = _rings[used++];
                var center = Flat(h.Center) + Vector3.up * 0.03f;
                float radius = Mathf.Max(0.1f, h.Radius);
                switch (h.Shape)
                {
                    case JudgeShape.Fan: GroundShapeLines.Fan(line, center, h.Direction, radius, h.Angle, 0.06f, color); break;
                    case JudgeShape.Line: GroundShapeLines.Rect(line, center, center + h.Direction * radius, h.Width * 0.5f, 0.06f, color); break;
                    default: GroundShapeLines.Circle(line, center, radius, 0.06f, color); break;
                }
            }
            for (int i = used; i < _rings.Count; i++) _rings[i].enabled = false;
        }

        // ── 소환체 ─────────────────────────────────────────────

        // 앞으로 쏘는 소환체마다 (클립, 맞는 시각, 맞은 지점). 좌우로 튼 것(다발 사격 옆 화살)은 미리보기에선 빗나간 것으로 본다
        private IEnumerable<(ProjectileClip shot, float hitTime, Vector3 hitPoint)> ProjectileHits()
        {
            foreach (var (clip, start) in AllClips(_skill.Timeline))
            {
                if (clip is not ProjectileClip shot || shot.Launch != ProjectileLaunch.Forward || shot.Prefab == null || Mathf.Abs(shot.YawOffset) > 1f) continue;
                var (origin, target) = ShotPath(shot, start);
                float travel = Vector3.Distance(origin, target) / Mathf.Max(0.1f, shot.Speed);
                if (travel <= shot.Lifetime) yield return (shot, start + travel, target);
            }
        }

        // 앞으로 쏘기의 출발점과 겨눈 곳(적 몸통 높이)
        private (Vector3 origin, Vector3 target) ShotPath(ProjectileClip shot, float start)
        {
            var origin = CasterPositionAt(start) + CasterRotationAt(start) * shot.SpawnOffset;
            return (origin, new Vector3(0f, origin.y, _enemyDistance));
        }

        // 날고 있는 소환체를 그 시각 위치에 둔다
        private void DrawProjectiles()
        {
            int index = 0;
            foreach (var (clip, start) in AllClips(_skill.Timeline))
            {
                if (clip is not ProjectileClip shot) continue;
                index++;
                if (shot.Prefab == null) continue;
                if (shot.Launch == ProjectileLaunch.FromSky) { DrawSky(shot, index, start); continue; }

                var (origin, target) = ShotPath(shot, start);
                var dir = Quaternion.Euler(0f, shot.YawOffset, 0f) * (target - origin).normalized;
                float local = _t - start;
                float speed = Mathf.Max(0.1f, shot.Speed);
                bool straight = Mathf.Abs(shot.YawOffset) <= 1f;
                float flight = straight ? Mathf.Min(shot.Lifetime, Vector3.Distance(origin, target) / speed) : shot.Lifetime;
                if (local < 0f || local >= flight) continue;
                var flying = Place($"shot{index}", shot.Prefab, origin + dir * speed * local, Quaternion.LookRotation(dir));
                SimulateAlong(flying, at => origin + dir * speed * at, local);
            }
        }

        // 하늘에서 떨어뜨리기: 적 주변 원 안에 정해진 순서로 (같은 시각이면 늘 같은 자리 — 슬라이더로 돌려 봐도 흔들리지 않게)
        private void DrawSky(ProjectileClip shot, int index, float start)
        {
            float radius = SkillAim.HitRadius(_skill, 2f);
            float interval = shot.SkyCount > 1 ? shot.SkyDuration / (shot.SkyCount - 1) : 0f;
            var back = Vector3.back * shot.SkySlant; // 시전자 쪽(-Z)으로 기울여 비스듬히
            var random = new System.Random(index * 7919);
            for (int i = 0; i < shot.SkyCount; i++)
            {
                double angle = random.NextDouble() * Mathf.PI * 2f, r = System.Math.Sqrt(random.NextDouble()) * radius;
                var landing = EnemyPosition + new Vector3((float)(System.Math.Cos(angle) * r), 0f, (float)(System.Math.Sin(angle) * r));
                var origin = landing + Vector3.up * shot.SkyHeight + back;
                float travel = Vector3.Distance(origin, landing) / Mathf.Max(0.1f, shot.Speed);
                float local = _t - (start + i * interval);
                if (local < 0f || local >= travel) continue;
                var dir = (landing - origin).normalized;
                var falling = Place($"sky{index}_{i}", shot.Prefab, origin + dir * shot.Speed * local, Quaternion.LookRotation(dir));
                SimulateAlong(falling, at => origin + dir * shot.Speed * at, local);
            }
        }

        // ── 연출 ───────────────────────────────────────────────

        // 타임라인의 클립 전부와 그 시작 시각(스킬 기준). '남는 효과' 안쪽까지 펼친다
        private static IEnumerable<(SkillClip clip, float start)> AllClips(IReadOnlyList<SkillClip> clips, float offset = 0f)
        {
            foreach (var clip in clips)
            {
                if (clip == null) continue;
                yield return (clip, offset + clip.StartTime);
                if (clip is LingerClip linger)
                    foreach (var inner in AllClips(linger.Timeline, offset + linger.StartTime))
                        yield return inner;
            }
        }

        // 이 스킬의 모든 VFX: 타임라인(남는 효과 안 포함) + 소환체가 맞은 뒤 타격 시 타임라인
        private List<VfxEvent> CollectVfx()
        {
            var list = new List<VfxEvent>();
            foreach (var (clip, start) in AllClips(_skill.Timeline))
                if (clip is VfxClip vfx && vfx.Prefab != null)
                    list.Add(new VfxEvent($"vfx{list.Count}", vfx, start, AnchorPosition(vfx, start, EnemyPosition)));

            foreach (var (shot, hitTime, hitPoint) in ProjectileHits())
                foreach (var (clip, start) in AllClips(shot.OnHit, hitTime))
                    if (clip is VfxClip vfx && vfx.Prefab != null)
                        list.Add(new VfxEvent($"hit{list.Count}", vfx, start, AnchorPosition(vfx, start, hitPoint)));
            return list;
        }

        // 도는 이펙트: 시작한 뒤로 시전자 둘레를 돈다 (게임에선 행동이 끊길 때까지)
        private void DrawOrbit()
        {
            int index = 0;
            foreach (var (clip, start) in AllClips(_skill.Timeline))
            {
                if (clip is not VfxClip vfx || vfx.Motion != VfxMotion.Orbit || vfx.Prefab == null) continue;
                index++;
                float elapsed = _t - start;
                if (elapsed < 0f || elapsed >= vfx.Lifetime) continue;
                var key = $"orbit{index}";
                bool fresh = !_spawned.ContainsKey(key);
                var casterPosition = CasterPositionAt(_t);
                float yaw = CasterRotationAt(_t).eulerAngles.y;
                var instance = Place(key, vfx.Prefab, vfx.OrbitPosition(casterPosition, yaw, elapsed), Quaternion.identity);
                if (fresh) vfx.ApplyLook(instance);
                instance.transform.localScale = vfx.ScaleAt(elapsed);
                SimulateAlong(instance, at => vfx.OrbitPosition(casterPosition, yaw, at), elapsed);
            }
        }

        // VFX 자리: 폭심지(조준 지점·맞은 지점) 또는 그 순간 시전자 발밑 + 오프셋
        private Vector3 AnchorPosition(VfxClip vfx, float time, Vector3 epicenter) =>
            (vfx.Anchor == VfxAnchor.Epicenter ? epicenter : CasterPositionAt(time)) + vfx.Offset;

        // 살아 있을 구간의 VFX를 만들고 그 시각까지 돌린다
        private void DrawVfx()
        {
            foreach (var v in CollectVfx())
            {
                float local = _t - v.Start;
                if (v.Clip.Motion == VfxMotion.Orbit) continue; // DrawOrbit이 그린다
                if (local < 0f || local >= v.Clip.Lifetime) continue;
                bool fresh = !_spawned.ContainsKey(v.Key);
                // '나를 따라다니기'는 시전자가 옮겨 간 만큼 같이 옮긴다
                var follow = v.Clip.Motion == VfxMotion.Follow;
                System.Func<float, Vector3> positionAt = at =>
                    follow ? v.Position + CasterPositionAt(v.Start + at) - CasterPositionAt(v.Start) : v.Position;
                var instance = Place(v.Key, v.Clip.Prefab, positionAt(local), v.Clip.RotationFor(CasterRotationAt(v.Start)));
                if (fresh) v.Clip.ApplyLook(instance);
                if (v.Clip.Grows) instance.transform.localScale = v.Clip.ScaleAt(local);
                if (follow && positionAt(local) != v.Position)
                {
                    SimulateAlong(instance, positionAt, local);
                    DrawTrails(instance, positionAt, local);
                }
                else
                    foreach (var ps in TopSystems(instance)) ps.Simulate(local, true, true, true);
                foreach (var animator in instance.GetComponentsInChildren<Animator>())
                {
                    if (animator.runtimeAnimatorController == null) continue;
                    animator.Rebind();
                    animator.Update(local);
                }
                foreach (var crack in instance.GetComponentsInChildren<GroundCrackEffect>())
                    crack.PreviewAt(local);
                foreach (var beam in instance.GetComponentsInChildren<LightBeamEffect>())
                    beam.PreviewAt(local);
            }
        }

        // 예고 장판: 테두리 + 안쪽이 예고 시간 동안 차오른다 (자리 = 적 = 조준 지점)
        private void DrawTelegraph()
        {
            var (found, start) = AllClips(_skill.Timeline)
                .FirstOrDefault(c => c.clip is TelegraphClip t && _t >= c.start && _t < c.start + t.WarnTime);
            if (found is not TelegraphClip tele) { _telegraphEdge.enabled = false; _telegraphFill.enabled = false; return; }

            float k = Mathf.Clamp01((_t - start) / tele.WarnTime);
            var origin = CasterPositionAt(start);
            if (tele.Shape == TelegraphShape.Circle)
            {
                GroundShapeLines.Circle(_telegraphEdge, EnemyPosition, tele.Radius, 0.08f, tele.EdgeColor);
                _telegraphFillMesh.sharedMesh = GroundShapeLines.UnitDisc;
                _telegraphFill.transform.SetPositionAndRotation(EnemyPosition + Vector3.up * 0.04f, Quaternion.identity);
            }
            else if (tele.Shape == TelegraphShape.Fan)
            {
                GroundShapeLines.Fan(_telegraphEdge, origin, Vector3.forward, tele.Length, tele.Angle, 0.08f, tele.EdgeColor);
                _telegraphFillMesh.sharedMesh = GroundShapeLines.UnitFan(tele.Angle);
                _telegraphFill.transform.SetPositionAndRotation(origin + Vector3.up * 0.04f, Quaternion.identity);
            }
            else
            {
                GroundShapeLines.Rect(_telegraphEdge, origin, origin + Vector3.forward * tele.Length, tele.Radius, 0.08f, tele.EdgeColor);
                _telegraphFillMesh.sharedMesh = GroundShapeLines.UnitStrip;
                _telegraphFill.transform.SetPositionAndRotation(origin + Vector3.up * 0.04f, Quaternion.identity);
            }
            _telegraphFill.transform.localScale = tele.GrowthScale(k);
            GroundShapeLines.Fill(_telegraphFill, tele.FillColor);
            _telegraphFill.enabled = true;
        }

        // key 오브젝트를 (없으면 만들어) 자리에 두고, 이번 시각에 살아 있다고 표시한다
        private GameObject Place(string key, GameObject prefab, Vector3 position, Quaternion rotation)
        {
            if (!_spawned.TryGetValue(key, out var instance) || instance == null)
            {
                instance = Object.Instantiate(prefab);
                _pru.AddSingleGO(instance);
                FixSeeds(instance);
                _spawned[key] = instance;
            }
            instance.transform.SetPositionAndRotation(position, rotation);
            _aliveNow.Add(key);
            return instance;
        }

        // 입자의 무작위 값을 고정한다. 미리보기는 매 화면마다 처음부터 다시 돌려서, 고정하지 않으면
        // 조각의 방향·크기가 매번 새로 뽑혀 돌이 미친 듯이 도는 것처럼 보인다
        internal static void FixSeeds(GameObject instance)
        {
            var systems = instance.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < systems.Length; i++)
            {
                systems[i].Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                systems[i].useAutoRandomSeed = false;
                systems[i].randomSeed = (uint)(i + 1);
            }
        }

        // 마법탄 꼬리처럼 '움직인 거리만큼' 입자를 뿜는 이펙트는 제자리에서 돌리면 아무것도 안 나온다.
        // 지나온 길을 따라 옮기면서 조금씩 돌려 elapsed초째 모습을 만든다
        private static void SimulateAlong(GameObject instance, System.Func<float, Vector3> positionAt, float elapsed)
        {
            const float Step = 1f / 30f;
            const float History = 1.5f; // 꼬리는 이보다 오래 남지 않는다
            var systems = TopSystems(instance);
            if (systems.Count == 0) return;

            float t = Mathf.Max(0f, elapsed - History);
            instance.transform.position = positionAt(t);
            foreach (var ps in systems) ps.Simulate(0f, true, true, false);
            while (t < elapsed - 0.0001f)
            {
                float step = Mathf.Min(Step, elapsed - t);
                t += step;
                instance.transform.position = positionAt(t);
                foreach (var ps in systems) ps.Simulate(step, true, false, false);
            }
            instance.transform.position = positionAt(elapsed);
        }

        // 부모에 파티클이 없는 맨 위 파티클들. 여기서부터 자식까지 함께 돌려야 '터진 뒤 또 터지는' 파티클도 나온다
        private static List<ParticleSystem> TopSystems(GameObject instance) =>
            instance.GetComponentsInChildren<ParticleSystem>()
                .Where(ps => ps.transform.parent == null || ps.transform.parent.GetComponentInParent<ParticleSystem>() == null)
                .ToList();

        // 꼬리(TrailRenderer)는 에디터에서 옮겨도 안 생겨서, 지나온 점을 직접 넣는다
        private static void DrawTrails(GameObject instance, System.Func<float, Vector3> positionAt, float elapsed)
        {
            foreach (var trail in instance.GetComponentsInChildren<TrailRenderer>())
            {
                trail.Clear();
                var fromRoot = trail.transform.position - instance.transform.position;
                for (float at = Mathf.Max(0f, elapsed - trail.time); at < elapsed; at += 1f / 30f)
                    trail.AddPosition(positionAt(at) + fromRoot);
                trail.AddPosition(positionAt(elapsed) + fromRoot);
            }
        }

        // ── 글자 ───────────────────────────────────────────────

        // 지금 상태: 후딜(못 끊음) / 캔슬 가능 / 슈퍼아머 / 무적 / 이동
        private string BuildStatusText()
        {
            var parts = new List<string>();
            var cancels = _skill.Timeline.OfType<CancelWindowClip>().ToList();
            var open = cancels.FirstOrDefault(c => c.Contains(_t));
            if (open != null) parts.Add(open.DodgeOnly ? "다음 행동 가능 (구르기만)" : "다음 행동 가능 (아무거나)");
            else if (cancels.Count > 0 && _t < cancels.Min(c => c.StartTime)) parts.Add("동작 중 (아직 다른 행동 못 함)");
            if (_skill.Timeline.OfType<SuperArmorClip>().Any(c => c.Contains(_t))) parts.Add("안 끊김");
            if (_skill.Timeline.OfType<InvincibleClip>().Any(c => c.Contains(_t))) parts.Add("무적");
            if (_skill.Timeline.OfType<MoveClip>().Any(c => c.Contains(_t))) parts.Add("이동 중");
            return parts.Count > 0 ? "지금: " + string.Join("  ·  ", parts) : "지금: —";
        }

        // 지금까지 일어난 일
        private string BuildEventText()
        {
            var events = new List<(float time, string text)>();
            foreach (var a in _skill.Timeline.OfType<AnimClip>()) events.Add((a.StartTime, $"애니메이션: {AnimTriggerDrawer.NameOf(a.Trigger)}"));
            foreach (var (h, lands, already) in Resolve(CollectHits()))
                events.Add((h.Time, h.Friendly ? "아군이나 나에게 효과"
                    : lands ? "적이 맞음" : already ? "이미 맞은 적이라 건너뜀" : "빗나감"));
            foreach (var p in _skill.Timeline.OfType<ProjectileClip>()) events.Add((p.StartTime, p.Launch == ProjectileLaunch.FromSky ? "하늘에서 떨어지기 시작" : "발사"));
            foreach (var tele in _skill.Timeline.OfType<TelegraphClip>()) events.Add((tele.StartTime, "바닥 경고"));
            var fired = events.Where(e => e.time <= _t).OrderBy(e => e.time).Select(e => $"{e.time:0.00}초 {e.text}");
            string text = string.Join("  ·  ", fired);
            return string.IsNullOrEmpty(text) ? "(아직 일어난 일 없음)" : text;
        }

        // ── 정리 ───────────────────────────────────────────────

        // 적 거리를 바꾸면 위치가 달라지는 것(이펙트·소환체)을 지우고 다시 그린다
        private void MoveEnemy(float distance)
        {
            _enemyDistance = distance;
            PlaceEnemy();
            PlaceCamera();
            ClearSpawned();
            _end = Mathf.Max(0.5f, ComputeEnd());
            _slider.highValue = _end;
            Apply();
        }

        private static Vector3 Flat(Vector3 v) => new(v.x, 0f, v.z);

        // 만들어 둔 VFX·소환체를 모두 지운다
        private void ClearSpawned()
        {
            foreach (var go in _spawned.Values) if (go != null) Object.DestroyImmediate(go);
            _spawned.Clear();
        }

        // 창이 닫히거나 다른 스킬로 넘어가면 장면을 모두 지운다
        private void Cleanup()
        {
            (s_time, s_yaw, s_pitch, s_distance, s_enemy, s_weapon) = (_t, _yaw, _pitch, _distance, _enemyDistance, _weapon);
            if (_playing) Stop();
            else AssetPaletteView.StopPreview();
            ClearSpawned();
            foreach (var go in _scenery) if (go != null) Object.DestroyImmediate(go);
            _scenery.Clear();
            foreach (var material in _materials) if (material != null) Object.DestroyImmediate(material);
            _materials.Clear();
            _pru.Cleanup();
        }
    }
}
