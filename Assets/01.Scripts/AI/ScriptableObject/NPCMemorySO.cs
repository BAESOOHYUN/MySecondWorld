using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace MySecondWorld.AI
{
    /// <summary>
    /// LLM 컨텍스트 밖의 영구 상태 저장소.
    /// 원본은 서버 세이브이고, 이 SO는 클라이언트의 사본이다.
    /// LLM이 잊어버리거나 애초에 알 수 없는 상태(호감도, 사실, 대화 기록 등)를 담는다.
    /// </summary>
    [CreateAssetMenu(fileName = "NPCMemorySO", menuName = "NPC/Memory")]
    public class NPCMemorySO : ScriptableObject
    {
        [Header("Relationship")]
        [Tooltip("플레이어와의 호감도/적대도 수치. 양수=호감, 음수=적대")]
        [SerializeField] private float relationScore = 0f;

        [Tooltip("파벌 관계 수치. 추후 Mirror SyncVar 연동 예정")]
        [SerializeField] private float factionRelation = 0f;

        [Header("Quest")]
        [Tooltip("퀘스트 진행 단계 (0 = 시작 전)")]
        [SerializeField] private int questStage = 0;

        [Tooltip("퀘스트 전달 여부")]
        [SerializeField] private bool questGiven = false;

        [Header("Meeting History")]
        [Tooltip("처음 만난 날짜 (인게임 또는 실제 날짜 문자열)")]
        [SerializeField] private string firstMetDate = "";

        [Tooltip("처음 만난 장소")]
        [SerializeField] private string firstMetLocation = "";

        [Tooltip("누적 대화 횟수")]
        [SerializeField] private int conversationCount = 0;

        [Header("Known Facts")]
        [Tooltip("컨텍스트 오버플로우로 잘린 중요 사실 목록. NPCBrain이 세션 시작 시 systemPrompt에 주입한다.")]
        [SerializeField] private List<string> knownFacts = new();

        [Header("Conversation History")]
        [Tooltip("최근 대화 기록")]
        [SerializeField] private List<DialogueHistoryEntry> dialogueHistory = new();

        // 예전 로컬 저장 파일 정리 — 서버로 옮겼으므로 한 번 배포된 뒤에는 이 메서드를 지워도 된다
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void DeleteLegacyFiles()
        {
            try
            {
                foreach (var f in Directory.GetFiles(Application.persistentDataPath, "npc_memory_*.json"))
                    File.Delete(f);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[NPCMemorySO] 예전 NPC 기억 파일 정리 실패: {e.Message}");
            }
        }

        // 대화 기록 상한과 "대화 맥락 끊기" 상태 (저장하지 않음)
        private const int MaxHistoryPairs = 10;
        [NonSerialized] private int _sessionHistoryStartIndex;
        [NonSerialized] private bool _hasSessionCutoff;
        [NonSerialized] private string _cutoffAnchorUser;
        [NonSerialized] private string _cutoffAnchorNpc;


        // 이벤트
        public event Action OnMemoryChanged;
        public event Action OnSessionDialogueCleared;

        // 읽기 전용 프로퍼티
        public float RelationScore => relationScore;
        public float FactionRelation => factionRelation;
        public int QuestStage => questStage;
        public bool QuestGiven => questGiven;
        public string FirstMetDate => firstMetDate;
        public string FirstMetLocation => firstMetLocation;
        public int ConversationCount => conversationCount;
        public List<string> KnownFacts => knownFacts;
        public List<DialogueHistoryEntry> DialogueHistory => dialogueHistory;
        public int SessionHistoryStartIndex => Mathf.Clamp(_sessionHistoryStartIndex, 0, dialogueHistory.Count);

        // 호감도 등급 이름 (기억 탭 표시용)
        public string RelationDescription => relationScore switch
        {
            > 50 => "매우 친밀",
            > 20 => "호감",
            > -20 => "보통",
            > -50 => "경계",
            _ => "적대적"
        };

        // 등급에 따른 말투 지시 (프롬프트용)
        public string RelationPromptLine => relationScore switch
        {
            > 50 => "이 손님과의 관계: 매우 친밀. 오랜 친구처럼 다정하게 말해.",
            > 20 => "이 손님과의 관계: 호감. 평소보다 친근하게 말해.",
            > -20 => "이 손님과의 관계: 보통.",
            > -50 => "이 손님과의 관계: 경계. 말을 짧게 하고 조심스럽게 대해.",
            _ => "이 손님과의 관계: 적대적. 차갑고 퉁명스럽게 대해."
        };

        // ── 로컬 변경 (클라에서 생기는 값) ──
        public void IncrementConversationCount()
        {
            conversationCount++;
            OnMemoryChanged?.Invoke();
        }

        public void SetFirstMet(string date, string location)
        {
            if (!string.IsNullOrEmpty(firstMetDate))
                return; // 첫만남 날짜 이미 기록됐으면 스킵
            firstMetDate = date;
            firstMetLocation = location;
            OnMemoryChanged?.Invoke();
        }

        public void AddRelationScore(float delta)
        {
            relationScore = Mathf.Clamp(relationScore + delta, -100f, 100f);
            OnMemoryChanged?.Invoke();
        }

        public void AddKnowFact(string fact)
        {
            if (!string.IsNullOrEmpty(fact) && !knownFacts.Contains(fact))
            {
                knownFacts.Add(fact);
                OnMemoryChanged?.Invoke();
            }
        }

        public void AddHistoryEntry(string user, string npc)
        {
            if (string.IsNullOrWhiteSpace(user) && string.IsNullOrWhiteSpace(npc))
                return;

            dialogueHistory.Add(new DialogueHistoryEntry(user, npc));
            if (dialogueHistory.Count > MaxHistoryPairs)
            {
                dialogueHistory.RemoveAt(0);
                if (_sessionHistoryStartIndex > 0) _sessionHistoryStartIndex--;
            }
            OnMemoryChanged?.Invoke();
        }

        // 현재 세션에서만 이전 대화 맥락을 끊는다 (서버 세이브·기억·호감도는 유지).
        // 마지막 대화 쌍을 앵커로 기억해 같은 세션 중 서버 재동기화(ReplaceHistory)가 와도 컷오프를 유지한다.
        public void ClearSessionDialogueContext()
        {
            if (dialogueHistory.Count > 0)
            {
                var last = dialogueHistory[dialogueHistory.Count - 1];
                _cutoffAnchorUser = last.userText;
                _cutoffAnchorNpc = last.npcText;
                _hasSessionCutoff = true;
                _sessionHistoryStartIndex = dialogueHistory.Count;
            }
            else
            {
                _hasSessionCutoff = false;
                _cutoffAnchorUser = null;
                _cutoffAnchorNpc = null;
                _sessionHistoryStartIndex = 0;
            }

            OnSessionDialogueCleared?.Invoke();
        }

        // ── 서버에서 받은 값 반영 ──
        // 서버가 준 대화 기록으로 통째로 교체
        public void ReplaceHistory(List<DialogueHistoryEntry> entries)
        {
            dialogueHistory.Clear();
            dialogueHistory.AddRange(entries);
            while (dialogueHistory.Count > MaxHistoryPairs)
                dialogueHistory.RemoveAt(0);

            if (_hasSessionCutoff)
            {
                int anchorIdx = -1;
                for (int i = dialogueHistory.Count - 1; i >= 0; i--)
                {
                    if (dialogueHistory[i].userText == _cutoffAnchorUser
                        && dialogueHistory[i].npcText == _cutoffAnchorNpc)
                    {
                        anchorIdx = i;
                        break;
                    }
                }

                if (anchorIdx >= 0)
                {
                    _sessionHistoryStartIndex = anchorIdx + 1;
                }
                else
                {
                    _sessionHistoryStartIndex = 0;
                    _hasSessionCutoff = false;
                    _cutoffAnchorUser = null;
                    _cutoffAnchorNpc = null;
                }
            }
            else
            {
                _sessionHistoryStartIndex = 0;
            }

            OnMemoryChanged?.Invoke();
        }

        // 서버만 바꾸는 값. 언제 받아도 덮어쓴다
        public void ApplyServerAuthFields(float relation, int stage, bool given)
        {
            relationScore = relation;
            questStage = stage;
            questGiven = given;
            OnMemoryChanged?.Invoke();
        }

        // 클라가 올리는 서술 값. 서버가 준 것으로 교체
        public void ApplySummary(string metDate, string metLocation, int count, string[] facts)
        {
            firstMetDate = metDate ?? "";
            firstMetLocation = metLocation ?? "";
            conversationCount = count;
            knownFacts = facts != null ? new List<string>(facts) : new List<string>();
            OnMemoryChanged?.Invoke();
        }

        // 파벌 값은 지금 쓰지 않는다 (파벌 시스템용 자리)
        public void SyncFactionFromServer(float serverValue)
        {
            factionRelation = serverValue;
        }

        // ── 초기화 ──
        // 모든 기억을 비운다 (에셋에 남은 이전 플레이 값 정리용 / 디버그 초기화)
        public void ResetAll()
        {
            relationScore = 0f;
            factionRelation = 0f;
            questStage = 0;
            questGiven = false;
            firstMetDate = "";
            firstMetLocation = "";
            conversationCount = 0;
            knownFacts.Clear();
            dialogueHistory.Clear();
            _sessionHistoryStartIndex = 0;
            _hasSessionCutoff = false;
            _cutoffAnchorUser = null;
            _cutoffAnchorNpc = null;
        }
    }

    [Serializable]
    public class DialogueHistoryEntry
    {
        public string timestamp;
        public string userText;
        public string npcText;

        public DialogueHistoryEntry() { }

        public DialogueHistoryEntry(string user, string npc, string time = null)
        {
            userText = user;
            npcText = npc;
            timestamp = time ?? DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        }
    }
}
