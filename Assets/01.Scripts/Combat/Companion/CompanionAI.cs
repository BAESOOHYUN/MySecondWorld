using System;
using UnityEngine;
using UnityEngine.AI;
using Mirror;
using MySecondWorld.Combat.AI;
using MySecondWorld.Combat.Player;
using MySecondWorld.Foundation;

namespace MySecondWorld.Combat.Companion
{
    // 동료를 게임의 소환·대화·구역 이동과 이어 주는 부품 (2026-12-13 본 게임 교체).
    // 따라다니고 싸우는 판단은 CombatAIBrain, 공격은 ActionRunner가 한다. 여기는 주인 정해 주기·대기·순간이동·
    // 쓰러짐·부활 뒷정리와, 대화를 막아야 하는 상황 알리기만 맡는다.
    //
    // ⚠ 프리팹에서 이 컴포넌트의 체크박스(enabled)는 "꺼져 있는 것"이 정상이다.
    //   - 서버: CompanionFactory가 스폰 직후 Initialize(owner)를 불러 켠다.
    //   - 클라이언트 사본: Initialize가 호출되지 않아 꺼진 채로 남는다. 이동은 NetworkTransform이 서버 위치를 받아 처리한다.
    [RequireComponent(typeof(Health), typeof(NavMeshAgent), typeof(CombatAIBrain))]
    public class CompanionAI : MonoBehaviour, ICombatant, IActionPowerSource
    {
        #region 필드·프로퍼티·이벤트

        [InspectorNote("이 컴포넌트는 프리팹에서 '꺼짐'이 정상입니다.\n" +
               "게임 중 동료를 소환하면 자동으로 켜집니다.\n" +
               "따라다니고 싸우는 방식은 Combat AI Brain의 표에서 바꿉니다")]
        [SerializeField] private CompanionStatsSO _stats;

        private NavMeshAgent _agent;
        private Health _health;
        private CombatAIBrain _brain;
        private CompanionHealth _serverState;
        private ActorCombatVisual _visual;
        private Transform _owner;     // 따라다녀야 할 플레이어 (서버)
        private bool _waitOrdered;    // HUD에서 '대기'를 시켰다
        private bool _talkPaused;     // 대화 중이라 서 있는다

        // [서버] 행동 실행기가 읽는 공격력
        public float AttackPower => _stats != null ? _stats.Attack : 0f;

        bool ICombatant.IsAttacking => _brain != null && _brain.Current == CombatAIBrain.State.Combat;
        CombatFaction ICombatant.Faction => CombatFaction.Player;

        // 주인이 전투 중인가: 마지막 공격 후 일정 시간(CombatStateDuration)이 지나기 전이면 true.
        // 클라에서 상호작용을 막을 때만 쓴다. 내 컴패니언에게만 맞는 값이다.
        // _owner는 서버에만 있고, 마지막 공격 시각은 공격한 본인의 클라에만 기록된다.
        // 그래서 _owner 대신 내 캐릭터(= 이 컴패니언의 주인)를 읽는다.
        public bool IsOwnerInCombat
        {
            get
            {
                Transform me = PlayerHealth.LocalTransform;
                return me != null && me.TryGetComponent(out ICombatant combatant) && combatant.IsInCombat;
            }
        }

        // 내 컴패니언인가 — 컴패니언은 주인 없이(서버 소유로) 스폰되어 Mirror의 isOwned로는 알 수 없다.
        // CompanionHealth가 주인 netId를 내 플레이어와 비교해 Local로 표시해 둔 것을 본다
        public bool IsLocalCompanion =>
            CompanionHealth.Local != null &&
            CompanionHealth.Local.gameObject == gameObject;

        // 쓰러져 있는가 — 서버·클라 모두 맞다
        public bool IsDown => TryGetComponent(out CompanionHealth state) && state.IsDown;
        // 싸우는 중인가 — 서버·클라 모두 맞다
        bool ICombatant.IsInCombat => TryGetComponent(out CompanionHealth state) && state.IsInCombat;

        // 생사 변경 알림을 CompanionHealth에 그대로 연결해 준다
        public event Action<bool> AliveChanged
        {
            add { if (TryGetComponent(out CompanionHealth state)) state.AliveChanged += value; }
            remove { if (TryGetComponent(out CompanionHealth state)) state.AliveChanged -= value; }
        }

        // 전투 상태 변경 알림도 CompanionHealth에 그대로 연결해 준다
        public event Action<bool> CombatChanged
        {
            add { if (TryGetComponent(out CompanionHealth state)) state.CombatChanged += value; }
            remove { if (TryGetComponent(out CompanionHealth state)) state.CombatChanged -= value; }
        }

        // '대기'를 시켜 둔 상태인가
        public bool IsFollowPaused => _waitOrdered;

        #endregion

        #region 생명주기

