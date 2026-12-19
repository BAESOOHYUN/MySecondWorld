using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Mirror;
using UnityEngine;
using UnityEngine.Animations;

namespace MySecondWorld.Combat
{
    // 타겟 선택 (2026-12-11 전투 개편 2단계, 결정 D7·S2-12~15). 주인 화면에서만 돈다 — 고른 결과는 행동 요청의 targetNetId로 서버에 간다.
    //   자동: 고정한 타겟이 없으면 매 순간 '가까운 적 + 바라보는 쪽 가산점'으로 하나를 고른다 (범위 = ActionProfileSO.AutoTargetRange)
    //   고정: 적을 탭(클릭)하면 그 적으로 고정, 다른 적을 탭하면 그 적으로 바뀐다, 고정한 적을 다시 탭하면 풀려 자동으로 돌아간다. 죽거나 LockBreakRange보다 멀어지면 자동 해제
    //   전환: CycleNext()로 범위 안 적을 가까운 순서대로 돌아가며 고정 (PC Tab)
    //   표시: 자동 대상은 발밑 원 하나, 고정 대상은 원 두 개
    //   잔상: 탭·Tab으로 대상을 바꾸면 공격은 새 대상에 바로 가고, 바뀌기 전 대상의 원은 잠깐 남았다가 흐려지며 사라진다 (2026-12-11 사용자 요청)
    // 입력(마우스·터치·키)은 모른다 — 입력 쪽이 LockOn·CycleNext를 부른다.
    // 매 프레임 도는 코드 없음 (2026-12-19 사용자 결정: "매 프레임 모든 캐릭터가 할 일이 아닌데 Update를 쓰고 있다"):
    //   판단(고정 유효성·자동 선택)은 내 캐릭터에서만 _autoInterval마다 한 번, 원이 대상을 따라가는 일은 PositionConstraint(엔진)가 한다.
    [RequireComponent(typeof(ActionRunner))]
    public class CombatTargeting : NetworkBehaviour
    {
        [Tooltip("바라보는 쪽의 적을 먼저 잡게 합니다. 앞의 적은 이만큼 가깝게, 뒤의 적은 이만큼 멀게 칩니다(m)")]
        [Min(0f)] [SerializeField] private float _frontBonus = 2f;
        [Tooltip("몇 초마다 타겟을 다시 고를지")]
        [Min(0f)] [SerializeField] private float _autoInterval = 0.1f;
        [Tooltip("지금 잡은 적을 조금 더 붙들어 둡니다(m). 두 적 사이에서 왔다 갔다 하지 않게")]
        [Min(0f)] [SerializeField] private float _autoSwitchBias = 0.5f;
        [Tooltip("타겟 발밑 원의 재질. 비워도 됩니다")]
        [SerializeField] private Material _ringMaterial;
        [SerializeField] private Color _autoColor = new(1f, 1f, 1f, 0.55f);
        [SerializeField] private Color _lockColor = new(1f, 0.35f, 0.2f, 0.95f);
        [Tooltip("타겟을 바꾸면 이전 원이 흐려지며 남는 시간(초). 0이면 바로 사라집니다")]
        [Min(0f)] [SerializeField] private float _previousRingLinger = 0.4f;

        private ActionRunner _runner;
        private Transform _locked;
        private Transform _auto;
        private TargetRing _ring;
        private TargetRing _previousRing;
        private Transform _shownTarget;           // 원이 지금 붙어 있는 대상 (바뀔 때만 원을 다시 붙이려고 기억)
        private bool _shownLocked;                // 그때의 고정 여부
        private CancellationTokenSource _fadeCts; // 흐려지는 연출을 새로 시작할 때 이전 연출을 멈추는 손잡이
        private readonly List<Transform> _cycleBuffer = new();

        // 지금 공격할 대상 (고정 우선, 없으면 자동). 없으면 null
        public Transform Current => _locked != null ? _locked : _auto;

        // 지금 대상이 직접 고정한 것인가
        public bool IsLocked => _locked != null;

        // 지금 대상의 네트워크 번호 (행동 요청에 실어 보낸다). 없으면 0
        public uint CurrentNetId
        {
            get
            {
                var t = Current;
                var id = t != null ? t.GetComponentInParent<NetworkIdentity>() : null;
                return id != null ? id.netId : 0;
            }
        }

        // 내 캐릭터의 타겟 선택 (타겟 표시 UI가 본다, 2026-12-13 본게임 교체)
        public static CombatTargeting Local { get; private set; }

        // Domain Reload OFF — 지난 플레이의 참조를 비운다
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { Local = null; LocalTargetChanged = null; }

        // [주인 클라] 내 캐릭터의 대상이 바뀌었다 (null = 대상 없음). 타겟 표시 UI가 매 프레임 묻지 않고 이걸 듣는다 (2026-12-19)
        public static event System.Action<Transform> LocalTargetChanged;

