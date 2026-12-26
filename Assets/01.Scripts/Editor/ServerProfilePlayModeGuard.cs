using UnityEditor;
using UnityEditor.Build.Profile;
using UnityEngine;

namespace MySecondWorld.Editor
{
    // Linux Server(UNITY_SERVER) 프로필인 채로 실수로 Play를 누르는 함정(F2)을 막는 에디터 가드.
    // 빌드 후 강제 복구(불필요한 재임포트) 대신, Play 진입 직전에만 확인 팝업을 띄운다.
    [InitializeOnLoad]
    public static class ServerProfilePlayModeGuard
    {
        private const string WindowsProfilePath = "Assets/Settings/Build Profiles/Windows Client.asset";

        static ServerProfilePlayModeGuard()
        {
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
        }

        private static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.ExitingEditMode) return;
            if (!IsDedicatedServerProfile()) return;

            // 0 = Play 중단, 1 = 그대로 Play, 2 = Windows Client로 전환
            int choice = EditorUtility.DisplayDialogComplex(
                "Dedicated Server 프로필 경고",
                "현재 Active Build Profile이 Linux Server(UNITY_SERVER) 상태입니다.\n" +
                "이대로 Play하면 서버 전용 분기(NPC 대화 미동작 등)로 실행됩니다.",
                "Play 중단",
                "그대로 Play",
                "Windows Client로 전환");

            if (choice == 1) return; // 의도적 서버 테스트 → 그대로 Play 진행

            EditorApplication.isPlaying = false;

            if (choice == 2)
            {
                // playModeStateChanged 콜백 안에서 바로 타겟 전환하면 도메인 리로드와 겹칠 수 있어 다음 프레임으로 미룬다
                EditorApplication.delayCall += SwitchToWindowsClient;
            }
        }

        private static bool IsDedicatedServerProfile()
        {
#if UNITY_SERVER
            return true;
#else
            return EditorUserBuildSettings.standaloneBuildSubtarget == StandaloneBuildSubtarget.Server;
#endif
        }

        private static void SwitchToWindowsClient()
        {
            var profile = AssetDatabase.LoadAssetAtPath<BuildProfile>(WindowsProfilePath);
            if (profile != null)
                BuildProfile.SetActiveBuildProfile(profile);
            EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64);
            Debug.Log("[PlayMode] Windows Client 프로필로 전환을 시작합니다.");
        }
    }
}
