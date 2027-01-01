using System;
using UnityEngine;
using UnityEngine.SceneManagement;
namespace MySecondWorld.Network
{
    // 씬 전환 알림 전용 정적 이벤트 허브 (1층 Network.Core).
    // 3층(ClientSceneSyncService)이 발행하고, 2층(CompanionHealth) 등이 구독해 역방향 의존을 막는다.
    public static class SceneSyncEvents
    {
        public static event Action<Scene> OnDestinationSceneActivated;
        public static event Action<Scene> OnAdditiveSceneUnloading; // 언로드 직전 대피 신호
        public static event Action OnLocalPlayerTeleported;         // 로컬 플레이어 강제 순간이동(포탈 등) — OnTriggerExit 누락 보정용

        // Domain Reload OFF — static 이벤트는 Play 세션을 넘어 구독자가 그대로 남는다.
        // 이전 세션에서 파괴된 인스턴스가 계속 구독돼 있으면, 다음 씬 로드 시점에
        // 죽은 인스턴스를 호출하다 예외가 터져서 그 아래 ACK 전송 코드까지 통째로 스킵된다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            OnDestinationSceneActivated = null;
            OnAdditiveSceneUnloading = null;
            OnLocalPlayerTeleported = null;
        }
        
        public static void RaiseDestinationSceneActivated(Scene scene)
            => OnDestinationSceneActivated?.Invoke(scene);

        public static void RaiseAdditiveSceneUnloading(Scene unloadingScene)
            => OnAdditiveSceneUnloading?.Invoke(unloadingScene);

        public static void RaiseLocalPlayerTeleported()
            => OnLocalPlayerTeleported?.Invoke();
    }
}