using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using R3;
using VContainer;
using EnhancedUI.EnhancedScroller;
using Cleverous.VaultInventory;
using MySecondWorld.AI;
using MySecondWorld.Customization;
using MySecondWorld.Inventory;
using MySecondWorld.Inventory.Items;
using MySecondWorld.Network;

namespace MySecondWorld.UI
{
    // 상점 창. 카탈로그 표시 → 구매 확인 팝업 → 서버에 교환(TradeItem) 요청.
    // 판매는 상점 모드로 열린 인벤토리 UI가 RequestSell을 불러 같은 확인 팝업을 쓴다.
    public class ShopUI : MonoBehaviour, IShopUI, IEnhancedScrollerDelegate
    {
        private const float RowCellHeight = 92f;

        #region 인스펙터 설정

        [Header("패널")]
        [SerializeField] private Canvas _canvas;

        [Header("카탈로그")]
        [SerializeField] private EnhancedScroller _scroller;
        [SerializeField] private ShopRowCellView _rowCellPrefab;

        [Header("버튼")]
        [SerializeField] private Button _closeButton;
        [SerializeField] private Button _backdropButton; // 허공(배경) 클릭 시 닫기

        [Header("성별 필터 탭")]
        [SerializeField] private Toggle _shopTabAllGenderToggle;
        [SerializeField] private Toggle _shopTabFemaleToggle;
        [SerializeField] private Toggle _shopTabMaleToggle;

        #endregion

        #region 상태

        // ── 카탈로그·슬롯 ──
        private readonly List<RootItem> _filteredCatalog = new();
        private IReadOnlyList<RootItem> _lastCatalog; // 상점이 열려있는 동안 토글이 바뀌면 이 원본 카탈로그를 다시 필터링

        // ── 거래 대기 (확인 팝업에서 "확정"을 누를 때까지 기억) ──
        private RootItem _pendingPurchase; // 구매 대기중인 아이템
        private uint _pendingPurchaseShopNetId;   // 구매 확인 팝업을 띄운 시점에 확정한 상점 netId
        private RootItem _pendingSale; // 판매 대기중인 아이템
        private int _pendingSaleSlotIndex = -1;
        private uint _shopNetId;   // 지금 열려 있는 상점 NPC의 netId (거래 요청 때 서버에 보낸다)

        // ── 열림 상태·구독 ──
        private int _openedFrame = -1; // Open()과 같은 프레임에 들어온 잔여 클릭(백드롭 등)으로 즉시 닫히는 것 방지
        private readonly Subject<Unit> _onCloseSubject = new();
        private IDisposable _genderFilterSubscription; // 인벤토리 쪽에서 필터가 바뀌어도 상점 토글이 따라 바뀌게
        private IInventoryActionsProvider _subscribedInventoryActions; // NPC 추천 카드 구매(상점 닫힘 상태)의 거래 거부도 수신

        private int CurrentGold => _inventoryProvider?.InventoryActions?.Gold ?? 0;

        #endregion

        #region 공개 프로퍼티 · 이벤트

        public Observable<Unit> OnClose => _onCloseSubject;
        public bool IsOpen => _canvas != null && _canvas.enabled;

        #endregion

        #region DI

        private LocalPlayerInventoryProvider _inventoryProvider;
        private InventoryUI _inventoryUI;
        private CharacterAppearanceService _appearanceService;
        private CharacterGenderFilterService _genderFilterService;
        private IUIManager _uiManager;
        private ConfirmPanelUI _confirmPanel; // 독립 캔버스(높은 소트오더)로 UIManager가 지연 생성

        [Inject]
        public void Construct(
            LocalPlayerInventoryProvider inventoryProvider,
            InventoryUI inventoryUI = null,
            CharacterAppearanceService appearanceService = null,
            CharacterGenderFilterService genderFilterService = null,
            IUIManager uiManager = null)
        {
            _inventoryProvider = inventoryProvider;
            _inventoryUI = inventoryUI;
            _appearanceService = appearanceService;
            _genderFilterService = genderFilterService;
            _uiManager = uiManager;
        }

        #endregion

        #region 생명주기

