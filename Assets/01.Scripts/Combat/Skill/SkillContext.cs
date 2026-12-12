using System.Collections.Generic;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // 시전자/공격력/대상 후보를 세 축에 공통으로 전달하는 데이터 컨테이너.
    // 실행 1회당 새로 만들어지므로, 실행 중 값이 바뀌어도 다른 실행과 섞이지 않는다.
    public class SkillContext
    {
        public GameObject Caster { get; }
        public float Power { get; }

        // 축2가 최종적으로 읽는 대상 후보.
        // 탐지 단계(OverlapSphere 등)가 채운 값으로 시작하고,
        // 축1이 "대기 중에 대상을 확정하는" 종류라면 SetCandidates로 덮어쓴다.
        public IReadOnlyList<IDamageable> Candidates { get; private set; }

        // 투사체 스킬의 발사 정보. 즉시발동(InstantCast) 스킬은 사용하지 않아 기본값 null.
        public ProjectileRequest? Shot { get; }
        public Animator CasterAnimator { get; }

        // 서버에서 실행되는 스킬이 시전자 화면의 애니메이션을 재생하게 하는 통로(없으면 CasterAnimator 직접 사용).
        public System.Action<string> PlayAnimation { get; set; }

        // 애니메이션 클립을 뺀 모든 클립(이펙트·사운드·타격)을 이만큼 늦춘다.
        // = 공격 애니메이션의 타격 프레임(OnAttackHit)까지 걸리는 시간. 타임라인의 시간은 "타격 순간 기준 상대값"이 된다.
        public float TimeOffset { get; set; }

        // 스플래시 판정의 폭심지/반경. 값이 없으면(null) 스플래시가 아니므로
        // SplashDamageEffectSO는 감쇠 없이 Power를 그대로 적용한다.
        public Vector3? Epicenter { get; private set; }
        public float SplashRadius { get; private set; }

        // (2026-12-11 2단계, 소환 클립용) 시전자가 고른 타겟. 화살 유도에 쓴다. 없으면 null
        public Transform Target { get; set; }

        // (2026-12-11 2단계) 시전자가 때릴 수 있는 레이어 (플레이어 → Monster). 소환물이 무엇에 맞을지 정한다
        public LayerMask TargetLayers { get; set; }

        // (2026-12-11 2단계) true = 서버의 판정용 실행, false = 화면 연출용 실행. 양쪽에서 도는 클립(RunsOnBothSides)이 할 일을 나눈다
        public bool IsJudge { get; set; }

        // (2026-12-11 3단계) 이번 스킬 실행에서 '차례 판정'(줄 따라 AlongAim·퍼지는 고리 AroundCaster)에 이미 맞은 대상.
        // 판정 원이 겹치거나 고리가 커지며 다시 덮어도 같은 대상은 한 번만 맞게
        public HashSet<IDamageable> SequenceHits { get; } = new();

        // (2026-12-11 3단계) 이 타임라인을 끊는 신호 (다음 행동·피격·사망). 시작한 뒤 한동안 이어지는 보여주기 클립(예고 장판 등)이 끊기면 바로 치우려고 본다
        public System.Threading.CancellationToken Cancellation { get; set; }

        // (2026-12-12) 이번 행동의 씨앗 번호. 서버·주인·남의 화면이 모두 같은 값을 받는다(주인이 붙인 요청 번호, AI는 서버 번호).
        // 화면마다 '무작위처럼 보이지만 똑같은' 값을 뽑을 때 쓴다 (마법탄 휘는 방향·흩어짐)
        public int Seed { get; set; }


        // (2026-12-12) 지금 실행 중인 스킬. 판정 클립이 조준 표시 크기를 읽는다. 옛 호출부는 null
        public SkillDefinition Skill { get; set; }

        public SkillContext(
            GameObject caster,
            IReadOnlyList<IDamageable> candidates,
            float power,
            ProjectileRequest? shot = null,
            Animator casterAnimator = null
            )
        {
            Caster = caster;
            Candidates = candidates;
            Power = power;
            Shot = shot;
            CasterAnimator = casterAnimator;
        }

        // 축1 전용 — 대기가 끝난 시점에 확정된 대상으로 후보를 교체한다.
        public void SetCandidates(IReadOnlyList<IDamageable> candidates) => Candidates = candidates;

        public void SetEpicenter(Vector3 point, float radius)
        {
            Epicenter = point;      // 폭심지(중심 좌표)
            SplashRadius = radius;  // 스플래시 반경
        }
    }
}