        private readonly List<Transform> _candidates = new();

        // 같은 오브젝트의 행동 실행기(프로필의 범위·레이어를 읽는다)를 찾는다
        private void Awake() => _runner = GetComponent<ActionRunner>();

        // [주인 클라] 내 캐릭터가 생기면 발밑 원을 준비한다
        public override void OnStartLocalPlayer()
        {
            Local = this;
            _ring = new TargetRing(_ringMaterial);
            _previousRing = new TargetRing(_ringMaterial);
            TickLoopAsync(destroyCancellationToken).Forget(); // 내 캐릭터일 때만 판단 반복을 시작한다 (남의 캐릭터에서는 아무것도 안 돈다)
        }

        // 사라질 때 발밑 원도 지운다
        private void OnDestroy()
        {
            if (Local == this) Local = null;
            _fadeCts?.Cancel();
            _fadeCts?.Dispose();
            _ring?.Dispose();
            _previousRing?.Dispose();
        }

        // 캐릭터가 사라질 때까지 _autoInterval초마다 Tick을 부른다
        private async UniTaskVoid TickLoopAsync(CancellationToken ct)
        {
            while (true)
            {
                Tick();
                if (await UniTask.Delay(System.TimeSpan.FromSeconds(_autoInterval), cancellationToken: ct)
                        .SuppressCancellationThrow()) return;
            }
        }

        // 고정이 아직 유효한지 보고, 자동 대상을 고르고, 원을 맞춘다 (예전 Update가 매 프레임 하던 판단)
        private void Tick()
        {
            if (_runner.Profile == null) return;
            if (_locked != null && !IsValid(_locked, _runner.Profile.LockBreakRange)) _locked = null;
            _auto = _locked != null ? null : PickAuto();
            RefreshRing();
        }

        // 원을 지금 대상에 맞춘다. 대상과 고정 여부가 그대로면 아무것도 안 한다
        private void RefreshRing()
        {
            if (_ring == null) return;
            var target = Current;
            if (target == _shownTarget && IsLocked == _shownLocked) return;
            bool targetChanged = target != _shownTarget;
            _shownTarget = target;
            _shownLocked = IsLocked;
            if (targetChanged && Local == this) LocalTargetChanged?.Invoke(target);
            if (target == null) _ring.Hide();
            else _ring.Follow(target, IsLocked, IsLocked ? _lockColor : _autoColor);
        }

        // 직접 대상을 바꾸기 직전에 부른다: 지금 대상의 원을 '바뀌기 전 원'으로 넘겨 잠깐 흐리게 남긴다
        private void RememberPrevious(Transform next)
        {
            var current = Current;
            if (_previousRing == null || current == null || current == next || _previousRingLinger <= 0f) return;
            _fadeCts?.Cancel();
            _fadeCts?.Dispose();
            _fadeCts = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);
            FadePreviousAsync(current, IsLocked, _fadeCts.Token).Forget();
        }

        // 바뀌기 전 대상의 원을 _previousRingLinger초 동안 흐리게 하다가 숨긴다. 이 짧은 동안만 프레임마다 돈다
        private async UniTaskVoid FadePreviousAsync(Transform previous, bool wasLocked, CancellationToken ct)
        {
            var baseColor = wasLocked ? _lockColor : _autoColor;
            _previousRing.Follow(previous, wasLocked, baseColor);
            for (float t = 0f; t < _previousRingLinger; t += Time.deltaTime)
            {
                if (previous == null || !previous.gameObject.activeInHierarchy || previous == Current) break;
                var c = baseColor;
                c.a *= 1f - t / _previousRingLinger;
                _previousRing.SetColor(c);
                if (await UniTask.NextFrame(ct).SuppressCancellationThrow()) return;
            }
            _previousRing.Hide();
        }

        // [주인 클라] 적을 탭했다: 고정한 그 적이면 풀어서 자동 선택으로, 아니면 그 적으로 고정(다른 적이면 바꾸기). 적이 아니면 무시
        // 2026-12-11 사용자 요청: 다른 적 탭 = 바로 바꾸기, 고정한 적 다시 탭 = 해제
        public void LockOn(Transform tapped)
        {
            var target = ResolveTarget(tapped);
            if (target == null) return;
            if (target == _locked) _locked = null;
            else
            {
                RememberPrevious(target);
                _locked = target;
            }
            Tick(); // 다음 반복을 기다리지 않고 바로 원을 바꾼다
        }

