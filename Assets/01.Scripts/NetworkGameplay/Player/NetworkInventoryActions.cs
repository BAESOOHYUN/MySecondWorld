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
        #region 상수

        // 상점 NPC 근접 구역(ProximityZone) 반경 3 + 플레이어 콜라이더 반경·위치 지연 여유.
        // 구역을 키우면 이 값도 같이 키워야 한다 (프리팹의 ProximityZone 반경과 연동되지 않음)
        private const float MaxShopDistance = 5.0f;

        // TODO: 아이템별 가격 도입 시 item.Value로 교체
        private const int UnitBuyPrice = 1;
        private const int UnitSellPrice = 1;

        #endregion

        #region 필드

        [SerializeField] private GameObject _floorItemPrefab; // 버리기 시 바닥에 스폰할 순수 프리팹 (스크립트는 FloorItemFactory가 스폰 시점에 부착)

        [SyncVar(hook = nameof(HandleGoldChanged))]
        private int _gold;

        private LocalPlayerInventoryProvider _localInventoryProvider;
        private Inventory _inventory;
        private IUseInventory _useInventory;

        #endregion

        #region 공개 프로퍼티 · 이벤트

        public int Gold => _gold;
        public event System.Action<int> OnGoldChanged;
        public event System.Action<string> OnTradeRejected;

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
            _localInventoryProvider.SetInventoryActions(this); // 로컬 플레이어일 때만 UI가 쓸 수 있게 "빈 상자"에 자기 자신을 채운다
        }

        #endregion

        #region 아이템 버리기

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
            ServerPlayerPersistenceService.TrySaveImmediate(connectionToClient, "아이템 버리기");
        }

        private bool IsOwnerDown() => TryGetComponent(out IRevivable me) && me.IsDown;

        #endregion

        #region 상점 거래

        public void BuyItem(int itemDbKey, int quantity, uint shopNetId) => CmdBuyItem(itemDbKey, quantity, shopNetId);
        public void SellItem(int slotIndex, int quantity, uint shopNetId) => CmdSellItem(slotIndex, quantity, shopNetId);

        // 구매: 아이템을 최대 quantity개까지 넣고, 실제로 들어간 개수(added)만큼만 골드를 차감한다
        // 실제로 가방에 들어간 개수(added = quantity - leftover)만큼만 골드를 차감하면 위 칸부터 99, 99까지 채워지고 남는 수량은 자동으로 미결제(반품) 처리
        // 예) [97, 96] (빈 칸 0)에서 10개 구매 → DoAdd(10)이 위부터 [99, 99]로 채우고 leftover = 5 반환 → added = 5 → 5골드만 차감되고 나머지 5개는 반품!
        [Command]
        private void CmdBuyItem(int itemDbKey, int quantity, uint shopNetId)
        {
            if (_inventory == null || !TryGetShop(shopNetId, out var vendor)) return;
            if (Vault.Get(itemDbKey) is not RootItem item)
            {
                RejectTrade($"알 수 없는 아이템 key={itemDbKey}", "구매할 수 없는 아이템입니다.");
                return;
            }
            if (!SellsItem(vendor, item))
            {
                RejectTrade($"이 상점이 안 파는 물건 key={itemDbKey}", "이 상점에서 판매하지 않는 아이템입니다.");
                return;
            }
            if (quantity < 1 || quantity > item.MaxStackSize)
            {
                RejectTrade($"잘못된 구매 수량 quantity={quantity}", "올바르지 않은 구매 수량입니다.");
                return;
            }

            // 지금 골드로 최대 몇 개까지 살 수 있는지 검사 (1개도 못 사면 거부)
            int maxAffordable = _gold / UnitBuyPrice;
            if (maxAffordable < 1)
            {
                RejectTrade($"골드 부족 gold={_gold}", "골드가 부족합니다.");
                return;
            }
            int buyCount = Mathf.Min(quantity, maxAffordable);

            int leftover = _inventory.DoAdd(new RootItemStack(item, buyCount));
            if (leftover < 0)
            {
                RejectTrade("인벤토리 미초기화", "가방 정보를 불러오지 못해 구매할 수 없습니다.");
                return;
            }

            int added = buyCount - leftover;
            if (added <= 0)
            {
                RejectTrade("가방 가득 참", "가방이 가득 차서 구매할 수 없습니다.\n가방을 비운 뒤 다시 시도하세요.");
                return;
            }

            ServerTrySpendGold(UnitBuyPrice * added); // 실제 들어간 개수만큼만 차감

            // 순서 중요! 호감도를 먼저 올리고 저장해야 바뀐 값이 같은 저장에 담긴다.
            ServerNpcMemoryService.TryNotifyShopPurchase(connectionToClient, vendor.VendorNpcKey); // 구매 호감도 +1
            ServerPlayerPersistenceService.TrySaveImmediate(connectionToClient, "상점 구매");
        }

        // 판매: 지정한 칸의 아이템을 최대 quantity개 내고 판매가(UnitSellPrice)만큼 골드를 받는다
        [Command]
        private void CmdSellItem(int slotIndex, int quantity, uint shopNetId)
        {
            if (_inventory == null || !TryGetShop(shopNetId, out var vendor)) return;
            if (slotIndex < 0 || slotIndex >= _inventory.MaxSlots || quantity < 1)
            {
                RejectTrade($"잘못된 판매 요청 slot={slotIndex}, quantity={quantity}", "판매할 아이템을 찾을 수 없습니다.");
                return;
            }
            var stack = _inventory.Get(slotIndex);
            if (stack?.Source == null || stack.StackSize < 1)
            {
                RejectTrade($"빈 슬롯 판매 시도 slot={slotIndex}", "판매할 아이템이 없습니다.");
                return;
            }

            int sellCount = Mathf.Min(quantity, stack.StackSize);
            if (_inventory.DoTake(slotIndex, sellCount) != 0)
            {
                RejectTrade($"인벤토리 차감 실패 slot={slotIndex}, sellCount={sellCount}", "판매에 실패했습니다. 다시 시도하세요.");
                return;
            }
            ServerAddGold(UnitSellPrice * sellCount);

            // 판 칸이 장착한 칸이면 해제. 반드시 CompactInventory보다 먼저
            // CompactInventory을 먼저 하면 다음 복사본이 빈 칸을 가려 해제가 안 된다
            if (TryGetComponent(out NetworkWeaponEquip weaponEquip))
                weaponEquip.ServerValidateMainHand();
            if (TryGetComponent(out NetworkCharacterAppearance appearance))
                appearance.ServerReleaseEmptiedParts();

            CompactInventory(); // 판 칸이 비었으면 빈 칸을 메운다
            ServerPlayerPersistenceService.TrySaveImmediate(connectionToClient, "상점 판매");
        }

        // 상점이 맞고 가까이 있는지 확인한다. 어긋나면 서버 로그를 남기고 클라이언트에 거부 사유를 보낸다
        [Server]
        private bool TryGetShop(uint shopNetId, out IShopVendor vendor)
        {
            vendor = null;
            if (!ShopVendor.TryFind(shopNetId, out vendor, out var shop))
            { RejectTrade($"상점이 아님 netId={shopNetId}", "상점을 찾을 수 없습니다."); return false; }
            if ((shop.position - transform.position).sqrMagnitude > MaxShopDistance * MaxShopDistance)
            { RejectTrade($"상점과 너무 멂 netId={shopNetId}", "상점과 너무 멀어 거래할 수 없습니다."); return false; }
            if (shop.TryGetComponent(out IRevivable shopOwner) && shopOwner.IsDown)
            { RejectTrade($"상점 주인이 쓰러짐 netId={shopNetId}", "상점 주인이 행동 불능 상태라 거래할 수 없습니다."); return false; }
            if (TryGetComponent(out IRevivable me) && me.IsDown)
            { RejectTrade("거래하는 플레이어가 쓰러짐", "행동 불능 상태에서는 거래할 수 없습니다."); return false; }
            return true;
        }

        // 서버에서 거래가 거부되었을 때: 서버 로그를 남기고 요청한 클라이언트에게 팝업 사유를 보낸다
        [Server]
        private void RejectTrade(string logReason, string clientMessage)
        {
            Debug.LogWarning($"[Trade] 거부: {logReason}");
            if (connectionToClient != null)
                TargetNotifyTradeRejected(connectionToClient, clientMessage);
        }

        [TargetRpc]
        private void TargetNotifyTradeRejected(NetworkConnectionToClient target, string reason)
        {
            OnTradeRejected?.Invoke(reason);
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

        #region 골드

        // 세이브 복원 시 서버가 저장된 값으로 덮어쓴다
        [Server]
        public void ServerSetGold(int amount) => _gold = Mathf.Max(0, amount);

        // 시작 골드·판매·퀘스트 보상 지급. long으로 덧셈 오버플로 방어
        [Server]
        public void ServerAddGold(int delta)
        {
            if (delta <= 0) return;
            long sum = (long)_gold + delta;
            _gold = sum > int.MaxValue ? int.MaxValue : (int)sum;
        }

        // 구매 시 차감. 부족하면 false
        [Server]
        public bool ServerTrySpendGold(int amount)
        {
            if (amount <= 0 || _gold < amount) return false;
            _gold -= amount;
            return true;
        }

        private void HandleGoldChanged(int _, int newGold) => OnGoldChanged?.Invoke(newGold);

        #endregion
    }
}
