using System;
using Mirror;
using MySecondWorld.Inventory.Items;

namespace MySecondWorld.UI
{
    using Inventory = Cleverous.VaultInventory.Inventory;

    // 내 가방에서 조건에 맞는 소모품 개수를 센다.
    // 버튼 표시용이고, 실제로 쓸 수 있는지는 서버가 다시 검사한다
    public static class LocalItemCounter
    {
        // public delegate bool Predicate<in T>(T obj);                      // T 하나를 받아서 bool을 돌려주는 함수의 타입
        // LocalItemCounter.Count(item => item.HasEffect<HealEffectSO>());   // match = "회복템이야?"
        // LocalItemCounter.Count(item => item.HasEffect<ReviveEffectSO>()); // match = "부활템이야?"
        public static int Count(Predicate<ConsumableItem> match) 
        {
            var player = NetworkClient.localPlayer;
            if (player == null || !player.TryGetComponent(out Inventory inventory)) return 0;

            int count = 0;
            for (int i = 0; i < inventory.MaxSlots; i++)
            {
                var stack = inventory.Get(i);
                if (stack?.Source is ConsumableItem item && match(item))
                    count += stack.StackSize; // 한 칸에 겹쳐 있는 수량까지 더한다
            }
            return count;
        }
    }
}
