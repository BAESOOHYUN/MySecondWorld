using UnityEngine;
using Cysharp.Threading.Tasks;
using UnityEngine.UI;
using TMPro;
using MySecondWorld.Foundation;
using MySecondWorld.Network;
using MySecondWorld.Inventory.Items;
using MySecondWorld.Combat.Player;

namespace MySecondWorld.UI
{
    using Inventory = Cleverous.VaultInventory.Inventory;

    // CombatHUDCanvas/PlayerHUD/PlayerInfo에 붙는다. 로컬 플레이어 스폰 시 얼굴을 한 번 캡처한다.
    public class PlayerHUDController : MonoBehaviour
    {
        [SerializeField] private RawImage _portraitImage;
        [SerializeField] private TextMeshProUGUI _usernameText;
        [SerializeField] private int _portraitSize = 256;
        [SerializeField] private float _faceHeight = 1.6f;
        [SerializeField] private float _distance = 0.6f;
        
        [Header("포션 퀵슬롯")]
        [SerializeField] private Button _potionButton;
        [SerializeField] private TMP_Text _potionCountText;

        private PlayerHealth _player;   // 이벤트를 구독해 둔 내 캐릭터
        private Inventory _inventory;        // 이벤트를 구독해 둔 내 가방
        private RenderTexture _portraitRT;


        private void Awake()
        {
            _portraitRT = new RenderTexture(_portraitSize, _portraitSize, 16);
            if (_portraitImage != null) _portraitImage.texture = _portraitRT;
            if (_usernameText == null)
            {
                var userObj = transform.Find("UserName");
                if (userObj != null) _usernameText = userObj.GetComponent<TextMeshProUGUI>();
            }

            if (_potionButton != null) _potionButton.onClick.AddListener(OnPotionClicked);
        }

        private void Start()
        {
            UpdateUsername();
        }

        private void OnEnable()
        {
            MySecondWorld.Network.NetworkCharacterAppearance.LocalAppearanceReady += HandleAppearanceReady;
            UpdateUsername();

            PlayerHealth.LocalReady += BindPlayer;
            if (PlayerHealth.Local != null) BindPlayer(PlayerHealth.Local);
            RefreshPotionButton();
        }

        private void OnDisable()
        {
            MySecondWorld.Network.NetworkCharacterAppearance.LocalAppearanceReady -= HandleAppearanceReady;

            PlayerHealth.LocalReady -= BindPlayer;
            UnbindPlayer();
        }

        private void OnDestroy()
        {
            if (_portraitRT != null) _portraitRT.Release();
            if (_potionButton != null) _potionButton.onClick.RemoveListener(OnPotionClicked);
        }

        public void UpdateUsername()
        {
            if (_usernameText == null) return;

            string username = PlayerSession.LocalPlayerName;
            if (string.IsNullOrWhiteSpace(username))
            {
                username = PlayerPrefs.GetString("playerName", "Guest");
            }

            _usernameText.text = username;
        }

        private void HandleAppearanceReady()
        {
            UpdateUsername();
            CaptureNextFrameAsync().Forget();
        }

        // 벗은 파츠는 Destroy(=Addressables.ReleaseInstance)가 프레임 끝에야 실제로 사라진다.
        // 같은 프레임에 찍으면 "벗기 직전 모습"이 찍히므로 한 프레임 뒤에 촬영한다.
        private async UniTaskVoid CaptureNextFrameAsync()
        {
            await UniTask.NextFrame(destroyCancellationToken);

            var local = PlayerHealth.Local;
            if (local == null) return;

            // 누운 상태로 찍으면 배경만 찍힌다 → 부활할 때까지 기다린다
            if (local.IsDown)
            {
                await UniTask.WaitUntil(() => local == null || !local.IsDown,
                    cancellationToken: destroyCancellationToken);
                await UniTask.NextFrame(destroyCancellationToken); // 일어난 자세가 반영된 뒤
            }

            if (local != null)
            {
                PortraitCapture.Instance?.Capture(((IHealthView)local).Anchor, _portraitRT, _faceHeight, _distance);

                Debug.Log($"[초상화] 촬영 down={local.IsDown} pos={((IHealthView)local).Anchor.position}");
            }
        }

        #region 포션 퀵슬롯

        private void BindPlayer(PlayerHealth player)
        {
            UnbindPlayer();
            _player = player;
            ((IHealthView)_player).HPChanged += RefreshPotionButton;
            _player.OnLocalRespawned += HandleRespawned;
            if (_player.TryGetComponent(out _inventory))
                _inventory.OnChanged += HandleInventoryChanged;
            RefreshPotionButton();
        }

        private void UnbindPlayer()
        {
            if (_player != null)
            {
                ((IHealthView)_player).HPChanged -= RefreshPotionButton;
                _player.OnLocalRespawned -= HandleRespawned;
            }
            if (_inventory != null) _inventory.OnChanged -= HandleInventoryChanged;
            _player = null;
            _inventory = null;
        }

        private void HandleRespawned() => CaptureNextFrameAsync().Forget();
        private void HandleInventoryChanged(int slotIndex) => RefreshPotionButton();

        // 살아 있음 + HP가 덜 참 + 1개 이상일 때만 누를 수 있다
        private void RefreshPotionButton()
        {
            int potions = LocalItemCounter.Count(item => item.HasEffect<HealEffectSO>());
            if (_potionCountText != null) _potionCountText.SetText("{0}", potions);
            if (_potionButton != null)
                _potionButton.interactable = _player != null && ((IHealthView)_player).CurrentHP > 0f
                                            && ((IHealthView)_player).CurrentHP < ((IHealthView)_player).MaxHP && potions > 0;
        }

        private void OnPotionClicked()
        {
            if (_player != null && _player.TryGetComponent(out NetworkInventoryActions actions))
                actions.UseHealItem();
        }
        #endregion
    }
}