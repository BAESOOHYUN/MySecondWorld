using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Mirror;
using UnityEngine;
using MySecondWorld.Customization;

namespace MySecondWorld.Combat
{
    // 행동 실행기 (2026-12-11 전투 개편 1단계).
    // 플레이어·몬스터·컴패니언 모두에 붙는다. 이 캐릭터가 "지금 무슨 행동(스킬)을 하고 있는지"를 쥐고,
    //   ① 새 행동을 지금 시작해도 되는지 (다음 행동 가능 구간 + 선입력)
    //   ② 맞았을 때 어떻게 반응할지 (버티는 힘 + 피격 단계 + 안 끊김 구간 + 면역)
    //   ③ 지금 무적인지 (무적 구간)
    // 를 정한다. 평타·스킬·구르기·피격 반응이 전부 SkillDefinition 하나로 돌아간다 (결정 D1).
    //
    // 네트워크 흐름 (결정 D11 — 내 화면 즉시, 피해는 서버):
    //   주인 클라 TryRequest ─▶ 내 화면에서 바로 연출 시작(_local) ─▶ CmdRequest
    //   서버: 검증 ─▶ 판정 타임라인 실행(_server) ─▶ RpcPlayForObservers(남의 화면 연출)
    //         거부 ─▶ TargetReject(주인 화면의 연출 취소)
    //   서버 주도(AI·피격 반응): ServerTryStart / ReceiveHit ─▶ 모든 화면에 Rpc
    [RequireComponent(typeof(Health))]
    public class ActionRunner : NetworkBehaviour, IHitReceiver, IHitFeedbackReceiver, IDamageFilter
    {
        [SerializeField] private ActionProfileSO _profile;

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

        // 콤보 진행 기록 (2026-12-11 2단계): 마지막으로 시작한 콤보 행동 번호·단계와, 다음 단계로 이어 누를 수 있는 마감 시각
        private class ComboCursor
        {
            public int Index = -1;
            public int Step = -1;
            public float ExpireAt;
            public void Reset() { Index = -1; Step = -1; }
        }

        // 모으는 중 기록 (2026-12-11 결정 S2-22): 누르고 있는 동안 힘을 모으고, 떼면 모은 단계의 스킬을 쓴다
        private class Charging
        {
            public bool Active;
            public int Index;               // 모으고 있는 행동 번호
            public float StartedAt;         // 모으기 시작한 Time.time
            public byte Seq;                // [주인 클라] 모으기 요청 번호 (서버가 거부하면 짝 맞춰 취소)
            public int Level;               // 지금까지 도달한 단계 (0 = 아직 안 모음)
            public CancellationTokenSource Cts; // 모으는 동안의 연출을 멈추는 신호
        }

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

        // 쿨타임: 스킬(콤보는 콤보 에셋)별로 다시 쓸 수 있는 시각 (2026-12-11 2단계). 화면용(주인 예측)과 서버용을 나눈다 — 이유는 _local/_server와 같음
        private readonly Dictionary<SlotSkill, float> _localReadyAt = new();
        private readonly Dictionary<SlotSkill, float> _serverReadyAt = new();

        // 콤보 진행: 주인 화면(예측)과 서버가 각자 기억한다. 서버는 클라가 보낸 단계 번호가 순서대로인지 검증한다
        private readonly ComboCursor _localCombo = new();
        private readonly ComboCursor _serverCombo = new();

        // [서버] 버티는 힘
        private float _poise;
        private float _lastHitAt = float.NegativeInfinity;
        private float _immuneUntil;  // 이 시각 전까지는 흔들림까지만 받는다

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

        // Domain Reload OFF — 지난 플레이의 캐시를 비운다
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => AnimClipCache.Clear();

        #region 외부에서 보는 것

        // 이 실행기의 설정
        public ActionProfileSO Profile => _profile;

        // 이 화면에서 행동이 진행 중인가 (모으는 중 포함. 이동 잠금·UI가 본다)
        public bool IsBusyLocal => _localCharge.Active || IsRunning(_local, Time.time);

        // 이 화면에서 지금 걸어도 되는가: 쉬는 중이거나, 걸을 수 있는 행동 중 (2026-12-11 활 평타). 모으는 중엔 제자리 (S2-24)
        public bool CanMoveLocal => !_localCharge.Active && (!IsRunning(_local, Time.time) || _local.AllowMove);

        // 이동 속도 버프·디버프 배율. 서버가 정하고, 움직이는 쪽(주인 화면·서버 AI)이 걷는 속도에 곱한다 (2026-12-12 R3)
        [SyncVar] private float _moveScale = 1f;
        public float MoveScale => _moveScale;

        [Server]
        public void ServerSetMoveScale(float scale) => _moveScale = scale;

        // [서버] 서버에서 행동(공격·피격 반응 포함)이 진행 중인가. AI가 이 동안 멈춰 선다 (2026-12-12 5단계)
        public bool IsBusyServer => _serverChargeIndex >= 0 || IsRunning(_server, Time.time);

        // 이 화면에서 힘을 모으는 중인가
        public bool IsChargingLocal => _localCharge.Active;

        // 이 화면에서 모으는 행동 번호 (안 모으면 -1)
        public int ChargingIndexLocal => _localCharge.Active ? _localCharge.Index : -1;

        // 이 화면에서 모으는 행동의 마지막 단계 번호 = 풀 게이지 (안 모으면 0)
        public int ChargeMaxLevelLocal =>
            _localCharge.Active && _profile != null && _profile.TryGetAction(_localCharge.Index, out var entry) ? entry.StepCount - 1 : 0;

        // [각 화면] 모으기 단계가 바뀌었다: 0 = 모으기 시작, 1·2… = 그 단계 도달, -1 = 모으기 끝(발동·취소·끊김)
        public event Action<int> ChargeLevelChanged;

        // 행동 목록을 바꾼다 (무기 교체). 모든 화면과 서버에서 똑같이 불러야 한다 — 서버는 이 목록으로 요청을 검증한다.
        // 하던 행동·콤보·선입력은 비운다. 쿨타임은 스킬마다 따로라 그대로 둔다
        // 지금 쓸 행동 목록을 알려 주는 곳 (플레이어: 손에 든 무기로 고른다). 요청·Rpc가 들어오는 순간에만 물어본다 —
        // 예전엔 모든 캐릭터 사본이 매 프레임 무기를 확인했다 (2026-12-19). 비어 있으면(몬스터·컴패니언) 정해진 목록 그대로
        public Func<ActionProfileSO> ProfileSource { get; set; }

        // [각 화면·서버] 행동 목록이 바뀌었으면 맞춘다
        private void PullProfile()
        {
            if (ProfileSource != null) SetProfile(ProfileSource());
        }

        // [각 화면] 행동 목록이 바뀌었다 (무기 교체) — HUD가 버튼 그림을 이때만 바꾼다 (2026-12-19)
        public event Action ProfileChanged;

