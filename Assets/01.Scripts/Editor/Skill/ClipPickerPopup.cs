using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace MySecondWorld.Combat.EditorTools
{
    // '+ 클립 추가'를 누르면 뜨는 목록 (2026-12-12). 타임라인 줄과 같은 순서로 묶고, 항목에 마우스를 올리면 아래 설명창이 바뀐다.
    // 기본 메뉴(GenericMenu)는 설명을 띄울 수 없어서 따로 만들었다.
    internal class ClipPickerPopup : PopupWindowContent
    {
        private const float Width = 300f;
        private const float HeaderHeight = 22f;
        private const float RowHeight = 23f;
        private const float DescriptionHeight = 92f;
        private const string Guide = "마우스를 올리면 설명이 나옵니다.";

        private readonly List<(string label, Color color, List<Type> types)> _groups; // 줄 하나 = 묶음 하나
        private readonly Action<Type> _pick;

        public ClipPickerPopup(List<(string label, Color color, List<Type> types)> groups, Action<Type> pick)
        {
            _groups = groups;
            _pick = pick;
        }

        // 항목 수에 맞춘 창 크기
        public override Vector2 GetWindowSize()
        {
            float height = DescriptionHeight + 8f;
            foreach (var group in _groups) height += HeaderHeight + group.types.Count * RowHeight;
            return new Vector2(Width, height);
        }

        public override void OnGUI(Rect rect) { } // 화면은 OnOpen에서 UI Toolkit으로 만든다

        // 줄 이름 → 그 줄의 클립들, 맨 아래 설명창
        public override void OnOpen()
        {
            var root = editorWindow.rootVisualElement;
            var description = new Label(Guide)
            {
                style =
                {
                    height = DescriptionHeight, whiteSpace = WhiteSpace.Normal, fontSize = 11, marginTop = 4,
                    paddingLeft = 8, paddingRight = 8, paddingTop = 6,
                    borderTopWidth = 1, borderTopColor = new Color(0.5f, 0.5f, 0.5f, 0.6f),
                },
            };

            foreach (var (label, color, types) in _groups)
            {
                root.Add(new Label(label)
                {
                    style = { height = HeaderHeight, color = color, unityFontStyleAndWeight = FontStyle.Bold, paddingLeft = 6, unityTextAlign = TextAnchor.LowerLeft },
                });
                foreach (var type in types)
                {
                    var captured = type;
                    var row = new Button(() =>
                    {
                        _pick(captured);
                        editorWindow.Close();
                    }) { text = SkillTimelineView.NameOf(type) };
                    row.style.height = RowHeight - 3f;
                    row.style.unityTextAlign = TextAnchor.MiddleLeft;
                    row.style.paddingLeft = 14;
                    row.RegisterCallback<PointerEnterEvent>(_ => description.text = SkillTimelineView.DescriptionOf(captured));
                    row.RegisterCallback<PointerLeaveEvent>(_ => description.text = Guide);
                    root.Add(row);
                }
            }
            root.Add(description);
        }
    }
}