        private void Start()
        {
            // 상점 닫기 버튼
            _closeButton.onClick.AddListener(Close);
            if (_backdropButton != null)
                _backdropButton.onClick.AddListener(Close);

            // 구매 확인 팝업 — UIManager 동적 캔버스로 지연 생성 (독립 소트오더)
            _confirmPanel = _uiManager?.GetOrCreateDynamicCanvas<ConfirmPanelUI>()?.GetComponent<ConfirmPanelUI>();

            // 성별 필터 토글
            if (_shopTabAllGenderToggle != null)
                _shopTabAllGenderToggle.onValueChanged.AddListener(isOn => { if (isOn) _genderFilterService?.SetGenderFilter(CharacterGenderFilter.All); });
            if (_shopTabFemaleToggle != null)
                _shopTabFemaleToggle.onValueChanged.AddListener(isOn => { if (isOn) _genderFilterService?.SetGenderFilter(CharacterGenderFilter.Female); });
            if (_shopTabMaleToggle != null)
                _shopTabMaleToggle.onValueChanged.AddListener(isOn => { if (isOn) _genderFilterService?.SetGenderFilter(CharacterGenderFilter.Male); });

            _genderFilterSubscription = _genderFilterService?.OnGenderFilterChanged.Subscribe(_ =>
            {
                UpdateGenderFilterVisuals();
                if (IsOpen)
                    RefreshCatalog(FilterCatalogByGender(_lastCatalog)); // 열려있는 동안 토글이 바뀌면 즉시 다시 필터링
            });
            UpdateGenderFilterVisuals();

            if (_inventoryUI != null)
                _inventoryUI.OnClosed += OnInventoryClosedExternally;

            if (_scroller != null)
                _scroller.Delegate = this;

            // ShopUI.Start() 시점에는 로컬 플레이어가 아직 스폰 전일 수 있으므로 OnProvided를 구독한다
            if (_inventoryProvider != null)
            {
                _inventoryProvider.OnProvided += BindInventoryActions;
                BindInventoryActions();
            }

            _canvas.enabled = false;
        }

        private void OnDestroy()
        {
            if (_scroller != null)
                _scroller.Delegate = null;

            if (_inventoryProvider != null)
                _inventoryProvider.OnProvided -= BindInventoryActions;
            UnbindInventoryActions();

            if (_inventoryUI != null)
                _inventoryUI.OnClosed -= OnInventoryClosedExternally;

            _genderFilterSubscription?.Dispose();
            _onCloseSubject.Dispose();
        }

        private void BindInventoryActions()
        {
            var current = _inventoryProvider?.InventoryActions;
            if (current == _subscribedInventoryActions) return;

            UnbindInventoryActions();
            _subscribedInventoryActions = current;
            if (_subscribedInventoryActions != null)
                _subscribedInventoryActions.OnTradeRejected += HandleTradeRejected;
        }

        private void UnbindInventoryActions()
        {
            if (_subscribedInventoryActions != null)
            {
                _subscribedInventoryActions.OnTradeRejected -= HandleTradeRejected;
                _subscribedInventoryActions = null;
            }
        }

        private void HandleTradeRejected(string reason)
        {
            if (string.IsNullOrWhiteSpace(reason)) return;
            _confirmPanel ??= _uiManager?.GetOrCreateDynamicCanvas<ConfirmPanelUI>()?.GetComponent<ConfirmPanelUI>();
            _confirmPanel?.Show("거래 불가", reason, "확인", null);
        }

        #endregion

        #region 열기·닫기

        public void Open(IReadOnlyList<RootItem> catalog, uint shopNetId)
        {
            _openedFrame = Time.frameCount;
            _canvas.enabled = true;
            EscapeStack.Push(Close); // ESC로 닫기 — 확인 팝업·인벤토리가 위에 있으면 그것부터 닫힌다 (2026-12-19)
            _lastCatalog = catalog;
            _shopNetId = shopNetId;

            // 성별 필터 적용된 카탈로그로 표시
            var filteredCatalog = FilterCatalogByGender(catalog);
            RefreshCatalog(filteredCatalog);

            if (_inventoryUI != null)
            {
                _inventoryUI.Open(); // 이미 열려 있어도 다시 부른다 (중복 호출 처리는 InventoryUI 쪽)
                _inventoryUI.SetTab(InventoryCategoryTab.All);
                _inventoryUI.SetBackdropActive(false);
                _inventoryUI.SetShopMode(this);
            }
            else
            {
                Debug.LogWarning("[ShopUI] InventoryUI가 주입되지 않아 상점과 함께 열 수 없습니다.");
            }
        }

