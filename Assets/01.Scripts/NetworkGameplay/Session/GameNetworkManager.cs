using System;
using System.Threading;
using System.Collections.Generic;
using System.Linq;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceProviders;
using Mirror;
using MessagePipe;
using VContainer;
using MySecondWorld.Save;
using MySecondWorld.Bundle;
using MySecondWorld.Combat.Monster;

#if UNITY_EDITOR
using UnityEditor;
#endif

namespace MySecondWorld.Network
{
    // Mirror 진입점. 콜백 수신 후 각 서비스에 위임한다.
    public class GameNetworkManager : NetworkManager, IGameNetworkManager
    {
        #region 인스펙터 설정
        [Header("네트워크 프리팹 카탈로그")]
        [SerializeField] private NetworkPrefabCatalogSO _prefabCatalog;
        public NetworkPrefabCatalogSO PrefabCatalog => _prefabCatalog;

        [Header("서버 / 월드 운영 설정")]
        [SerializeField] private ServerWorldConfigSO _worldConfig;
        public ServerWorldConfigSO WorldConfig => _worldConfig;

        [Header("존 / 포탈")]
        [Scene] public string defaultSubScene;           // FieldScene (마을) — 기본 스폰 존
        public ZoneDefinitionSO[] zones;                 // 모든 존 정의 (SO 배열). defaultSubScene도 포함.
        public ZonePortalSO[] portals;                   // 월드 간 전환 지점

        [Header("화면 페이드")]
        [SerializeField] private ScreenFadeUI _screenFadeUI;
        public ScreenFadeUI ScreenFadeUI => _screenFadeUI;
        #endregion

        #region 서버 운영 설정 접근자 (ServerWorldConfigSO 위임)
        public float ZoneCheckInterval => _worldConfig != null ? _worldConfig.zoneCheckInterval : 0.5f;
        public LayerMask GroundLayer => _worldConfig != null ? _worldConfig.groundLayer : default;
        public float FallRescueY => _worldConfig != null ? _worldConfig.fallRescueY : -50f;
        public Vector3 PortalSpawnPoint => _worldConfig != null ? _worldConfig.portalSpawnPoint : new Vector3(25.43f, 25f, 5.01f);
        public Vector3 PlazaTeleportPoint => _worldConfig != null ? _worldConfig.plazaTeleportPoint : new Vector3(-210f, 50f, 150f);
        public int MaxPlayersPerRoom => _worldConfig != null ? _worldConfig.maxPlayersPerRoom : DungeonRoomRegistry.DefaultMaxPlayersPerRoom;
        public float PortalFadeDuration => _worldConfig != null ? _worldConfig.portalFadeDuration : 0.3f;
        public float PortalAckTimeoutSeconds => _worldConfig != null ? _worldConfig.portalAckTimeoutSeconds : 15f;
        public float PortalReentryCooldownSeconds => _worldConfig != null ? _worldConfig.portalReentryCooldownSeconds : 2f;
        public float PortalCheckInterval => _worldConfig != null ? _worldConfig.portalCheckInterval : 0.1f;
        public float AutoSaveInterval => _worldConfig != null ? _worldConfig.autoSaveInterval : 60f;
        public int StartingGoldAmount => _worldConfig != null ? _worldConfig.startingGoldAmount : 1000;
        #endregion

        #region 런타임 상태 및 서비스 프로퍼티
        public bool ServerReady { get; private set; }    // 서버 씬 프리로드 완료 여부
        public CancellationTokenSource Cts { get; private set; }

        private readonly Dictionary<string, AsyncOperationHandle<SceneInstance>> _serverSceneHandles = new();

        // 존 씬 경로 → 그 씬에 들어있는 웨이브 스포너들.
        // 방이 열리고 닫힐 때 어떤 스포너를 깨울지 찾기 위한 캐시다.
        // SceneManager.GetSceneByPath로 그때그때 찾지 않는 이유는 아래 [S2] 주석과 같다 —
        // Addressables 번들 씬은 경로로 조회가 안 되는 경우가 있어서, 로드 시점에 잡아둔다.
        private readonly Dictionary<string, List<IRoomWaveSpawner>> _sceneSpawners = new();
        // 존 씬 경로 → 그 씬에 미리 배치된(웨이브 스폰이 아닌) NetworkMatch 목록.
        // 던전 씬은 방마다 다른 랜덤 matchId를 쓰므로, 씬 로드 시점엔 matchId를 못 정하고
        // 첫 방이 열릴 때(HandleRoomOpened) 그 방의 matchId를 받는다.
        private readonly Dictionary<string, List<NetworkMatch>> _sceneStaticMatches = new();
        // 서버가 ZoneDefinitionSO._npcSpawns 기준으로 동적 스폰한 월드 NPC 목록 (언로드 시 정리)
        private readonly List<GameObject> _serverSpawnedNpcs = new();
        private readonly HashSet<int> _bundleReadyConnIds = new(); // 번들 준비 완료된 connectionId 목록
        public bool IsBundleReady(int connId) => _bundleReadyConnIds.Contains(connId);

