using System;
using System.Collections.Generic;
using System.Linq;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;
using Mirror;
using Cleverous.VaultInventory;
using Cleverous.VaultSystem;
using MySecondWorld.Save;
using MySecondWorld.Customization;
using MySecondWorld.Combat.Companion;
using MySecondWorld.Network.Companion;
using MySecondWorld.Foundation;
using MySecondWorld.Inventory;

namespace MySecondWorld.Network
{
    using Inventory = Cleverous.VaultInventory.Inventory;

    // 플레이어 세션 소유자 (서버 전용).
    //  - 접속 흐름 : 세션 생성 → 번들·씬 로드 지시 → 캐릭터 스폰 → 퇴장 시 저장·정리
    //  - 컴패니언  : 영입, 접속 시 재소환
    //  - 저장·복원 : 인벤토리·외형·도감·장착 칸·위치·컴패니언 상태를 세이브로 만들고 되살림
    //  - 테스트/디버그 : 시작 골드·테스트 킷 지급
    public class ServerSessionService
    {
        #region 필드
        // ── 서비스·표 ──
        private readonly GameNetworkManager _manager;
        private readonly DungeonRoomRegistry _roomRegistry;
        private readonly SaveManager _saveManager;
        private readonly ServerNpcMemoryService _npcMemoryService;
        
        // ── 시작 골드 ──
        private readonly int _startingGoldAmount;

        // ── 세션 장부 ──
        public Dictionary<int, PlayerSession> Sessions { get; } = new();
        #endregion

        #region 생성자
        public ServerSessionService(
            GameNetworkManager manager,
            DungeonRoomRegistry roomRegistry,
            SaveManager saveManager,
            int startingGoldAmount,
            Dictionary<int, PlayerSession> sessions,
            ServerNpcMemoryService npcMemoryService
            )
        {
            _manager = manager;
            _roomRegistry = roomRegistry;
            _saveManager = saveManager ?? new SaveManager();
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

            var saveData = (!string.IsNullOrEmpty(session.playerId) && _saveManager != null)
                          ? _saveManager.Load(session.playerId) : null;
            var hasSpawnData = saveData.HasValue;
            session.isNewPlayer = !hasSpawnData;

            string spawnScene = !string.IsNullOrEmpty(_manager.defaultSubScene) ? _manager.defaultSubScene : "Assets/00.Scenes/FieldScene.unity";
            Vector3 spawnPosition;

            if (!string.IsNullOrEmpty(session.playerId) && hasSpawnData)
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

            if (!session.isNewPlayer && player.TryGetComponent(out NetworkCharacterAppearance appearance))
            {
                var saved = _saveManager.Load(session.playerId);
                if (saved?.hasAppearance == true)
                    appearance.ServerRestoreAppearance(saved.Value.appearance);
            }

            // AddPlayerForConnection이 불리면 스폰 메시지가 만들어져 나간다.
            // 그 전에 SyncVar를 채워 두면 처음 보는 클라이언트도 이름을 한 번에 받을수 있다.
            // session.playerId는 로그인 때 conn.authenticationData에서 가져온 아이디다.
            if (player.TryGetComponent(out NameTag nameTag))
                nameTag.ServerSetName(session.playerId);

            NetworkServer.AddPlayerForConnection(conn, player);

            // 신규 플레이어에게만 시작 골드 지급 (재접속 시 중복 지급 방지)
            if (session.isNewPlayer)
                GrantStartingGold(conn);
            else
            {
                RestoreInventory(conn, session);
                RestoreEquippedPartSlots(conn, session); // 인벤토리가 채워진 뒤여야 칸 번호 번역이 맞는다
                RestoreUnlockedKeys(conn, session);      // 도감을 복원한다.
                RestorePlayerHP(conn, session);          // HP를 복원한다.
            }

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
                SavePlayer(conn, session);

                if (session.companionIdentity != null)
                    NetworkServer.Destroy(session.companionIdentity.gameObject);

                // 3. 던전 룸 퇴장 — 방 슬롯 반환해야 다른 플레이어가 입장 가능
                if (session.roomId != Guid.Empty)
                    _roomRegistry.LeaveRoom(session.currentScene, conn.connectionId);

                // 4. 세션 제거
                session.sentBundleLabels.Clear();
                Sessions.Remove(conn.connectionId);
                // ※ Clear는 반드시 SavePlayer보다 뒤에 있어야 함.
                // (먼저 지우면 BuildSave가 null을 돌려주고, 옛 세이브가 유지되어 이번 접속의 대화가 사라지기 때문)
                _npcMemoryService.ClearConnection(conn.connectionId);
            }
        }

