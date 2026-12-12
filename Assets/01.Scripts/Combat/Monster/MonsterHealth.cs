using System;
using System.Collections.Generic;
using Mirror;
using UnityEngine;

namespace MySecondWorld.Combat.Monster
{
    /// <summary>
    /// 몬스터의 생존/HP/몸통치수를 클라이언트로 동기화한다. 순수 프리팹에 authoring한다.
    /// Health(서버 권위 계산)와 분리하는 구조는 CompanionHealth와 같다.
    /// </summary>
    [RequireComponent(typeof(NetworkIdentity))]
    [DisallowMultipleComponent]
    public class MonsterHealth : NetworkActorHealth, AI.IServerHealthRestore
    {
        #region 필드·프로퍼티·이벤트

        // 클라이언트에 살아있는 몬스터 목록. HP바를 몇 개 띄울지 UI가 알아야 해서 노출한다.
        // 스스로 등록하는 명단(registry) :
        // static 필드는 클래스 전체에 딱 하나만 있다.
        // 몬스터가 100마리여도 명단은 1개고, 몬스터마다 들어 있는 건 "그 명단에 나를 적어라"라는 코드뿐
        private static readonly List<MonsterHealth> _activeOnClient = new();
        public static IReadOnlyList<MonsterHealth> ActiveOnClient => _activeOnClient;

        public static event Action<MonsterHealth> ClientSpawned;
        public static event Action<MonsterHealth> ClientDespawned;

        // Domain Reload가 꺼져 있어 목록과 구독이 플레이 세션을 넘어 살아남는다.
        // 초기화 안 하면 두 번째 플레이에서 파괴된 몬스터가 목록에 쌓인다.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _activeOnClient.Clear();
            ClientSpawned = null;
            ClientDespawned = null;
        }

        // 몸통 캡슐 치수. 클라 사본엔 MonsterStatsSO가 없어서
        // 자기 몸 크기를 알 방법이 이것뿐이다 — 탭 판정 캡슐을 이 값으로 만든다.
        // 스폰 메시지에 실려 오므로 OnStartClient 시점엔 이미 채워져 있다.
        [SyncVar] private Vector3 _bodyCenter;
        [SyncVar] private float _bodyRadius;
        [SyncVar] private float _bodyHeight;

        private MonsterTapTarget _tapTarget;

        // 몸통 중심의 월드 좌표. 원거리 조준점으로 쓴다 — 피벗(발밑)에 고정 오프셋을 더하면
        // 몬스터 종류마다 어긋난다(슬라임은 머리 위로, 드래곤은 발목으로).
        public Vector3 BodyCenterWorld =>
            _bodyCenter.sqrMagnitude > 0.001f
                ? transform.TransformPoint(_bodyCenter)
                : transform.position + Vector3.up * 1.0f;
        
        // 피격·사망 이펙트는 몸통 중심에 띄운다 (발밑이면 키 큰 몬스터는 발목에 뜬다)
        protected override Vector3 VfxPosition => BodyCenterWorld;

        public event Action Died;

        #endregion

        #region 생명주기

        // 부모(Visual 찾기) 다음에 탭 판정 컴포넌트를 찾아 둔다
        protected override void Awake()
        {
            base.Awake();
            _tapTarget = GetComponent<MonsterTapTarget>();
        }

        // [서버] 스폰될 때: 부모가 Health 구독·HP 맞추기·생사 되돌리기를 하고, 여기선 몸통 치수만 담는다
        public override void OnStartServer()
        {
            base.OnStartServer();
            if (ServerHealth == null) return;

            // 몬스터 프리팹에 미리 붙어 있으므로 지금 경로에선 항상 있다.
            // 다른 경로로 스폰하게 되면 조용히 폴백 크기로 떨어지므로 알려준다.
            if (TryGetComponent(out CapsuleCollider body))
            {
                _bodyCenter = body.center;
                _bodyRadius = body.radius;
                _bodyHeight = body.height;
            }
            else
            {
                Debug.LogWarning($"[MonsterHealth] CapsuleCollider가 없어 탭 판정 캡슐이 " +
                                 $"기본 크기로 만들어집니다 — {name}", this);
            }
        }

        // SyncVar 초기값은 스폰 메시지에 함께 오므로 여기서 바로 쓸 수 있다.
        public override void OnStartClient()
        {
            // 동기화된 몸통 치수로 탭 판정 캡슐을 만들고, 죽어 있으면 탭 판정을 꺼 둔다
            if (_tapTarget != null)
            {
                _tapTarget.BuildTapCollider(_bodyCenter, _bodyRadius, _bodyHeight);
                _tapTarget.SetTappable(IsAlive);
            }

            // 풀 재사용 시 직전 생애의 Hit/Death 트리거 찌꺼기 때문에 스폰하자마자 피격 모션이 도는 현상 방지
            Visual.ResetAnimatorState();

            // 풀 재사용 시 같은 인스턴스가 다시 스폰되므로 중복 등록을 막는다.
            if (!_activeOnClient.Contains(this))
            {
                _activeOnClient.Add(this);
                ClientSpawned?.Invoke(this);
            }
        }

        public override void OnStopClient()
        {
            if (_activeOnClient.Remove(this))
                ClientDespawned?.Invoke(this);
        }

        #endregion

        #region 생사: 사망

        // [서버] 쫓기를 포기하고 제자리로 돌아온 몬스터의 체력을 가득 채운다 (CombatAIBrain이 부른다)
        [Server]
        public void ServerRestoreFull()
        {
            if (ServerHealth == null || ServerHealth.IsDead) return;
            RestoreHPCore(ServerHealth.MaxHP);
        }

        // [서버] HP가 0이 된 순간: 죽음 확정 + 모든 화면에 사망 이펙트
        protected override void OnServerDied()
        {
            SetAlive(false);
            PlayDeathVfxForAll();
        }

        #endregion

        #region SyncVar 훅

        // 생사가 바뀌면: 죽은 몸이 뒤의 몬스터를 가리지 않게 탭 판정을 끄고, 죽었으면 Died 알림
        protected override void OnAliveStateChanged(bool isAlive)
        {
            _tapTarget?.SetTappable(isAlive);
            if (!isAlive) Died?.Invoke();
        }

        #endregion
    }
}