        // 부품을 찾고, 체력·진영을 넣는다
        private void Awake()
        {
            if (_stats == null)
            {
                Debug.LogError($"CompanionStatsSO missing on {gameObject.name}", this);
                enabled = false;
                return;
            }

            _agent = GetComponent<NavMeshAgent>();
            _health = GetComponent<Health>();
            _brain = GetComponent<CombatAIBrain>();
            _serverState = GetComponent<CompanionHealth>();
            _visual = GetComponent<ActorCombatVisual>();

            // Health.OnEnable()보다 먼저 실행돼야 MaxHP가 정확히 반영된다
            _health.Initialize(_stats.MaxHP, CombatFaction.Player);

            if (TryGetComponent(out Rigidbody rb))
            {
                rb.isKinematic = true;
                rb.useGravity = false;
            }
        }

        // 사망 알림·두뇌 상태 변화 구독
        private void OnEnable()
        {
            if (_health != null) _health.OnDied += HandleDied;
            if (_brain != null) _brain.StateChanged += HandleBrainStateChanged;
        }

        // 사망 알림·두뇌 상태 변화 해제
        private void OnDisable()
        {
            if (_health != null) _health.OnDied -= HandleDied;
            if (_brain != null) _brain.StateChanged -= HandleBrainStateChanged;
        }

        // [서버] 두뇌 상태가 바뀔 때만: 싸우는 중인지 모든 화면에 알린다
        // (2026-12-19 전엔 Update에서 매 프레임 물어봤다 — 상태가 바뀌는 순간만 알면 된다)
        private void HandleBrainStateChanged(CombatAIBrain.State state)
        {
            if (_owner == null || !NetworkServer.active) return;
            _serverState.SetInCombat(state == CombatAIBrain.State.Chase || state == CombatAIBrain.State.Combat);
        }

        #endregion

        #region 외부 제어 (소환·대기·이동·부활)

        // [서버] CompanionHealth.Initialize가 스폰 직후 부른다: 주인을 정하고 켠다
        public void Initialize(Transform ownerTransform)
        {
            _owner = ownerTransform;
            enabled = true;
            _brain.ServerSetOwner(ownerTransform);
            HandleBrainStateChanged(_brain.Current); // 켜지는 순간의 상태도 한 번 알린다
        }

        // [서버] 포탈·낙하 구조·부활 때 주인 곁 안전한 자리로 옮긴다
        public void Warp(Vector3 position)
        {
            Vector3 target = GetSafeOffsetPosition(position, _owner);
            transform.position = target;
            if (_agent.enabled && !_agent.Warp(target))
            {
                // 길찾기 바닥을 놓친 상태면 껐다 켜서 다시 붙인다
                _agent.enabled = false;
                transform.position = target;
                _agent.enabled = true;
                _agent.Warp(target);
            }
            _brain.ServerForgetTarget();
        }

        // [서버] 구역이 바뀔 때: 이전 구역의 대상을 버리고 따라오기부터
        public void ResetToFollow() => _brain.ServerForgetTarget();

        // [서버] 부활할 때: 쓰러지며 껐던 몸 콜라이더와 길찾기를 다시 켠다
        public void ResetForRevive()
        {
            if (TryGetComponent(out CapsuleCollider body)) body.enabled = true;
            _agent.enabled = true;
            _brain.ServerForgetTarget();
        }

        // [서버] HUD의 '대기 / 따라오기'
        public void SetWaitOrder(bool wait)
        {
            _waitOrdered = wait;
            ApplyHold();
        }

        // 대화 중 멈추기 (CompanionInteractable이 호출). 서버에서 부른 경우에만 효과가 있다
        public void PauseFollow()
        {
            _talkPaused = true;
            ApplyHold();
        }

        // 대화 끝 (대기를 시켜 둔 상태였다면 계속 대기)
        public void ResumeFollow()
        {
            _talkPaused = false;
            ApplyHold();
        }

        // 대기 명령이나 대화 중이면 두뇌에게 자리를 지키게 한다
        private void ApplyHold()
        {
            if (NetworkServer.active && _brain != null) _brain.ServerSetHold(_waitOrdered || _talkPaused);
        }

        #endregion

        #region 사망

        // [서버] HP 0: 길찾기·몸 콜라이더를 끄고 쓰러지는 모션을 튼다
        // (죽음 확정·사망 이펙트는 CompanionHealth.OnServerDied가 한다)
        private void HandleDied()
        {
            if (_agent.enabled && _agent.isOnNavMesh) _agent.ResetPath();
            _agent.enabled = false;
            if (TryGetComponent(out CapsuleCollider body)) body.enabled = false;
            if (_visual != null) _visual.PlayDeathAnimation();
        }

        #endregion

        #region 도움 함수

        // 주인 중심에서 빗겨난 안전한 길찾기 바닥 좌표 (주인 캡슐과 안 겹치게 오른쪽 뒤)
        public static Vector3 GetSafeOffsetPosition(Vector3 center, Transform owner = null)
        {
            Vector3 candidate = owner != null
                ? owner.position + owner.right * 1.2f - owner.forward * 0.8f
                : center + Vector3.right * 1.5f;

            return NavMesh.SamplePosition(candidate, out NavMeshHit hit, 1.0f, NavMesh.AllAreas) ? hit.position : candidate;
        }

        #endregion
    }
}
