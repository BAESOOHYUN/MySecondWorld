namespace MySecondWorld.Foundation
{
    // 포션으로 회복할 수 있는 대상. 서버에서만 호출한다.
    public interface IHealable
    {
        // 회복에 성공하면 true, 죽었거나 HP가 가득 차 있으면 false
        bool TryHeal(float amount);
    }
}