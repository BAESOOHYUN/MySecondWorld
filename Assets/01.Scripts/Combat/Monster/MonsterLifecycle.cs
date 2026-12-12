using System;
using Cysharp.Threading.Tasks;
using Mirror;
using UnityEngine;
using UnityEngine.AI;
using MySecondWorld.Pool;

namespace MySecondWorld.Combat.Monster
{
    // 몬스터 한 마리의 태어남과 죽음 (2026-12-13 본 게임 교체 2단계).
    // 움직이고 때리는 일은 CombatAIBrain·ActionRunner가 하고, 여기는 스탯 넣기·풀에서 다시 나올 때 초기화·
    // 죽은 뒤 풀 반납만 맡는다. 일하는 곳은 서버뿐이고, 다른 화면의 사본에서는 아무것도 안 한다.
    [RequireComponent(typeof(Health), typeof(PooledObject))]
    [DisallowMultipleComponent]
    public class MonsterLifecycle : MonoBehaviour, IActionPowerSource
    {
        private Health _health;
        private ActorCombatVisual _visual;
        private NavMeshAgent _agent;
        private MonsterStatsSO _stats;
        private int _life; // 몇 번째 생애인가 — 앞 생애의 '죽은 뒤 반납'이 다시 태어난 몬스터를 거둬 가지 않게

        // 죽는 모션까지 끝나 풀로 돌아갔다 (웨이브 스포너가 다음 소환에 쓴다)
        public event Action OnReturnedToPool;

        // [서버] 행동 실행기가 읽는 공격력
        public float AttackPower => _stats != null ? _stats.Attack : 0f;

        // 같은 오브젝트의 부품을 찾아 둔다
        private void Awake()
        {
            _health = GetComponent<Health>();
            _visual = GetComponent<ActorCombatVisual>();
            _agent = GetComponent<NavMeshAgent>(); // 허수아비처럼 걷지 않는 것은 없다
        }

        // 사망 알림 구독
        private void OnEnable() => _health.OnDied += HandleDied;

        // 사망 알림 해제
        private void OnDisable() => _health.OnDied -= HandleDied;

        // 팩토리가 처음 만들 때 한 번: 스탯의 체력과 몬스터 진영을 넣는다
        public void Initialize(MonsterStatsSO stats)
        {
            _stats = stats;
            _health.Initialize(stats.MaxHP, CombatFaction.Monster);
        }

        // [서버] 풀에서 꺼낸 직후: 지난 생애를 지우고 자리에 놓은 뒤 모든 화면에 스폰한다.
        // 길찾기는 옮긴 뒤 두뇌(CombatAIBrain.OnStartServer)가 켠다
        public void PrepareForSpawn(Vector3 position, Quaternion rotation)
        {
            _life++;
            if (_agent != null) _agent.enabled = false;
            transform.SetPositionAndRotation(position, rotation);
            _health.SetTargetable(true);
            if (_visual != null) _visual.ResetAnimatorState();

            if (NetworkServer.active) NetworkServer.Spawn(gameObject);
        }

        // [서버] HP 0: 쓰러지는 모션 → 잠시 뒤 풀로
        private void HandleDied()
        {
            if (_visual != null) _visual.PlayDeathAnimation();
            ReturnAfterDeath(_life).Forget();
        }

        // [서버] 쓰러지는 시간만큼 기다렸다가 화면 사본을 없애고 풀에 반납한다
        private async UniTaskVoid ReturnAfterDeath(int life)
        {
            float wait = _stats != null ? _stats.DeathDuration : 1.5f;
            try { await UniTask.Delay(TimeSpan.FromSeconds(wait), cancellationToken: destroyCancellationToken); }
            catch (OperationCanceledException) { return; }

            // 그 사이 방이 닫혀 이미 반납됐거나 다시 태어났으면 손대지 않는다
            if (life != _life || !gameObject.activeSelf) return;

            if (NetworkServer.active) NetworkServer.UnSpawn(gameObject); // 비활성화보다 먼저
            GetComponent<PooledObject>().ReturnToPool();
            OnReturnedToPool?.Invoke();
        }
    }
}
