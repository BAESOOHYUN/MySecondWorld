using System;
using System.Collections.Generic;
using System.Linq;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;
using Mirror;
using MySecondWorld.Save;
using MySecondWorld.Foundation;

namespace MySecondWorld.Network
{
    // 플레이어 세션 소유자 (서버 전용).
    //  - 접속 흐름 : 세션 생성 → 번들·씬 로드 지시 → 캐릭터 스폰 → 퇴장 시 저장·정리
    //    (세이브를 만들고 되살리는 일은 ServerPlayerPersistenceService)
    //  - 초기 지급   : 시작 골드 지급
    public class ServerSessionService
    {
        #region 필드
        // ── 서비스·표 ──
        private readonly GameNetworkManager _manager;
        private readonly DungeonRoomRegistry _roomRegistry;
        private readonly ServerPlayerPersistenceService _persistence;
        private readonly ServerNpcMemoryService _npcMemoryService;
        
        // ── 시작 골드 ──
        private readonly int _startingGoldAmount;

        // ── 접속 때 읽은 세이브 (connectionId별). 스폰에서 꺼내 쓰고 버린다 ──
        private readonly Dictionary<int, SaveData> _loadedSaves = new();

        // ── 세션 장부 ──
        public Dictionary<int, PlayerSession> Sessions { get; } = new();
        #endregion

        #region 생성자
        public ServerSessionService(
            GameNetworkManager manager,
            DungeonRoomRegistry roomRegistry,
            ServerPlayerPersistenceService persistence,
            int startingGoldAmount,
            Dictionary<int, PlayerSession> sessions,
            ServerNpcMemoryService npcMemoryService
            )
        {
            _manager = manager;
            _roomRegistry = roomRegistry;
            _persistence = persistence;
            _startingGoldAmount = startingGoldAmount;
            Sessions = sessions;
            _npcMemoryService = npcMemoryService;
        }
        #endregion

        #region 접속 흐름

        // [S3] 세션 생성 + PrepareAndSpawn 시작
        // Mirror 기본: base.OnServerAddPlayer(conn)에서 바로 캐릭터를 만들지만,
        // 씬이 먼저 로드된 후에 스폰해야 하므로 base를 부르지 않는다.
        public void AddPlayer(NetworkConnectionToClient conn)
        {
            Debug.Log($"[Session] AddPlayer conn={conn.connectionId}");
            // 같은 playerId로 이미 세션 존재 시 → 기존 세션 정리 (재접속 처리)
            string playerId = conn.authenticationData as string;
            if (!string.IsNullOrEmpty(playerId))
            {
                var stale = Sessions.FirstOrDefault(s => s.Value.playerId == playerId);
                if (stale.Value != null)
                {
                    if (NetworkServer.connections.TryGetValue(stale.Key, out var oldConn))
                        oldConn.Disconnect();
                    Sessions.Remove(stale.Key);
                    _loadedSaves.Remove(stale.Key);
                }
            }

            PlayerSession session = new PlayerSession
            {
                loadedScenes = new HashSet<string>(),
                playerId = conn.authenticationData as string
            };

            Sessions.Add(conn.connectionId, session);
            PrepareAndSpawn(conn).Forget();
        }

