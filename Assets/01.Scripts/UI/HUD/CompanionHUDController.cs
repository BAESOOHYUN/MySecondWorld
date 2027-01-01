using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UI;
using Mirror;
using TMPro;
using MySecondWorld.Combat.Companion;
using MySecondWorld.Combat.Player;
using MySecondWorld.Network.Player;
using MySecondWorld.Inventory.Items;
using MySecondWorld.Foundation;
using MySecondWorld.AI;

namespace MySecondWorld.UI
{
    using Inventory = Cleverous.VaultInventory.Inventory;

    public class CompanionHUDController : MonoBehaviour
    {
        #region 필드

        [Header("소환 · 초상화")]
        [FormerlySerializedAs("_recruitCompanionId")]
        [SerializeField] private string _summonCompanionId = "Ari";        // 서버 프리팹 조회용 ID (선택 UI 생기기 전까지 고정값)
        [SerializeField] private NPCSystemPromptSO _recruitCompanionPrompt; // 월드 NPC와 동일 인물인지 판별할 NpcGuid 소스
        [SerializeField] private GameObject _companionHudRoot;              // 같은 월드 NPC 근처에서 숨길 CompanionInfo 루트
        [SerializeField] private Button _summonButton;                      // 소환/해제 토글 버튼 (RawImage)
        [SerializeField] private Button _followButton;                // 따라오기/대기 토글 버튼 (FollowToggle)
        [SerializeField] private RawImage _portraitImage;
        [SerializeField] private int _portraitSize = 256;
        [SerializeField] private float _faceHeight = 1.6f;
        [SerializeField] private float _distance = 0.6f;

        [Header("포션·부활 버튼")]
        [SerializeField] private Button _potionButton;
        [SerializeField] private TMP_Text _potionCountText;
        [SerializeField] private Button _reviveButton;
        [SerializeField] private TMP_Text _reviveCountText;

        private CompanionHealth _companion; // 이벤트를 구독해 둔 컴패니언
        private PlayerHealth _player;       // 사망/부활 버튼 갱신용 내 플레이어
        private Inventory _inventory;            // 이벤트를 구독해 둔 내 가방

        private RenderTexture _portraitRT;
        private MySecondWorld.Customization.CharacterCustomizerBase _companionCustomizer;

        #endregion

        #region 생명주기

        private void Awake()
        {
            _portraitRT = new RenderTexture(_portraitSize, _portraitSize, 16);
            if (_portraitImage != null) _portraitImage.texture = _portraitRT;
            if (_summonButton != null) _summonButton.onClick.AddListener(OnSummonToggleClicked);
            if (_followButton != null) _followButton.onClick.AddListener(OnToggleFollowClicked);
            if (_potionButton != null) _potionButton.onClick.AddListener(OnPotionClicked);
            if (_reviveButton != null) _reviveButton.onClick.AddListener(OnReviveClicked);
        }

        private void OnEnable()
        {
            // HUD가 켜질 때 내 가방을 구독해야 한다. 그때 내 캐릭터가 있을지 없을지 몰라서 두 줄이 필요하다
            PlayerHealth.LocalReady += BindInventory; // 캐릭터 생기기 전이면 등록하여 후에 Invoke하여 처리.
            if (PlayerHealth.Local != null) 
                BindInventory(PlayerHealth.Local); // 캐릭터가 이미 등장한 경우는 지금 처리
            RefreshButtons();

            CompanionHealth.LocalReady += HandleCompanionReady;
            CompanionHealth.LocalLost += HandleCompanionLost;

            if (CompanionHealth.Local != null)
                HandleCompanionReady(CompanionHealth.Local);
            else
                ClearPortrait();   // 이전 접속의 그림이 남지 않게

            NPCInteractionRegistry.NearbyChanged += RefreshSummonAvailability;
            RefreshSummonAvailability();
        }

