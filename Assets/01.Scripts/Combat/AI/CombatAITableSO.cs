using System;
using System.Collections.Generic;
using UnityEngine;

namespace MySecondWorld.Combat.AI
{
    // 몬스터·컴패니언 AI의 스킬 우선순위 표 (2026-12-12 전투 개편 5단계, 결정 D8·S5-2).
    // 큰 흐름(대기·추격·전투·복귀·사망)은 CombatAIBrain의 상태머신이, 전투 중 "지금 무엇을 쓸지"는 이 표가 정한다.
    // 한 줄 = 행동 하나: 타겟과의 거리가 범위 안이고 쿨타임이 끝났으면 후보. 후보 중 우선순위가 가장 높은 줄들에서 가중치 무작위.
    // 보스 페이즈는 HP 구간마다 이 표를 통째로 바꾼다 (다음 조각).
    [CreateAssetMenu(menuName = "MySecondWorld/Combat/AI Table", fileName = "AITable_")]
    public class CombatAITableSO : ScriptableObject
    {
        [Serializable]
        public class Row
        {
            [Tooltip("ActionProfile의 행동 목록 번호")]
            [Min(0)] [SerializeField] private int _actionIndex;
            [Tooltip("이 거리(m) 이상일 때만 쓴다")]
            [Min(0f)] [SerializeField] private float _minRange;
            [Tooltip("이 거리(m) 이하일 때만 쓴다")]
            [Min(0.1f)] [SerializeField] private float _maxRange = 2f;
            [Tooltip("한 번 쓴 뒤 다시 쓰기까지(초). 행동 자체의 쿨타임과 별개인 AI 쪽 간격")]
            [Min(0f)] [SerializeField] private float _cooldown = 1.5f;
            [Tooltip("높을수록 먼저 고른다 (쓸 수 있을 때)")]
            [SerializeField] private int _priority;
            [Tooltip("같은 우선순위끼리 무작위로 고를 때의 비중")]
            [Min(0.01f)] [SerializeField] private float _weight = 1f;

            public int ActionIndex => _actionIndex;
            public float MinRange => _minRange;
            public float MaxRange => _maxRange;
            public float Cooldown => _cooldown;
            public int Priority => _priority;
            public float Weight => _weight;

            // 이 거리에서 쓸 수 있는 줄인가
            public bool InRange(float distance) => distance >= _minRange && distance <= _maxRange;
        }

        [Header("감지·추격·복귀")]
        [Tooltip("대기 중 이 거리(m) 안의 적을 알아챈다")]
        [Min(0.5f)] [SerializeField] private float _detectRange = 8f;
        [Tooltip("스폰 지점에서 이 거리(m) 넘게 끌려가면 제자리로 돌아간다 (S5-3)")]
        [Min(1f)] [SerializeField] private float _leashRange = 15f;
        [Tooltip("걷는 속도(m/s)")]
        [Min(0.1f)] [SerializeField] private float _moveSpeed = 3.5f;
        [Tooltip("복귀할 때 속도 배율")]
        [Min(1f)] [SerializeField] private float _returnSpeedScale = 1.6f;
        [Tooltip("타겟이 이 거리(m) 밖으로 벗어나면 놓친다")]
        [Min(1f)] [SerializeField] private float _loseRange = 14f;

        [Header("전투")]
        [Tooltip("공격 순번표(토큰)를 받아야 공격 (근접·원거리 몬스터 = 켬, 보스·컴패니언 = 끔. 2026-12-12부터 모든 몬스터가 같은 자리를 나눠 씀)")]
        [SerializeField] private bool _useAttackToken = true;
        [Tooltip("순번을 기다리지 않고 자리 하나를 차지만 한다 (보스 = 켬). 그만큼 다른 몬스터가 덜 덤빈다")]
        [SerializeField] private bool _reserveAttackSeat;
        [Tooltip("공격 하나가 끝난 뒤 다음 공격을 고르기까지 쉬는 시간(초)")]
        [Min(0f)] [SerializeField] private float _attackGap = 0.4f;
        [Tooltip("타겟 쪽으로 몸을 돌리는 속도(도/초)")]
        [Min(30f)] [SerializeField] private float _turnSpeed = 540f;
        [Tooltip("순번표를 못 받았을 때 타겟 둘레를 맴도는 반지름(m) (2026-12-12 5단계)")]
        [Min(1f)] [SerializeField] private float _waitRadius = 3.5f;
        [Tooltip("맴도는 옆걸음 속도(m/s)")]
        [Min(0.1f)] [SerializeField] private float _circleSpeed = 1.8f;
        [Tooltip("대상이 이 거리(m)보다 가까우면 공격 사이사이 뒷걸음질로 거리를 벌린다. 0 = 안 함 (원거리 몬스터, 2026-12-12 5단계)")]
        [Min(0f)] [SerializeField] private float _keepAwayRange;
        [Tooltip("뒷걸음 속도(m/s)")]
        [Min(0.1f)] [SerializeField] private float _backOffSpeed = 2.4f;