        // [S4] 클라이언트에게 씬 로드 지시 + 스폰 위치 저장
        // 초기 접속은 번들/씬 로드는 PrepareAndSpawn이 담당
        public async UniTaskVoid PrepareAndSpawn(NetworkConnectionToClient conn)
        {
            Debug.Log($"[Session] PrepareAndSpawn 시작 conn={conn.connectionId}");
            await UniTask.WaitUntil(() => _manager.ServerReady, cancellationToken: _manager.Cts.Token);
            Debug.Log($"[Session] ServerReady 통과");
            // 서버 준비 대기 중 이 클라이언트(conn)가 먼저 연결을 끊으면 RemovePlayer가 세션을 삭제
            // Sessions[conn.connectionId] 직접 접근 시 KeyNotFoundException 발생
            if (!Sessions.TryGetValue(conn.connectionId, out var session))
            {
                Debug.Log("[Session] 세션 없음 → return");
                return;
            }

            // 세이브 파일은 접속당 여기서 한 번만 읽는다. 스폰·복원은 이 값을 이어서 쓴다
            var saveData = _persistence.Load(session.playerId);
            var hasSpawnData = saveData.HasValue;
            session.isNewPlayer = !hasSpawnData;
            if (hasSpawnData)
                _loadedSaves[conn.connectionId] = saveData.Value;

            string spawnScene = !string.IsNullOrEmpty(_manager.defaultSubScene) ? _manager.defaultSubScene : "Assets/00.Scenes/FieldScene.unity";
            Vector3 spawnPosition;

            if (hasSpawnData)
            {
                // 세이브 데이터가 있으면 → 저장된 씬 + 위치 사용
                spawnScene = saveData.Value.lastSceneNames != null && saveData.Value.lastSceneNames.Length > 0
                    ? saveData.Value.lastSceneNames[0]
                    : spawnScene;
                spawnPosition = saveData.Value.lastPosition;
                session.recruitedCompanionIds = saveData.Value.recruitedCompanionIds ?? Array.Empty<string>();
                session.companionAlive = saveData.Value.companionAlive;
                session.companionPresent = saveData.Value.companionPresent;
            }
            else
            {
                // 신규 플레이어 초기 스폰 지점 (ServerWorldConfigSO.portalSpawnPoint)
                spawnPosition = _manager.PortalSpawnPoint;
            }

            session.pendingSpawnPosition = spawnPosition;
            session.pendingSpawnScene = spawnScene;

            // spawnScene에 해당하는 번들 메시지도 전송
            var zone = _manager.zones != null ? _manager.zones.FirstOrDefault(z => z.sceneName == spawnScene) : null;
            bool isLocalHost = NetworkServer.localConnection != null
                            && conn == NetworkServer.localConnection;

            if (!isLocalHost)
            {
                var labels = new List<string> { "character_parts" };

                if (zone != null && !string.IsNullOrEmpty(zone.ZoneAssetLabel?.labelString))
                    labels.Add(zone.ZoneAssetLabel.labelString);

                foreach (var label in labels)
                    session.sentBundleLabels.Add(label);

                conn.Send(new BundleRequiredMessage { labels = labels.ToArray() });

                // 번들 전부(캐릭터 파츠 + 존) 완료까지 대기 — 씬 로드/스폰은 이 아래에서만 진행됨
                await UniTask.WaitUntil(() =>
                    _manager.IsBundleReady(conn.connectionId) || !Sessions.ContainsKey(conn.connectionId),
                    cancellationToken: _manager.Cts.Token);
                // 세션이 없으면 return (연결 끊김)
                if (!Sessions.TryGetValue(conn.connectionId, out session))
                    return;
            }
            // 번들 완료 확인 후 씬 로드 지시
            conn.Send(new AdditiveSceneMessage { sceneName = spawnScene, load = true });
            // LoadSceneForPlayer(ServerZoneService)를 안 거치는 경로라 loadedScenes에 수동 등록해야 한다.
            // 빠뜨리면 첫 CheckZones 틱이 스폰 씬까지 "신규"로 판정해 중복 로드 지시를 보낸다.
            session.loadedScenes.Add(spawnScene);
            conn.Send(new SpawnReadyMessage { sceneCount = 1 });
        }

        // [S5] ACK 수신 → 캐릭터 생성 + 씬 이동
        // 클라이언트가 씬 로드 완료 ACK를 보내면 서버가 캐릭터를 스폰한다. (S1에서 핸들러 등록)
        public void OnSceneLoadedAck(NetworkConnectionToClient conn, SceneLoadedAckMessage msg)
        {
            Debug.Log($"[Session] OnSceneLoadedAck conn={conn.connectionId}");
            SpawnPlayer(conn);  // 씬 ACK 오면 항상 스폰 (번들은 이미 완료됨)
        }

