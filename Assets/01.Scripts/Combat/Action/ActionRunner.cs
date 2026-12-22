using System;
using System.Collections.Generic;
using System.Threading;
using Mirror;
using UnityEngine;
using MySecondWorld.Customization;

namespace MySecondWorld.Combat
{
    // 행동 실행기.
    // 플레이어·몬스터·컴패니언 모두에 붙는다. 이 캐릭터가 "지금 무슨 행동(스킬)을 하고 있는지"를 쥐고,
    //   ① 새 행동을 지금 시작해도 되는지 (다음 행동 가능 구간 + 선입력)
    //   ② 맞았을 때 어떻게 반응할지 (버티는 힘 + 피격 단계 + 안 끊김 구간 + 면역)
    //   ③ 지금 무적인지 (무적 구간)
    // 를 정한다. 평타·스킬·구르기·피격 반응이 전부 SkillDefinition 하나로 돌아간다.
    //
    // 네트워크 흐름 (내 화면 즉시, 피해는 서버):
    //   주인 클라 TryRequest ─▶ 내 화면에서 바로 연출 시작(_local) ─▶ CmdRequest
    //   서버: 검증 ─▶ 판정 타임라인 실행(_server) ─▶ RpcPlayForObservers(남의 화면 연출)
    //         거부 ─▶ TargetReject(주인 화면의 연출 취소)
    //   서버 주도(AI·피격 반응): ServerTryStart / ReceiveHit ─▶ 모든 화면에 Rpc
    [RequireComponent(typeof(Health))]
    public partial class ActionRunner : NetworkBehaviour, IHitReceiver, IHitFeedbackReceiver, IDamageFilter
    {
        [SerializeField] private ActionProfileSO _profile;

        // 화면용과 서버용을 나눈다. Host는 둘이 한 오브젝트라서, 한 기록을 같이 쓰면
        // 주인이 먼저 시작한 행동 때문에 서버가 "아직 행동 중"이라며 자기 요청을 거부한다.
        private readonly Running _local = new();   // 이 화면에서 보여주는 행동 (주인 클라는 예측 실행 포함)
        private readonly Running _server = new();  // 서버의 진짜 행동 (판정·무적·안 끊김의 기준)

        // 모으기: 화면용(주인은 예측, 남의 화면은 Rpc로)과 서버용(뗐을 때 단계 검증)
        private readonly Charging _localCharge = new();
        private int _serverChargeIndex = -1;       // [서버] 모으고 있는 행동 번호 (-1 = 안 모음)
        private static readonly int ChargeEndedParam = Animator.StringToHash("ChargeEnded");
        private float _serverChargeStartedAt;      // [서버] 모으기 요청을 받은 Time.time

        // [주인 클라] 선입력: 행동 중에 누른 버튼 하나를 잠깐 기억
        private int _bufferedIndex = -1;
        private Vector3 _bufferedAim;
        private uint _bufferedNetId;
        private float _bufferedUntil;
        private byte _nextSeq;
        private byte _serverSeed; // [서버] AI가 시작한 행동에 붙이는 씨앗 번호 (주인 요청은 요청 번호를 씨앗으로 쓴다)

        // 쿨타임: 스킬(콤보는 콤보 에셋)별로 다시 쓸 수 있는 시각. 화면용(주인 예측)과 서버용을 나눈다 — 이유는 _local/_server와 같음
        private readonly Dictionary<SlotSkill, float> _localReadyAt = new();
        private readonly Dictionary<SlotSkill, float> _serverReadyAt = new();

        // 콤보 진행: 주인 화면(예측)과 서버가 각자 기억한다. 서버는 클라가 보낸 단계 번호가 순서대로인지 검증한다
        private readonly ComboCursor _localCombo = new();
        private readonly ComboCursor _serverCombo = new();

        // [서버] 버티는 힘
        private float _poise;
        private float _lastHitAt = float.NegativeInfinity;
        private float _immuneUntil;  // 이 시각 전까지는 흔들림까지만 받는다

        // 같은 오브젝트의 부품
        private Health _health;
        private NetworkActorHealth _actorHealth;
        private Animator _animator;
        private NetworkAnimator _networkAnimator;
        private IActionPowerSource _powerSource;
        private IWeaponEquipActionsProvider _weaponEquip;
        private NetworkTransformBase _networkTransform;
        private CharacterController _characterController;

        // 스킬마다 애니 클립만 골라 둔 목록 (서버 권한 애니메이터용). 스킬 에셋은 플레이 내내 같아서 캐시해도 된다
        private static readonly Dictionary<SkillDefinition, List<SkillClip>> AnimClipCache = new();

        // 이동 속도 버프·디버프 배율. 서버가 정하고, 움직이는 쪽(주인 화면·서버 AI)이 걷는 속도에 곱한다
        [SyncVar] private float _moveScale = 1f;