        private DungeonRoomRegistry _roomRegistry;
        private ServerSessionService _sessionService;
        private ServerPlayerPersistenceService _persistenceService;
        private ServerNpcMemoryService _npcMemoryService;
        private CompanionAdminService _companionService;
        private ServerZoneService _zoneService;
        private ClientSceneSyncService _clientSyncService;
        private ClientBundleSyncService _clientBundleService;
        private ClientMonsterPool _clientMonsterPool;   // 원격 클라의 몬스터 재사용 풀 (Host에선 안 만든다)
        private AddressableLabelLoader _zoneLoader;
        private SaveManager _saveManager;
        private IUIManager _uiManager;
        private ISubscriber<AddressablesProgressEvent> _progressSub;
        private IPublisher<AddressablesProgressEvent> _progressPub;
        private bool _isReturningToRobby;
        private bool _npcMemoryLoopRunning;   // NPC 기억 재전송 루프가 이미 돌고 있는지 (재접속 때 OnStartClient가 다시 불려도 루프가 겹치지 않게)

        public CompanionAdminService CompanionService => _companionService;
        public ServerZoneService ZoneService => _zoneService;
        public ServerPlayerPersistenceService PersistenceService => _persistenceService;
        public ServerNpcMemoryService NpcMemoryService => _npcMemoryService;

        public event System.Action OnClientStopped;

        public string NetworkAddress
        {
            get => networkAddress;
            set => networkAddress = value;
        }
        #endregion

        #region 의존성 주입 (VContainer)
        [Inject]
        private void Construct(
            AddressableLabelLoader zoneLoader,
            SaveManager saveManager,
            ISubscriber<AddressablesProgressEvent> progressSub,
            IPublisher<AddressablesProgressEvent> progressPub,
            IUIManager uiManager = null
            )
        {
            _zoneLoader = zoneLoader;
            _saveManager = saveManager;
            _progressSub = progressSub;
            _progressPub = progressPub;
            _uiManager = uiManager;
        }
        #endregion

        #region 유니티 생명주기
        // 클라이언트만 도는 케이스에서도 ExitingPlayMode 정리가 보장되도록 Awake에서 등록.
        public override void Awake()
        {
            // Mirror가 연결 끊김 시 MoveGameObjectToScene을 시도하지 않도록 방지
            offlineScene = "";
            base.Awake();
#if UNITY_EDITOR
            EditorApplication.playModeStateChanged += OnEditorPlayModeStateChanged;
#endif
        }

        public override void Start()
        {
            base.Start();
#if UNITY_SERVER && !UNITY_EDITOR
            Debug.Log("[Server] 헤드리스 모드 감지 (UNITY_SERVER) -> StartServer() 자동 실행");
            StartServer();
#endif
        }

        public override void OnDestroy()
        {
#if UNITY_EDITOR
            EditorApplication.playModeStateChanged -= OnEditorPlayModeStateChanged;
#endif
            base.OnDestroy();
        }

#if UNITY_EDITOR
        private void OnEditorPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.ExitingPlayMode) return;

            // "자기 자신 안에서 자신을 제거" = one-shot listener 패턴.
            // ExitingPlayMode 때 딱 한 번만 실행하고 자동으로 구독 해제하겠다는 의도
            EditorApplication.playModeStateChanged -= OnEditorPlayModeStateChanged;

            // offlineScene이 설정된 경우 StopServer() 내부 ServerChangeScene()이 모바일 클라이언트에
            // 씬 변경 메시지를 보내고 ACK를 기다리며 hang한다. 에디터 종료 시 씬 전환은 불필요하다.
            // offlineScene을 비워두면 StopHost() 내부에서 씬 전환을 시도하지 않아서 hang이 발생하지 않는다.
            // hang(프로그램이 멈춰서 아무것도 안 하는 상태 = 먹통) 방지용
            offlineScene = ""; // ← 씬 전환 자체를 막아버림

            if (NetworkServer.active)
            {
                StopHost();
            }
            else if (NetworkClient.isConnected || NetworkClient.active)
            {
                // 클라이언트 전용 종료 — KCP UDP 소켓 명시적 close
                StopClient();
                NetworkClient.Shutdown();
            }
        }
