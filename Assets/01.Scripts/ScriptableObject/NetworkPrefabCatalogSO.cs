using System.Collections.Generic;
using Mirror;
using UnityEngine;

namespace MySecondWorld.Network
{
    /// <summary>
    /// GameNetworkManager의 Registered Spawnable Prefabs를 종류별로 분리해 관리하는 카탈로그 SO.
    /// 서버와 클라이언트가 동일한 SO를 참조하며, 클라이언트 시작 시(OnStartClient) Mirror에 직접 등록된다.
    /// </summary>
    [CreateAssetMenu(fileName = "NetworkPrefabCatalogSO", menuName = "Network/Prefab Catalog")]
    public class NetworkPrefabCatalogSO : ScriptableObject
    {
        [System.Serializable]
        public struct CompanionEntry
        {
            public string id;
            public GameObject prefab;
        }

        [Header("몬스터 (클라 풀링 대상 포함 — 더미 포함)")]
        [SerializeField] private List<GameObject> _monsters = new();

        [Header("동행 NPC")]
        [SerializeField] private List<CompanionEntry> _companions = new();

        [Header("월드 NPC (서버 동적 스폰)")]
        [SerializeField] private List<GameObject> _npcs = new();

        [Header("바닥 드롭 아이템")]
        [SerializeField] private List<GameObject> _items = new();

        public IReadOnlyList<GameObject> Monsters => _monsters;
        public IReadOnlyList<CompanionEntry> Companions => _companions;
        public IReadOnlyList<GameObject> Npcs => _npcs;
        public IReadOnlyList<GameObject> Items => _items;

        /// <summary>companionId에 대응하는 동행 NPC 프리팹을 반환한다.</summary>
        public GameObject GetCompanionPrefab(string companionId)
        {
            if (string.IsNullOrEmpty(companionId)) return null;

            foreach (CompanionEntry entry in _companions)
                if (entry.id == companionId) return entry.prefab;

            return null;
        }

        /// <summary>모든 카테고리의 null이 아닌 프리팹을 순서대로 반환한다.</summary>
        public IEnumerable<GameObject> GetAllPrefabs()
        {
            foreach (GameObject prefab in _monsters)
                if (prefab != null) yield return prefab;

            foreach (CompanionEntry entry in _companions)
                if (entry.prefab != null) yield return entry.prefab;

            foreach (GameObject prefab in _npcs)
                if (prefab != null) yield return prefab;

            foreach (GameObject prefab in _items)
                if (prefab != null) yield return prefab;
        }

        /// <summary>몬스터를 제외한 나머지 카테고리(Companions, Npcs, Items)의 null이 아닌 프리팹을 반환한다.</summary>
        public IEnumerable<GameObject> GetNonMonsterPrefabs()
        {
            foreach (CompanionEntry entry in _companions)
                if (entry.prefab != null) yield return entry.prefab;

            foreach (GameObject prefab in _npcs)
                if (prefab != null) yield return prefab;

            foreach (GameObject prefab in _items)
                if (prefab != null) yield return prefab;
        }

        public bool ContainsNpc(GameObject prefab) => prefab != null && _npcs.Contains(prefab);

#if UNITY_EDITOR
        private void OnValidate()
        {
            var seenPrefabs = new HashSet<GameObject>();
            var seenAssetIds = new HashSet<uint>();

            ValidateCategory(_monsters, "Monsters", seenPrefabs, seenAssetIds);
            ValidateCompanions(seenPrefabs, seenAssetIds);
            ValidateCategory(_npcs, "Npcs", seenPrefabs, seenAssetIds);
            ValidateCategory(_items, "Items", seenPrefabs, seenAssetIds);
        }

        private void ValidateCompanions(HashSet<GameObject> seenPrefabs, HashSet<uint> seenAssetIds)
        {
            if (_companions == null) return;

            var seenIds = new HashSet<string>();
            foreach (CompanionEntry entry in _companions)
            {
                if (string.IsNullOrWhiteSpace(entry.id))
                    Debug.LogWarning("[NetworkPrefabCatalogSO] Companions 항목 중 id가 비어 있는 항목이 있습니다.", this);
                else if (!seenIds.Add(entry.id))
                    Debug.LogWarning($"[NetworkPrefabCatalogSO] Companions id '{entry.id}'가 중복 등록되어 있습니다.", this);

                ValidatePrefab(entry.prefab, $"Companions:{entry.id}", seenPrefabs, seenAssetIds);
            }
        }

        private void ValidateCategory(
            List<GameObject> list,
            string category,
            HashSet<GameObject> seenPrefabs,
            HashSet<uint> seenAssetIds)
        {
            if (list == null) return;

            foreach (GameObject prefab in list)
                ValidatePrefab(prefab, category, seenPrefabs, seenAssetIds);
        }

        private void ValidatePrefab(
            GameObject prefab,
            string category,
            HashSet<GameObject> seenPrefabs,
            HashSet<uint> seenAssetIds)
        {
            if (prefab == null) return;

            if (!prefab.TryGetComponent(out NetworkIdentity identity))
            {
                Debug.LogWarning($"[NetworkPrefabCatalogSO] '{prefab.name}'({category})에 NetworkIdentity가 없습니다.", prefab);
                return;
            }

            if (identity.sceneId != 0)
                Debug.LogWarning($"[NetworkPrefabCatalogSO] '{prefab.name}'({category})은 씬 오브젝트(sceneId={identity.sceneId})입니다. 프리팹 에셋을 등록하세요.", prefab);

            if (!seenPrefabs.Add(prefab))
                Debug.LogWarning($"[NetworkPrefabCatalogSO] '{prefab.name}'({category})이 중복 등록되어 있습니다.", prefab);

            if (identity.assetId != 0 && !seenAssetIds.Add(identity.assetId))
                Debug.LogWarning($"[NetworkPrefabCatalogSO] '{prefab.name}'({category})의 assetId({identity.assetId})가 다른 프리팹과 중복됩니다.", prefab);
        }
#endif
    }
}