        // Domain Reload OFF — 지난 플레이의 캐시를 비운다
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => AnimClipCache.Clear();

        // 이 실행기의 설정
        public ActionProfileSO Profile => _profile;

        // 이 화면에서 행동이 진행 중인가 (모으는 중 포함. 이동 잠금·UI가 본다)
        public bool IsBusyLocal => _localCharge.Active || IsRunning(_local, Time.time);

        // 이 화면에서 지금 걸어도 되는가: 쉬는 중이거나, 걸을 수 있는 행동 중. 모으는 중엔 제자리
        public bool CanMoveLocal => !_localCharge.Active && (!IsRunning(_local, Time.time) || _local.AllowMove);

        // 이동 속도 배율 (읽기)
        public float MoveScale => _moveScale;

        // [서버] 서버에서 행동(공격·피격 반응 포함)이 진행 중인가. AI가 이 동안 멈춰 선다
        public bool IsBusyServer => _serverChargeIndex >= 0 || IsRunning(_server, Time.time);

        // 이 화면에서 힘을 모으는 중인가
        public bool IsChargingLocal => _localCharge.Active;

        // 이 화면에서 모으는 행동 번호 (안 모으면 -1)
        public int ChargingIndexLocal => _localCharge.Active ? _localCharge.Index : -1;

        // 이 화면에서 모으는 행동의 마지막 단계 번호 = 풀 게이지 (안 모으면 0)
        public int ChargeMaxLevelLocal =>
            _localCharge.Active && _profile != null && _profile.TryGetAction(_localCharge.Index, out var entry)
                ? entry.StepCount - 1 : 0;

        // [각 화면] 모으기 단계가 바뀌었다: 0 = 모으기 시작, 1·2… = 그 단계 도달, -1 = 모으기 끝(발동·취소·끊김)
        public event Action<int> ChargeLevelChanged;

        // 지금 쓸 행동 목록을 알려 주는 곳 (플레이어: 손에 든 무기로 고른다). 요청·Rpc가 들어오는 순간에만 물어본다 —
        // 매 프레임 확인하지 않는다. 비어 있으면(몬스터·컴패니언) 정해진 목록 그대로
        public Func<ActionProfileSO> ProfileSource { get; set; }

        // [각 화면·서버] 행동 목록이 바뀌었으면 맞춘다
        private void PullProfile()
        {
            if (ProfileSource != null) SetProfile(ProfileSource());
        }

        // [각 화면] 행동 목록이 바뀌었다 (무기 교체) — HUD가 버튼 그림을 이때만 바꾼다
        public event Action ProfileChanged;

        // [주인 클라] 쿨타임이 새로 걸리거나 돌려받았다 — HUD가 이때부터 쿨타임이 끝날 때까지만 그린다
        public event Action LocalCooldownChanged;

        // 마지막으로 행동하던 시각 (지금 행동·모으기 중이면 지금). '싸우는 중' 판정용
        public float LastActiveAt
        {
            get
            {
                float now = Time.time;
                if (_localCharge.Active || _serverChargeIndex >= 0) return now;
                return Mathf.Min(now, Mathf.Max(_local.EndsAt, _server.EndsAt));
            }
        }

        // 행동 목록을 바꾼다 (무기 교체). 모든 화면과 서버에서 똑같이 불러야 한다 — 서버는 이 목록으로 요청을 검증한다.
        // 하던 행동·콤보·선입력은 비운다. 쿨타임은 스킬마다 따로라 그대로 둔다
        public void SetProfile(ActionProfileSO profile)
        {
            if (profile == null || profile == _profile) return;
            _profile = profile;
            _bufferedIndex = -1;
            _localCombo.Reset();
            _serverCombo.Reset();
            EndChargeLocal();
            _serverChargeIndex = -1;
            Stop(_local);
            Stop(_server);
            ProfileChanged?.Invoke();
        }

        // 이 화면에서 진행 중인 행동의 스킬 (없으면 null)
        public SkillDefinition CurrentLocalSkill => IsBusyLocal ? _local.Skill : null;

        // [각 화면] 행동이 시작됐다 (스킬, 종류)
        public event Action<SkillDefinition, ActionKind> LocalActionStarted;

        // [각 화면] 행동이 끝나기 전에 끊겼다 (거부·피격·사망)
        public event Action LocalActionStopped;

        // [각 화면] 몸이 흔들리는 피격을 받았다 (행동은 계속)
        public event Action Flinched;