        #endregion

        #region 컴패니언

        private void SpawnCompanionFor(PlayerSession session, NetworkConnectionToClient conn, GameObject prefab)
        {
            // 플레이어 발밑(0,0,0) 대신, 플레이어 우측 1.5m 옆 지점에 최초 생성! (들썩거림 원천 차단)
            Vector3 playerPos = conn.identity.transform.position;
            Vector3 spawnPos = playerPos + (Vector3.right * 1.5f);
            var companion = CompanionFactory.Create(
                prefab, spawnPos, Quaternion.identity, conn.identity.transform);
            if (companion == null) return;

            // 최초 스폰 시 씬 위치 동일하게 맞춤
            if (conn.identity != null)
            {
                var targetScene = conn.identity.gameObject.scene;
                if (targetScene.IsValid() && targetScene.isLoaded)
                {
                    if (companion.transform.parent != null)
                        companion.transform.SetParent(null);
                    SceneManager.MoveGameObjectToScene(companion, targetScene);
                }
            }

            session.companionIdentity = companion.GetComponent<NetworkIdentity>();
            if (companion.TryGetComponent(out NetworkMatch companionMatch))
                companionMatch.matchId = conn.GetPlayerComponent<NetworkMatch>().matchId;

            // 실전투 사망/부활 등 생사가 바뀔 때마다 세션에 자동 기록 — 재접속 시 그대로 재현하기 위함
            if (companion.TryGetComponent(out ICompanion serverState))
                serverState.AliveChanged += alive => session.companionAlive = alive;
        }

        // 컴패니언 영입 진입점. 현재 호출자는 CompanionAdminService — "누가 언제 부르는지"는 이 메서드 책임 밖
        public void RecruitCompanion(NetworkConnectionToClient conn, GameObject speciesPrefab, string companionId)
        {
            if (!Sessions.TryGetValue(conn.connectionId, out var session)) return;
            if (session.companionIdentity != null) return; // 현재는 1마리만 — 이미 있으면 무시

            // 이미 영입했던 컴패니언이면 마지막 생사를 유지한다 (재접속 부활 방지)
            bool alreadyRecruited = session.recruitedCompanionIds != null &&
                                    Array.IndexOf(session.recruitedCompanionIds, companionId) >= 0;
            SpawnCompanionFor(session, conn, speciesPrefab);
            if (!alreadyRecruited)
                session.companionAlive = true;

            session.companionPresent = true;

            if (session.companionIdentity == null) return; // 스폰 실패

            // 마지막 기록대로 HP를 되돌린다. 죽은 채였으면 HP 0 → RestoreHP가 모션 없이 바로 누운 자세로 만든다
            if (session.companionIdentity.TryGetComponent(out ICompanion serverState))
            {
                if (!session.companionAlive)
                    serverState.RestoreHP(0f);
                else if (alreadyRecruited && session.companionHP > 0f)
                    serverState.RestoreHP(session.companionHP);
            }

            // recruitedCompanionIds는 "이 플레이어가 지금까지 영입한 companion들의 ID 목록"
            var ids = session.recruitedCompanionIds ?? Array.Empty<string>();
            if (System.Array.IndexOf(ids, companionId) < 0) // < 0은 "못 찾았다 = 아직 이 companionId가 목록에 없다"는 뜻
            {
                // (없을 때만) 배열을 하나 더 큰 걸로 새로 만듦
                var newIds = new string[ids.Length + 1];
                // 옛날 배열(ids)에 있던 값들을 새 배열(newIds)의 0번 자리부터 그대로 복사
                // 예를 들어 ids가 ["Mowe"]였으면, newIds는 지금 ["Mowe", null](맨 뒤 한 칸은 아직 빈 자리) 상태
                ids.CopyTo(newIds, 0);
                // 새 값을 맨 끝자리에 넣기
                newIds[ids.Length] = companionId;
                //  세션에 반영
                session.recruitedCompanionIds = newIds;
                SavePlayerImmediate(conn, $"컴패니언 영입 ({companionId})");
            }
        }