        // [주인 클라] 범위 안 적을 가까운 순서로 돌아가며 고정한다 (지금 대상의 다음, 끝이면 처음)
        public void CycleNext()
        {
            var profile = _runner.Profile;
            if (profile == null) return;

            _cycleBuffer.Clear();
            CollectCandidates(profile.AutoTargetRange, _cycleBuffer);
            if (_cycleBuffer.Count == 0) return;

            _cycleBuffer.Sort((a, b) => SqrDistance(a).CompareTo(SqrDistance(b)));
            int i = _cycleBuffer.IndexOf(Current);
            var next = _cycleBuffer[(i + 1) % _cycleBuffer.Count];
            RememberPrevious(next);
            _locked = next;
            Tick(); // 다음 반복을 기다리지 않고 바로 원을 바꾼다
        }

        // 이미 잡은 대상(자동·고정 모두)을 놓는 거리 = 고정 해제 거리. 2026-12-11 사용자: "이미 잡은 적은 10m까지"
        private float KeepRange => Mathf.Max(_runner.Profile.AutoTargetRange, _runner.Profile.LockBreakRange);

        // 고정을 푼다 (자동 선택으로 돌아감)
        public void ClearLock()
        {
            _locked = null;
            Tick(); // 자동 선택으로 바로 돌아가 원도 바꾼다
        }

        // 범위 안 적 중 점수가 가장 좋은 것: 거리 - 정면 가산점 × (바라보는 방향과의 각도 코사인)
        // 깜빡임 방지 (2026-12-11 손 시험: 6m 경계에서 원이 반짝임):
        //   새 대상은 '중심'이 범위(6m) 안일 때만, 이미 잡은 대상은 고정 해제 거리(10m)까지 유지 + 점수 이점.
        //   예전엔 고를 땐 몸 가장자리 기준(OverlapSphere), 매 프레임 확인은 중심 기준이라 경계에서 골랐다 놓았다를 반복했다.
        private Transform PickAuto()
        {
            var profile = _runner.Profile;
            float range = profile.AutoTargetRange;
            float keepRange = KeepRange;
            Transform best = null;
            float bestScore = float.MaxValue;
            var forward = transform.forward;
            _candidates.Clear();
            CollectCandidates(keepRange, _candidates);
            foreach (var candidate in _candidates)
            {
                bool isCurrent = candidate == _auto;
                var to = candidate.position - transform.position;
                to.y = 0f;
                float dist = to.magnitude;
                if (dist > (isCurrent ? keepRange : range)) continue;
                float facing = dist > 0.01f ? Vector3.Dot(forward, to / dist) : 1f;
                float score = dist - _frontBonus * facing - (isCurrent ? _autoSwitchBias : 0f);
                if (score < bestScore) { bestScore = score; best = candidate; }
            }
            return best;
        }

        // radius 안의 적을 모은다. 서버가 아닌 화면의 몬스터 사본에는 몸통 콜라이더가 없어
        // 물리 검색에 안 잡히므로, 화면에 있는 몬스터 명단에서도 더한다
        private void CollectCandidates(float radius, List<Transform> results)
        {
            var layers = _runner.Profile.TargetLayers;
            foreach (var d in SphereAttackResolver.QueryCandidates(gameObject, transform.position, radius, layers))
                if (d is Component c) results.Add(c.transform);

            foreach (var monster in Monster.MonsterHealth.ActiveOnClient)
            {
                if (monster == null || !monster.IsAlive || !monster.gameObject.activeInHierarchy) continue;
                var t = monster.transform;
                if (((1 << monster.gameObject.layer) & layers.value) == 0 || results.Contains(t)) continue;
                if (SqrDistance(t) <= radius * radius) results.Add(t);
            }
        }

        // 아직 공격할 수 있는 대상인가 (살아 있고 range 안)
        private bool IsValid(Transform t, float range)
        {
            if (t == null || !t.gameObject.activeInHierarchy) return false;
            if (SqrDistance(t) > range * range) return false;
            var view = t.GetComponent<NetworkActorHealth>();
            if (view != null) return view.IsAlive; // 서버가 동기화한 생사
            return !t.TryGetComponent(out IDamageable d) || (!d.IsDead && d.IsTargetable);
        }

        // 탭한 콜라이더에서 적 본체(IDamageable이 붙은 곳)를 찾는다. 적 레이어·진영이 아니면 null
        private Transform ResolveTarget(Transform tapped)
        {
            if (tapped == null) return null;
            var d = tapped.GetComponentInParent<IDamageable>();
            if (d is not Component c || c.gameObject == gameObject) return null;
            if (((1 << c.gameObject.layer) & _runner.Profile.TargetLayers.value) == 0) return null;
            return IsValid(c.transform, _runner.Profile.LockBreakRange) ? c.transform : null;
        }

        // 내 위치와의 수평 거리 제곱
        private float SqrDistance(Transform t)
        {
            var d = t.position - transform.position;
            d.y = 0f;
            return d.sqrMagnitude;
        }

