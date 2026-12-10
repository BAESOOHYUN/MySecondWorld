using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using Cleverous.VaultInventory;
using Cleverous.VaultSystem;
using MySecondWorld.Customization;
using MySecondWorld.Inventory;
using MySecondWorld.Inventory.Items;

namespace MySecondWorld.Editor
{
    public class ItemAssetBakeHelper : EditorWindow
    {
        #region 필드 (상수 · 설정 · 인스턴스 상태)

        // 1개 아이템 생성 시 서브폴더 붙여서 쓰는 "쓰기 목적지" 베이스
        // 예: $"{AssetOutputFolder}/{subfolder}"  → .../Inventory/Equipment, .../Inventory/Consumables 등
        private const string AssetOutputFolder = "Assets/06.ScriptableObject/Inventory";

        // SlotRestriction 찾을 때 서브폴더 없이 통째로 쓰는 "검색 범위"
        // FindSlotRestriction()에서 그대로 단독 사용
        private const string RestrictionSearchFolder = "Assets/06.ScriptableObject/Inventory/SlotRestrictions";
        private const string WearablesOutputFolder = "Assets/06.ScriptableObject/Inventory/Equipment/Wearables";

        private static readonly Dictionary<string, string> PackageIconRoots = new()
        {
            // { key, value } 쌍을 나열하면 각각의 쌍이 .Add(key, value) 호출로 자동 변환
            { "Dungeon", "Assets/07.Textures/DungeonWeaponThumbnails" },
            { "FantasyHeroCharacters", "Assets/07.Textures/FantasyHeroCharactersWeaponThumbnails" },
            { "FantasyKingdom", "Assets/07.Textures/FantasyKingdomWeaponThumbnails" },
            { "DungeonItems", "Assets/07.Textures/DungeonItemsThumbnails" },
            { "FantasyKingdomItems", "Assets/07.Textures/FantasyKingdomItemsThumbnails" },
        };

        private static readonly Dictionary<string, string> PackagePrefabRoots = new()
        {
            { "Dungeon", "Assets/Models/PolygonDungeon/Prefabs/Weapons" },
            { "FantasyHeroCharacters", "Assets/Models/PolygonFantasyHeroCharacters/Prefabs/Weapons" },
            { "FantasyKingdom", "Assets/Models/PolygonFantasyKingdom/Prefabs/Weapons/Weapons" },
            { "DungeonItems", "Assets/Models/PolygonDungeon/Prefabs/Items" },
            { "FantasyKingdomItems", "Assets/Models/PolygonFantasyKingdom/Prefabs/Items" },
        };

        private static readonly Dictionary<string, string> PackageModelRoots = new()
        {
            { "DungeonItems", "Assets/Models/PolygonDungeon/Models" },
            { "FantasyKingdomItems", "Assets/Models/PolygonFantasyKingdom/Models" },
        };

        private static readonly Dictionary<string, string> ItemTypeSubfolders = new()
        {
            { "Equipment", "Equipment" },
            { "Consumable", "Consumables" },
            { "Generic", "Generic" },
        };

        private AvatarPartKeyTableSO _partTable;

        private string _csvPath = "";
        private bool _useRemotePrefab = true;
        private bool _overwrite = false;

        #endregion

        #region Unity 콜백

        private void OnGUI()
        {
            EditorGUIUtility.labelWidth = 220f;
            GUILayout.Label("CSV 경로", EditorStyles.boldLabel);

            // 윈도우로 csv 경로 탐색
            EditorGUILayout.BeginHorizontal();
            _csvPath = EditorGUILayout.TextField(_csvPath);
            if (GUILayout.Button("찾기", GUILayout.Width(60)))
            {
                var picked = EditorUtility.OpenFilePanel("아이템 CSV 선택", "Assets/09.Datas", "csv");
                if (!string.IsNullOrEmpty(picked))
                {
                    _csvPath = "Assets" + picked.Substring(Application.dataPath.Length);
                    Debug.Log($"[ItemAssetBakeHelper] _csvPath = {_csvPath}");
                }
            }
            EditorGUILayout.EndHorizontal();

            _useRemotePrefab = EditorGUILayout.Toggle("원격(RemoteArtPrefab) 사용", _useRemotePrefab);
            EditorGUILayout.HelpBox(
                "ON: RemoteArtPrefab만 채우고 ArtPrefab은 비워둡니다. " +
                "무기처럼 Addressable로 원격 배포할 아이템을 구울 때 켜세요." +
                "\r\nOFF: ArtPrefab만 채우고 RemoteArtPrefab은 비워둡니다. " +
                "포션/재료처럼 로컬 프리팹을 그대로 쓰는 아이템을 구울 때 끄세요.",
                MessageType.Info);

            _overwrite = EditorGUILayout.Toggle("기존 에셋 덮어쓰기", _overwrite);
            EditorGUILayout.HelpBox(
                "OFF(기본): 이미 존재하는 에셋은 건너뜁니다 — 수동으로 고친 값이 보존됩니다." +
                "\r\nON: 이미 존재하는 에셋도 CSV 값으로 필드를 다시 채웁니다(같은 GUID 유지). " +
                "CSV 컬럼이 추가/변경돼 기존 에셋 전체를 일괄 갱신해야 할 때만 켜세요.",
                MessageType.Warning);

            // 경로가 있으면 버튼 생성
            GUI.enabled = !string.IsNullOrEmpty(_csvPath) && File.Exists(_csvPath);
            if (GUILayout.Button("아이템 생성"))
                GenerateFromCsv(_csvPath, _useRemotePrefab, _overwrite);
            //if (GUILayout.Button("누락 프리팹 모델에서 생성"))
            //    GenerateMissingPrefabsFromModels(_csvPath);
            GUI.enabled = true;

            if (GUILayout.Button("빠진 Addressable 등록 (모든 아이템 RemoteArtPrefab)"))
                RegisterRemoteArtPrefabsAddressable();

            // 커스터마이징 파츠 (그룹 B,C 아이템)
            EditorGUILayout.Space();
            GUILayout.Label("그룹 B/C 파츠 장비 (SO 직접 베이킹)", EditorStyles.boldLabel);
            //_partTable = (AvatarPartKeyTableSO)EditorGUILayout.ObjectField(
            //    "AvatarPartKeyTableSO", _partTable, typeof(AvatarPartKeyTableSO), false);

            _partTable = EditorAssetDefaults.DrawWithDefault("Target SO", _partTable, EditorAssetDefaults.AvatarPartKeyTablePath);
            GUI.enabled = _partTable != null;

            if (GUILayout.Button("그룹 B/C  + Head 장비/잠금 아이템 생성"))
            {
                GenerateEquipmentItemsFromTable(_partTable, _overwrite);
            }
            GUI.enabled = true;
        }

        #endregion

        #region 메뉴 진입점 (MenuItem)

        [MenuItem("Tools/Inventory/Item Baker")]
        private static void Open() => GetWindow<ItemAssetBakeHelper>("Item Baker");

