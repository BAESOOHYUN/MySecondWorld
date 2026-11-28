#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using MySecondWorld.UI;

namespace MySecondWorld.EditorTools
{
    /// <summary>
    /// CombatHUDCanvas의 해상도 반응형(CanvasScaler), CompanionInfo(NPC 소환/동료 정보),
    /// 포션/부활 버튼 생성 및 CompanionHUDController 바인딩을 자동 구성하는 에디터 툴.
    /// </summary>
    public static class CombatHUDCanvasSetup
    {
        private const string PrefabPath = "Assets/03.Prefab/UI/Canvas/CombatHUDCanvas.prefab";

        // Fonts
        private const string FontBoldPath = "Assets/TextMesh Pro/NANUM/DynamicFonts/NanumSquareRoundB Dynamic SDF.asset";

        // Sprites
        private const string CircleBtnPath = "Assets/External/Layer Lab/GUI Pro-SimpleCasual/ResourcesData/Sprites/Components/Button/Button_Demo_Dark/Btn_IconButton_Circle_90.png";
        private const string PotionIconPath = "Assets/External/Layer Lab/GUI Pro-SimpleCasual/ResourcesData/Sprites/Components/Icon_PictoIcons/256/PictoIcon_Potion.Png";
        private const string ReviveIconPath = "Assets/External/Layer Lab/GUI Pro-SimpleCasual/ResourcesData/Sprites/Components/Icon_PictoIcons/256/PictoIcon_Revive_2.Png";

