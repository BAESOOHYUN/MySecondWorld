#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using MySecondWorld.UI;

namespace MySecondWorld.EditorTools
{
    /// <summary>
    /// ConfirmCanvas 프리팹에 수량 선택 UI(QuantityRow + QuantitySelector)를 추가하고
    /// ConfirmPanelUI 직렬화 필드를 바인딩하는 에디터 셋업 툴.
    /// </summary>
    public static class ConfirmCanvasSetup
    {
        private const string PrefabPath = "Assets/03.Prefab/UI/Canvas/ConfirmCanvas.prefab";
        private const string ButtonSpritePath = "Assets/External/Layer Lab/GUI Pro-SimpleCasual/ResourcesData/Sprites/Demo/Demo_Image/Image_Circle_White.png";
        private const string FontPath = "Assets/TextMesh Pro/NANUM/DynamicFonts/NanumBarunGothicBold Dynamic SDF.asset";

        [MenuItem("Tools/MySecondWorld/Setup Confirm Canvas QuantitySelector")]
        public static void SetupConfirmCanvas()
        {
            var btnSprite = AssetDatabase.LoadAssetAtPath<Sprite>(ButtonSpritePath);
            var font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(FontPath);

            var root = PrefabUtility.LoadPrefabContents(PrefabPath);
            if (root == null)
            {
                Debug.LogError($"[ConfirmCanvasSetup] 프리팹 로드 실패: {PrefabPath}");
                return;
            }

            try
            {
                var confirmPanel = root.transform.Find("ConfirmPanel") as RectTransform;
                if (confirmPanel == null)
                {
                    Debug.LogError("[ConfirmCanvasSetup] ConfirmPanel을 찾을 수 없습니다.");
                    return;
                }

                // 1. ConfirmPanel 높이 확장 (200 -> 250) - 설명 글자와 수량 선택 UI 겹침 방지
                confirmPanel.sizeDelta = new Vector2(360f, 250f);

                // 2. ConfirmText 위치/크기 조정 (Header와 QuantityRow 사이 공간에 안정적 배치)
                var confirmText = confirmPanel.Find("ConfirmText") as RectTransform;
                if (confirmText != null)
                {
                    confirmText.anchorMin = new Vector2(0.5f, 0.5f);
                    confirmText.anchorMax = new Vector2(0.5f, 0.5f);
                    confirmText.pivot = new Vector2(0.5f, 0.5f);
                    confirmText.anchoredPosition = new Vector2(0f, 27f);
                    confirmText.sizeDelta = new Vector2(320f, 65f);
                }

                // 3. QuantityRow 생성 및 HorizontalLayoutGroup 설정
                var quantityRow = confirmPanel.Find("QuantityRow") as RectTransform;
                if (quantityRow == null)
                {
                    var go = new GameObject("QuantityRow", typeof(RectTransform));
                    go.transform.SetParent(confirmPanel, false);
                    quantityRow = go.GetComponent<RectTransform>();
                }

                // 본문(ConfirmText)과 확인/취소 버튼 사이에 배치 (SiblingIndex 2)
                quantityRow.SetSiblingIndex(2);

                quantityRow.anchorMin = new Vector2(0.5f, 0f);
                quantityRow.anchorMax = new Vector2(0.5f, 0f);
                quantityRow.pivot = new Vector2(0.5f, 0.5f);
                quantityRow.anchoredPosition = new Vector2(0f, 85f);
                quantityRow.sizeDelta = new Vector2(280f, 34f);

                var hlg = quantityRow.GetComponent<HorizontalLayoutGroup>() ?? quantityRow.gameObject.AddComponent<HorizontalLayoutGroup>();
                hlg.spacing = 6f;
                hlg.childAlignment = TextAnchor.MiddleCenter;
                hlg.childControlWidth = false;
                hlg.childControlHeight = false;
                hlg.childScaleWidth = false;
                hlg.childScaleHeight = false;
                hlg.childForceExpandWidth = false;
                hlg.childForceExpandHeight = false;

                // 4. 5개 자식 생성 (-10, -1, 수량 텍스트, +1, +10)
                var btnMinus10 = CreateButton(quantityRow, "Btn_Minus10", "-10", 46f, 32f, btnSprite, font);
                var btnMinus1 = CreateButton(quantityRow, "Btn_Minus1", "-1", 40f, 32f, btnSprite, font);
                var textQuantity = CreateQuantityText(quantityRow, "Text_Quantity", 76f, 32f, font);
                var btnPlus1 = CreateButton(quantityRow, "Btn_Plus1", "+1", 40f, 32f, btnSprite, font);
                var btnPlus10 = CreateButton(quantityRow, "Btn_Plus10", "+10", 46f, 32f, btnSprite, font);

                // 5. QuantitySelector 컴포넌트 추가 및 필드 연결
                var selector = quantityRow.GetComponent<QuantitySelector>() ?? quantityRow.gameObject.AddComponent<QuantitySelector>();
                var soSelector = new SerializedObject(selector);
                BindField(soSelector, "_minus10Button", btnMinus10);
                BindField(soSelector, "_minus1Button", btnMinus1);
                BindField(soSelector, "_quantityText", textQuantity);
                BindField(soSelector, "_plus1Button", btnPlus1);
                BindField(soSelector, "_plus10Button", btnPlus10);
                soSelector.ApplyModifiedProperties();

                // 6. ConfirmPanelUI의 _quantitySelector 필드 연결
                var confirmPanelUI = root.GetComponent<ConfirmPanelUI>();
                if (confirmPanelUI != null)
                {
                    var soPanel = new SerializedObject(confirmPanelUI);
                    BindField(soPanel, "_quantitySelector", selector);
                    soPanel.ApplyModifiedProperties();
                    Debug.Log("[ConfirmCanvasSetup] ConfirmPanelUI._quantitySelector 바인딩 완료");
                }
                else
                {
                    Debug.LogError("[ConfirmCanvasSetup] root에서 ConfirmPanelUI를 찾을 수 없습니다.");
                }

                // 7. QuantityRow 비활성화 (기본 상태는 숨김)
                quantityRow.gameObject.SetActive(false);

                PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
                Debug.Log("[ConfirmCanvasSetup] === ConfirmCanvas 프리팹 갱신 및 저장 완료! ===");
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }

        private static Button CreateButton(Transform parent, string name, string label, float width, float height, Sprite sprite, TMP_FontAsset font)
        {
            var child = parent.Find(name);
            GameObject go;
            if (child != null)
            {
                go = child.gameObject;
            }
            else
            {
                go = new GameObject(name, typeof(RectTransform));
                go.transform.SetParent(parent, false);
            }

            var rt = go.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(width, height);

            var img = go.GetComponent<Image>() ?? go.AddComponent<Image>();
            img.sprite = sprite;
            img.type = Image.Type.Sliced;
            img.color = new Color(0.22f, 0.28f, 0.38f, 1f); // 다크 슬레이트 블루

            var btn = go.GetComponent<Button>() ?? go.AddComponent<Button>();
            var colors = btn.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color(0.961f, 0.961f, 0.961f, 1f);
            colors.pressedColor = new Color(0.784f, 0.784f, 0.784f, 1f);
            colors.disabledColor = new Color(0.784f, 0.784f, 0.784f, 0.502f);
            btn.colors = colors;

            var textChild = go.transform.Find("Text (TMP)");
            GameObject textGo;
            if (textChild != null)
            {
                textGo = textChild.gameObject;
            }
            else
            {
                textGo = new GameObject("Text (TMP)", typeof(RectTransform));
                textGo.transform.SetParent(go.transform, false);
            }

            var textRt = textGo.GetComponent<RectTransform>();
            textRt.anchorMin = Vector2.zero;
            textRt.anchorMax = Vector2.one;
            textRt.pivot = new Vector2(0.5f, 0.5f);
            textRt.anchoredPosition = Vector2.zero;
            textRt.sizeDelta = Vector2.zero;

            var tmp = textGo.GetComponent<TextMeshProUGUI>() ?? textGo.AddComponent<TextMeshProUGUI>();
            if (font != null) tmp.font = font;
            tmp.text = label;
            tmp.fontSize = 13;
            tmp.fontStyle = FontStyles.Bold;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = new Color(0.9f, 0.9f, 0.9f, 1f);
            tmp.raycastTarget = false;

            return btn;
        }

        private static TMP_Text CreateQuantityText(Transform parent, string name, float width, float height, TMP_FontAsset font)
        {
            var child = parent.Find(name);
            GameObject go;
            if (child != null)
            {
                go = child.gameObject;
            }
            else
            {
                go = new GameObject(name, typeof(RectTransform));
                go.transform.SetParent(parent, false);
            }

            var rt = go.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(width, height);

            var tmp = go.GetComponent<TextMeshProUGUI>() ?? go.AddComponent<TextMeshProUGUI>();
            if (font != null) tmp.font = font;
            tmp.text = "1개";
            tmp.fontSize = 16;
            tmp.fontStyle = FontStyles.Bold;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = new Color(1f, 0.88f, 0.4f, 1f); // 소프트 골드
            tmp.raycastTarget = false;

            return tmp;
        }

        private static void BindField(SerializedObject so, string propertyName, Object value)
        {
            var prop = so.FindProperty(propertyName);
            if (prop != null)
            {
                prop.objectReferenceValue = value;
            }
            else
            {
                Debug.LogWarning($"[ConfirmCanvasSetup] 필드 {propertyName}을 찾지 못했습니다.");
            }
        }
    }
}
#endif
