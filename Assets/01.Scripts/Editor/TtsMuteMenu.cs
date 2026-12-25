#if UNITY_EDITOR
using MySecondWorld.AI;
using UnityEditor;
using UnityEngine;

namespace MySecondWorld.Editor
{
    public static class TtsMuteMenu
    {
        private const string MenuPath = "Tools/AI/에디터 TTS 음소거 (크레딧 절약)";

        [MenuItem(MenuPath)]
        private static void ToggleMute()
        {
            bool next = !EditorPrefs.GetBool(NPCBrain.EditorMuteTtsPrefKey, false);
            EditorPrefs.SetBool(NPCBrain.EditorMuteTtsPrefKey, next);
            Menu.SetChecked(MenuPath, next);
            Debug.Log($"[AI] 에디터 TTS 음소거: {(next ? "ON (TTS API 호출 안 함)" : "OFF (정상 재생)")}");
        }

        [MenuItem(MenuPath, true)]
        private static bool ValidateToggleMute()
        {
            Menu.SetChecked(MenuPath, EditorPrefs.GetBool(NPCBrain.EditorMuteTtsPrefKey, false));
            return true;
        }
    }
}
#endif
