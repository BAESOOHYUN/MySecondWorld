using UnityEngine;
using Mirror;
using MySecondWorld.Combat.Companion;
using MySecondWorld.Foundation;

namespace MySecondWorld.Network.Companion
{
    public class CompanionAdminService
    {
        [System.Serializable]
        public struct CompanionEntry
        {
            public string id;
            public GameObject prefab;
        }

        private readonly ServerSessionService _sessionService;
        private readonly CompanionEntry[] _registry;

        public CompanionAdminService(ServerSessionService sessionService, CompanionEntry[] registry)
        {
            _sessionService = sessionService;
            _registry = registry;
        }

        public GameObject GetPrefab(string companionId)
        {
            if (_registry == null) return null;
            foreach (var entry in _registry)
                if (entry.id == companionId) return entry.prefab;
            return null;
        }

        // TODO : 테스트용 — Recruit() 실제 인게임 진입점(퀘스트/이벤트)이 생기면 이 메서드는 삭제
        public void Recruit(NetworkConnectionToClient conn, string companionId)
        {
            var prefab = GetPrefab(companionId);
            if (prefab == null)
            {
                Debug.LogWarning($"[CompanionAdmin] companionId '{companionId}'에 매칭되는 프리팹이 레지스트리에 없음");
                return;
            }
            _sessionService.RecruitCompanion(conn, prefab, companionId);
        }

        // 디버그 전용 — 사망 애니메이션까지 거치는 진짜 죽음
        public void Kill(NetworkConnectionToClient conn)
        {
            if (!_sessionService.Sessions.TryGetValue(conn.connectionId, out var session)) return;
            if (session.companionIdentity == null) return;
            if (session.companionIdentity.TryGetComponent(out ICompanionServerState serverState))
                serverState.DebugKill();
        }

        // 부활: 죽은 컴패니언이 있고, 부활 아이템이 있을 때만
        public void Revive(NetworkConnectionToClient conn)
        {
            if (!_sessionService.Sessions.TryGetValue(conn.connectionId, out var session)) return;  // 세션(서버가 가진 접속자 정보)이 없는 접속이면 무시
            if (session.companionIdentity == null) return; // 컴패니언을 소환하지 않은 상태
            if (!session.companionIdentity.TryGetComponent(out ICompanionServerState serverState)) return;  // 컴패니언에게서 생사를 다루는 컴포넌트를 못 찾음
            if (serverState.IsAlive) return;  // 이미 살아 있음. 아이템이 낭비되지 않게 소모보다 먼저 검사한다
            if (!conn.identity.TryGetComponent(out NetworkInventoryActions inventoryActions)) return;  // 플레이어에게 가방 담당 컴포넌트가 없음
            if (!inventoryActions.TryConsumeReviveItem()) return;  // 부활 아이템이 없음. 있으면 이 줄에서 1개가 소모된다

            serverState.Revive(conn.identity.transform.position); // 플레이어 곁에서 부활
        }

        // 초상화 클릭 소환해제: 남은 HP와 사망 여부를 세션에 적고 오브젝트를 지운다.
        // 다시 부르면 RecruitCompanion이 새로 만들고, 적어 둔 HP·생사를 되살린다.
        public void Dismiss(NetworkConnectionToClient conn)
        {
            if (!_sessionService.Sessions.TryGetValue(conn.connectionId, out var session)) return;
            if (session.companionIdentity == null) return;

            // 정상:      HP 0 → 사망 애니메이션 → MarkDead() → companionAlive = false
            // 도중 해제: HP 0 → 사망 애니메이션 중 → 해제(오브젝트 삭제)
            // → MarkDead() 안 불림 → companionAlive = true 그대로
            // → 재소환 때 풀피로 부활

            // 즉, 사망 애니메이션 도중에 해제하면 MarkDead() 전에 오브젝트가 지워지므로, Dismiss()가 사망 기록을 대신 한다.
            if (session.companionIdentity.TryGetComponent(out ICompanionServerState serverState))
            {
                session.companionHP = serverState.CurrentHP;
                Debug.Log($"[해제] 기록한 HP={session.companionHP}");
                // 쓰러지는 도중에 소환 해제하면 재소환시 풀피로 부활하게 된다.
                // 원래 MarkDead에서 기록하지만 애니메이션 중 삭제하면 MarkDead까지 도달 못함. 따라서 사망 처리를 여기서 함.
                if (serverState.CurrentHP <= 0f) 
                    session.companionAlive = false;
            }
            NetworkServer.Destroy(session.companionIdentity.gameObject);
            session.companionIdentity = null;
            session.companionPresent = false;
        }

        public void ToggleFollow(NetworkConnectionToClient conn)
        {
            if (!_sessionService.Sessions.TryGetValue(conn.connectionId, out var session)) return;
            if (session.companionIdentity == null) return;
            if (session.companionIdentity.TryGetComponent(out ICompanionServerState serverState))
                serverState.ToggleFollowPaused();
        }

        // 컴패니언 포션: 서버가 이 접속의 컴패니언을 찾아, 플레이어 가방의 포션을 쓴다
        public void UsePotion(NetworkConnectionToClient conn)
        {
            if (!_sessionService.Sessions.TryGetValue(conn.connectionId, out var session)) return;  // 세션이 없는 접속
            if (session.companionIdentity == null) return;                                          //소환 안 함
            if (!session.companionIdentity.TryGetComponent(out IHealable healable)) return;         // 그 컴패니언에서 회복 가능한 컴포넌트(IHealable)를 못찾음

            if (conn.identity.TryGetComponent(out NetworkInventoryActions inventoryActions))
                inventoryActions.TryUseHealItemOn(healable);
        }
    }
}