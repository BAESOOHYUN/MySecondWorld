using System;
using System.Collections.Generic;
using UnityEngine;
using Mirror;
using MySecondWorld.Save;

namespace MySecondWorld.Network
{
    public static class NpcMemoryClient
    {
        #region 필드·타입

        private const float ResendInterval = 3f;  // Ack가 이 시간 안에 안 오면 재전송
        private const int MaxAttempts = 5;        // 실제로 보낸 횟수 기준
        private const int MaxPending = 50;        // 오래 끊겨 있어도 큐가 무한히 커지지 않게

        // 대기중인 대화 한 쌍 (로그처럼 모두 보내야 함)
        private class Pending
        {
            public NpcMemoryAppendMessage msg;
            public float lastSent = -999f;
            public int attempts;
        }

        // 대기 중인 요약 (상태라서 NPC당 최신 한 건만 의미가 있다)
        private class PendingSummary
        {
            public NpcMemorySave memory;
            public int seq;
            public float lastSent = -999f;
            public int attempts;
        }

        // 대기 중인 감정 평가 (대화마다 하나씩, 모두 보내야 함)
        private class PendingDelta
        {
            public NpcMemoryRelationDeltaMessage msg;
            public float lastSent = -999f;
            public int attempts;
        }

        private static readonly List<Pending> _pending = new();
        private static readonly Dictionary<string, PendingSummary> _pendingSummary = new();
        private static readonly List<PendingDelta> _pendingDelta = new();
        private static readonly Dictionary<string, string> _npcNames = new();   // npcKey → 표시 이름 (알림용)
        private static int _summarySeq;   // 요약을 보낼 때마다 1씩 올리는 번호표 (SendSummary 참고)

        // 서버가 보낸 것을 NPCBrain에 알리는 이벤트
        public static event Action<NpcMemorySave> OnLoaded;                              // NPC 기억 전체(요약 + 대화 기록)
        public static event Action<NpcMemoryServerStateMessage> OnServerStateUpdated;   // 서버만 바꾸는 값(호감도·퀘스트)

        // Domain Reload를 꺼도 이전 상태·구독이 남지 않게 초기화
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Reset()
        {
            _pending.Clear();
            _pendingSummary.Clear();
            _pendingDelta.Clear();
            _npcNames.Clear();
            _summarySeq = 0;
            OnLoaded = null;
            OnServerStateUpdated = null;
        }

        private static bool CanSend =>
            NetworkClient.isConnected && NetworkClient.connection != null && NetworkClient.connection.isAuthenticated;

        #endregion

        #region 기억 불러오기 · 서버 갱신 받기

        // [송신: 클라 → 서버] 이 NPC의 기억 요청 (NPC 메뉴를 열 때)
        // 답은 서버가 NpcMemoryResponseMessage로 보내오고, OnResponse가 받는다
        public static void Request(string npcKey)
        {
            if (string.IsNullOrEmpty(npcKey) || !CanSend) return;
            NetworkClient.Send(new NpcMemoryRequestMessage { npcKey = npcKey });
        }

        // [수신: 서버 → 클라] GameNetworkManager.OnStartClient가 등록한 핸들러
        // 서버가 보낸 NPC 기억(요약 + 대화 기록)을 받는다 → NPCBrain에 알림
        public static void OnResponse(NpcMemoryResponseMessage msg) => OnLoaded?.Invoke(msg.memory);

        // [수신: 서버 → 클라] GameNetworkManager.OnStartClient가 등록한 핸들러
        // 서버가 호감도·퀘스트 값을 바꿨다 → NPCBrain에 알림
        public static void OnServerState(NpcMemoryServerStateMessage msg) => OnServerStateUpdated?.Invoke(msg);

        // 서버 메시지에는 npcKey만 있으므로, 알림에 쓸 이름을 NPCBrain이 미리 등록해 둔다
        public static void RegisterNpcName(string npcKey, string displayName)
        {
            if (!string.IsNullOrEmpty(npcKey)) _npcNames[npcKey] = displayName;
        }

        public static bool TryGetNpcName(string npcKey, out string displayName) =>
            _npcNames.TryGetValue(npcKey ?? "", out displayName);