        [MenuItem("Tools/Inventory/Ensure Slot Restrictions")]
        private static void EnsureSlotRestrictions()
        {
            string[] partTypeNames =
            {
                // 그룹 A(머리,헤어,눈썹 등 신체 파트 아이템)는 대부분 제외하지만,
                // Head는 No_Elements 서브타입만 헬멧 장착용으로 잠금 대상이라 예외적으로 포함
                "Head",
                // 그룹 B([0]번이 기본 몸체인 아이템) 10개
                "Torso", "ArmUpperRight", "ArmUpperLeft", "ArmLowerRight", "ArmLowerLeft",
                "HandLeft", "HandRight", "Hips", "LegLeft", "LegRight",
                // 그룹 C(악세사리류) 10개
                "HeadCoverings", "BackAttachment",
                "ShoulderAttachLeft", "ShoulderAttachRight",
                "ElbowAttachLeft", "ElbowAttachRight",
                "KneeAttachLeft", "KneeAttachRight",
                "HelmetAttachment", "HipsAttachment",
            };

            EditorFolderUtils.EnsureFolder(RestrictionSearchFolder);

            // RestrictionSearchFolder 안에서 타입이 SlotRestriction인 에셋을 전부 찾음
            //  "지금 폴더에 뭐가 있는지" 스냅샷을 뜨는 것
            var existingTitles = new HashSet<string>();
            foreach (var guid in AssetDatabase.FindAssets("t:SlotRestriction", new[] { RestrictionSearchFolder }))
            {
                var restriction = AssetDatabase.LoadAssetAtPath<SlotRestriction>(AssetDatabase.GUIDToAssetPath(guid));
                if (restriction != null)
                    existingTitles.Add(restriction.Title);
            }

            AssetDatabase.StartAssetEditing();
            int created = 0;
            try
            {
                foreach (var name in partTypeNames)
                {
                    if (existingTitles.Contains(name)) continue;

                    var restriction = ScriptableObject.CreateInstance<SlotRestriction>();
                    restriction.Title = name;
                    string assetPath = $"{RestrictionSearchFolder}/Data-SlotRestriction-{name}.asset";
                    AssetDatabase.CreateAsset(restriction, assetPath);
                    created++;
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            Debug.Log($"[ItemAssetBakeHelper] SlotRestriction {created}개 생성 완료 (기존 존재로 건너뜀: {partTypeNames.Length - created}개)");
        }

        [MenuItem("Tools/Inventory/Migrate DbKeys")]
        private static void MigrateDbKeys()
        {
            // AssetOutputFolder = "Assets/06.ScriptableObject/Inventory" 하위 전부
            // (EquipmentItem 552 + SlotRestriction 19 + 기존 504개 무기/소비 아이템 다 포함,
            //  Cleverous 벤더 예제 폴더는 검색 범위 밖이라 안 건드림)
            var guids = AssetDatabase.FindAssets("t:DataEntity", new[] { AssetOutputFolder });

            AssetDatabase.StartAssetEditing();
            int registered = 0, skipped = 0;
            try
            {
                foreach (var guid in guids)
                {
                    var entity = AssetDatabase.LoadAssetAtPath<DataEntity>(AssetDatabase.GUIDToAssetPath(guid));
                    if (entity == null) continue;

                    // DataEntity.cs: m_dbKey 기본값이 int.MinValue라 이 값이면 미등록으로 간주
                    if (entity.GetDbKey() != int.MinValue)
                    {
                        skipped++;
                        continue;
                    }

                    Vault.Db.Add(entity, generateNewId: true);
                    registered++;
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }

            // Vault.Db.Add()는 개별 DataEntity만 SetDirty하고 VaultCoreDatabase 자체는 안 건드림 —
            // Data 딕셔너리 증가분을 저장하려면 DB 에셋도 직접 Dirty 표시해야 함
            EditorUtility.SetDirty(Vault.Db);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            Debug.Log($"[ItemAssetBakeHelper] dbKey 신규 등록 {registered}개, 이미 등록되어 스킵 {skipped}개");
        }

        [MenuItem("Tools/Inventory/Check Missing Subtype Translations")]
        private static void CheckMissingSubtypeTranslations()
        {
            var table = AssetDatabase.LoadAssetAtPath<AvatarPartKeyTableSO>(EditorAssetDefaults.AvatarPartKeyTablePath);
            if (table == null)
            {
                Debug.LogWarning("[ItemAssetBakeHelper] AvatarPartKeyTableSO를 못 찾음");
                return;
            }

            var missing = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var parts = new List<PartType>();
            parts.AddRange(PartEquipmentCatalog.GroupBPartTypes);
            parts.AddRange(PartEquipmentCatalog.GroupCPartTypes);

            foreach (var partType in parts)
            {
                foreach (var gender in new[] { Gender.Male, Gender.Female })
                {
                    var candidates = table.GetCandidates(partType, gender);
                    for (int index = 1; index < candidates.Count; index++)
                    {
                        var subType = table.GetSubType(partType, gender, index);
                        if (PartEquipmentCatalog.IsMissingTranslation(subType))
                            missing.Add(subType);
                    }
                }
            }

            // 서브타입별 첫 등장 위치만 기록(같은 서브타입이 인덱스 수십 개에 반복 등장해
            // 한 줄씩 로그하면 콘솔 창에서 밀려나 잘려버림 — 요약 한 줄로 압축)
            var firstSeenAt = new Dictionary<string, string>();
            foreach (var partType in parts)
            {
                foreach (var gender in new[] { Gender.Male, Gender.Female })
                {
                    var candidates = table.GetCandidates(partType, gender);
                    for (int index = 1; index < candidates.Count; index++)
                    {
                        var subType = table.GetSubType(partType, gender, index);
                        if (missing.Contains(subType) && !firstSeenAt.ContainsKey(subType))
                            firstSeenAt[subType] = $"{partType}/{gender}[{index}]";
                    }
                }
            }

            var summary = string.Join(", ", missing.Select(s => $"{s}({firstSeenAt[s]})"));
            Debug.Log($"[ItemAssetBakeHelper] v2 번역 사전에 없는 서브타입 {missing.Count}개: {summary}");
        }

        [MenuItem("Tools/Inventory/Recompute Draft Stats From Material")]
        private static void RecomputeDraftStatsFromMaterial()
        {
            string csvPath = PartEquipmentCsvGenerator.CsvOutputPath;
            if (!File.Exists(csvPath))
            {
                Debug.LogWarning($"[ItemAssetBakeHelper] CSV 없음: {csvPath}");
                return;
            }

            var lines = File.ReadAllLines(csvPath);
            var header = BuildHeaderIndex(lines[0]);
            int columnCount = header.Count;
            int recomputed = 0;

            for (int i = 1; i < lines.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i])) continue;
                var cols = ParseCsvLine(lines[i]);
                if (cols.Length < columnCount) continue;

                if (!Enum.TryParse<PartType>(cols[header["PartType"]], out var partType)) continue;

                string material = cols[header["Material"]];

                var stats =PartEquipmentCatalog.BuildDraftStats(partType, material);
                if (stats.Count == 0) continue; // 부위 매핑 없음(Head 락 등) — 건드리지 않음

                cols[header["Stat1_Type"]] = stats[0].Type.ToString();
                cols[header["Stat1_Mod"]] = stats[0].ModifierType.ToString();
                cols[header["Stat1_Value"]] = stats[0].Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                
                lines[i] = PartEquipmentCsvGenerator.ToCsvRow(cols);
                recomputed++;
            }

            File.WriteAllLines(csvPath, lines, System.Text.Encoding.UTF8);
            AssetDatabase.Refresh();

            Debug.Log($"[ItemAssetBakeHelper] Stat1 재계산 {recomputed}행 → {csvPath}");
        }