        [MenuItem("Tools/MySecondWorld/Setup Combat HUD Canvas Layout")]
        public static void SetupCombatHUDCanvas()
        {
            Debug.Log("[CombatHUDCanvasSetup] === CombatHUDCanvas 해상도 반응형 및 CompanionInfo 포션/부활 셋업 시작 ===");

            var fontBold = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(FontBoldPath);
            var circleBtnSprite = AssetDatabase.LoadAssetAtPath<Sprite>(CircleBtnPath);
            var potionIconSprite = AssetDatabase.LoadAssetAtPath<Sprite>(PotionIconPath);
            var reviveIconSprite = AssetDatabase.LoadAssetAtPath<Sprite>(ReviveIconPath);

            var root = PrefabUtility.LoadPrefabContents(PrefabPath);
            if (root == null)
            {
                Debug.LogError($"[CombatHUDCanvasSetup] 프리팹 로드 실패: {PrefabPath}");
                return;
            }

            try
            {
                // =========================================================================
                // 1. CanvasScaler 설정 (반응형 1920x1080 Match Height 1.0)
                // =========================================================================
                var scaler = root.GetComponent<CanvasScaler>() ?? root.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920f, 1080f);
                scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
                scaler.matchWidthOrHeight = 1.0f; // Height 기준 통일

                // =========================================================================
                // 2. CompanionInfo 위치 및 크기 최적화 (스킬 버튼과 겹침 원천 차단)
                // =========================================================================
                var playerHUD = root.transform.Find("PlayerHUD");
                var companionInfo = playerHUD != null ? playerHUD.Find("CompanionInfo") : root.transform.Find("CompanionInfo");
                if (companionInfo == null)
                {
                    Debug.LogError("[CombatHUDCanvasSetup] CompanionInfo를 찾을 수 없습니다.");
                    return;
                }

                var companionRect = companionInfo.GetComponent<RectTransform>();
                companionRect.anchorMin = new Vector2(1f, 0.5f);
                companionRect.anchorMax = new Vector2(1f, 0.5f);
                companionRect.pivot = new Vector2(0.5f, 0.5f);
                companionRect.anchoredPosition = new Vector2(-130f, 210f); // y: 210으로 상향 배치하여 스킬 버튼과의 간격 220px 확보
                companionRect.sizeDelta = new Vector2(150f, 150f);

                // 2-A. PictureFrame
                var pictureFrame = companionInfo.Find("PictureFrame") as RectTransform;
                if (pictureFrame != null)
                {
                    pictureFrame.anchorMin = new Vector2(0.5f, 0.5f);
                    pictureFrame.anchorMax = new Vector2(0.5f, 0.5f);
                    pictureFrame.pivot = new Vector2(0.5f, 0.5f);
                    pictureFrame.anchoredPosition = Vector2.zero;
                    pictureFrame.sizeDelta = new Vector2(150f, 150f);
                }

                // 2-B. FollowToggle (F 따라다니기 버튼) 위치 정돈 (사용자 커스텀: 9시 방향, 60x60)
                var followToggle = pictureFrame != null ? pictureFrame.Find("FollowToggle") as RectTransform : null;
                if (followToggle != null)
                {
                    followToggle.anchorMin = new Vector2(0.5f, 0.5f);
                    followToggle.anchorMax = new Vector2(0.5f, 0.5f);
                    followToggle.pivot = new Vector2(0.5f, 0.5f);
                    followToggle.anchoredPosition = new Vector2(-111f, -45f);
                    followToggle.sizeDelta = new Vector2(60f, 60f);
                }

                // 2-C. CompanionHPBar 위치 정돈 (초상화 바로 아래)
                var companionHPBar = companionInfo.Find("CompanionHPBar") as RectTransform;
                if (companionHPBar != null)
                {
                    companionHPBar.anchorMin = new Vector2(0.5f, 0.5f);
                    companionHPBar.anchorMax = new Vector2(0.5f, 0.5f);
                    companionHPBar.pivot = new Vector2(0.5f, 0.5f);
                    companionHPBar.anchoredPosition = new Vector2(0f, -95f);
                    companionHPBar.sizeDelta = new Vector2(180f, 24f);
                }

                // =========================================================================
                // 3. 포션(Potion) & 부활(Revive) 버튼 생성 (사용자 커스텀: HP바 하단 나란히 배치)
                // =========================================================================
                Transform btnParent = pictureFrame != null ? pictureFrame : companionInfo;

                // 3-A. PotionButton (HP바 하단 좌측: -44.5, -157, 80x80)
                var potionBtnGo = GetOrCreateChild(btnParent, "PotionButton");
                var potionBtnRect = potionBtnGo.GetComponent<RectTransform>();
                potionBtnRect.anchorMin = new Vector2(0.5f, 0.5f);
                potionBtnRect.anchorMax = new Vector2(0.5f, 0.5f);
                potionBtnRect.pivot = new Vector2(0.5f, 0.5f);
                potionBtnRect.anchoredPosition = new Vector2(-44.5f, -157f);
                potionBtnRect.sizeDelta = new Vector2(80f, 80f);

                var potionImg = potionBtnGo.GetComponent<Image>() ?? potionBtnGo.AddComponent<Image>();
                potionImg.color = Color.white;
                if (circleBtnSprite != null)
                {
                    potionImg.sprite = circleBtnSprite;
                    potionImg.type = Image.Type.Simple;
                }
                var potionButton = potionBtnGo.GetComponent<Button>() ?? potionBtnGo.AddComponent<Button>();

                // Potion Icon (50x50)
                var potionIconGo = GetOrCreateChild(potionBtnRect, "Icon");
                var potionIconRect = potionIconGo.GetComponent<RectTransform>();
                potionIconRect.anchorMin = new Vector2(0.5f, 0.5f);
                potionIconRect.anchorMax = new Vector2(0.5f, 0.5f);
                potionIconRect.pivot = new Vector2(0.5f, 0.5f);
                potionIconRect.anchoredPosition = Vector2.zero;
                potionIconRect.sizeDelta = new Vector2(50f, 50f);
                var potionIconImg = potionIconGo.GetComponent<Image>() ?? potionIconGo.AddComponent<Image>();
                potionIconImg.color = Color.white;
                if (potionIconSprite != null) potionIconImg.sprite = potionIconSprite;
                potionIconImg.raycastTarget = false;

                // Potion Count Text
                var potionCountGo = GetOrCreateChild(potionBtnRect, "CountText");
                var potionCountRect = potionCountGo.GetComponent<RectTransform>();
                potionCountRect.anchorMin = new Vector2(1f, 0f);
                potionCountRect.anchorMax = new Vector2(1f, 0f);
                potionCountRect.pivot = new Vector2(1f, 0f);
                potionCountRect.anchoredPosition = new Vector2(4f, -4f);
                potionCountRect.sizeDelta = new Vector2(36f, 20f);
                var potionCountTmp = potionCountGo.GetComponent<TextMeshProUGUI>() ?? potionCountGo.AddComponent<TextMeshProUGUI>();
                if (fontBold != null) potionCountTmp.font = fontBold;
                potionCountTmp.text = "0";
                potionCountTmp.fontSize = 15;
                potionCountTmp.fontStyle = FontStyles.Bold;
                potionCountTmp.alignment = TextAlignmentOptions.BottomRight;
                potionCountTmp.color = new Color(1f, 0.95f, 0.6f, 1f); // 골드 톤
                potionCountTmp.raycastTarget = false;

                // 3-B. ReviveButton (HP바 하단 우측: 44.5, -157, 80x80)
                var reviveBtnGo = GetOrCreateChild(btnParent, "ReviveButton");
                var reviveBtnRect = reviveBtnGo.GetComponent<RectTransform>();
                reviveBtnRect.anchorMin = new Vector2(0.5f, 0.5f);
                reviveBtnRect.anchorMax = new Vector2(0.5f, 0.5f);
                reviveBtnRect.pivot = new Vector2(0.5f, 0.5f);
                reviveBtnRect.anchoredPosition = new Vector2(44.5f, -157f);
                reviveBtnRect.sizeDelta = new Vector2(80f, 80f);

                var reviveImg = reviveBtnGo.GetComponent<Image>() ?? reviveBtnGo.AddComponent<Image>();
                reviveImg.color = Color.white;
                if (circleBtnSprite != null)
                {
                    reviveImg.sprite = circleBtnSprite;
                    reviveImg.type = Image.Type.Simple;
                }
                var reviveButton = reviveBtnGo.GetComponent<Button>() ?? reviveBtnGo.AddComponent<Button>();

                // Revive Icon (50x50)
                var reviveIconGo = GetOrCreateChild(reviveBtnRect, "Icon");
                var reviveIconRect = reviveIconGo.GetComponent<RectTransform>();
                reviveIconRect.anchorMin = new Vector2(0.5f, 0.5f);
                reviveIconRect.anchorMax = new Vector2(0.5f, 0.5f);
                reviveIconRect.pivot = new Vector2(0.5f, 0.5f);
                reviveIconRect.anchoredPosition = Vector2.zero;
                reviveIconRect.sizeDelta = new Vector2(50f, 50f);
                var reviveIconImg = reviveIconGo.GetComponent<Image>() ?? reviveIconGo.AddComponent<Image>();
                reviveIconImg.color = Color.white;
                if (reviveIconSprite != null) reviveIconImg.sprite = reviveIconSprite;
                reviveIconImg.raycastTarget = false;

                // Revive Count Text
                var reviveCountGo = GetOrCreateChild(reviveBtnRect, "CountText");
                var reviveCountRect = reviveCountGo.GetComponent<RectTransform>();
                reviveCountRect.anchorMin = new Vector2(1f, 0f);
                reviveCountRect.anchorMax = new Vector2(1f, 0f);
                reviveCountRect.pivot = new Vector2(1f, 0f);
                reviveCountRect.anchoredPosition = new Vector2(4f, -4f);
                reviveCountRect.sizeDelta = new Vector2(36f, 20f);
                var reviveCountTmp = reviveCountGo.GetComponent<TextMeshProUGUI>() ?? reviveCountGo.AddComponent<TextMeshProUGUI>();
                if (fontBold != null) reviveCountTmp.font = fontBold;
                reviveCountTmp.text = "0";
                reviveCountTmp.fontSize = 15;
                reviveCountTmp.fontStyle = FontStyles.Bold;
                reviveCountTmp.alignment = TextAlignmentOptions.BottomRight;
                reviveCountTmp.color = new Color(0.6f, 1f, 0.8f, 1f); // 민트 톤
                reviveCountTmp.raycastTarget = false;

                // =========================================================================
                // 4. CompanionHUDController 직렬화 필드 바인딩
                // =========================================================================
                var hudCtrl = companionInfo.GetComponent<CompanionHUDController>();
                if (hudCtrl != null)
                {
                    var so = new SerializedObject(hudCtrl);
                    BindField(so, "_potionButton", potionButton);
                    BindField(so, "_potionCountText", potionCountTmp);
                    BindField(so, "_reviveButton", reviveButton);
                    BindField(so, "_reviveCountText", reviveCountTmp);
                    so.ApplyModifiedProperties();
                    Debug.Log("[CombatHUDCanvasSetup] CompanionHUDController 필드 바인딩 완료 (_potionButton, _potionCountText, _reviveButton, _reviveCountText)");
                }
                else
                {
                    Debug.LogError("[CombatHUDCanvasSetup] CompanionInfo에서 CompanionHUDController를 찾을 수 없습니다.");
                }

                // =========================================================================
                // 5. 스킬 슬롯 배치 최적화 (컴패니언 HUD와의 안전 여백 추가 확보)
                // =========================================================================
                var combatControls = root.transform.Find("CombatControls");
                var skillSlotBar = combatControls != null ? combatControls.Find("SkillSlotBar") : null;
                if (skillSlotBar != null)
                {
                    AdjustSlotPosition(skillSlotBar, "Slot1", new Vector2(-310f, 190f));
                    AdjustSlotPosition(skillSlotBar, "Slot2", new Vector2(-270f, 290f));
                    AdjustSlotPosition(skillSlotBar, "Slot3", new Vector2(-180f, 350f));
                    AdjustSlotPosition(skillSlotBar, "Slot4", new Vector2(-80f, 350f));
                    Debug.Log("[CombatHUDCanvasSetup] 스킬 슬롯 아크 궤적 미세 조정 완료");
                }

                // =========================================================================
                // 6. 플레이어 포션 퀵슬롯 버튼 생성 (전투 조작부 Jump 좌측: -355, 95)
                // =========================================================================
                if (combatControls != null)
                {
                    var playerPotionGo = GetOrCreateChild(combatControls, "PlayerPotionButton");
                    var playerPotionRect = playerPotionGo.GetComponent<RectTransform>();
                    playerPotionRect.anchorMin = new Vector2(1f, 0f);
                    playerPotionRect.anchorMax = new Vector2(1f, 0f);
                    playerPotionRect.pivot = new Vector2(0.5f, 0.5f);
                    playerPotionRect.anchoredPosition = new Vector2(-355f, 95f);
                    playerPotionRect.sizeDelta = new Vector2(80f, 80f);

                    var playerPotionImg = playerPotionGo.GetComponent<Image>() ?? playerPotionGo.AddComponent<Image>();
                    playerPotionImg.color = Color.white;
                    if (circleBtnSprite != null)
                    {
                        playerPotionImg.sprite = circleBtnSprite;
                        playerPotionImg.type = Image.Type.Simple;
                    }
                    var playerPotionButton = playerPotionGo.GetComponent<Button>() ?? playerPotionGo.AddComponent<Button>();

                    // Icon (50x50)
                    var iconGo = GetOrCreateChild(playerPotionRect, "Icon");
                    var iconRect = iconGo.GetComponent<RectTransform>();
                    iconRect.anchorMin = new Vector2(0.5f, 0.5f);
                    iconRect.anchorMax = new Vector2(0.5f, 0.5f);
                    iconRect.pivot = new Vector2(0.5f, 0.5f);
                    iconRect.anchoredPosition = Vector2.zero;
                    iconRect.sizeDelta = new Vector2(50f, 50f);
                    var iconImg = iconGo.GetComponent<Image>() ?? iconGo.AddComponent<Image>();
                    iconImg.color = Color.white;
                    if (potionIconSprite != null) iconImg.sprite = potionIconSprite;
                    iconImg.raycastTarget = false;

                    // Count Text
                    var countGo = GetOrCreateChild(playerPotionRect, "CountText");
                    var countRect = countGo.GetComponent<RectTransform>();
                    countRect.anchorMin = new Vector2(1f, 0f);
                    countRect.anchorMax = new Vector2(1f, 0f);
                    countRect.pivot = new Vector2(1f, 0f);
                    countRect.anchoredPosition = new Vector2(4f, -4f);
                    countRect.sizeDelta = new Vector2(36f, 20f);
                    var countTmp = countGo.GetComponent<TextMeshProUGUI>() ?? countGo.AddComponent<TextMeshProUGUI>();
                    if (fontBold != null) countTmp.font = fontBold;
                    countTmp.text = "0";
                    countTmp.fontSize = 15;
                    countTmp.fontStyle = FontStyles.Bold;
                    countTmp.alignment = TextAlignmentOptions.BottomRight;
                    countTmp.color = new Color(1f, 0.95f, 0.6f, 1f); // 골드 톤
                    countTmp.raycastTarget = false;

                    // KeyLabel 제거 (채팅/대화창 입력 시 오작동 방지 및 순수 터치/클릭 버튼으로 동작)
                    var existingKey = playerPotionRect.Find("KeyLabel");
                    if (existingKey != null) Object.DestroyImmediate(existingKey.gameObject);

                    // PlayerHUDController 필드 바인딩
                    var playerInfo = playerHUD != null ? playerHUD.Find("PlayerInfo") : root.transform.Find("PlayerInfo");
                    var playerHudCtrl = playerInfo != null ? playerInfo.GetComponent<PlayerHUDController>() : null;
                    if (playerHudCtrl != null)
                    {
                        var so = new SerializedObject(playerHudCtrl);
                        BindField(so, "_potionButton", playerPotionButton);
                        BindField(so, "_potionCountText", countTmp);
                        so.ApplyModifiedProperties();
                        Debug.Log("[CombatHUDCanvasSetup] PlayerHUDController 필드 바인딩 완료 (_potionButton, _potionCountText)");
                    }
                    else
                    {
                        Debug.LogError("[CombatHUDCanvasSetup] PlayerHUDController를 찾을 수 없습니다.");
                    }
                }

                PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
                Debug.Log("[CombatHUDCanvasSetup] === CombatHUDCanvas 저장 완료! ===");
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }

        private static void AdjustSlotPosition(Transform slotBar, string slotName, Vector2 pos)
        {
            var slot = slotBar.Find(slotName) as RectTransform;
            if (slot != null)
            {
                slot.anchoredPosition = pos;
            }
        }

        private static GameObject GetOrCreateChild(Transform parent, string name)
        {
            var child = parent.Find(name);
            if (child != null) return child.gameObject;

            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return go;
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
                Debug.LogWarning($"[CombatHUDCanvasSetup] 필드 {propertyName}을 SerializedObject에서 찾지 못했습니다.");
            }
        }
    }
}
#endif
