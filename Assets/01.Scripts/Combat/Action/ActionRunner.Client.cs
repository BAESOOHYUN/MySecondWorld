using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Mirror;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // ActionRunner — 각 화면: 연출 재생
    public partial class ActionRunner
    {
        // [모든 화면] 번쩍임·멈칫·흔들림·숫자·전용 이펙트를 각자 재생한다
        [ClientRpc]
        private void RpcShowHit(Feel.HitFeedbackData data) => Feel.HitFeelPlayer.Play(data, this);

        // [남의 화면] 주인이 시작한 행동을 따라 재생한다 (주인은 이미 예측 실행 중이라 제외)
        [ClientRpc(includeOwner = false)]
        private void RpcPlayForObservers(int index, int step, Vector3 aim, uint targetNetId, byte seed)
        {
            PullProfile();
            if (_profile != null && _profile.TryGetAction(index, out var entry)
                && entry.GetStep(step) is { } skill)
                StartLocal(skill, entry.Kind, aim, 0, FindClientTarget(targetNetId), entry.AllowMove, seed);
        }

        // [모든 화면] 서버가 시작한 행동(AI)을 재생한다
        [ClientRpc]
        private void RpcPlayForAll(int index, int step, Vector3 aim, uint targetNetId, byte seed)
        {
            PullProfile();
            if (_profile != null && _profile.TryGetAction(index, out var entry)
                && entry.GetStep(step) is { } skill)
                StartLocal(skill, entry.Kind, aim, 0, FindClientTarget(targetNetId), entry.AllowMove, seed);
        }

        // [모든 화면] 비틀거림·넘어짐: 하던 행동(주인의 예측 행동 포함)을 끊고 반응 스킬을 재생한다
        [ClientRpc]
        private void RpcReaction(HitLevel level)
        {
            PullProfile();
            _bufferedIndex = -1;
            var reaction = _profile != null ? _profile.GetReaction(level) : null;
            if (reaction == null) { InterruptLocal(); return; }
            StartLocal(reaction, ActionKind.Reaction, transform.position, 0, null, false);
        }

        // [모든 화면] 흔들림: 행동은 그대로 두고 흔들림 연출만 얹는다
        [ClientRpc]
        private void RpcFlinch()
        {
            Flinched?.Invoke();
            if (_localCharge.Active) return; // 흔들림 애니가 모으는 자세를 풀어 버린다 — 모으는 중엔 자세를 지킨다
            var flinch = _profile != null ? _profile.Flinch : null;
            if (flinch != null)
                PlaySafe(flinch, BuildCosmeticContext(transform.position), ClipFilter.CosmeticOnly,
                    destroyCancellationToken).Forget();
        }

        // [모든 화면] 행동을 끊기만 한다 (사망·반응 스킬 없음)
        [ClientRpc]
        private void RpcInterrupt()
        {
            _bufferedIndex = -1;
            InterruptLocal();
        }

        // [각 화면] 화면 행동(모으기 포함)을 끊고 알린다
        private void InterruptLocal()
        {
            EndChargeLocal();
            if (_local.Skill == null) return;
            Stop(_local);
            LocalActionStopped?.Invoke();
        }

        // [각 화면] 목록의 행동을 연출한다 (걸을 수 있는지는 목록 칸이 정한다)
        private void StartLocal(SkillDefinition skill, ActionProfileSO.Entry entry, Vector3 aim, byte seq,
            Transform target) =>
            StartLocal(skill, entry.Kind, aim, seq, target, entry.AllowMove);

        // [각 화면] 연출 타임라인(이펙트·사운드·애니, 소환물의 보여주기)을 재생한다
        // seed: 씨앗 번호. 음수면 요청 번호(seq)를 쓴다 — 주인 화면은 요청 번호가 곧 서버·남의 화면에 가는 씨앗
        private void StartLocal(SkillDefinition skill, ActionKind kind, Vector3 aim, byte seq,
            Transform target, bool allowMove, int seed = -1)
        {
            EndChargeLocal(); // 모으던 중이면 발동(또는 구르기·피격 반응)으로 끝난다
            var ct = Begin(_local, skill, kind, seq, aim);
            _local.AllowMove = allowMove;
            var ctx = BuildCosmeticContext(aim, target, SkillAim.HitRadius(skill, _profile != null
                ? _profile.CastRadius : 0f));
            ctx.Seed = seed >= 0 ? seed : seq;
            if (!TryGetComponent(out ILocalVisibility visibility) || visibility.IsVisibleHere)
                PlaySafe(skill, ctx, ClipFilter.CosmeticOnly, ct).Forget();
            LocalActionStarted?.Invoke(skill, kind);
        }

        // [각 화면] 네트워크 번호로 이 화면의 타겟을 찾는다 (없거나 0이면 null)
        private static Transform FindClientTarget(uint netId) =>
            netId != 0 && NetworkClient.spawned.TryGetValue(netId, out var identity) ? identity.transform : null;

        // [각 화면] 행동 index·단계 step 스킬의 clipIndex번째 소환체 클립에서 '타격 시 타임라인' 연출만 맞은 자리에 재생한다
        [ClientRpc]
        private void RpcShowOnHit(int index, int step, int clipIndex, Vector3 hitPoint, uint targetId, uint nextId)
        {
            PullProfile();
            if (_profile == null || !_profile.TryGetAction(index, out var entry)) return;
            var skill = entry.GetStep(step);
            if (skill == null || clipIndex < 0 || clipIndex >= skill.Timeline.Count
                || skill.Timeline[clipIndex] is not ProjectileClip clip)
                return;
            var target = FindClientTarget(targetId);
            PlayOnHitCosmetic(clip, BuildCosmeticContext(hitPoint, target, clip.SweepRadius)).Forget();
            var next = FindClientTarget(nextId);
            if (next != null) clip.ShowBounce(gameObject, hitPoint, next);
        }

        // 타격 시 타임라인의 연출 클립을 재생한다 (끊김 없음 — 맞은 뒤의 일이라 시전자 행동과 무관)
        private static async UniTaskVoid PlayOnHitCosmetic(ProjectileClip clip, SkillContext ctx)
        {
            try { await SkillTimelinePlayer.Play(clip.OnHit, ctx, ClipFilter.CosmeticOnly); }
            catch (OperationCanceledException) { }
            catch (Exception e) { Debug.LogException(e); }
        }

        // clip이 이 프로필의 몇 번 행동·몇 단계 스킬의 몇 번째 클립인가 (같은 에셋을 모든 화면이 가지고 있어 번호로 주고받는다)
        private bool TryLocateClip(SkillClip clip, out int index, out int step, out int clipIndex)
        {
            index = step = clipIndex = -1;
            if (_profile == null || clip == null) return false;
            for (int i = 0; i < _profile.Actions.Count; i++)
            {
                var entry = _profile.Actions[i];
                for (int s = 0; s < entry.StepCount; s++)
                {
                    var skill = entry.GetStep(s);
                    if (skill == null) continue;
                    for (int c = 0; c < skill.Timeline.Count; c++)
                    {
                        if (!ReferenceEquals(skill.Timeline[c], clip)) continue;
                        index = i; step = s; clipIndex = c;
                        return true;
                    }
                }
            }
            return false;
        }

        // [각 화면] 연출용 컨텍스트: 피해 대상·공격력 없이 위치와 타겟(소환물 유도용)만.
        // radius: 조준 지점 원의 크기(땅 조준 스킬은 스킬의 원 — 화살비가 그 안에 떨어진다). 음수면 행동 목록 기본값
        private SkillContext BuildCosmeticContext(Vector3 aim, Transform target = null, float radius = -1f)
        {
            var ctx = new SkillContext(gameObject, Array.Empty<IDamageable>(), 0f, null, _animator)
            {
                Target = target,
                TargetLayers = _profile != null ? _profile.TargetLayers : (LayerMask)0,
            };
            ctx.SetEpicenter(aim, radius >= 0f ? radius : _profile != null ? _profile.CastRadius : 0f);
            ctx.PlayAnimation = PlayCosmeticAnimation;
            return ctx;
        }

        // [각 화면] 애니 클립의 트리거를 건다. 권한자 한 곳에서만 걸고 NetworkAnimator가 퍼뜨린다
        private void PlayCosmeticAnimation(string trigger)
        {
            // 동기화 장치가 없으면 화면마다 각자 건다
            if (_networkAnimator == null)
            {
                if (_animator == null) return;
                ClearPendingTriggers(trigger);
                _animator.SetTrigger(trigger);
                return;
            }
            // 주인 권한(플레이어): 주인 화면만 건다. 서버 권한(몬스터)은 StartServer가 건다
            if (_networkAnimator.clientAuthority && isOwned) SetTriggerFresh(trigger);
        }

        // [애니 권한자] 남은 트리거를 지우고 새 트리거를 건다 (동기화 장치로)
        private void SetTriggerFresh(string trigger)
        {
            ClearPendingTriggers(trigger);
            _networkAnimator.SetTrigger(trigger);
        }

        // 아직 소비되지 않고 남은 다른 트리거를 지운다.
        // 트리거는 받아 줄 전이가 없는 상태에서 걸리면 계속 남아 있다가, 나중에 엉뚱한 때 소비된다.
        // 예) 활 강공을 이전 사격 애니 도중에 떼면 '놓기' 트리거가 남음 → 다음 모으기 때 당기자마자 혼자 놓는 동작 후 Idle.
        // 새 행동의 애니가 시작되는 순간 옛 행동의 남은 요청은 무의미하므로 비운다. 실제로 남은 것만 지워 네트워크 메시지를 줄인다
        private void ClearPendingTriggers(string except)
        {
            if (_animator == null || _animator.runtimeAnimatorController == null) return;
            foreach (var p in _animator.parameters)
            {
                if (p.type != AnimatorControllerParameterType.Trigger || p.name == except
                    || !_animator.GetBool(p.nameHash))
                    continue;
                if (_networkAnimator != null) _networkAnimator.ResetTrigger(p.nameHash);
                else _animator.ResetTrigger(p.nameHash);
            }
        }
    }
}