        // [주인 클라] 쿨타임이 새로 걸리거나 돌려받았다 — HUD가 이때부터 쿨타임이 끝날 때까지만 그린다 (2026-12-19)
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

        #endregion

        #region 생명주기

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

        #endregion

        #region 주인 클라: 요청·선입력

        // [주인 클라] 행동 번호 index를 하고 싶다.
        // 지금 시작할 수 있으면 바로 시작하고 서버에 알린다. 아니면 선입력으로 잠깐 기억했다가 구간이 열리면 꺼낸다.
        // aimPoint: 조준 지점(범위기 중심·바라볼 곳), targetNetId: 고정한 타겟(0이면 없음)
        public bool TryRequest(int index, Vector3 aimPoint, uint targetNetId = 0)
        {
            PullProfile();
            if (!isOwned || _profile == null || !IsAliveHere) return false;
            if (!_profile.TryGetAction(index, out var entry) || entry.Kind == ActionKind.Reaction) return false;

            // 모으는 중엔 구르기만 받는다 — 모으던 힘은 버리고 구른다 (결정 S2-25)
            if (_localCharge.Active)
            {
                if (entry.Kind != ActionKind.Dodge) return false;
                EndChargeLocal();
            }

            // 쿨타임이 선입력 시간보다 길게 남았으면 무시한다 (곧 풀리면 아래에서 기억해 둔다)
            int step = NextStep(_localCombo, index, entry, Time.time);
            if (!ReadyFor(_localReadyAt, entry, step, Time.time + _profile.InputBuffer)) return false;

            if (CanStart(_local, entry.Kind, Time.time, 0f) && ReadyFor(_localReadyAt, entry, step, Time.time))
            {
                StartOwned(index, entry, aimPoint, targetNetId);
                return true;
            }

            // 새 버튼이 오면 예전 선입력은 덮어쓴다 (마지막 의도가 맞다)
            _bufferedIndex = index;
            WakeTick(); // 선입력을 꺼낼 수 있는지 매 프레임 본다
            _bufferedAim = aimPoint;
            _bufferedNetId = targetNetId;
            _bufferedUntil = Time.time + _profile.InputBuffer;
            return true;
        }

        // [주인 클라] 행동 번호 index로 기억해 둔 선입력을 버린다 — '누르는 동안 반복' 키를 뗐을 때, 뗀 뒤에 한 발 더 나가지 않게 (2026-12-11 캐스터 연사)
        public void CancelBufferedRequest(int index)
        {
            if (_bufferedIndex == index) _bufferedIndex = -1;
        }

        // [주인 클라] 행동 번호 index의 힘을 모으기 시작한다 (모으기 행동만). 지금 시작할 수 없으면 false — 입력 쪽이 다음 프레임에 다시 부른다
        public bool TryBeginCharge(int index)
        {
            PullProfile();
            if (!isOwned || _profile == null || !IsAliveHere || _localCharge.Active) return false;
            if (!_profile.TryGetAction(index, out var entry) || !entry.IsCharge) return false;
            float now = Time.time;
            if (!CanStart(_local, entry.Kind, now, 0f) || !ReadyFor(_localReadyAt, entry, 0, now)) return false;

            _bufferedIndex = -1;
            byte seq = ++_nextSeq;
            BeginChargeLocal(index, entry, seq);
            CmdBeginCharge(seq, index);
            return true;
        }

        // [주인 클라] 손을 뗐다 → 모은 단계의 스킬을 쓴다. 모으는 중이 아니면(끊겼거나 구르기로 취소) false
        public bool ReleaseCharge(Vector3 aimPoint, uint targetNetId = 0)
        {
            if (!isOwned || !_localCharge.Active) return false;
            int index = _localCharge.Index;
            if (!_profile.TryGetAction(index, out var entry)) { EndChargeLocal(); return false; }
            int level = entry.ChargeLevelAt(Time.time - _localCharge.StartedAt);
            EndChargeLocal();
            StartOwned(index, entry, aimPoint, targetNetId, level);
            return true;
        }

        // [주인 클라] 모으던 힘을 버린다 (스턴·대화창처럼 버튼을 뗄 수 없게 됐을 때, 2026-12-13)
        public void CancelCharge()
        {
            if (!_localCharge.Active) return;
            EndChargeLocal();
            if (isOwned) CmdCancelCharge();
        }

        // [서버] 주인 클라가 모으기를 그만뒀다
        [Command]
        private void CmdCancelCharge()
        {
            if (_serverChargeIndex < 0) return;
            _serverChargeIndex = -1;
            RpcChargeCancelled();
        }

        // [남의 화면] 모으기가 취소됐다
        [ClientRpc(includeOwner = false)]
        private void RpcChargeCancelled() => EndChargeLocal();

        // 행동·모으기·선입력 중 하나라도 진행 중인가 (아니면 Update를 꺼 둔다)
        private bool NeedsTick =>
            _localCharge.Active || _bufferedIndex >= 0 || IsRunning(_local, Time.time) || IsRunning(_server, Time.time);

        // 행동·모으기·선입력이 시작될 때 부른다: 진행되는 동안만 Update를 돌린다 (2026-12-19, 예전엔 모든 캐릭터에서 상시)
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

        // [각 화면] 모은 시간이 다음 단계에 닿았으면 단계를 올리고 알린다 (번쩍임 연출이 듣는다)
        private void TickCharge()
        {
            if (!_localCharge.Active || _profile == null) return;
            if (!_profile.TryGetAction(_localCharge.Index, out var entry)) { EndChargeLocal(); return; }
            int level = entry.ChargeLevelAt(Time.time - _localCharge.StartedAt);
            if (level <= _localCharge.Level) return;
            _localCharge.Level = level;
            ChargeLevelChanged?.Invoke(level);
        }

        // [주인 클라] 기억해 둔 선입력을 지금 시작할 수 있으면 시작한다
        private void TickBuffer()
        {
            if (_bufferedIndex < 0) return;
            if (_localCharge.Active) { _bufferedIndex = -1; return; }
            if (!isOwned || Time.time > _bufferedUntil || !IsAliveHere) { _bufferedIndex = -1; return; }
            if (!_profile.TryGetAction(_bufferedIndex, out var entry)) { _bufferedIndex = -1; return; }
            if (!CanStart(_local, entry.Kind, Time.time, 0f)) return;
            if (!ReadyFor(_localReadyAt, entry, NextStep(_localCombo, _bufferedIndex, entry, Time.time), Time.time)) return;

            int index = _bufferedIndex;
            _bufferedIndex = -1;
            StartOwned(index, entry, _bufferedAim, _bufferedNetId);
        }

