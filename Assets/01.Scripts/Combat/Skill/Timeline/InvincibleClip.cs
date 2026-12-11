namespace MySecondWorld.Combat
{
    // 무적 구간: 이 구간 동안은 피해도 피격 반응도 받지 않는다 (구르기, 넘어졌다 일어나기).
    [System.Serializable]
    [SkillClipInfo("무적", SkillClipRole.Window)]
    public class InvincibleClip : WindowClip { }
}