        #endregion

        #region 저장

        // 저장 시점
        // 1. 서버 시작 후 autoSaveInterval(기본 60초)마다 — AutoSaveLoop → SaveAllPlayers → SavePlayer (접속 중인 전원)
        // 2. 플레이어 접속 종료 시 — OnServerDisconnect → RemovePlayer → SavePlayer (끊긴 한 명)
        // 스폰 전(isSpawned=false)이거나 playerId가 없거나 위치가 zero면 저장하지 않는다
        private void SavePlayer(NetworkConnectionToClient conn, PlayerSession session)
        {
            if (session.isSpawned && !string.IsNullOrEmpty(session.playerId))
            {
                // lastSafePosition 우선, 없으면 현재 위치 사용
                var posToSave = session.lastSafePosition != Vector3.zero
                    ? session.lastSafePosition
                    : conn.identity?.transform.position ?? Vector3.zero;

                if (posToSave != Vector3.zero)
                {
                    var prev = _saveManager.Load(session.playerId);                   // 서버 디스크의 지난번 세이브 전체(없으면 null)
                    bool hadSaved = prev?.hasAppearance ?? false;                     // 그 prev 중 외형이 예전 디스크 세이브에 있었는지만 뽑은 bool
                    bool hasCurrent = BuildAppearanceSave(conn, out var currentApp);  // 지금 떠있는 서버 메모리에 외형이 있는지
                    float? currentHP = BuildHPSave(conn);

                    _saveManager.Save(session.playerId, new SaveData
                    {
                        lastSceneNames = new string[] { session.currentScene },
                        lastPosition = posToSave,
                        hasPlayerHP = currentHP.HasValue || (prev?.hasPlayerHP ?? false),
                        playerHP = currentHP ?? prev?.playerHP ?? 0f,
                        recruitedCompanionIds = session.recruitedCompanionIds,
                        companionAlive = session.companionAlive,
                        companionPresent = session.companionPresent,
                        inventorySlots = BuildInventorySave(conn) ?? prev?.inventorySlots,
                        gold = BuildGoldSave(conn) ?? prev?.gold ?? 0,
                        // 외형 기록 유무: 지금 서버 메모리에 있거나(hasCurrent), 디스크의 이전 세이브에 있었으면(hadSaved) true
                        hasAppearance = hasCurrent || hadSaved,
                        // 외형 값: 지금 서버 메모리 값이 있으면(hasCurrent)? 그걸 저장(currentApp) : 없으면 이전 세이브(디스크, prev?.appearance) 저장 ?? 이전 디스크 세이브도 없으면 빈 값(default)
                        appearance = hasCurrent ? currentApp : (prev?.appearance ?? default),
                        mainHandDbKey = BuildMainHandSave(conn) ?? prev?.mainHandDbKey ?? -1,
                        mainHandInventorySlotIndex = BuildMainHandSlotSave(conn) ?? prev?.mainHandInventorySlotIndex ?? -1,
                        equippedPartSlots = BuildEquippedPartSlotsSave(conn) ?? prev?.equippedPartSlots,
                        unlockedItemDbKeys = BuildUnlockedSave(conn) ?? prev?.unlockedItemDbKeys,
                        npcMemories = _npcMemoryService.BuildSave(conn.connectionId) ?? prev?.npcMemories,
                    });
                }
            }
        }

