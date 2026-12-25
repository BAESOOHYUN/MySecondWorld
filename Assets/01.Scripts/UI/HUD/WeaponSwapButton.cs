using MySecondWorld.Combat.Player;
using UnityEngine;
using UnityEngine.EventSystems;

namespace MySecondWorld.UI
{
    // 무기 교체 화면 버튼. 누르면 검 → 활 → 마법 순서로 바꿔 든다
    public class WeaponSwapButton : MonoBehaviour, IPointerDownHandler
    {
        // 손가락이 닿으면 바로 바꾼다 (다른 전투 버튼과 같이 누르는 순간 반응)
        public void OnPointerDown(PointerEventData eventData)
        {
            if (PlayerHealth.IsLocalDown) return;
            var input = PlayerCombatInput.Local;
            if (input != null) input.SwapWeapon();
        }
    }
}
