using UnityEngine;

namespace MySecondWorld.AI
{
    // 모든 NPC가 공유하는 프롬프트 규칙·샘플링 값
    [CreateAssetMenu(fileName = "NPCCommonRulesSO", menuName = "NPC/Common Rules")]
    public class NPCCommonRulesSO : ScriptableObject
    {
        [Header("언어")]
        [TextArea(2, 4)]
        [SerializeField]
        private string languageRule =
            "반드시 한글 한국어로만 답한다. 한자·중국어·영어 단어를 섞지 않는다.";

        [Header("상점 추천")]
        [TextArea(4, 10)]
        [SerializeField]
        private string shopRules =
            "위 목록은 이 손님의 성별에 맞는 상품만 추린 것이다. 손님이 다른 성별 전용을 찾으면 맞지 않아 보여 드릴 수 없다고 말하고 목록에서 맞는 상품을 권한다.\n" +
            "응답 맨 끝에 [[추천:번호]]를 붙이면 손님 화면에 그 상품의 외형·정보 카드가 표시된다. 손님이 목록의 특정 상품을 찾거나 추천·확인을 원해 상품 하나를 답할 때는 목록에 적힌 이름 그대로 짧게 설명하고 맨 끝에 반드시 [[추천:번호]]를 붙인다. 예) 방어력이 좋은 철 투구를 추천해요! [[추천:3]]\n" +
            "상품과 무관한 일상 대화이거나, 손님이 찾는 조건의 상품이 목록에 없어 '이 상점이 파는 부위' 중 무엇을 보여 드릴지 되물을 때는 [[추천:번호]]를 붙이지 않는다. 직전에 권한 상품을 계속 다시 권하지 말고, 어떤 경우에도 빈 답은 하지 않는다.";

        [Header("샘플링 (Groq)")]
        [Range(0f, 1.5f)][SerializeField] private float temperature = 0.6f;
        [Range(0f, 1f)][SerializeField] private float topP = 0.8f;
        [SerializeField] private string model = "qwen/qwen3.8-27b"; // ★ 가장 안정적인 한국어 지원 대화 모델
        [Tooltip("none = 생각 모드 끔. <think>가 새면 이 값을 확인")]
        [SerializeField] private string reasoningEffort = "none";

        public string LanguageRule => languageRule;
        public string ShopRules => shopRules;
        public float Temperature => temperature;
        public float TopP => topP;
        public string Model => model;
        public string ReasoningEffort => reasoningEffort;
        public string SamplingJson =>
            $",\"reasoning_effort\":\"{reasoningEffort}\"" +
            $",\"temperature\":{temperature.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}" +
            $",\"top_p\":{topP.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}";
        // reasoning_effort: 생각을 얼마나 하게 할지 (<think>...</think>로 속으로 길게 고민할지 말지)
        // temperature: 다음 글자를 얼마나 무작위로 고를지. (값이 높으면 창의적이지만 엉뚱해지고, 낮으면 가장 그럴듯한 것만 골라서 안정적이지만 단조로워짐. 1.0은 보통, 0.6은 차분한 편, 0은 항상 같은 답)
        // top_p: 후보를 어디서 자를지. (확률이 높은 순으로 줄 세워서, 누적 확률이 이 값(0.8)에 닿을 때까지만 후보로 인정.확률이 낮은 이상한 글자들은 아예 뽑히지 않도록)
    }
}