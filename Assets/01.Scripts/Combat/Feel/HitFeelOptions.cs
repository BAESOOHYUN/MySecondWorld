using UnityEngine;

namespace MySecondWorld.Combat.Feel
{
    // 타격 클립(EffectClip)마다 켜고 끄는 타격감 설정 (결정 D6, 2026-12-12 6단계).
    // 세기의 기본값은 피격 단계가 정하고, 여기서는 배율로 키우거나(1 초과) 줄이거나(미만) 끈다(0).
    // 이 필드가 없던 옛 클립도 기본값(전부 켜짐, 배율 1)이 그대로 적용된다.
    [System.Serializable]
    public class HitFeelOptions
    {
        [FieldLabel("멈칫하는 정도(몇 배)")] [Tooltip("때리는 순간 두 캐릭터가 잠깐 멈칫합니다. 0이면 없습니다")]
        [Range(0f, 3f)] [SerializeField] private float _hitStopScale = 1f;

        [FieldLabel("화면 흔들림(몇 배)")] [Tooltip("내가 때리거나 세게 맞을 때 화면이 흔들립니다. 0이면 없습니다")]
        [Range(0f, 3f)] [SerializeField] private float _shakeScale = 1f;

        [FieldLabel("맞은 몸 번쩍임")] [SerializeField] private bool _flash = true;

        [FieldLabel("피해 숫자 띄우기")] [SerializeField] private bool _damageNumber = true;

        [FieldLabel("이 공격만의 맞는 이펙트")] [Tooltip("비워 두면 맞은 쪽의 기본 이펙트가 나옵니다. CombatVfxDefaultsSO의 'Hit Fx List'에 있는 것만 게임에서 보입니다")]
        [SerializeField] private HitFxSO _hitFx;

        public float HitStopScale => _hitStopScale;
        public float ShakeScale => _shakeScale;
        public bool Flash => _flash;
        public bool DamageNumber => _damageNumber;
        public int FxHash => _hitFx != null ? _hitFx.Hash : 0;
    }
}
