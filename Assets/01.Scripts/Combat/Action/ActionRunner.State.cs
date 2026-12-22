using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Mirror;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // ActionRunner — 행동 기록: 시작·취소 가능 구간·쿨타임·콤보·이동
    public partial class ActionRunner
    {
        // [위치 권한자] 지금 행동이 이동 구간 안이면 시작할 때 정한 방향으로 몸을 민다.
        // 플레이어(NetworkTransform 주인→서버)는 주인 화면의 행동(_local)을, 몬스터(서버→클라)는 서버 행동(_server)을 본다.
        // 다른 화면은 NetworkTransform이 위치를 받아 따라가므로 움직이지 않는다.
        private void TickMovement()
        {
            Running r;
            if (OwnerMovesBody) { if (!isOwned) return; r = _local; }
            else { if (!isServer) return; r = _server; }

            if (!TryTakeMoveTime(r, Time.time, out var move, out float seconds)) return;

            var direction = move.Backward ? -r.Direction : r.Direction;
            if (move.FaceMoveDirection) transform.rotation = Quaternion.LookRotation(direction);
            var delta = direction * (move.SpeedFor(r.AimDistance) * seconds);
            if (_characterController != null && _characterController.enabled) _characterController.Move(delta);
            else transform.position += delta;
        }

        // 위치를 주인 클라가 정하는가 (NetworkTransform 방향이 주인→서버). 동기화 장치가 없으면 서버가 정한다고 본다
        private bool OwnerMovesBody =>
            _networkTransform != null && _networkTransform.syncDirection == SyncDirection.ClientToServer;

        // 지난번 처리한 때부터 지금까지가 이동 구간과 겹치면 그 클립과 겹친 시간(초) (겹치는 게 여럿이면 앞에 있는 것).
        // '지금이 구간 안인가'로 보면 한 프레임이 구간보다 길 때 이동이 통째로 빠진다 (순간이동 0.12초)
        private static bool TryTakeMoveTime(Running r, float now, out MoveClip move, out float seconds)
        {
            move = null;
            seconds = 0f;
            if (r.Skill == null) return false;
            float from = r.MovedUntil, to = now - r.StartedAt;
            r.MovedUntil = to;
            foreach (var clip in r.Skill.Timeline)
            {
                if (clip is not MoveClip m) continue;
                float overlap = Mathf.Min(to, m.StartTime + m.Duration) - Mathf.Max(from, m.StartTime);
                if (overlap <= 0f) continue;
                move = m;
                seconds = overlap;
                return true;
            }
            return false;
        }

        // 바라보는 수평 앞쪽 (위·아래를 보고 있어도 수평으로)
        private Vector3 FlatForward()
        {
            var f = transform.forward;
            f.y = 0f;
            return f.sqrMagnitude > 0.0001f ? f.normalized : Vector3.forward;
        }

        // 스킬의 애니 클립만 모은 목록 (캐시)
        private static List<SkillClip> AnimClipsOf(SkillDefinition skill)
        {
            if (AnimClipCache.TryGetValue(skill, out var list)) return list;
            list = new List<SkillClip>();
            foreach (var clip in skill.Timeline)
                if (clip is AnimClip) list.Add(clip);
            AnimClipCache[skill] = list;
            return list;
        }

        // 살아 있는가 — 서버는 진짜 HP로
        private bool IsAliveServer => !_health.IsDead;

        // 살아 있는가 — 화면은 동기화된 생사로 (체력 동기화가 없으면 살아 있다고 본다)
        private bool IsAliveHere => _actorHealth == null || _actorHealth.IsAlive;

        // 기록을 새 행동으로 바꾸고, 그 행동을 끊을 신호를 돌려준다 (이전 행동은 끊긴다)
        // aim: 조준 지점. 지금 위치에서 그쪽으로 가는 수평 방향을 기억한다 (같은 위치면 바라보는 앞쪽)
        private CancellationToken Begin(Running r, SkillDefinition skill, ActionKind kind, byte seq, Vector3 aim)
        {
            Stop(r);
            r.Skill = skill;
            r.Kind = kind;
            r.StartedAt = Time.time;
            r.MovedUntil = 0f;
            r.EndsAt = Time.time + skill.ActionLength;
            r.Seq = seq;
            r.UsedKey = null;
            var flat = aim - transform.position;
            flat.y = 0f;
            r.Direction = flat.sqrMagnitude > 0.0001f ? flat.normalized : FlatForward();
            r.AimDistance = flat.magnitude;
            r.Cts = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);
            WakeTick(); // 행동 중 이동 구간을 매 프레임 처리한다
            return r.Cts.Token;
        }

        // 기록을 비우고 남은 클립을 멈춘다
        private static void Stop(Running r)
        {
            if (r.Cts != null)
            {
                r.Cts.Cancel();
                r.Cts.Dispose();
                r.Cts = null;
            }
            if (r.Skill != null) r.EndsAt = Mathf.Min(r.EndsAt, Time.time); // 끊겼으면 지금 끝난 것
            r.Skill = null;
        }

        // [주인] 행동 index의 남은 쿨타임(초, 준비됐으면 0) — 조준 표시가 회색+남은 시간을 그리는 데 쓴다
        public float LocalCooldownRemaining(int index)
        {
            if (_profile == null || !_profile.TryGetAction(index, out var entry)) return 0f;
            var key = entry.CooldownKey;
            return key != null && _localReadyAt.TryGetValue(key, out var t) ? Mathf.Max(0f, t - Time.time) : 0f;
        }

        // 시각 at에 열쇠 key의 쿨타임이 끝나 있는가 (한 번도 안 쓴 것은 준비됨)
        private static bool IsReady(Dictionary<SlotSkill, float> readyAt, SlotSkill key, float at) =>
            key == null || !readyAt.TryGetValue(key, out var t) || at >= t;

        // entry의 step단계를 시각 at에 시작해도 되는가. 콤보 도중 단계는 쿨타임을 보지 않는다 (콤보 쿨타임은 마지막 단계 뒤)
        private static bool ReadyFor(Dictionary<SlotSkill, float> readyAt, ActionProfileSO.Entry entry,
            int step, float at) =>
            step > 0 || IsReady(readyAt, entry.CooldownKey, at);

        // 쿨타임을 건다: 단일 스킬(모으기 포함 — 어느 단계로 쏴도 기본 스킬의 쿨타임)은 시작할 때, 콤보는 마지막 단계를 시작할 때.
        // 건 열쇠를 돌려준다 (안 걸었으면 null)
        private static SlotSkill MarkUsed(Dictionary<SlotSkill, float> readyAt, ActionProfileSO.Entry entry,
            int step, SkillDefinition skill, float now)
        {
            if (!entry.IsCombo)
            {
                var key = entry.Skill != null ? entry.Skill : skill; readyAt[key] = now + key.Cooldown;
                return key;
            }
            if (step != entry.StepCount - 1) return null;
            readyAt[entry.Combo] = now + entry.Combo.Cooldown;
            return entry.Combo;
        }

        // 이번에 누른 행동 index가 콤보면 몇 번째 단계인가.
        // 같은 콤보의 이전 단계가 끝난 뒤 ComboWindow 안이면 다음 단계, 아니면(늦었거나 다른 행동 뒤) 1단계부터
        private static int NextStep(ComboCursor cursor, int index, ActionProfileSO.Entry entry, float now)
        {
            if (!entry.IsCombo) return 0;
            bool continues = cursor.Index == index && now <= cursor.ExpireAt && cursor.Step + 1 < entry.StepCount;
            return continues ? cursor.Step + 1 : 0;
        }

        // 콤보 진행을 기록한다. 마지막 단계였거나 콤보가 아니면 지운다 (다음 입력은 1단계부터)
        private static void Advance(ComboCursor cursor, int index, int step, ActionProfileSO.Entry entry,
            SkillDefinition skill, float now)
        {
            if (!entry.IsCombo || step >= entry.StepCount - 1) { cursor.Reset(); return; }
            cursor.Index = index;
            cursor.Step = step;
            cursor.ExpireAt = now + skill.ActionLength + entry.ComboWindow;
        }

        // 행동이 아직 끝나지 않았는가 (스킬 전체 길이 기준)
        private static bool IsRunning(Running r, float now) =>
            r.Skill != null && now - r.StartedAt < r.Skill.ActionLength;

        // kind 행동을 지금 시작해도 되는가.
        // 쉬는 중이거나, 곧 끝나거나, 다음 행동 가능 구간 안이면 된다.
        // tolerance: 서버는 클라보다 늦게 시작했으니 그만큼 앞당겨 본다
        private static bool CanStart(Running r, ActionKind kind, float now, float tolerance)
        {
            if (r.Skill == null) return true;
            float t = now - r.StartedAt + tolerance;
            if (t >= r.Skill.ActionLength) return true;
            foreach (var clip in r.Skill.Timeline)
                if (clip is CancelWindowClip window && window.Contains(t) && window.Allows(kind)) return true;
            return false;
        }

        // 지금 T 종류 구간 안인가
        private static bool IsInWindow<T>(Running r, float now) where T : WindowClip
        {
            if (!IsRunning(r, now)) return false;
            float t = now - r.StartedAt;
            foreach (var clip in r.Skill.Timeline)
                if (clip is T window && window.Contains(t)) return true;
            return false;
        }

        // 지금 안 끊김 구간이면, 겹친 구간 중 가장 센 버틸 단계를 돌려준다
        private static bool TryGetSuperArmor(Running r, float now, out HitLevel resist)
        {
            resist = HitLevel.None;
            if (!IsRunning(r, now)) return false;
            float t = now - r.StartedAt;
            bool found = false;
            foreach (var clip in r.Skill.Timeline)
            {
                if (clip is SuperArmorClip armor && armor.Contains(t))
                {
                    found = true;
                    if (armor.ResistUpTo > resist) resist = armor.ResistUpTo;
                }
            }
            return found;
        }

        // 스킬을 재생한다. 끊기면 조용히 끝내고, 그 밖의 예외는 로그로 남긴다
        private static async UniTaskVoid PlaySafe(SkillDefinition skill, SkillContext ctx, ClipFilter filter,
            CancellationToken ct)
        {
            try { await skill.Play(ctx, filter, ct); }
            catch (OperationCanceledException) { }
            catch (Exception e) { Debug.LogException(e); }
        }

        // 클립 목록만 재생한다 (서버 권한 애니메이션)
        private static async UniTaskVoid PlayClipsSafe(IReadOnlyList<SkillClip> clips, SkillContext ctx,
            CancellationToken ct)
        {
            try { await SkillTimelinePlayer.Play(clips, ctx, ClipFilter.All, ct); }
            catch (OperationCanceledException) { }
            catch (Exception e) { Debug.LogException(e); }
        }
    }
}
