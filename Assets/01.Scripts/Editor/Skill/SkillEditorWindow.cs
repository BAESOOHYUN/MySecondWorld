using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace MySecondWorld.Combat.EditorTools
{
    // 스킬 제작 툴 — [스킬 목록] | [부품 보관함] | [조합 중인 스킬]
    // 보관함의 부품 카드를 오른쪽 슬롯으로 드래그해서 스킬을 조합한다.
    // 슬롯은 SkillDefinition의 private 필드 이름(_castTiming 등)으로 SerializedProperty를 찾으므로,
    // 필드 이름을 바꾸면 여기도 같이 고쳐야 한다.
    public class SkillEditorWindow : EditorWindow
    {
        // 타임라인 보기(SkillTimelineView)도 같은 색과 슬롯 모양을 쓰므로 internal로 둔다.
        internal static readonly Color CastColor = new(0.35f, 0.62f, 0.95f);
        internal static readonly Color TargetColor = new(0.95f, 0.62f, 0.25f);
        internal static readonly Color EffectColor = new(0.85f, 0.38f, 0.38f);
        internal static readonly Color AimColor = new(0.45f, 0.78f, 0.45f);
        internal static readonly Color PanelColor = new(1f, 1f, 1f, 0.05f);
        private const string DefaultSkillFolder = "Assets/06.ScriptableObject/Skill"; // '새 스킬' 저장 창의 기본 위치

        internal static readonly Color ComboColor = new(0.65f, 0.45f, 0.9f);

        private readonly List<SlotSkill> _skills = new(); // 단일 스킬과 콤보를 같이 보여 준다
        private ListView _list;
        private ScrollView _palette;
        private ScrollView _detail;
        private SlotSkill _current;
        private PaletteMode _paletteMode; // 보관함이 지금 어느 모드로 그려져 있나
        private int _selectedClip = -1; // 타임라인에서 선택한 클립 번호

        [MenuItem("Tools/Combat/Skill Editor")]
        private static void Open() => GetWindow<SkillEditorWindow>("Skill Editor");

        private void CreateGUI()
        {
            var outer = new TwoPaneSplitView(0, 200, TwoPaneSplitViewOrientation.Horizontal);
            outer.Add(BuildListPane());

            var inner = new TwoPaneSplitView(0, 300, TwoPaneSplitViewOrientation.Horizontal);
            _palette = new ScrollView();
            Pad(_palette.contentContainer, 8);
            _detail = new ScrollView();
            Pad(_detail.contentContainer, 12);
            inner.Add(_palette);
            inner.Add(_detail);
            outer.Add(inner);

            rootVisualElement.Add(outer);
            RefreshAll();
        }

        // ── 왼쪽: 스킬 목록 ──────────────────────────────────────

        private VisualElement BuildListPane()
        {
            var pane = new VisualElement();
            pane.style.flexGrow = 1;

            var toolbar = new UnityEditor.UIElements.Toolbar();
            toolbar.Add(new UnityEditor.UIElements.ToolbarButton(CreateSkill) { text = "새 스킬" });
            toolbar.Add(new UnityEditor.UIElements.ToolbarButton(CreateCombo) { text = "새 콤보" });
            toolbar.Add(new UnityEditor.UIElements.ToolbarButton(RefreshAll) { text = "새로고침" });
            pane.Add(toolbar);

            var csvBar = new UnityEditor.UIElements.Toolbar();
            csvBar.Add(new UnityEditor.UIElements.ToolbarButton(ExportCsv) { text = "CSV 내보내기" });
            csvBar.Add(new UnityEditor.UIElements.ToolbarButton(ImportCsv) { text = "CSV 가져오기" });
            pane.Add(csvBar);

            _list = new ListView
            {
                itemsSource = _skills,
                fixedItemHeight = 22,
                selectionType = SelectionType.Single,
                makeItem = () => new Label { style = { unityTextAlign = TextAnchor.MiddleLeft, paddingLeft = 6 } },
                bindItem = (element, index) =>
                {
                    var label = (Label)element;
                    bool isCombo = _skills[index] is ComboDefinition;
                    label.text = isCombo ? $"[콤보] {_skills[index].name}" : _skills[index].name;
                    label.style.color = isCombo ? ComboColor : StyleKeyword.Null;
                },
            };
            _list.style.flexGrow = 1;
            _list.selectionChanged += OnSelectionChanged;
            pane.Add(_list);
            return pane;
        }

        // ── 수치 CSV (7단계) ─────────────────────────────────────

        // CSV를 두는 기본 폴더: 프로젝트 루트의 SkillData (Assets 밖이라 Unity가 읽어 들이지 않는다)
        private static string CsvFolder => System.IO.Path.GetFullPath(System.IO.Path.Combine(Application.dataPath, "../SkillData"));

        // 고른 폴더에 skills·hits·characters CSV를 쓰고 그 폴더를 연다
        private void ExportCsv()
        {
            System.IO.Directory.CreateDirectory(CsvFolder);
            var folder = EditorUtility.OpenFolderPanel("CSV를 저장할 폴더", CsvFolder, "");
            if (string.IsNullOrEmpty(folder)) return;
            try
            {
                var summary = SkillCsvExchange.Export(folder);
                EditorUtility.RevealInFinder(System.IO.Path.Combine(folder, SkillCsvExchange.SkillsFile));
                ShowNotification(new GUIContent(summary));
            }
            catch (System.IO.IOException e) // 엑셀이 파일을 열고 있으면 못 쓴다
            {
                EditorUtility.DisplayDialog("CSV 내보내기 실패", e.Message + "\n\n엑셀에서 파일을 닫고 다시 해 주세요.", "확인");
            }
        }

        // 바뀔 값을 먼저 보여주고, [적용]을 눌러야 에셋에 쓴다
        private void ImportCsv()
        {
            var folder = EditorUtility.OpenFolderPanel("CSV가 있는 폴더", CsvFolder, "");
            if (string.IsNullOrEmpty(folder)) return;
            try
            {
                var preview = SkillCsvExchange.Import(folder, false);
                var message = new System.Text.StringBuilder($"바뀌는 값 {preview.Changes.Count}개\n");
                foreach (var line in preview.Changes.Take(20)) message.Append(line).Append('\n');
                if (preview.Changes.Count > 20) message.Append($"… 외 {preview.Changes.Count - 20}개 (전체는 Console)\n");
                if (preview.Problems.Count > 0)
                {
                    message.Append($"\n건너뛰는 것 {preview.Problems.Count}개\n");
                    foreach (var line in preview.Problems.Take(10)) message.Append(line).Append('\n');
                }
                Debug.Log($"[CSV 가져오기] 바뀌는 값\n{string.Join("\n", preview.Changes)}\n건너뛰는 것\n{string.Join("\n", preview.Problems)}");

                if (preview.Changes.Count == 0) { EditorUtility.DisplayDialog("CSV 가져오기", message.ToString(), "확인"); return; }
                if (!EditorUtility.DisplayDialog("CSV 가져오기", message.ToString(), "적용", "취소")) return;
                SkillCsvExchange.Import(folder, true);
                RefreshAll();
            }
            catch (System.IO.IOException e)
            {
                EditorUtility.DisplayDialog("CSV 가져오기 실패", e.Message + "\n\n엑셀에서 파일을 닫고 다시 해 주세요.", "확인");
            }
        }

        private void RefreshAll()
        {
            var previous = _list.selectedItem as SlotSkill;

            _skills.Clear();
            _skills.AddRange(FindAssets<SlotSkill>());
            _list.RefreshItems();

            RefreshPalette(ModeOf(previous));

            if (previous != null && _skills.Contains(previous)) SelectSkill(previous);
            else ShowDetail(null);
        }

        private void SelectSkill(SlotSkill skill)
        {
            int index = _skills.IndexOf(skill);
            if (index >= 0) _list.SetSelection(index);
        }

        private void OnSelectionChanged(IEnumerable<object> selection)
        {
            var skill = selection.FirstOrDefault() as SlotSkill;
            _selectedClip = -1; // 다른 스킬로 넘어가면 클립 선택은 초기화
            ShowDetail(skill);

            // 목록에서 고르면 Project 창/Inspector에서도 해당 SO가 선택된다.
            if (skill != null) Selection.activeObject = skill;
        }

        private void CreateSkill()
        {
            string path = EditorUtility.SaveFilePanelInProject(
                "새 스킬", "Skill_New", "asset", "스킬 에셋을 저장할 위치를 고르세요.", DefaultSkillFolder);
            if (string.IsNullOrEmpty(path)) return;

            var skill = CreateInstance<SkillDefinition>();
            AssetDatabase.CreateAsset(skill, path);
            AssetDatabase.SaveAssets();

            RefreshAll();
            SelectSkill(skill);
        }

        private void CreateCombo()
        {
            string path = EditorUtility.SaveFilePanelInProject(
                "새 콤보", "Combo_New", "asset", "콤보 에셋을 저장할 위치를 고르세요.", DefaultSkillFolder);
            if (string.IsNullOrEmpty(path)) return;

            var combo = CreateInstance<ComboDefinition>();
            AssetDatabase.CreateAsset(combo, path);
            AssetDatabase.SaveAssets();

            RefreshAll();
            SelectSkill(combo);
        }

        // ── 가운데: 부품 보관함 ──────────────────────────────────

        // 콤보 = 스킬 카드 / 새 구조 스킬 = 대상·효과 카드 / 옛 부품을 쓰는 스킬 = 축1~3 부품
        private enum PaletteMode { Judge, Old, Combo }

        private static PaletteMode ModeOf(SlotSkill entry) => entry switch
        {
            ComboDefinition => PaletteMode.Combo,
            SkillDefinition skill when UsesOldParts(skill) => PaletteMode.Old,
            _ => PaletteMode.Judge,
        };

        // 옛 구조를 쓰는 스킬인가: 축1 발동 타이밍이 있거나, 타임라인(안쪽 목록 포함)에 옛 타격 클립이 있다.
        // 본게임의 옛 스킬이 여기 해당한다 — 새 스킬에는 옛 칸·카드를 보이지 않는다
        internal static bool UsesOldParts(SkillDefinition skill)
        {
            var timing = new SerializedObject(skill).FindProperty("_castTiming");
            return timing.objectReferenceValue != null || HasOldClip(skill.Timeline);
        }

        private static bool HasOldClip(IEnumerable<SkillClip> clips) => clips.Any(clip =>
            clip is EffectClip
            || clip is ProjectileClip shot && HasOldClip(shot.OnHit)
            || clip is LingerClip linger && HasOldClip(linger.Timeline));

        private void RefreshPalette(PaletteMode mode)
        {
            _paletteMode = mode;
            _palette.Clear();

            if (mode == PaletteMode.Combo)
            {
                _palette.Add(Title("스킬 목록", 14));
                _palette.Add(Hint("스킬을 끌어다 오른쪽 '연속 공격 순서'에 놓으세요."));
                foreach (var skill in FindAssets<SkillDefinition>())
                    _palette.Add(BuildSkillCard(skill));
                return;
            }

            _palette.Add(Title("재료 상자", 14));

            // 탭: 부품(대상·효과 카드 또는 옛 축1~3) / VFX / SFX
            var tabs = new VisualElement { style = { flexDirection = FlexDirection.Row, marginTop = 4 } };
            tabs.Add(MakeTab("옛 부품", PaletteTab.Parts));
            tabs.Add(MakeTab("이펙트", PaletteTab.Vfx));
            tabs.Add(MakeTab("소리", PaletteTab.Sfx));
            _palette.Add(tabs);

            switch (_paletteTab)
            {
                case PaletteTab.Vfx:
                    _palette.Add(Hint("이펙트를 끌어다 '이펙트' 클립의 '이펙트' 칸에 놓으세요."));
                    _palette.Add(new AssetPaletteView(AssetPaletteView.Kind.Vfx));
                    break;
                case PaletteTab.Sfx:
                    _palette.Add(Hint("▶를 눌러 들어보고, '소리' 클립의 '소리' 칸에 끌어다 놓으세요."));
                    _palette.Add(new AssetPaletteView(AssetPaletteView.Kind.Sfx));
                    break;
                default:
                    if (mode == PaletteMode.Old)
                    {
                        _palette.Add(Hint("예전 방식의 스킬입니다. 카드를 끌어다 오른쪽 빈칸에 놓으세요."));
                        AddAimCards();
                        AddPaletteSection<CastTimingSO>("언제 터지나", "카드를 끌어다 놓으세요", CastColor);
                        AddPaletteSection<TargetSelectorSO>("누구를 맞히나", "카드를 끌어다 놓으세요", TargetColor);
                        AddPaletteSection<SkillEffectSO>("맞으면 무슨 일이", "카드를 끌어다 놓으세요", EffectColor);
                    }
                    else AddJudgeCards();
                    break;
            }
        }

        // 조준 상자: 카드를 끌어다 놓거나 목록에서 고른다. 고른 방식에 쓰는 숫자만 보여 준다
        private void AddAimBox(SerializedObject so)
        {
            var shape = so.FindProperty("_aimShape");
            _detail.Add(JudgeCards.BuildBox<JudgeCards.AimCard>("조준", "버튼을 눌렀을 때 어디를 겨눌지 정합니다. 내 화면에만 보입니다",
                AimColor, out var aim, card =>
                {
                    so.Update();
                    so.FindProperty("_aimShape").enumValueIndex = (int)card.Shape;
                    so.ApplyModifiedProperties();
                    Redraw();
                }));

            var current = (SkillAimShape)shape.enumValueIndex;
            // '바로 쓰기'라도 판정이 '조준 표시만큼'을 쓰면 크기 숫자가 필요하다
            bool sized = current != SkillAimShape.None || UsesAimSize(so);
            AddLabeledFields(aim, so, ("_aimShape", "조준 방식"));
            if (sized) AddLabeledFields(aim, so, ("_aimRange", "조준 거리(m)"));
            if (sized && current != SkillAimShape.Fan)
                AddLabeledFields(aim, so, ("_aimRadius", current == SkillAimShape.Direction ? "직선 폭의 절반(m)" : "원 반지름(m)"));
            if (current == SkillAimShape.Fan) AddLabeledFields(aim, so, ("_aimAngle", "부채꼴 각도(도)"));
            aim.TrackPropertyValue(shape, _ => Redraw());
        }

        // 이 스킬의 판정 중에 '조준 표시만큼'을 켠 것이 있는가
        private static bool UsesAimSize(SerializedObject so)
        {
            var property = so.GetIterator();
            while (property.Next(true))
                if (property.name == "_useAimSize" && property.boolValue) return true;
            return false;
        }

        // 조준 상자에 끌어다 놓는 카드들
        private void AddAimCards() => AddCardSection("조준", AimColor, JudgeCards.Aims, c => (c.Name, c.Description));

        // 색 제목 하나와 그 아래 카드들
        private void AddCardSection<T>(string title, Color color, T[] cards, Func<T, (string name, string description)> text) where T : class
        {
            var label = Title(title, 13);
            label.style.color = color;
            label.style.marginTop = 12;
            _palette.Add(label);
            foreach (var card in cards)
            {
                var (name, description) = text(card);
                _palette.Add(JudgeCards.BuildCard(name, description, color, card));
            }
        }

        // 네 가지 카드: 조준(스킬에 하나) · 언제 · 누구에게 · 무엇을(판정마다)
        private void AddJudgeCards()
        {
            _palette.Add(Hint("카드를 끌어다 오른쪽의 같은 색 칸에 놓으세요. '언제'·'누구에게'·'무엇을' 칸은 타임라인에서 '판정' 클립을 누르면 나옵니다."));
            AddAimCards();
            AddCardSection("언제", CastColor, JudgeCards.Whens, c => (c.Name, c.Description));
            var who = Title("누구에게", 13);
            who.style.color = TargetColor;
            who.style.marginTop = 12;
            _palette.Add(who);
            foreach (var card in JudgeCards.Targets)
                _palette.Add(JudgeCards.BuildCard(card.Name, card.Description, TargetColor, card));
            var what = Title("무엇을", 13);
            what.style.color = EffectColor;
            what.style.marginTop = 12;
            _palette.Add(what);
            foreach (var card in JudgeCards.Effects)
                _palette.Add(JudgeCards.BuildCard(card.Name, card.Description, EffectColor, card));
        }

        private enum PaletteTab { Parts, Vfx, Sfx }
        private PaletteTab _paletteTab = PaletteTab.Parts;

        private Button MakeTab(string text, PaletteTab tab)
        {
            var button = new Button(() => { _paletteTab = tab; RefreshPalette(_paletteMode); }) { text = text };
            button.SetEnabled(_paletteTab != tab); // 지금 보는 탭은 눌러도 소용없으니 비활성
            return button;
        }

        // 스킬 카드: 설명 줄 대신 길이를 보여 준다.
        private static VisualElement BuildSkillCard(SkillDefinition skill, Action onRemove = null)
        {
            var card = BuildCard(skill, ComboColor, onRemove);
            if (card.childCount > 1 && card[1] is Label desc)
                desc.text = $"전체 {skill.TotalDuration:0.##}초 · 쿨타임 {skill.Cooldown:0.##}초";
            return card;
        }

        private void AddPaletteSection<T>(string title, string hint, Color accent) where T : ScriptableObject
        {
            var header = Title(title, 13);
            header.style.color = accent;
            header.style.marginTop = 12;
            _palette.Add(header);
            _palette.Add(Hint(hint));

            foreach (var asset in FindAssets<T>())
                _palette.Add(BuildCard(asset, accent, null));
        }

        // 보관함 카드와 슬롯 안 카드를 같은 모양으로 쓴다. onRemove가 있으면 ✕ 버튼이 붙는다.
        internal static VisualElement BuildCard(ScriptableObject asset, Color accent, Action onRemove)
        {
            var card = new VisualElement();
            card.style.marginTop = 4;
            card.style.paddingLeft = 8;
            card.style.paddingRight = 6;
            card.style.paddingTop = 4;
            card.style.paddingBottom = 5;
            card.style.borderLeftWidth = 4;
            card.style.borderLeftColor = accent;
            card.style.backgroundColor = PanelColor;
            card.style.borderTopRightRadius = 4;
            card.style.borderBottomRightRadius = 4;

            var top = new VisualElement { style = { flexDirection = FlexDirection.Row, justifyContent = Justify.SpaceBetween } };
            top.Add(new Label(asset.name) { style = { unityFontStyleAndWeight = FontStyle.Bold } });
            if (onRemove != null)
                top.Add(new Button(onRemove) { text = "✕" });
            card.Add(top);

            var desc = new Label(Describe(asset));
            desc.style.fontSize = 11;
            desc.style.opacity = 0.75f;
            desc.style.whiteSpace = WhiteSpace.Normal;
            card.Add(desc);

            MakeDraggable(card, asset);
            return card;
        }

        private static string Describe(ScriptableObject asset)
        {
            var attr = (SkillPartAttribute)Attribute.GetCustomAttribute(asset.GetType(), typeof(SkillPartAttribute));
            return attr != null ? attr.Description : "(설명이 아직 없습니다)";
        }

        // 클릭 = 해당 SO 선택, 끌기 = 드래그 시작.
        internal static void MakeDraggable(VisualElement card, Object asset)
        {
            bool pressed = false;
            Vector3 start = default;

            card.RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button != 0) return;
                pressed = true;
                start = e.position;
                card.CapturePointer(e.pointerId);
            });
            card.RegisterCallback<PointerMoveEvent>(e =>
            {
                if (!pressed || (e.position - start).sqrMagnitude < 16f) return;
                pressed = false;
                card.ReleasePointer(e.pointerId);
                DragAndDrop.PrepareStartDrag();
                DragAndDrop.objectReferences = new[] { asset };
                DragAndDrop.StartDrag(asset.name);
            });
            card.RegisterCallback<PointerUpEvent>(e =>
            {
                if (!pressed) return;
                pressed = false;
                card.ReleasePointer(e.pointerId);
                Selection.activeObject = asset;
                EditorGUIUtility.PingObject(asset);
            });
        }

        // ── 오른쪽: 조합 중인 스킬 ───────────────────────────────

        private void ShowDetail(SlotSkill entry)
        {
            _current = entry;
            _detail.Clear();

            // 콤보 ↔ 새 구조 ↔ 옛 구조를 오갈 때만 보관함을 다시 그린다.
            var mode = ModeOf(entry);
            if (mode != _paletteMode || _palette.childCount == 0) RefreshPalette(mode);

            if (entry == null)
            {
                _detail.Add(new Label("왼쪽에서 스킬·콤보를 고르거나 '새 스킬' / '새 콤보'를 만드세요."));
                return;
            }

            var so = new SerializedObject(entry);
            _detail.Add(Title(entry.name, 16));

            // 슬롯 UI에 쓰이는 정보(이름·아이콘·쿨다운)
            AddLabeledFields(so, ("_displayName", "이름"), ("_icon", "아이콘"), ("_cooldown", "쿨타임(초)"));

            if (entry is ComboDefinition combo)
            {
                ShowComboDetail(so, combo);
                return;
            }

            // 수치·조준 (2026-12-11 2·3단계에 스킬에 추가된 칸 — 툴에서도 보이게)
            AddLabeledFields(so, ("_powerScale", "위력(몇 배)"));
            AddAimBox(so);

            // 축1(발동 타이밍)은 옛 구조 스킬에만. 새 스킬은 '언제'가 타임라인의 시각이다
            if (mode == PaletteMode.Old)
                AddSingleSlot(so, "_castTiming", "언제 터지나", "카드를 끌어다 놓으세요", CastColor, typeof(CastTimingSO));

            var timeline = new SkillTimelineView(so, (SkillDefinition)entry, _selectedClip, SelectClip);
            var preview = new SkillPreviewView((SkillDefinition)entry);
            _detail.Add(timeline);
            _detail.Add(preview);
            WatchChanges(entry, timeline, preview);
        }

        // 값이 바뀔 때마다(입력 칸·되돌리기 모두) 타임라인 블록과 미리보기를 바로 다시 그린다
        private void WatchChanges(SlotSkill entry, SkillTimelineView timeline, SkillPreviewView preview)
        {
            int seen = EditorUtility.GetDirtyCount(entry);
            preview.schedule.Execute(() =>
            {
                int now = EditorUtility.GetDirtyCount(entry);
                if (now == seen) return;
                seen = now;
                timeline.RefreshBoard();
                preview.Refresh();
            }).Every(100);
        }

        // 이름표를 붙여 칸들을 보여준다 (툴팁은 필드의 [Tooltip] 그대로)
        private void AddLabeledFields(SerializedObject so, params (string name, string label)[] fields) => AddLabeledFields(_detail, so, fields);

        // parent 안에 한글 이름표를 붙인 칸들을 그린다
        private static void AddLabeledFields(VisualElement parent, SerializedObject so, params (string name, string label)[] fields)
        {
            foreach (var (name, label) in fields)
            {
                var prop = so.FindProperty(name);
                if (prop == null) continue;
                var pf = new PropertyField(prop, label);
                pf.Bind(so);
                parent.Add(pf);
            }
        }

        // ── 콤보 편집 ───────────────────────────────────────────

        private void ShowComboDetail(SerializedObject so, ComboDefinition combo)
        {
            AddLabeledFields(so, ("_comboWindow", "다시 누를 수 있는 시간(초)"), ("_minStepInterval", "가장 빠른 간격(초)"));

            var previewNote = new HelpBox(
                "연속 공격(콤보)은 미리보기가 없습니다. 왼쪽 목록에서 스킬을 하나씩 고르면 볼 수 있습니다.",
                HelpBoxMessageType.Info);
            previewNote.style.marginTop = 6;
            _detail.Add(previewNote);

            var steps = so.FindProperty("_steps");
            var slot = BuildSlot("연속 공격 순서 (위에서부터 나갑니다)", "왼쪽에서 스킬을 끌어다 놓으면 맨 아래에 붙습니다.",
                ComboColor, typeof(SkillDefinition), out var content, dropped =>
                {
                    so.Update();
                    steps.arraySize++;
                    // 배열을 늘리면 마지막 칸이 복제되므로, 새 칸에 반드시 직접 대입한다.
                    steps.GetArrayElementAtIndex(steps.arraySize - 1).objectReferenceValue = dropped;
                    so.ApplyModifiedProperties();
                    Redraw();
                });

            if (steps.arraySize == 0) content.Add(EmptyHint());

            float total = 0f;
            for (int i = 0; i < steps.arraySize; i++)
            {
                int index = i; // 클로저가 반복 변수가 아닌 이 값을 잡도록
                var skill = steps.GetArrayElementAtIndex(i).objectReferenceValue as SkillDefinition;
                if (skill != null) total += Mathf.Max(skill.TotalDuration, combo.MinStepInterval);

                var row = new VisualElement();
                row.style.marginTop = 4;
                row.Add(new Label($"{i + 1}번째") { style = { fontSize = 11, opacity = 0.7f } });
                row.Add(skill != null
                    ? BuildSkillCard(skill, () => RemoveStep(so, steps, index))
                    : new Label("(비어 있습니다. 스킬을 끌어다 놓거나 인스펙터에서 지우세요)"));

                var buttons = new VisualElement { style = { flexDirection = FlexDirection.Row } };
                buttons.Add(new Button(() => MoveStep(so, steps, index, -1)) { text = "▲" });
                buttons.Add(new Button(() => MoveStep(so, steps, index, +1)) { text = "▼" });
                row.Add(buttons);
                content.Add(row);
            }
            _detail.Add(slot);

            if (steps.arraySize > 0)
            {
                var summary = Hint($"{steps.arraySize}번 연속 · 끝까지 약 {total:0.##}초 (버튼을 다시 누르는 시간은 뺐습니다) " +
                                   $"· 다 쓰고 나면 쿨타임 {combo.Cooldown:0.##}초");
                summary.style.marginTop = 8;
                summary.style.whiteSpace = WhiteSpace.Normal;
                _detail.Add(summary);
            }
        }

        private void RemoveStep(SerializedObject so, SerializedProperty steps, int index)
        {
            so.Update();
            // 오브젝트 참조 배열은 먼저 null로 비워야 칸이 실제로 지워진다.
            steps.GetArrayElementAtIndex(index).objectReferenceValue = null;
            steps.DeleteArrayElementAtIndex(index);
            so.ApplyModifiedProperties();
            Redraw();
        }

        private void MoveStep(SerializedObject so, SerializedProperty steps, int index, int delta)
        {
            int to = index + delta;
            if (to < 0 || to >= steps.arraySize) return;
            so.Update();
            steps.MoveArrayElement(index, to);
            so.ApplyModifiedProperties();
            Redraw();
        }

        private void AddSingleSlot(SerializedObject so, string propertyName, string title, string hint, Color accent, Type accept)
        {
            var prop = so.FindProperty(propertyName);

            var slot = BuildSlot(title, hint, accent, accept, out var content, dropped =>
            {
                so.Update();
                prop.objectReferenceValue = dropped;
                so.ApplyModifiedProperties();
                Redraw();
            });

            if (prop.objectReferenceValue is ScriptableObject current)
            {
                content.Add(BuildCard(current, accent, () =>
                {
                    so.Update();
                    prop.objectReferenceValue = null;
                    so.ApplyModifiedProperties();
                    Redraw();
                }));
            }
            else
            {
                content.Add(EmptyHint());
            }
            _detail.Add(slot);
        }

        // 슬롯 틀 — 제목/힌트 + 드롭 영역. 맞는 타입만 받는다.
        internal static VisualElement BuildSlot(string title, string hint, Color accent, Type accept,
            out VisualElement content, Action<Object> onDrop)
        {
            var slot = new VisualElement();
            slot.style.marginTop = 12;
            slot.style.paddingLeft = 8;
            slot.style.paddingRight = 8;
            slot.style.paddingTop = 6;
            slot.style.paddingBottom = 8;
            slot.style.backgroundColor = PanelColor;
            SetBorder(slot, 1, accent);
            slot.style.borderTopLeftRadius = 6;
            slot.style.borderTopRightRadius = 6;
            slot.style.borderBottomLeftRadius = 6;
            slot.style.borderBottomRightRadius = 6;

            var header = Title(title, 13);
            header.style.color = accent;
            slot.Add(header);
            slot.Add(Hint(hint));

            content = new VisualElement();
            slot.Add(content);

            slot.RegisterCallback<DragUpdatedEvent>(e =>
            {
                bool ok = DragAndDrop.objectReferences.Any(accept.IsInstanceOfType);
                DragAndDrop.visualMode = ok ? DragAndDropVisualMode.Link : DragAndDropVisualMode.Rejected;
                slot.style.backgroundColor = ok ? new Color(accent.r, accent.g, accent.b, 0.22f) : PanelColor;
                e.StopPropagation();
            });
            slot.RegisterCallback<DragLeaveEvent>(_ => slot.style.backgroundColor = PanelColor);
            slot.RegisterCallback<DragPerformEvent>(e =>
            {
                slot.style.backgroundColor = PanelColor;
                var dropped = DragAndDrop.objectReferences.FirstOrDefault(accept.IsInstanceOfType);
                if (dropped == null) return;
                DragAndDrop.AcceptDrag();
                onDrop(dropped);
                e.StopPropagation();
            });
            return slot;
        }

        private void SelectClip(int index)
        {
            _selectedClip = index;
            Redraw();
        }

        // 드롭 콜백 안에서 곧바로 화면을 지우면 이벤트 도중에 요소가 사라지므로 한 틱 미룬다.
        // UI Toolkit schedule은 드래그가 끝난 직후 마우스를 움직이기 전까지 돌지 않아 화면이 안 바뀌어 보였다 —
        // 에디터 틱(delayCall)에 올리고 창을 강제로 다시 그린다.
        private void Redraw()
        {
            EditorApplication.delayCall += () =>
            {
                if (this == null) return; // 그 사이 창이 닫혔을 수 있다
                ShowDetail(_current);
                Repaint();
            };
        }

        // ── 작은 도우미 ─────────────────────────────────────────

        private static List<T> FindAssets<T>() where T : ScriptableObject
        {
            return AssetDatabase.FindAssets($"t:{typeof(T).Name}")
                .Select(guid => AssetDatabase.LoadAssetAtPath<T>(AssetDatabase.GUIDToAssetPath(guid)))
                .Where(asset => asset != null)
                .OrderBy(asset => asset.name)
                .ToList();
        }

        private static Label Title(string text, int size) =>
            new(text) { style = { unityFontStyleAndWeight = FontStyle.Bold, fontSize = size } };

        private static Label Hint(string text)
        {
            var label = new Label(text);
            label.style.fontSize = 11;
            label.style.opacity = 0.6f;
            label.style.whiteSpace = WhiteSpace.Normal;
            return label;
        }

        internal static Label EmptyHint()
        {
            var label = new Label("여기로 끌어다 놓기");
            label.style.marginTop = 6;
            label.style.opacity = 0.5f;
            label.style.unityTextAlign = TextAnchor.MiddleCenter;
            label.style.paddingTop = 8;
            label.style.paddingBottom = 8;
            return label;
        }

        private static void Pad(VisualElement element, float amount)
        {
            element.style.paddingLeft = amount;
            element.style.paddingRight = amount;
            element.style.paddingTop = amount;
            element.style.paddingBottom = amount;
        }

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
