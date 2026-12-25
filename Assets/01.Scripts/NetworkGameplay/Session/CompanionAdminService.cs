using UnityEngine;
using Mirror;
using MySecondWorld.Combat.Companion;
using MySecondWorld.Foundation;

namespace MySecondWorld.Network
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

        // 사망한 플레이어는 컴패니언 소환·해제·포션·부활·팔로우를 조작할 수 없다
        private static bool IsPlayerDown(NetworkConnectionToClient conn)
            => conn?.identity == null
               || (conn.identity.TryGetComponent(out IRevivable player) && player.IsDown);

        // TODO : 테스트용 — Recruit() 실제 인게임 진입점(퀘스트/이벤트)이 생기면 이 메서드는 삭제
        public void Recruit(NetworkConnectionToClient conn, string companionId)
        {
            if (IsPlayerDown(conn)) return;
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
            if (session.companionIdentity.TryGetComponent(out ICompanion serverState))
                serverState.DebugKill();
        }

        // 부활: 가방의 부활 아이템을 내 컴패니언에게 쓴다
        public void Revive(NetworkConnectionToClient conn)
        {
            if (IsPlayerDown(conn)) return;
            if (!TryGetCompanion(conn, out var companion)) return;
            if (conn.identity.TryGetComponent(out NetworkInventoryActions inventoryActions))
                inventoryActions.TryUseReviveItemOn(companion); // 살아 있으면 소모 안 됨
        }
        
        // 컴패니언을 소환했나
        public bool TryGetCompanion(NetworkConnectionToClient conn, out GameObject companion)
        {
            companion = null;
            if (!_sessionService.Sessions.TryGetValue(conn.connectionId, out var session)) return false;
            if (session.companionIdentity == null) return false;

            companion = session.companionIdentity.gameObject;
            return true;
        }

        // 초상화 클릭 소환해제: 남은 HP와 사망 여부를 세션에 적고 오브젝트를 지운다.
        // 다시 부르면 RecruitCompanion이 새로 만들고, 적어 둔 HP·생사를 되살린다.
        public void Dismiss(NetworkConnectionToClient conn)
        {
            if (IsPlayerDown(conn)) return;
            if (!_sessionService.Sessions.TryGetValue(conn.connectionId, out var session)) return;
            if (session.companionIdentity == null) return;

            // 사망 기록(companionAlive = false)은 HP 0 순간 AliveChanged로 적힌다. 아래 검사는 누락 대비 안전장치.
            if (session.companionIdentity.TryGetComponent(out ICompanion serverState))
            {
                session.companionHP = serverState.CurrentHP;
                if (serverState.CurrentHP <= 0f) 
                    session.companionAlive = false;
            }
            NetworkServer.Destroy(session.companionIdentity.gameObject);
            session.companionIdentity = null;
            session.companionPresent = false;
        }

        public void ToggleFollow(NetworkConnectionToClient conn)
        {
            if (IsPlayerDown(conn)) return;
            if (!_sessionService.Sessions.TryGetValue(conn.connectionId, out var session)) return;
            if (session.companionIdentity == null) return;
            if (session.companionIdentity.TryGetComponent(out ICompanion serverState))
                serverState.ToggleFollowPaused();
        }

        // 컴패니언 포션: 서버가 이 접속의 컴패니언을 찾아, 플레이어 가방의 포션을 쓴다
        public void UsePotion(NetworkConnectionToClient conn)
        {
            if (IsPlayerDown(conn)) return;
            if (!_sessionService.Sessions.TryGetValue(conn.connectionId, out var session)) return;  // 세션이 없는 접속
            if (session.companionIdentity == null) return;                                          //소환 안 함
           
            if (conn.identity.TryGetComponent(out NetworkInventoryActions inventoryActions))
                inventoryActions.TryUseHealItemOn(session.companionIdentity.gameObject);
        }
    }
}