using UnityEngine;

namespace MySecondWorld.Combat
{
    // 모든 클립의 공통 부모. "몇 초에 무엇을 한다"만 정의

    [System.Serializable]
    public abstract class SkillClip
    {
        [FieldLabel("시작 시간(초)")] [SerializeField] private float _startTime;
        public float StartTime => _startTime;

        // 타임라인 툴에서 클립 블록의 폭으로 보여줄 길이(초). 순간 동작(효과·SFX·애니)은 0.
        public virtual float Duration => 0f;

        // true면 보이고 들리는 연출(이펙트·사운드·애니). 서버는 건너뛰고 클라이언트가 각자 재생한다.
        public virtual bool IsCosmetic => false;

        // true면 서버(판정)와 각 화면(연출) 양쪽에서 실행된다. 클립이 SkillContext.IsJudge로 할 일을 나눈다.
        // 예: 소환 클립 — 서버는 보이지 않게 날려 맞았는지 판정하고, 각 화면은 같은 화살을 보여주기만 한다 (2026-12-11 결정 S2-1)
        public virtual bool RunsOnBothSides => false;

        public abstract void Execute(SkillContext ctx);
    }
}