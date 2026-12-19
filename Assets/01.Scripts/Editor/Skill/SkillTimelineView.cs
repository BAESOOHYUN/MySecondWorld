using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace MySecondWorld.Combat.EditorTools
{
    // 스킬 하나의 타임라인 — 시간 눈금 + 클립 종류별 트랙. 블록을 좌우로 끌어 시작 시간을 바꾼다.
    // 데이터는 SkillDefinition._timeline(SerializeReference 리스트)에 SerializedProperty로 읽고 쓴다.
    // 화면을 새로 그리는 일은 호출한 창이 맡는다(onChanged로 알려준다).
    public class SkillTimelineView : VisualElement
    {
        private const float PxPerSecond = 180f;   // 1초가 차지하는 가로 픽셀
        private const float Snap = 0.05f;         // 시작 시간 자석 간격(초)
        private const float TrackHeight = 28f;
        private const float RulerHeight = 20f;
        private const float LabelWidth = 64f;
        private const float MinClipWidth = 86f;   // 종류 이름 + 시작 시간(예: '캔슬 가능 0.40')이 잘리지 않을 최소 폭
        private const float TickInterval = 0.5f;  // 눈금 간격(초)

        // 줄 = 클립의 역할 5개로 고정 (2026-12-11 툴 재정비, 결정 S3-17). 클립 종류는 [SkillClipInfo]로 자기 역할을 밝힌다 —
        // 새 클립 종류가 생겨도 줄은 늘지 않는다. 같은 줄에서 시간이 겹치는 블록은 아래로 쌓인다.
        private static readonly (SkillClipRole role, string label, Color color)[] Lanes =
        {
            (SkillClipRole.Motion, "동작", new Color(0.62f, 0.80f, 0.38f)),       // 애니·이동
            (SkillClipRole.Hit, "효과", new Color(0.93f, 0.52f, 0.72f)),          // 타게팅 + 효과
            (SkillClipRole.Spawn, "발사체", new Color(0.95f, 0.60f, 0.25f)),      // 화살·마법탄·하늘에서 떨어지는 것
            (SkillClipRole.Presentation, "보이기·소리", new Color(0.65f, 0.45f, 0.90f)), // VFX·SFX·예고 장판
            (SkillClipRole.Window, "상태", new Color(0.40f, 0.75f, 0.95f)),       // 슈퍼아머·무적·캔슬 가능
        };

        private readonly SerializedObject _so;
        private readonly SkillDefinition _skill;
        private readonly SerializedProperty _list;
        private readonly Action<int> _onChanged;  // 인자: 이어서 선택할 클립 번호(-1 = 선택 없음)
        private readonly int _selected;
        private ScrollView _board;

        public SkillTimelineView(SerializedObject so, SkillDefinition skill, int selected, Action<int> onChanged)
        {
            _so = so;
            _skill = skill;
            _list = so.FindProperty("_timeline");
            _selected = selected;
            _onChanged = onChanged;

            style.marginTop = 14;
            Add(BuildHeader());
            _board = BuildBoard();
            Add(_board);
            if (_selected >= 0 && _selected < _skill.Timeline.Count) Add(BuildDetail());
        }

        // ── 머리줄: 제목 + 추가/삭제 ─────────────────────────────

        private VisualElement BuildHeader()
        {
            var row = new VisualElement { style = { flexDirection = FlexDirection.Row, justifyContent = Justify.SpaceBetween } };
            row.Add(new Label("타임라인 (왼쪽에서 오른쪽으로 시간이 흐릅니다)") { style = { unityFontStyleAndWeight = FontStyle.Bold, fontSize = 13 } });

            var buttons = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            var add = new Button { text = "+ 클립 추가" };
            add.clicked += () => ShowClipPicker(add, AddClip);
            buttons.Add(add);
            var delete = new Button(DeleteSelected) { text = "고른 클립 지우기" };
            delete.SetEnabled(_selected >= 0 && _selected < _skill.Timeline.Count);
            buttons.Add(delete);
            row.Add(buttons);
            return row;
        }

        // 클립 고르기 목록을 연다. 타임라인 줄과 같은 순서로 묶고, 줄 안에서는 [SkillClipInfo]의 Order 순
        private void ShowClipPicker(VisualElement anchor, Action<Type> pick)
        {
            var types = AddableClips().ToList();
            var groups = Lanes
                .Select(lane => (lane.label, lane.color,
                    types: types.Where(t => RoleOf(t) == lane.role).OrderBy(t => InfoOf(t)?.Order ?? int.MaxValue).ToList()))
                .Where(group => group.types.Count > 0).ToList();
            UnityEditor.PopupWindow.Show(anchor.worldBound, new ClipPickerPopup(groups, pick));
        }

        // 추가 메뉴에 올릴 클립 종류. 옛 타격 클립은 옛 구조 스킬에서만
        private IEnumerable<Type> AddableClips()
        {
            bool old = SkillEditorWindow.UsesOldParts(_skill);
            return TypeCache.GetTypesDerivedFrom<SkillClip>()
                .Where(t => !t.IsAbstract && (old || t != typeof(EffectClip)))
                .OrderBy(t => t.Name);
        }

        private void AddClip(Type type)
        {
            _so.Update();
            _list.arraySize++;
            int index = _list.arraySize - 1;
            // 배열을 늘리면 마지막 요소가 복사돼 같은 인스턴스를 가리킬 수 있어, 반드시 새 인스턴스로 덮어쓴다.
            _list.GetArrayElementAtIndex(index).managedReferenceValue = Activator.CreateInstance(type);
            _so.ApplyModifiedProperties();
            _onChanged(index);
        }

        private void DeleteSelected()
        {
            if (_selected < 0 || _selected >= _list.arraySize) return;
            _so.Update();
            _list.DeleteArrayElementAtIndex(_selected);
            _so.ApplyModifiedProperties();
            _onChanged(-1);
        }

        // ── 보드: 눈금 + 트랙 ────────────────────────────────────

        private ScrollView BuildBoard()
        {
            float length = Mathf.Max(2f, MaxEnd() + 0.5f);
            float laneWidth = length * PxPerSecond;

            var scroll = new ScrollView(ScrollViewMode.Horizontal);
            scroll.style.marginTop = 6;

            var board = new VisualElement { style = { width = LabelWidth + laneWidth } };
            board.Add(BuildRuler(length, laneWidth));
            foreach (var lane in Lanes)
                board.Add(BuildLane(lane.role, lane.label, lane.color, laneWidth));

            scroll.Add(board);
            return scroll;
        }

        // 시작 시간·길이가 바뀌면 블록 줄만 다시 그린다 (아래 입력 칸은 그대로 둬서 입력이 안 끊긴다)
        public void RefreshBoard()
        {
            var offset = _board.scrollOffset;
            int at = IndexOf(_board);
            _board.RemoveFromHierarchy();
            _board = BuildBoard();
            Insert(at, _board);
            _board.schedule.Execute(() => _board.scrollOffset = offset);
        }

        private static VisualElement BuildRuler(float length, float laneWidth)
        {
            var ruler = new VisualElement { style = { height = RulerHeight, flexDirection = FlexDirection.Row } };
            ruler.Add(new VisualElement { style = { width = LabelWidth } });

            var lane = new VisualElement { style = { width = laneWidth, height = RulerHeight } };
            for (float t = 0f; t <= length + 0.001f; t += TickInterval)
            {
                var tick = new Label($"{t:0.0}") { style = { position = Position.Absolute, left = t * PxPerSecond + 2, fontSize = 10, opacity = 0.6f } };
                lane.Add(tick);
            }
            ruler.Add(lane);
            return ruler;
        }

        // 역할 하나의 줄. 시간이 겹치는 블록은 아래 칸으로 쌓아 줄 높이가 늘어난다
        private VisualElement BuildLane(SkillClipRole role, string label, Color color, float laneWidth)
        {
            // 이 줄의 클립을 시작 시각 순으로 모아, 앞 블록과 안 겹치는 가장 위 칸에 둔다
            var items = Enumerable.Range(0, _skill.Timeline.Count)
                .Where(i => _skill.Timeline[i] != null && RoleOf(_skill.Timeline[i].GetType()) == role)
                .OrderBy(i => _skill.Timeline[i].StartTime).ToList();
            var rowEnds = new List<float>();
            var placed = new List<(int index, int row)>();
            foreach (int i in items)
            {
                var clip = _skill.Timeline[i];
                float end = clip.StartTime + Mathf.Max(clip.Duration, MinClipWidth / PxPerSecond);
                int row = rowEnds.FindIndex(e => e <= clip.StartTime + 0.0001f);
                if (row < 0) { row = rowEnds.Count; rowEnds.Add(end); }
                else rowEnds[row] = end;
                placed.Add((i, row));
            }
            float height = TrackHeight * Mathf.Max(1, rowEnds.Count);

            var row0 = new VisualElement { style = { flexDirection = FlexDirection.Row, height = height, marginTop = 2 } };
            row0.Add(new Label(label) { tooltip = LaneHelp(role), style = { width = LabelWidth, unityTextAlign = TextAnchor.MiddleLeft, color = color, unityFontStyleAndWeight = FontStyle.Bold } });

            var lane = new VisualElement { style = { width = laneWidth, height = height, backgroundColor = new Color(1f, 1f, 1f, 0.05f) } };
            for (float t = TickInterval; t * PxPerSecond < laneWidth; t += TickInterval)
                lane.Add(new VisualElement { style = { position = Position.Absolute, left = t * PxPerSecond, top = 0, bottom = 0, width = 1, backgroundColor = new Color(1f, 1f, 1f, 0.08f) } });

            foreach (var (index, row) in placed)
                lane.Add(BuildBlock(index, _skill.Timeline[index], color, row * TrackHeight));
            row0.Add(lane);
            return row0;
        }

        // 클립 블록 — 클릭하면 선택, 좌우로 끌면 시작 시간 변경.
        private VisualElement BuildBlock(int index, SkillClip clip, Color color, float top)
        {
            var block = new VisualElement();
            block.style.position = Position.Absolute;
            block.style.overflow = Overflow.Hidden; // 좁은 블록의 글이 줄 이름 위로 넘치지 않게
            block.style.left = clip.StartTime * PxPerSecond;
            block.style.top = top + 3;
            block.style.height = TrackHeight - 6;
            block.style.width = Mathf.Max(MinClipWidth, clip.Duration * PxPerSecond);
            block.style.backgroundColor = new Color(color.r, color.g, color.b, 0.85f);
            block.style.borderTopLeftRadius = 3;
            block.style.borderBottomLeftRadius = 3;
            block.style.borderTopRightRadius = 3;
            block.style.borderBottomRightRadius = 3;
            if (index == _selected) SetBorder(block, 2, Color.white);
            block.tooltip = $"{NameOf(clip.GetType())} · {clip.StartTime:0.00}초\n{DescriptionOf(clip.GetType())}";

            block.Add(new Label($"{NameOf(clip.GetType())} {clip.StartTime:0.00}") { style = { fontSize = 10, color = Color.black, unityTextAlign = TextAnchor.MiddleLeft, flexGrow = 1 }, pickingMode = PickingMode.Ignore });

            float pressX = 0f, startAtPress = 0f, pending = 0f;
            bool pressed = false, moved = false;

            block.RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button != 0) return;
                pressed = true;
                moved = false;
                pressX = e.position.x;
                startAtPress = clip.StartTime;
                block.CapturePointer(e.pointerId);
            });
            block.RegisterCallback<PointerMoveEvent>(e =>
            {
                if (!pressed) return;
                float raw = startAtPress + (e.position.x - pressX) / PxPerSecond;
                pending = Mathf.Max(0f, Mathf.Round(raw / Snap) * Snap);
                moved = moved || Mathf.Abs(e.position.x - pressX) > 3f;
                if (moved)
                {
                    block.style.left = pending * PxPerSecond;
                    block.tooltip = $"{pending:0.00}초";
                }
            });
            block.RegisterCallback<PointerUpEvent>(e =>
            {
                if (!pressed) return;
                pressed = false;
                block.ReleasePointer(e.pointerId);
                if (moved) SetStartTime(index, pending);
                _onChanged(index);
            });
            return block;
        }

        private void SetStartTime(int index, float value)
        {
            _so.Update();
            _list.GetArrayElementAtIndex(index).FindPropertyRelative("_startTime").floatValue = value;
            _so.ApplyModifiedProperties();
        }

        // ── 선택한 클립의 상세 ───────────────────────────────────

        private VisualElement BuildDetail()
        {
            var clip = _skill.Timeline[_selected];
            var box = new VisualElement();
            box.style.marginTop = 10;
            box.style.paddingLeft = 8;
            box.style.paddingRight = 8;
            box.style.paddingTop = 6;
            box.style.paddingBottom = 8;
            box.style.backgroundColor = new Color(1f, 1f, 1f, 0.05f);

            box.Add(new Label($"고른 클립: {(clip != null ? NameOf(clip.GetType()) : "(비어 있음)")}")
                { style = { unityFontStyleAndWeight = FontStyle.Bold } });
            if (clip != null) box.Add(new Label(DescriptionOf(clip.GetType())) { style = { fontSize = 11, opacity = 0.75f, whiteSpace = WhiteSpace.Normal } });

            var element = _list.GetArrayElementAtIndex(_selected);
            if (clip is EffectClip)
            {
                box.Add(BuildEffectClipEditor(element));
                return box;
            }
            if (clip is JudgeClip)
            {
                box.Add(BuildJudgeClipEditor(element));
                return box;
            }
            if (clip is ProjectileClip)
            {
                box.Add(BuildProjectileClipEditor(element));
                return box;
            }
            if (clip is LingerClip linger)
            {
                box.Add(BuildLingerClipEditor(element, linger));
                return box;
            }

            if (clip is MoveClip)
            {
                box.Add(BuildMoveClipEditor(element));
                return box;
            }
            if (clip is VfxClip)
            {
                box.Add(BuildVfxClipEditor(element));
                return box;
            }

            element.isExpanded = true;
            var field = new PropertyField(element, "세부 설정");
            field.Bind(_so);
            box.Add(field);
            return box;
        }

        // 소환체 클립 (2026-12-11 3단계 툴 보강·재정비) — 쏘는 방식에 맞는 칸만 + (앞으로 쏘기면) '타격 시 타임라인' 목록.
        // 기본 목록 UI의 [+]는 [SerializeReference] 목록에 빈칸(또는 앞 칸과 같은 인스턴스)을 넣어서, 클립 종류를 골라 새로 만드는 버튼을 따로 둔다
        private VisualElement BuildProjectileClipEditor(SerializedProperty element)
        {
            var root = new VisualElement();
            var launchProp = element.FindPropertyRelative("_launch");
            bool fromSky = launchProp.enumValueIndex == (int)ProjectileLaunch.FromSky;
            var it = element.Copy();
            var end = element.GetEndProperty();
            bool enter = true;
            while (it.NextVisible(enter) && !SerializedProperty.EqualContents(it, end))
            {
                enter = false;
                if (it.name == "_onHit") continue;
                bool skyOnly = it.name.StartsWith("_sky");
                if (skyOnly != fromSky && !IsSharedProjectileField(it.name)) continue;
                var f = new PropertyField(it.Copy());
                f.Bind(_so);
                root.Add(f);
            }
            // 쏘는 방식을 바꾸면 보이는 칸이 달라지니 다시 그린다 (값이 바뀔 때만 불림)
            root.TrackPropertyValue(launchProp, _ => _onChanged(_selected));
            if (fromSky)
            {
                root.Add(new HelpBox("하늘에서 떨어지는 것은 모습만 보여줍니다. 피해를 주려면 '판정' 클립을 시간 간격을 두고 여러 개 놓고, 범위의 가운데를 '조준한 곳·맞은 곳'으로 하세요. 떨어지는 범위는 스킬의 조준 크기입니다.", HelpBoxMessageType.Info));
                return root;
            }

            AddNestedClipList(root, element.FindPropertyRelative("_onHit"), "맞은 뒤에 할 일 (시간은 맞은 순간부터)", "+ 맞은 뒤에 할 일 추가",
                "아직 없습니다. 지금은 맞아도 아무 일이 없습니다");
            return root;
        }

        // 남는 효과 클립 (2026-12-11 3-③) — 시작 시간 + '따로 도는 타임라인' 목록
        private VisualElement BuildLingerClipEditor(SerializedProperty element, LingerClip linger)
        {
            var root = new VisualElement();
            var start = new PropertyField(element.FindPropertyRelative("_startTime"), "시작 시간(초)");
            start.Bind(_so);
            root.Add(start);
            root.Add(new HelpBox($"조준한 곳에 남아서 {linger.LingerLength:0.##}초 동안 계속됩니다. 내가 다른 행동을 해도 끊기지 않습니다. 얼음 장판, 회오리, 운석에 씁니다.", HelpBoxMessageType.Info));
            AddNestedClipList(root, element.FindPropertyRelative("_timeline"), "설치한 곳에서 일어나는 일 (시간은 설치된 때부터)", "+ 클립 추가",
                "아직 없습니다. 지금은 아무 일도 안 일어납니다");
            return root;
        }

        // 클립 안의 클립 목록([SerializeReference] 목록)을 그린다: 제목 + [추가] 버튼 + 항목마다 [삭제]와 상세 칸
        private void AddNestedClipList(VisualElement root, SerializedProperty onHit, string title, string addText, string emptyText)
        {
            var header = new VisualElement { style = { flexDirection = FlexDirection.Row, justifyContent = Justify.SpaceBetween, marginTop = 8 } };
            header.Add(new Label(title) { style = { unityFontStyleAndWeight = FontStyle.Bold } });
            var add = new Button { text = addText };
            add.clicked += () => ShowClipPicker(add, type => AddNested(onHit, type));
            header.Add(add);
            root.Add(header);

            if (onHit.arraySize == 0) root.Add(new Label(emptyText) { style = { opacity = 0.6f } });
            for (int i = 0; i < onHit.arraySize; i++)
            {
                int captured = i;
                var item = onHit.GetArrayElementAtIndex(i);
                var row = new VisualElement { style = { marginTop = 4, paddingLeft = 6, backgroundColor = new Color(1f, 1f, 1f, 0.04f) } };
                var top = new VisualElement { style = { flexDirection = FlexDirection.Row, justifyContent = Justify.SpaceBetween } };
                var type = item.managedReferenceValue?.GetType();
                top.Add(new Label($"{i + 1}. {(type != null ? NameOf(type) : "(비어 있음)")}") { tooltip = type != null ? DescriptionOf(type) : "" });
                top.Add(new Button(() =>
                {
                    _so.Update();
                    onHit.DeleteArrayElementAtIndex(captured);
                    _so.ApplyModifiedProperties();
                    _onChanged(_selected);
                }) { text = "삭제" });
                row.Add(top);
                // 안쪽 타격 클립도 바깥과 같은 화면(축2·축3 슬롯에 끌어다 놓기)으로 (2026-12-12)
                if (type == typeof(EffectClip)) row.Add(BuildEffectClipEditor(item));
                else if (type == typeof(JudgeClip)) row.Add(BuildJudgeClipEditor(item));
                else if (type == typeof(MoveClip)) row.Add(BuildMoveClipEditor(item));
                else if (type == typeof(VfxClip)) row.Add(BuildVfxClipEditor(item));
                else
                {
                    item.isExpanded = true;
                    var field = new PropertyField(item, "세부 설정");
                    field.Bind(_so);
                    row.Add(field);
                }
                root.Add(row);
            }
        }

        // 쏘는 방식과 상관없이 보이는 소환체 칸 (프리팹·속도·시작 시간·쏘는 방식)
        private static bool IsSharedProjectileField(string name) =>
            name is "_startTime" or "_launch" or "_prefab" or "_speed";

        // 클립 안 목록('타격 시 타임라인'·'따로 도는 타임라인') 끝에 고른 종류의 새 클립을 붙인다
        private void AddNested(SerializedProperty onHit, Type type)
        {
            _so.Update();
            onHit.arraySize++;
            onHit.GetArrayElementAtIndex(onHit.arraySize - 1).managedReferenceValue = Activator.CreateInstance(type);
            _so.ApplyModifiedProperties();
            _onChanged(_selected);
        }

        // 판정 클립 — 언제(시작·반복) · 누구에게(노란 상자) · 무엇을(빨간 상자). 보관함의 대상·효과 카드를 끌어다 놓는다.
        // 지금 모양에 안 쓰는 칸은 숨긴다
        // element 안의 칸 하나를 parent에 그린다
        private void AddClipField(VisualElement parent, SerializedProperty element, string name, string label)
        {
            var field = new PropertyField(element.FindPropertyRelative(name), label);
            field.Bind(_so);
            parent.Add(field);
        }

        // '이동': '조준한 곳까지'면 거리 칸을 숨긴다
        private VisualElement BuildMoveClipEditor(SerializedProperty element)
        {
            var root = new VisualElement();
            var goal = element.FindPropertyRelative("_goal");
            AddClipField(root, element, "_startTime", "시작 시간(초)");
            AddClipField(root, element, "_duration", "길이(초)");
            AddClipField(root, element, "_goal", "움직이는 방식");
            if ((MoveGoal)goal.enumValueIndex != MoveGoal.ToAimPoint) AddClipField(root, element, "_distance", "거리(m)");
            AddClipField(root, element, "_faceMoveDirection", "가는 쪽으로 몸 돌리기");
            root.TrackPropertyValue(goal, _ => _onChanged(_selected));
            return root;
        }

        // '이펙트': 움직임과 '점점 커지기'에 쓰는 칸만 보여 준다
        private VisualElement BuildVfxClipEditor(SerializedProperty element)
        {
            var root = new VisualElement();
            var motion = element.FindPropertyRelative("_motion");
            var grow = element.FindPropertyRelative("_grow");
            void Add(string name, string label) => AddClipField(root, element, name, label);

            Add("_startTime", "시작 시간(초)");
            Add("_prefab", "이펙트");
            Add("_motion", "움직임");
            if ((VfxMotion)motion.enumValueIndex == VfxMotion.Orbit)
            {
                Add("_orbitRadius", "몸에서 떨어진 거리(m)");
                Add("_orbitHeight", "높이(m)");
                Add("_orbitSpeed", "도는 빠르기(1초에 몇 도)");
                Add("_orbitBob", "위아래 흔들림(m)");
            }
            else
            {
                Add("_anchor", "어디에");
                Add("_offset", "위치 옮기기");
            }
            Add("_lifetime", "보이는 시간(초)");
            Add("_scale", "크기(몇 배)");
            Add("_grow", "점점 커지기");
            if (grow.boolValue)
            {
                Add("_endScale", "다 컸을 때 크기(몇 배)");
                Add("_growTime", "다 커지는 시간(초)");
            }
            Add("_tint", "색 바꾸기");
            Add("_keepPrefabTilt", "원래 기울기 살리기");
            Add("_rotation", "돌려 놓기(도)");

            foreach (var property in new[] { motion, grow })
                root.TrackPropertyValue(property, _ => _onChanged(_selected));
            return root;
        }

        private VisualElement BuildJudgeClipEditor(SerializedProperty element)
        {
            var root = new VisualElement();
            void Field(VisualElement parent, SerializedProperty property, string label)
            {
                var field = new PropertyField(property, label);
                field.Bind(_so);
                parent.Add(field);
            }

            root.Add(JudgeCards.BuildBox<JudgeCards.WhenCard>("언제", "시작 시간은 타임라인에서 블록을 끌어 옮겨도 됩니다",
                SkillEditorWindow.CastColor, out var when, card =>
                {
                    _so.Update();
                    element.FindPropertyRelative("_repeatCount").intValue = card.Repeat;
                    element.FindPropertyRelative("_repeatInterval").floatValue = card.Interval;
                    _so.ApplyModifiedProperties();
                    _onChanged(_selected);
                }));
            Field(when, element.FindPropertyRelative("_startTime"), "시작 시간(초)");
            var repeat = element.FindPropertyRelative("_repeatCount");
            Field(when, repeat, "반복 횟수");
            if (repeat.intValue > 1) Field(when, element.FindPropertyRelative("_repeatInterval"), "반복 간격(초)");

            var target = element.FindPropertyRelative("_target");
            SerializedProperty Of(string name) => target.FindPropertyRelative(name);
            var shape = Of("_shape");
            var useAim = Of("_useAimSize");
            var side = Of("_side");
            var whoBox = JudgeCards.BuildBox<JudgeCards.TargetCard>("누구에게", "왼쪽의 '누구에게' 카드를 끌어다 놓고, 숫자는 여기서 고치세요",
                SkillEditorWindow.TargetColor, out var who, card =>
                {
                    _so.Update();
                    JudgeCards.Write(target, card);
                    _so.ApplyModifiedProperties();
                    _onChanged(_selected);
                });
            Field(who, side, "누구 편");
            if ((JudgeSide)side.enumValueIndex != JudgeSide.Self) // '나'는 영역을 쓰지 않는다
            {
                Field(who, Of("_center"), "범위의 가운데");
                Field(who, Of("_forward"), "앞으로 옮기기(m)");
                Field(who, shape, "모양");
                Field(who, useAim, "조준 표시만큼");
                if (!useAim.boolValue)
                {
                    var current = (JudgeShape)shape.enumValueIndex;
                    Field(who, Of("_radius"), current == JudgeShape.Line ? "길이(m)" : "반지름(m)");
                    if (current == JudgeShape.Fan) Field(who, Of("_angle"), "부채꼴 각도");
                    if (current == JudgeShape.Line) Field(who, Of("_width"), "직선 폭(m)");
                }
                if ((JudgeShape)shape.enumValueIndex == JudgeShape.Line) Field(who, Of("_lengthToAim"), "길이를 조준한 곳까지");
                Field(who, Of("_count"), "몇 명");
                Field(who, Of("_excludeAlreadyHit"), "한 번 맞은 적은 빼기");
            }
            root.Add(whoBox);
            // 칸의 보임이 달라지는 값이 바뀌면 다시 그린다
            foreach (var property in new[] { repeat, side, shape, useAim })
                root.TrackPropertyValue(property, _ => _onChanged(_selected));

            var effects = element.FindPropertyRelative("_effects");
            var whatBox = JudgeCards.BuildBox<JudgeCards.EffectCard>("무엇을", "왼쪽의 '무엇을' 카드를 끌어다 놓으세요. 여러 개도 됩니다",
                SkillEditorWindow.EffectColor, out var what, card =>
                {
                    _so.Update();
                    effects.arraySize++;
                    effects.GetArrayElementAtIndex(effects.arraySize - 1).managedReferenceValue = Activator.CreateInstance(card.Type);
                    _so.ApplyModifiedProperties();
                    _onChanged(_selected);
                });
            if (effects.arraySize == 0) what.Add(SkillEditorWindow.EmptyHint());
            for (int i = 0; i < effects.arraySize; i++)
            {
                int index = i;
                var item = effects.GetArrayElementAtIndex(i);
                var type = item.managedReferenceValue?.GetType();
                var row = new VisualElement
                {
                    style = { marginTop = 4, paddingLeft = 8, paddingBottom = 2, borderLeftWidth = 4,
                              borderLeftColor = SkillEditorWindow.EffectColor, backgroundColor = SkillEditorWindow.PanelColor },
                };
                var top = new VisualElement { style = { flexDirection = FlexDirection.Row, justifyContent = Justify.SpaceBetween } };
                top.Add(new Label(JudgeCards.NameOf(type)) { style = { unityFontStyleAndWeight = FontStyle.Bold } });
                top.Add(new Button(() =>
                {
                    _so.Update();
                    effects.DeleteArrayElementAtIndex(index);
                    _so.ApplyModifiedProperties();
                    _onChanged(_selected);
                }) { text = "✕" });
                row.Add(top);
                var child = item.Copy();
                var end = item.GetEndProperty();
                bool enter = true;
                while (child.NextVisible(enter) && !SerializedProperty.EqualContents(child, end))
                {
                    enter = false;
                    var field = new PropertyField(child.Copy());
                    field.Bind(_so);
                    row.Add(field);
                }
                what.Add(row);
            }
            root.Add(whatBox);

            Field(root, element.FindPropertyRelative("_feel"), "때리는 느낌");
            return root;
        }

        // 효과 클립 — 시작 시간 + 축2(타겟팅) 슬롯 + 축3(효과) 슬롯. 보관함 카드를 끌어다 놓는다.
        private VisualElement BuildEffectClipEditor(SerializedProperty element)
        {
            var root = new VisualElement();

            var start = new PropertyField(element.FindPropertyRelative("_startTime"), "시작 시간(초)");
            start.style.marginTop = 6;
            start.Bind(_so);
            root.Add(start);

            // 판정 기준 — 마법은 조준 지점, 근접은 이 순간 시전자 몸 앞
            // 피격 반응 — 행동 실행기가 붙은 대상만 (2026-12-11 전투 개편 1단계)
            foreach (var (name, label) in new[] { ("_hitBasis", "어디를 때리나"), ("_hitForward", "몇 m 앞"), ("_hitRadius", "때리는 범위(m)"),
                                                  ("_hitLevel", "맞는 반응"), ("_poiseDamage", "버티는 힘 깎기"), ("_feel", "때리는 느낌") })
            {
                var f = new PropertyField(element.FindPropertyRelative(name), label);
                f.Bind(_so);
                root.Add(f);
            }

            // 누구를 맞히나 (하나)
            var targetProp = element.FindPropertyRelative("_targetSelector");
            var targetSlot = SkillEditorWindow.BuildSlot("누구를 맞히나", "아래에 카드를 끌어다 놓으세요",
                SkillEditorWindow.TargetColor, typeof(TargetSelectorSO), out var targetContent, dropped =>
                {
                    _so.Update();
                    targetProp.objectReferenceValue = dropped;
                    _so.ApplyModifiedProperties();
                    _onChanged(_selected);
                });
            if (targetProp.objectReferenceValue is ScriptableObject target)
            {
                targetContent.Add(SkillEditorWindow.BuildCard(target, SkillEditorWindow.TargetColor, () =>
                {
                    _so.Update();
                    targetProp.objectReferenceValue = null;
                    _so.ApplyModifiedProperties();
                    _onChanged(_selected);
                }));
            }
            else targetContent.Add(SkillEditorWindow.EmptyHint());
            root.Add(targetSlot);

            // 맞으면 무슨 일이 (여러 개)
            var effectsProp = element.FindPropertyRelative("_effects");
            var effectSlot = SkillEditorWindow.BuildSlot("맞으면 무슨 일이", "카드를 여러 개 끌어다 놓아도 됩니다",
                SkillEditorWindow.EffectColor, typeof(SkillEffectSO), out var effectContent, dropped =>
                {
                    _so.Update();
                    effectsProp.arraySize++;
                    effectsProp.GetArrayElementAtIndex(effectsProp.arraySize - 1).objectReferenceValue = dropped;
                    _so.ApplyModifiedProperties();
                    _onChanged(_selected);
                });

            bool any = false;
            for (int i = 0; i < effectsProp.arraySize; i++)
            {
                int index = i;
                if (effectsProp.GetArrayElementAtIndex(i).objectReferenceValue is not ScriptableObject effect) continue;
                any = true;
                effectContent.Add(SkillEditorWindow.BuildCard(effect, SkillEditorWindow.EffectColor, () =>
                {
                    _so.Update();
                    effectsProp.GetArrayElementAtIndex(index).objectReferenceValue = null; // 참조 배열은 null로 비운 뒤 삭제해야 칸이 사라진다
                    effectsProp.DeleteArrayElementAtIndex(index);
                    _so.ApplyModifiedProperties();
                    _onChanged(_selected);
                }));
            }
            if (!any) effectContent.Add(SkillEditorWindow.EmptyHint());

            // 같은 종류(예: 데미지)의 효과가 둘 이상이면 효과가 겹쳐 적용되므로 슬롯 맨 위에 경고를 띄운다.
            string conflict = FindExclusiveConflict(effectsProp);
            if (conflict != null)
            {
                var warning = new HelpBox($"'{conflict}' 효과가 두 개 넘게 들어 있어 겹쳐서 적용됩니다. 하나만 남기세요.", HelpBoxMessageType.Warning);
                warning.style.marginTop = 6;
                effectContent.Insert(0, warning);
            }
            root.Add(effectSlot);

            return root;
        }

        // 효과 목록에서 ExclusiveGroup이 같은 부품이 두 번 나오면 그 그룹 이름을, 없으면 null을 돌려준다.
        private static string FindExclusiveConflict(SerializedProperty effects)
        {
            var seen = new HashSet<string>();
            for (int i = 0; i < effects.arraySize; i++)
            {
                var effect = effects.GetArrayElementAtIndex(i).objectReferenceValue;
                if (effect == null) continue;

                var attr = (SkillPartAttribute)Attribute.GetCustomAttribute(effect.GetType(), typeof(SkillPartAttribute));
                if (attr?.ExclusiveGroup == null) continue;
                if (!seen.Add(attr.ExclusiveGroup)) return attr.ExclusiveGroup;
            }
            return null;
        }

        // ── 도우미 ──────────────────────────────────────────────

        private float MaxEnd()
        {
            float max = 0f;
            for (int i = 0; i < _skill.Timeline.Count; i++)
            {
                var clip = _skill.Timeline[i];
                if (clip != null) max = Mathf.Max(max, clip.StartTime + clip.Duration);
            }
            return max;
        }

        // 클립 종류의 역할(줄). [SkillClipInfo]가 없으면 보여주기 전용은 연출, 그 밖엔 타격
        private static SkillClipRole RoleOf(Type type)
        {
            var info = InfoOf(type);
            if (info != null) return info.Role;
            return Activator.CreateInstance(type) is SkillClip { IsCosmetic: true } ? SkillClipRole.Presentation : SkillClipRole.Hit;
        }

        // 툴에 보일 한글 이름 (없으면 클래스 이름)
        internal static string NameOf(Type type) => InfoOf(type)?.Name ?? type.Name;

        // 마우스를 올렸을 때 보일 설명
        internal static string DescriptionOf(Type type) => InfoOf(type)?.Description ?? "";


        // 줄 이름에 마우스를 올렸을 때 보일 설명
        private static string LaneHelp(SkillClipRole role) => role switch
        {
            SkillClipRole.Motion => "캐릭터 애니메이션과 이동",
            SkillClipRole.Hit => "실제로 효과가 생기는 순간: 피해, 회복, 버프, 끌어당기기",
            SkillClipRole.Spawn => "몸에서 떨어져 나가는 것: 날아가는 것, 그 자리에 설치되는 것",
            SkillClipRole.Presentation => "보이거나 들리기만 하는 것: 이펙트, 소리, 바닥 경고",
            _ => "클립이 켜져 있는 동안의 상태: 다음 행동 가능, 무적, 안 끊김",
        };

        private static SkillClipInfoAttribute InfoOf(Type type) =>
            (SkillClipInfoAttribute)Attribute.GetCustomAttribute(type, typeof(SkillClipInfoAttribute));

        private static void SetBorder(VisualElement element, float width, Color color)
        {
            element.style.borderLeftWidth = width;
            element.style.borderRightWidth = width;
            element.style.borderTopWidth = width;
            element.style.borderBottomWidth = width;
            element.style.borderLeftColor = color;
            element.style.borderRightColor = color;
            element.style.borderTopColor = color;
            element.style.borderBottomColor = color;
        }
    }
}
