using UnityEngine;
using UnityEngine.SceneManagement;
using Mirror;
using VContainer;
using Cleverous.VaultSystem;
using Cleverous.VaultInventory;
using MySecondWorld.Customization;
using MySecondWorld.Inventory.Items;
using MySecondWorld.Foundation;

namespace MySecondWorld.Network
{
    using RootItem = Cleverous.VaultInventory.RootItem;
    using Inventory = Cleverous.VaultInventory.Inventory;

    // 인벤토리 UI/상점/퀘스트 보상이 사용하는 서버 Command 모음.
    // NetworkWeaponEquip/NetworkCharacterAppearance와 마찬가지로
    // Inventory와 같은 GameObject(플레이어 프리팹)에 부착한다.
    // 영역은 기능별로 나누고, 각 영역은 진입점 → Command → 서버 헬퍼 순서(부르는 쪽이 위)로 둔다.
    // UI는 인터페이스의 public 메서드만 부르고, [Command] 호출은 그 안에서 감싼다.
    [RequireComponent(typeof(Inventory))]
    public class NetworkInventoryActions : NetworkBehaviour, IInventoryActionsProvider
    {
        #region 필드

        [SerializeField] private GameObject _floorItemPrefab; // 버리기 시 바닥에 스폰할 순수 프리팹 (스크립트는 FloorItemFactory가 스폰 시점에 부착)

        [Header("상점 거래")]
        [Tooltip("구매·판매의 대가(통화) 아이템. ShopUI의 Cost Item과 같은 에셋을 연결한다")]
        [SerializeField] private RootItem _currencyItem;

        // 상점 NPC 근접 구역(ProximityZone) 반경 3 + 플레이어 콜라이더 반경·위치 지연 여유.
        // 구역을 키우면 이 값도 같이 키워야 한다 (프리팹의 ProximityZone 반경과 연동되지 않음)
        private const float MaxShopDistance = 5.0f;
        private LocalPlayerInventoryProvider _localInventoryProvider;
        private Inventory _inventory;
        private IUseInventory _useInventory;

        #endregion

        #region 생명주기

        [Inject]
        public void Construct(
            LocalPlayerInventoryProvider localInventoryProvider)
        {
            // ProjectLifetimeScope가 초기화될 때 딱 한 번, LocalPlayerInventoryProvider가 DI 컨테이너에 "빈 상자"로 등록된다.
            // 로그인 후 Mirror가 캐릭터 프리팹을 Instantiate할 때마다 PlayerScope(자식)가 초기화되면서
            // 이 Construct가 호출되고, 그 "빈 상자"가 주입되어 들어온다.
            _localInventoryProvider = localInventoryProvider;
        }

        private void Awake()
        {
            _inventory = GetComponent<Inventory>();
            _useInventory = GetComponent<IUseInventory>(); // NetworkCharacterAppearance가 같은 오브젝트에서 구현 중
        }

        public override void OnStartLocalPlayer()
        {
            base.OnStartLocalPlayer();
            _localInventoryProvider.SetActions(this); // 로컬 플레이어일 때만 UI가 쓸 수 있게 "빈 상자"에 자기 자신을 채운다
        }

        #endregion

        #region 아이템 버리기

        private bool IsOwnerDown() => TryGetComponent(out IRevivable me) && me.IsDown;

        public void DiscardItem(int slotIndex) => CmdDiscardItem(slotIndex);

