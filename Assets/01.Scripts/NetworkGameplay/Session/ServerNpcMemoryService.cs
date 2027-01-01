using System;
using System.Collections.Generic;
using UnityEngine;
using Mirror;
using MySecondWorld.Save;

namespace MySecondWorld.Network
{
    // NPC 기억 담당 (서버 전용)
    //  - 기억 캐시 : connectionId → npcKey → 그 NPC의 기억(요약 필드 + 대화 기록)
    //  - 업로드 검증 : 대화 기록은 Append로만, 서술 요약 필드는 Summary로만 바뀐다
    //  - 서버 권위 : 호감도·퀘스트 필드는 서버만 바꾸고, 바뀌면 클라에 알린다
    public class ServerNpcMemoryService
    {
        #region 필드
        // ── 기억 상한 ──
        private const int MaxNpcPairs = 10;             // NPC 한 명당 저장하는 대화쌍 수
        private const int MaxNpcKeys = 64;              // 플레이어 한 명이 가질 수 있는 NPC 수 (조작된 클라가 키를 무한히 만드는 것 방지)
        private const int MaxNpcFacts = 50;             // NPC가 기억하는 유저에 대한 사실 수
        private const int MaxNpcTextLength = 500;       // 대사·요약 문자열 하나의 최대 길이 (넘으면 잘라냄)
        private const int MaxPairIdLength = 32;         // Guid "N" 형식 길이. 클라의 ID 형식을 바꾸면 여기도 바꿀 것
        private const float MinAppendInterval = 0.1f;   // 플레이어당 업로드 최소 간격(초, 연타 방지)

        // ── 호감도 규칙 ──
        private const int MaxDialogueDelta = 2;         // 대화 한 번에 오르내릴 수 있는 최대 호감도
        private const int MaxEvaluatedPairIds = 128;    // 접속당 "점수를 이미 준 대화" 목록의 최대 길이 (넘으면 오래된 것부터 버림)
        private const float ShopRelationCooldown = 60f; // 같은 NPC에게 구매로 호감도가 다시 오르기까지의 시간(초)

        // ── 의존성 ──
        private readonly SaveManager _saveManager;
        // 세션 장부. ServerSessionService와 같은 객체를 공유한다 (추가·삭제는 ServerSessionService가 담당)
        private Dictionary<int, PlayerSession> Sessions { get; }

        // ── 접속별 상태 (키: connectionId, 퇴장 시 ClearConnection에서 지운다) ──
        private readonly Dictionary<int, Dictionary<string, NpcMemorySave>> _npcMemories = new();          // npcKey → 기억 캐시
        private readonly Dictionary<int, float> _lastNpcAppendTime = new();                               // 마지막 Append 수신 시각
        private readonly Dictionary<int, float> _lastNpcSummaryTime = new();                              // 마지막 Summary 수신 시각 (Append와 같은 프레임에 오므로 따로 센다)
        private readonly Dictionary<int, Queue<string>> _evaluatedPairIds = new();                        // 점수를 이미 준 pairId (재전송 중복 가산 방지)
        private readonly Dictionary<int, Dictionary<string, float>> _lastShopRelationTime = new();        // npcKey → 마지막 구매 호감도 지급 시각
        #endregion

        #region 생성자
        public ServerNpcMemoryService(SaveManager saveManager, Dictionary<int, PlayerSession> sessions)
        {
            _saveManager = saveManager ?? new SaveManager();
            Sessions = sessions;
        }
        #endregion

        #region 클라 메시지 핸들러
        // 이 NPC의 기억(요약 필드 + 대화 기록)을 요청한 클라에게 돌려준다.
        // 기록이 없는 NPC면 빈 기억을 돌려주기만 하고 캐시에는 넣지 않는다
        public void OnNpcMemoryRequest(NetworkConnectionToClient conn, NpcMemoryRequestMessage msg)
        {
            if (!Sessions.TryGetValue(conn.connectionId, out var session) || string.IsNullOrEmpty(session.playerId)) return;
            if (string.IsNullOrEmpty(msg.npcKey) || msg.npcKey.Length > 100) return;

            if (!GetNpcMemories(conn, session).TryGetValue(msg.npcKey, out var memory))
            {
                memory = new NpcMemorySave
                {
                    npcKey = msg.npcKey,
                    dialogue = Array.Empty<NpcDialoguePairSave>()
                };
            }
            conn.Send(new NpcMemoryResponseMessage { memory = memory });
        }

