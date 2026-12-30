using System;
using System.Collections.Generic;
using Mirror;
using UnityEngine;
using UnityEngine.SceneManagement;
using MySecondWorld.Pool;

namespace MySecondWorld.Combat.Monster
{
    /// <summary>
    /// [클라 전용] Mirror가 몬스터를 Instantiate/Destroy하는 대신 풀에서 꺼내고 돌려놓게 한다.
    /// 서버 풀(MonsterWaveSpawner)과는 별개 — 클라는 AI 없는 순수 프리팹 사본을 재사용한다.
    /// </summary>
    public class ClientMonsterPool : IDisposable
    {
        private const int MaxPerPrefab = 8;   // 서버 풀(2/8)과 같은 상한

        private readonly List<GameObjectPool> _pools = new();
        private GameObject _holder;   // DontDestroyOnLoad 표지. 반납된 몬스터가 이 씬에서 쉰다
        private bool _disposed;       // 접속 종료 뒤 늦게 오는 반납을 걸러내는 표시

        // [스폰 핸들러] 서버 스폰 메시지가 오면 Instantiate 대신 불린다.
        // 풀에서 하나 꺼내 지금 ActiveScene으로 옮기고 위치를 맞춘다
        private GameObject Spawn(GameObjectPool pool, SpawnMessage msg)
        {
            GameObject go = pool.Rent(); // 비었으면 새로 만들고, 있으면 SetActive(true)
            Scene active = SceneManager.GetActiveScene();
            if (go.scene != active)
                SceneManager.MoveGameObjectToScene(go, active);
            go.transform.SetLocalPositionAndRotation(msg.position, msg.rotation);
            return go;
        }

        // [언스폰 핸들러] 몬스터가 사라질 때(사망·방 닫힘·시야 밖) Destroy 대신 불린다
        private void Unspawn(GameObjectPool pool, GameObject go)
        {
            // 접속 종료(Dispose) 뒤에 오는 반납은 돌려놓을 풀이 없으니 파괴한다
            if (_disposed)
            {
                UnityEngine.Object.Destroy(go);
                return;
            }

            pool.Return(go);   // SetActive(false). 상한을 넘으면 풀이 알아서 Destroy
            SceneManager.MoveGameObjectToScene(go, _holder.scene);   // 서브씬 언로드에 휩쓸리지 않게 피신
        }

        // 반납된 몬스터를 DontDestroyOnLoad로 보냄
        // 카탈로그의 몬스터 목록을 받아 스폰/언스폰 핸들러를 건다 (MonsterHealth 누락 시 경고 후 건너뜀)
        public void RegisterSpawnHandlers(IEnumerable<GameObject> monsterPrefabs)
        {
            _holder = new GameObject("[ClientMonsterPool]");
            UnityEngine.Object.DontDestroyOnLoad(_holder);

            if (monsterPrefabs == null) return;

            var registered = new HashSet<GameObject>();
            foreach (GameObject prefab in monsterPrefabs)
            {
                if (prefab == null || !registered.Add(prefab)) continue;

                if (!prefab.TryGetComponent(out MonsterHealth _))
                {
                    Debug.LogWarning($"[ClientMonsterPool] '{prefab.name}'에 MonsterHealth가 없어 클라 풀링 등록을 건너뜁니다.", prefab);
                    continue;
                }

                var pool = new GameObjectPool(() => UnityEngine.Object.Instantiate(prefab),
                                              defaultCapacity: 2, maxSize: MaxPerPrefab);
                _pools.Add(pool);

                NetworkClient.UnregisterPrefab(prefab);   // 폴백 경로 등으로 이미 기본 등록돼 있을 경우 "already used" 에러 방지
                NetworkClient.RegisterPrefab(prefab,
                    msg => Spawn(pool, msg),   // 람다가 이 프리팹 전용 풀을 기억한다
                    go => Unspawn(pool, go));
            }
        }

        // [접속 종료] 풀에서 쉬던 몬스터를 모두 파괴하고, 이후 반납은 Destroy로 돌린다
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var pool in _pools) pool.Dispose();
            _pools.Clear();
            if (_holder != null) UnityEngine.Object.Destroy(_holder);
        }
    }
}