        // [주인 클라] 몇 번째 단계인지 정해 내 화면에서 바로 시작하고, 서버에 요청 번호·단계와 함께 알린다.
        // chargeLevel: 모으기를 뗐을 때의 단계 (그 밖엔 -1 → 콤보 규칙으로 단계를 정한다)
        private void StartOwned(int index, ActionProfileSO.Entry entry, Vector3 aim, uint targetNetId, int chargeLevel = -1)
        {
            float now = Time.time;
            int step = chargeLevel >= 0 ? chargeLevel : NextStep(_localCombo, index, entry, now);
            var skill = entry.GetStep(step);
            if (skill == null) return;

            byte seq = ++_nextSeq;
            var usedKey = MarkUsed(_localReadyAt, entry, step, skill, now);
            Advance(_localCombo, index, step, entry, skill, now);
            StartLocal(skill, entry, aim, seq, FindClientTarget(targetNetId));
            _local.UsedKey = usedKey;
            CmdRequest(seq, index, (byte)step, aim, targetNetId);
            if (usedKey != null) LocalCooldownChanged?.Invoke();
        }

        // [주인 클라] 서버가 거부했다 → 그 요청으로 시작한 내 화면의 행동을 끊는다 (이미 다른 행동이면 무시)
        [TargetRpc]
        private void TargetReject(byte seq)
        {
            // 모으기 시작을 서버가 거부했다 → 모으기를 취소 (뗄 때 아무것도 안 나간다)
            if (_localCharge.Active && _localCharge.Seq == seq) { EndChargeLocal(); return; }
            if (_local.Skill == null || _local.Seq != seq) return;
            if (_local.UsedKey != null) { _localReadyAt.Remove(_local.UsedKey); LocalCooldownChanged?.Invoke(); } // 서버가 안 받아 준 행동이라 쿨타임도 돌려준다
            _localCombo.Reset(); // 서버와 단계가 어긋났을 수 있으니 다음 입력은 1단계부터
            Stop(_local);
            LocalActionStopped?.Invoke();
        }

        #endregion

        #region 서버: 검증·실행

        // [서버] 주인 클라의 요청을 검증한다. 통과하면 판정을 돌리고 남의 화면에 연출을 보낸다
        [Command]
        private void CmdRequest(byte seq, int index, byte step, Vector3 aim, uint targetNetId)
        {
            PullProfile();
            // Command에서 예외가 나면 Mirror가 연결을 끊는다 — 이상한 값은 조용히 거부
            if (_profile == null || !_profile.TryGetAction(index, out var entry) || entry.Kind == ActionKind.Reaction)
            { Reject(seq, $"목록에 없는 행동 {index}"); return; }
            var skill = entry.GetStep(step);
            if (skill == null) { Reject(seq, $"행동 {index}에 {step}단계 없음"); return; }
            if (entry.IsCharge)
            {
                // 모으기 단계는 서버가 직접 잰 모은 시간으로 확인한다 (클라가 단계를 부풀려 보내도 막힌다)
                if (step > 0)
                {
                    float held = _serverChargeIndex == index ? Time.time - _serverChargeStartedAt + _profile.ServerTolerance : -1f;
                    if (held < 0f) { Reject(seq, $"모으기 시작 없이 {step}단계 요청"); return; }
                    if (entry.ChargeLevelAt(held) < step) { Reject(seq, $"모은 시간 {held:F2}초로는 {step}단계가 안 됨"); return; }
                }
            }
            // 콤보는 1단계부터, 또는 서버가 마지막으로 받은 단계의 바로 다음만 (단계 건너뛰기 차단)
            else if (step > 0 && (_serverCombo.Index != index || _serverCombo.Step != step - 1))
            { Reject(seq, $"콤보 순서가 맞지 않음 ({step}단계 요청, 서버는 {_serverCombo.Step}단계)"); return; }
            if (!IsAliveServer) { Reject(seq, "죽어 있음"); return; }
            float reach = Vector3.Distance(transform.position, aim);
            if (reach > _profile.MaxAimReach) { Reject(seq, $"조준 지점이 {reach:F1}m (최대 {_profile.MaxAimReach}m)"); return; }
            if (!SkillAim.WithinRange(skill, transform.position, aim)) { Reject(seq, $"조준 지점이 스킬 사거리 {skill.AimRange}m 밖 ({reach:F1}m)"); return; }
            if (!CanStart(_server, entry.Kind, Time.time, _profile.ServerTolerance)) { Reject(seq, "서버에서 아직 행동 중"); return; }
            if (!ReadyFor(_serverReadyAt, entry, step, Time.time + _profile.ServerTolerance)) { Reject(seq, "쿨타임 중"); return; }

            Transform preferred = null;
            if (targetNetId != 0 && NetworkServer.spawned.TryGetValue(targetNetId, out var identity))
                preferred = identity.transform;

            float now = Time.time;
            MarkUsed(_serverReadyAt, entry, step, skill, now);
            Advance(_serverCombo, index, step, entry, skill, now);
            StartServer(skill, entry.Kind, aim, preferred, seq);
            RpcPlayForObservers(index, step, aim, targetNetId, seq);
        }

        // [서버] 주인 클라가 힘을 모으기 시작했다. 검증되면 모은 시간을 재기 시작하고 남의 화면에 모으는 연출을 보낸다
        [Command]
        private void CmdBeginCharge(byte seq, int index)
        {
            PullProfile();
            if (_profile == null || !_profile.TryGetAction(index, out var entry) || !entry.IsCharge)
            { Reject(seq, $"모으기 행동이 아님 {index}"); return; }
            if (!IsAliveServer) { Reject(seq, "죽어 있음"); return; }
            if (!CanStart(_server, entry.Kind, Time.time, _profile.ServerTolerance)) { Reject(seq, "서버에서 아직 행동 중 (모으기)"); return; }
            if (!ReadyFor(_serverReadyAt, entry, 0, Time.time + _profile.ServerTolerance)) { Reject(seq, "쿨타임 중 (모으기)"); return; }

            Stop(_server); // 다음 행동 가능 구간에서 모으기로 넘어왔으면 하던 행동은 끝
            _serverChargeIndex = index;
            _serverChargeStartedAt = Time.time;
            RpcChargeBegan(index);
        }

        // [서버] 거부 사유를 남기고 주인에게 알린다
        [Server]
        private void Reject(byte seq, string reason)
        {
            Debug.LogWarning($"[ActionRunner] 거부: {name} — {reason}");
            TargetReject(seq);
        }

        // [서버] AI가 행동 번호 index를 시작한다. 지금 시작할 수 없으면 false
        [Server]
        public bool ServerTryStart(int index, Vector3 aimPoint, Transform preferred = null)
        {
            if (_profile == null || !_profile.TryGetAction(index, out var entry) || !IsAliveServer) return false;
            float now = Time.time;
            int step = NextStep(_serverCombo, index, entry, now);
            var skill = entry.GetStep(step);
            if (skill == null || !CanStart(_server, entry.Kind, now, 0f) || !ReadyFor(_serverReadyAt, entry, step, now)) return false;

            MarkUsed(_serverReadyAt, entry, step, skill, now);
            Advance(_serverCombo, index, step, entry, skill, now);
            byte seed = ++_serverSeed;
            StartServer(skill, entry.Kind, aimPoint, preferred, seed);
            var preferredId = preferred != null ? preferred.GetComponentInParent<NetworkIdentity>() : null;
            RpcPlayForAll(index, step, aimPoint, preferredId != null ? preferredId.netId : 0, seed);
            return true;
        }

