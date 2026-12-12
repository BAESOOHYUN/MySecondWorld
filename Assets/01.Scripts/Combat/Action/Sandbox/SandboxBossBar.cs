using Mirror;
using MySecondWorld.Combat.AI;
using MySecondWorld.Foundation;
using UnityEngine;

namespace MySecondWorld.Combat.Sandbox
{
    // 전투 시험용 씬 전용 보스 HP바 (2026-12-12 전투 개편 5단계).
    // 내 캐릭터가 가까이 가면 화면 위쪽에 보스 HP·페이즈 경계 눈금·지금 페이즈·이 페이즈에서 볼 것을 그린다.
    // HP는 동기화된 체력(IHealthView), 페이즈는 두뇌가 동기화한 번호를 읽으므로 어느 화면에서나 같다.
    // 본 게임 보스 HP바(UI 프리팹)는 8단계에서 따로.
    [RequireComponent(typeof(CombatAIBrain))]
    public class SandboxBossBar : MonoBehaviour
    {
        [SerializeField] private string _displayName = "시험 보스";
        [Tooltip("내가 이 거리 안에 있을 때만 보입니다(m)")]
        [Min(1f)] [SerializeField] private float _showRange = 25f;
        [Tooltip("페이즈마다 보여줄 안내 글 (1페이즈부터)")]
        [TextArea] [SerializeField] private string[] _phaseHints =
        {
            "기본 공격 · 바닥 표시가 뜨면 구르기로 피하세요",
            "빨라짐 · 멀어지면 바닥이 차례로 터지니 옆으로 피하세요",
        };

        private const float BarWidth = 520f;
        private const float BarHeight = 22f;

        private IHealthView _hp;
        private CombatAIBrain _brain;
        private GUIStyle _label;
        private GUIStyle _hint;

        // 체력 동기화와 두뇌를 찾아 둔다
        private void Awake()
        {
            _hp = GetComponent<IHealthView>();
            _brain = GetComponent<CombatAIBrain>();
        }

        // 화면 위쪽 가운데에 HP바·눈금·글자를 그린다
        private void OnGUI()
        {
            if (_hp == null || _hp.MaxHP <= 0f || !LocalPlayerNear()) return;
            _label ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 14 };
            _hint ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.UpperCenter, fontSize = 13 };

            float ratio = Mathf.Clamp01(_hp.CurrentHP / _hp.MaxHP);
            int phase = _brain.PhaseIndex;
            var bar = new Rect((Screen.width - BarWidth) * 0.5f, 40f, BarWidth, BarHeight);

            Fill(new Rect(bar.x - 2f, bar.y - 2f, bar.width + 4f, bar.height + 4f), new Color(0f, 0f, 0f, 0.75f));
            Fill(new Rect(bar.x, bar.y, bar.width * ratio, bar.height), phase == 0 ? new Color(0.85f, 0.15f, 0.12f) : new Color(1f, 0.45f, 0.05f));
            foreach (float t in _brain.PhaseThresholds) // 페이즈 경계 눈금
                Fill(new Rect(bar.x + bar.width * t - 1.5f, bar.y - 4f, 3f, bar.height + 8f), Color.white);

            GUI.Label(bar, $"{_displayName}   {_hp.CurrentHP:0} / {_hp.MaxHP:0}   ·   {phase + 1}페이즈", _label);
            string hint = phase < _phaseHints.Length ? _phaseHints[phase] : "";
            GUI.Label(new Rect(bar.x - 100f, bar.yMax + 4f, bar.width + 200f, 40f), hint, _hint);
        }

        // 내 캐릭터가 보이는 거리 안에 있는가
        private bool LocalPlayerNear()
        {
            var me = NetworkClient.localPlayer;
            return me != null && (me.transform.position - transform.position).sqrMagnitude <= _showRange * _showRange;
        }

        // rect를 color로 채운다
        private static void Fill(Rect rect, Color color)
        {
            var old = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = old;
        }
    }
}