        // 같은 오브젝트의 부품을 찾아 둔다
        private void Awake()
        {
            _health = GetComponent<Health>();
            _actorHealth = GetComponent<NetworkActorHealth>();
            _animator = GetComponentInChildren<Animator>();
            _networkAnimator = GetComponent<NetworkAnimator>();
            _powerSource = GetComponent<IActionPowerSource>();
            _weaponEquip = GetComponent<IWeaponEquipActionsProvider>();
            _networkTransform = GetComponent<NetworkTransformBase>();
            _characterController = GetComponent<CharacterController>();
            if (_profile == null) Debug.LogError($"[ActionRunner] Profile이 비어 있습니다 — {name}", this);
        }

        // [서버] 스폰(풀 재사용 포함): 지난 생애의 행동·버티는 힘을 지우고 사망 알림을 구독
        public override void OnStartServer()
        {
            Stop(_server);
            _poise = _profile != null ? _profile.MaxPoise : 0f;
            _lastHitAt = float.NegativeInfinity;
            _immuneUntil = 0f;
            _serverReadyAt.Clear();
            _serverCombo.Reset();
            _serverChargeIndex = -1;
            _health.OnDied += HandleServerDied;
        }

        // [서버] 디스폰: 구독 해제·행동 정지 (풀 재사용 때 중복 구독 방지)
        public override void OnStopServer()
        {
            _health.OnDied -= HandleServerDied;
            Stop(_server);
        }

        // [각 화면] 디스폰: 화면 행동·선입력 정리
        public override void OnStopClient()
        {
            EndChargeLocal();
            Stop(_local);
            _bufferedIndex = -1;
            _localReadyAt.Clear();
            _localCombo.Reset();
        }

        // 파괴: 남은 끊기 신호 정리
        private void OnDestroy()
        {
            StopChargeCts();
            Stop(_local);
            Stop(_server);
        }

        // 행동·모으기·선입력 중 하나라도 진행 중인가 (아니면 Update를 꺼 둔다)
        private bool NeedsTick =>
            _localCharge.Active || _bufferedIndex >= 0 || IsRunning(_local, Time.time)
                || IsRunning(_server, Time.time);

        // 행동·모으기·선입력이 시작될 때 부른다: 진행되는 동안만 Update를 돌린다
        private void WakeTick() => enabled = true;

        // 진행 중인 동안 매 프레임: 이동 구간이면 몸을 움직이고, 모으기 단계를 올리고, 주인 클라면 선입력을 꺼낼 수 있는지 본다.
        // 다 끝나면 스스로 꺼진다
        private void Update()
        {
            TickMovement();
            TickCharge();
            TickBuffer();
            if (!NeedsTick) enabled = false;
        }

        // 마지막 ReceiveHit이 정한 최종 피격 단계 (타격감이 세기를 정할 때 읽는다)
        public HitLevel LastHitResult { get; private set; }

        // 지금 돌아가는 행동 하나의 기록
        private class Running
        {
            public SkillDefinition Skill;   // null이면 쉬는 중
            public ActionKind Kind;
            public float StartedAt;         // 시작한 Time.time
            public float MovedUntil;        // 이동 구간을 어디까지 처리했나 (시작 뒤 초)
            public byte Seq;                // 주인 클라가 붙인 요청 번호 (거부 응답 짝 맞추기)
            public Vector3 Direction;       // 시작할 때 정한 수평 방향 (이동 구간이 쓴다)
            public float AimDistance;       // 시작할 때 조준 지점까지의 수평 거리 (조준 지점까지 가는 이동 구간이 쓴다)
            public bool AllowMove;          // 이 행동 중에도 걸을 수 있는가 (ActionProfileSO.Entry.AllowMove)
            public SlotSkill UsedKey;       // [주인 클라] 이 행동으로 쿨타임을 건 열쇠 (거부되면 돌려준다)
            public CancellationTokenSource Cts; // 끊을 때 남은 클립을 멈추는 신호
            public float EndsAt = float.NegativeInfinity; // 끝나는(끝난) Time.time — '마지막으로 싸운 시각' 계산용
        }

        // 콤보 진행 기록: 마지막으로 시작한 콤보 행동 번호·단계와, 다음 단계로 이어 누를 수 있는 마감 시각
        private class ComboCursor
        {
            public int Index = -1;
            public int Step = -1;
            public float ExpireAt;
            public void Reset() { Index = -1; Step = -1; }
        }

        // 모으는 중 기록: 누르고 있는 동안 힘을 모으고, 떼면 모은 단계의 스킬을 쓴다
        private class Charging
        {
            public bool Active;
            public int Index;               // 모으고 있는 행동 번호
            public float StartedAt;         // 모으기 시작한 Time.time
            public byte Seq;                // [주인 클라] 모으기 요청 번호 (서버가 거부하면 짝 맞춰 취소)
            public int Level;               // 지금까지 도달한 단계 (0 = 아직 안 모음)
            public CancellationTokenSource Cts; // 모으는 동안의 연출을 멈추는 신호
        }
    }
}
