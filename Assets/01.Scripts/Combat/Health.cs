using System;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // HP 관리 + 데미지 처리 + 사망 이벤트 발행을 담당하는 컴포넌트 (IDamageable의 첫 구현체)
    public class Health : MonoBehaviour, IDamageable
    {
        [SerializeField] private float _maxHP = 100f;
        [SerializeField] private CombatFaction _faction = CombatFaction.Player;
        public float MaxHP => _maxHP; 
        public float CurrentHP { get; private set; } // 서버의 진짜 HP
        public bool IsDead => CurrentHP <= 0f;
        public CombatFaction Faction => _faction;
        public event Action OnDied;
        public event Action OnDamaged; // 데미지로 CurrentHP가 바뀔 때마다 발행 (새 값은 CurrentHP로 직접 읽는다)
        public event Action<float, GameObject> OnDamagedWithAttacker; // 공격자 정보가 포함된 피격 이벤트

        // 죽지 않았어도 "지금은 공격 대상이 될 수 없음" 상태(소환해제 등)를 알리는 이벤트.
        // MonsterAI가 OnDied와 동일하게 처리해 표적에서 즉시 뺀다.
        public event Action OnBecameUntargetable;
        private bool _isTargetable = true;
        public bool IsTargetable => _isTargetable;

        // 마지막으로 나를 때린 쪽과 그 시각(Time.time). 컴패니언이 "주인이 때리는 적"을 고를 때 읽는다 (2026-12-12 5단계)
        public GameObject LastAttacker { get; private set; }
        public float LastDamagedAt { get; private set; } = float.NegativeInfinity;


        // 피해 문지기(무적 구간). 행동 실행기가 붙은 오브젝트만 있다. 없으면 예전처럼 항상 통과
        private IDamageFilter _damageFilter;

        // 받는 피해에 곱하는 값 (버프·디버프, CombatStatus가 넣는다. 2026-12-12 R3)
        public float DamageTakenScale { get; set; } = 1f;

        private void Awake() => _damageFilter = GetComponent<IDamageFilter>();

        private void OnEnable()
        {
            CurrentHP = _maxHP;
            DamageTakenScale = 1f; // 풀에서 다시 나올 때 직전의 버프가 남지 않게
        }

        public void Initialize(float maxHP)
        {
            _maxHP = maxHP;
            CurrentHP = maxHP;
        }

        // Monster/Companion Awake가 진영까지 함께 확정하는 경로.
        // 기존 Initialize(float)는 Player처럼 Inspector authoring에 맡기는 호출부를 위해 남겨둔다.
        public void Initialize(float maxHP, CombatFaction faction)
        {
            _maxHP = maxHP;
            CurrentHP = maxHP;
            _faction = faction;
        }

        public void SetTargetable(bool targetable)
        {
            if (_isTargetable == targetable) return;
            _isTargetable = targetable;
            if (!targetable)
                OnBecameUntargetable?.Invoke();
        }

        // 재소환 시 마지막 HP를 되살린다
        public void SetCurrentHP(float hp) => CurrentHP = Mathf.Clamp(hp, 0f, _maxHP);

        public void TakeDamage(float damage) => TakeDamage(damage, null);

        public void TakeDamage(float damage, GameObject attacker)
        {
            // 죽었거나, 소환 해제(IsTargetable == false) 상태면 데미지 완벽 무시
            if (IsDead || !_isTargetable || damage <= 0f) return;

            // 다른 방(match)에서 온 공격은 무시한다.
            // 인스턴싱된 던전은 방마다 몬스터 세트가 같은 좌표에 겹쳐 있는데,
            // 물리 쿼리(SphereCast/OverlapSphere)는 matchId를 모르기 때문에
            // 여기서 한 번 걸러 주지 않으면 남의 방 몬스터를 때리게 된다.
            // 투사체·AoE·근접이 전부 이 메서드를 거치므로 차단은 여기 한 곳이면 충분하다.
            if (attacker != null && !MySecondWorld.Network.MatchScope.Same(gameObject, attacker)) return;

            // 무적 구간(구르기·기상)이면 피해를 통째로 무시한다
            if (_damageFilter != null && _damageFilter.BlocksDamage(attacker)) return;
            damage *= DamageTakenScale;
            if (damage <= 0f) return;
            CurrentHP = Mathf.Max(0f, CurrentHP - damage);
            if (attacker != null) { LastAttacker = attacker; LastDamagedAt = Time.time; }

            Debug.Log($"<color=orange>[DamageTrack]</color> <b>{gameObject.name}</b> 피격! -{damage:F1} (남은 HP: {CurrentHP:F1}) | 공격자: {(attacker != null ? attacker.name : "None")}");

            OnDamaged?.Invoke();
            OnDamagedWithAttacker?.Invoke(CurrentHP, attacker);
            if (CurrentHP <= 0)
                OnDied?.Invoke();
        }

        public void ReviveFull()
        {
            CurrentHP = _maxHP;
        }
    }
}