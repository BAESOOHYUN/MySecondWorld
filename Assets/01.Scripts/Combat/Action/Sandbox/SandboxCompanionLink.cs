using Mirror;
using MySecondWorld.Combat.AI;
using UnityEngine;

namespace MySecondWorld.Combat.Sandbox
{
    // 전투 시험용 씬 전용: 컴패니언에게 '주인 = 시험 플레이어'를 이어 준다 (2026-12-12 전투 개편 5단계).
    // 본 게임에서는 컴패니언 소환 시 소환한 플레이어를 주인으로 넘기므로 이 스크립트는 쓰지 않는다.
    // 시험 플레이어는 접속 뒤에 생기므로 주인이 없거나 사라졌을 때마다 다시 찾는다.
    [RequireComponent(typeof(CombatAIBrain))]
    public class SandboxCompanionLink : NetworkBehaviour
    {
        private const float SearchInterval = 0.5f;

        private CombatAIBrain _brain;
        private float _nextSearchAt;

        // 두뇌를 찾아 둔다
        private void Awake() => _brain = GetComponent<CombatAIBrain>();

        // [서버] 주인이 없으면 일정 간격으로 시험 플레이어를 찾아 이어 준다
        [ServerCallback]
        private void Update()
        {
            if (_brain.Owner != null || Time.time < _nextSearchAt) return;
            _nextSearchAt = Time.time + SearchInterval;
            var player = FindFirstObjectByType<SandboxCombatInput>();
            if (player != null) _brain.ServerSetOwner(player.transform);
        }
    }
}
