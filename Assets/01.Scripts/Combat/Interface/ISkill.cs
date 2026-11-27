using Cysharp.Threading.Tasks;

namespace MySecondWorld.Combat
{
    // 축4 — "스킬 하나를 실행한다"는 계약.
    // 단일 스킬(SkillDefinition)이 구현한다.
    // 콤보(ComboDefinition)는 구현하지 않고, 입력마다 다음에 실행할 SkillDefinition을 골라 돌려준다.
    public interface ISkill
    {
        UniTask Execute(SkillContext ctx);
    }
}