using Cysharp.Threading.Tasks;
using UnityEngine;
using R3;
using MySecondWorld.Combat;
using MySecondWorld.Combat.Monster;
using MySecondWorld.Combat.Player;
using MySecondWorld.Interaction;

namespace MySecondWorld.UI
{
    /// <summary>
    /// 탭으로 고른 몬스터 또는 조준/공격 중인 자동 타겟 몬스터 위에 조준점(인디케이터)을 띄운다.
    /// 선택은 항상 한 명이므로 인스턴스도 하나면 된다.
    /// HP바는 MonsterHealthBarSpawner가 몬스터마다 따로 붙인다 — 여기서 다루지 않는다.
    /// </summary>
    [RequireComponent(typeof(ScreenFollowUI))]
    public class MonsterTargetUI : MonoBehaviour
    {
        private ScreenFollowUI _follow;
        private MonsterHealth _state;
        private Transform _currentTarget;

        private void Awake() => _follow = GetComponent<ScreenFollowUI>();

        // 내 캐릭터가 지금 잡은 타겟(자동·고정)을 따라간다
        private void Update()
        {
            var targeting = CombatTargeting.Local;
            var target = targeting != null ? targeting.Current : null;
            if (target == null)
            {
                if (_currentTarget != null) Clear();
                return;
            }
            SetTargetTransform(target);
        }

        // 꺼지면 조준점을 걷는다
        private void OnDisable() => Clear();

        private void SetTargetTransform(Transform targetTransform)
        {
            if (targetTransform == null)
            {
                Clear();
                return;
            }

            if (_currentTarget == targetTransform) return;

            Clear();
            _currentTarget = targetTransform;
            _follow.SetTarget(targetTransform);

            _state = targetTransform.GetComponent<MonsterHealth>() ?? targetTransform.GetComponentInParent<MonsterHealth>();
            if (_state != null)
                _state.Died += Clear;     // 죽으면 조준점만 걷는다 (HP바는 Layer가 따로 정리)
        }

        private void Clear()
        {
            if (_state != null)
            {
                _state.Died -= Clear;
                _state = null;
            }
            _currentTarget = null;
            _follow.SetTarget(null);
        }
    }
}