        // 이 NPC에 대해 서버가 아직 못 받은 로컬 변경이 있는가 (있으면 서버 응답으로 덮어쓰면 안 된다)
        public static bool HasPending(string npcKey) =>
            _pendingSummary.ContainsKey(npcKey) || _pending.Exists(p => p.msg.npcKey == npcKey);

        #endregion

        #region 대화 한 쌍 올리기

        // 클라 기기                              서버(EC2)
        // NpcMemoryClient.Append
        //   └ NetworkClient.Send(Append) ───▶  OnNpcMemoryAppend 실행
        //      (큐에 보관)                       ├ 검증·캐시에 추가
        //                                        └ conn.Send(Ack) ───┐
        // NpcMemoryClient.OnAck  ◀────────────────────────────────┘
        //   └ 큐에서 제거

        // [송신: 클라 → 서버] 새 대화 한 쌍 올리기 — 미확인 큐에 넣고 보낸다
        // 돌려주는 pairId는 감정 평가(SendRelationDelta)가 "어느 대화인지" 가리킬 때 쓴다. 올리지 않았으면 null
        // 서버가 받으면 NpcMemoryAckMessage로 확인을 보내오고, OnAck가 받아 큐에서 지운다
        public static string Append(string npcKey, string user, string npc)
        {
            if (string.IsNullOrEmpty(npcKey)) return null;
            if (string.IsNullOrWhiteSpace(user) && string.IsNullOrWhiteSpace(npc)) return null;

            if (_pending.Count >= MaxPending) _pending.RemoveAt(0);

            var p = new Pending
            {
                msg = new NpcMemoryAppendMessage
                {
                    npcKey = npcKey,
                    pair = new NpcDialoguePairSave
                    {
                        pairId = Guid.NewGuid().ToString("N"),
                        timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                        userText = user,
                        npcText = npc
                    }
                }
            };
            _pending.Add(p);
            TrySend(p);
            return p.msg.pair.pairId;
        }

        // [송신: 클라 → 서버] 한 쌍을 실제로 보낸다 (연결·인증이 안 돼 있으면 큐에만 남김)
        private static void TrySend(Pending p)
        {
            if (!CanSend) return;   // 끊겨 있으면 큐에 남겨 두고, 복구되면 Tick이 다시 보낸다
            NetworkClient.Send(p.msg);
            p.lastSent = Time.unscaledTime;
            p.attempts++;
        }

        // [수신: 서버 → 클라] GameNetworkManager.OnStartClient가 등록한 핸들러
        // 서버가 보낸 "대화 한 쌍 받았음" 확인 → 미확인 큐에서 제거
        public static void OnAck(NpcMemoryAckMessage msg) => _pending.RemoveAll(p => p.msg.pair.pairId == msg.pairId);

        #endregion

        #region 요약 올리기

        // 요약은 대화 쌍과 달리 NPC당 최신 한 건만 남긴다. 그래서 번호(seq)로 Ack와 짝을 맞춘다
        //
        // 요약 #3 전송 ───▶ (느려서 아직 Ack 안 옴)
        // 요약 #4 전송 ───▶ 큐의 NPC 항목을 #4로 교체
        // Ack(#3) 도착
        //   └ 번호가 달라서 무시 (OnSummaryAck의 p.seq == msg.seq 검사)
        // Ack(#4) 도착
        //   └ 번호가 맞으니 큐에서 제거

        // [송신: 클라 → 서버] 요약 올리기 — 같은 NPC의 이전 대기분은 최신 값으로 덮어쓴다
        // 서버가 받으면 NpcMemorySummaryAckMessage(seq)를 보내오고, OnSummaryAck가 받아 지운다
        public static void SendSummary(NpcMemorySave memory)
        {
            if (string.IsNullOrEmpty(memory.npcKey)) return;
            memory.dialogue = null;  // 대화 기록은 Append로만 간다
            var p = new PendingSummary { memory = memory, seq = ++_summarySeq };
            _pendingSummary[memory.npcKey] = p;
            TrySendSummary(p);
        }

