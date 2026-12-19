using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VContainer.Unity;

// 로비(OpenWorldRobby)가 아닌 씬에서 Play를 시작하면 VContainer 루트 스코프(ProjectLifetimeScope)를 만들지 않는다 (2026-12-20).
// 루트 스코프 프리팹에는 로그인 UI·GameNetworkManager가 들어 있어서, 그대로 두면 에셋 팩 데모 씬이나 시험 씬에도 로그인 화면이 뜬다.
// 빌드는 항상 로비에서 시작하므로 에디터에만 필요하다.
// 방법: Play 직전에 VContainerSettings.RootLifetimeScope를 잠깐 비우고, 에디터로 돌아오면 되돌린다.
// 에셋을 더럽힘(SetDirty)으로 표시하지 않으므로 디스크의 설정 파일은 바뀌지 않는다.
[InitializeOnLoad]
public static class RootScopeLobbyOnlyPlayMode
{
    private const string LobbyScenePath = "Assets/00.Scenes/OpenWorldRobby.unity";
    private const string SavedKey = "RootScopeLobbyOnlyPlayMode.SavedRootScopeGuid"; // 도메인 리로드가 켜져 있어도 살아남게 SessionState에 둔다

    // 에디터가 켜질 때 한 번: Play 상태 변화를 구독하고, 혹시 못 되돌린 값이 있으면 되돌린다
    static RootScopeLobbyOnlyPlayMode()
    {
        EditorApplication.playModeStateChanged += OnPlayModeChanged;
        if (!EditorApplication.isPlayingOrWillChangePlaymode) Restore();
    }

    // Play 들어가기 직전엔 비우고, 에디터로 돌아오면 되돌린다
    private static void OnPlayModeChanged(PlayModeStateChange state)
    {
        if (state == PlayModeStateChange.ExitingEditMode && !WillStartInLobby()) Bypass();
        else if (state == PlayModeStateChange.EnteredEditMode) Restore();
    }

    // 이번 Play가 로비로 시작하는가 (시작 씬 고정이 있으면 그 씬 기준)
    private static bool WillStartInLobby()
    {
        var start = EditorSceneManager.playModeStartScene;
        var path = start != null ? AssetDatabase.GetAssetPath(start) : SceneManager.GetActiveScene().path;
        return path == LobbyScenePath;
    }

    // 루트 스코프 칸을 비우고, 되돌릴 프리팹을 GUID로 기억한다
    private static void Bypass()
    {
        var settings = FindSettings();
        if (settings == null || settings.RootLifetimeScope == null) return;
        var guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(settings.RootLifetimeScope));
        SessionState.SetString(SavedKey, guid);
        settings.RootLifetimeScope = null;
        Debug.Log("[PlayMode] 로비 씬이 아니라서 루트 스코프(로그인 UI 등)를 이번 Play에서만 끔");
    }

    // 기억해 둔 루트 스코프 프리팹을 설정에 다시 넣는다
    private static void Restore()
    {
        var guid = SessionState.GetString(SavedKey, "");
        if (string.IsNullOrEmpty(guid)) return;
        SessionState.EraseString(SavedKey);
        var settings = FindSettings();
        if (settings == null) return;
        var prefab = AssetDatabase.LoadAssetAtPath<LifetimeScope>(AssetDatabase.GUIDToAssetPath(guid));
        if (prefab != null) settings.RootLifetimeScope = prefab;
    }

    // 런타임이 읽는 것과 같은 설정 에셋(Preloaded Assets에 등록된 것)을 찾는다
    private static VContainerSettings FindSettings()
    {
        foreach (var asset in PlayerSettings.GetPreloadedAssets())
            if (asset is VContainerSettings s) return s;
        return null;
    }
}
