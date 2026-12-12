using UnityEngine;
using UnityEngine.SceneManagement;
using MySecondWorld.Pool;

namespace MySecondWorld.Combat.Monster
{
    // 몬스터 프리팹을 서버 풀에 넣을 인스턴스로 만든다.
    // 싸우는 부품(ActionRunner·CombatAIBrain 등)은 네트워크 부품이라 프리팹에 미리 붙어 있고, 여기서는 스탯만 넣는다.
    public static class MonsterFactory
    {
        // 풀 createFunc 전용 — 인스턴스가 최초로 태어날 때 1회만 호출됨.
        // 위치/회전은 Rent() 이후 호출부가 PrepareForSpawn으로 넣어주므로 여기선 다루지 않음
        public static GameObject CreatePooled(GameObject prefab, MonsterStatsSO stats, IGameObjectPool pool, Scene scene)
        {
            if (prefab == null || stats == null)
            {
                Debug.LogError($"[MonsterFactory] prefab 또는 stats가 비어있어 스폰을 건너뜀 (prefab={prefab}, stats={stats})");
                return null;
            }
            if (!prefab.TryGetComponent(out MonsterLifecycle _))
            {
                Debug.LogError($"[MonsterFactory] {prefab.name}에 MonsterLifecycle이 없어 스폰을 건너뜀", prefab);
                return null;
            }

            var instance = Object.Instantiate(prefab);
            instance.GetComponent<MonsterLifecycle>().Initialize(stats);
            instance.GetComponent<PooledObject>().Init(pool);
            SceneManager.MoveGameObjectToScene(instance, scene);
            return instance;
        }
    }
}
