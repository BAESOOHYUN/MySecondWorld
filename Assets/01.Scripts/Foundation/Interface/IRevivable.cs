namespace MySecondWorld.Foundation
{
    // 부활시킬 수 있는 대상. 서버에서만 호출한다.
    public interface IRevivable
    {
        bool IsDown { get; }  // HP가 바닥나 쓰러졌는가 (사망 모션 중 포함)
        bool TryRevive(); // 쓰러져 있어서 살렸으면 true
    }
}