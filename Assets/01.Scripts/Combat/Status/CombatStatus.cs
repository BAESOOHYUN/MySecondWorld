using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using MySecondWorld.Foundation;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // 버프·디버프가 바꾸는 능력치 (2026-12-12 스킬 구조 개편 R3)
    public enum StatusStat
    {
        [InspectorName("공격력")] Attack,
        [InspectorName("받는 피해")] DamageTaken,
        [InspectorName("이동 속도")] MoveSpeed,
    }

    // [서버] 몸에 걸려 있는 버프·디버프·지속 피해·지속 회복을 들고 있는 부품. 처음 걸릴 때 붙는다.
    // 같은 것(같은 스킬의 같은 효과)이 다시 걸리면 세기는 그대로 두고 남은 시간만 새로 채운다 (사용자 결정 2026-12-12).
    // 다른 스킬의 것은 따로 걸리고 %를 더한다. 죽거나 풀로 돌아가면 모두 사라진다. 화면 표시는 나중에.
    [DisallowMultipleComponent]
    public class CombatStatus : MonoBehaviour
    {
        private class Stat
        {
            public string Key;
            public StatusStat Kind;
            public float Percent;
            public float Until;
        }

        private class Over
        {
            public string Key;
            public bool Heal;
            public float Amount;
            public float Interval;
            public float Next;
            public int Left; // 남은 횟수
            public GameObject Source;
        }

        private readonly List<Stat> _stats = new();
        private readonly List<Over> _overs = new();
        private bool _ticking; // 매 프레임 반복이 돌고 있는가 (두 번 시작하지 않게)
        private Health _health;
        private ActionRunner _runner;

        // 시전 공격력에 곱하는 값
        public float AttackScale => Scale(StatusStat.Attack, 0f);
        // 지금 걸려 있는 것의 개수 (시험·표시용)
        public int Count => _stats.Count + _overs.Count;

        // 대상의 상태 부품 (없으면 붙인다)
        public static CombatStatus Of(GameObject target) =>
            target.TryGetComponent(out CombatStatus status) ? status : target.AddComponent<CombatStatus>();

        private void Awake()
        {
            _health = GetComponent<Health>();
            _runner = GetComponent<ActionRunner>();
        }

        // 능력치를 percent%만큼 duration초 동안 바꾼다 (+올림, -내림)
        public void ApplyStat(string key, StatusStat kind, float percent, float duration)
        {
            var found = _stats.Find(s => s.Key == key);
            if (found != null) found.Until = Time.time + duration;
            else _stats.Add(new Stat { Key = key, Kind = kind, Percent = percent, Until = Time.time + duration });
            Push();
            EnsureTicking();
        }

        // interval초마다 amount만큼 깎거나(heal=false) 채운다. 첫 번째는 interval초 뒤
        public void ApplyOverTime(string key, bool heal, float amount, float interval, float duration, GameObject source)
        {
            interval = Mathf.Max(0.1f, interval); // CSV로 0이 들어와도 횟수가 폭주하지 않게
            int count = Mathf.Max(1, Mathf.FloorToInt(duration / interval + 0.001f));
            var found = _overs.Find(o => o.Key == key);
            if (found != null) { found.Left = count; return; } // 다음 차례는 그대로 (자꾸 걸어도 밀리지 않게)
            _overs.Add(new Over { Key = key, Heal = heal, Amount = amount, Interval = interval, Next = Time.time + interval, Left = count, Source = source });
            EnsureTicking();
        }

        // 다 지우고 원래 값으로
        public void Clear()
        {
            if (_stats.Count == 0 && _overs.Count == 0) return;
            _stats.Clear();
            _overs.Clear();
            Push();
        }

        // 걸린 상태가 하나라도 있으면 매 프레임 도는 반복을 켠다 (2026-12-19: 예전엔 모든 캐릭터에서 Update 상시.
        // 이 컴포넌트는 꺼지면 OnDisable에서 상태를 지우므로 enabled로 켜고 끄지 않고 UniTask 반복을 쓴다)
        private void EnsureTicking()
        {
            if (_ticking) return;
            TickLoopAsync().Forget();
        }

        // 걸린 상태가 남아 있는 동안만 매 프레임 Step을 부르고, 다 사라지면 멈춘다
        private async UniTaskVoid TickLoopAsync()
        {
            _ticking = true;
            var ct = destroyCancellationToken;
            while (_stats.Count > 0 || _overs.Count > 0)
            {
                if (await UniTask.NextFrame(ct).SuppressCancellationThrow()) break;
                if (isActiveAndEnabled) Step();
            }
            _ticking = false;
        }

        // 한 프레임: 만료된 능력치 변화를 지우고, 차례가 된 지속 효과를 한 번씩 낸다
        private void Step()
        {
            if (_health != null && _health.IsDead) { Clear(); return; }
            if (_stats.RemoveAll(s => Time.time >= s.Until) > 0) Push();

            for (int i = _overs.Count - 1; i >= 0; i--)
            {
                var over = _overs[i];
                if (Time.time < over.Next) continue;
                over.Next += over.Interval;
                over.Left--;
                if (over.Left <= 0) _overs.RemoveAt(i);
                Tick(over);
                if (_health != null && _health.IsDead) { Clear(); return; }
            }
        }

        // 지속 효과 한 번
        private void Tick(Over over)
        {
            if (over.Heal)
            {
                if (TryGetComponent(out IHealable healable)) healable.TryHeal(over.Amount);
            }
            else if (_health != null) _health.TakeDamage(over.Amount, over.Source);
        }

        private void OnDisable() => Clear();

        // 1 + (걸린 %의 합)/100. min보다 작아지지 않는다
        private float Scale(StatusStat kind, float min)
        {
            float percent = 0f;
            foreach (var stat in _stats)
                if (stat.Kind == kind) percent += stat.Percent;
            return Mathf.Max(min, 1f + percent / 100f);
        }

        // 바뀐 배율을 실제로 쓰는 곳에 넣는다 (공격력은 시전할 때 읽어 간다)
        private void Push()
        {
            if (_health != null) _health.DamageTakenScale = Scale(StatusStat.DamageTaken, 0f);
            if (_runner != null) _runner.ServerSetMoveScale(Scale(StatusStat.MoveSpeed, 0.1f));
        }
    }
}
