using MySecondWorld.Inventory.Items;
using System.Collections.Generic;

namespace MySecondWorld.Customization
{
    using Inventory = Cleverous.VaultInventory.Inventory;
    // 로컬 플레이어의 Inventory 참조를 들고 있는 루트 스코프 싱글톤.
    // CharacterCustomizeUI(ProjectLifetimeScope)는 PlayerScope의 Inventory를 직접 주입받을 수 없어서(부모→자식 참조 불가),
    // 이 클래스를 부모 쪽에 "빈 상자"로 미리 등록해두고, 캐릭터가 스폰되면
    // 자식 쪽 컴포넌트들이 각자 자기 발로 이 상자를 찾아와 내용물을 채운다. 채워지는 건 세 가지:
    //   1) NetworkCharacterAppearance.OnStartLocalPlayer() → SetInventory(_inventory)
    //      : Inventory 원본 참조 (IsOwned 체크, InventoryUI 슬롯 조회용)
    //   2) NetworkInventoryActions.OnStartLocalPlayer() → SetInventoryActions(this)
    //      : 버리기/거래/골드 Command 진입점(IInventoryActionsProvider)
    //   3) NetworkWeaponEquip.OnStartLocalPlayer() → SetWeaponActions(this)
    //      : 무기 장착/해제 진입점(IWeaponEquipActionsProvider)
    // CharacterCustomizeUI는 그 상자(LocalPlayerInventoryProvider)를 들고 있다가, 상자를 열어볼 때(IsOwned 호출 시점) 안에 든 게 있으면 쓴다
    public class LocalPlayerInventoryProvider
    {
        #region 필드

        private Inventory _inventory;
        private readonly HashSet<int> _unlockedItemKeys = new();

        #endregion

        #region 공개 프로퍼티 · 이벤트

        // InventoryUI/ShopUI가 슬롯 목록을 직접 순회하기 위해 필요
        public Inventory Inventory => _inventory;

        // InventoryUI/ShopUI가 Command(버리기/거래/소모품/골드)를 호출하기 위해 필요
        public IInventoryActionsProvider InventoryActions { get; private set; }

        // InventoryUI가 무기/액세서리 즉시 장착을 호출하기 위해 필요
        public IWeaponEquipActionsProvider WeaponActions { get; private set; }

        public event System.Action OnProvided; // 로컬 플레이어의 인벤토리/액션이 채워졌을 때

        #endregion

        #region 등록 (OnStartLocalPlayer에서 호출)

        public void SetInventory(Inventory inventory)
        {
            _inventory = inventory;
            OnProvided?.Invoke();
        }

        // NetworkInventoryActions가 OnStartLocalPlayer에서 채워준다.(SetInventory와 동일한 글루 패턴)
        // 컴포넌트 초기화 순서와 무관하게 InventoryUI가 골드 이벤트를 구독할 수 있게 OnProvided를 발행한다.
        public void SetInventoryActions(IInventoryActionsProvider actions)
        {
            InventoryActions = actions;
            OnProvided?.Invoke();
        }

        // NetworkWeaponEquip이 OnStartLocalPlayer에서 채워준다.(SetInventoryActions와 동일한 글루 패턴)
        public void SetWeaponActions(IWeaponEquipActionsProvider actions)
        {
            WeaponActions = actions;
            OnProvided?.Invoke();
        }

        #endregion

        #region 보유 · 도감 조회

        // 지금 인벤에 가지고 있음?
        public bool IsOwned(EquipmentItem requiredItem)
        {
            if (requiredItem == null) return true; // 요구 아이템 없음 = 무료 착용
            return _inventory != null && _inventory.Contains(requiredItem, 1);
        }

        // 서버가 보낸 해금 목록으로 통째로 교체
        public void SetUnlockedKeys(int[] keys)
        {
            _unlockedItemKeys.Clear();
            if (keys == null) return;
            foreach (var key in keys) _unlockedItemKeys.Add(key);
        }

        // "한 번이라도 가져 본 적 있나". 지금 갖고 있으면 서버 목록이 아직 안 왔어도 true
        public bool WasEverOwned(EquipmentItem requiredItem)
        {
            if (requiredItem == null) return true;   // 요구 아이템 없음 = 무료
            return IsOwned(requiredItem) || _unlockedItemKeys.Contains(requiredItem.GetDbKey());
        }

        #endregion
    }
}