        public void SaveAllPlayers()
        {
            int count = 0;
            foreach (var kv in Sessions.ToList())
            {
                if (!NetworkServer.connections.TryGetValue(kv.Key, out var conn))
                    continue;

                SavePlayer(conn, kv.Value);
                count++;
            }

            if (count > 0)
                Debug.Log($"[Save] 주기 저장 {count}명");
        }

        // 중요 이벤트(아이템 획득·구매·판매·버리기·보상·영입) 직후 해당 플레이어 1명만 즉시 저장한다.
        // 서버가 갑자기 죽어도 최대 60초 롤백으로 재화/아이템이 증발하거나 복사되는 것을 막는다.
        public void SavePlayerImmediate(NetworkConnectionToClient conn, string reason = null)
        {
            if (conn == null || !Sessions.TryGetValue(conn.connectionId, out var session)) return;
            SavePlayer(conn, session);
            if (!string.IsNullOrEmpty(reason))
                Debug.Log($"[Save] 즉시 저장 ({session.playerId}): {reason}");
        }

        // 어느 서버 컴포넌트에서든 한 줄로 호출할 수 있는 안전 진입점 (Sandbox 등 GameNetworkManager 없는 씬에서는 조용히 무시)
        public static void TrySaveImmediate(NetworkConnectionToClient conn, string reason)
        {
            if (NetworkManager.singleton is GameNetworkManager gm)
                gm.SessionService?.SavePlayerImmediate(conn, reason);
        }

        // 저장할 HP (죽었으면 0). 못 읽으면 null → 이전 세이브 값을 유지
        private float? BuildHPSave(NetworkConnectionToClient conn)
        {
            if (conn.identity == null || !conn.identity.TryGetComponent(out ISavableHealth health))
                return null; // 못 읽으면 이전 세이브 값을 유지

            return health.CurrentHP;
        }

        // 인벤토리를 읽어 InventorySlotSave[] 를 돌려줌
        private InventorySlotSave[] BuildInventorySave(NetworkConnectionToClient conn)
        {
            var inventory = conn.GetPlayerComponent<Inventory>();
            if (inventory == null) return null;
            var state = inventory.ToState();
            var slots = new InventorySlotSave[state.ItemDbKeys.Count];
            for (int i = 0; i < slots.Length; i++)
            {
                slots[i] = new InventorySlotSave
                {
                    dbKey = state.ItemDbKeys[i],
                    count = state.ItemStackCounts[i]
                };
            }

            return slots;
        }

        // 서버에 저장된 외형이 있으면 true, 값은 data로 내보낸다 (out)
        private bool BuildAppearanceSave(NetworkConnectionToClient conn, out CharacterAppearanceData data)
        {
            // out은 어느 경로로 끝나도 값을 채워야 해서, 아래에서 일찍 return해도 비지 않게 미리 채움
            // 아래 한줄이 없으면 뜨는 에러 → "CS0177: 제어가 현재 메서드를 벗어나기 전에 out 매개 변수 'data'를 할당해야 합니다"
            data = default;

            if (conn.identity == null)
            {
                Debug.LogWarning($"[Save] 외형 저장 실패: conn={conn.connectionId} identity가 null");
                return false;
            }

            var appearance = conn.GetPlayerComponent<NetworkCharacterAppearance>();
            if (appearance == null)
            {
                Debug.LogWarning($"[Save] 외형 저장 실패: conn={conn.connectionId} NetworkCharacterAppearance 컴포넌트 없음");
                return false;
            }
            return appearance.ServerTryGetAppearance(out data); // false는 '외형 미저장 계정'을 뜻함. 정상이라 로그 없음
        }

