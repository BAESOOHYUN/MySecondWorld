namespace MySecondWorld.Network
{
    // NPC 호감도 규칙 (모든 NPC 공통). 수치·등급·말투는 여기서만 정의한다.
    // 서버(점수 계산)와 클라(표시·프롬프트)가 함께 쓴다. 점수 자체는 NpcMemorySave.relationScore
    public static class NpcRelationRules
    {
        // ── 점수 범위 ──
        public const float MinScore = -100f;
        public const float MaxScore = 100f;

        // ── 오르내리는 양 ──
        public const int MaxDialogueDelta = 2;          // 대화 한 번의 최대 변화량 (NPCBrain 분석 프롬프트의 -2 ~ +2 설명도 함께 맞출 것)
        public const float ShopPurchaseDelta = 1f;      // 구매 성공 한 번
        public const float ShopCooldownSeconds = 60f;   // 같은 NPC에게 구매로 다시 오르기까지의 시간

        // ── 등급 (점수가 기준값 '초과'면 그 등급) ──
        private static readonly (float above, string name, string guide)[] Tiers =
        {
            (50f,  "매우 친밀", "오랜 친구처럼 다정하게 말해."),
            (20f,  "호감",      "평소보다 친근하게 말해."),
            (-20f, "보통",      ""),
            (-50f, "경계",      "말을 짧게 하고 조심스럽게 대해."),
        };
        private const string LowestName = "적대적";
        private const string LowestGuide = "차갑고 퉁명스럽게 대해.";

        // 등급 이름 (기억 탭 표시용)
        public static string GetTierName(float score) => GetTier(score).name;

        // 프롬프트에 넣을 관계 설명 한 줄
        public static string GetPromptLine(float score)
        {
            var (name, guide) = GetTier(score);
            return guide.Length == 0 ? $"이 손님과의 관계: {name}." : $"이 손님과의 관계: {name}. {guide}";
        }

        private static (string name, string guide) GetTier(float score)
        {
            foreach (var tier in Tiers)
                if (score > tier.above) return (tier.name, tier.guide);
            return (LowestName, LowestGuide);
        }
    }
}
