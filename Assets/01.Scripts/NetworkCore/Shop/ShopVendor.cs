using UnityEngine;
using Mirror;

namespace MySecondWorld.Network
{
    public static class ShopVendor
    {
        // [클라] 상점 NPC 오브젝트의 netId. NetworkIdentity가 없으면 0
        // AI가 using Mirror 없이 netId만 조회할 수 있도록 감싼 헬퍼
        public static uint GetNetId(GameObject vendor)
            =>vendor.TryGetComponent(out NetworkIdentity id) ? id.netId : 0;
        
        // [서버] netId로 상점 NPC를 찾는다. 없거나 상점이 아니면 false (조작된 값 방어)
        public static bool TryFind(uint netId, out IShopVendor vendor, out Transform transform)
        {
            vendor = null;
            transform = null;
            // netId == 0은 "스폰 안 된 값"이라 먼저 거름.
            if (netId == 0 || !NetworkServer.spawned.TryGetValue(netId, out var identity))
                return false;

            vendor = identity.GetComponent<IShopVendor>();
            transform = identity.transform;
            return vendor != null;
        }
    }
}