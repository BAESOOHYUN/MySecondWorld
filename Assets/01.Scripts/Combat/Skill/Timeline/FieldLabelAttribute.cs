using UnityEngine;

namespace MySecondWorld.Combat
{
    // 칸에 한글 이름표를 붙인다 (2026-12-11 툴 재정비: "영어만 봐서는 어렵다"). 스킬 툴과 인스펙터 모두.
    // 그리는 쪽은 Editor의 FieldLabelDrawer — [Min]·[Range]도 그쪽이 같이 지킨다. 목록(배열)에는 붙이지 않는다(항목마다 같은 이름이 붙어서)
    public class FieldLabelAttribute : PropertyAttribute
    {
        public string Text { get; }

        // text: 칸 이름
        public FieldLabelAttribute(string text) => Text = text;
    }

    // 애니 트리거 칸: 글자로 직접 쓰거나, 프로젝트 애니메이터(05.Animation)의 트리거 목록에서 고른다 (2026-12-11 사용자 제안).
    // 목록은 열 때마다 애니메이터에서 새로 읽어서, 애니메이터에 트리거를 새로 만들면 바로 보인다
    public class AnimTriggerAttribute : PropertyAttribute
    {
        public string Text { get; }

        // text: 칸 이름
        public AnimTriggerAttribute(string text) => Text = text;
    }
}
