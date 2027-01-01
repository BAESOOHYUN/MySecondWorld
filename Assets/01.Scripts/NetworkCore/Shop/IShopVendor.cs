using System.Collections.Generic;
using Cleverous.VaultInventory;

namespace MySecondWorld.Network
{
    // 상점 NPC(NPCInteractable)와 서버 상점 로직(NetworkInventoryActions)을 연결하는 공용 인터페이스.
    // Network.Gameplay가 AI를 참조하므로 AI가 역으로 Network.Gameplay를 참조하지 않도록 Network.Core에 둔다.
    public interface IShopVendor
    {
        IReadOnlyList<RootItem> ShopCatalog { get; }
        string VendorNpcKey { get; }   // 이 상점 NPC의 기억 저장 키
    }
}