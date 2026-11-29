using UnityEngine;

namespace MySecondWorld.Foundation
{
    // 컴패니언을 데리고 있을 수 있는 대상. 서버에서만 호출한다.
    public interface ICompanionOwner
    {
        bool TryGetCompanion(out GameObject companion);
    }
}