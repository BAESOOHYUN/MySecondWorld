using System;
using Mirror;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MySecondWorld.Network
{
    // CompanionFactory / FloorItemFactory / PlayerFactory와 동일한 카테고리별 스폰 진입점.
    // 서버가 ZoneDefinitionSO의 NPC 배치 데이터를 읽어 동적 스폰할 때 사용한다.
    public static class NpcFactory
    {
        public static GameObject Create(GameObject npcPrefab, Vector3 position, Quaternion rotation, Scene targetScene, Guid matchId)
        {
            if (npcPrefab == null)
            {
                Debug.LogError("[NpcFactory] npcPrefab이 비어있어 스폰을 건너뜀");
                return null;
            }

            if (!npcPrefab.TryGetComponent(out NetworkIdentity _))
            {
                Debug.LogError($"[NpcFactory] '{npcPrefab.name}'에 NetworkIdentity가 없어 스폰을 건너뜀", npcPrefab);
                return null;
            }

            GameObject instance = UnityEngine.Object.Instantiate(npcPrefab, position, rotation);
            instance.name = npcPrefab.name;

            if (targetScene.IsValid() && targetScene.isLoaded)
                SceneManager.MoveGameObjectToScene(instance, targetScene);

            // NetworkServer.Spawn 직전에 matchId를 먼저 채워야 MatchInterestManagement가 첫 프레임부터 옵저버를 일치시킨다.
            if (instance.TryGetComponent(out NetworkMatch match))
                match.matchId = matchId;

            NetworkServer.Spawn(instance);
            return instance;
        }
    }
}