        // 발밑 원 표시: 선(LineRenderer) 두 개. 자동이면 하나만, 고정이면 둘 다 켠다.
        // 대상의 자식으로 붙이지 않는다 — 대상이 풀로 돌아가거나 사라져도 원이 같이 끌려가거나 파괴되지 않게.
        // 대신 PositionConstraint(Unity 내장 부품)가 대상 위치를 따라간다 — 스크립트의 매 프레임 코드 없이 엔진이 처리.
        // DontDestroyOnLoad: 원을 만든 씬이 포탈 이동으로 내려가도 원이 파괴되지 않게 (2026-12-19 MissingReferenceException 999+ 수정)
        private sealed class TargetRing : System.IDisposable
        {
            private const int Segments = 48;
            private readonly GameObject _root;
            private readonly LineRenderer _inner;
            private readonly LineRenderer _outer;
            private readonly PositionConstraint _follow; // 대상 위치를 엔진이 대신 따라가게 하는 부품
            private float _radius;                       // 지금 대상에 맞춘 원 반지름 (색만 바꿀 때 다시 씀)
            private bool _locked;                        // 지금 바깥 원(고정 표시)을 켰는지

            // 원 두 개와 따라가기 부품을 미리 만들어 둔다
            public TargetRing(Material material)
            {
                _root = new GameObject("[TargetRing]");
                Object.DontDestroyOnLoad(_root);
                var mat = material != null ? material : new Material(Shader.Find("Sprites/Default"));
                _inner = MakeCircle("Inner", mat, 0.06f);
                _outer = MakeCircle("Outer", mat, 0.04f);
                _follow = _root.AddComponent<PositionConstraint>();
                _follow.AddSource(new ConstraintSource { weight = 1f }); // 따라갈 대상 칸 하나 (나중엔 대상만 갈아 끼움)
                _follow.translationOffset = Vector3.up * 0.05f;          // 발밑보다 살짝 위 (땅에 묻히지 않게)
                _follow.locked = true;                                   // 위 오프셋을 그대로 쓰게 고정
                _root.SetActive(false);
            }

            // 대상 발밑에 원을 붙인다. 대상이나 고정 여부가 바뀔 때만 부른다 (매 프레임 아님)
            public void Follow(Transform target, bool locked, Color color)
            {
                if (_root == null) return;
                _follow.SetSource(0, new ConstraintSource { sourceTransform = target, weight = 1f });
                _follow.constraintActive = true;
                _root.transform.position = target.position + _follow.translationOffset; // 첫 프레임에 옛 자리에서 번쩍이지 않게 바로 옮긴다
                _radius = RadiusOf(target);
                _locked = locked;
                SetColor(color);
                _root.SetActive(true);
            }

            // 원을 숨기고 따라가기를 멈춘다
            public void Hide()
            {
                if (_root == null) return;
                _follow.constraintActive = false;
                _follow.SetSource(0, new ConstraintSource { weight = 1f }); // 지난 대상 참조를 비운다
                _root.SetActive(false);
            }

            // 색만 바꿔 다시 그린다 (흐려지는 연출에 쓴다)
            public void SetColor(Color color)
            {
                if (_root == null) return;
                SetCircle(_inner, _radius, color);
                _outer.gameObject.SetActive(_locked);
                if (_locked) SetCircle(_outer, _radius + 0.2f, color);
            }

            // 원을 지운다
            public void Dispose()
            {
                if (_root != null) Object.Destroy(_root);
            }

            // 반지름: 몸통 캡슐이 있으면 그보다 조금 크게, 없으면 0.8m
            private static float RadiusOf(Transform target) =>
                target.TryGetComponent(out CapsuleCollider cap) ? cap.radius * Mathf.Max(target.lossyScale.x, target.lossyScale.z) + 0.4f : 0.8f;

            // 닫힌 원 선 하나를 만든다
            private LineRenderer MakeCircle(string name, Material mat, float width)
            {
                var go = new GameObject(name);
                go.transform.SetParent(_root.transform, false);
                var lr = go.AddComponent<LineRenderer>();
                lr.sharedMaterial = mat;
                lr.useWorldSpace = false;
                lr.loop = true;
                lr.positionCount = Segments;
                lr.widthMultiplier = width;
                lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                lr.receiveShadows = false;
                return lr;
            }

            // 반지름·색을 바꿔 원을 다시 그린다
            private static void SetCircle(LineRenderer lr, float radius, Color color)
            {
                lr.startColor = lr.endColor = color;
                for (int i = 0; i < Segments; i++)
                {
                    float a = i * Mathf.PI * 2f / Segments;
                    lr.SetPosition(i, new Vector3(Mathf.Cos(a) * radius, 0f, Mathf.Sin(a) * radius));
                }
            }
        }
    }
}
