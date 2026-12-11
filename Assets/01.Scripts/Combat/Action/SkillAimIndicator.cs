using UnityEngine;

namespace MySecondWorld.Combat
{
    // 스킬 조준 표시 (2026-12-11 전투 개편 3단계, 결정 S3-1·S3-2): 조준 중인 주인 화면에만 그린다 — 판정과 무관.
    //   사거리 원: 시전자 발밑에 사거리만큼의 옅은 원
    //   Ground: 조준 지점에 스킬 판정 크기의 원 / Direction: 시전자에서 사거리 끝까지 직사각형 / Fan: 시전자에서 사거리만큼 부채꼴
    // 입력(PC 시험 씬 SandboxCombatInput, 나중엔 모바일 밀기 버튼)이 Show/Hide를 부른다.
    public class SkillAimIndicator : MonoBehaviour
    {
        [Tooltip("선 재질. 비우면 기본 스프라이트 셰이더")]
        [SerializeField] private Material _material;
        [SerializeField] private Color _rangeColor = new(1f, 1f, 1f, 0.25f);
        [SerializeField] private Color _shapeColor = new(0.35f, 0.8f, 1f, 0.9f);
        [Tooltip("쿨타임 중 조준 색 (2026-12-11 결정 S3-16)")]
        [SerializeField] private Color _coolingColor = new(0.6f, 0.6f, 0.6f, 0.7f);

        private Transform _root;
        private LineRenderer _range;
        private LineRenderer _shape;
        private TextMesh _cooldownText;

        // 선 두 개를 미리 만든다 (캐릭터와 따로 — 회전을 따라가지 않게)
        private void Awake()
        {
            _root = new GameObject("[SkillAim]").transform;
            // DontSave를 붙이지 않는다: 붙이면 플레이를 멈춰도 안 지워져 다음 플레이까지 남는다 (2026-12-11 예고 장판 잔상 버그)
            _range = GroundShapeLines.Create(_root, "Range", _material);
            _shape = GroundShapeLines.Create(_root, "Shape", _material);
            _cooldownText = CreateText(_root);
        }

        // 쿨타임 남은 시간 글자 (조준 지점 위에 떠서 카메라를 본다)
        private static TextMesh CreateText(Transform parent)
        {
            var go = new GameObject("Cooldown");
            go.transform.SetParent(parent, false);
            var text = go.AddComponent<TextMesh>();
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.font = font;
            go.GetComponent<MeshRenderer>().sharedMaterial = font.material;
            text.fontSize = 64;
            text.characterSize = 0.1f;
            text.anchor = TextAnchor.MiddleCenter;
            text.alignment = TextAlignment.Center;
            text.color = Color.white;
            go.SetActive(false);
            return text;
        }

        // 꺼지면 숨긴다
        private void OnDisable() => Hide();

        // 선을 그리던 오브젝트를 치운다
        private void OnDestroy()
        {
            if (_root != null) Destroy(_root.gameObject);
        }

        // skill의 조준 표시를 aim(이미 사거리 안으로 자른 지점)에 그린다.
        // cooldownLeft > 0이면 회색 + 남은 초를 띄운다 (떼도 안 나가는 상태라는 걸 미리 보이게, S3-16)
        public void Show(SkillDefinition skill, Vector3 aim, float cooldownLeft = 0f)
        {
            if (skill == null || skill.AimShape == SkillAimShape.None) { Hide(); return; }
            bool cooling = cooldownLeft > 0f;
            var color = cooling ? _coolingColor : _shapeColor;
            var caster = transform.position;
            GroundShapeLines.Circle(_range, caster, skill.AimRange, 0.04f, _rangeColor);
            if (skill.AimShape == SkillAimShape.Ground)
                GroundShapeLines.Circle(_shape, aim, skill.AimRadius, 0.08f, color);
            else if (skill.AimShape == SkillAimShape.Fan)
                GroundShapeLines.Fan(_shape, caster, aim - caster, skill.AimRange, skill.AimAngle, 0.08f, color);
            else
                GroundShapeLines.Rect(_shape, caster, aim, skill.AimRadius, 0.08f, color);

            _cooldownText.gameObject.SetActive(cooling);
            if (!cooling) return;
            _cooldownText.text = $"{cooldownLeft:0.0}";
            var t = _cooldownText.transform;
            t.position = caster + Vector3.up * 2.4f; // 머리 위 — 방향 조준은 조준 끝이 멀어서 안 보인다
            var cam = Camera.main;
            if (cam != null) t.rotation = Quaternion.LookRotation(t.position - cam.transform.position);
        }

        // 표시를 숨긴다
        public void Hide()
        {
            if (_range != null) _range.enabled = false;
            if (_shape != null) _shape.enabled = false;
            if (_cooldownText != null) _cooldownText.gameObject.SetActive(false);
        }
    }
}