        #endregion

        #region 무기 · 아이템 CSV 베이킹

        private static void GenerateFromCsv(string csvPath, bool useRemotePrefab, bool overwrite)
        {
            var lines = File.ReadAllLines(csvPath);
            var header = BuildHeaderIndex(lines[0]);
            int columnCount = header.Count;
            var iconCache = new Dictionary<string, Sprite>();
            var prefabCache = new Dictionary<string, GameObject>();
            var prefabRefCache = new Dictionary<string, AssetReferenceGameObject>();
            var restrictionCache = new Dictionary<string, SlotRestriction>();
            var modelPathCacheByRoot = new Dictionary<string, Dictionary<string, string>>();

            int created = 0, updated = 0, skipped = 0, missingIcon = 0, missingArtPrefab = 0, missingRemotePrefab = 0;

            // StartAssetEditing 배치 중에는 방금 만든 폴더가 IsValidFolder에 바로 안 잡히는 문제가 있어서,
            // 필요한 폴더를 배치 시작 전에 전부 미리 만들어둔다.
            foreach (var subfolder in ItemTypeSubfolders.Values)
                EditorFolderUtils.EnsureFolder($"{AssetOutputFolder}/{subfolder}");

            EditorFolderUtils.EnsureFolder($"{AssetOutputFolder}/Effects");
            var effectCache = new Dictionary<(Type, float), ItemEffectSO>();

            AssetDatabase.StartAssetEditing();
            try
            {
                for (int i = 1; i < lines.Length; i++)
                {
                    var line = lines[i];
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    var cols = ParseCsvLine(line);
                    // CSV 한 줄이 예상보다 컬럼이 적게 파싱됐을 때 조용히 오류 데이터를 만들지 않고 걸러내는 방어 코드
                    if (cols.Length < columnCount)
                    {
                        // Row {i + 1} 헤더가 1번 줄을 이미 차지하고 있음. 엑셀에서 보이는 실제 행 번호
                        Debug.LogWarning($"[ItemAssetBakeHelper] Row {i + 1}: 컬럼 수 부족 ({cols.Length}) — 건너뜀");
                        skipped++;
                        continue;
                    }

                    string prefabName = cols[header["PrefabName"]];
                    string package = cols[header["Package"]];
                    string koreanName = cols[header["KoreanName"]];
                    string itemType = cols[header["ItemType"]];
                    string restrictionTitle = cols[header["RestrictionTitle"]];
                    string tags = cols[header["Tags"]];
                    string description = cols[header["Description"]];
                    bool hasPrefab = !header.TryGetValue("HasPrefab", out var hasPrefabIdx)
                        || !string.Equals(cols[hasPrefabIdx].Trim(), "FALSE", StringComparison.OrdinalIgnoreCase);


                    if (!ItemTypeSubfolders.TryGetValue(itemType, out var subfolder))
                    {
                        Debug.LogWarning($"[ItemAssetBakeHelper] Row {i + 1}: 알 수 없는 ItemType '{itemType}' — 건너뜀");
                        skipped++;
                        continue;
                    }

                    // Item SO 경로 찾기
                    var folder = $"{AssetOutputFolder}/{subfolder}";
                    var assetFileName = $"{package}_{prefabName}.asset";
                    // 서브폴더로 재정리된 경우에도 기존 에셋을 찾을 수 있도록 재귀 검색
                    var assetPath = FindExistingAssetPath(folder, assetFileName) ?? $"{folder}/{assetFileName}";

                    // 고아 SO 자동 삭제 코드 :
                    // ItemType이 바뀌어 폴더가 달라진 경우 — 예전 폴더에 남은 동명 SO를 찾아 삭제
                    foreach (var otherSubfolder in ItemTypeSubfolders.Values)
                    {
                        if (otherSubfolder == subfolder) continue; //현재 폴더면 패스, 나머지 폴더 이어서 검색
                        var otherPath = $"{AssetOutputFolder}/{otherSubfolder}/{assetFileName}"; //다른 폴더에 동명SO 있으면 삭제
                        if (File.Exists(otherPath))
                        {
                            AssetDatabase.DeleteAsset(otherPath);
                            Debug.LogWarning($"[ItemAssetBakeHelper] Row {i + 1}: ItemType 변경 감지 — 이전 폴더의 SO 삭제 ({otherPath})");
                        }
                    }

                    bool exists = File.Exists(assetPath);
                    if (exists && !overwrite)
                    {
                        skipped++;
                        continue;
                    }

                    RootItem item;
                    if (exists)
                    {
                        // 기존 에셋을 그대로 로드해서 필드만 갱신 — GUID(참조) 유지
                        item = AssetDatabase.LoadAssetAtPath<RootItem>(assetPath);
                        if (item == null)
                        {
                            Debug.LogWarning($"[ItemAssetBakeHelper] Row {i + 1}: 기존 에셋 로드 실패 — {assetPath}");
                            skipped++;
                            continue;
                        }
                    }
                    else
                    {
                        // 기존 에셋이 없으면 새로 생성
                        item = itemType switch
                        {
                            "Equipment" => ScriptableObject.CreateInstance<EquipmentItem>(),
                            "Consumable" => ScriptableObject.CreateInstance<ConsumableItem>(),
                            "Generic" => ScriptableObject.CreateInstance<GenericItem>(),
                            _ => null,
                        };
                    }

                    if (item == null)
                    {
                        skipped++;
                        continue;
                    }

                    // 해당 Item SO에 csv 데이터 대입
                    item.Title = koreanName;
                    item.Description = description;
                    item.Restriction = string.IsNullOrWhiteSpace(restrictionTitle)
                        ? null
                        : FindSlotRestriction(restrictionTitle, restrictionCache);
                    item.Tags = ParseTags(tags);

                    var uiIcon = FindIcon(package, prefabName, iconCache);
                    if (uiIcon != null)
                        item.UiIcon = uiIcon;
                    else
                        missingIcon++;

                    if (!hasPrefab)
                    {
                        // Currency/Document 등 원래 3D 모델이 없는 아이템 — 조회 자체를 건너뜀, 카운트 안 함
                        item.ArtPrefab = null;
                        item.RemoteArtPrefab = null;
                    }
                    else if (useRemotePrefab)
                    {
                        var remoteArtPrefab = FindPrefabReference(package, prefabName, prefabRefCache, modelPathCacheByRoot);
                        if (remoteArtPrefab != null)
                            item.RemoteArtPrefab = remoteArtPrefab;
                        else
                            missingRemotePrefab++;

                        item.ArtPrefab = null;
                    }
                    else
                    {
                        var artPrefab = FindPrefab(package, prefabName, prefabCache, modelPathCacheByRoot);
                        if (artPrefab != null)
                            item.ArtPrefab = artPrefab;
                        else
                            missingArtPrefab++;

                        item.RemoteArtPrefab = null;
                    }

                    string csvCategory = cols[header["Category"]];
                    item.MaxStackSize =
                        itemType == "Equipment" ? 1                 //장비 타입이면 슬롯 최대 카운트 1
                        : csvCategory == "Currency" ? 1000000 : 99;    // 코인 같은 재화면 100만, 그외 소모품이면 99 

                    switch (item)
                    {
                        case EquipmentItem equipment:
                            {
                                equipment.Stats = ParseStats(cols, header);
                                if (Enum.TryParse<WeaponCategory>(cols[header["Category"]], out var category))
                                    equipment.Category = category;
                                break;
                            }
                        case ConsumableItem consumable:
                            {
                                // CSV 열과 효과의 연결. 새 효과는 여기에 추가한다
                                BakeEffect<HealEffectSO>(consumable, "Heal", cols[header["HealAmount"]],
                                    (effect, amount) => effect.Setup(amount), effectCache);
                                break;
                            }
                    }

                    if (exists) // 덮어 씌우기
                    {
                        EditorUtility.SetDirty(item);
                        updated++;
                    }
                    else
                    {
                        AssetDatabase.CreateAsset(item, assetPath);
                        created++;
                    }
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
            }

            Debug.Log(
                $"생성 {created}개 / 갱신 {updated}개 / 건너뜀 {skipped}개 / 아이콘 없음 {missingIcon}개 / " +
                $"로컬 프리팹 없음 {missingArtPrefab}개 / 원격 프리팹 없음 {missingRemotePrefab}개 → {AssetOutputFolder}");
        }

        // text에 값이 있으면 그 값의 효과 에셋(Heal_25 등)을 아이템에 연결한다
        // 베이크하기 전에는 포션에 효과가 없어서 회복이 안 되므로 "기존 에셋 덮어쓰기"를 켜서 베이크
        private static void BakeEffect<T>(ConsumableItem item, string name, string text,
            Action<T, float> setup, Dictionary<(Type, float), ItemEffectSO> cache) where T : ItemEffectSO
        {
            item.Effects.RemoveAll(e => e == null || e is T);   // 같은 종류의 이전 효과 제거
            if (!float.TryParse(text, out var value) || value <= 0f) return;

            var key = (typeof(T), value);
            // 일괄 처리 중에는 방금 만든 에셋이 바로 안 불러와질 수 있어서 캐시를 먼저 본다
            if (!cache.TryGetValue(key, out var effect))
            {
                string path = $"{AssetOutputFolder}/Effects/{name}_{value}.asset";
                var asset = AssetDatabase.LoadAssetAtPath<T>(path);
                if (asset == null)
                {
                    asset = ScriptableObject.CreateInstance<T>();
                    setup(asset, value);
                    AssetDatabase.CreateAsset(asset, path);
                }
                effect = asset;
                cache[key] = effect;
            }
            item.Effects.Add(effect);
        }

        private const string WeaponsGroupName = "Remote_Weapons";
        private const string ConsumablesGroupName = "Remote_Consumables";
        private const string CharacterPartsGroupName = "Remote_CharacterParts";

        // 아이템 종류에 맞는 원격 그룹 이름을 돌려준다 — 소모품·잡템(음식·재료) / 옷 파츠(바닥 표시용 Static 모델) / 그 외(무기 등)
        // (2026-12-11 사용자 결정: GenericItem도 Remote_Consumables에 합침)
        private static string GetRemoteGroupName(RootItem item, string itemPath)
        {
            if (item is ConsumableItem || item is GenericItem) return ConsumablesGroupName;
            if (itemPath.StartsWith(WearablesOutputFolder)) return CharacterPartsGroupName;
            return WeaponsGroupName;
        }

        // 그룹을 찾고, 없으면 Remote_Weapons의 설정(원격 빌드·로드 경로 등)을 복사해 새로 만든다
        private static AddressableAssetGroup FindOrCreateRemoteGroup(AddressableAssetSettings settings, string groupName)
        {
            var group = settings.FindGroup(groupName);
            if (group != null) return group;

            var template = settings.FindGroup(WeaponsGroupName);
            if (template == null)
            {
                Debug.LogError($"[ItemAssetBakeHelper] '{groupName}' 그룹이 없고, 설정을 복사할 '{WeaponsGroupName}'도 없음");
                return null;
            }

            group = settings.CreateGroup(groupName, false, false, true, template.Schemas);
            Debug.Log($"[ItemAssetBakeHelper] '{groupName}' 그룹 새로 만듦 ('{WeaponsGroupName}' 설정 복사)");
            return group;
        }

        // 모든 아이템의 RemoteArtPrefab을 아이템 종류별 그룹에 등록한다. 이미 등록됐지만 다른 그룹에 있으면 맞는 그룹으로 옮긴다.
        // 등록이 빠지면 RuntimeKeyIsValid()는 true(GUID 형식만 봄)인데 런타임 로드는 InvalidKeyException으로 실패한다.
        private static void RegisterRemoteArtPrefabsAddressable()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            if (settings == null)
            {
                Debug.LogError("[ItemAssetBakeHelper] AddressableAssetSettings를 찾을 수 없음");
                return;
            }

            int alreadyOk = 0, skippedNoRef = 0, failed = 0, moved = 0;
            var markedPerGroup = new Dictionary<string, int>();

            var guids = AssetDatabase.FindAssets("t:RootItem", new[] { AssetOutputFolder });
            foreach (var soGuid in guids)
            {
                string itemPath = AssetDatabase.GUIDToAssetPath(soGuid);
                var item = AssetDatabase.LoadAssetAtPath<RootItem>(itemPath);
                if (item == null || item.RemoteArtPrefab == null || string.IsNullOrEmpty(item.RemoteArtPrefab.AssetGUID))
                {
                    skippedNoRef++;
                    continue;
                }

                var assetGuid = item.RemoteArtPrefab.AssetGUID;
                string groupName = GetRemoteGroupName(item, itemPath);
                var existing = settings.FindAssetEntry(assetGuid);
                if (existing != null && existing.parentGroup != null && existing.parentGroup.Name == groupName)
                {
                    alreadyOk++;
                    continue;
                }

                var group = FindOrCreateRemoteGroup(settings, groupName);
                if (group == null)
                {
                    failed++;
                    continue;
                }

                settings.CreateOrMoveEntry(assetGuid, group);
                if (existing != null)
                    moved++;  // 등록은 돼 있었지만 다른 그룹(예: 예전 분류로 Remote_Weapons)에 있던 것
                else
                    markedPerGroup[groupName] = markedPerGroup.TryGetValue(groupName, out int n) ? n + 1 : 1;
            }

            AssetDatabase.SaveAssets();
            string marked = markedPerGroup.Count == 0
                ? "0개"
                : string.Join(", ", markedPerGroup.Select(kv => $"{kv.Key} {kv.Value}개"));
            Debug.Log($"[ItemAssetBakeHelper] Addressable 신규 등록 [{marked}] / 그룹 이동 {moved}개 / 이미 등록됨 {alreadyOk}개 / RemoteArtPrefab 없음 {skippedNoRef}개 / 그룹 없음으로 실패 {failed}개");
        }