        // [서버] 판정 타임라인을 돌린다. 서버가 애니메이터 권한자(몬스터·컴패니언)면 애니도 여기서 건다
        [Server]
        // seed: 모든 화면이 같은 값을 뽑는 씨앗 번호 (SkillContext.Seed)
        private void StartServer(SkillDefinition skill, ActionKind kind, Vector3 aim, Transform preferred, byte seed = 0)
        {
            _serverChargeIndex = -1; // 어떤 행동이든 시작하면 모으기는 끝 (발동·구르기 취소·피격 반응)
            var ct = Begin(_server, skill, kind, 0, aim);
            bool findTargets = kind != ActionKind.Reaction; // 피격 반응은 아무도 때리지 않는다
            var ctx = BuildServerContext(aim, preferred, findTargets, skill);
            ctx.Seed = seed;
            PlaySafe(skill, ctx, ClipFilter.GameplayOnly, ct).Forget();

            if (ServerDrivesAnimation)
            {
                var animCtx = BuildServerAnimationContext(aim);
                animCtx.Seed = seed;
                PlayClipsSafe(AnimClipsOf(skill), animCtx, ct).Forget();
            }
        }

        // [서버] 이 캐릭터가 죽었다 → 서버 행동을 멈추고 모든 화면의 행동도 끊는다
        [Server]
        private void HandleServerDied() => ServerInterrupt();

        // [서버] 지금 하던 행동(모으기 포함)을 끊고 모든 화면의 행동도 끊는다 (사망, 보스 페이즈 전환 2026-12-12 5단계)
        [Server]
        public void ServerInterrupt()
        {
            _serverChargeIndex = -1;
            Stop(_server);
            RpcInterrupt();
        }

        #endregion

        #region 서버: 피격 반응 (IHitReceiver)

        // [서버] EffectClip이 피해를 준 직후 부른다. 최종 피격 단계를 정하고 반응을 퍼뜨린다
        void IHitReceiver.ReceiveHit(HitLevel level, float poiseDamage, GameObject attacker)
        {
            LastHitResult = HitLevel.None;
            if (!isServer || _profile == null || !IsAliveServer) return;
            float now = Time.time;
            if (IsInWindow<InvincibleClip>(_server, now) || IsChargeInvincible(now)) return;

            // ① 버티는 힘을 깎는다. 바닥나면 한 단계 세게 반응하고 다시 채운다
            RegenPoise(now);
            _poise -= poiseDamage;
            _lastHitAt = now;
            HitLevel result = level;
            if (_poise <= 0f)
            {
                result = Escalate(level);
                _poise = _profile.MaxPoise;
            }

            // ② 비틀거린 직후 면역 시간이면 흔들림까지만 (무한 경직 차단)
            if (now < _immuneUntil && result > HitLevel.Flinch) result = HitLevel.Flinch;

            // ③ 안 끊김 구간이 버틸 수 있는 단계면 흔들림으로 낮춘다
            if (result > HitLevel.Flinch && TryGetSuperArmor(_server, now, out var resist) && result <= resist)
                result = HitLevel.Flinch;
            if (result > HitLevel.Flinch && TryGetChargeArmor(now, out var chargeResist) && result <= chargeResist)
                result = HitLevel.Flinch;

            LastHitResult = result;
            ApplyServerReaction(result);
        }

        // 마지막 ReceiveHit이 정한 최종 피격 단계 (타격감이 세기를 정할 때 읽는다)
        public HitLevel LastHitResult { get; private set; }

        // [서버] 타격감 재료를 맞은 쪽 모든 화면에 보낸다 (6단계)
        [Server]
        public void ServerShowHit(Feel.HitFeedbackData data) => RpcShowHit(data);

        // [모든 화면] 번쩍임·멈칫·흔들림·숫자·전용 이펙트를 각자 재생한다
        [ClientRpc]
        private void RpcShowHit(Feel.HitFeedbackData data) => Feel.HitFeelPlayer.Play(data, this);

        // [서버] 최종 피격 단계에 맞는 반응을 실행하고 모든 화면에 알린다
        [Server]
        private void ApplyServerReaction(HitLevel result)
        {
            switch (result)
            {
                case HitLevel.None:
                    return; // 번쩍임·피해 숫자는 6단계(타격감)
                case HitLevel.Flinch:
                    RpcFlinch();
                    return;
            }

            var reaction = _profile.GetReaction(result);
            if (reaction == null)
            {
                // 반응 스킬이 없으면 행동(모으기 포함)만 끊는다
                _serverChargeIndex = -1;
                Stop(_server);
                _immuneUntil = Time.time + _profile.ImmunityAfterStagger;
                RpcInterrupt();
                return;
            }

            StartServer(reaction, ActionKind.Reaction, transform.position, null);
            _immuneUntil = Time.time + reaction.ActionLength + _profile.ImmunityAfterStagger;
            RpcReaction(result);
        }

        // [서버] 마지막 피격 뒤 대기 시간이 지났으면 그만큼 버티는 힘을 채운다 (맞을 때 몰아서 계산)
        [Server]
        private void RegenPoise(float now)
        {
            float idle = now - _lastHitAt - _profile.PoiseRegenDelay;
            if (idle > 0f) _poise = Mathf.Min(_profile.MaxPoise, _poise + idle * _profile.PoiseRegenPerSecond);
        }

        // 한 단계 세게 (넘어짐이 최대)
        private static HitLevel Escalate(HitLevel level) =>
            level >= HitLevel.Knockdown ? HitLevel.Knockdown : (HitLevel)((int)level + 1);

        // [서버] Health가 피해를 깎기 전에 묻는다: 무적 구간이면 막는다
        bool IDamageFilter.BlocksDamage(GameObject attacker) =>
            isServer && (IsInWindow<InvincibleClip>(_server, Time.time) || IsChargeInvincible(Time.time));

        #endregion

        #region 각 화면: 연출

        // [남의 화면] 주인이 시작한 행동을 따라 재생한다 (주인은 이미 예측 실행 중이라 제외)
        [ClientRpc(includeOwner = false)]
        private void RpcPlayForObservers(int index, int step, Vector3 aim, uint targetNetId, byte seed)
        {
            PullProfile();
            if (_profile != null && _profile.TryGetAction(index, out var entry) && entry.GetStep(step) is { } skill)
                StartLocal(skill, entry.Kind, aim, 0, FindClientTarget(targetNetId), entry.AllowMove, seed);
        }