#endif
        #endregion

        #region 서버 측 로직
        // [S1] 서버 시작: 핸들러 등록 + 코루틴 시작
        public override void OnStartServer()
        {
            Debug.Log("[Server] OnStartServer");
            base.OnStartServer(); // Mirror가 onlineScene(MainScene)을 로드. 완료 후 → OnServerSceneChanged
            Cts = new CancellationTokenSource();
            if (_worldConfig == null)
                Debug.LogError("[Server] _worldConfig(ServerWorldConfigSO)가 연결되지 않았습니다 — 기본값으로 동작합니다.", this);

            _roomRegistry = new DungeonRoomRegistry(MaxPlayersPerRoom);

            // 던전은 씬 하나 안에 방이 여러 개 열린다. 방마다 자기 몬스터 세트를 가져야 하므로
            // 방 생명주기를 그 씬의 스포너에 그대로 전달한다.
            // 구체 스포너(MonsterWaveSpawner)에 직접 결합하지 않도록 IRoomWaveSpawner 인터페이스를 거친다.
            _roomRegistry.OnRoomOpened += HandleRoomOpened;
            _roomRegistry.OnRoomClosed += HandleRoomClosed;

            var sessions = new Dictionary<int, PlayerSession>();
            _npcMemoryService = new ServerNpcMemoryService(_saveManager, sessions);
            _persistenceService = new ServerPlayerPersistenceService(_saveManager, sessions, _npcMemoryService);
            _sessionService = new ServerSessionService(
                this, _roomRegistry, _persistenceService, StartingGoldAmount, sessions, _npcMemoryService);
            _companionService = new CompanionAdminService(_sessionService, _persistenceService, _prefabCatalog);
            _zoneService = new ServerZoneService(this, _sessionService, _roomRegistry);

            // 클라이언트가 보내는 메시지 → NetworkServer.RegisterHandler (서버가 받으니까)
            NetworkServer.RegisterHandler<BundleReadyMessage>(OnBundleReadyMessage);
            NetworkServer.RegisterHandler<SceneLoadedAckMessage>(_sessionService.OnSceneLoadedAck);
            NetworkServer.RegisterHandler<PortalSceneLoadedAckMessage>(_zoneService.OnPortalSceneLoadedAck);
            NetworkServer.RegisterHandler<NpcMemoryRequestMessage>(_npcMemoryService.OnNpcMemoryRequest);   // 클라 → 서버: 대화 기록 요청
            NetworkServer.RegisterHandler<NpcMemoryAppendMessage>(_npcMemoryService.OnNpcMemoryAppend);     // 클라 → 서버: 새 대화 한 쌍 업로드
            NetworkServer.RegisterHandler<NpcMemorySummaryMessage>(_npcMemoryService.OnNpcMemorySummary);   // 클라 → 서버: 요약 업로드
            NetworkServer.RegisterHandler<NpcMemoryRelationDeltaMessage>(_npcMemoryService.OnNpcMemoryRelationDelta); // 클라 → 서버: 대화 감정 평가(호감도 변화량)
            _zoneService.CheckZones(Cts.Token).Forget();
            _zoneService.CheckPortals(Cts.Token).Forget();
            AutoSaveLoop(Cts.Token).Forget();

            ValidatePortals(); // 포탈 SO 설정 실수(zoneA/zoneB 누락 등) 조기 검증
            ValidateZoneNpcs(); // 존별 동적 스폰 NPC의 카탈로그 등록 누락 조기 검증
        }

        private void ValidateZoneNpcs()
        {
            if (zones == null) return;

            foreach (ZoneDefinitionSO zone in zones)
            {
                if (zone == null || zone.NpcSpawns == null) continue;

                foreach (var entry in zone.NpcSpawns)
                {
                    if (entry.prefab == null)
                    {
                        Debug.LogError($"[NPC] {zone.name}의 _npcSpawns에 비어 있는 프리팹이 있습니다.", zone);
                        continue;
                    }

                    if (_prefabCatalog != null && !_prefabCatalog.ContainsNpc(entry.prefab))
                        Debug.LogError($"[NPC] {zone.name}의 NPC '{entry.prefab.name}'이 NetworkPrefabCatalogSO.Npcs에 등록되지 않았습니다 — 원격 클라에서 스폰 실패합니다.", zone);
                }
            }
        }

        // [S1-a] 포탈/월드 설정 오타 조기 검증
        // 서버 시작 시 1회 — worldId 오타/포탈 설정 실수를 조기에 잡아낸다
        private void ValidatePortals()
        {
            foreach (var group in zones.GroupBy(z => z.WorldId))
                Debug.Log($"[Portal] World '{group.Key}' — 존 {group.Count()}개");

            foreach (var portal in portals)
            {
                if (portal.zoneA == null || portal.zoneB == null)
                {
                    Debug.LogError($"[Portal] {portal.name} — zoneA/zoneB 중 비어있는 게 있음", portal);
                    continue;
                }

                if (portal.zoneA.WorldId == portal.zoneB.WorldId)
                    Debug.LogError($"[Portal] {portal.name} — zoneA/zoneB가 같은 World({portal.zoneA.WorldId})임, 포탈 의미 없음", portal);
            }
        }

        // 오토세이브. 1분마다 "지금 접속 중인 모든 플레이어"를 한 번에 저장. 비정상 종료에 대한 보험.
        private async UniTask AutoSaveLoop(CancellationToken ct)
        {
            try    // 서버 종료 시 ct가 취소되는 것 처리 — 루프 자체의 정상 종료
            {
                while (!ct.IsCancellationRequested)
                {
                    await UniTask.Delay(TimeSpan.FromSeconds(AutoSaveInterval), cancellationToken: ct);  // 먼저 기다리고 저장
                    _persistenceService.SaveAllPlayers();
                }
            }
            catch (OperationCanceledException) { } // 서버 종료 시 정상 종료
        }

        public override void OnStopServer()
        {
            Cts?.Cancel();
            Cts?.Dispose();
        }

        // [S2] 모든 존 씬을 서버에만 additive로 프리로드한다.
        // MoveGameObjectToScene(캐릭터 스폰)의 대상 씬이 서버에 로드되어 있어야 하기 때문
        public override void OnServerSceneChanged(string sceneName)
        {
            Debug.Log($"[Server] OnServerSceneChanged: {sceneName}");
            base.OnServerSceneChanged(sceneName);
            LoadAllZoneScenes().Forget();
        }

        private async UniTaskVoid LoadAllZoneScenes()
        {
            foreach (var zone in zones)
            {
                // 이미 로드된 씬은 스킵 (OnServerSceneChanged 재호출 대비)
                if (!_serverSceneHandles.ContainsKey(zone.sceneName))
                {
                    // Addressables 초기화 완료 대기 (이미 됐으면 즉시 반환)
                    await Addressables.InitializeAsync().ToUniTask();

                    var handle = Addressables.LoadSceneAsync(zone.sceneName, LoadSceneMode.Additive);
                    _serverSceneHandles[zone.sceneName] = handle;
                    await handle.ToUniTask();

                    // ★ await 이후 서버가 여전히 활성 상태인지 재확인
                    if (!NetworkServer.active) return;

                    // ★ additive 씬의 NetworkIdentity를 수동 Spawn
                    // Addressables 번들 씬은 GetSceneByPath로 못 찾을 수 있음 → handle.Result.Scene으로 직접 접근
                    Scene loadedScene = handle.Result.Scene;

                    // 방 생명주기에 반응할 스포너를 이 자리에서 잡아둔다.
                    // 나중에 씬 경로로 다시 찾으려 하면 번들 씬에서 실패할 수 있다.
                    var spawnersInScene = new List<IRoomWaveSpawner>();
                    var staticMatchesInScene = new List<NetworkMatch>();
                    bool isDungeon = _roomRegistry.IsDungeonScene(zone.sceneName);

                    foreach (GameObject rootObj in loadedScene.GetRootGameObjects())
                    {
                        spawnersInScene.AddRange(rootObj.GetComponentsInChildren<IRoomWaveSpawner>());

                        foreach (var netId in rootObj.GetComponentsInChildren<NetworkIdentity>())
                        {
                            // netId == 0 → 아직 Spawn 안 된 오브젝트 → Spawn 해줘야 함
                            // netId != 0 → 이미 Spawn 된 오브젝트 → 건드릴 필요 없음
                            if (netId.gameObject.activeInHierarchy && netId.netId == 0)
                                NetworkServer.Spawn(netId.gameObject);

                            if (netId.TryGetComponent(out NetworkMatch match))
                            {
                                if (isDungeon)
                                    // 던전은 방마다 다른 랜덤 matchId를 쓴다 — 씬 해시를 넣으면
                                    // 어떤 플레이어의 방 Guid와도 절대 안 맞아 옵저버에서 영원히 빠진다
                                    // ("서버엔 있는데 안 보이는데 때리는" 유령의 원인). 방이 열릴 때 세팅한다.
                                    staticMatchesInScene.Add(match);
                                else
                                    // ★ 필드류 씬은 방 개념이 없다 — 씬 경로 해시를 matchId로 바로 세팅
                                    match.matchId = SceneMatchId.GetMatchIdFromScene(zone.sceneName);
                            }
                        }
                    }

                    _sceneSpawners[zone.sceneName] = spawnersInScene;
                    _sceneStaticMatches[zone.sceneName] = staticMatchesInScene;

                    if (!isDungeon && zone.NpcSpawns != null && zone.NpcSpawns.Count > 0)
                        SpawnZoneNpcs(zone, loadedScene, SceneMatchId.GetMatchIdFromScene(zone.sceneName));
                }
            }

            ServerReady = true;
        }

        private void SpawnZoneNpcs(ZoneDefinitionSO zone, Scene loadedScene, Guid matchId)
        {
            int spawnedCount = 0;
            foreach (var entry in zone.NpcSpawns)
            {
                if (entry.prefab == null)
                {
                    Debug.LogError($"[Server] {zone.name} NPC 스폰 항목의 프리팹이 비어 있습니다.", zone);
                    continue;
                }

                GameObject npc = NpcFactory.Create(
                    entry.prefab,
                    entry.position,
                    Quaternion.Euler(entry.eulerAngles),
                    loadedScene,
                    matchId);

                if (npc != null)
                {
                    _serverSpawnedNpcs.Add(npc);
                    spawnedCount++;
                }
            }

            Debug.Log($"[Server] {zone.name} 월드 NPC 동적 스폰 완료: {spawnedCount}명");
        }

        // [S2-a] 방이 열렸다 → 그 씬 스포너들에 이 방 전용 몬스터 세트를 요청한다.
        private void HandleRoomOpened(string scenePath, System.Guid roomId)
        {
            // 씬에 미리 배치된(웨이브 스폰이 아닌) 보스/가드 등 고정물도 이 방의 matchId를 받는다.
            // 물리적으로 하나뿐인 고정물이라 여러 방이 동시에 열리면 마지막으로 연 방이 갖는다 —
            // 옵저버가 아예 없어 항상 유령이 되는 것보다는 낫다.
            if (_sceneStaticMatches.TryGetValue(scenePath, out var staticMatches))
            {
                foreach (var match in staticMatches)
                {
                    if (match != null)
                        match.matchId = roomId;
                }
            }

            if (!_sceneSpawners.TryGetValue(scenePath, out var spawners)) return;

            foreach (var spawner in spawners)
                spawner?.StartWaves(roomId);
        }

        // [S2-b] 방이 닫혔다(마지막 인원 퇴장) → 그 방 몬스터를 회수한다.
        // 안 하면 아무도 못 보는 몬스터가 씬에 계속 남아 서버 자원을 먹는다.
        private void HandleRoomClosed(string scenePath, System.Guid roomId)
        {
            if (!_sceneSpawners.TryGetValue(scenePath, out var spawners)) return;

            foreach (var spawner in spawners)
                spawner?.StopWaves(roomId);
        }

        // [S3] → ServerSessionService.AddPlayer로 위임
        public override void OnServerAddPlayer(NetworkConnectionToClient conn)
        {
            Debug.Log($"[Server] OnServerAddPlayer conn={conn.connectionId}");
            _sessionService.AddPlayer(conn);
        }

        // [S-End] 세이브 + 세션 정리
        public override void OnServerDisconnect(NetworkConnectionToClient conn)
        {
            // 호스트의 로컬 클라가 이미 끊긴 뒤 StopHost가 부르면 conn이 null이다. (인증에서 막혀서 세션이 만들어진 적 없음)
            // if문으로 걸러주지 않으면 password를 틀리게 입력하고 접속해도 씬 진입을 시도하기 때문에, 오류.
            if (conn == null) return;
            _bundleReadyConnIds.Remove(conn.connectionId);
            _sessionService?.RemovePlayer(conn);
            base.OnServerDisconnect(conn);
        }

        private void OnBundleReadyMessage(NetworkConnectionToClient conn, BundleReadyMessage msg)
        {
            _bundleReadyConnIds.Add(conn.connectionId);
        }

        // 씬 접근용 메서드
        public Scene GetServerScene(string sceneName)
        {
            if (_serverSceneHandles.TryGetValue(sceneName, out var handle))
                return handle.Result.Scene;

            // 폴백1: GetSceneByPath — Addressables 번들 씬은 이걸로 못 찾는 경우가 있다(경로/이름 형식 불일치).
            var byPath = SceneManager.GetSceneByPath(sceneName);
            if (byPath.IsValid()) return byPath;

            // 폴백2: 캐시 키가 zone.sceneName과 실제 로드된 씬의 path/name 표기가 달라서 어긋난 경우 대비 —
            // 지금 로드된 씬 전체를 이름 기준으로도 훑는다. 이게 필요했다는 자체가 zones[] 설정 어딘가
            // sceneName 문자열이 LoadAllZoneScenes가 캐싱한 값과 다르다는 신호이니 원본 데이터도 점검할 것.
            string fileName = System.IO.Path.GetFileNameWithoutExtension(sceneName);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var loaded = SceneManager.GetSceneAt(i);
                if (loaded.path == sceneName || loaded.name == fileName)
                    return loaded;
            }

            return default;
        }

        #endregion


        #region 클라이언트 및 UI 제어

        // [C1] 클라이언트 시작: 서비스 생성 + 핸들러 등록
        // 서버가 보내는 메시지 → NetworkClient.RegisterHandler (클라이언트가 받으니까)
        // -> ClientSceneSyncService.cs 로 이어짐
        public override void OnStartClient()
        {
            Debug.Log("[Client] OnStartClient");
            base.OnStartClient();
            _clientSyncService = new ClientSceneSyncService(this, _zoneLoader);
            _clientBundleService = new ClientBundleSyncService(_zoneLoader, _progressSub, _progressPub, _uiManager);

            if (_prefabCatalog != null)
            {
                if (NetworkServer.active)
                {
                    // Host는 클라 스폰 핸들러를 안 거치므로 카탈로그 전체를 기본 등록한다
                    RegisterCatalogPrefabs(_prefabCatalog.GetAllPrefabs());
                }
                else
                {
                    // 원격 클라: 비몬스터만 기본 등록, 몬스터는 바로 풀 핸들러로 등록(기본 등록→해제 중복 방지)
                    RegisterCatalogPrefabs(_prefabCatalog.GetNonMonsterPrefabs());
                    _clientMonsterPool?.Dispose();
                    _clientMonsterPool = new ClientMonsterPool();
                    _clientMonsterPool.RegisterSpawnHandlers(_prefabCatalog.Monsters);
                }
            }
            else if (!NetworkServer.active)
            {
                // 카탈로그 미연결 폴백: 인스펙터 spawnPrefabs 사용
                _clientMonsterPool?.Dispose();
                _clientMonsterPool = new ClientMonsterPool();
                _clientMonsterPool.RegisterSpawnHandlers(
                    spawnPrefabs.Where(p => p != null && p.TryGetComponent(out MonsterHealth _)));
            }

            // 왜 바닥 드롭 아이템(FloorItem) 관련 핸들러는 없는가?
            // 바닥 드롭 아이템(FloorItem.prefab)은 NetworkFloorItem이 프리팹에 이미 붙어있어
            // Registered Spawnable Prefabs 리스트에만 넣으면 NetworkManager 기본 로직이 알아서 등록해준다 — 커스텀 스폰 핸들러 불필요.

            NetworkClient.RegisterHandler<BundleRequiredMessage>(msg =>
                            _clientBundleService.OnBundleRequired(msg, destroyCancellationToken).Forget());
            NetworkClient.RegisterHandler<AdditiveSceneMessage>(_clientSyncService.OnAdditiveSceneMessage);
            NetworkClient.RegisterHandler<SpawnReadyMessage>(_clientSyncService.OnSpawnReadyMessage);
            NetworkClient.RegisterHandler<ScreenFadeMessage>(_clientSyncService.OnScreenFadeMessage);
            NetworkClient.RegisterHandler<PlayerSceneChangedMessage>(_clientSyncService.OnPlayerSceneChangedMessage);
            NetworkClient.RegisterHandler<NpcMemoryResponseMessage>(NpcMemoryClient.OnResponse);        // 서버 → 클라: 대화 기록 응답
            NetworkClient.RegisterHandler<NpcMemoryAckMessage>(NpcMemoryClient.OnAck);                  // 서버 → 클라: 업로드 확인(Ack)
            NetworkClient.RegisterHandler<NpcMemorySummaryAckMessage>(NpcMemoryClient.OnSummaryAck);    // 서버 → 클라: 요약 업로드 확인
            NetworkClient.RegisterHandler<NpcMemoryServerStateMessage>(NpcMemoryClient.OnServerState);  // 서버 → 클라: 호감도·퀘스트 갱신
            NetworkClient.RegisterHandler<NpcMemoryRelationDeltaAckMessage>(NpcMemoryClient.OnRelationDeltaAck); // 서버 → 클라: 감정 평가 확인

            // 재접속(OnStartClient 재호출) 때 루프가 겹치지 않게 한 번만
            // 서버 Ack를 못 받은 NPC 대화 한 쌍을 1초마다 점검해 재전송하는 Loop문
            if (!_npcMemoryLoopRunning)
            {
                _npcMemoryLoopRunning = true;
                NpcMemoryRetryLoop(destroyCancellationToken).Forget();
            }
        }

        // [클라 종료] 몬스터 풀을 비운다. 직후 Mirror가 남은 몬스터를 반납하면 풀이 Destroy로 처리한다
        public override void OnStopClient()
        {
            base.OnStopClient();
            _clientMonsterPool?.Dispose();
            _clientMonsterPool = null;
        }

        private void RegisterCatalogPrefabs(IEnumerable<GameObject> prefabs)
        {
            int count = 0;
            var registeredAssetIds = new HashSet<uint>();

            foreach (GameObject prefab in prefabs)
            {
                if (prefab == null || prefab == playerPrefab) continue;

                if (!prefab.TryGetComponent(out NetworkIdentity identity))
                {
                    Debug.LogWarning($"[GameNetworkManager] '{prefab.name}'에 NetworkIdentity가 없어 등록에서 제외합니다.", prefab);
                    continue;
                }

                if (!registeredAssetIds.Add(identity.assetId))
                {
                    Debug.LogWarning($"[GameNetworkManager] '{prefab.name}'의 assetId({identity.assetId})가 중복되어 등록에서 제외합니다.", prefab);
                    continue;
                }

                if (NetworkClient.prefabs.ContainsKey(identity.assetId)) continue;

                NetworkClient.RegisterPrefab(prefab);
                count++;
            }

            Debug.Log($"[GameNetworkManager] 카탈로그 프리팹 직접 등록 완료: {count}개");
        }

        public override void OnClientConnect()
        {
            base.OnClientConnect();
            Debug.Log("[Client] OnClientConnect — 연결 성공, 인증 대기");
        }

        public override void OnClientDisconnect()
        {
            base.OnClientDisconnect();
            Debug.LogWarning("[Client] OnClientDisconnect — 연결 끊김 또는 타임아웃");

            if (_screenFadeUI != null) 
                _screenFadeUI.ResetFade();

            OnClientStopped?.Invoke();

            if (SceneManager.GetActiveScene().name != "OpenWorldRobby" && !_isReturningToRobby)
            {
#if UNITY_EDITOR
                if (EditorApplication.isPlayingOrWillChangePlaymode && EditorApplication.isPlaying)
#endif
                {
                    CleanupAndReturnToRobbyAsync().Forget();
                }
            }
        }

        public void SetServerAddress(string address)
        {
            if (!string.IsNullOrEmpty(address))
            {
                networkAddress = address.Trim();
                Debug.Log($"[Network] Server address updated to '{networkAddress}'");
            }
        }

        public void ToggleHost(bool isOn)
        {
#if UNITY_SERVER && !UNITY_EDITOR
            // 서버 빌드에서는 StartServer()가 자동 구동되므로 Host 토글 무시
            return;
#else
            if (isOn) StartHost();
            else CleanupAndReturnToRobbyAsync().Forget();
#endif
        }

        public void ToggleClient(bool isOn)
        {
#if UNITY_SERVER && !UNITY_EDITOR
            return;
#else
            if (isOn) StartClient();
            else CleanupAndReturnToRobbyAsync().Forget();
#endif
        }

        public void CoverScreen()                       // 접속 중 화면을 즉시 덮고 클릭을 막는다
        {
            if (_screenFadeUI != null) _screenFadeUI.FadeOut(0f).Forget();
        }

        public void RevealScreen(float duration = 0.5f) // 플레이어가 준비되면 서서히 걷는다
        {
            if (_screenFadeUI != null) _screenFadeUI.FadeIn(duration).Forget();
        }

        public async UniTask UnloadAllServerScenesAsync()
        {
            foreach (GameObject npc in _serverSpawnedNpcs)
            {
                if (npc == null) continue;
                if (NetworkServer.active) NetworkServer.Destroy(npc);
                else Destroy(npc);
            }
            _serverSpawnedNpcs.Clear();

            var handles = _serverSceneHandles.Values.ToList();
            _serverSceneHandles.Clear();
            _sceneSpawners.Clear();
            _sceneStaticMatches.Clear();
            ServerReady = false;

            foreach (var handle in handles)
            {
                if (handle.IsValid())
                {
                    try
                    {
                        await Addressables.UnloadSceneAsync(handle, true).ToUniTask();
                    }
                    catch (System.Exception e)
                    {
                        Debug.LogWarning($"[Server] UnloadSceneAsync 예외 (무시): {e.Message}");
                    }
                }
            }
        }

        public async UniTask CleanupAndReturnToRobbyAsync()
        {
#if UNITY_EDITOR
            if (!EditorApplication.isPlayingOrWillChangePlaymode || !EditorApplication.isPlaying)
                return;
#endif
            if (_isReturningToRobby) return;
            _isReturningToRobby = true;

            try
            {
                Debug.Log("[Network] 로비(OpenWorldRobby) 복귀 및 씬 정리 시작...");

                // 1. 네트워크 종료 (Host / Client 구분)
                if (NetworkServer.active && NetworkClient.isConnected)
                {
                    StopHost();
                }
                else if (NetworkClient.isConnected || NetworkClient.active)
                {
                    StopClient();
                }

                // 2. 클라이언트 Addressables 서브씬 언로드
                if (_clientSyncService != null)
                {
                    await _clientSyncService.UnloadAllScenesAsync();
                }

                // 3. 서버 Addressables 서브씬 언로드 (호스트인 경우)
                await UnloadAllServerScenesAsync();

                // 4. 존 에셋번들 라벨 참조 정리
                if (_zoneLoader != null && zones != null)
                {
                    _zoneLoader.ReleaseAllZoneLabels(zones.Select(z => z.ZoneAssetLabel?.labelString));
                }

                // 5. OpenWorldRobby 씬으로 복귀 (Single 모드로 MainScene 및 잔여 씬 일괄 언로드)
                const string robbySceneName = "OpenWorldRobby";
                if (SceneManager.GetActiveScene().name != robbySceneName)
                {
                    var op = SceneManager.LoadSceneAsync(robbySceneName, LoadSceneMode.Single);
                    if (op != null)
                    {
                        await op.ToUniTask();
                        Debug.Log("[Network] OpenWorldRobby 씬 로드 완료");
                    }
                }

                // 6. UI 정리: LoginUI를 제외한 모든 상시/팝업 UI 일괄 정리 및 페이드 리셋
                _uiManager?.ResetToLobbyState();
                if (_screenFadeUI != null)
                {
                    _screenFadeUI.ResetFade();
                }
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[Network] 로비 복귀 중 오류 발생: {e}");
            }
            finally
            {
                _isReturningToRobby = false;
            }
        }

        public void CleanupAndReturnToRobby()
        {
            CleanupAndReturnToRobbyAsync().Forget();
        }

        // 서버 Ack를 못 받은 NPC 대화 한 쌍을 1초마다 점검해 재전송한다
        private async UniTaskVoid NpcMemoryRetryLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                await UniTask.Delay(1000, DelayType.UnscaledDeltaTime, cancellationToken: ct);
                NpcMemoryClient.Tick();
            }
        }

        #endregion
    }
}