        public void SpawnPlayer(NetworkConnectionToClient conn)
        {
            Debug.Log($"[Session] SpawnPlayer 호출 conn={conn.connectionId}");
            // 그 사이 접속이 끊겨 세션이 사라졌으면 스폰하지 않는다
            if (!Sessions.TryGetValue(conn.connectionId, out var session)) return;

            // Instantiate 시점부터 올바른 위치에 생성해야 Spawn 메시지에 정확한 위치가 포함됨.
            // 위치는 PrepareAndSpawn에서 이미 확정됐으므로 여기서 다시 뽑지 않는다 —
            // PrepareAndSpawn에서 결정해 둔 스폰 위치를 그대로 사용한다.
            Vector3 spawnPos = session.pendingSpawnPosition;

            // base.OnServerAddPlayer(conn) 대신 직접 인스턴스화 (위치 보정 위해)
            GameObject player = MySecondWorld.Network.Player.PlayerFactory.Create(_manager.playerPrefab, spawnPos, Quaternion.identity);
            if (player == null)
                return;

            // 접속 때 읽어 둔 세이브를 꺼낸다 (신규 플레이어는 없음)
            bool hasSave = _loadedSaves.Remove(conn.connectionId, out var saved);
            if (hasSave)
                _persistence.RestoreAppearance(player, saved);

            // AddPlayerForConnection이 불리면 스폰 메시지가 만들어져 나간다.
            // 그 전에 SyncVar를 채워 두면 처음 보는 클라이언트도 이름을 한 번에 받을수 있다.
            // session.playerId는 로그인 때 conn.authenticationData에서 가져온 아이디다.
            if (player.TryGetComponent(out NameTag nameTag))
                nameTag.ServerSetName(session.playerId);

            NetworkServer.AddPlayerForConnection(conn, player);

            // 신규 플레이어에게만 시작 골드 지급 (재접속 시 중복 지급 방지)
            if (session.isNewPlayer)
                GrantStartingGold(conn);
            else if (hasSave)
                _persistence.RestoreAll(conn, saved);

            // 신규 플레이어는 시작 골드 지급 후, 기존 플레이어는 세이브 복원 후에 해금 목록 전체를 클라에 처음 보낸다.
            // (이 호출 이후부터는 새로 해금될 때마다 자동으로 보낸다. 복원 중 DoAdd 때는 보내지 않는다)
            conn.GetPlayerComponent<NetworkCharacterAppearance>()?.ServerSendUnlockedKeys();

            session.currentScene = session.pendingSpawnScene;
            var targetScene = _manager.GetServerScene(session.currentScene);
            if (targetScene.IsValid() && targetScene.isLoaded && conn.identity != null)
            {
                var playerGo = conn.identity.gameObject;
                if (playerGo.transform.parent != null)
                    playerGo.transform.SetParent(null);
                SceneManager.MoveGameObjectToScene(playerGo, targetScene);
            }

            // 스폰 직후 lastSafePosition 초기화:
            // zone bounds 체크 실패해도 즉시 텔레포트되지 않도록 안전 위치를 스폰 위치로 세팅
            session.lastSafePosition = session.pendingSpawnPosition;
            session.lastSafeScene = session.currentScene;
            session.fallTimer = 0f;
            session.isSpawned = true;

            // 첫 접속 시 씬이 던전인지 판별하여 matchId ← roomId 배정
            if (_roomRegistry.IsDungeonScene(session.currentScene))
            {
                var roomId = _roomRegistry.AssignRoom(session.currentScene, conn.connectionId, out bool isNewRoom);
                conn.GetPlayerComponent<NetworkMatch>().matchId = roomId;
                session.roomId = roomId;

                // 시연용 오버레이에 방을 알려준다(컴포넌트가 없으면 조용히 건너뜀)
                conn.GetPlayerComponent<RoomIdDisplay>()?.SetRoom(roomId, session.currentScene);

                // matchId를 세팅한 '뒤에' 스폰을 알린다.
                // 순서가 반대면 몬스터가 스폰되는 시점에 이 플레이어가 아직 옛 match라
                // 옵저버에서 빠지고, 서버에만 있는 안 보이는 몬스터가 된다.
                if (isNewRoom)
                    _roomRegistry.NotifyRoomOpened(session.currentScene, roomId);
            }
            else
            {
                // session.roomId는 Guid.Empty 그대로 — 던전 방이 아니니까
                conn.GetPlayerComponent<NetworkMatch>().matchId
                    = SceneMatchId.GetMatchIdFromScene(session.currentScene);
                conn.GetPlayerComponent<RoomIdDisplay>()?.SetRoom(Guid.Empty, session.currentScene);
            }
        }

        // [S-End] 세이브 + 세션 정리 (OnServerDisconnect에서 호출)
        public void RemovePlayer(NetworkConnectionToClient conn)
        {
            // 1. playerNames 정리 — 세션이 만들어지기 전(인증만 통과하고 끊김)에도 이름이 남지 않게 if 바깥으로
            if (conn.authenticationData is string username)
                PlayerAuthenticator.playerNames.Remove(username);

            if (Sessions.TryGetValue(conn.connectionId, out var session))
            {
                // 2. 세이브
                _persistence.SavePlayer(conn, session);

                if (session.companionIdentity != null)
                    NetworkServer.Destroy(session.companionIdentity.gameObject);

                // 3. 던전 룸 퇴장 — 방 슬롯 반환해야 다른 플레이어가 입장 가능
                if (session.roomId != Guid.Empty)
                    _roomRegistry.LeaveRoom(session.currentScene, conn.connectionId);

                // 4. 세션 제거
                session.sentBundleLabels.Clear();
                _loadedSaves.Remove(conn.connectionId);
                Sessions.Remove(conn.connectionId);
                // ※ Clear는 반드시 SavePlayer보다 뒤에 있어야 함.
                // (먼저 지우면 BuildSave가 null을 돌려주고, 옛 세이브가 유지되어 이번 접속의 대화가 사라지기 때문)
                _npcMemoryService.ClearConnection(conn.connectionId);
            }
        }

        #endregion

        #region 신규 플레이어 초기 지급

        // 신규 플레이어 첫 스폰 시 시작 골드 지급
        private void GrantStartingGold(NetworkConnectionToClient conn)
        {
            if (conn.identity == null) return;

            var actions = conn.GetPlayerComponent<NetworkInventoryActions>();
            if (actions == null)
            {
                Debug.LogWarning($"[Session] conn={conn.connectionId}의 플레이어에 NetworkInventoryActions가 없음");
                return;
            }

            actions.ServerAddGold(_startingGoldAmount);
            Debug.Log($"[Session] conn={conn.connectionId}에게 골드 {_startingGoldAmount} 지급");
        }

        #endregion
    }
}