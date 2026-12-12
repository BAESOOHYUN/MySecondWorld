using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // 예고 장판 모양 (2026-12-11 전투 개편 3단계)
    public enum TelegraphShape
    {
        [InspectorName("원")] Circle, // 조준 지점 중심 원
        [InspectorName("직선")] Line,   // 시전자에서 조준 지점 쪽으로 곧은 띠
        [InspectorName("부채꼴")] Fan,       // 시전자에서 조준 지점 쪽으로 벌어지는 부채꼴 (2026-12-11 사용자 제안: 휩쓸기·브레스)
    }

    // 예고 장판 클립 (2026-12-11 전투 개편 3단계, 결정 D10·S3-14): 강한 공격이 떨어질 자리를 바닥에 미리 보여준다 — 보여주기 전용.
    // 빨간 테두리가 바로 뜨고, 안쪽 반투명 색이 가운데(띠·부채꼴은 시전자 쪽)부터 차올라 테두리에 닿는 순간이 때리는 순간이다.
    // 피해는 같은 타임라인에서 '예고 시간' 뒤에 놓은 효과 클립이 준다 — 그 클립은 판정 기준을 AroundEpicenter로 둬서 그 순간 장판 안에 있는 대상만 맞게 한다.
    // 자리는 시작할 때 정해진 조준 지점에 고정 (따라다니지 않아야 피할 수 있다). 행동이 끊기면(피격·사망) 바로 사라진다.
    [Serializable]
    [SkillClipInfo("바닥 경고", SkillClipRole.Presentation, Order = 3,
        Description = "곧 공격이 떨어질 자리를 바닥에 미리 보여줍니다. 피해는 없으니, 때릴 때에 '판정' 클립을 따로 놓으세요.")]
    public class TelegraphClip : SkillClip
    {
        [FieldLabel("모양")] [SerializeField] private TelegraphShape _shape = TelegraphShape.Circle;
        [FieldLabel("원 반지름 / 직선 폭의 절반(m)")] [Tooltip("실제로 때리는 범위('판정')와 같게 맞추세요. 부채꼴에는 쓰지 않습니다")]
        [Min(0.1f)] [SerializeField] private float _radius = 3f;
        [FieldLabel("직선·부채꼴 길이(m)")] [Tooltip("얼마나 멀리까지 뻗는지")]
        [Min(0.5f)] [SerializeField] private float _length = 6f;
        [FieldLabel("부채꼴 각도(도)")] [Tooltip("부채꼴이 벌어지는 각도")]
        [Range(5f, 360f)] [SerializeField] private float _angle = 60f;
        [FieldLabel("경고 시간(초)")] [Tooltip("경고 표시가 뜨고 실제로 때릴 때까지의 시간입니다. '판정' 클립을 이만큼 뒤에 놓으세요")]
        [Min(0.1f)] [SerializeField] private float _warnTime = 1.2f;
        [FieldLabel("테두리 색")] [SerializeField] private Color _edgeColor = new(1f, 0.2f, 0.15f, 0.95f);
        [FieldLabel("차오르는 색")] [SerializeField] private Color _fillColor = new(1f, 0.15f, 0.1f, 0.35f);
        [FieldLabel("번쩍임 시간(초)")] [Tooltip("때리는 순간 바닥이 번쩍이고 사라지는 데 걸리는 시간")]
        [Min(0f)] [SerializeField] private float _impactFlash = 0.15f;
        [FieldLabel("내 앞 몇 m에 깔기")] [Tooltip("원 모양에서만 씁니다. 0이면 조준한 곳에 깝니다. 숫자를 넣으면 나에게서 조준한 쪽으로 그만큼 떨어진 곳에 깝니다. '판정'도 같은 거리로 맞추세요")]
        [Min(0f)] [SerializeField] private float _alongAim;

        public override float Duration => _warnTime;
        public float AlongAim => _alongAim;

        // 스킬 툴 미리보기가 장판을 그리는 데 쓴다 (2026-12-11 F8)
        public TelegraphShape Shape => _shape;
        public float Radius => _radius;
        public float Length => _length;
        public float Angle => _angle;
        public float WarnTime => _warnTime;
        public Color EdgeColor => _edgeColor;
        public Color FillColor => _fillColor;
        public override bool IsCosmetic => true;

        // 지금 깔려 있는 장판들. 플레이를 멈출 때·다음 플레이를 시작할 때 남은 것을 치운다 (2026-12-11 분홍 장판 버그:
        // 플레이를 멈추는 도중에 만들어지거나 못 지워진 장판이 어느 씬에도 속하지 않은 채 남아, 에디터에서도 계속 분홍으로 보였다)
        private static readonly HashSet<GameObject> Live = new();

        // 플레이 시작 때 지난 플레이에서 남은 장판을 치운다 (도메인 리로드를 꺼서 static이 남아 있음)
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            ClearLive();
            Application.quitting -= ClearLive;
            Application.quitting += ClearLive; // 에디터에선 플레이를 멈출 때 불린다
        }

        // 남은 장판을 모두 바로 지운다
        private static void ClearLive()
        {
            foreach (var go in Live) if (go != null) UnityEngine.Object.DestroyImmediate(go);
            Live.Clear();
        }

        // 시작할 때의 조준 지점(없으면 시전자 앞)에 장판을 깔고 차오르기 시작한다
        public override void Execute(SkillContext ctx)
        {
            if (ctx.Caster == null || !Application.isPlaying || !ctx.Caster.gameObject.scene.isLoaded) return; // 플레이를 멈추는 중엔 안 만든다
            var caster = ctx.Caster.transform;
            var origin = caster.position;
            var aim = ctx.Epicenter ?? origin + caster.forward * _length;
            Show(origin, aim, ctx.Cancellation).Forget();
        }

        // 테두리를 그리고, 안쪽을 예고 시간 동안 키운 뒤 번쩍이고 치운다. 행동이 끊기면 바로 치운다
        private async UniTaskVoid Show(Vector3 origin, Vector3 aim, System.Threading.CancellationToken ct)
        {
            var root = new GameObject("[Telegraph]");
            Live.Add(root);
            // DontSave를 붙이지 않는다: 붙이면 플레이를 멈춰도 안 지워져 다음 플레이까지 남는다 (2026-12-11 예고 장판 잔상 버그)
            var edge = GroundShapeLines.Create(root.transform, "Edge", null);
            var fill = GroundShapeLines.CreateFill(root.transform, "Fill", null, _shape switch
            {
                TelegraphShape.Circle => GroundShapeLines.UnitDisc,
                TelegraphShape.Fan => GroundShapeLines.UnitFan(_angle),
                _ => GroundShapeLines.UnitStrip,
            });

            var dir = aim - origin;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.0001f) dir = Vector3.forward;
            dir.Normalize();
            if (_shape == TelegraphShape.Circle)
            {
                var center = _alongAim > 0f ? origin + dir * _alongAim : aim; // 연속 장판: 시전자에서 조준 쪽으로 정한 거리
                GroundShapeLines.Circle(edge, center, _radius, 0.08f, _edgeColor);
                fill.transform.position = center + Vector3.up * 0.04f;
            }
            else if (_shape == TelegraphShape.Fan)
            {
                GroundShapeLines.Fan(edge, origin, dir, _length, _angle, 0.08f, _edgeColor);
                fill.transform.SetPositionAndRotation(origin + Vector3.up * 0.04f, Quaternion.LookRotation(dir));
            }
            else
            {
                GroundShapeLines.Rect(edge, origin, origin + dir * _length, _radius, 0.08f, _edgeColor);
                fill.transform.SetPositionAndRotation(origin + Vector3.up * 0.04f, Quaternion.LookRotation(dir));
            }
            GroundShapeLines.Fill(fill, _fillColor);

            try
            {
                float t = 0f;
                while (t < _warnTime)
                {
                    SetGrowth(fill.transform, t / _warnTime);
                    await UniTask.Yield(ct);
                    if (root == null) return;
                    t += Time.deltaTime;
                }
                SetGrowth(fill.transform, 1f);

                // 때리는 순간: 진하게 번쩍
                var flash = _fillColor;
                flash.a = Mathf.Min(1f, _fillColor.a * 2.2f);
                GroundShapeLines.Fill(fill, flash);
                if (_impactFlash > 0f) await UniTask.Delay(TimeSpan.FromSeconds(_impactFlash), cancellationToken: ct);
            }
            catch (OperationCanceledException) { } // 행동이 끊김 → 그냥 치운다
            finally
            {
                Live.Remove(root);
                if (root != null)
                {
                    if (Application.isPlaying) UnityEngine.Object.Destroy(root);
                    else UnityEngine.Object.DestroyImmediate(root); // 플레이가 끝난 뒤 이어서 불리면 Destroy가 안 먹힌다
                }
            }
        }

        // 차오른 정도 k(0~1)만큼 안쪽 면을 키운다: 원은 반지름, 띠는 길이, 부채꼴은 반지름(시전자 쪽에서 바깥으로)
        private void SetGrowth(Transform fill, float k) => fill.localScale = GrowthScale(k);

        // 차오른 정도 k의 안쪽 면 크기 (스킬 툴 미리보기도 같이 쓴다)
        public Vector3 GrowthScale(float k)
        {
            k = Mathf.Clamp01(k);
            return _shape switch
            {
                TelegraphShape.Circle => new Vector3(_radius * k, 1f, _radius * k),
                TelegraphShape.Fan => new Vector3(_length * k, 1f, _length * k),
                _ => new Vector3(_radius * 2f, 1f, _length * k),
            };
        }
    }
}
