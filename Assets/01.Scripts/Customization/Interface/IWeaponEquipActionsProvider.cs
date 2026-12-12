using MySecondWorld.Inventory;

namespace MySecondWorld.Customization
{
    // NetworkWeaponEquip(MySecondWorld.Network.Gameplay 어셈블리)이 구현한다.
    // IInventoryActionsProvider와 동일한 이유(Network.Gameplay → Customization 역참조 및
    // Combat → Network.Gameplay 역참조 방지)로 인터페이스를 분리했다.
    public interface IWeaponEquipActionsProvider
    {
        void EquipMainHand(int weaponDbKey, int slotIndex); // 어느 칸의 무기인지 함께 전달
        void UnequipMainHand();
        void EquipNextWeapon(); // 가방의 다음 종류 무기로 바꿔 든다 (검 → 활 → 마법)
        int CurrentMainHandDbKey { get; }
        int CurrentMainHandInventorySlotIndex { get; } 
        event System.Action OnMainHandEquipChanged; // 장착/해제 시 발행 — InventoryUI가 버튼 라벨 갱신용으로 구독
        event System.Action<WeaponCategory> OnMainHandVisualApplied;

        // 전투(Combat)에서 필요한 2가지
        WeaponCategory GetMainHandCategory();
        float GetMainHandAttack();
    }
}