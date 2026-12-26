namespace MySecondWorld.Customization
{
    // NetworkInventoryActions(MySecondWorld.Network.Gameplay 어셈블리)가 구현한다.
    // Customization → Network.Gameplay 역방향 참조를 피하려고 인터페이스로 분리했다
    // (Network.Gameplay가 이미 Customization을 참조하므로 반대 방향을 추가하면 순환 참조가 생김).
    public interface IInventoryActionsProvider
    {
        int Gold { get; }
        event System.Action<int> OnGoldChanged;

        // 서버가 상점 거래(구매·판매)를 거부했을 때 사유 문구를 로컬 클라이언트에 알린다
        event System.Action<string> OnTradeRejected;

        // slotIndex: 사용할 인벤토리 칸 번호
        void UseItem(int slotIndex);
     
        // 가방의 첫 회복 아이템을 내가 먹는다 (HUD 포션 버튼·Q 키)
        void UseHealItem();

        // slotIndex: 버릴 인벤토리 칸 번호
        void DiscardItem(int slotIndex);

        // 상점에서 사기. quantity: 살 개수
        void BuyItem(int itemDbKey, int quantity, uint shopNetId);

        // 상점에 팔기. slotIndex: 팔 칸, quantity: 팔 개수
        void SellItem(int slotIndex, int quantity, uint shopNetId);

        // 부활 아이템 사용 시도
        bool TryUseReviveItemOn(UnityEngine.GameObject target);
    }
}