        // [모든 화면] 서버가 시작한 행동(AI)을 재생한다
        [ClientRpc]
        private void RpcPlayForAll(int index, int step, Vector3 aim, uint targetNetId, byte seed)
        {
            PullProfile();
            if (_profile != null && _profile.TryGetAction(index, out var entry) && entry.GetStep(step) is { } skill)
                StartLocal(skill, entry.Kind, aim, 0, FindClientTarget(targetNetId), entry.AllowMove, seed);
        }

        // [모든 화면] 비틀거림·넘어짐: 하던 행동(주인의 예측 행동 포함)을 끊고 반응 스킬을 재생한다
        [ClientRpc]
        private void RpcReaction(HitLevel level)
        {
            PullProfile();
            _bufferedIndex = -1;
            var reaction = _profile != null ? _profile.GetReaction(level) : null;
            if (reaction == null) { InterruptLocal(); return; }
            StartLocal(reaction, ActionKind.Reaction, transform.position, 0, null, false);
        }

        // [모든 화면] 흔들림: 행동은 그대로 두고 흔들림 연출만 얹는다
        [ClientRpc]
        private void RpcFlinch()
        {
            Flinched?.Invoke();
            if (_localCharge.Active) return; // 흔들림 애니가 모으는 자세를 풀어 버린다 — 모으는 중엔 자세를 지킨다
            var flinch = _profile != null ? _profile.Flinch : null;
            if (flinch != null)
                PlaySafe(flinch, BuildCosmeticContext(transform.position), ClipFilter.CosmeticOnly, destroyCancellationToken).Forget();
        }

        // [모든 화면] 행동을 끊기만 한다 (사망·반응 스킬 없음)
        [ClientRpc]
        private void RpcInterrupt()
        {
            _bufferedIndex = -1;
            InterruptLocal();
        }

        // [남의 화면] 주인이 힘을 모으기 시작했다 → 모으는 연출과 단계 번쩍임을 이 화면에서도 따라 한다
        [ClientRpc(includeOwner = false)]
        private void RpcChargeBegan(int index)
        {
            PullProfile();
            if (_profile != null && _profile.TryGetAction(index, out var entry) && entry.IsCharge)
                BeginChargeLocal(index, entry, 0);
        }

        // [각 화면] 모으기를 시작한다: 하던 행동을 멈추고 모으는 연출(자세 애니·이펙트)을 튼다
        private void BeginChargeLocal(int index, ActionProfileSO.Entry entry, byte seq)
        {
            EndChargeLocal();
            Stop(_local);
            _localCharge.Active = true;
            WakeTick(); // 모으기 단계를 매 프레임 올린다
            _localCharge.Index = index;
            _localCharge.StartedAt = Time.time;
            _localCharge.Seq = seq;
            _localCharge.Level = 0;
            SetChargingAnimation(true);
            if (entry.ChargeHold != null)
            {
                _localCharge.Cts = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);
                PlaySafe(entry.ChargeHold, BuildCosmeticContext(transform.position + FlatForward() * 2f), ClipFilter.CosmeticOnly, _localCharge.Cts.Token).Forget();
            }
            ChargeLevelChanged?.Invoke(0);
        }

        // [각 화면] 모으기를 끝낸다 (발동·취소·끊김 공통). 모으는 중이 아니면 아무것도 안 함
        private void EndChargeLocal()
        {
            if (!_localCharge.Active) return;
            _localCharge.Active = false;
            SetChargingAnimation(false);
            StopChargeCts();
            ChargeLevelChanged?.Invoke(-1);
        }

        // [애니 권한자] '모으기 끝남' 값을 애니메이터에 알린다. 이 값을 보는 자세(무기 치켜들기)는 값이 켜지면 평소 자세로 돌아온다.
        // 값이 없는 애니메이터(몬스터 등)는 아무것도 안 한다
        private void SetChargingAnimation(bool charging)
        {
            if (_animator == null || (_networkAnimator != null && !(_networkAnimator.clientAuthority && isOwned))) return;
            foreach (var p in _animator.parameters)
                if (p.nameHash == ChargeEndedParam) { _animator.SetBool(ChargeEndedParam, !charging); return; }
        }

        // 모으는 연출을 멈춘다
        private void StopChargeCts()
        {
            if (_localCharge.Cts == null) return;
            _localCharge.Cts.Cancel();
            _localCharge.Cts.Dispose();
            _localCharge.Cts = null;
        }

        // [각 화면] 화면 행동(모으기 포함)을 끊고 알린다
        private void InterruptLocal()
        {
            EndChargeLocal();
            if (_local.Skill == null) return;
            Stop(_local);
            LocalActionStopped?.Invoke();
        }

        // [각 화면] 목록의 행동을 연출한다 (걸을 수 있는지는 목록 칸이 정한다)
        private void StartLocal(SkillDefinition skill, ActionProfileSO.Entry entry, Vector3 aim, byte seq, Transform target) =>
            StartLocal(skill, entry.Kind, aim, seq, target, entry.AllowMove);

        // [각 화면] 연출 타임라인(이펙트·사운드·애니, 소환물의 보여주기)을 재생한다
        // seed: 씨앗 번호. 음수면 요청 번호(seq)를 쓴다 — 주인 화면은 요청 번호가 곧 서버·남의 화면에 가는 씨앗
        private void StartLocal(SkillDefinition skill, ActionKind kind, Vector3 aim, byte seq, Transform target, bool allowMove, int seed = -1)
        {
            EndChargeLocal(); // 모으던 중이면 발동(또는 구르기·피격 반응)으로 끝난다
            var ct = Begin(_local, skill, kind, seq, aim);
            _local.AllowMove = allowMove;
            var ctx = BuildCosmeticContext(aim, target, SkillAim.HitRadius(skill, _profile != null ? _profile.CastRadius : 0f));
            ctx.Seed = seed >= 0 ? seed : seq;
            if (!TryGetComponent(out ILocalVisibility visibility) || visibility.IsVisibleHere)
                PlaySafe(skill, ctx, ClipFilter.CosmeticOnly, ct).Forget();
            LocalActionStarted?.Invoke(skill, kind);
        }

        // [각 화면] 네트워크 번호로 이 화면의 타겟을 찾는다 (없거나 0이면 null)
        private static Transform FindClientTarget(uint netId) =>
            netId != 0 && NetworkClient.spawned.TryGetValue(netId, out var identity) ? identity.transform : null;

        #endregion

