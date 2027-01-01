using UnityEngine;
using Mirror;
using Cleverous.VaultInventory;
using Cleverous.VaultSystem;
using MySecondWorld.Save;
using MySecondWorld.Customization;
using MySecondWorld.Foundation;
using MySecondWorld.Inventory;

namespace MySecondWorld.Network
{
    using Inventory = Cleverous.VaultInventory.Inventory;

    // 세이브로 캐릭터를 되살리는 부분. 파일은 여기서 읽지 않고, 접속 때 읽어 둔 것을 받아 쓴다
    public partial class ServerPlayerPersistenceService
    {
        #region 복원

        // 캐릭터를 네트워크에 등록하기 '전'에 부른다 — 첫 스폰 메시지에 외형이 담겨 나가야 해서
        public void RestoreAppearance(GameObject player, SaveData saved)
        {
            if (saved.hasAppearance && player.TryGetComponent(out NetworkCharacterAppearance appearance))
                appearance.ServerRestoreAppearance(saved.appearance);
        }

        // 캐릭터가 등록된 '뒤'에 부른다. 순서를 바꾸지 말 것
        public void RestoreAll(NetworkConnectionToClient conn, SaveData saved)
        {
            RestoreInventory(conn, saved);
            RestoreEquippedPartSlots(conn, saved); // 인벤토리가 채워진 뒤여야 칸 번호 번역이 맞는다
            RestoreUnlockedKeys(conn, saved);      // 도감을 복원한다.
            RestorePlayerHP(conn, saved);          // HP를 복원한다.
        }

        // 세이브로 인벤토리와 골드를 채움
        private void RestoreInventory(NetworkConnectionToClient conn, SaveData saved)
        {
            int migratedGold = 0;

            // ① 인벤토리를 얻는다 (저장 때와 같은 방식)
            var inventory = conn.GetPlayerComponent<Inventory>();

            // ② 인벤토리 기록이 있으면 슬롯을 한 칸씩 돌며 아이템을 다시 넣는다
            if (inventory != null && saved.inventorySlots != null)
            {
                foreach (var slot in saved.inventorySlots)
                {
                    if (slot.dbKey == -1 || slot.count <= 0) continue;        // 빈 슬롯
                    if (Vault.Get(slot.dbKey) is not RootItem item) continue; // 아이템 데이터가 없어졌으면 건너뜀

                    // 옛 세이브에 가방 칸으로 들어 있던 재화(동전)는 가방에 넣지 않고 골드 숫자로 이관
                    if (IsCurrency(item))
                    {
                        migratedGold += slot.count;
                        continue;
                    }

                    inventory.DoAdd(new RootItemStack(item, slot.count));
                }

                var equip = conn.GetPlayerComponent<NetworkWeaponEquip>();
                if (equip != null)
                {
                    // 저장했던 칸에 그 무기가 그대로 있으면 그 칸에, 아니면(옛 세이브 등) 같은 무기가 든 첫 칸에 장착한다.
                    int slot = ToRestoredSlotIndex(saved.inventorySlots, saved.mainHandInventorySlotIndex);
                    if (!equip.ServerTryEquipMainHand(saved.mainHandDbKey, slot))
                        equip.ServerTryEquipMainHand(saved.mainHandDbKey, -1); // 세이브에는 칸 -1(없음/모름)이면 처음 발견한 칸에 장착
                }
            }

            conn.GetPlayerComponent<NetworkInventoryActions>()?.ServerSetGold(saved.gold + migratedGold);
        }

        // 세이브의 파츠별 장착 칸 번호를 서버에 되살리고, 그 클라이언트에게도 알려 준다
        private void RestoreEquippedPartSlots(NetworkConnectionToClient conn, SaveData saved)
        {
            var appearance = conn.GetPlayerComponent<NetworkCharacterAppearance>();
            if (appearance == null) return;

            // 옛 세이브(칸 번호 필드가 없음)이거나 인벤토리를 저장한 적이 없으면 아무것도 안 한다
            if (saved.equippedPartSlots == null || saved.inventorySlots == null) return;

            // 저장 때의 칸 번호를 복원 후의 칸 번호로 번역한다. (왜 필요한지는 ToRestoredSlotIndex 주석 참고)
            var savedSlots = saved.equippedPartSlots;        // 세이브 파일에서 읽은 값, 저장할 때의 가방 배치
            var restored = new int[savedSlots.Length];       // savedSlots를 번역한 값, 지금 다시 채운 가방 배치
            for (int i = 0; i < savedSlots.Length; i++)
                restored[i] = ToRestoredSlotIndex(saved.inventorySlots, savedSlots[i]);

            appearance.ServerRestoreEquippedPartSlots(restored); // 서버가 기억해 둔다 (다음 저장 때 쓴다)
            appearance.ServerSendEquippedPartSlots();            // 이 클라이언트에게도 알려 준다 (인벤토리 표시용)
        }

        // (도감) 세이브의 해금 목록을 서버 기억에 합친다. 옛 세이브는 RestoreInventory의 DoAdd가 채워 준다
        private void RestoreUnlockedKeys(NetworkConnectionToClient conn, SaveData saved)
        {
            conn.GetPlayerComponent<NetworkCharacterAppearance>()?.
                ServerRestoreUnlockedKeys(saved.unlockedItemDbKeys);// null(옛 세이브)이면 함수가 알아서 건너뜀
        }

        private void RestorePlayerHP(NetworkConnectionToClient conn, SaveData saved)
        {
            if (conn.identity == null || !conn.identity.TryGetComponent(out ISavableHealth health)) return;
            if (!saved.hasPlayerHP) return; // HP 기록 없음 → 풀피 유지
            health.RestoreHP(saved.playerHP);
        }

        // 옛 세이브의 재화(동전) 아이템 판별 — RestoreInventory와 ToRestoredSlotIndex가 같은 기준으로 건너뛴다
        private static bool IsCurrency(RootItem item) => (item.Tags & ItemCategory.Currency) != 0;

        // 저장할 때의 칸 번호를 복원 후의 칸 번호로 바꾼다.(-1은 그대로 -1)
        // 복원은 빈 칸을 건너뛰고 앞에서부터 채우므로, 새 번호 = 저장 칸 앞에 있던 "실제로 채워진 칸"의 개수.
        //
        // 예) 도끼B(저장 4번 칸)를 장착한 채 저장했다면
        //     저장:  0=도끼A  1=빈칸  2=활  3=빈칸  4=도끼B
        //     복원:  0=도끼A  1=활  2=도끼B          ← 빈 칸이 사라져 앞으로 당겨짐
        //     0~3번을 훑으며 채워진 칸(도끼A, 활)만 세면 2 → 도끼B의 새 번호
        private static int ToRestoredSlotIndex(InventorySlotSave[] savedSlots, int savedIndex)
        {
            if (savedSlots == null || savedIndex < 0 || savedIndex >= savedSlots.Length) return -1; // -1은 "칸 없음/모름"이라 그대로 -1

            int restored = 0;
            for (int i = 0; i < savedIndex; i++)
            {
                var s = savedSlots[i];
                if (s.dbKey == -1 || s.count <= 0) continue; // 빈 칸. RestoreInventory가 건너뛰는 칸과 같은 조건
                if (Vault.Get(s.dbKey) is not RootItem item) continue; // 저장된 아이템 정의가 지금은 없어진 경우
                if (IsCurrency(item)) continue;                        // RestoreInventory가 골드로 이관하며 건너뛴 칸

                restored++;
            }
            return restored;
        }

        #endregion
    }
}
