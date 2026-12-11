using System.Collections.Generic;
using UnityEngine;

namespace MySecondWorld.Combat.Feel
{
    // 스킬 전용 피격 이펙트 하나 (2026-12-12 6단계 '스킬별 피격 이펙트').
    // 반드시 Assets/Resources/HitFx/ 안에 둔다 — 서버가 이름의 해시만 보내고, 각 화면이 거기서 찾아 띄운다
    // (프리팹을 네트워크로 보낼 수 없으므로).
    [CreateAssetMenu(fileName = "HitFx", menuName = "Combat/Hit Fx")]
    public class HitFxSO : ScriptableObject
    {
        [Tooltip("맞은 자리에 띄울 이펙트 (파티클 프리팹)")]
        [SerializeField] private GameObject _prefab;

        public GameObject Prefab => _prefab;
        // 네트워크로 보내는 번호 (이름이 같으면 같은 번호)
        public int Hash => Animator.StringToHash(name);

        private static Dictionary<int, HitFxSO> _byHash;

        // 번호로 이펙트를 찾는다 (처음 한 번 Resources/HitFx 를 읽어 둔다). 없으면 null
        public static HitFxSO Find(int hash)
        {
            if (hash == 0) return null;
            if (_byHash == null)
            {
                _byHash = new Dictionary<int, HitFxSO>();
                foreach (var fx in Resources.LoadAll<HitFxSO>("HitFx")) _byHash[fx.Hash] = fx;
            }
            return _byHash.TryGetValue(hash, out var found) ? found : null;
        }

        // Domain Reload를 꺼 둔 에디터에서 플레이를 다시 시작해도 새로 읽도록 비운다
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetCache() => _byHash = null;
    }
}
