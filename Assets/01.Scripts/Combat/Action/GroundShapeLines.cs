using System.Collections.Generic;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // 바닥에 원·직사각형·부채꼴 테두리를 선으로 그리는 공용 도구 (2026-12-11 전투 개편 3단계).
    // 스킬 조준 표시(SkillAimIndicator)와 공격 예고 장판(3-②)이 같이 쓴다 — 결정 S3-4 "그리는 방식 공유".
    public static class GroundShapeLines
    {
        public const int CircleSegments = 48;
        public const int FanSegments = 24; // 부채꼴 호를 나누는 칸 수 (2026-12-11 부채꼴 추가)
        private const float GroundLift = 0.05f; // 바닥에 파묻히지 않게 살짝 띄운다

        private static Material _defaultMaterial;

        // 재질을 비웠을 때 쓰는 기본 재질 (타겟 원·모으기 원과 같은 스프라이트 셰이더). 한 번만 만든다
        public static Material DefaultMaterial =>
            _defaultMaterial != null ? _defaultMaterial
                // 씬을 바꿀 때 '안 쓰는 에셋 정리'에 지워지면 이미 그린 선이 분홍(재질 없음)이 되므로 정리 대상에서 뺀다
                : (_defaultMaterial = new Material(Shader.Find("Sprites/Default")) { hideFlags = HideFlags.DontSave });

        // parent 아래에 그림자 없는 월드 좌표 선 하나를 만든다 (처음엔 숨김)
        public static LineRenderer Create(Transform parent, string name, Material material)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var line = go.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.sharedMaterial = material != null ? material : DefaultMaterial;
            line.enabled = false;
            return line;
        }

        private static Mesh _unitDisc;
        private static Mesh _unitStrip;

        // 반지름 1 원판 (바닥에 눕힌 채우기용, 가운데가 원점). 한 번만 만든다
        public static Mesh UnitDisc
        {
            get
            {
                if (_unitDisc != null) return _unitDisc;
                var v = new Vector3[CircleSegments + 1];
                var tris = new int[CircleSegments * 3];
                for (int i = 0; i < CircleSegments; i++)
                {
                    float a = i * Mathf.PI * 2f / CircleSegments;
                    v[i + 1] = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                    tris[i * 3] = 0;
                    tris[i * 3 + 1] = (i + 1) % CircleSegments + 1;
                    tris[i * 3 + 2] = i + 1;
                }
                _unitDisc = new Mesh { name = "GroundDisc", vertices = v, triangles = tris, hideFlags = HideFlags.DontSave };
                _unitDisc.RecalculateBounds();
                return _unitDisc;
            }
        }

        // 폭 1(좌우 -0.5~0.5)·길이 1(앞 0~1) 띠 (직선 예고 채우기용, 시작점이 원점). 한 번만 만든다
        public static Mesh UnitStrip
        {
            get
            {
                if (_unitStrip != null) return _unitStrip;
                _unitStrip = new Mesh
                {
                    name = "GroundStrip",
                    vertices = new[] { new Vector3(-0.5f, 0f, 0f), new Vector3(-0.5f, 0f, 1f), new Vector3(0.5f, 0f, 1f), new Vector3(0.5f, 0f, 0f) },
                    triangles = new[] { 0, 1, 2, 0, 2, 3 },
                    hideFlags = HideFlags.DontSave,
                };
                _unitStrip.RecalculateBounds();
                return _unitStrip;
            }
        }

        private static readonly Dictionary<int, Mesh> _unitFans = new();

        // 반지름 1·전체 각도 angle(도)인 부채꼴 면 (꼭짓점이 원점, +Z 쪽으로 벌어짐). 각도(정수)마다 한 번만 만든다
        public static Mesh UnitFan(float angle)
        {
            int key = Mathf.Clamp(Mathf.RoundToInt(angle), 1, 360);
            if (_unitFans.TryGetValue(key, out var cached) && cached != null) return cached;
            var v = new Vector3[FanSegments + 2];
            var tris = new int[FanSegments * 3];
            for (int i = 0; i <= FanSegments; i++)
                v[i + 1] = FanDirection(key, i);
            for (int i = 0; i < FanSegments; i++)
            {
                tris[i * 3] = 0;
                tris[i * 3 + 1] = i + 1;
                tris[i * 3 + 2] = i + 2;
            }
            var mesh = new Mesh { name = $"GroundFan{key}", vertices = v, triangles = tris, hideFlags = HideFlags.DontSave };
            mesh.RecalculateBounds();
            _unitFans[key] = mesh;
            return mesh;
        }

        // 부채꼴 호의 i번째 칸 방향 (+Z 기준, 왼쪽 끝 → 오른쪽 끝)
        private static Vector3 FanDirection(float angle, int i)
        {
            float a = (-angle * 0.5f + angle * i / FanSegments) * Mathf.Deg2Rad;
            return new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a));
        }

        // parent 아래에 바닥 채우기 면 하나를 만든다 (mesh: UnitDisc·UnitStrip·UnitFan). 색은 Fill로 칠한다
        public static MeshRenderer CreateFill(Transform parent, string name, Material material, Mesh mesh)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material != null ? material : DefaultMaterial;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return renderer;
        }

        private static MaterialPropertyBlock _block;

        // 채우기 면의 색을 칠한다 (재질을 복제하지 않게 속성 묶음으로)
        public static void Fill(MeshRenderer renderer, Color color)
        {
            _block ??= new MaterialPropertyBlock();
            renderer.GetPropertyBlock(_block);
            _block.SetColor("_Color", color);
            renderer.SetPropertyBlock(_block);
        }

        // 선을 center 중심 반지름 radius인 원으로 만든다
        public static void Circle(LineRenderer line, Vector3 center, float radius, float width, Color color)
        {
            line.loop = true;
            line.positionCount = CircleSegments;
            for (int i = 0; i < CircleSegments; i++)
            {
                float a = i * Mathf.PI * 2f / CircleSegments;
                line.SetPosition(i, Lift(center) + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * radius);
            }
            Paint(line, width, color);
        }

        // 선을 from에서 to까지, 양옆으로 halfWidth만큼 퍼진 직사각형 테두리로 만든다
        public static void Rect(LineRenderer line, Vector3 from, Vector3 to, float halfWidth, float width, Color color)
        {
            var dir = to - from;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.0001f) dir = Vector3.forward;
            var side = Vector3.Cross(Vector3.up, dir.normalized) * halfWidth;
            line.loop = true;
            line.positionCount = 4;
            line.SetPosition(0, Lift(from) - side);
            line.SetPosition(1, Lift(to) - side);
            line.SetPosition(2, Lift(to) + side);
            line.SetPosition(3, Lift(from) + side);
            Paint(line, width, color);
        }

        // 선을 apex에서 forward 쪽으로 반지름 radius·전체 각도 angle(도)만큼 벌어진 부채꼴 테두리로 만든다
        public static void Fan(LineRenderer line, Vector3 apex, Vector3 forward, float radius, float angle, float width, Color color)
        {
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.0001f) forward = Vector3.forward;
            var rotation = Quaternion.LookRotation(forward.normalized);
            line.loop = true;
            line.positionCount = FanSegments + 2;
            line.SetPosition(0, Lift(apex));
            for (int i = 0; i <= FanSegments; i++)
                line.SetPosition(i + 1, Lift(apex) + rotation * FanDirection(angle, i) * radius);
            Paint(line, width, color);
        }

        // 굵기·색을 칠하고 보이게 한다
        private static void Paint(LineRenderer line, float width, Color color)
        {
            line.widthMultiplier = width;
            line.startColor = line.endColor = color;
            line.enabled = true;
        }

        // 바닥에서 살짝 띄운 위치
        private static Vector3 Lift(Vector3 p) => new(p.x, p.y + GroundLift, p.z);
    }
}