        // 장착 중인 무기 dbKey를 읽음
        private int? BuildMainHandSave(NetworkConnectionToClient conn)
            => conn.GetPlayerComponent<NetworkWeaponEquip>()?.ServerGetMainHandDbKey();

        // 장착한 인벤토리 칸 번호를 읽음
        private int? BuildMainHandSlotSave(NetworkConnectionToClient conn)
            => conn.GetPlayerComponent<NetworkWeaponEquip>()?.ServerGetMainHandInventorySlotIndex();

        // 서버가 기억하는 파츠별 장착 칸 번호를 읽음. 컴포넌트가 없거나 받은 적이 없으면 null
        private int[] BuildEquippedPartSlotsSave(NetworkConnectionToClient conn)
            => conn.GetPlayerComponent<NetworkCharacterAppearance>()?.ServerGetEquippedPartSlots();

        // (도감) 서버가 기억하는 해금 목록을 읽음. 컴포넌트가 없으면 null
        private int[] BuildUnlockedSave(NetworkConnectionToClient conn)
            => conn.GetPlayerComponent<NetworkCharacterAppearance>()?.ServerGetUnlockedKeys();

        private int? BuildGoldSave(NetworkConnectionToClient conn)
            => conn.GetPlayerComponent<NetworkInventoryActions>()?.Gold;

        #endregion

        #region 복원

        // 세이브를 읽어 인벤토리와 골드를 채움
        private void RestoreInventory(NetworkConnectionToClient conn, PlayerSession session)
        {
            var loaded = _saveManager.Load(session.playerId);
            if (loaded == null) return;

            int migratedGold = 0;

            // ① 인벤토리를 얻는다 (저장 때와 같은 방식)
            var inventory = conn.GetPlayerComponent<Inventory>();

            // ② 인벤토리 기록이 있으면 슬롯을 한 칸씩 돌며 아이템을 다시 넣는다
            if (inventory != null && loaded.Value.inventorySlots != null)
            {
                foreach (var slot in loaded.Value.inventorySlots)
                {
                    if (slot.dbKey == -1 || slot.count <= 0) continue;        // 빈 슬롯
                    if (Vault.Get(slot.dbKey) is not RootItem item) continue; // 아이템 데이터가 없어졌으면 건너뜀

                    // 옛 세이브에 가방 칸으로 들어 있던 재화(동전)는 가방에 넣지 않고 골드 숫자로 이관
                    if (IsCurrency(item))
                    {
                        migratedGold += slot.count;
                        continue;
                    }

                    inventory.DoAdd(new RootItemStack(item, slot.count));
                }

                var equip = conn.GetPlayerComponent<NetworkWeaponEquip>();
                if (equip != null)
                {
                    // 저장했던 칸에 그 무기가 그대로 있으면 그 칸에, 아니면(옛 세이브 등) 같은 무기가 든 첫 칸에 장착한다.
                    int slot = ToRestoredSlotIndex(loaded.Value.inventorySlots, loaded.Value.mainHandInventorySlotIndex);
                    if (!equip.ServerTryEquipMainHand(loaded.Value.mainHandDbKey, slot))
                        equip.ServerTryEquipMainHand(loaded.Value.mainHandDbKey, -1); // 세이브에는 칸 -1(없음/모름)이면 처음 발견한 칸에 장착
                }
            }

            conn.GetPlayerComponent<NetworkInventoryActions>()?.ServerSetGold(loaded.Value.gold + migratedGold);
        }

