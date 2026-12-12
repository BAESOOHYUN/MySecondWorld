using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace MySecondWorld.Combat.EditorTools
{
    // [FieldLabel] 칸을 한글 이름표로 그린다 (2026-12-11 툴 재정비). 한 칸에는 그리는 도구가 하나만 붙어서,
    // 같이 붙은 [Range]는 여기서 슬라이더로, [Min]은 여기서 최솟값으로 지킨다
    [CustomPropertyDrawer(typeof(FieldLabelAttribute))]
    public class FieldLabelDrawer : PropertyDrawer
    {
        // 칸 높이: 원래 모양(색·벡터 등)대로
        public override float GetPropertyHeight(SerializedProperty property, GUIContent label) =>
            EditorGUI.GetPropertyHeight(property, label, true);

        // 한글 이름표(툴팁은 그대로)로 칸을 그리고, [Range]·[Min]을 지킨다
        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            var content = new GUIContent(((FieldLabelAttribute)attribute).Text, label.tooltip);
            var range = fieldInfo.GetCustomAttribute<RangeAttribute>();
            if (range != null && property.propertyType == SerializedPropertyType.Float)
            {
                EditorGUI.Slider(position, property, range.min, range.max, content);
                return;
            }

            EditorGUI.PropertyField(position, property, content, true);

            var min = fieldInfo.GetCustomAttribute<MinAttribute>();
            if (min == null) return;
            if (property.propertyType == SerializedPropertyType.Float && property.floatValue < min.min) property.floatValue = min.min;
            if (property.propertyType == SerializedPropertyType.Integer && property.intValue < (int)min.min) property.intValue = (int)min.min;
        }
    }

    // [AnimTrigger] 칸: 글자 칸 + [목록] 단추. 단추를 누르면 05.Animation 애니메이터들의 트리거를 '애니메이터/트리거 (→ 들어가는 상태)'로 보여 준다
    [CustomPropertyDrawer(typeof(AnimTriggerAttribute))]
    public class AnimTriggerDrawer : PropertyDrawer
    {
        private const string AnimatorFolder = "Assets/05.Animation";
        private const float ButtonWidth = 46f;

        // 트리거 이름 옆에 붙일 한글 설명 (2026-12-11 사용자 "한글로 옆에 살짝 더"). 애니메이터가 달라도 이름이 같으면 같은 뜻.
        // 애니메이터에 트리거를 새로 만들면 목록엔 바로 뜨고, 여기 한 줄 넣으면 설명도 붙는다
        private static readonly Dictionary<string, string> Korean = new()
        {
            { "AttackTrigger", "기본 공격 1타" },
            { "Attack02Trigger", "기본 공격 2타" },
            { "Attack03Trigger", "기본 공격 3타" },
            { "Attack04Trigger", "기본 공격 4타" },
            { "AimLoadTrigger", "활 시위 당기기" },
            { "AimReleaseTrigger", "활 시위 놓기 (발사)" },
            { "BowShotTrigger", "활 빠른 사격" },
            { "ChargeHoldTrigger", "기 모으기 (자세 유지)" },
            { "HeavySlamTrigger", "강하게 내려찍기" },
            { "LeapSlamTrigger", "도약 내려찍기" },
            { "SkillRaiseTrigger", "무기 치켜들기 (자세 유지)" },
            { "SkillSlamTrigger", "치켜든 무기 내려치기" },
            { "DodgeTrigger", "구르기" },
            { "HitTrigger", "맞음 (움찔)" },
            { "DeathTrigger", "죽음 (쓰러지는 동작)" },
            { "DeadPoseTrigger", "바로 쓰러진 자세" },
            { "JumpTrigger", "점프 시작" },
            { "FallTrigger", "떨어지는 중 (공중)" },
            { "LandTrigger", "착지" },
        };

        // 트리거의 한글 이름. 설명이 없으면 영문 이름 그대로 (미리보기 기록에서 쓴다)
        internal static string NameOf(string trigger) => Korean.TryGetValue(trigger, out var name) ? name : trigger;

        // 글자 칸과 [목록] 단추를 그린다
        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            var content = new GUIContent(((AnimTriggerAttribute)attribute).Text, label.tooltip);
            var field = new Rect(position.x, position.y, position.width - ButtonWidth - 2f, position.height);
            var button = new Rect(field.xMax + 2f, position.y, ButtonWidth, position.height);
            EditorGUI.PropertyField(field, property, content);
            if (GUI.Button(button, "목록")) ShowMenu(property);
        }

        // 트리거 목록 메뉴를 띄운다. 고르면 칸에 그 이름을 넣는다
        private static void ShowMenu(SerializedProperty property)
        {
            var menu = new GenericMenu();
            var so = property.serializedObject;
            string path = property.propertyPath;
            string current = property.stringValue;
            int count = 0;
            foreach (var (controller, trigger, state) in Triggers())
            {
                string korean = Korean.TryGetValue(trigger, out var k) ? $"  —  {k}" : "";
                string text = state != null ? $"{controller}/{trigger}{korean}   (→ {state.Trim()})" : $"{controller}/{trigger}{korean}";
                menu.AddItem(new GUIContent(text), trigger == current, () =>
                {
                    so.Update();
                    so.FindProperty(path).stringValue = trigger;
                    so.ApplyModifiedProperties();
                });
                count++;
            }
            if (count == 0) menu.AddDisabledItem(new GUIContent($"{AnimatorFolder}에 동작 목록을 읽을 애니메이터가 없습니다"));
            menu.ShowAsContext();
        }

        // 05.Animation의 애니메이터마다 트리거 매개변수와, 그 트리거로 들어가는 첫 상태 이름
        private static IEnumerable<(string controller, string trigger, string state)> Triggers()
        {
            foreach (var guid in AssetDatabase.FindAssets("t:AnimatorController", new[] { AnimatorFolder }))
            {
                var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(AssetDatabase.GUIDToAssetPath(guid));
                if (controller == null) continue;
                foreach (var p in controller.parameters.Where(p => p.type == AnimatorControllerParameterType.Trigger).OrderBy(p => p.name))
                    yield return (controller.name, p.name, DestinationOf(controller, p.name));
            }
        }

        // trigger 조건이 걸린 전이(아무 상태에서·다른 상태에서)의 도착 상태 이름. 없으면 null
        private static string DestinationOf(AnimatorController controller, string trigger)
        {
            foreach (var layer in controller.layers)
            {
                var machine = layer.stateMachine;
                var transitions = machine.anyStateTransitions.Cast<AnimatorTransitionBase>()
                    .Concat(SkillPreviewView.AllStates(machine).SelectMany(s => s.state.transitions));
                foreach (var tr in transitions)
                    if (tr.destinationState != null && tr.conditions.Any(c => c.parameter == trigger))
                        return tr.destinationState.name;
            }
            return null;
        }
    }
}
