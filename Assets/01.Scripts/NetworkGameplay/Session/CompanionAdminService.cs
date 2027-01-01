using System;
using UnityEngine;
using UnityEngine.SceneManagement;
using Mirror;
using MySecondWorld.Combat.Companion;
using MySecondWorld.Network.Companion;
using MySecondWorld.Foundation;

namespace MySecondWorld.Network
{
    // 컴패니언 담당 (서버 전용): 영입·소환 · 소환 해제 · 포션·부활·팔로우
    // 소환 상태와 HP·생사는 ServerSessionService의 PlayerSession에 기록한다
    public class CompanionAdminService
    {
        #region 필드 · 생성자

        private readonly ServerSessionService _sessionService;
        private readonly ServerPlayerPersistenceService _persistence;
        private readonly NetworkPrefabCatalogSO _prefabCatalog;

        public CompanionAdminService(ServerSessionService sessionService, ServerPlayerPersistenceService persistence, NetworkPrefabCatalogSO prefabCatalog)
        {
            _sessionService = sessionService;
            _persistence = persistence;
            _prefabCatalog = prefabCatalog;
        }
        #endregion

        #region 소환

        // 초상화 버튼(CmdSummon)이 부르는 진입점: companionId로 프리팹을 찾아 소환한다
        public void Summon(NetworkConnectionToClient conn, string companionId)
        {
            if (IsPlayerDown(conn)) return;
            var prefab = GetPrefab(companionId);
            if (prefab == null)
            {
                Debug.LogWarning($"[CompanionAdmin] companionId '{companionId}'에 매칭되는 프리팹이 레지스트리에 없음");
                return;
            }

            SummonCompanion(conn, prefab, companionId);
        }

        // 소환한다. 처음 소환하는 컴패니언이면 영입 목록(recruitedCompanionIds)에 추가하고 바로 저장한다
        public void SummonCompanion(NetworkConnectionToClient conn, GameObject speciesPrefab, string companionId)
        {
            if (!_sessionService.Sessions.TryGetValue(conn.connectionId, out var session)) return;
            if (session.companionIdentity != null) return; // 현재는 1마리만 — 이미 있으면 무시

            // 이미 영입했던 컴패니언이면 마지막 생사를 유지한다 (재접속 부활 방지)
            bool alreadyRecruited = session.recruitedCompanionIds != null &&
                                    Array.IndexOf(session.recruitedCompanionIds, companionId) >= 0;
            SpawnCompanionFor(session, conn, speciesPrefab);
            if (!alreadyRecruited)
                session.companionAlive = true;

            session.companionPresent = true;

            if (session.companionIdentity == null) return; // 스폰 실패

            // 마지막 기록대로 HP를 되돌린다. 죽은 채였으면 HP 0 → RestoreHP가 모션 없이 바로 누운 자세로 만든다
            if (session.companionIdentity.TryGetComponent(out ICompanion serverState))
            {
                if (!session.companionAlive)
                    serverState.RestoreHP(0f);
                else if (alreadyRecruited && session.companionHP > 0f)
                    serverState.RestoreHP(session.companionHP);
            }

            // recruitedCompanionIds는 "이 플레이어가 지금까지 영입한 companion들의 ID 목록"
            var ids = session.recruitedCompanionIds ?? Array.Empty<string>();
            if (Array.IndexOf(ids, companionId) < 0) // < 0은 "못 찾았다 = 아직 이 companionId가 목록에 없다"는 뜻
            {
                // (없을 때만) 배열을 하나 더 큰 걸로 새로 만듦
                var newIds = new string[ids.Length + 1];
                // 옛날 배열(ids)에 있던 값들을 새 배열(newIds)의 0번 자리부터 그대로 복사
                // 예를 들어 ids가 ["Mowe"]였으면, newIds는 지금 ["Mowe", null](맨 뒤 한 칸은 아직 빈 자리) 상태
                ids.CopyTo(newIds, 0);
                // 새 값을 맨 끝자리에 넣기
                newIds[ids.Length] = companionId;
                //  세션에 반영
                session.recruitedCompanionIds = newIds;
                _persistence.SavePlayerImmediate(conn, $"컴패니언 소환 ({companionId})");
            }
        }

        private void SpawnCompanionFor(PlayerSession session, NetworkConnectionToClient conn, GameObject prefab)
        {
            // 플레이어 발밑(0,0,0) 대신, 플레이어 우측 1.5m 옆 지점에 최초 생성! (들썩거림 원천 차단)
            Vector3 playerPos = conn.identity.transform.position;
            Vector3 spawnPos = playerPos + (Vector3.right * 1.5f);
            var companion = CompanionFactory.Create(
                prefab, spawnPos, Quaternion.identity, conn.identity.transform);
            if (companion == null) return;

            // 최초 스폰 시 씬 위치 동일하게 맞춤
            if (conn.identity != null)
            {
                var targetScene = conn.identity.gameObject.scene;
                if (targetScene.IsValid() && targetScene.isLoaded)
                {
                    if (companion.transform.parent != null)
                        companion.transform.SetParent(null);
                    SceneManager.MoveGameObjectToScene(companion, targetScene);
                }
            }

            session.companionIdentity = companion.GetComponent<NetworkIdentity>();
            if (companion.TryGetComponent(out NetworkMatch companionMatch))
                companionMatch.matchId = conn.GetPlayerComponent<NetworkMatch>().matchId;

            // 실전투 사망/부활 등 생사가 바뀔 때마다 세션에 자동 기록 — 재접속 시 그대로 재현하기 위함
            if (companion.TryGetComponent(out ICompanion serverState))
                serverState.AliveChanged += alive => session.companionAlive = alive;
        }
        #endregion

        #region 조회

        // companionId에 해당하는 프리팹. 카탈로그가 없거나 등록되지 않았으면 null
        public GameObject GetPrefab(string companionId)
            => _prefabCatalog != null ? _prefabCatalog.GetCompanionPrefab(companionId) : null;

        // 컴패니언을 소환했나
        public bool TryGetCompanion(NetworkConnectionToClient conn, out GameObject companion)
        {
            companion = null;
            if (!_sessionService.Sessions.TryGetValue(conn.connectionId, out var session)) return false;
            if (session.companionIdentity == null) return false;

            companion = session.companionIdentity.gameObject;
            return true;
        }
        #endregion

        #region 조작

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

        // 따라오기 일시정지를 켜고 끈다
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

        // 부활: 가방의 부활 아이템을 내 컴패니언에게 쓴다
        public void Revive(NetworkConnectionToClient conn)
        {
            if (IsPlayerDown(conn)) return;
            if (!TryGetCompanion(conn, out var companion)) return;
            if (conn.identity.TryGetComponent(out NetworkInventoryActions inventoryActions))
                inventoryActions.TryUseReviveItemOn(companion); // 살아 있으면 소모 안 됨
        }

        // 디버그 전용 — 사망 애니메이션까지 거치는 진짜 죽음
        public void Kill(NetworkConnectionToClient conn)
        {
            if (!_sessionService.Sessions.TryGetValue(conn.connectionId, out var session)) return;
            if (session.companionIdentity == null) return;
            if (session.companionIdentity.TryGetComponent(out ICompanion serverState))
                serverState.DebugKill();
        }
        #endregion

        #region 내부 도우미

        // 사망한 플레이어는 컴패니언 소환·해제·포션·부활·팔로우를 조작할 수 없다
        private static bool IsPlayerDown(NetworkConnectionToClient conn)
            => conn?.identity == null
               || (conn.identity.TryGetComponent(out IRevivable player) && player.IsDown);
        #endregion
    }
}