        // 세이브를 읽어 파츠별 장착 칸 번호를 서버에 되살리고, 그 클라이언트에게도 알려 준다
        private void RestoreEquippedPartSlots(NetworkConnectionToClient conn, PlayerSession session)
        {
            var appearance = conn.GetPlayerComponent<NetworkCharacterAppearance>();
            if (appearance == null) return;

            // 옛 세이브(칸 번호 필드가 없음)이거나 인벤토리를 저장한 적이 없으면 아무것도 안 한다
            var loaded = _saveManager.Load(session.playerId);
            if (loaded == null
                || loaded.Value.equippedPartSlots == null
                || loaded.Value.inventorySlots == null) return;

            // 저장 때의 칸 번호를 복원 후의 칸 번호로 번역한다. (왜 필요한지는 ToRestoredSlotIndex 주석 참고)
            var saved = loaded.Value.equippedPartSlots; // 세이브 파일에서 읽은 값, 저장할 때의 가방 배치
            var restored = new int[saved.Length];       // saved를 번역한 값	  , 지금 다시 채운 가방 배치
            for (int i = 0; i < saved.Length; i++)
                restored[i] = ToRestoredSlotIndex(loaded.Value.inventorySlots, saved[i]);

            appearance.ServerRestoreEquippedPartSlots(restored); // 서버가 기억해 둔다 (다음 저장 때 쓴다)
            appearance.ServerSendEquippedPartSlots();            // 이 클라이언트에게도 알려 준다 (인벤토리 표시용)
        }

        // (도감) 세이브의 해금 목록을 서버 기억에 합친다. 옛 세이브는 RestoreInventory의 DoAdd가 채워 준다
        private void RestoreUnlockedKeys(NetworkConnectionToClient conn, PlayerSession session)
        {
            var loaded = _saveManager.Load(session.playerId);
            if (loaded == null) return;
            conn.GetPlayerComponent<NetworkCharacterAppearance>()?.
                ServerRestoreUnlockedKeys(loaded.Value.unlockedItemDbKeys);// null(옛 세이브)이면 함수가 알아서 건너뜀
        }

        private void RestorePlayerHP(NetworkConnectionToClient conn, PlayerSession session)
        {
            if (conn.identity == null || !conn.identity.TryGetComponent(out ISavableHealth health)) return;
            var loaded = _saveManager.Load(session.playerId);
            if (loaded?.hasPlayerHP != true) return; // HP 기록 없음 → 풀피 유지
            health.RestoreHP(loaded.Value.playerHP);
        }

        // 옛 세이브의 재화(동전) 아이템 판별 — RestoreInventory와 ToRestoredSlotIndex가 같은 기준으로 건너뛴다
        private static bool IsCurrency(RootItem item) => (item.Tags & ItemCategory.Currency) != 0;

        // 저장할 때의 칸 번호를 복원 후의 칸 번호로 바꾼다.(-1은 그대로 -1)
        // 복원은 빈 칸을 건너뛰고 앞에서부터 채우므로, 새 번호 = 저장 칸 앞에 있던 "실제로 채워진 칸"의 개수.
        //
        // 예) 도끼B(저장 4번 칸)를 장착한 채 저장했다면
        //     저장:  0=도끼A  1=빈칸  2=활  3=빈칸  4=도끼B
        //     복원:  0=도끼A  1=활  2=도끼B          ← 빈 칸이 사라져 앞으로 당겨짐
        //     0~3번을 훑으며 채워진 칸(도끼A, 활)만 세면 2 → 도끼B의 새 번호
        private static int ToRestoredSlotIndex(InventorySlotSave[] savedSlots, int savedIndex)
        {
            if (savedSlots == null || savedIndex < 0 || savedIndex >= savedSlots.Length) return -1; // -1은 "칸 없음/모름"이라 그대로 -1

            int restored = 0;
            for (int i = 0; i < savedIndex; i++)
            {
                var s = savedSlots[i];
                if (s.dbKey == -1 || s.count <= 0) continue; // 빈 칸. RestoreInventory가 건너뛰는 칸과 같은 조건
                if (Vault.Get(s.dbKey) is not RootItem item) continue; // 저장된 아이템 정의가 지금은 없어진 경우
                if (IsCurrency(item)) continue;                        // RestoreInventory가 골드로 이관하며 건너뛴 칸

                restored++;
            }
            return restored;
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