        [SerializeField] private List<Row> _rows = new();

        public float DetectRange => _detectRange;
        public float LeashRange => _leashRange;
        public float MoveSpeed => _moveSpeed;
        public float ReturnSpeedScale => _returnSpeedScale;
        public float LoseRange => _loseRange;
        public bool UseAttackToken => _useAttackToken;
        public bool ReserveAttackSeat => _reserveAttackSeat;
        public float AttackGap => _attackGap;
        public float TurnSpeed => _turnSpeed;
        public float WaitRadius => _waitRadius;
        public float CircleSpeed => _circleSpeed;
        public float KeepAwayRange => _keepAwayRange;
        public float BackOffSpeed => _backOffSpeed;
        public IReadOnlyList<Row> Rows => _rows;

        // 추격을 멈추고 전투에 들어갈 거리: 표에서 가장 짧은 최대 사거리의 80% (가장 가까이 붙어야 하는 공격도 닿게)
        public float EngageRange
        {
            get
            {
                float best = float.MaxValue;
                foreach (var r in _rows) best = Mathf.Min(best, r.MaxRange);
                return best == float.MaxValue ? 1.5f : best * 0.8f;
            }
        }

        // 표에서 가장 긴 최대 사거리 (이 밖이면 쓸 수 있는 줄이 하나도 없다 → 다시 추격)
        public float MaxReach
        {
            get
            {
                float best = 0f;
                foreach (var r in _rows) best = Mathf.Max(best, r.MaxRange);
                return best;
            }
        }

        // 지금 쓸 줄을 고른다. readyAt[i] = i번째 줄을 다시 쓸 수 있는 시각. 없으면 -1
        public int Pick(float distance, float now, IReadOnlyList<float> readyAt)
        {
            int bestPriority = int.MinValue;
            float weightSum = 0f;
            for (int i = 0; i < _rows.Count; i++)
            {
                if (!IsCandidate(i, distance, now, readyAt)) continue;
                var r = _rows[i];
                if (r.Priority > bestPriority) { bestPriority = r.Priority; weightSum = 0f; }
                if (r.Priority == bestPriority) weightSum += r.Weight;
            }
            if (bestPriority == int.MinValue) return -1;

            float roll = UnityEngine.Random.value * weightSum;
            int last = -1;
            for (int i = 0; i < _rows.Count; i++)
            {
                if (!IsCandidate(i, distance, now, readyAt) || _rows[i].Priority != bestPriority) continue;
                last = i;
                roll -= _rows[i].Weight;
                if (roll <= 0f) return i;
            }
            return last; // 부동소수 오차로 끝까지 온 경우
        }

        // 지금 이 거리에서 쓸 수 있는 줄이 하나라도 있는가 (추격 중에도 닿는 공격이 있으면 멈춰 서서 쓰게)
        public bool HasCandidate(float distance, float now, IReadOnlyList<float> readyAt)
        {
            for (int i = 0; i < _rows.Count; i++)
                if (IsCandidate(i, distance, now, readyAt)) return true;
            return false;
        }

        // i번째 줄이 지금 거리·쿨타임 조건을 만족하는가
        private bool IsCandidate(int i, float distance, float now, IReadOnlyList<float> readyAt)
            => _rows[i].InRange(distance) && (i >= readyAt.Count || now >= readyAt[i]);
    }
}