        private void OnDisable()
        {
            NPCInteractionRegistry.NearbyChanged -= RefreshSummonAvailability;

            CompanionHealth.LocalReady -= HandleCompanionReady;
            CompanionHealth.LocalLost -= HandleCompanionLost;
            UnbindCompanion();

            PlayerHealth.LocalReady -= BindInventory;
            UnbindInventory();
        }

        private void OnDestroy()
        {
            if (_summonButton != null) _summonButton.onClick.RemoveListener(OnSummonToggleClicked);
            if (_followButton != null) _followButton.onClick.RemoveListener(OnToggleFollowClicked);
            if (_potionButton != null) _potionButton.onClick.RemoveListener(OnPotionClicked);
            if (_reviveButton != null) _reviveButton.onClick.RemoveListener(OnReviveClicked);
            if (_portraitRT != null) _portraitRT.Release();
        }

        #endregion

        #region 버튼 동작

        // 따라다니기
        public void OnToggleFollowClicked() => WithLocalPlayer(c => c.RequestToggleFollow());

        // 포션
        public void OnPotionClicked() => WithLocalPlayer(c => c.RequestUsePotion());

        // 부활
        public void OnReviveClicked() => WithLocalPlayer(c => c.RequestRevive());

        // 초상화 버튼 하나 = 소환/소환해제 토글. 생사와 무관 — 컴패니언이 없으면 영입(재소환 포함), 있으면 해제(서버가 Destroy).
        public void OnSummonToggleClicked()
        {
            var companion = CompanionHealth.Local;

            if (companion == null)
            {
                if (IsSummonBlockedByWorldNpc()) return;
                WithLocalPlayer(c => c.RequestSummon(_summonCompanionId));
            }
            else
                WithLocalPlayer(c => c.RequestDismiss());
        }

        private void WithLocalPlayer(System.Action<NetworkCompanionCommands> action)
        {
            if (PlayerHealth.IsLocalDown) return;
            var localPlayer = NetworkClient.localPlayer;
            if (localPlayer == null)
            {
                Debug.LogWarning("[Companion] 로컬 플레이어가 아직 스폰되지 않았습니다");
                return;
            }
            if (!localPlayer.TryGetComponent(out NetworkCompanionCommands cmds))
            {
                Debug.LogWarning("[Companion] 플레이어 프리팹에 NetworkCompanionCommands가 없습니다", localPlayer);
                return;
            }
            action(cmds);
        }

        #endregion


        #region 버튼 갱신

        // 포션·부활 버튼 활성 상태를 지금 값에 맞춘다
        private void RefreshButtons()
        {
            RefreshPotionButton();
            RefreshReviveButton();
        }

        // 포션: 소환됨 + 살아 있음 + HP가 덜 참 + 1개 이상
        private void RefreshPotionButton()
        {
            int potions = LocalItemCounter.Count(item => item.HasEffect<HealEffectSO>());
            if (_potionCountText != null) _potionCountText.SetText("{0}", potions);
            if (_potionButton != null)
                _potionButton.interactable = !PlayerHealth.IsLocalDown && _companion != null && _companion.IsAlive
                                            && _companion.CurrentHP > 0f && _companion.CurrentHP < ((IHealthView)_companion).MaxHP
                                            && potions > 0;
        }

        // 부활: 소환됨 + 죽어 있음 + 1개 이상
        private void RefreshReviveButton()
        {
            int revives = LocalItemCounter.Count(item => item.HasEffect<ReviveEffectSO>());
            if (_reviveCountText != null) _reviveCountText.SetText("{0}", revives);
            if (_reviveButton != null)
                _reviveButton.interactable = !PlayerHealth.IsLocalDown && _companion != null && !_companion.IsAlive
                                            && revives > 0;
        }