        // 아이템 삭제 + 바닥에 스폰. slotIndex는 버릴 인벤토리 칸 번호.
        [Command]
        private void CmdDiscardItem(int slotIndex)
        {
            if (_inventory == null || IsOwnerDown()) return;
            if (slotIndex < 0 || slotIndex >= _inventory.MaxSlots) return; // 조작된 인덱스 방어
            var stack = _inventory.Get(slotIndex);
            if (stack?.Source == null) return; // 빈 슬롯 방어
            if (_floorItemPrefab == null)
            {
                Debug.LogWarning("[NetworkInventoryActions] _floorItemPrefab이 연결되지 않아 버리기를 취소합니다.");
                return;
            }

            var item = stack.Source;
            int stackSize = stack.StackSize;

            // 인벤토리에서 빼기 전에 먼저 스폰 성공 여부부터 확인 — 실패 시 아이템이 증발하는 것 방지
            var floorItem = FloorItemFactory.Create(_floorItemPrefab, transform.position, Quaternion.identity);
            if (floorItem == null) return; // 프리팹 구성 오류 — FloorItemFactory가 이미 에러 로그를 남김
            floorItem.Initialize(item, stackSize);

            // 전량 버리기(간단 구현 — 부분 버리기는 범위 밖)
            _inventory.DoTake(slotIndex, stack.StackSize);

            // 버린 칸이 장착한 칸이면 손에서도 내린다 — 안 그러면 인벤토리엔 없는데 계속 들고 있게 됨.
            // 장착한 칸만 보므로, 같은 무기가 다른 칸에 있어도 그쪽으로 옮겨 가지 않고 해제된다.
            if (TryGetComponent(out NetworkWeaponEquip weaponEquip))
                weaponEquip.ServerValidateMainHand();
            if (TryGetComponent(out NetworkCharacterAppearance appearance))
                appearance.ServerReleaseEmptiedParts();   // 버린 칸이 입은 칸이면 파츠를 벗긴다

            CompactInventory(); // 버려서 생긴 빈 칸을 메운다

            // 런타임 스폰 오브젝트는 GameNetworkManager의 자동 matchId 세팅을 안 거치므로 직접 복사
            if (TryGetComponent(out NetworkMatch myMatch) && floorItem.TryGetComponent(out NetworkMatch floorMatch))
                floorMatch.matchId = myMatch.matchId;

            // Instantiate는 기본적으로 Active Scene에 생성하므로, 플레이어와 같은 씬(FieldScene 등)으로 옮겨줌
            SceneManager.MoveGameObjectToScene(floorItem.gameObject, gameObject.scene);
            NetworkServer.Spawn(floorItem.gameObject);
        }

        #endregion

        #region 상점 거래

        public void BuyItem(int itemDbKey, int quantity, uint shopNetId) => CmdBuyItem(itemDbKey, quantity, shopNetId);
        public void SellItem(int slotIndex, uint shopNetId) => CmdSellItem(slotIndex, shopNetId);

        // 구매: 코인 quantity개를 내고 아이템 quantity개를 받는다
        [Command]
        private void CmdBuyItem(int itemDbKey, int quantity, uint shopNetId)
        {
            if (_inventory == null || !TryGetShop(shopNetId, out var vendor)) return;
            if (Vault.Get(itemDbKey) is not RootItem item) return;
            if (!SellsItem(vendor, item)) { Debug.LogWarning("[Trade] 거부: 이 상점이 안 파는 물건"); return; }
            if (quantity < 1 || quantity > item.MaxStackSize) return;   // 한 번에 한 묶음까지
            if (CountOf(_currencyItem) < quantity) return;              // 코인 부족

            // 다 안 들어가면 들어간 만큼 되돌리고 거부
            int leftover = _inventory.DoAdd(new RootItemStack(item, quantity));
            if (leftover > 0)
            {
                if (leftover < quantity) _inventory.DoTake(item, quantity - leftover);
                return;
            }

            _inventory.DoTake(_currencyItem, quantity);
            CompactInventory();   // 코인 칸이 비었으면 메운다
        }