        // 새 대화 한 쌍을 뒤에 붙인다. 이미 있는 pairId면 붙이지 않고 Ack만 보낸다
        // 처리 순서: 검증 → 연타 제한 → 캐시 찾기/만들기 → 중복 검사 후 추가 → Ack
        public void OnNpcMemoryAppend(NetworkConnectionToClient conn, NpcMemoryAppendMessage msg)
        {
            if (!Sessions.TryGetValue(conn.connectionId, out var session) || string.IsNullOrEmpty(session.playerId)) return;
            if (string.IsNullOrEmpty(msg.npcKey) || msg.npcKey.Length > 100) return;
            if (string.IsNullOrEmpty(msg.pair.pairId) || msg.pair.pairId.Length > MaxPairIdLength) return;

            // 연타 제한에 걸리면 Ack를 안 보내므로 클라가 나중에 재전송한다
            float now = Time.unscaledTime;
            if (_lastNpcAppendTime.TryGetValue(conn.connectionId, out var last) && now - last < MinAppendInterval) return;
            _lastNpcAppendTime[conn.connectionId] = now;

            var memories = GetNpcMemories(conn, session);
            if (!TryGetOrCreateMemory(memories, msg.npcKey, out var memory)) return;

            // 배열은 Add/RemoveAt이 안 되므로 List로 복사해 고친 뒤 다시 배열로 바꾼다
            var list = new List<NpcDialoguePairSave>(memory.dialogue ?? Array.Empty<NpcDialoguePairSave>());

            if (!list.Exists(p => p.pairId == msg.pair.pairId))
            {
                list.Add(new NpcDialoguePairSave
                {
                    pairId = msg.pair.pairId,
                    timestamp = msg.pair.timestamp,
                    userText = ClampNpcText(msg.pair.userText),
                    npcText = ClampNpcText(msg.pair.npcText)
                });

                while (list.Count > MaxNpcPairs) list.RemoveAt(0); // 오래된 것부터 삭제
                memory.dialogue = list.ToArray();
                memories[msg.npcKey] = memory; // struct는 복사본이므로 캐시에 되써야 반영된다
            }

            conn.Send(new NpcMemoryAckMessage { pairId = msg.pair.pairId });
        }

        // 서술 요약 필드만 덮어쓴다. 대화 기록(dialogue)과 호감도·퀘스트 필드는 건드리지 않는다
        // 클라 값은 믿지 않고 숫자는 범위로, 문자열은 길이로, 목록은 개수로 자른다
        // 처리 순서: 검증 → 연타 제한 → 캐시 찾기/만들기 → 필드 덮어쓰기 → Ack(seq)
        public void OnNpcMemorySummary(NetworkConnectionToClient conn, NpcMemorySummaryMessage msg)
        {
            if (!Sessions.TryGetValue(conn.connectionId, out var session) || string.IsNullOrEmpty(session.playerId)) return;
            var m = msg.memory;
            if (string.IsNullOrEmpty(m.npcKey) || m.npcKey.Length > 100) return;

            float now = Time.unscaledTime;
            if (_lastNpcSummaryTime.TryGetValue(conn.connectionId, out var last) && now - last < MinAppendInterval) return;
            _lastNpcSummaryTime[conn.connectionId] = now;

            var memories = GetNpcMemories(conn, session);
            if (!TryGetOrCreateMemory(memories, m.npcKey, out var cur)) return;

            cur.firstMetDate = ClampNpcText(m.firstMetDate);
            cur.firstMetLocation = ClampNpcText(m.firstMetLocation);
            cur.conversationCount = Mathf.Max(0, m.conversationCount);
            var facts = new List<string>();
            if (m.knownFacts != null)
            {
                foreach (var f in m.knownFacts)
                {
                    if (facts.Count >= MaxNpcFacts) break;
                    if (!string.IsNullOrEmpty(f)) facts.Add(ClampNpcText(f));
                }
            }
            cur.knownFacts = facts.ToArray();
            memories[m.npcKey] = cur;

            conn.Send(new NpcMemorySummaryAckMessage { npcKey = m.npcKey, seq = msg.seq });
        }

