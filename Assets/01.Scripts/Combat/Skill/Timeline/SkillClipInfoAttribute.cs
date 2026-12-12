using System;

namespace MySecondWorld.Combat
{
    // 클립의 역할 = 스킬 툴 타임라인의 줄 (2026-12-11 전투 개편 3단계 툴 재정비, 결정 S3-17).
    // 줄은 이 다섯 개로 고정한다 — 새 클립 종류가 생겨도 역할 하나를 고르면 되고 줄은 늘지 않는다.
    public enum SkillClipRole
    {
        Motion,       // 동작: 애니메이션·이동
        Hit,          // 타격: 누구를(타게팅) + 무엇을(효과) — 피해·피격 반응
        Spawn,        // 소환체: 화살·마법탄·하늘에서 떨어지는 것
        Presentation, // 연출: VFX·SFX·바닥 표시(예고 장판) — 보여주기만
        Window,       // 구간: 슈퍼아머·무적·캔슬 가능
    }

    // 클립 클래스에 붙여 스킬 툴에 보일 한글 이름과 역할(줄)을 정한다. 안 붙인 클립은 툴이 '연출'(보여주기 전용이면) 또는 '타격' 줄에 둔다
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class SkillClipInfoAttribute : Attribute
    {
        public string Name { get; }
        public SkillClipRole Role { get; }
        public string Description { get; set; } = ""; // 툴에서 마우스를 올리면 보이는 설명
        public int Order { get; set; }                // '+ 클립 추가' 목록에서 같은 줄 안의 순서 (작을수록 위)

        // name: 툴에 보일 이름, role: 들어갈 줄
        public SkillClipInfoAttribute(string name, SkillClipRole role)
        {
            Name = name;
            Role = role;
        }
    }
}
