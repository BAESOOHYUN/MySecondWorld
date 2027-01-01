using System;
using System.Collections.Generic;
using UnityEngine;
using VContainer;
using MessagePipe;
using MySecondWorld.Foundation;
using MySecondWorld.Network;

namespace MySecondWorld.UI
{
    public class UIManager : MonoBehaviour, IUIManager
    {
        [Header("상시 캔버스")]
        [SerializeField] private GameObject _menuCanvas;
        [SerializeField] private GameObject _loginCanvas;
        [SerializeField] private GameObject _chatCanvas;
        [SerializeField] private GameObject _joystickCanvas;
        [SerializeField] private GameObject _combatHUDCanvas;
        [SerializeField] private GameObject _debugCanvas;

        [Header("서브 캔버스 (초기 비활성)")]
        [InspectorNote("아래 목록에 등록된 서브 캔버스는 프리팹 저장 시 / Play 진입 직전에 자동으로 비활성화됩니다.\n에디터에서 작업할 때는 마음껏 켜고 편집하셔도 됩니다.")]
        [SerializeField] private List<GameObject> _subCanvases = new();
        [SerializeField] private SharedScreenUI _sharedScreenUI;
        [SerializeField] private ToastBannerUI _toastBanner;

        private IDisposable _authSubscription;

        [Inject]
        private void Construct(ISubscriber<AuthStateChangedEvent> authSub)
        {
            _authSubscription = authSub.Subscribe(OnAuthStateChanged);
        }

        private void Awake()
        {
            EnsureCanvasReferences();
            ResetToLobbyState();
            SharedScreenInteraction.ScreenEntered += HandleSharedScreenEntered;
            SharedScreenInteraction.ScreenExited += HandleSharedScreenExited;
            NpcMemoryClient.OnServerStateUpdated += HandleNpcServerState;
        }

        private void OnDestroy()
        {
            _authSubscription?.Dispose();
            SharedScreenInteraction.ScreenEntered -= HandleSharedScreenEntered;
            SharedScreenInteraction.ScreenExited -= HandleSharedScreenExited;
            NpcMemoryClient.OnServerStateUpdated -= HandleNpcServerState;
        }

        private void HandleSharedScreenEntered(SharedScreenController controller)
        {
            if (_sharedScreenUI == null) return;
            _sharedScreenUI.Init(controller);
            _sharedScreenUI.gameObject.SetActive(true);
        }

        private void HandleSharedScreenExited()
        {
            if (_sharedScreenUI != null)
                _sharedScreenUI.gameObject.SetActive(false);
        }

        // 호감도가 변하면 상단 알림을 띄운다.
        // 같은 NPC의 NPCBrain이 둘 이상일 수 있어(NPC_Ari·Companion_Ari) 여기 한 곳에서만 구독한다
        private void HandleNpcServerState(NpcMemoryServerStateMessage msg)
        {
            if (_toastBanner == null || Mathf.Abs(msg.relationDelta) < 0.5f) return;

            if (!NpcMemoryClient.TryGetNpcName(msg.npcKey, out var npcName)) npcName = "NPC";
            _toastBanner.Show($"{npcName}의 호감도 {msg.relationDelta:+0;-0}");
        }

        private void EnsureCanvasReferences()
        {
            if (_combatHUDCanvas == null)
            {
                var t = transform.Find("CombatHUDCanvas");
                if (t != null) _combatHUDCanvas = t.gameObject;
            }
            if (_debugCanvas == null)
            {
                var t = transform.Find("DebugCanvas");
                if (t != null) _debugCanvas = t.gameObject;
            }
            if (_sharedScreenUI == null)
                _sharedScreenUI = GetComponentInChildren<SharedScreenUI>(true);
        }

        private void OnAuthStateChanged(AuthStateChangedEvent evt)
        {
            if (evt.IsAuthenticated)
                SetGameState();
            else
                ResetToLobbyState();
        }