        public void Close()
        {
            if (_canvas != null && !_canvas.enabled) return;
            if (Time.frameCount == _openedFrame) return; // 상점이 열린 바로 그 프레임의 Close 요청은 잔여 클릭이므로 무시

            _shopNetId = 0;   // 실제로 닫을 때만 비운다

            _confirmPanel?.Hide();

            if (_canvas != null)
                _canvas.enabled = false;
            EscapeStack.Remove(Close);

            if (_inventoryUI != null)
            {
                _inventoryUI.SetShopMode(null);
                if (_inventoryUI.IsOpen)
                    _inventoryUI.Close();
            }

            _onCloseSubject.OnNext(Unit.Default);
        }

        private void OnInventoryClosedExternally()
        {
            if (_canvas != null && _canvas.enabled)
            {
                Close();
            }
        }

        #endregion

        #region 카탈로그

        private void RefreshCatalog(IReadOnlyList<RootItem> catalog)
        {
            _filteredCatalog.Clear();
            if (catalog != null)
            {
                foreach (var item in catalog)
                {
                    if (item != null)
                        _filteredCatalog.Add(item);
                }
            }

            if (_scroller != null)
                _scroller.ReloadData(0f);
        }

        public int GetNumberOfCells(EnhancedScroller scroller)
        {
            int cols = _rowCellPrefab != null ? _rowCellPrefab.ColumnsPerRow : 4;
            return Mathf.CeilToInt((float)_filteredCatalog.Count / cols);
        }

        public float GetCellViewSize(EnhancedScroller scroller, int dataIndex) => RowCellHeight;

        public EnhancedScrollerCellView GetCellView(EnhancedScroller scroller, int dataIndex, int cellIndex)
        {
            var row = (ShopRowCellView)scroller.GetCellView(_rowCellPrefab);
            int startIndex = dataIndex * row.ColumnsPerRow;
            row.SetData(
                _filteredCatalog,
                startIndex,
                item => _appearanceService?.GetItemGender(item),
                item => RequestPurchase(item, _shopNetId));
            return row;
        }

        #endregion

        #region 구매·판매

        // 상점 카탈로그 항목 클릭 → 구매 확인 팝업 표시
        public void RequestPurchase(RootItem item, uint shopNetId)
        {
            if (item == null) return;

            var inv = _inventoryProvider.Inventory;
            int freeCapacity = inv != null ? CountFreeCapacity(inv, item) : item.MaxStackSize;
            if (freeCapacity < 1)
            {
                _confirmPanel?.Show("구매 불가", "가방이 가득 차서 구매할 수 없습니다.\n가방을 비운 뒤 다시 시도하세요.", "확인", null);
                return;
            }

            int max = Mathf.Min(item.MaxStackSize, CurrentGold, freeCapacity);
            if (max < 1)
            {
                _confirmPanel?.Show("구매 불가", "골드가 부족합니다.", "확인", null);
                return;
            }

            string statSummary = ItemStatFormatter.FormatStatSummary(item);
            string desc = !string.IsNullOrEmpty(statSummary)
                ? ItemStatFormatter.TrimStatSuffix(item.Description)
                : item.Description;

            _pendingSale = null;
            _pendingPurchase = item;
            _pendingPurchaseShopNetId = shopNetId;
            _confirmPanel?.ShowWithQuantity("구매 확인",
                quantity =>
                {
                    var lines = new List<string>(4) { $"<color=#FFE066>{item.Title}</color> 구매" };
                    if (!string.IsNullOrWhiteSpace(desc))
                        lines.Add($"<size=13>{desc}</size>");
                    if (!string.IsNullOrEmpty(statSummary))
                        lines.Add($"<size=13><color=#7DD3FC>{statSummary}</color></size>");
                    lines.Add($"<size=13><color=#AAAAAA>비용: {quantity:N0} 골드 소모</color></size>");
                    return string.Join("\n", lines);
                },
                "구매", max, ConfirmTrade);
        }