        // 대화 감정 평가를 호감도에 반영한다. 같은 대화(pairId)는 한 번만 반영
        public void OnNpcMemoryRelationDelta(NetworkConnectionToClient conn, NpcMemoryRelationDeltaMessage msg)
        {
            if (!Sessions.TryGetValue(conn.connectionId, out var session) || string.IsNullOrEmpty(session.playerId)) return;
            if (string.IsNullOrEmpty(msg.npcKey) || msg.npcKey.Length > 100) return;
            if (string.IsNullOrEmpty(msg.pairId) || msg.pairId.Length > MaxPairIdLength) return;

            // 대화 기록(Append)이 아직 안 왔으면 Ack 없이 return → 클라가 나중에 다시 보낸다
            var memories = GetNpcMemories(conn, session);
            if (!memories.TryGetValue(msg.npcKey, out var memory) || memory.dialogue == null) return;
            if (!Array.Exists(memory.dialogue, p => p.pairId == msg.pairId)) return;

            if (!_evaluatedPairIds.TryGetValue(conn.connectionId, out var evaluated))
                _evaluatedPairIds[conn.connectionId] = evaluated = new Queue<string>();

            // 이미 반영한 pairId면 점수는 그대로 두고 Ack만 보낸다
            if (!evaluated.Contains(msg.pairId))
            {
                evaluated.Enqueue(msg.pairId);
                if (evaluated.Count > MaxEvaluatedPairIds) evaluated.Dequeue();

                int delta = Mathf.Clamp(msg.delta, -MaxDialogueDelta, MaxDialogueDelta);
                if (delta != 0) AddRelation(conn, session, msg.npcKey, delta);
            }

            conn.Send(new NpcMemoryRelationDeltaAckMessage { pairId = msg.pairId });
        }
        #endregion

        #region 다른 서버 코드가 부르는 것
        // 상점 구매 성공 시 부르는 진입점 (GameNetworkManager가 없는 씬에서는 아무것도 안 함)
        public static void TryNotifyShopPurchase(NetworkConnectionToClient conn, string npcKey)
        {
            if (NetworkManager.singleton is GameNetworkManager gm)
                gm.NpcMemoryService?.AddShopPurchaseRelation(conn, npcKey);
        }

        // 퀘스트 시스템용 자리 (아직 호출처 없음). 호감도는 바꾸지 않으므로 변화량 0으로 알린다
        public void SetQuestState(NetworkConnectionToClient conn, string npcKey, int stage, bool given)
        {
            if (conn == null || !Sessions.TryGetValue(conn.connectionId, out var session) || string.IsNullOrEmpty(session.playerId)) return;
            if (string.IsNullOrEmpty(npcKey) || npcKey.Length > 100) return;

            var memories = GetNpcMemories(conn, session);
            if (!TryGetOrCreateMemory(memories, npcKey, out var cur)) return;

            cur.questStage = Mathf.Max(0, stage);
            cur.questGiven = given;
            memories[npcKey] = cur;
            PushServerState(conn, cur, 0f);
        }

        // 저장용: 캐시를 세이브 배열로. 이 접속에서 NPC 기억을 한 번도 안 건드렸으면 null(→ 이전 세이브 유지)
        public NpcMemorySave[] BuildSave(int connectionId)
        {
            if (!_npcMemories.TryGetValue(connectionId, out var memories)) return null;
            return new List<NpcMemorySave>(memories.Values).ToArray();
        }