        // 컴패니언 HUD 루트 표시 여부 갱신 + 같은 월드 NPC 근처 진입 시 현재 컴패니언 자동 해제
        private void RefreshSummonAvailability()
        {
            bool blocked = IsSummonBlockedByWorldNpc();
            if (_companionHudRoot != null)
                _companionHudRoot.SetActive(!blocked);

            var companion = CompanionHealth.Local;
            if (companion != null
                && companion.TryGetComponent(out NPCInteractable companionInteractable)
                && NPCInteractionRegistry.IsWorldNpcNearby(companionInteractable.NpcGuid))
            {
                WithLocalPlayer(c => c.RequestDismiss());
            }
        }

        // 소환 대상과 같은 월드 NPC가 근처에 있으면 재소환 불가
        private bool IsSummonBlockedByWorldNpc()
        {
            string guid = _recruitCompanionPrompt != null ? _recruitCompanionPrompt.NpcGuid : null;
            return NPCInteractionRegistry.IsWorldNpcNearby(guid);
        }

        #endregion

        #region 컴패니언 연결 · 초상화

        private void HandleCompanionReady(CompanionHealth state)
        {
            BindCompanion(state);

            if (state.TryGetComponent(out _companionCustomizer))
                _companionCustomizer.AppearanceApplied += HandleAppearanceApplied;

            // 혹시 이미 조립이 끝난 뒤라면(구독이 늦은 경우) 지금 바로 한 번 시도
            PortraitCapture.Instance?.Capture(state.Anchor, _portraitRT, _faceHeight, _distance);

            RefreshSummonAvailability();
        }

        private void HandleCompanionLost()
        {
            UnbindCompanion();
            RefreshButtons();

            if (_companionCustomizer != null)
            {
                _companionCustomizer.AppearanceApplied -= HandleAppearanceApplied;
                _companionCustomizer = null;
            }

            ClearPortrait();
        }

        private void BindCompanion(CompanionHealth companion)
        {
            UnbindCompanion();
            _companion = companion;
            ((IHealthView)_companion).HPChanged += RefreshButtons;
            _companion.AliveChanged += HandleAliveChanged;
            RefreshButtons();
        }

        private void UnbindCompanion()
        {
            if (_companion != null)
            {
                ((IHealthView)_companion).HPChanged -= RefreshButtons;
                _companion.AliveChanged -= HandleAliveChanged;
            }
            _companion = null;
        }

        // 이벤트마다 넘겨주는 값이 달라서, 받아서 버리고 갱신만 부른다
        private void HandleAliveChanged(bool alive) => RefreshButtons();

        private void HandleAppearanceApplied()
        {
            var companion = CompanionHealth.Local;
            if (companion != null)
                PortraitCapture.Instance?.Capture(companion.Anchor, _portraitRT, _faceHeight, _distance);
        }

        private void ClearPortrait()
        {
            if (_portraitRT == null) return;
            var prev = RenderTexture.active;
            RenderTexture.active = _portraitRT;
            GL.Clear(true, true, Color.clear);
            RenderTexture.active = prev;
        }

        #endregion

        #region 가방 연결

        private void BindInventory(PlayerHealth player)
        {
            UnbindInventory();  // 두 번 구독하지 않게 먼저 푼다
            _player = player;
            PlayerHealth.LocalDeathStarted += RefreshButtons;
            _player.LocalDied += RefreshButtons;
            _player.LocalRespawned += RefreshButtons;
            if (player.TryGetComponent(out _inventory))
                _inventory.OnChanged += HandleInventoryChanged;
            RefreshButtons();
        }

        private void UnbindInventory()
        {
            PlayerHealth.LocalDeathStarted -= RefreshButtons;
            if (_player != null)
            {
                _player.LocalDied -= RefreshButtons;
                _player.LocalRespawned -= RefreshButtons;
                _player = null;
            }
            if (_inventory != null)
                _inventory.OnChanged -= HandleInventoryChanged;
            _inventory = null;
        }

        // 이벤트마다 넘겨주는 값이 달라서, 받아서 버리고 갱신만 부른다
        private void HandleInventoryChanged(int slotIndex) => RefreshButtons();

        #endregion

    }
}
