using UnityEngine;

namespace MySecondWorld.Combat
{
    [System.Serializable]
    [SkillClipInfo("소리", SkillClipRole.Presentation, Order = 2,
        Description = "소리를 한 번 냅니다.")]
    public class SfxClip : SkillClip
    {
        private const float FullVolumeDistance = 10f; // 이 거리까지는 원래 크기로 들린다

        [FieldLabel("소리")] [SerializeField] private AudioClip _sound;
        [FieldLabel("음량")] [SerializeField, Range(0f, 1f)] private float _volume = 1f;

        public AudioClip Sound => _sound; // 스킬 툴의 미리듣기용(읽기 전용)

        public override bool IsCosmetic => true;

        public override void Execute(SkillContext ctx)
        {
            if (_sound == null) return;

            // PlayClipAtPoint는 최소 거리가 1m라 카메라 거리(약 10m)에서 1/10 크기로 들려서 직접 만든다
            var go = new GameObject("Sfx");
            go.transform.position = ctx.Caster.transform.position;
            var source = go.AddComponent<AudioSource>();
            source.clip = _sound;
            source.volume = _volume;
            source.spatialBlend = 1f;
            source.minDistance = FullVolumeDistance;
            source.Play();
            Object.Destroy(go, _sound.length);
        }
    }
}