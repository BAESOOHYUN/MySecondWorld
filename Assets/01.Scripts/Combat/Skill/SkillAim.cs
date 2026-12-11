using UnityEngine;

namespace MySecondWorld.Combat
{
    // 스킬 조준 방식 (2026-12-11 전투 개편 3단계, 결정 D2·S3-1)
    public enum SkillAimShape
    {
        [InspectorName("조준 없음 (자동)")] None,      // 조준 없음: 누르면 타겟에게 자동
        [InspectorName("방향 (직선)")] Direction, // 방향: 시전자에서 사거리 끝까지 직선 (관통 화살·돌진)
        [InspectorName("땅 위치 (원)")] Ground,    // 땅 위치: 사거리 안의 한 점에 원 (내려찍기·장판)
        [InspectorName("부채꼴 (방향)")] Fan,      // 부채꼴: 방향처럼 사거리 끝까지, 표시만 부채꼴 (다발 사격, 2026-12-11 사용자 제안)
    }

    // 조준 규칙 — PC 마우스·모바일 밀기·서버 검증이 같이 쓴다 (결정 S3-2·S3-3)
    public static class SkillAim
    {
        // 서버가 조준 거리를 볼 때 봐주는 여유(m). 클라가 보낸 뒤 서버에서 캐릭터가 조금 더 움직였을 수 있어서
        public const float ServerReachTolerance = 1f;

        // 가리킨 지점 desired를 그 스킬의 조준 지점으로 바꾼다. 높이는 시전자 높이.
        //   Ground: 사거리보다 멀면 사거리 끝에서 멈춘다 (S3-2)
        //   Direction·Fan: 가리킨 방향으로 늘 사거리 끝까지 (얼마나 멀리 가리켰는지는 상관없음)
        //   None: 그대로
        public static Vector3 Clamp(SkillDefinition skill, Vector3 caster, Vector3 desired, Vector3 fallbackForward)
        {
            if (skill == null || skill.AimShape == SkillAimShape.None) return desired;
            var flat = desired - caster;
            flat.y = 0f;
            if (flat.sqrMagnitude < 0.0001f) flat = new Vector3(fallbackForward.x, 0f, fallbackForward.z);
            if (flat.sqrMagnitude < 0.0001f) flat = Vector3.forward;

            bool toRangeEnd = skill.AimShape is SkillAimShape.Direction or SkillAimShape.Fan;
            float distance = toRangeEnd ? skill.AimRange : Mathf.Min(flat.magnitude, skill.AimRange);
            return caster + flat.normalized * distance;
        }

        // 서버 검증: 조준 지점이 이 스킬의 사거리(+여유) 안인가. 조준 없는 스킬은 항상 통과 (행동 목록의 최대 거리만 본다)
        public static bool WithinRange(SkillDefinition skill, Vector3 caster, Vector3 aim)
        {
            if (skill == null || skill.AimShape == SkillAimShape.None) return true;
            var flat = aim - caster;
            flat.y = 0f;
            return flat.magnitude <= skill.AimRange + ServerReachTolerance;
        }

        // 판정 후보를 찾을 반지름: Ground는 스킬의 원 크기, 아니면 행동 목록의 기본값
        public static float HitRadius(SkillDefinition skill, float fallback) =>
            skill != null && skill.AimShape == SkillAimShape.Ground ? skill.AimRadius : fallback;
    }
}
