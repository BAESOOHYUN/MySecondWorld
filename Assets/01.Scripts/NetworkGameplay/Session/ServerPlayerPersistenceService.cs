using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Mirror;
using Cleverous.VaultInventory;
using MySecondWorld.Save;
using MySecondWorld.Customization;
using MySecondWorld.Foundation;

namespace MySecondWorld.Network
{
    using Inventory = Cleverous.VaultInventory.Inventory;

    // 플레이어 세이브 담당 (서버 전용).
    //  - 저장 : 인벤토리·외형·도감·장착 칸·위치·컴패니언 상태를 세이브로 만든다 (이 파일)
    //  - 복원 : 읽어 둔 세이브로 캐릭터를 되살린다 (ServerPlayerPersistenceService.Restore.cs)
    public partial class ServerPlayerPersistenceService
    {
        #region 필드
        private readonly SaveManager _saveManager;
        private readonly ServerNpcMemoryService _npcMemoryService;
        // 세션 장부. ServerSessionService와 같은 객체를 공유한다 (추가·삭제는 ServerSessionService가 담당)
        private readonly Dictionary<int, PlayerSession> _sessions;
        #endregion

        #region 생성자
        public ServerPlayerPersistenceService(
            SaveManager saveManager,
            Dictionary<int, PlayerSession> sessions,
            ServerNpcMemoryService npcMemoryService)
        {
            _saveManager = saveManager ?? new SaveManager();
            _sessions = sessions;
            _npcMemoryService = npcMemoryService;
        }
        #endregion

        #region 읽기
        // 접속할 때 한 번 읽는다. 세이브가 없으면(신규 플레이어) null
        public SaveData? Load(string playerId)
            => string.IsNullOrEmpty(playerId) ? null : _saveManager.Load(playerId);
        #endregion

        #region 저장

        // 저장 시점
        // 1. 서버 시작 후 autoSaveInterval(기본 60초)마다 — AutoSaveLoop → SaveAllPlayers → SavePlayer (접속 중인 전원)
        // 2. 플레이어 접속 종료 시 — OnServerDisconnect → RemovePlayer → SavePlayer (끊긴 한 명)
        // 스폰 전(isSpawned=false)이거나 playerId가 없거나 위치가 zero면 저장하지 않는다
        public void SavePlayer(NetworkConnectionToClient conn, PlayerSession session)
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
            foreach (var kv in _sessions.ToList())
            {
                if (!NetworkServer.connections.TryGetValue(kv.Key, out var conn))
                    continue;

                SavePlayer(conn, kv.Value);
                count++;
            }

            if (count > 0)
                Debug.Log($"[Save] 주기 저장 {count}명");
        }

        // 중요 이벤트(아이템 획득·구매·판매·버리기·보상·소환) 직후 해당 플레이어 1명만 즉시 저장한다.
        // 서버가 갑자기 죽어도 최대 60초 롤백으로 재화/아이템이 증발하거나 복사되는 것을 막는다.
        public void SavePlayerImmediate(NetworkConnectionToClient conn, string reason = null)
        {
            if (conn == null || !_sessions.TryGetValue(conn.connectionId, out var session)) return;
            SavePlayer(conn, session);
            if (!string.IsNullOrEmpty(reason))
                Debug.Log($"[Save] 즉시 저장 ({session.playerId}): {reason}");
        }

        // 어느 서버 컴포넌트에서든 한 줄로 호출할 수 있는 안전 진입점 (Sandbox 등 GameNetworkManager 없는 씬에서는 조용히 무시)
        public static void TrySaveImmediate(NetworkConnectionToClient conn, string reason)
        {
            if (NetworkManager.singleton is GameNetworkManager gm)
                gm.PersistenceService?.SavePlayerImmediate(conn, reason);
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
    }
}
