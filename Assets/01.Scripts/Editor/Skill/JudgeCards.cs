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

        // 조준 카드: 끌어다 놓으면 스킬의 조준 방식이 바뀐다 (거리·크기 숫자는 그대로)
        public sealed class AimCard
        {
            public string Name, Description;
            public SkillAimShape Shape;
        }

        // 언제 카드: 끌어다 놓으면 '판정'이 몇 번, 몇 초 간격으로 일어날지 바뀐다 (시작 시간은 타임라인에서)
        public sealed class WhenCard
        {
            public string Name, Description;
            public int Repeat;
            public float Interval;
        }

        public static readonly AimCard[] Aims =
        {
            new() { Name = "조준 없이 바로", Description = "버튼을 누르면 곧바로 타겟에게", Shape = SkillAimShape.None },
            new() { Name = "방향 고르기", Description = "누른 채 직선 방향을 고르고 떼기", Shape = SkillAimShape.Direction },
            new() { Name = "바닥 위치 고르기", Description = "누른 채 바닥의 원을 옮기고 떼기", Shape = SkillAimShape.Ground },
            new() { Name = "부채꼴 방향 고르기", Description = "누른 채 부채꼴 방향을 고르고 떼기", Shape = SkillAimShape.Fan },
        };

        public static readonly WhenCard[] Whens =
        {
            new() { Name = "한 번", Description = "정한 시간에 한 번", Repeat = 1, Interval = 0.3f },
            new() { Name = "연달아 세 번", Description = "짧은 간격으로 세 번", Repeat = 3, Interval = 0.15f },
            new() { Name = "계속 반복", Description = "0.5초마다 열 번 (장판·회오리)", Repeat = 10, Interval = 0.5f },
        };

        public static readonly TargetCard[] Targets =
        {
            new() { Name = "바로 앞", Description = "내 앞 1m의 작은 원 안의 적 모두", Forward = 1f, Radius = 1.5f },
            new() { Name = "내 주위", Description = "내 주위 원 안의 적 모두", Radius = 3f },
            new() { Name = "앞 부채꼴", Description = "내 앞 부채꼴 안의 적 모두", Shape = JudgeShape.Fan, Radius = 3f },
            new() { Name = "앞 직선", Description = "내 앞 직선 위의 적 모두", Shape = JudgeShape.Line, Radius = 6f },
            new() { Name = "조준한 곳", Description = "조준한 곳의 표시 안에 있는 적 모두", Center = JudgeCenter.Point, UseAimSize = true },
            new() { Name = "맞힌 적 하나", Description = "날아가서 맞은 그 적 하나. '맞은 뒤에 할 일'에서 씁니다", Center = JudgeCenter.Point, Radius = 3f, Count = JudgeCount.DirectOnly },
            new() { Name = "주위 아군", Description = "내 주위의 아군과 나", Side = JudgeSide.Ally, Radius = 5f },
            new() { Name = "나", Description = "나에게만", Side = JudgeSide.Self },
        };

        public static readonly EffectCard[] Effects =
        {
            new() { Name = "피해", Description = "체력을 깎습니다", Type = typeof(JudgeDamage) },
            new() { Name = "휘청임", Description = "휘청이거나 넘어뜨립니다", Type = typeof(JudgeStagger) },
            new() { Name = "회복", Description = "체력을 채웁니다", Type = typeof(JudgeHeal) },
            new() { Name = "버프·디버프", Description = "공격력, 받는 피해, 이동 속도를 잠시 바꿉니다", Type = typeof(JudgeBuff) },
            new() { Name = "지속 피해·회복", Description = "몇 초 동안 조금씩 여러 번", Type = typeof(JudgeOverTime) },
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

        // 축 하나를 나타내는 색 테두리 상자 (조준·언제·누구에게·무엇을). content에 값을 그린다
        public static VisualElement ColorBox(string title, string hint, Color accent, out VisualElement content)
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
            box.Add(new Label(hint) { style = { fontSize = 11, opacity = 0.6f, whiteSpace = WhiteSpace.Normal } });
            content = new VisualElement();
            box.Add(content);
            return box;
        }

        // T 종류의 카드를 끌어다 놓을 수 있는 색 상자
        public static VisualElement BuildBox<T>(string title, string hint, Color accent, out VisualElement content, Action<T> onDrop) where T : class
        {
            var box = ColorBox(title, hint, accent, out content);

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
