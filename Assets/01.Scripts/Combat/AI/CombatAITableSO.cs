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
            [Tooltip("행동 목록에서 몇 번째 행동인지 (0부터)")]
            [Min(0)] [SerializeField] private int _actionIndex;
            [Tooltip("타겟이 이보다 멀 때만 씁니다(m)")]
            [Min(0f)] [SerializeField] private float _minRange;
            [Tooltip("타겟이 이보다 가까울 때만 씁니다(m)")]
            [Min(0.1f)] [SerializeField] private float _maxRange = 2f;
            [Tooltip("한 번 쓰고 다시 쓰기까지 기다리는 시간(초). 스킬 쿨타임과는 별개입니다")]
            [Min(0f)] [SerializeField] private float _cooldown = 1.5f;
            [Tooltip("숫자가 높을수록 먼저 씁니다")]
            [SerializeField] private int _priority;
            [Tooltip("순위가 같을 때 뽑힐 확률의 비중")]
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

        [Header("알아채기·쫓아가기·돌아가기")]
        [Tooltip("이 거리 안에 적이 오면 알아챕니다(m)")]
        [Min(0.5f)] [SerializeField] private float _detectRange = 8f;
        [Tooltip("태어난 곳에서 이보다 멀어지면 돌아갑니다(m)")]
        [Min(1f)] [SerializeField] private float _leashRange = 15f;
        [Tooltip("걷는 빠르기(1초에 몇 m)")]
        [Min(0.1f)] [SerializeField] private float _moveSpeed = 3.5f;
        [Tooltip("돌아갈 때의 빠르기 (몇 배)")]
        [Min(1f)] [SerializeField] private float _returnSpeedScale = 1.6f;
        [Tooltip("타겟이 이보다 멀어지면 놓칩니다(m)")]
        [Min(1f)] [SerializeField] private float _loseRange = 14f;

        [Header("싸우는 방식")]
        [Tooltip("켜면 차례를 기다렸다가 공격합니다. 일반 몬스터는 켜고, 보스와 동료는 끄세요")]
        [SerializeField] private bool _useAttackToken = true;
        [Tooltip("켜면 차례를 안 기다리는 대신 자리를 차지해, 다른 몬스터가 덜 덤빕니다. 보스에게 켜세요")]
        [SerializeField] private bool _reserveAttackSeat;
        [Tooltip("공격하고 나서 쉬는 시간(초)")]
        [Min(0f)] [SerializeField] private float _attackGap = 0.4f;
        [Tooltip("몸을 돌리는 빠르기(1초에 몇 도)")]
        [Min(30f)] [SerializeField] private float _turnSpeed = 540f;
        [Tooltip("차례를 기다리며 타겟 주위를 도는 거리(m)")]
        [Min(1f)] [SerializeField] private float _waitRadius = 3.5f;
        [Tooltip("주위를 도는 빠르기")]
        [Min(0.1f)] [SerializeField] private float _circleSpeed = 1.8f;
        [Tooltip("타겟이 이보다 가까우면 뒷걸음질합니다(m). 0이면 안 합니다. 원거리 몬스터용")]
        [Min(0f)] [SerializeField] private float _keepAwayRange;
        [Tooltip("뒷걸음질 빠르기")]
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
