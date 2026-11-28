namespace MySecondWorld.Foundation
{
    // 세이브에 HP를 담고 되돌리는 통로.
    // Network는 Combat을 참조할 수 없어서 PlayerHealthState를 이 인터페이스로 받는다
    public interface ISavableHealth
    {
        float CurrentHP { get; }
        void RestoreHP(float hp);
    }
}