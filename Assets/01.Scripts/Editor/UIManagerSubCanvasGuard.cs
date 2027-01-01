using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using MySecondWorld.UI;

namespace MySecondWorld.Editor
{
    /// <summary>
    /// UIManager의 서브 캔버스(_subCanvases)가 켜진 채로 저장되거나 Play 모드로 들어가지 않도록
    /// 프리팹 저장 시 / Play 진입 직전에 자동으로 비활성화한다.
    /// </summary>
    [InitializeOnLoad]
    public static class UIManagerSubCanvasGuard
    {
        static UIManagerSubCanvasGuard()
        {
            PrefabStage.prefabSaving += OnPrefabSaving;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        private static void OnPrefabSaving(GameObject prefabRoot)
        {
            if (prefabRoot == null) return;

            int disabled = 0;
            foreach (var uiManager in prefabRoot.GetComponentsInChildren<UIManager>(true))
                disabled += uiManager.DeactivateSubCanvases();

            if (disabled > 0)
                Debug.Log($"[UIManagerSubCanvasGuard] 프리팹 저장 전 서브 캔버스 {disabled}개 자동 비활성화");
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.ExitingEditMode) return;

            int disabled = 0;
            foreach (var uiManager in Object.FindObjectsByType<UIManager>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                disabled += uiManager.DeactivateSubCanvases();

            var prefabRoot = PrefabStageUtility.GetCurrentPrefabStage()?.prefabContentsRoot;
            if (prefabRoot != null)
            {
                foreach (var uiManager in prefabRoot.GetComponentsInChildren<UIManager>(true))
                    disabled += uiManager.DeactivateSubCanvases();
            }

            if (disabled > 0)
                Debug.Log($"[UIManagerSubCanvasGuard] Play 진입 전 서브 캔버스 {disabled}개 자동 비활성화");
        }
    }
}
