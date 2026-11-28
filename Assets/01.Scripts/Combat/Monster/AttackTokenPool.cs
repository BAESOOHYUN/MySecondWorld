using System.Collections.Generic;
using UnityEngine;

namespace MySecondWorld.Combat.Monster
{
    // 한 대상에게 동시에 덤빌 수 있는 몬스터 수를 제한한다. 서버에서만 사용.
    public class AttackTokenPool : MonoBehaviour
    {
        private const int MaxTokens = 2;
        private readonly List<MonsterAI> _holders = new();

        public bool TryAcquire(MonsterAI monster)
        {
            // 죽었거나 대상을 바꾼 몬스터의 토큰 회수
            // 명단을 뒤에서부터 검사한다
            for (int i = _holders.Count - 1; i >= 0; i--)
            {
                // 파괴됐거나, 이 대상과 더 이상 싸우지 않으면 토큰 회수
                if (_holders[i] == null || !_holders[i].IsEngaging(transform))
                    _holders.RemoveAt(i);
            }

            if (_holders.Contains(monster)) return true;
            if (_holders.Count >= MaxTokens) return false;

            _holders.Add(monster);
            return true;
        }

        public void Release(MonsterAI monster) => _holders.Remove(monster); 
    }
}