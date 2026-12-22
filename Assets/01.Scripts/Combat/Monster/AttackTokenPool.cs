using System.Collections.Generic;
using UnityEngine;

namespace MySecondWorld.Combat.Monster
{
    // 공격 순번표(토큰)를 받는 쪽. 옛 MonsterAI와 새 CombatAIBrain(2026-12-12 전투 개편 5단계)이 함께 쓴다
    public interface IAttackTokenHolder
    {
        // 이 대상과 아직 싸우는 중인가 (아니면 토큰을 회수한다)
        bool IsEngaging(Transform target);
    }

    // 한 대상에게 동시에 덤빌 수 있는 몬스터 수를 제한한다. 서버에서만 사용.
    public class AttackTokenPool : MonoBehaviour
    {
        private const int MaxTokens = 2;
        private const float WaitingWindow = 0.5f; // 이 안에 거절된 몬스터가 있으면 '기다리는 몬스터가 있다'로 본다
        private readonly List<IAttackTokenHolder> _holders = new();
        private float _lastRefusedAt = float.NegativeInfinity;

        // 토큰을 요청한다. 이미 갖고 있거나 빈자리가 있으면 true
        public bool TryAcquire(IAttackTokenHolder monster)
        {
            RemoveStale();
            if (_holders.Contains(monster)) return true;
            if (_holders.Count >= MaxTokens)
            {
                _lastRefusedAt = Time.time; // 기다리는 몬스터는 매 프레임 묻는다
                return false;
            }

            _holders.Add(monster);
            return true;
        }

        // 기다리지 않는 몬스터(보스)가 자리 하나를 차지한다. 자리가 넘치면 가장 늦게 받은 몬스터가 내놓는다 (2026-12-12)
        public void Reserve(IAttackTokenHolder monster)
        {
            RemoveStale();
            if (_holders.Contains(monster)) return;

            _holders.Insert(0, monster); // 맨 앞 = 밀려나지 않는 자리
            if (_holders.Count > MaxTokens) _holders.RemoveAt(_holders.Count - 1);
        }

        // 공격을 마친 몬스터의 토큰을 넘긴다. 기다리는 몬스터가 없으면 그대로 갖고 false
        public bool TryPass(IAttackTokenHolder monster)
        {
            if (Time.time - _lastRefusedAt > WaitingWindow) return false;
            return _holders.Remove(monster);
        }

        // 토큰을 돌려준다
        public void Release(IAttackTokenHolder monster) => _holders.Remove(monster);

        // 죽었거나 대상을 바꾼 몬스터의 토큰을 회수한다
        private void RemoveStale()
        {
            // 명단을 뒤에서부터 검사한다
            for (int i = _holders.Count - 1; i >= 0; i--)
            {
                // 파괴됐거나, 이 대상과 더 이상 싸우지 않으면 토큰 회수
                if (IsGone(_holders[i]) || !_holders[i].IsEngaging(transform))
                    _holders.RemoveAt(i);
            }
        }

        // 파괴된 Unity 오브젝트인가 (인터페이스로 들고 있으면 == null이 Unity의 '파괴됨'을 못 알아본다)
        private static bool IsGone(IAttackTokenHolder h) => h == null || (h is Object o && o == null);
    }
}