        private void SetCanvasActive(GameObject go, bool active)
        {
            if (go == null) return;
            go.SetActive(active);
            if (active)
            {
                var canvas = go.GetComponent<Canvas>();
                if (canvas != null && !canvas.enabled)
                {
                    canvas.enabled = true;
                }
            }
        }

        private void SetLobbyState()
        {
            SetCanvasActive(_loginCanvas, true);
            SetCanvasActive(_menuCanvas, false);
            SetCanvasActive(_chatCanvas, false);
            SetCanvasActive(_joystickCanvas, false);
            SetCanvasActive(_combatHUDCanvas, false);
            SetCanvasActive(_debugCanvas, false);
        }

        private void SetGameState()
        {
            SetCanvasActive(_loginCanvas, false);
            SetCanvasActive(_menuCanvas, true);
            SetCanvasActive(_chatCanvas, true);
            SetCanvasActive(_joystickCanvas, true);
            SetCanvasActive(_combatHUDCanvas, true);
            SetCanvasActive(_debugCanvas, true);
        }

        public void ResetToLobbyState()
        {
            // 1. UIManager 하위의 서브 캔버스(상점, NPC메뉴, 대화창, 공유화면 등) 정리 및 Canvas.enabled 정상화
            foreach (Transform child in transform)
            {
                if (child.name.Contains("ScreenFade"))
                    continue;

                // ShopUI, NPCMenuUI는 자체적으로 Canvas.enabled를 제어하므로 Close() 호출
                var shop = child.GetComponent<ShopUI>();
                if (shop != null)
                {
                    shop.Close();
                    continue;
                }

                var npcMenu = child.GetComponent<NPCMenuUI>();
                if (npcMenu != null)
                {
                    npcMenu.Close();
                    continue;
                }

                var deathUI = child.GetComponent<PlayerDeathUI>();
                if (deathUI != null)
                {
                    deathUI.Close();
                    continue;
                }

                var dialogueUI = child.GetComponent<NPCDialogueUI>();
                if (dialogueUI != null)
                {
                    dialogueUI.Close();
                    continue;
                }

                // 일반 캔버스들은 Canvas 컴포넌트가 반드시 활성화(enabled=true) 상태여야
                // 차후 GameObject.SetActive(true) 시 정상 렌더링됨
                var canvas = child.GetComponent<Canvas>();
                if (canvas != null && !canvas.enabled)
                {
                    canvas.enabled = true;
                }

                if (child.gameObject == _loginCanvas)
                {
                    child.gameObject.SetActive(true);
                    continue;
                }

                // 상시 캔버스 외 서브 캔버스(인벤토리, 커스터마이징, 사망창, 대화창, 공유화면 등) 비활성화
                if (child.gameObject != _menuCanvas &&
                    child.gameObject != _chatCanvas &&
                    child.gameObject != _joystickCanvas &&
                    child.gameObject != _combatHUDCanvas &&
                    child.gameObject != _debugCanvas)
                {
                    child.gameObject.SetActive(false);
                }
            }

            // 2. 상시 캔버스 상태 확정 (LoginCanvas ON, 나머지 상시 캔버스 OFF)
            SetLobbyState();
        }

        public T GetCanvas<T>() where T : Component => GetComponentInChildren<T>(true);

        // 에디터 가드(프리팹 저장·Play 진입 직전)가 호출해 초기 비활성 대상을 일괄 끈다
        public int DeactivateSubCanvases()
        {
            if (_subCanvases == null) return 0;

            int count = 0;
            foreach (var canvas in _subCanvases)
            {
                if (canvas != null && canvas.activeSelf)
                {
                    canvas.SetActive(false);
                    count++;
                }
            }
            return count;
        }

        [ContextMenu("서브 캔버스 일괄 비활성화")]
        private void DeactivateSubCanvasesMenu() => DeactivateSubCanvases();
    }
}
