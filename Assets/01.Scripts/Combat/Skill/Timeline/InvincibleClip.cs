namespace MySecondWorld.Combat
{
    // 무적 구간: 이 구간 동안은 피해도 피격 반응도 받지 않는다 (구르기, 넘어졌다 일어나기).
    [System.Serializable]
    [SkillClipInfo("무적", SkillClipRole.Window, Order = 1,
        Description = "이 동안은 맞아도 아무 일도 없습니다. 구르기에 씁니다.")]
    public class InvincibleClip : WindowClip { }
}
