using Mirror;
using MySecondWorld.Combat.Vfx;
using UnityEngine;

namespace MySecondWorld.Combat.Feel
{
    // 맞았다는 소식(HitFeedbackData)을 받은 각 화면이 타격감을 재생하는 곳 (2026-12-12 6단계, 결정 D6).
    // 누구 화면에서든 같이 보이는 것: 맞은 몸 번쩍임, 때린·맞은 몸 멈칫(히트스톱), 스킬 전용 이펙트.
    // 내 화면에서만: 내가 때렸거나 내가 세게 맞았을 때 카메라 흔들림, 내가 준·받은 피해 숫자.
    // 기본 피격 이펙트는 체력 쪽(NetworkActorHealth)이 이미 띄우므로 여기서는 스킬 전용만 더한다.
    public static class HitFeelPlayer
    {
        // 피격 단계별 기본 세기. 클립의 배율을 곱해 쓴다 (손맛 조절은 이 숫자들 한 곳에서)
        private static readonly float[] StopSeconds = { 0.03f, 0.05f, 0.08f, 0.12f };       // None, Flinch, Stagger, Knockdown
        private static readonly float[] ShakeGiven = { 0f, 0.03f, 0.07f, 0.12f };           // 내가 때릴 때 흔들림(m)
        private static readonly float[] ShakeTaken = { 0f, 0f, 0.10f, 0.18f };              // 내가 맞을 때 (비틀거림 이상만)
        private static readonly float[] ShakeSeconds = { 0f, 0.12f, 0.18f, 0.25f };
        private const float FlashSeconds = 0.14f;

        // 이 화면에서 타격감을 재생한다. victim = 맞은 쪽 행동 실행기
        public static void Play(in HitFeedbackData data, ActionRunner victim)
        {
            if (victim == null) return;
            int level = Mathf.Clamp((int)data.Level, 0, 3);
            var me = NetworkClient.localPlayer;
            bool iHit = me != null && data.AttackerNetId != 0 && data.AttackerNetId == me.netId;
            bool iWasHit = victim.isLocalPlayer;

            if (data.Flash) EnsureOn<HitFlash>(victim.gameObject).Flash(FlashSeconds);

            // 히트스톱: 때린 몸과 맞은 몸의 애니메이터만 잠깐 멈춘다
            float stop = StopSeconds[level] * data.StopScale;
            if (stop > 0f)
            {
                HitStopHold.Hold(victim.GetComponentInChildren<Animator>(), stop);
                if (data.AttackerNetId != 0 && NetworkClient.spawned.TryGetValue(data.AttackerNetId, out var attacker))
                    HitStopHold.Hold(attacker.GetComponentInChildren<Animator>(), stop);
            }

            // 스킬 전용 이펙트 (없으면 체력 쪽이 띄운 기본 이펙트만)
            var fx = HitFxSO.Find(data.FxHash);
            if (fx != null) CombatVfxSpawner.Spawn(fx.Prefab, data.Point, fx.Prefab.transform.rotation);

            // 카메라 흔들림은 내 화면만
            if (iHit || iWasHit)
            {
                float amplitude = (iHit ? ShakeGiven[level] : ShakeTaken[level]) * data.ShakeScale;
                CombatCameraShake.Shake(amplitude, ShakeSeconds[level]);
            }

            // 피해 숫자는 내가 준 것·내가 받은 것만. 비틀거림 이상은 크게
            if (data.Number && data.Damage > 0f && (iHit || iWasHit))
                DamageNumberView.Spawn(data.Point, data.Damage, data.Style, taken: iWasHit && !iHit, strong: level >= 2);
        }

        // 오브젝트에 T가 없으면 붙여서 돌려준다
        private static T EnsureOn<T>(GameObject go) where T : Component =>
            go.TryGetComponent(out T found) ? found : go.AddComponent<T>();
    }
}