        // 인벤토리 가방 아이템 클릭 → 판매 확인 팝업 표시
        public void RequestSell(RootItem item, int inventorySlotIndex)
        {
            if (item == null) return;
            int max = _inventoryProvider?.Inventory?.Get(inventorySlotIndex)?.StackSize ?? 0;
            if (max < 1) return;

            _pendingPurchase = null;
            _pendingSale = item;
            _pendingSaleSlotIndex = inventorySlotIndex;   // 서버에 보낼 판매 칸 번호 기억

            _confirmPanel?.ShowWithQuantity("판매 확인",
                quantity => $"<color=#FFE066>{item.Title}</color> 판매\n" +
                            $"<size=13><color=#AAAAAA>보상: {quantity:N0} 골드 획득</color></size>",
                "판매", max, ConfirmTrade);
        }

        // 판매할 수 없는 아이템(소모품 등)을 상점 모드에서 눌렀을 때: 같은 확인 팝업에 안내만 띄운다
        public void ShowUnsellable(RootItem item)
            => _confirmPanel?.Show("판매 불가", $"<color=#FFE066>{item.Title}</color>은(는) 판매할 수 없습니다.", "확인", null);

        // 확인 팝업의 확정 버튼 — 대기 중인 구매 또는 판매를 서버에 요청한다
        private void ConfirmTrade(int quantity)
        {
            if (_pendingPurchase != null)
            {
                // 구매: 골드를 내고 아이템을 받는다
                _inventoryProvider.InventoryActions?.BuyItem(_pendingPurchase.GetDbKey(), quantity, _pendingPurchaseShopNetId);
                _pendingPurchase = null;
            }
            else if (_pendingSale != null)
            {
                // 판매: 아이템을 내고 골드를 받는다
                // 판매할 칸 번호를 서버에 보내고, 서버가 그 칸을 검증해서 뺀다. 장착 칸이 비면 ServerValidateMainHand가 해제
                _inventoryProvider.InventoryActions?.SellItem(_pendingSaleSlotIndex, quantity, _shopNetId);
                _pendingSale = null;
                _pendingSaleSlotIndex = -1;   // 다 쓴 값은 초기화
            }
        }

        // 이 아이템이 가방에 최대 몇 개까지 더 들어갈 수 있는지 계산 (기존 덜 찬 스택 여유분 + 빈 칸)
        private static int CountFreeCapacity(Cleverous.VaultInventory.Inventory inv, RootItem item)
        {
            int capacity = 0;
            int dbKey = item.GetDbKey();
            for (int i = 0; i < inv.MaxSlots; i++)
            {
                var stack = inv.Get(i);
                if (stack?.Source == null)
                    capacity += item.MaxStackSize;
                else if (stack.Source.GetDbKey() == dbKey && stack.StackSize < item.MaxStackSize)
                    capacity += item.MaxStackSize - stack.StackSize;

                if (capacity >= item.MaxStackSize)
                    return item.MaxStackSize; // 1회 구매 상한 이상이면 더 셀 필요 없음
            }
            return capacity;
        }

        #endregion

        #region 성별 필터

        private void UpdateGenderFilterVisuals()
        {
            if (_genderFilterService == null) return;

            var current = _genderFilterService.CurrentFilter;

            _shopTabAllGenderToggle?.SetIsOnWithoutNotify(current == CharacterGenderFilter.All);
            _shopTabFemaleToggle?.SetIsOnWithoutNotify(current == CharacterGenderFilter.Female);
            _shopTabMaleToggle?.SetIsOnWithoutNotify(current == CharacterGenderFilter.Male);
        }

        private IReadOnlyList<RootItem> FilterCatalogByGender(IReadOnlyList<RootItem> catalog)
        {
            if (_genderFilterService == null || _genderFilterService.CurrentFilter == CharacterGenderFilter.All)
                return catalog;

            var filtered = new List<RootItem>();
            foreach (var item in catalog)
            {
                if (item == null) continue;
                if (GenderFilterMatcher.Matches(_genderFilterService.CurrentFilter, _appearanceService.GetItemGender(item)))
                    filtered.Add(item);
            }

            return filtered;
        }

        #endregion
    }
}
