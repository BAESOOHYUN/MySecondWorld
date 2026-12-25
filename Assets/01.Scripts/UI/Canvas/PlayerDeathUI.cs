using UnityEngine;
using UnityEngine.UI;
using TMPro;
using MySecondWorld.Combat.Player;
using MySecondWorld.Inventory.Items;

namespace MySecondWorld.UI
{
    using Inventory = Cleverous.VaultInventory.Inventory;

    public class PlayerDeathUI : MonoBehaviour
    {
        [SerializeField] private GameObject _panel;
        [SerializeField] private Button _respawnButton;     // 제자리 부활
        [SerializeField] private Button _townRespawnButton; // 마을 부활
        [SerializeField] private TMP_Text _reviveCountText; // 제자리 부활 버튼 글자 (개수 포함)

        private Canvas _canvas;
        private Inventory _inventory;
        private bool _isPanelOpen;
        private bool _requestPending;

        private void Awake()
        {
            _canvas = GetComponent<Canvas>();
            Close();
        }

        private void Start()
        {
            if (_respawnButton != null)
                _respawnButton.onClick.AddListener(OnImmediateRespawnClicked);
            if (_townRespawnButton != null)
                _townRespawnButton.onClick.AddListener(OnTownRespawnClicked);

            if (PlayerHealth.Local != null)
                Subscribe(PlayerHealth.Local);
            PlayerHealth.LocalReady += Subscribe;
        }

        private void OnDestroy()
        {
            PlayerHealth.LocalReady -= Subscribe;
            if (PlayerHealth.Local != null)
                Unsubscribe(PlayerHealth.Local);
            if (_inventory != null)
            {
                _inventory.OnChanged -= HandleInventoryChanged;
                _inventory = null;
            }
            if (_respawnButton != null)
                _respawnButton.onClick.RemoveListener(OnImmediateRespawnClicked);
            if (_townRespawnButton != null)
                _townRespawnButton.onClick.RemoveListener(OnTownRespawnClicked);
        }

        private void Subscribe(PlayerHealth state)
        {
            Unsubscribe(state);
            state.LocalDied += ShowPanel;
            state.LocalRespawned += HidePanel;
            if (state.TryGetComponent(out _inventory))
                _inventory.OnChanged += HandleInventoryChanged;
        }

        private void Unsubscribe(PlayerHealth state)
        {
            state.LocalDied -= ShowPanel;
            state.LocalRespawned -= HidePanel;
            if (_inventory != null)
            {
                _inventory.OnChanged -= HandleInventoryChanged;
                _inventory = null;
            }
        }

        private void HandleInventoryChanged(int slotIndex)
        {
            if (_isPanelOpen && !_requestPending)
                SetButtonsInteractable(true);
        }

        public void Close()
        {
            HidePanel();
        }

        private void ShowPanel()
        {
            _isPanelOpen = true;
            _requestPending = false;
            if (_canvas != null) _canvas.enabled = true;
            if (_panel != null) _panel.SetActive(true);
            SetButtonsInteractable(true); // 화면이 뜰 때 개수를 다시 센다
        }

        private void HidePanel()
        {
            _isPanelOpen = false;
            _requestPending = false;
            if (_panel != null) _panel.SetActive(false);
            if (_canvas != null) _canvas.enabled = false;
            SetButtonsInteractable(true);
        }

        private void OnImmediateRespawnClicked()
        {
            _requestPending = true;
            SetButtonsInteractable(false);
            PlayerHealth.Local?.CmdRequestRespawn(toTown: false); // 제자리 부활
        }

        public void OnTownRespawnClicked()
        {
            _requestPending = true;
            SetButtonsInteractable(false);
            PlayerHealth.Local?.CmdRequestRespawn(toTown: true);  // 마을 부활
        }

        private void SetButtonsInteractable(bool interactable)
        {
            int revives = LocalItemCounter.Count(item => item.HasEffect<ReviveEffectSO>());
            if (_reviveCountText != null) _reviveCountText.SetText("제자리에서 부활 x{0}", revives);
            // 제자리 부활은 아이템이 있어야 누를 수 있다
            if (_respawnButton != null) _respawnButton.interactable = interactable && revives > 0;
            if (_townRespawnButton != null) _townRespawnButton.interactable = interactable;
        }
    }
}