        private static void GenerateMissingPrefabsFromModels(string csvPath)
        {
            var lines = File.ReadAllLines(csvPath);
            var header = BuildHeaderIndex(lines[0]);
            int columnCount = header.Count;
            var modelPathCacheByRoot = new Dictionary<string, Dictionary<string, string>>(); // modelRoot → {파일명: fbx경로}
            int created = 0, alreadyExists = 0, noModel = 0, skipped = 0;

            AssetDatabase.StartAssetEditing();
            try
            {
                for (int i = 1; i < lines.Length; i++)
                {
                    var line = lines[i];
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    var cols = ParseCsvLine(line);
                    if (cols.Length < columnCount)
                    {
                        Debug.LogWarning($"[ItemAssetBakeHelper] Row {i + 1}: 컬럼 수 부족 ({cols.Length}) — 건너뜀");
                        skipped++;
                        continue;
                    }

                    string prefabName = cols[header["PrefabName"]];
                    string package = cols[header["Package"]];
                    bool hasPrefab = !header.TryGetValue("HasPrefab", out var hasPrefabIdx)
                        || !string.Equals(cols[hasPrefabIdx].Trim(), "FALSE", StringComparison.OrdinalIgnoreCase);

                    if (!hasPrefab) { skipped++; continue; }
                    if (!PackagePrefabRoots.TryGetValue(package, out var prefabRoot)) continue;
                    if (!PackageModelRoots.TryGetValue(package, out var modelRoot)) continue;

                    var prefabPath = $"{prefabRoot}/{prefabName}.prefab";
                    if (File.Exists(prefabPath))
                    {
                        alreadyExists++;
                        continue;
                    }

                    var modelIndex = GetOrBuildModelPathsByName(modelRoot, modelPathCacheByRoot);
                    if (!modelIndex.TryGetValue(prefabName, out var fbxPath))
                    {
                        Debug.LogWarning($"[ItemAssetBakeHelper] 모델 자체 없음: {package}/{prefabName}");
                        noModel++;
                        continue;
                    }

                    var fbxAsset = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
                    var instance = (GameObject)PrefabUtility.InstantiatePrefab(fbxAsset);
                    PrefabUtility.SaveAsPrefabAsset(instance, prefabPath);
                    DestroyImmediate(instance);
                    created++;
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
            }

            Debug.Log(
                $"[ItemAssetBakeHelper] 프리팹 생성 {created}개 / 이미 있음 {alreadyExists}개 / " +
                $"모델 자체 없음 {noModel}개 / 건너뜀 {skipped}개 (경로: {csvPath})");
        }

        private static ItemCategory ParseTags(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return ItemCategory.None;
            var result = ItemCategory.None;

            foreach (var token in raw.Split('|'))
            {
                if (Enum.TryParse<ItemCategory>(token.Trim(), out var flag))
                    result |= flag; // 여러 플래그를 하나의 변수에 누적해서 켜 넣는 전형적인 Flags enum 조합 패턴
                //result = None        // 0000000
                //token "Equipment" → flag = 0000001
                //result |= flag  →  result = 0000000 | 0000001 = 0000001
                //token "Weapon" → flag = 0000010
                //result |= flag  →  result = 0000001 | 0000010 = 0000011   // Equipment + Weapon 둘 다 켜짐
            }

            return result;
        }

        private static List<StatModifier> ParseStats(string[] cols, Dictionary<string, int> header)
        {
            var stats = new List<StatModifier>();
            AddStatIfPresent(stats, cols[header["Stat1_Type"]], cols[header["Stat1_Mod"]], cols[header["Stat1_Value"]]);
            AddStatIfPresent(stats, cols[header["Stat2_Type"]], cols[header["Stat2_Mod"]], cols[header["Stat2_Value"]]);
            AddStatIfPresent(stats, cols[header["Stat3_Type"]], cols[header["Stat3_Mod"]], cols[header["Stat3_Value"]]);

            return stats;
        }

        private static void AddStatIfPresent(List<StatModifier> stats, string typeRaw, string modRaw, string valueRaw)
        {
            // 이 패턴이 if/else if/else 중첩보다 선호되는 이유는 조건이 여러 개 겹칠 때 들여쓰기가 계속 깊어지는 걸 피할 수 있어서다.
            if (string.IsNullOrWhiteSpace(typeRaw)) return; // 그 Stat_Type 슬롯 안 쓰면 종료
            if (!Enum.TryParse<StatType>(typeRaw.Trim(), out var statType)) return; // Stat_Type칸에 값은 있는데, 그 값이 StatType enum에 정의된 이름(Attack, MagicAttack 등)과 일치하지 않으면(오타 등) 종료.
            if (!Enum.TryParse<ModifierType>(modRaw.Trim(), out var modType)) return; //  Stat_Mod 칸이 ModifierType(Flat, Percent 등)과 안 맞으면 종료.
            if (!float.TryParse(valueRaw, out var value)) return; // Stat_Value 칸이 숫자로 안 읽히면(빈칸, 오타 등) 종료

            stats.Add(new StatModifier { Type = statType, ModifierType = modType, Value = value });
        }
        
        private static string FindExistingAssetPath(string folder, string fileName)
        {
            if (!Directory.Exists(folder)) return null;
            var matches = Directory.GetFiles(folder, fileName, SearchOption.AllDirectories);
            return matches.Length > 0 ? matches[0].Replace('\\', '/') : null;
        }

        private static Sprite FindIcon(string package, string prefabName, Dictionary<string, Sprite> cache)
        {
            if (!PackageIconRoots.TryGetValue(package, out var root)) return null;
            string path = $"{root}/{prefabName}.png";

            // 다음에 같은 경로가 또 요청되면 재조회 안 하고 바로 꺼내 쓰기 위해 저장
            // 같은 아이콘 경로를 여러 행이 참조할 때 매번 AssetDatabase.LoadAssetAtPath를 반복 호출하지 않기 위한 메모이제이션(memoization)
            if (cache.TryGetValue(path, out var cached)) return cached; //여기서 캐시를 읽음

            var sprite = AssetDatabase.LoadAssetAtPath<Sprite>(path);
            cache[path] = sprite; //여기서 캐시를 저장

            if (sprite == null)
                Debug.LogWarning($"[ItemAssetBakeHelper] 아이콘 없음: {path}");
            return sprite;
        }

        private static GameObject FindPrefab(
            string package, string prefabName,
            Dictionary<string, GameObject> cache,
            Dictionary<string, Dictionary<string, string>> modelPathCacheByRoot)
        {
            if (!PackagePrefabRoots.TryGetValue(package, out var root)) return null;
            string path = $"{root}/{prefabName}.prefab";

            if (cache.TryGetValue(path, out var cached)) return cached;

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);

            // 커스텀 프리팹이 없으면 원본 FBX를 직접 참조 — 불필요한 프리팹 파일을 새로 만들지 않는다
            if (prefab == null && PackageModelRoots.TryGetValue(package, out var modelRoot))
            {
                var modelIndex = GetOrBuildModelPathsByName(modelRoot, modelPathCacheByRoot);
                if (modelIndex.TryGetValue(prefabName, out var modelPath))
                    prefab = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
            }

            cache[path] = prefab;

            if (prefab == null)
                Debug.LogWarning($"[ItemAssetBakeHelper] 프리팹 없음: {path}");
            return prefab;
        }