        // 판매: 지정한 칸의 아이템 1개를 내고 코인 1개를 받는다
        [Command]
        private void CmdSellItem(int slotIndex, uint shopNetId)
        {
            if (_inventory == null || !TryGetShop(shopNetId, out var vendor)) return;
            if (slotIndex < 0 || slotIndex >= _inventory.MaxSlots) return;
            var item = _inventory.Get(slotIndex)?.Source;
            if (item == null || item == _currencyItem) return;   // 빈 칸과 코인은 못 판다

            if (_inventory.DoAdd(new RootItemStack(_currencyItem, 1)) > 0) return; // 코인 넣을 자리 없음
            _inventory.DoTake(slotIndex, 1);

            // 판 칸이 장착한 칸이면 해제. 반드시 CompactInventory보다 먼저
            // CompactInventory을 먼저 하면 다음 복사본이 빈 칸을 가려 해제가 안 된다
            if (TryGetComponent(out NetworkWeaponEquip weaponEquip))
                weaponEquip.ServerValidateMainHand();
            if (TryGetComponent(out NetworkCharacterAppearance appearance))
                appearance.ServerReleaseEmptiedParts();

            CompactInventory(); // 판 칸이 비었으면 빈 칸을 메운다
        }

        // 상점이 맞고 가까이 있는지 확인한다. 어긋나면 서버 로그에 사유를 남긴다
        [Server]
        private bool TryGetShop(uint shopNetId, out IShopVendor vendor)
        {
            vendor = null;
            if (_currencyItem == null)
            { Debug.LogError("[Trade] _currencyItem 미연결 — 모든 거래 거부"); return false; }
            if (!ShopVendor.TryFind(shopNetId, out vendor, out var shop))
            { Debug.LogWarning($"[Trade] 거부: 상점이 아님 netId={shopNetId}"); return false; }
            if ((shop.position - transform.position).sqrMagnitude > MaxShopDistance * MaxShopDistance)
            { Debug.LogWarning($"[Trade] 거부: 상점과 너무 멂 netId={shopNetId}"); return false; }
            if (shop.TryGetComponent(out IRevivable shopOwner) && shopOwner.IsDown)
            { Debug.LogWarning($"[Trade] 거부: 상점 주인이 쓰러짐 netId={shopNetId}"); return false; }
            if (TryGetComponent(out IRevivable me) && me.IsDown)
            { Debug.LogWarning("[Trade] 거부: 거래하는 플레이어가 쓰러짐"); return false; }
            return true;
        }

        // 상점이 파는 물건인가 (서버는 NPCInteractable을 모르므로 IShopVendor로 읽는다)
        private static bool SellsItem(IShopVendor vendor, RootItem item)
        {
            var list = vendor.ShopCatalog;
            if (list == null) return false;
            foreach (var e in list)
            {
                if (e == null) continue;
                if (e == item) return true;
                if (e.GetDbKey() == item.GetDbKey()) return true; // 빌드에서 SO가 복제돼도 같은 아이템으로 본다
            }
            return false;
        }

        // 가방 전체에서 이 아이템의 개수를 센다
        [Server]
        private int CountOf(RootItem item)
        {
            int count = 0;
            for (int i = 0; i < _inventory.MaxSlots; i++)
            {
                var stack = _inventory.Get(i);
                if (stack?.Source == item) count += stack.StackSize;
            }
            return count;
        }

        #endregion

        #region 소모품 사용

        public void UseItem(int slotIndex) => CmdUseItem(slotIndex);
        public void UseHealItem() => CmdUseHealItem();

        // 소모품 사용. slotIndex는 사용할 인벤토리 칸 번호
        [Command]
        private void CmdUseItem(int slotIndex)
        {
            if (_inventory == null || _useInventory == null || IsOwnerDown()) return;
            if (slotIndex < 0 || slotIndex >= _inventory.MaxSlots) return; // 조작된 인덱스 방어
            var stack = _inventory.Get(slotIndex);
            if (stack?.Source is not ConsumableItem consumable) return;

            TryUseOn(consumable, gameObject);   // 무슨 일이 일어날지는 아이템이 안다
        }

        // 퀵슬롯: 가방의 첫 회복 아이템을 내가 먹는다
        [Command]
        private void CmdUseHealItem()
        {
            if (IsOwnerDown()) return;
            TryUseHealItemOn(gameObject); // 풀피·사망이면 소모 안 됨
        }

