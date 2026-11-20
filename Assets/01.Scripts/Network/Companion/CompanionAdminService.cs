using UnityEngine;
using Mirror;
using MySecondWorld.Combat.Companion;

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

        // 테스트용 — Recruit() 실제 인게임 진입점(퀘스트/이벤트)이 생기면 이 메서드는 삭제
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

        // F10 디버그 키 전용 — 사망 애니메이션까지 거치는 진짜 죽음
        public void Kill(NetworkConnectionToClient conn)
        {
            if (!_sessionService.Sessions.TryGetValue(conn.connectionId, out var session)) return;
            if (session.companionIdentity == null) return;
            if (session.companionIdentity.TryGetComponent(out ICompanionServerState serverState))
                serverState.DebugKill();
        }

        // F11 디버그 키 — 부활(생사만 되돌림)
        public void Revive(NetworkConnectionToClient conn)
        {
            if (!_sessionService.Sessions.TryGetValue(conn.connectionId, out var session)) return;
            if (session.companionIdentity == null) return;
            if (session.companionIdentity.TryGetComponent(out ICompanionServerState serverState))
                serverState.Revive(conn.identity.transform.position);
        }

        // 초상화 클릭 소환해제 — 남은 HP를 세션에 적고 오브젝트를 지운다(2026-11-21 숨기기→Destroy 전환).
        // 재소환은 클라가 RequestRecruit로 요청하고 RecruitCompanion이 생사·HP를 되살린다.
        public void Dismiss(NetworkConnectionToClient conn)
        {
            if (!_sessionService.Sessions.TryGetValue(conn.connectionId, out var session)) return;
            if (session.companionIdentity == null) return;
            if (session.companionIdentity.TryGetComponent(out ICompanionServerState serverState))
                session.companionHP = serverState.CurrentHP;
            NetworkServer.Destroy(session.companionIdentity.gameObject);
            session.companionIdentity = null;
            session.companionPresent = false;
        }

        // (2026-11-21부터 클라가 부르지 않음 — 해제 시 Destroy하므로 숨겨진 컴패니언이 없다. 동작 확인 후 정리 예정)
        // 숨겨둔 컴패니언을 내 위치로 다시 보여주던 옛 재소환 경로.
        public void Summon(NetworkConnectionToClient conn)
        {
            if (!_sessionService.Sessions.TryGetValue(conn.connectionId, out var session)) return;
            if (session.companionIdentity == null) return;
            if (session.companionIdentity.TryGetComponent(out ICompanionServerState serverState))
                serverState.Summon(conn.identity.transform.position);
            session.companionPresent = true;
        }

        public void ToggleFollow(NetworkConnectionToClient conn)
        {
            if (!_sessionService.Sessions.TryGetValue(conn.connectionId, out var session)) return;
            if (session.companionIdentity == null) return;
            if (session.companionIdentity.TryGetComponent(out ICompanionServerState serverState))
                serverState.ToggleFollowPaused();
        }
    }
}