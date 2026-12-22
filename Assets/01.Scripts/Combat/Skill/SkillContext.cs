using System.Collections.Generic;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // 시전자/공격력/조준 지점을 클립들에 전달하는 데이터 컨테이너.
    // 실행 1회당 새로 만들어지므로, 실행 중 값이 바뀌어도 다른 실행과 섞이지 않는다.
    public class SkillContext
    {
        public GameObject Caster { get; }
        public float Power { get; }

        public Animator CasterAnimator { get; }

        // 애니 클립이 트리거를 거는 통로. 행동 실행기가 채운다(없으면 CasterAnimator를 직접 사용).
        public System.Action<string> PlayAnimation { get; set; }

        // 조준 지점(또는 맞은 지점)과 그 크기. 소환 클립이 날아갈 곳을 정할 때 읽는다
        public Vector3? Epicenter { get; private set; }
        public float SplashRadius { get; private set; }

        // (2026-12-11 2단계, 소환 클립용) 시전자가 고른 타겟. 화살 유도에 쓴다. 없으면 null
        public Transform Target { get; set; }

        // (2026-12-11 2단계) 시전자가 때릴 수 있는 레이어 (플레이어 → Monster). 소환물이 무엇에 맞을지 정한다
        public LayerMask TargetLayers { get; set; }

        // (2026-12-11 2단계) true = 서버의 판정용 실행, false = 화면 연출용 실행. 양쪽에서 도는 클립(RunsOnBothSides)이 할 일을 나눈다
        public bool IsJudge { get; set; }

        // (2026-12-11 3단계) 이번 스킬 실행에서 '한 번 맞은 적은 빼기'·차례 판정에 이미 맞은 대상.
        // 판정 원이 겹치거나 고리가 커지며 다시 덮어도 같은 대상은 한 번만 맞게
        public HashSet<IDamageable> SequenceHits { get; } = new();

        // (2026-12-11 3단계) 이 타임라인을 끊는 신호 (다음 행동·피격·사망). 시작한 뒤 한동안 이어지는 보여주기 클립(예고 장판 등)이 끊기면 바로 치우려고 본다
        public System.Threading.CancellationToken Cancellation { get; set; }

        // (2026-12-12) 이번 행동의 씨앗 번호. 서버·주인·남의 화면이 모두 같은 값을 받는다(주인이 붙인 요청 번호, AI는 서버 번호).
        // 화면마다 '무작위처럼 보이지만 똑같은' 값을 뽑을 때 쓴다 (마법탄 휘는 방향·흩어짐)
        public int Seed { get; set; }


        // (2026-12-12) 지금 실행 중인 스킬. 판정 클립이 조준 표시 크기를 읽는다. 연출용 실행에는 없을 수 있다
        public SkillDefinition Skill { get; set; }

        public SkillContext(
            GameObject caster,
            float power,
            Animator casterAnimator = null
            )
        {
            Caster = caster;
            Power = power;
            CasterAnimator = casterAnimator;
        }

        public void SetEpicenter(Vector3 point, float radius)
        {
            Epicenter = point;      // 폭심지(중심 좌표)
            SplashRadius = radius;  // 스플래시 반경
        }
    }
}