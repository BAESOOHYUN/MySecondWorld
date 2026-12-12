using UnityEngine;

namespace MySecondWorld.Foundation
{
    // 컴패니언을 데리고 있을 수 있는 대상. 서버에서만 호출한다.
    public interface ICompanionOwner
    {
        bool TryGetCompanion(out GameObject companion);
    }

    // 컴패니언에게 회복 포션을 먹이라고 요청한다. 내 화면에서 부른다.
    public interface ICompanionPotionUser
    {
        void RequestUsePotion();
    }
}