        // [송신: 클라 → 서버] 요약을 실제로 보낸다
        private static void TrySendSummary(PendingSummary p)
        {
            if (!CanSend) return;
            NetworkClient.Send(new NpcMemorySummaryMessage { memory = p.memory, seq = p.seq });
            p.lastSent = Time.unscaledTime;
            p.attempts++;
        }

        // [수신: 서버 → 클라] GameNetworkManager.OnStartClient가 등록한 핸들러
        // 서버가 보낸 "요약 받았음" 확인 → seq가 현재 대기분과 같을 때만 제거(그 사이 더 새 요약을 보냈다면 남겨 둔다)
        public static void OnSummaryAck(NpcMemorySummaryAckMessage msg)
        {
            if (_pendingSummary.TryGetValue(msg.npcKey, out var p) && p.seq == msg.seq)
                _pendingSummary.Remove(msg.npcKey);
        }

        #endregion

        #region 감정 평가 올리기

        // [송신: 클라 → 서버] 대화 한 쌍의 호감도 변화량 올리기 — 미확인 큐에 넣고 보낸다
        // 서버에 그 대화가 아직 없으면 Ack가 오지 않고, Tick이 다시 보낸다
        public static void SendRelationDelta(string npcKey, string pairId, int delta)
        {
            if (string.IsNullOrEmpty(npcKey) || string.IsNullOrEmpty(pairId)) return;
            if (_pendingDelta.Count >= MaxPending) _pendingDelta.RemoveAt(0);

            var p = new PendingDelta
            {
                msg = new NpcMemoryRelationDeltaMessage { npcKey = npcKey, pairId = pairId, delta = (sbyte)delta }
            };
            _pendingDelta.Add(p);
            TrySendDelta(p);
        }

        // [송신: 클라 → 서버] 감정 평가를 실제로 보낸다
        private static void TrySendDelta(PendingDelta p)
        {
            if (!CanSend) return;
            NetworkClient.Send(p.msg);
            p.lastSent = Time.unscaledTime;
            p.attempts++;
        }

        // [수신: 서버 → 클라] 처리 확인 → 큐에서 제거
        public static void OnRelationDeltaAck(NpcMemoryRelationDeltaAckMessage msg) =>
            _pendingDelta.RemoveAll(p => p.msg.pairId == msg.pairId);

        #endregion

        #region 재전송

        // [송신: 클라 → 서버] 1초마다 호출 — 서버 Ack를 못 받은 것을 재전송
        // 대화 쌍·요약·감정 평가 모두 종류별로 한 번에 하나만 보낸다(break): 한꺼번에 보내면 서버의 0.1초 연타 제한에 걸려 하나만 받아지고 나머지는 시도 횟수만 소모한다
        public static void Tick()
        {
            if (!CanSend) return;

            foreach (var p in new List<Pending>(_pending))   // 순서대로 보내되 순회 중 제거 안전
            {
                if (Time.unscaledTime - p.lastSent < ResendInterval) continue;
                if (p.attempts >= MaxAttempts)
                {
                    Debug.LogWarning($"[NpcMemory] 전송 포기: {p.msg.pair.pairId}");
                    _pending.Remove(p);
                    continue;
                }
                TrySend(p);
                break;
            }

            foreach (var p in new List<PendingSummary>(_pendingSummary.Values))
            {
                if (Time.unscaledTime - p.lastSent < ResendInterval) continue;
                if (p.attempts >= MaxAttempts)
                {
                    Debug.LogWarning($"[NpcMemory] 요약 전송 포기: {p.memory.npcKey}");
                    _pendingSummary.Remove(p.memory.npcKey);
                    continue;
                }
                TrySendSummary(p);
                break;
            }

            foreach (var p in new List<PendingDelta>(_pendingDelta))
            {
                if (Time.unscaledTime - p.lastSent < ResendInterval) continue;
                if (p.attempts >= MaxAttempts)
                {
                    Debug.LogWarning($"[NpcMemory] 감정 평가 전송 포기: {p.msg.pairId}");
                    _pendingDelta.Remove(p);
                    continue;
                }
                TrySendDelta(p);
                break;
            }
        }

        #endregion
    }
}