/*
서버                                      클라이언트
────                                      ──────

[Host/Client 버튼 클릭]
  └─ OnStartServer()
       ├─ BundleReadyMessage 핸들러 등록
       ├─ SceneLoadedAckMessage 핸들러 등록
       └─ CheckZones 루프 시작 (0.5초 간격, isSpawned=true 플레이어만)

  └─ OnStartClient()
       ├─ BundleRequiredMessage 핸들러 등록 → ClientBundleSyncService
       ├─ AdditiveSceneMessage 핸들러 등록 → ClientSceneSyncService
       └─ SpawnReadyMessage 핸들러 등록 → ClientSceneSyncService

OnServerAddPlayer(conn)
  └─ PrepareAndSpawn(conn)
       └─ BundleRequiredMessage 전송 ──→  번들 다운로드 시작 (UI 표시)
                                           └─ 완료 시 BundleReadyMessage 전송

   BundleReadyMessage     ←──────────   "번들 됐어!"

OnBundleReadyMessage(conn)
  └─ _bundleReadyConnIds에 기록
       └─ PrepareAndSpawn WaitUntil 해제

PrepareAndSpawn(cont.)
  ├─ AdditiveSceneMessage 전송  ──→  씬 로드 시작 (번들 이미 캐시됨)
  └─ SpawnReadyMessage 전송    ──→  _expectedSceneLoads = 1

                                         씬 로드 완료
   SceneLoadedAckMessage  ←──────────   "씬 됐어!"

OnSceneLoadedAck(conn)
  └─ SpawnPlayer()   ← 조건 분기 없이 항상 스폰

SpawnPlayer(conn)
  ├─ playerPrefab Instantiate
  ├─ NetworkServer.AddPlayerForConnection
  ├─ MoveGameObjectToScene
  └─ session.isSpawned = true
       └─ CheckZones 루프 대상에 포함됨
*/