        // 퇴장 시 이 접속의 상태를 모두 지운다
        public void ClearConnection(int connectionId)
        {
            _npcMemories.Remove(connectionId);
            _lastNpcAppendTime.Remove(connectionId);
            _lastNpcSummaryTime.Remove(connectionId);
            _evaluatedPairIds.Remove(connectionId);
            _lastShopRelationTime.Remove(connectionId);
        }
        #endregion

        #region 호감도
        // 구매 성공 시 +1. NPC당 쿨다운을 둬서 나눠 사기로 올리는 것을 막는다
        private void AddShopPurchaseRelation(NetworkConnectionToClient conn, string npcKey)
        {
            if (conn == null || !Sessions.TryGetValue(conn.connectionId, out var session) || string.IsNullOrEmpty(session.playerId)) return;
            if (string.IsNullOrEmpty(npcKey) || npcKey.Length > 100) return;

            if (!_lastShopRelationTime.TryGetValue(conn.connectionId, out var times))
                _lastShopRelationTime[conn.connectionId] = times = new Dictionary<string, float>();

            float now = Time.unscaledTime;
            if (times.TryGetValue(npcKey, out var last) && now - last < ShopRelationCooldown) return;
            times[npcKey] = now;

            AddRelation(conn, session, npcKey, 1f);
        }

        // 호감도를 바꾸는 유일한 길. -100~100으로 자르고, 실제 변한 양을 클라에 알린다
        private void AddRelation(NetworkConnectionToClient conn, PlayerSession session, string npcKey, float delta)
        {
            var memories = GetNpcMemories(conn, session);
            if (!TryGetOrCreateMemory(memories, npcKey, out var cur)) return;

            float before = cur.relationScore;
            cur.relationScore = Mathf.Clamp(before + delta, -100f, 100f);
            memories[npcKey] = cur;
            PushServerState(conn, cur, cur.relationScore - before);
        }
        #endregion

        #region 내부 도우미
        // 이 접속의 기억 캐시. 처음 부르면 서버 세이브에서 한 번 읽어 채우고 이후엔 캐시만 쓴다
        private Dictionary<string, NpcMemorySave> GetNpcMemories(NetworkConnectionToClient conn, PlayerSession session)
        {
            if (_npcMemories.TryGetValue(conn.connectionId, out var memories))
                return memories;

            memories = new Dictionary<string, NpcMemorySave>();
            var saved = _saveManager.Load(session.playerId)?.npcMemories;
            if (saved != null)
            {
                foreach (var m in saved)
                {
                    if (string.IsNullOrEmpty(m.npcKey)) continue;
                    var copy = m;
                    copy.dialogue ??= Array.Empty<NpcDialoguePairSave>(); // 옛 세이브 대비
                    memories[m.npcKey] = copy;
                }
            }
            _npcMemories[conn.connectionId] = memories;
            return memories;
        }

        // 기록이 없으면 빈 기억을 만든다(캐시에는 호출한 쪽이 넣는다). NPC 수 상한을 넘으면 false
        private static bool TryGetOrCreateMemory(Dictionary<string, NpcMemorySave> memories, string npcKey, out NpcMemorySave memory)
        {
            if (memories.TryGetValue(npcKey, out memory)) return true;
            if (memories.Count >= MaxNpcKeys) return false;
            memory = new NpcMemorySave { npcKey = npcKey, dialogue = Array.Empty<NpcDialoguePairSave>() };
            return true;
        }

        private static void PushServerState(NetworkConnectionToClient conn, NpcMemorySave memory, float relationDelta)
        {
            conn.Send(new NpcMemoryServerStateMessage
            {
                npcKey = memory.npcKey,
                relationScore = memory.relationScore,
                relationDelta = relationDelta,
                questStage = memory.questStage,
                questGiven = memory.questGiven
            });
        }

        // null이면 빈 문자열, 최대 길이를 넘으면 잘라서 돌려준다
        private static string ClampNpcText(string s) =>
            string.IsNullOrEmpty(s) ? "" : (s.Length > MaxNpcTextLength ? s.Substring(0, MaxNpcTextLength) : s);
        #endregion
    }
}