        // [서버] 소환체가 맞았다 → 모든 화면에서 그 소환체 클립의 '타격 시 타임라인' 연출(VFX·SFX)을 맞은 자리에 재생한다 (2026-12-11 F3).
        // 각 화면 화살은 몬스터 콜라이더가 없어 스스로 맞았는지 모르므로, 맞은 지점은 서버가 알려 준다.
        // next: 튕겨 갈 다음 적(연쇄 번개, 없으면 null) — 각 화면이 맞은 자리에서 그 적에게 날아가는 물체를 보여준다
        [Server]
        public void ServerShowOnHit(ProjectileClip clip, Vector3 hitPoint, Transform target, Transform next = null)
        {
            if (!TryLocateClip(clip, out int index, out int step, out int clipIndex)) return;
            RpcShowOnHit(index, step, clipIndex, hitPoint, NetIdOf(target), NetIdOf(next));
        }

        // 대상의 네트워크 번호 (없으면 0)
        private static uint NetIdOf(Transform t)
        {
            var id = t != null ? t.GetComponentInParent<NetworkIdentity>() : null;
            return id != null ? id.netId : 0;
        }

        // [각 화면] 행동 index·단계 step 스킬의 clipIndex번째 소환체 클립에서 '타격 시 타임라인' 연출만 맞은 자리에 재생한다
        [ClientRpc]
        private void RpcShowOnHit(int index, int step, int clipIndex, Vector3 hitPoint, uint targetId, uint nextId)
        {
            PullProfile();
            if (_profile == null || !_profile.TryGetAction(index, out var entry)) return;
            var skill = entry.GetStep(step);
            if (skill == null || clipIndex < 0 || clipIndex >= skill.Timeline.Count || skill.Timeline[clipIndex] is not ProjectileClip clip) return;
            var target = FindClientTarget(targetId);
            PlayOnHitCosmetic(clip, BuildCosmeticContext(hitPoint, target, clip.SweepRadius)).Forget();
            var next = FindClientTarget(nextId);
            if (next != null) clip.ShowBounce(gameObject, hitPoint, next);
        }

        // 타격 시 타임라인의 연출 클립을 재생한다 (끊김 없음 — 맞은 뒤의 일이라 시전자 행동과 무관)
        private static async UniTaskVoid PlayOnHitCosmetic(ProjectileClip clip, SkillContext ctx)
        {
            try { await SkillTimelinePlayer.Play(clip.OnHit, ctx, ClipFilter.CosmeticOnly); }
            catch (OperationCanceledException) { }
            catch (Exception e) { Debug.LogException(e); }
        }

        // clip이 이 프로필의 몇 번 행동·몇 단계 스킬의 몇 번째 클립인가 (같은 에셋을 모든 화면이 가지고 있어 번호로 주고받는다)
        private bool TryLocateClip(SkillClip clip, out int index, out int step, out int clipIndex)
        {
            index = step = clipIndex = -1;
            if (_profile == null || clip == null) return false;
            for (int i = 0; i < _profile.Actions.Count; i++)
            {
                var entry = _profile.Actions[i];
                for (int s = 0; s < entry.StepCount; s++)
                {
                    var skill = entry.GetStep(s);
                    if (skill == null) continue;
                    for (int c = 0; c < skill.Timeline.Count; c++)
                    {
                        if (!ReferenceEquals(skill.Timeline[c], clip)) continue;
                        index = i; step = s; clipIndex = c;
                        return true;
                    }
                }
            }
            return false;
        }

        #region 이동 구간 (2026-12-11 2단계)

        // [위치 권한자] 지금 행동이 이동 구간 안이면 시작할 때 정한 방향으로 몸을 민다.
        // 플레이어(NetworkTransform 주인→서버)는 주인 화면의 행동(_local)을, 몬스터(서버→클라)는 서버 행동(_server)을 본다.
        // 다른 화면은 NetworkTransform이 위치를 받아 따라가므로 움직이지 않는다.
        private void TickMovement()
        {
            Running r;
            if (OwnerMovesBody) { if (!isOwned) return; r = _local; }
            else { if (!isServer) return; r = _server; }

            if (!TryTakeMoveTime(r, Time.time, out var move, out float seconds)) return;

            var direction = move.Backward ? -r.Direction : r.Direction;
            if (move.FaceMoveDirection) transform.rotation = Quaternion.LookRotation(direction);
            var delta = direction * (move.SpeedFor(r.AimDistance) * seconds);
            if (_characterController != null && _characterController.enabled) _characterController.Move(delta);
            else transform.position += delta;
        }

        // 위치를 주인 클라가 정하는가 (NetworkTransform 방향이 주인→서버). 동기화 장치가 없으면 서버가 정한다고 본다
        private bool OwnerMovesBody => _networkTransform != null && _networkTransform.syncDirection == SyncDirection.ClientToServer;

        // 지난번 처리한 때부터 지금까지가 이동 구간과 겹치면 그 클립과 겹친 시간(초) (겹치는 게 여럿이면 앞에 있는 것).
        // '지금이 구간 안인가'로 보면 한 프레임이 구간보다 길 때 이동이 통째로 빠진다 (순간이동 0.12초, 2026-12-20)
        private static bool TryTakeMoveTime(Running r, float now, out MoveClip move, out float seconds)
        {
            move = null;
            seconds = 0f;
            if (r.Skill == null) return false;
            float from = r.MovedUntil, to = now - r.StartedAt;
            r.MovedUntil = to;
            foreach (var clip in r.Skill.Timeline)
            {
                if (clip is not MoveClip m) continue;
                float overlap = Mathf.Min(to, m.StartTime + m.Duration) - Mathf.Max(from, m.StartTime);
                if (overlap <= 0f) continue;
                move = m;
                seconds = overlap;
                return true;
            }
            return false;
        }

        // 바라보는 수평 앞쪽 (위·아래를 보고 있어도 수평으로)
        private Vector3 FlatForward()
        {
            var f = transform.forward;
            f.y = 0f;
            return f.sqrMagnitude > 0.0001f ? f.normalized : Vector3.forward;
        }

        #endregion

        #region 컨텍스트·애니메이션

        // [서버] 판정용 컨텍스트: 조준 지점 주변 후보 + 공격력(스킬의 피해 배율을 곱한다).
        // 땅 조준 스킬은 스킬의 원 크기로 후보를 찾는다 (3단계, 표시한 원 = 맞는 범위)
        private SkillContext BuildServerContext(Vector3 aim, Transform preferred, bool findTargets, SkillDefinition skill)
        {
            float radius = SkillAim.HitRadius(skill, _profile.CastRadius);
            IReadOnlyList<IDamageable> candidates = findTargets
                ? SphereAttackResolver.QueryCandidates(gameObject, aim, radius, _profile.TargetLayers, preferred)
                : Array.Empty<IDamageable>();
            var ctx = new SkillContext(gameObject, candidates, GetPower() * skill.PowerScale * AttackScale, null, _animator)
            {
                Target = preferred,
                TargetLayers = _profile.TargetLayers,
                IsJudge = true,
                Skill = skill,
            };
            ctx.SetEpicenter(aim, radius);
            return ctx; // TimeOffset 0: 새 스킬은 타임라인 시간이 그대로 실제 시간이다
        }

