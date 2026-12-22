using System;
using System.Collections.Generic;
using Mirror;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // ActionRunner — 서버: 요청 검증, 판정 실행, 피격 반응
    public partial class ActionRunner
    {
        [Server]
        public void ServerSetMoveScale(float scale) => _moveScale = scale;

        // [서버] 주인 클라의 요청을 검증한다. 통과하면 판정을 돌리고 남의 화면에 연출을 보낸다
        [Command]
        private void CmdRequest(byte seq, int index, byte step, Vector3 aim, uint targetNetId)
        {
            PullProfile();
            // Command에서 예외가 나면 Mirror가 연결을 끊는다 — 이상한 값은 조용히 거부
            if (_profile == null || !_profile.TryGetAction(index, out var entry)
                || entry.Kind == ActionKind.Reaction)
            { Reject(seq, $"목록에 없는 행동 {index}"); return; }
            var skill = entry.GetStep(step);
            if (skill == null) { Reject(seq, $"행동 {index}에 {step}단계 없음"); return; }
            if (entry.IsCharge)
            {
                // 모으기 단계는 서버가 직접 잰 모은 시간으로 확인한다 (클라가 단계를 부풀려 보내도 막힌다)
                if (step > 0)
                {
                    float held = _serverChargeIndex == index
                        ? Time.time - _serverChargeStartedAt + _profile.ServerTolerance : -1f;
                    if (held < 0f) { Reject(seq, $"모으기 시작 없이 {step}단계 요청"); return; }
                    if (entry.ChargeLevelAt(held) < step)
                    {
                        Reject(seq, $"모은 시간 {held:F2}초로는 {step}단계가 안 됨");
                        return;
                    }
                }
            }
            // 콤보는 1단계부터, 또는 서버가 마지막으로 받은 단계의 바로 다음만 (단계 건너뛰기 차단)
            else if (step > 0 && (_serverCombo.Index != index || _serverCombo.Step != step - 1))
            { Reject(seq, $"콤보 순서가 맞지 않음 ({step}단계 요청, 서버는 {_serverCombo.Step}단계)"); return; }
            if (!IsAliveServer) { Reject(seq, "죽어 있음"); return; }
            float reach = Vector3.Distance(transform.position, aim);
            if (reach > _profile.MaxAimReach)
            {
                Reject(seq, $"조준 지점이 {reach:F1}m (최대 {_profile.MaxAimReach}m)");
                return;
            }
            if (!SkillAim.WithinRange(skill, transform.position, aim))
            {
                Reject(seq, $"조준 지점이 스킬 사거리 {skill.AimRange}m 밖 ({reach:F1}m)");
                return;
            }
            if (!CanStart(_server, entry.Kind, Time.time, _profile.ServerTolerance))
            {
                Reject(seq, "서버에서 아직 행동 중");
                return;
            }
            if (!ReadyFor(_serverReadyAt, entry, step, Time.time + _profile.ServerTolerance))
            {
                Reject(seq, "쿨타임 중");
                return;
            }

            Transform preferred = null;
            if (targetNetId != 0 && NetworkServer.spawned.TryGetValue(targetNetId, out var identity))
                preferred = identity.transform;

            float now = Time.time;
            MarkUsed(_serverReadyAt, entry, step, skill, now);
            Advance(_serverCombo, index, step, entry, skill, now);
            StartServer(skill, entry.Kind, aim, preferred, seq);
            RpcPlayForObservers(index, step, aim, targetNetId, seq);
        }

        // [서버] 거부 사유를 남기고 주인에게 알린다
        [Server]
        private void Reject(byte seq, string reason)
        {
            Debug.LogWarning($"[ActionRunner] 거부: {name} — {reason}");
            TargetReject(seq);
        }

        // [서버] AI가 행동 번호 index를 시작한다. 지금 시작할 수 없으면 false
        [Server]
        public bool ServerTryStart(int index, Vector3 aimPoint, Transform preferred = null)
        {
            if (_profile == null || !_profile.TryGetAction(index, out var entry) || !IsAliveServer) return false;
            float now = Time.time;
            int step = NextStep(_serverCombo, index, entry, now);
            var skill = entry.GetStep(step);
            if (skill == null || !CanStart(_server, entry.Kind, now, 0f)
                || !ReadyFor(_serverReadyAt, entry, step, now))
                return false;

            MarkUsed(_serverReadyAt, entry, step, skill, now);
            Advance(_serverCombo, index, step, entry, skill, now);
            byte seed = ++_serverSeed;
            StartServer(skill, entry.Kind, aimPoint, preferred, seed);
            var preferredId = preferred != null ? preferred.GetComponentInParent<NetworkIdentity>() : null;
            RpcPlayForAll(index, step, aimPoint, preferredId != null ? preferredId.netId : 0, seed);
            return true;
        }

        // [서버] 판정 타임라인을 돌린다. 서버가 애니메이터 권한자(몬스터·컴패니언)면 애니도 여기서 건다
        // seed: 모든 화면이 같은 값을 뽑는 씨앗 번호 (SkillContext.Seed)
        [Server]
        private void StartServer(SkillDefinition skill, ActionKind kind, Vector3 aim, Transform preferred,
            byte seed = 0)
        {
            _serverChargeIndex = -1; // 어떤 행동이든 시작하면 모으기는 끝 (발동·구르기 취소·피격 반응)
            var ct = Begin(_server, skill, kind, 0, aim);
            bool findTargets = kind != ActionKind.Reaction; // 피격 반응은 아무도 때리지 않는다
            var ctx = BuildServerContext(aim, preferred, findTargets, skill);
            ctx.Seed = seed;
            PlaySafe(skill, ctx, ClipFilter.GameplayOnly, ct).Forget();

            if (ServerDrivesAnimation)
            {
                var animCtx = BuildServerAnimationContext(aim);
                animCtx.Seed = seed;
                PlayClipsSafe(AnimClipsOf(skill), animCtx, ct).Forget();
            }
        }

        // [서버] 이 캐릭터가 죽었다 → 서버 행동을 멈추고 모든 화면의 행동도 끊는다
        [Server]
        private void HandleServerDied() => ServerInterrupt();

        // [서버] 지금 하던 행동(모으기 포함)을 끊고 모든 화면의 행동도 끊는다 (사망, 보스 페이즈 전환)
        [Server]
        public void ServerInterrupt()
        {
            _serverChargeIndex = -1;
            Stop(_server);
            RpcInterrupt();
        }

        // [서버] EffectClip이 피해를 준 직후 부른다. 최종 피격 단계를 정하고 반응을 퍼뜨린다
        void IHitReceiver.ReceiveHit(HitLevel level, float poiseDamage, GameObject attacker)
        {
            LastHitResult = HitLevel.None;
            if (!isServer || _profile == null || !IsAliveServer) return;
            float now = Time.time;
            if (IsInWindow<InvincibleClip>(_server, now) || IsChargeInvincible(now)) return;

            // ① 버티는 힘을 깎는다. 바닥나면 한 단계 세게 반응하고 다시 채운다
            RegenPoise(now);
            _poise -= poiseDamage;
            _lastHitAt = now;
            HitLevel result = level;
            if (_poise <= 0f)
            {
                result = Escalate(level);
                _poise = _profile.MaxPoise;
            }

            // ② 비틀거린 직후 면역 시간이면 흔들림까지만 (무한 경직 차단)
            if (now < _immuneUntil && result > HitLevel.Flinch) result = HitLevel.Flinch;

            // ③ 안 끊김 구간이 버틸 수 있는 단계면 흔들림으로 낮춘다
            if (result > HitLevel.Flinch && TryGetSuperArmor(_server, now, out var resist) && result <= resist)
                result = HitLevel.Flinch;
            if (result > HitLevel.Flinch && TryGetChargeArmor(now, out var chargeResist) && result <= chargeResist)
                result = HitLevel.Flinch;

            LastHitResult = result;
            ApplyServerReaction(result);
        }

        // [서버] 타격감 재료를 맞은 쪽 모든 화면에 보낸다
        [Server]
        public void ServerShowHit(Feel.HitFeedbackData data) => RpcShowHit(data);

        // [서버] 최종 피격 단계에 맞는 반응을 실행하고 모든 화면에 알린다
        [Server]
        private void ApplyServerReaction(HitLevel result)
        {
            switch (result)
            {
                case HitLevel.None:
                    return; // 번쩍임·피해 숫자는 타격감 쪽에서 처리
                case HitLevel.Flinch:
                    RpcFlinch();
                    return;
            }

            var reaction = _profile.GetReaction(result);
            if (reaction == null)
            {
                // 반응 스킬이 없으면 행동(모으기 포함)만 끊는다
                _serverChargeIndex = -1;
                Stop(_server);
                _immuneUntil = Time.time + _profile.ImmunityAfterStagger;
                RpcInterrupt();
                return;
            }

            StartServer(reaction, ActionKind.Reaction, transform.position, null);
            _immuneUntil = Time.time + reaction.ActionLength + _profile.ImmunityAfterStagger;
            RpcReaction(result);
        }

        // [서버] 마지막 피격 뒤 대기 시간이 지났으면 그만큼 버티는 힘을 채운다 (맞을 때 몰아서 계산)
        [Server]
        private void RegenPoise(float now)
        {
            float idle = now - _lastHitAt - _profile.PoiseRegenDelay;
            if (idle > 0f) _poise = Mathf.Min(_profile.MaxPoise, _poise + idle * _profile.PoiseRegenPerSecond);
        }

        // 한 단계 세게 (넘어짐이 최대)
        private static HitLevel Escalate(HitLevel level) =>
            level >= HitLevel.Knockdown ? HitLevel.Knockdown : (HitLevel)((int)level + 1);

        // [서버] Health가 피해를 깎기 전에 묻는다: 무적 구간이면 막는다
        bool IDamageFilter.BlocksDamage(GameObject attacker) =>
            isServer && (IsInWindow<InvincibleClip>(_server, Time.time) || IsChargeInvincible(Time.time));

        // [서버] 소환체가 맞았다 → 모든 화면에서 그 소환체 클립의 '타격 시 타임라인' 연출(VFX·SFX)을 맞은 자리에 재생한다.
        // 각 화면 화살은 몬스터 콜라이더가 없어 스스로 맞았는지 모르므로, 맞은 지점은 서버가 알려 준다.
        // next: 튕겨 갈 다음 적(연쇄 번개, 없으면 null) — 각 화면이 맞은 자리에서 그 적에게 날아가는 물체를 보여준다
        [Server]
        public void ServerShowOnHit(ProjectileClip clip, Vector3 hitPoint, Transform target, Transform next = null)
        {
            if (!TryLocateClip(clip, out int index, out int step, out int clipIndex)) return;
            RpcShowOnHit(index, step, clipIndex, hitPoint, NetIdOf(target), NetIdOf(next));
        }

        // 대상의 네트워크 번호 (없으면 0)
        private static uint NetIdOf(Transform t)
        {
            var id = t != null ? t.GetComponentInParent<NetworkIdentity>() : null;
            return id != null ? id.netId : 0;
        }

        // [서버] 판정용 컨텍스트: 조준 지점 주변 후보 + 공격력(스킬의 피해 배율을 곱한다).
        // 땅 조준 스킬은 스킬의 원 크기로 후보를 찾는다 (표시한 원 = 맞는 범위)
        private SkillContext BuildServerContext(Vector3 aim, Transform preferred, bool findTargets,
            SkillDefinition skill)
        {
            float radius = SkillAim.HitRadius(skill, _profile.CastRadius);
            IReadOnlyList<IDamageable> candidates = findTargets
                ? SphereAttackResolver.QueryCandidates(gameObject, aim, radius, _profile.TargetLayers, preferred)
                : Array.Empty<IDamageable>();
            var ctx = new SkillContext(gameObject, candidates, GetPower() * skill.PowerScale * AttackScale,
                null, _animator)
            {
                Target = preferred,
                TargetLayers = _profile.TargetLayers,
                IsJudge = true,
                Skill = skill,
            };
            ctx.SetEpicenter(aim, radius);
            return ctx; // TimeOffset 0: 새 스킬은 타임라인 시간이 그대로 실제 시간이다
        }

        // [서버] 서버가 애니메이터 권한자일 때 애니 클립을 거는 컨텍스트
        private SkillContext BuildServerAnimationContext(Vector3 aim)
        {
            var ctx = new SkillContext(gameObject, Array.Empty<IDamageable>(), 0f, null, _animator);
            ctx.SetEpicenter(aim, _profile.CastRadius);
            ctx.PlayAnimation = SetTriggerFresh;
            return ctx;
        }

        // 서버가 애니메이터 권한자인가 (몬스터·컴패니언: NetworkAnimator의 Client Authority 꺼짐)
        private bool ServerDrivesAnimation => _networkAnimator != null && !_networkAnimator.clientAuthority;

        // [서버] 공격력 버프·디버프 배율 (걸린 것이 없으면 1)
        private float AttackScale => TryGetComponent(out CombatStatus status) ? status.AttackScale : 1f;

        // [서버] 공격력: 전용 공급원 → 무기 → 프로필 기본값
        private float GetPower()
        {
            if (_powerSource != null) return _powerSource.AttackPower;
            if (_weaponEquip != null)
            {
                float weapon = _weaponEquip.GetMainHandAttack();
                if (weapon > 0f) return weapon;
            }
            return _profile.BasePower;
        }
    }
}