        private static AssetReferenceGameObject FindPrefabReference(
            string package, string prefabName,
            Dictionary<string, AssetReferenceGameObject> cache,
            Dictionary<string, Dictionary<string, string>> modelPathCacheByRoot)
        // <modelRoot(폴더 경로)               : "Assets/Models/PolygonFantasyKingdom/Models" -> "어느 폴더를 이미 스캔했는지"를 기억하는 캐시
        // <string  (FBX파일이름(확장자제외))   : "SM_Item_Ring_01" -> "그 폴더 안에 이름이 뭔 FBX가 어디 있는지"를 담은 검색용 맵"
        // string>> (그 FBX의 실제 에셋 경로)   : "Assets/Models/PolygonFantasyKingdom/Models/SM_Item_Ring_01.fbx"
        {
            if (!PackagePrefabRoots.TryGetValue(package, out var root)) return null;
            string path = $"{root}/{prefabName}.prefab";

            if (cache.TryGetValue(path, out var cached)) return cached;
            var guid = AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets);

            // 커스텀 프리팹이 없으면 원본 FBX를 직접 참조
            if (string.IsNullOrEmpty(guid) && PackageModelRoots.TryGetValue(package, out var modelRoot))
            {
                var modelIndex = GetOrBuildModelPathsByName(modelRoot, modelPathCacheByRoot);
                if (modelIndex.TryGetValue(prefabName, out var modelPath))
                    guid = AssetDatabase.AssetPathToGUID(modelPath, AssetPathToGUIDOptions.OnlyExistingAssets);
            }

