using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace MySecondWorld.Combat.EditorTools
{
    // 판정 클립용 '대상·효과 카드'와 카드를 받는 색 상자 (2026-12-12 스킬 구조 개편 R4).
    // 대상 카드 = '누구에게' 값 한 벌, 효과 카드 = 효과 하나. 에셋이 아니라 끌기 데이터로 넘긴다.
    internal static class JudgeCards
    {
        private const string DragKey = "MySecondWorld.JudgeCard";

        // 대상 카드: 끌어다 놓으면 '누구에게' 칸들이 이 값이 된다 (놓은 뒤 숫자는 상자 안에서 고친다)
        public sealed class TargetCard
        {
            public string Name, Description;
            public JudgeSide Side = JudgeSide.Enemy;
            public JudgeCenter Center = JudgeCenter.Caster;
            public JudgeShape Shape = JudgeShape.Circle;
            public JudgeCount Count = JudgeCount.All;
            public float Forward, Radius = 2f, Angle = 90f, Width = 1.5f;
            public bool UseAimSize;
        }

        // 효과 카드: 끌어다 놓으면 '무엇을'에 이 효과가 하나 늘어난다
        public sealed class EffectCard
        {
            public string Name, Description;
            public Type Type;
        }

        public static readonly TargetCard[] Targets =
        {
            new() { Name = "내 앞 근접", Description = "몸 앞 1m의 작은 원 · 적 전부", Forward = 1f, Radius = 1.5f },
            new() { Name = "내 둘레", Description = "내 주위 원 · 적 전부", Radius = 3f },
            new() { Name = "앞 부채꼴", Description = "내 앞으로 벌어지는 부채꼴 · 적 전부", Shape = JudgeShape.Fan, Radius = 3f },
            new() { Name = "앞 직선", Description = "내 앞으로 뻗는 줄 · 적 전부", Shape = JudgeShape.Line, Radius = 6f },
            new() { Name = "조준한 곳", Description = "조준 표시 크기 그대로 · 적 전부", Center = JudgeCenter.Point, UseAimSize = true },
            new() { Name = "맞힌 적 하나", Description = "소환체 안에서: 맞은 그 적만", Center = JudgeCenter.Point, Radius = 3f, Count = JudgeCount.DirectOnly },
            new() { Name = "아군 둘레", Description = "내 주위의 아군(나 포함)", Side = JudgeSide.Ally, Radius = 5f },
            new() { Name = "나", Description = "시전자 자신만", Side = JudgeSide.Self },
        };

        public static readonly EffectCard[] Effects =
        {
            new() { Name = "피해", Description = "공격력 × 배율", Type = typeof(JudgeDamage) },
            new() { Name = "경직", Description = "움찔·밀림·넘어짐", Type = typeof(JudgeStagger) },
            new() { Name = "회복", Description = "공격력 × 배율만큼 채움", Type = typeof(JudgeHeal) },
            new() { Name = "버프·디버프", Description = "공격력·받는 피해·이동 속도를 %로", Type = typeof(JudgeBuff) },
            new() { Name = "지속 피해·회복", Description = "몇 초 동안 주기적으로", Type = typeof(JudgeOverTime) },
        };

        // 효과 종류의 한글 이름 (없으면 클래스 이름)
        public static string NameOf(Type effect) =>
            Array.Find(Effects, e => e.Type == effect)?.Name ?? effect?.Name ?? "(비어 있음)";

        // 끌 수 있는 카드 하나
        public static VisualElement BuildCard(string name, string description, Color accent, object payload)
        {
            var card = new VisualElement
            {
                style =
                {
                    marginTop = 4, paddingLeft = 8, paddingRight = 6, paddingTop = 4, paddingBottom = 5,
                    borderLeftWidth = 4, borderLeftColor = accent, backgroundColor = SkillEditorWindow.PanelColor,
                    borderTopRightRadius = 4, borderBottomRightRadius = 4,
                },
            };
            card.Add(new Label(name) { style = { unityFontStyleAndWeight = FontStyle.Bold } });
            card.Add(new Label(description) { style = { fontSize = 11, opacity = 0.75f, whiteSpace = WhiteSpace.Normal } });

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
                DragAndDrop.SetGenericData(DragKey, payload);
                DragAndDrop.StartDrag(name);
            });
            card.RegisterCallback<PointerUpEvent>(e =>
            {
                if (!pressed) return;
                pressed = false;
                card.ReleasePointer(e.pointerId);
            });
            return card;
        }

        // T 종류의 카드를 받는 색 테두리 상자. content에 지금 값을 그린다
        public static VisualElement BuildBox<T>(string title, string hint, Color accent, out VisualElement content, Action<T> onDrop) where T : class
        {
            var box = new VisualElement
            {
                style =
                {
                    marginTop = 10, paddingLeft = 8, paddingRight = 8, paddingTop = 6, paddingBottom = 8,
                    backgroundColor = SkillEditorWindow.PanelColor,
                    borderLeftWidth = 1, borderRightWidth = 1, borderTopWidth = 1, borderBottomWidth = 1,
                    borderLeftColor = accent, borderRightColor = accent, borderTopColor = accent, borderBottomColor = accent,
                    borderTopLeftRadius = 6, borderTopRightRadius = 6, borderBottomLeftRadius = 6, borderBottomRightRadius = 6,
                },
            };
            box.Add(new Label(title) { style = { unityFontStyleAndWeight = FontStyle.Bold, fontSize = 13, color = accent } });
            box.Add(new Label(hint) { style = { fontSize = 11, opacity = 0.6f } });
            content = new VisualElement();
            box.Add(content);

            box.RegisterCallback<DragUpdatedEvent>(e =>
            {
                bool ok = DragAndDrop.GetGenericData(DragKey) is T;
                DragAndDrop.visualMode = ok ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
                box.style.backgroundColor = ok ? new Color(accent.r, accent.g, accent.b, 0.22f) : SkillEditorWindow.PanelColor;
                e.StopPropagation();
            });
            box.RegisterCallback<DragLeaveEvent>(_ => box.style.backgroundColor = SkillEditorWindow.PanelColor);
            box.RegisterCallback<DragPerformEvent>(e =>
            {
                box.style.backgroundColor = SkillEditorWindow.PanelColor;
                if (DragAndDrop.GetGenericData(DragKey) is not T payload) return;
                DragAndDrop.AcceptDrag();
                DragAndDrop.SetGenericData(DragKey, null);
                onDrop(payload);
                e.StopPropagation();
            });
            return box;
        }

        // '누구에게'(_target)에 카드의 값을 넣는다
        public static void Write(SerializedProperty target, TargetCard card)
        {
            target.FindPropertyRelative("_side").enumValueIndex = (int)card.Side;
            target.FindPropertyRelative("_center").enumValueIndex = (int)card.Center;
            target.FindPropertyRelative("_forward").floatValue = card.Forward;
            target.FindPropertyRelative("_shape").enumValueIndex = (int)card.Shape;
            target.FindPropertyRelative("_useAimSize").boolValue = card.UseAimSize;
            target.FindPropertyRelative("_radius").floatValue = card.Radius;
            target.FindPropertyRelative("_angle").floatValue = card.Angle;
            target.FindPropertyRelative("_width").floatValue = card.Width;
            target.FindPropertyRelative("_count").enumValueIndex = (int)card.Count;
            target.FindPropertyRelative("_excludeAlreadyHit").boolValue = false;
        }
    }
}