        // [각 화면] 연출용 컨텍스트: 피해 대상·공격력 없이 위치와 타겟(소환물 유도용)만.
        // radius: 조준 지점 원의 크기(땅 조준 스킬은 스킬의 원 — 화살비가 그 안에 떨어진다). 음수면 행동 목록 기본값
        private SkillContext BuildCosmeticContext(Vector3 aim, Transform target = null, float radius = -1f)
        {
            var ctx = new SkillContext(gameObject, Array.Empty<IDamageable>(), 0f, null, _animator)
            {
                Target = target,
                TargetLayers = _profile != null ? _profile.TargetLayers : (LayerMask)0,
            };
            ctx.SetEpicenter(aim, radius >= 0f ? radius : _profile != null ? _profile.CastRadius : 0f);
            ctx.PlayAnimation = PlayCosmeticAnimation;
            return ctx;
        }

        // [서버] 서버가 애니메이터 권한자일 때 애니 클립을 거는 컨텍스트
        private SkillContext BuildServerAnimationContext(Vector3 aim)
        {
            var ctx = new SkillContext(gameObject, Array.Empty<IDamageable>(), 0f, null, _animator);
            ctx.SetEpicenter(aim, _profile.CastRadius);
            ctx.PlayAnimation = SetTriggerFresh;
            return ctx;
        }

        // 서버가 애니메이터 권한자인가 (몬스터·컴패니언: NetworkAnimator의 Client Authority 꺼짐)
        private bool ServerDrivesAnimation => _networkAnimator != null && !_networkAnimator.clientAuthority;

        // [각 화면] 애니 클립의 트리거를 건다. 권한자 한 곳에서만 걸고 NetworkAnimator가 퍼뜨린다
        private void PlayCosmeticAnimation(string trigger)
        {
            // 동기화 장치가 없으면 화면마다 각자 건다
            if (_networkAnimator == null)
            {
                if (_animator == null) return;
                ClearPendingTriggers(trigger);
                _animator.SetTrigger(trigger);
                return;
            }
            // 주인 권한(플레이어): 주인 화면만 건다. 서버 권한(몬스터)은 StartServer가 건다
            if (_networkAnimator.clientAuthority && isOwned) SetTriggerFresh(trigger);
        }

        // [애니 권한자] 남은 트리거를 지우고 새 트리거를 건다 (동기화 장치로)
        private void SetTriggerFresh(string trigger)
        {
            ClearPendingTriggers(trigger);
            _networkAnimator.SetTrigger(trigger);
        }

        // 아직 소비되지 않고 남은 다른 트리거를 지운다 (2026-12-11 모으기 손 시험 버그).
        // 트리거는 받아 줄 전이가 없는 상태에서 걸리면 계속 남아 있다가, 나중에 엉뚱한 때 소비된다.
        // 예) 활 강공을 이전 사격 애니 도중에 떼면 '놓기' 트리거가 남음 → 다음 모으기 때 당기자마자 혼자 놓는 동작 후 Idle.
        // 새 행동의 애니가 시작되는 순간 옛 행동의 남은 요청은 무의미하므로 비운다. 실제로 남은 것만 지워 네트워크 메시지를 줄인다
        private void ClearPendingTriggers(string except)
        {
            if (_animator == null || _animator.runtimeAnimatorController == null) return;
            foreach (var p in _animator.parameters)
            {
                if (p.type != AnimatorControllerParameterType.Trigger || p.name == except || !_animator.GetBool(p.nameHash)) continue;
                if (_networkAnimator != null) _networkAnimator.ResetTrigger(p.nameHash);
                else _animator.ResetTrigger(p.nameHash);
            }
        }

        // 스킬의 애니 클립만 모은 목록 (캐시)
        private static List<SkillClip> AnimClipsOf(SkillDefinition skill)
        {
            if (AnimClipCache.TryGetValue(skill, out var list)) return list;
            list = new List<SkillClip>();
            foreach (var clip in skill.Timeline)
                if (clip is AnimClip) list.Add(clip);
            AnimClipCache[skill] = list;
            return list;
        }

        // [서버] 공격력 버프·디버프 배율 (걸린 것이 없으면 1)
        private float AttackScale => TryGetComponent(out CombatStatus status) ? status.AttackScale : 1f;

        // [서버] 공격력: 전용 공급원 → 무기 → 프로필 기본값
        private float GetPower()
        {
            if (_powerSource != null) return _powerSource.AttackPower;
            if (_weaponEquip != null)
            {
                float weapon = _weaponEquip.GetMainHandAttack();
                if (weapon > 0f) return weapon;
            }
            return _profile.BasePower;
        }

        #endregion

        #region 행동 기록 도우미

        // 살아 있는가 — 서버는 진짜 HP로
        private bool IsAliveServer => !_health.IsDead;

        // 살아 있는가 — 화면은 동기화된 생사로 (체력 동기화가 없으면 살아 있다고 본다)
        private bool IsAliveHere => _actorHealth == null || _actorHealth.IsAlive;

