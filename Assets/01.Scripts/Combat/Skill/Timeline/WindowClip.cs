using UnityEngine;

namespace MySecondWorld.Combat
{
    // '구간' 클립의 공통 부모: 순간에 실행되는 게 아니라 [시작, 시작+길이] 동안 "켜져 있는" 상태를 표시한다.
    // 타임라인 재생기는 이 클립을 실행해도 아무 일도 하지 않는다. 행동 실행기(ActionRunner)가
    // "지금 이 행동의 몇 초째인가"를 재서 구간 안인지 직접 물어본다.
    [System.Serializable]
    public abstract class WindowClip : SkillClip
    {
        [FieldLabel("길이(초)")] [Min(0f)] [SerializeField] private float _duration = 0.3f;

        // 구간 길이(초). 타임라인 툴의 블록 폭이 된다
        public override float Duration => _duration;

        // 구간은 상태 표시일 뿐이라 실행할 게 없다
        public override void Execute(SkillContext ctx) { }

        // 행동 시작 후 t초가 이 구간 안인가
        public bool Contains(float t) => t >= StartTime && t <= StartTime + _duration;
    }
}