            if (string.IsNullOrEmpty(guid))
            {
                Debug.LogWarning($"[ItemAssetBakeHelper] 프리팹 없음: {path}");
                cache[path] = null;
                return null;
            }

            var prefab = new AssetReferenceGameObject(guid);
            cache[path] = prefab;
            return prefab;
        }

        // CSV 한 줄을 필드 배열로 분리한다.
        // 표준 CSV 규칙대로 큰따옴표로 감싼 필드 안의 콤마는 구분자로 취급하지 않고,
        // ""로 이스케이프된 따옴표는 "로 복원한다
        // (PartEquipmentCsvGenerator.EscapeCsvField의 역함수 — 쓰기/읽기가 항상 쌍을 이루게 함)
        internal static string[] ParseCsvLine(string line)
        {
            var fields = new List<string>();
            var current = new System.Text.StringBuilder();
            bool inQuotes = false;

            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + -1] == '"')
                        {
                            current.Append('"');
                            i++; // 이스케이프된 "" 쌍 — 앞의 "만 담고 뒤 따옴표는 건너뜀
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        current.Append(c);
                    }
                }
                else if (c == '"')
                {

                    inQuotes = true;
                }
                else if (c == ',')
                {
                    fields.Add(current.ToString());
                    current.Clear();
                }
                else
                {
                    current.Append(c);
                }
            }
            fields.Add(current.ToString());
            return fields.ToArray();
        }

        internal static Dictionary<string, int> BuildHeaderIndex(string headerLine)
        {
            // 컬럼 이름 → 위치. CSV에 컬럼이 추가/이동돼도 cols[고정숫자] 하드코딩 없이 이름으로 찾도록 함
            var headers = ParseCsvLine(headerLine);
            var index = new Dictionary<string, int>();
            for (int i = 0; i < headers.Length; i++)
                index[headers[i].Trim()] = i;
            return index;   // 키(key) = 헤더의 컬럼 이름 문자열 ("PrefabName", "Package", "HasPrefab" ...)
                            // 값(value) = 그 컬럼이 몇 번째 위치(인덱스)인지(0, 1, ... 21)
                            // header["Package"]가 1이라는 숫자로 바뀌고, 결국 cols[1]을 읽는 것과 완전히 동일한 결과가 나온다.
        }

        private static Dictionary<string, string> GetOrBuildModelPathsByName(string modelRoot, Dictionary<string, Dictionary<string, string>> cache)
        {
            // 이미 만든 인덱스면 재사용
            if (cache.TryGetValue(modelRoot, out var pathsByName)) return pathsByName;

            pathsByName = new Dictionary<string, string>();
            foreach (var guid in AssetDatabase.FindAssets("t:Model", new[] { modelRoot }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                pathsByName[Path.GetFileNameWithoutExtension(path)] = path;
                //           └─ 키(Name) "SM_Item_Ring_01" ← └─ 값(Path) "Assets/.../SM_Item_Ring_01.fbx"
            }

            cache[modelRoot] = pathsByName;
            return pathsByName;
        }

        #endregion

        #region 파츠 장비(Wearable, 그룹 B/C) SO 직접 베이킹
        private static void GenerateEquipmentItemsFromTable(AvatarPartKeyTableSO table, bool overwrite)
        {
            var restrictionCache = new Dictionary<string, SlotRestriction>();
            var iconCache = new Dictionary<string, Sprite>();
            // CSV 한 번 로드해서 아래로 흘려보내기:
            var csvLookup = LoadPartCsvRows(PartEquipmentCsvGenerator.CsvOutputPath, out var csvHeader);
            int created = 0, updated = 0, skipped = 0, missingIcon = 0, missingRestriction = 0;

            // StartAssetEditing 배치 중에는 방금 만든 폴더가 IsValidFolder에 바로 안 잡히는 문제가
            // 있어서(GenerateFromCsv와 동일 이유), 배치 시작 전에 미리 만들어둔다.
            EditorFolderUtils.EnsureFolder(WearablesOutputFolder);

            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (var partType in PartEquipmentCatalog.GroupBPartTypes)
                {
                    foreach (var gender in new[] { Gender.Male, Gender.Female })
                    {
                        BakeEquipmentItemsForPart(
                            table, partType, gender, isGroupC: false, overwrite, restrictionCache, iconCache,
                            csvLookup, csvHeader,
                            ref created, ref updated, ref skipped, ref missingIcon, ref missingRestriction);
                    }
                }

                foreach (var partType in PartEquipmentCatalog.GroupCPartTypes)
                {
                    // AllGenderParts만 쓰는 그룹이라 Male/Female 어느 쪽으로 조회해도 결과가 같음 — 중복 방지 위해 한 번만 호출
                    BakeEquipmentItemsForPart(
                                table, partType, Gender.Male, isGroupC: true, overwrite, restrictionCache, iconCache,
                                csvLookup, csvHeader,
                                ref created, ref updated, ref skipped, ref missingIcon, ref missingRestriction);
                }

                // Head는 그룹 A 예외 — No_Elements 서브타입만 헬멧 장착 조건으로 잠금 대상
                foreach (var gender in new[] { Gender.Male, Gender.Female })
                {
                    BakeHeadNoElementsForGender(
                        table, gender, overwrite, restrictionCache, iconCache,
                        csvLookup, csvHeader,
                        ref created, ref updated, ref skipped, ref missingIcon, ref missingRestriction);
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
                EditorUtility.SetDirty(table);
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
            }

            Debug.Log(
                $"[ItemAssetBakeHelper] 파츠 장비/잠금 아이템 생성 {created}개 / 갱신 {updated}개 / 건너뜀 {skipped}개 / " +
                $"아이콘 없음 {missingIcon}개 / SlotRestriction 없음 {missingRestriction}개 → {WearablesOutputFolder}");
        }

        // 그룹 B/C ItemSO 굽기
        private static void BakeEquipmentItemsForPart(
            AvatarPartKeyTableSO table, PartType partType, Gender gender, bool isGroupC, bool overwrite,
            Dictionary<string, SlotRestriction> restrictionCache, Dictionary<string, Sprite> iconCache,
            Dictionary<string, string[]> csvLookup, Dictionary<string, int> csvHeader,
            ref int created, ref int updated, ref int skipped, ref int missingIcon, ref int missingRestriction)
        {
            var candidates = table.GetCandidates(partType, gender);
            var thumbnails = table.GetThumbnailNames(partType, gender);
            string genderTag = isGroupC ? "All" : gender.ToString();

            // 인덱스 0은 그룹 B(맨몸)/그룹 C(장착 안함) 둘 다 무료 슬롯이라 CSV 대상에서 제외
            for (int index = 1; index < candidates.Count; index++)
            {
                string subType = table.GetSubType(partType, gender, index);
                string thumbnailName = index < thumbnails.Count ? thumbnails[index] : string.Empty;
                BakeSingleEquipmentItem(
                     table, partType, genderTag, index, subType, thumbnailName, isGroupC, overwrite,
                     restrictionCache, iconCache, csvLookup, csvHeader,
                     ref created, ref updated, ref skipped, ref missingIcon, ref missingRestriction);
            }
        }

        // 그룹 A 헬멧 ItemSO 굽기
        private static void BakeHeadNoElementsForGender(
            AvatarPartKeyTableSO table, Gender gender, bool overwrite,
            Dictionary<string, SlotRestriction> restrictionCache, Dictionary<string, Sprite> iconCache,
            Dictionary<string, string[]> csvLookup, Dictionary<string, int> csvHeader,
            ref int created, ref int updated, ref int skipped, ref int missingIcon, ref int missingRestriction)
        {
            var candidates = table.GetCandidates(PartEquipmentCatalog.HeadLockPartType, gender);
            var thumbnails = table.GetThumbnailNames(PartEquipmentCatalog.HeadLockPartType, gender);
            string genderTag = gender.ToString();

            // 그룹 A는 All_Elements는 전부 무료, No_Elements만 잠금 대상
            for (int index = 0; index < candidates.Count; index++)
            {
                string subType = table.GetSubType(PartEquipmentCatalog.HeadLockPartType, gender, index);
                // All_Elements인 경우 패스.
                if (!string.Equals(subType, PartEquipmentCatalog.HeadLockSubType, StringComparison.OrdinalIgnoreCase))
                    continue;
                string thumbnailName = index < thumbnails.Count ? thumbnails[index] : string.Empty;
                BakeSingleEquipmentItem(
                     table, PartEquipmentCatalog.HeadLockPartType, genderTag, index, subType, thumbnailName,
                     isGroupC: false, overwrite, restrictionCache, iconCache, csvLookup, csvHeader,
                     ref created, ref updated, ref skipped, ref missingIcon, ref missingRestriction);
            }
        }

        // 인덱스 하나에 대해 EquipmentItem 생성/갱신 + RequiredItems 연결까지 담당하는 공용 로직.
        // 그룹 B/C(index>=1 전부)와 Head No_Elements(subType 필터링)가 "어떤 인덱스를 돌릴지"만
        // 다르고 이 뒤 처리는 완전히 같아서 분리함 — BakeEquipmentItemsForPart/BakeHeadNoElementsForGender
        // 둘 다한테서 호출되는 공유 헬퍼라 그 두 메서드 다음(하위 레벨)에 배치
        private static void BakeSingleEquipmentItem(
            AvatarPartKeyTableSO table, PartType partType, string genderTag, int index,
            string subType, string thumbnailName, bool isGroupC, bool overwrite,
            Dictionary<string, SlotRestriction> restrictionCache, Dictionary<string, Sprite> iconCache,
            Dictionary<string, string[]> csvLookup, Dictionary<string, int> csvHeader,
            ref int created, ref int updated, ref int skipped, ref int missingIcon, ref int missingRestriction)
        {
            string fallbackTitle = PartEquipmentCatalog.BuildTitle(partType, genderTag, subType, index, isGourpC: isGroupC);
            string assetPath = $"{WearablesOutputFolder}/{partType}_{genderTag}_{index:00}.asset";
            bool exists = File.Exists(assetPath);
            if (exists && !overwrite) // 덮어쓰기 x면 패스
            {
                skipped++;
                return;
            }

            EquipmentItem item;
            if (exists)
            {
                item = AssetDatabase.LoadAssetAtPath<EquipmentItem>(assetPath);
                if (item == null)  // ItemSO 경로가 있고 실제 아이템이 없을때
                {
                    Debug.LogWarning($"[ItemAssetBakeHelper] 기존 에셋 로드 실패 — {assetPath}");
                    skipped++;
                    return;
                }
            }
            else // 경로가 없으면 새로 생성 (순수 RAM 상의 임시 객체)
            {
                item = ScriptableObject.CreateInstance<EquipmentItem>();
            }

            // 핵심 변경.
            // CSV row 있으면 (FantasyName/Stat1~3) 우선 사용 — 없으면 자동조합 제목 + 빈 Stats로 폴백.
            // 미러 Right는 FindCsvRow가 Left의 행을 그대로 찾아줌
            var csvCols = csvHeader != null ? FindCsvRow(csvLookup, partType, genderTag, index) : null;
            string fantasyName = csvCols != null ? csvCols[csvHeader["FantasyName"]] : string.Empty;

            item.Title = !string.IsNullOrWhiteSpace(fantasyName) ? fantasyName : fallbackTitle;
            item.Tags = ItemCategory.Equipment;
            item.Stats = csvCols != null ? ParseStats(csvCols, csvHeader) : new List<StatModifier>();
            item.MaxStackSize = 1;
            item.ArtPrefab = null;
            // 바닥에 떨어졌을 때 보일 모델 — 썸네일과 같은 Static(리그 없는 MeshRenderer) 프리팹을 원격 참조로 연결.
            // 등록은 "빠진 Addressable 등록" 버튼이 Remote_CharacterParts 그룹에 한다.
            item.RemoteArtPrefab = FindStaticPartReference(thumbnailName);

            var restriction = FindSlotRestriction(partType.ToString(), restrictionCache);
            if (restriction != null)
                item.Restriction = restriction;
            else
                missingRestriction++;

            var icon = FindThumbnailSprite(table, thumbnailName, iconCache);
            if (icon != null)
                item.UiIcon = icon;
            else
                missingIcon++;

            if (exists) // 덮어 씌우기
            {
                EditorUtility.SetDirty(item);
                updated++;
            }
            else // 진짜 에셋"으로 등록
            {
                // ScriptableObject.CreateInstance → (필드 채우기) → AssetDatabase.CreateAsset인 이유 :
                // 메모리에서 먼저 다 채워놓고, 마지막에 딱 한 번 진짜로 디스크에 쓰는 것
                AssetDatabase.CreateAsset(item, assetPath);
                created++;
            }

            SetRequiredItem(table, partType, genderTag, index, item);

        }

        // 썸네일 이름(= Static 프리팹 이름, 예: Chr_Torso_Female_03_Static)으로 Static 파츠 프리팹을 찾아 원격 참조로 만든다
        private static AssetReferenceGameObject FindStaticPartReference(string thumbnailName)
        {
            if (string.IsNullOrEmpty(thumbnailName))
                return null;

            const string root = "Assets/Models/PolygonFantasyHeroCharacters/Prefabs/Characters_ModularParts_Static";
            foreach (var guid in AssetDatabase.FindAssets($"{thumbnailName} t:Prefab", new[] { root }))
            {
                // FindAssets는 부분 일치라, 파일명이 정확히 같은 것만 채택
                if (Path.GetFileNameWithoutExtension(AssetDatabase.GUIDToAssetPath(guid)) == thumbnailName)
                    return new AssetReferenceGameObject(guid);
            }

            Debug.LogWarning($"[ItemAssetBakeHelper] Static 파츠 프리팹 없음: {thumbnailName}");
            return null;
        }

        private static Sprite FindThumbnailSprite(AvatarPartKeyTableSO table, string thumbnailName, Dictionary<string, Sprite> cache)
        {
            if (string.IsNullOrEmpty(thumbnailName))
                return null;
            if (cache.TryGetValue(thumbnailName, out var cached))
                return cached;

            const string root = "Assets/07.Textures/CharacterPartThumbnails";
            Sprite found = null;
            foreach (var guid in AssetDatabase.FindAssets($"{thumbnailName} t:Sprite", new[] { root }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                // FindAssets는 부분 일치라, 파일명이 정확히 같은 것만 채택
                if (Path.GetFileNameWithoutExtension(path) != thumbnailName)
                    continue;
                found = AssetDatabase.LoadAssetAtPath<Sprite>(path);
                break;
            }

            cache[thumbnailName] = found;
            return found;
        }

        // 마지막에 생성된 item을 table의 PartEntry.MaleRequiredItems/FemaleRequiredItems/AllGenderRequiredItems에 인덱스 맞춰 되꽂는 헬퍼
        private static void SetRequiredItem(AvatarPartKeyTableSO table, PartType partType, string genderTag, int index, EquipmentItem item)
        {
            var entry = table.Entries.Find(e => e.PartType == partType);
            if (entry == null)
                return;

            var list = genderTag switch
            {
                "Male" => entry.MaleRequiredItems,
                "Female" => entry.FemaleRequiredItems,
                _ => entry.AllGenderRequiredItems,
            };

            while (list.Count <= index)
                list.Add(null); // 인덱스가 리스트 길이보다 크면 null로 패딩 후 채움 — 인덱스 밀림 방지

            list[index] = item;
        }

        #endregion

        #region 공용 헬퍼 (여러 베이킹 경로에서 공유)

        private static SlotRestriction FindSlotRestriction(string title, Dictionary<string, SlotRestriction> cache)
        {
            if (cache.TryGetValue(title, out var cached)) return cached;

            var guids = AssetDatabase.FindAssets("t:SlotRestriction", new[] { RestrictionSearchFolder });
            foreach (var guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);       // GUID → 파일 경로
                var restriction = AssetDatabase.LoadAssetAtPath<SlotRestriction>(path); // 파일 경로 → 실제 오브젝트 로드후 <SlotRestriction> 타입으로 캐스팅
                if (restriction != null && restriction.Title == title)
                {
                    cache[title] = restriction;
                    return restriction;         // Title 문자열로 최종 매칭
                }
            }
            Debug.LogWarning($"[ItemAssetBakeHelper] SlotRestriction '{title}' 못 찾음");
            cache[title] = null;
            return null;
        }


        // LoadPartCsvRows(csvPath)  →  CSV 파일을 한 번 통째로 읽어서 csvLookup(Dictionary) 완성
        // PartEquipmentItems.csv를 (PartType_Gender_Index) 키로 인덱싱. 파일 없으면 빈 딕셔너리 + header=null
        private static Dictionary<string, string[]> LoadPartCsvRows(string csvPath, out Dictionary<string, int> header)
        {
            // lookup 없이 → 매번 CSV 파일 552줄을 처음부터 다시 훑어서 일치하는 줄을 찾아야 함(비효율)
            // lookup 있으면 → csvLookup["Torso_Male_5"]처럼 키 하나로 즉시 찾음
            header = null;
            var lookup = new Dictionary<string, string[]>();
            if (!File.Exists(csvPath)) return lookup;

            var lines = File.ReadAllLines(csvPath);
            if (lines.Length == 0) return lookup;

            header = BuildHeaderIndex(lines[0]);
            int columnCount = header.Count;

            for (int i = 1; i < lines.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i])) continue;

                var cols = ParseCsvLine(lines[i]);
                if (cols.Length < columnCount) continue;

                string key = BuildCsvRowKey(cols[header["PartType"]], cols[header["Gender"]], cols[header["Index"]]);
                lookup[key] = cols;
            }

            // ★ FantasyName 중복 감지 — Gender 컬럼 값(Male/Female/All)이 같은 것끼리만 비교한다.
            // 그룹 B는 성별별로 별도 아이템이라 남녀 간 같은 이름은 중복이 아님
            var fantasyNameSeen = new HashSet<string>();
            foreach (var cols in lookup.Values)
            {
                // 컬럼에 FantasyName에 해당하는 것 찾음
                string fantasyName = cols[header["FantasyName"]];
                if (string.IsNullOrEmpty(fantasyName)) continue;

                // ex) Gender가 "Male"이고 이름이 "심야 도적의 장갑"이면 결과는 "Male|심야 도적의 장갑"
                // 남녀 장비이름이 "심야 도적의 장갑"으로 똑같아도 Gender가 다르니까 중복이 아님
                string dupKey = $"{cols[header["Gender"]]}|{fantasyName}";
                // "이 키가 이미 있어서 못 넣었을 때(=중복 발견했을 때)"
                if (!fantasyNameSeen.Add(dupKey))
                    Debug.LogWarning($"[ItemAssetBakeHelper] FantasyName 중복: \"{fantasyName}\" ({cols[header["Gender"]]})");
            }

            return lookup;
        }

        private static string BuildCsvRowKey(string partType, string gender, string index) => $"{partType}_{gender}_{index}";

        // 미러 Right는 CSV에 자기 행이 없음(Left 1행만 저장) — Left 파트타입으로 대신 조회
        private static string[] FindCsvRow(Dictionary<string, string[]> csvLookup, PartType partType, string genderTag, int index)
        {
            var lookupPartType = MirroredPartPairs.IsRight(partType)
                            && MirroredPartPairs.TryGetMirror(partType, out var mirror)
                            ? mirror : partType;
            string key = BuildCsvRowKey(lookupPartType.ToString(), genderTag, index.ToString());
            return csvLookup.TryGetValue(key, out var cols) ? cols : null;
        }

        #endregion
    }
}