        // 기록을 새 행동으로 바꾸고, 그 행동을 끊을 신호를 돌려준다 (이전 행동은 끊긴다)
        // aim: 조준 지점. 지금 위치에서 그쪽으로 가는 수평 방향을 기억한다 (같은 위치면 바라보는 앞쪽)
        private CancellationToken Begin(Running r, SkillDefinition skill, ActionKind kind, byte seq, Vector3 aim)
        {
            Stop(r);
            r.Skill = skill;
            r.Kind = kind;
            r.StartedAt = Time.time;
            r.MovedUntil = 0f;
            r.EndsAt = Time.time + skill.ActionLength;
            r.Seq = seq;
            r.UsedKey = null;
            var flat = aim - transform.position;
            flat.y = 0f;
            r.Direction = flat.sqrMagnitude > 0.0001f ? flat.normalized : FlatForward();
            r.AimDistance = flat.magnitude;
            r.Cts = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);
            WakeTick(); // 행동 중 이동 구간을 매 프레임 처리한다
            return r.Cts.Token;
        }

        // 기록을 비우고 남은 클립을 멈춘다
        private static void Stop(Running r)
        {
            if (r.Cts != null)
            {
                r.Cts.Cancel();
                r.Cts.Dispose();
                r.Cts = null;
            }
            if (r.Skill != null) r.EndsAt = Mathf.Min(r.EndsAt, Time.time); // 끊겼으면 지금 끝난 것
            r.Skill = null;
        }

        // [주인] 행동 index의 남은 쿨타임(초, 준비됐으면 0) — 조준 표시가 회색+남은 시간을 그리는 데 쓴다 (2026-12-11 결정 S3-16)
        public float LocalCooldownRemaining(int index)
        {
            if (_profile == null || !_profile.TryGetAction(index, out var entry)) return 0f;
            var key = entry.CooldownKey;
            return key != null && _localReadyAt.TryGetValue(key, out var t) ? Mathf.Max(0f, t - Time.time) : 0f;
        }

        // 시각 at에 열쇠 key의 쿨타임이 끝나 있는가 (한 번도 안 쓴 것은 준비됨)
        private static bool IsReady(Dictionary<SlotSkill, float> readyAt, SlotSkill key, float at) =>
            key == null || !readyAt.TryGetValue(key, out var t) || at >= t;

        // entry의 step단계를 시각 at에 시작해도 되는가. 콤보 도중 단계는 쿨타임을 보지 않는다 (콤보 쿨타임은 마지막 단계 뒤)
        private static bool ReadyFor(Dictionary<SlotSkill, float> readyAt, ActionProfileSO.Entry entry, int step, float at) =>
            step > 0 || IsReady(readyAt, entry.CooldownKey, at);

        // 쿨타임을 건다: 단일 스킬(모으기 포함 — 어느 단계로 쏴도 기본 스킬의 쿨타임)은 시작할 때, 콤보는 마지막 단계를 시작할 때.
        // 건 열쇠를 돌려준다 (안 걸었으면 null)
        private static SlotSkill MarkUsed(Dictionary<SlotSkill, float> readyAt, ActionProfileSO.Entry entry, int step, SkillDefinition skill, float now)
        {
            if (!entry.IsCombo) { var key = entry.Skill != null ? entry.Skill : skill; readyAt[key] = now + key.Cooldown; return key; }
            if (step != entry.StepCount - 1) return null;
            readyAt[entry.Combo] = now + entry.Combo.Cooldown;
            return entry.Combo;
        }

        // 이번에 누른 행동 index가 콤보면 몇 번째 단계인가.
        // 같은 콤보의 이전 단계가 끝난 뒤 ComboWindow 안이면 다음 단계, 아니면(늦었거나 다른 행동 뒤) 1단계부터
        private static int NextStep(ComboCursor cursor, int index, ActionProfileSO.Entry entry, float now)
        {
            if (!entry.IsCombo) return 0;
            bool continues = cursor.Index == index && now <= cursor.ExpireAt && cursor.Step + 1 < entry.StepCount;
            return continues ? cursor.Step + 1 : 0;
        }

        // 콤보 진행을 기록한다. 마지막 단계였거나 콤보가 아니면 지운다 (다음 입력은 1단계부터)
        private static void Advance(ComboCursor cursor, int index, int step, ActionProfileSO.Entry entry, SkillDefinition skill, float now)
        {
            if (!entry.IsCombo || step >= entry.StepCount - 1) { cursor.Reset(); return; }
            cursor.Index = index;
            cursor.Step = step;
            cursor.ExpireAt = now + skill.ActionLength + entry.ComboWindow;
        }

        // 행동이 아직 끝나지 않았는가 (스킬 전체 길이 기준)
        private static bool IsRunning(Running r, float now) =>
            r.Skill != null && now - r.StartedAt < r.Skill.ActionLength;

        // kind 행동을 지금 시작해도 되는가.
        // 쉬는 중이거나, 곧 끝나거나, 다음 행동 가능 구간 안이면 된다.
        // tolerance: 서버는 클라보다 늦게 시작했으니 그만큼 앞당겨 본다
        private static bool CanStart(Running r, ActionKind kind, float now, float tolerance)
        {
            if (r.Skill == null) return true;
            float t = now - r.StartedAt + tolerance;
            if (t >= r.Skill.ActionLength) return true;
            foreach (var clip in r.Skill.Timeline)
                if (clip is CancelWindowClip window && window.Contains(t) && window.Allows(kind)) return true;
            return false;
        }

        // 지금 T 종류 구간 안인가
        private static bool IsInWindow<T>(Running r, float now) where T : WindowClip
        {
            if (!IsRunning(r, now)) return false;
            float t = now - r.StartedAt;
            foreach (var clip in r.Skill.Timeline)
                if (clip is T window && window.Contains(t)) return true;
            return false;
        }

        // [서버] 모으는 중이고 모으는 자세에 '무적'이 있으면 true.
        // 안 끊김처럼 길이는 보지 않는다 — 누르고 있는 동안 계속 무적이다
        private bool IsChargeInvincible(float now)
        {
            if (_serverChargeIndex < 0 || _profile == null || !_profile.TryGetAction(_serverChargeIndex, out var entry) || entry.ChargeHold == null) return false;
            float t = now - _serverChargeStartedAt;
            foreach (var clip in entry.ChargeHold.Timeline)
                if (clip is InvincibleClip invincible && t >= invincible.StartTime) return true;
            return false;
        }

        // [서버] 모으는 중이고 모으는 자세에 '안 끊김'이 있으면 그 버틸 단계를 돌려준다.
        // 모으기는 뗄 때까지 끝이 없어서 길이는 보지 않고 시작 시각부터 계속 버틴다
        private bool TryGetChargeArmor(float now, out HitLevel resist)
        {
            resist = HitLevel.None;
            if (_serverChargeIndex < 0 || !_profile.TryGetAction(_serverChargeIndex, out var entry) || entry.ChargeHold == null) return false;
            float t = now - _serverChargeStartedAt;
            bool found = false;
            foreach (var clip in entry.ChargeHold.Timeline)
            {
                if (clip is SuperArmorClip armor && t >= armor.StartTime)
                {
                    found = true;
                    if (armor.ResistUpTo > resist) resist = armor.ResistUpTo;
                }
            }
            return found;
        }

        // 지금 안 끊김 구간이면, 겹친 구간 중 가장 센 버틸 단계를 돌려준다
        private static bool TryGetSuperArmor(Running r, float now, out HitLevel resist)
        {
            resist = HitLevel.None;
            if (!IsRunning(r, now)) return false;
            float t = now - r.StartedAt;
            bool found = false;
            foreach (var clip in r.Skill.Timeline)
            {
                if (clip is SuperArmorClip armor && armor.Contains(t))
                {
                    found = true;
                    if (armor.ResistUpTo > resist) resist = armor.ResistUpTo;
                }
            }
            return found;
        }

        // 스킬을 재생한다. 끊기면 조용히 끝내고, 그 밖의 예외는 로그로 남긴다
        private static async UniTaskVoid PlaySafe(SkillDefinition skill, SkillContext ctx, ClipFilter filter, CancellationToken ct)
        {
            try { await skill.Play(ctx, filter, ct); }
            catch (OperationCanceledException) { }
            catch (Exception e) { Debug.LogException(e); }
        }

        // 클립 목록만 재생한다 (서버 권한 애니메이션)
        private static async UniTaskVoid PlayClipsSafe(IReadOnlyList<SkillClip> clips, SkillContext ctx, CancellationToken ct)
        {
            try { await SkillTimelinePlayer.Play(clips, ctx, ClipFilter.All, ct); }
            catch (OperationCanceledException) { }
            catch (Exception e) { Debug.LogException(e); }
        }

        #endregion
    }
}
