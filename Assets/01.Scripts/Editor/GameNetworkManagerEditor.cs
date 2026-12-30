using Mirror;
using MySecondWorld.Network;
using UnityEditor;
using UnityEngine;

namespace MySecondWorld.Editor
{
    /// <summary>
    /// GameNetworkManager에 NetworkPrefabCatalogSO가 연결된 경우
    /// Mirror 기본 Registered Spawnable Prefabs 목록과 Populate/Clear 버튼을 숨기고
    /// 네트워크 프리팹 카탈로그 섹션 바로 위에 요약 정보를 표시한다.
    /// </summary>
    [CustomEditor(typeof(GameNetworkManager))]
    [CanEditMultipleObjects]
    public class GameNetworkManagerEditor : NetworkManagerEditor
    {
        public override void OnInspectorGUI()
        {
            var manager = target as GameNetworkManager;
            NetworkPrefabCatalogSO catalog = manager != null ? manager.PrefabCatalog : null;
            if (catalog == null)
            {
                base.OnInspectorGUI();
                return;
            }

            serializedObject.Update();

            SerializedProperty prop = serializedObject.GetIterator();
            bool enterChildren = true;
            bool bannerDrawn = false;

            while (prop.NextVisible(enterChildren))
            {
                enterChildren = false;

                if (!bannerDrawn && prop.name == "_prefabCatalog")
                {
                    EditorGUILayout.Space();
                    DrawCatalogBanner(manager, catalog);
                    bannerDrawn = true;
                }

                using (new EditorGUI.DisabledScope(prop.name == "m_Script"))
                {
                    EditorGUILayout.PropertyField(prop, true);
                }
            }

            if (!bannerDrawn)
            {
                EditorGUILayout.Space();
                DrawCatalogBanner(manager, catalog);
            }

            serializedObject.ApplyModifiedProperties();
        }

        private static void DrawCatalogBanner(GameNetworkManager manager, NetworkPrefabCatalogSO catalog)
        {
            int total = catalog.Monsters.Count + catalog.Companions.Count + catalog.Npcs.Count + catalog.Items.Count;
            EditorGUILayout.HelpBox(
                $"NetworkPrefabCatalogSO로 스폰 프리팹 관리 중 (총 {total}개)\n" +
                $"Monsters: {catalog.Monsters.Count}  |  Companions: {catalog.Companions.Count}  |  Npcs: {catalog.Npcs.Count}  |  Items: {catalog.Items.Count}",
                MessageType.Info);

            if (manager.spawnPrefabs != null && manager.spawnPrefabs.Count > 0)
            {
                EditorGUILayout.HelpBox(
                    $"레거시 spawnPrefabs에 {manager.spawnPrefabs.Count}개가 남아 있습니다. 카탈로그 사용 시 비워 두는 것을 권장합니다.",
                    MessageType.Warning);
                if (GUILayout.Button("남아 있는 spawnPrefabs 비우기"))
                {
                    Undo.RecordObject(manager, "GameNetworkManager: clear legacy spawnPrefabs");
                    manager.spawnPrefabs.Clear();
                    EditorUtility.SetDirty(manager);
                }
            }
        }
    }
}
