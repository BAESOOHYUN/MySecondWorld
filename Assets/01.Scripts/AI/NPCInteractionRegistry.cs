using System;
using System.Collections.Generic;
using UnityEngine;
using MySecondWorld.Interaction;

namespace MySecondWorld.AI
{
    /// <summary>
    /// NPC 공유 UI 점유 상태와 로컬 플레이어 근접 월드 NPC 목록을 전담 관리한다.
    /// </summary>
    public static class NPCInteractionRegistry
    {
        #region 필드 · 초기화

        // 공유 UI(메뉴·대화·상점)의 현재 소유자.
        // 1세트뿐인 공유 UI를 여러 NPC가 덮어쓰거나 남의 창을 잘못 닫지 않게 지켜주는 소유권 열쇠.
        private static NPCInteractable _uiOwner;

        // 로컬 플레이어가 현재 근접 트리거 안에 들어가 있는 월드 NPC 목록 (컴패니언 제외)
        private static readonly HashSet<NPCInteractable> _nearbyWorldNpcs = new();

        public static event Action NearbyChanged;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _uiOwner = null;
            _nearbyWorldNpcs.Clear();
            NearbyChanged = null;
        }

        #endregion

        #region 공유 UI 소유권

        public static bool IsUiOwner(NPCInteractable npc) => _uiOwner == npc;

        public static void ClaimUi(NPCInteractable npc)
        {
            if (_uiOwner != null && _uiOwner != npc)
                _uiOwner.ForceReset();

            _uiOwner = npc;
            OnUIChecker.SetConversationActive(true);
        }

        // 내가 현재 UI 소유자였을 때만 true 반환 (호출측이 UI·카메라 닫기 여부를 판단)
        public static bool ReleaseUi(NPCInteractable npc)
        {
            if (_uiOwner != npc) return false;

            _uiOwner = null;
            OnUIChecker.SetConversationActive(false);
            return true;
        }

        #endregion

        #region 근접 월드 NPC 목록

        public static void RegisterNearby(NPCInteractable npc)
        {
            if (npc != null && _nearbyWorldNpcs.Add(npc))
                NearbyChanged?.Invoke();
        }

        public static void UnregisterNearby(NPCInteractable npc)
        {
            if (npc != null && _nearbyWorldNpcs.Remove(npc))
                NearbyChanged?.Invoke();
        }

        public static bool IsWorldNpcNearby(string npcGuid)
        {
            if (string.IsNullOrEmpty(npcGuid)) return false;
            foreach (var npc in _nearbyWorldNpcs)
                if (npc != null && npc.NpcGuid == npcGuid) return true;
            return false;
        }

        #endregion
    }
}