        // TODO: 다른 플레이어 살리기. 대상·거리 검사 후 TryUseReviveItemOn(상대) 호출
       
        // ── 다른 서버 컴포넌트가 부르는 함수 ──

        // 가방을 앞 칸부터 뒤져서, 회복 효과가 있는 첫 소모품을 target에게 쓴다

        [Server]
        public bool TryUseHealItemOn(GameObject target) => TryUseFirstOn<HealEffectSO>(target);
        [Server]
        public bool TryUseReviveItemOn(GameObject target) => TryUseFirstOn<ReviveEffectSO>(target);

        // ── 내부 공통 ──
        
        // 가방을 앞 칸부터 뒤져서, T 효과가 있는 첫 소모품을 target에게 쓴다
        private bool TryUseFirstOn<T>(GameObject target) where T : ItemEffectSO
        {
            if (_inventory == null || _useInventory == null) return false;
            for (int i = 0; i < _inventory.MaxSlots; i++)
            {
                if (_inventory.Get(i)?.Source is ConsumableItem consumable && consumable.HasEffect<T>())
                    return TryUseOn(consumable, target);
            }
            return false;
        }

        // 효과가 적용됐을 때만 소모한다
        [Server]
        private bool TryUseOn(ConsumableItem consumable, GameObject target)
        {
            // 내가 쓰러져 있으면 남에게는 아이템을 못 쓴다
            if (target != gameObject && TryGetComponent(out IRevivable me) && me.IsDown) return false;

            if (!consumable.TryApplyEffects(target)) return false;
            ConsumeOne(consumable);
            return true;
        }

        // 가방에서 1개 빼고 빈 칸을 메운다
        [Server]
        private void ConsumeOne(ConsumableItem consumable)
        {
            consumable.UseBegin(_useInventory);  // 플레이어 가방에서 1개 차감
            CompactInventory();                  // 버리기·판매처럼, 비게 된 칸을 앞으로 당긴다
        }

        #endregion

        #region 가방 정리 (공통)

        // 인벤토리의 빈 칸을 메워 아이템을 앞쪽으로 당긴다. 장착한 무기·파츠의 칸 번호도 같이 옮긴다.
        // 아이템의 순서는 바뀌지 않고, 빈 칸만 뒤로 밀려난다.
        [Server]
        private void CompactInventory()
        {
            if (_inventory == null) return;

            // 번역표: oldToNew[옛 칸] = 새 칸. 처음엔 "안 움직임"(자기 번호)으로 채운다
            int max = _inventory.MaxSlots;
            var oldToNew = new int[max];
            for (int i = 0; i < max; i++) oldToNew[i] = i;

            bool moved = false;
            int write = 0; // 다음에 채울 앞쪽 빈 칸 후보

            // read가 칸을 앞에서부터 훑고, write가 "채울 앞쪽 빈 칸"을 따라간다.
            // 아이템 순서는 유지되고 빈 칸만 뒤로 가게 된다.
            for (int read = 0; read < max; read++)
            {
                // 빈 칸은 옮길 게 없다
                if (_inventory.Get(read).Source == null) continue;
                // 앞쪽 첫 빈 칸 찾기
                while (write < read && _inventory.Get(write).Source != null) write++;
                // 앞에 빈 칸이 없다
                if (write >= read) continue;
                // 못 옮기면 그대로 둔다
                if (_inventory.DoMove(_inventory, _inventory, read, write) != 0) continue;
                // 옮긴 칸만 oldToNew에 새 번호를 기록
                oldToNew[read] = write;
                moved = true;
            }

            if (!moved) return; // 바뀐 게 없으면 무기·파츠에 알릴 것도 없다

            if (TryGetComponent(out NetworkWeaponEquip weaponEquip))
                weaponEquip.ServerRemapMainHandSlot(oldToNew);
            if (TryGetComponent(out NetworkCharacterAppearance appearance))
                appearance.ServerRemapEquippedPartSlots(oldToNew);
        }

        #endregion
    }
}
