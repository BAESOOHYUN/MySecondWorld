using System.Collections.Generic;
using Mirror;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // 타겟 선택 (2026-12-11 전투 개편 2단계, 결정 D7·S2-12~15). 주인 화면에서만 돈다 — 고른 결과는 행동 요청의 targetNetId로 서버에 간다.
    //   자동: 고정한 타겟이 없으면 매 순간 '가까운 적 + 바라보는 쪽 가산점'으로 하나를 고른다 (범위 = ActionProfileSO.AutoTargetRange)
    //   고정: 적을 탭(클릭)하면 그 적으로 고정, 다른 적을 탭하면 그 적으로 바뀐다, 고정한 적을 다시 탭하면 풀려 자동으로 돌아간다. 죽거나 LockBreakRange보다 멀어지면 자동 해제
    //   전환: CycleNext()로 범위 안 적을 가까운 순서대로 돌아가며 고정 (PC Tab)
    //   표시: 자동 대상은 발밑 원 하나, 고정 대상은 원 두 개
    //   잔상: 탭·Tab으로 대상을 바꾸면 공격은 새 대상에 바로 가고, 바뀌기 전 대상의 원은 잠깐 남았다가 흐려지며 사라진다 (2026-12-11 사용자 요청)
    // 입력(마우스·터치·키)은 모른다 — 입력 쪽이 LockOn·CycleNext를 부른다.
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
        private float _nextAutoAt;
        private TargetRing _ring;
        private TargetRing _previousRing;
        private Transform _previous;
        private bool _previousWasLocked;
        private float _previousUntil;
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
        private static void ResetStatics() => Local = null;

        private readonly List<Transform> _candidates = new();

        // 같은 오브젝트의 행동 실행기(프로필의 범위·레이어를 읽는다)를 찾는다
        private void Awake() => _runner = GetComponent<ActionRunner>();

        // [주인 클라] 내 캐릭터가 생기면 발밑 원을 준비한다
        public override void OnStartLocalPlayer()
        {
            Local = this;
            _ring = new TargetRing(_ringMaterial);
            _previousRing = new TargetRing(_ringMaterial);
        }

        // 사라질 때 발밑 원도 지운다
        private void OnDestroy()
        {
            if (Local == this) Local = null;
            _ring?.Dispose();
            _previousRing?.Dispose();
        }

        // [주인 클라] 매 프레임: 고정이 아직 유효한지 보고, 자동 대상을 고르고, 원을 옮긴다
        private void Update()
        {
            if (!isLocalPlayer || _runner.Profile == null) return;

            if (_locked != null && !IsValid(_locked, _runner.Profile.LockBreakRange)) _locked = null;

            if (Time.time >= _nextAutoAt)
            {
                _nextAutoAt = Time.time + _autoInterval;
                _auto = _locked != null ? null : PickAuto();
            }
            else if (_auto != null && !IsValid(_auto, KeepRange)) _auto = null;

            _ring?.Show(Current, IsLocked, IsLocked ? _lockColor : _autoColor);
            ShowPreviousRing();
        }

        // 바뀌기 전 대상의 원을 남은 시간만큼 흐리게 그린다. 시간이 지났거나 지금 대상과 같아지면 숨긴다
        private void ShowPreviousRing()
        {
            if (_previousRing == null) return;
            bool visible = _previous != null && _previous != Current && Time.time < _previousUntil
                           && _previous.gameObject.activeInHierarchy;
            if (!visible) { _previousRing.Show(null, false, default); return; }

            var color = _previousWasLocked ? _lockColor : _autoColor;
            color.a *= Mathf.Clamp01((_previousUntil - Time.time) / _previousRingLinger);
            _previousRing.Show(_previous, _previousWasLocked, color);
        }

        // 직접 대상을 바꾸기 직전에 부른다: 지금 대상을 '바뀌기 전 대상'으로 기억해 원을 잠깐 남긴다
        private void RememberPrevious(Transform next)
        {
            var current = Current;
            if (current == null || current == next || _previousRingLinger <= 0f) return;
            _previous = current;
            _previousWasLocked = IsLocked;
            _previousUntil = Time.time + _previousRingLinger;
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
            _nextAutoAt = 0f;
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
        }

        // 이미 잡은 대상(자동·고정 모두)을 놓는 거리 = 고정 해제 거리. 2026-12-11 사용자: "이미 잡은 적은 10m까지"
        private float KeepRange => Mathf.Max(_runner.Profile.AutoTargetRange, _runner.Profile.LockBreakRange);

        // 고정을 푼다 (자동 선택으로 돌아감)
        public void ClearLock() => _locked = null;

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
        // 대상의 자식으로 붙이지 않는다 — 대상이 풀로 돌아가거나 사라져도 원이 같이 끌려가지 않게.
        private sealed class TargetRing : System.IDisposable
        {
            private const int Segments = 48;
            private readonly GameObject _root;
            private readonly LineRenderer _inner;
            private readonly LineRenderer _outer;

            // 원 두 개를 미리 만들어 둔다
            public TargetRing(Material material)
            {
                _root = new GameObject("[TargetRing]");
                var mat = material != null ? material : new Material(Shader.Find("Sprites/Default"));
                _inner = MakeCircle("Inner", mat, 0.06f);
                _outer = MakeCircle("Outer", mat, 0.04f);
                _root.SetActive(false);
            }

            // 대상 발밑에 원을 그린다. target이 없으면 숨긴다
            public void Show(Transform target, bool locked, Color color)
            {
                if (target == null) { _root.SetActive(false); return; }
                _root.SetActive(true);
                _root.transform.position = target.position + Vector3.up * 0.05f;

                float r = RadiusOf(target);
                SetCircle(_inner, r, color);
                _outer.gameObject.SetActive(locked);
                if (locked) SetCircle(_outer, r + 0.2f, color);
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
