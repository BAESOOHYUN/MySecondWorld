using System.Threading;
using Mirror;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // ActionRunner — 힘 모으기 (누르고 있다가 떼면 발동)
    public partial class ActionRunner
    {
        // [주인 클라] 행동 번호 index의 힘을 모으기 시작한다 (모으기 행동만). 지금 시작할 수 없으면 false — 입력 쪽이 다음 프레임에 다시 부른다
        public bool TryBeginCharge(int index)
        {
            PullProfile();
            if (!isOwned || _profile == null || !IsAliveHere || _localCharge.Active) return false;
            if (!_profile.TryGetAction(index, out var entry) || !entry.IsCharge) return false;
            float now = Time.time;
            if (!CanStart(_local, entry.Kind, now, 0f) || !ReadyFor(_localReadyAt, entry, 0, now)) return false;

            _bufferedIndex = -1;
            byte seq = ++_nextSeq;
            BeginChargeLocal(index, entry, seq);
            CmdBeginCharge(seq, index);
            return true;
        }

        // [주인 클라] 손을 뗐다 → 모은 단계의 스킬을 쓴다. 모으는 중이 아니면(끊겼거나 구르기로 취소) false
        public bool ReleaseCharge(Vector3 aimPoint, uint targetNetId = 0)
        {
            if (!isOwned || !_localCharge.Active) return false;
            int index = _localCharge.Index;
            if (!_profile.TryGetAction(index, out var entry)) { EndChargeLocal(); return false; }
            int level = entry.ChargeLevelAt(Time.time - _localCharge.StartedAt);
            EndChargeLocal();
            StartOwned(index, entry, aimPoint, targetNetId, level);
            return true;
        }

        // [주인 클라] 모으던 힘을 버린다 (스턴·대화창처럼 버튼을 뗄 수 없게 됐을 때)
        public void CancelCharge()
        {
            if (!_localCharge.Active) return;
            EndChargeLocal();
            if (isOwned) CmdCancelCharge();
        }

        // [서버] 주인 클라가 모으기를 그만뒀다
        [Command]
        private void CmdCancelCharge()
        {
            if (_serverChargeIndex < 0) return;
            _serverChargeIndex = -1;
            RpcChargeCancelled();
        }

        // [남의 화면] 모으기가 취소됐다
        [ClientRpc(includeOwner = false)]
        private void RpcChargeCancelled() => EndChargeLocal();

        // [각 화면] 모은 시간이 다음 단계에 닿았으면 단계를 올리고 알린다 (번쩍임 연출이 듣는다)
        private void TickCharge()
        {
            if (!_localCharge.Active || _profile == null) return;
            if (!_profile.TryGetAction(_localCharge.Index, out var entry)) { EndChargeLocal(); return; }
            int level = entry.ChargeLevelAt(Time.time - _localCharge.StartedAt);
            if (level <= _localCharge.Level) return;
            _localCharge.Level = level;
            ChargeLevelChanged?.Invoke(level);
        }

        // [서버] 주인 클라가 힘을 모으기 시작했다. 검증되면 모은 시간을 재기 시작하고 남의 화면에 모으는 연출을 보낸다
        [Command]
        private void CmdBeginCharge(byte seq, int index)
        {
            PullProfile();
            if (_profile == null || !_profile.TryGetAction(index, out var entry) || !entry.IsCharge)
            { Reject(seq, $"모으기 행동이 아님 {index}"); return; }
            if (!IsAliveServer) { Reject(seq, "죽어 있음"); return; }
            if (!CanStart(_server, entry.Kind, Time.time, _profile.ServerTolerance))
            {
                Reject(seq, "서버에서 아직 행동 중 (모으기)");
                return;
            }
            if (!ReadyFor(_serverReadyAt, entry, 0, Time.time + _profile.ServerTolerance))
            {
                Reject(seq, "쿨타임 중 (모으기)");
                return;
            }

            Stop(_server); // 다음 행동 가능 구간에서 모으기로 넘어왔으면 하던 행동은 끝
            _serverChargeIndex = index;
            _serverChargeStartedAt = Time.time;
            RpcChargeBegan(index);
        }

        // [남의 화면] 주인이 힘을 모으기 시작했다 → 모으는 연출과 단계 번쩍임을 이 화면에서도 따라 한다
        [ClientRpc(includeOwner = false)]
        private void RpcChargeBegan(int index)
        {
            PullProfile();
            if (_profile != null && _profile.TryGetAction(index, out var entry) && entry.IsCharge)
                BeginChargeLocal(index, entry, 0);
        }

        // [각 화면] 모으기를 시작한다: 하던 행동을 멈추고 모으는 연출(자세 애니·이펙트)을 튼다
        private void BeginChargeLocal(int index, ActionProfileSO.Entry entry, byte seq)
        {
            EndChargeLocal();
            Stop(_local);
            _localCharge.Active = true;
            WakeTick(); // 모으기 단계를 매 프레임 올린다
            _localCharge.Index = index;
            _localCharge.StartedAt = Time.time;
            _localCharge.Seq = seq;
            _localCharge.Level = 0;
            SetChargingAnimation(true);
            if (entry.ChargeHold != null)
            {
                _localCharge.Cts = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);
                PlaySafe(entry.ChargeHold, BuildCosmeticContext(transform.position + FlatForward() * 2f),
                    ClipFilter.CosmeticOnly, _localCharge.Cts.Token).Forget();
            }
            ChargeLevelChanged?.Invoke(0);
        }

        // [각 화면] 모으기를 끝낸다 (발동·취소·끊김 공통). 모으는 중이 아니면 아무것도 안 함
        private void EndChargeLocal()
        {
            if (!_localCharge.Active) return;
            _localCharge.Active = false;
            SetChargingAnimation(false);
            StopChargeCts();
            ChargeLevelChanged?.Invoke(-1);
        }

        // [애니 권한자] '모으기 끝남' 값을 애니메이터에 알린다. 이 값을 보는 자세(무기 치켜들기)는 값이 켜지면 평소 자세로 돌아온다.
        // 값이 없는 애니메이터(몬스터 등)는 아무것도 안 한다
        private void SetChargingAnimation(bool charging)
        {
            if (_animator == null || (_networkAnimator != null && !(_networkAnimator.clientAuthority && isOwned)))
                return;
            foreach (var p in _animator.parameters)
                if (p.nameHash == ChargeEndedParam) { _animator.SetBool(ChargeEndedParam, !charging); return; }
        }

        // 모으는 연출을 멈춘다
        private void StopChargeCts()
        {
            if (_localCharge.Cts == null) return;
            _localCharge.Cts.Cancel();
            _localCharge.Cts.Dispose();
            _localCharge.Cts = null;
        }

        // [서버] 모으는 중이고 모으는 자세에 '무적'이 있으면 true.
        // 안 끊김처럼 길이는 보지 않는다 — 누르고 있는 동안 계속 무적이다
        private bool IsChargeInvincible(float now)
        {
            if (_serverChargeIndex < 0 || _profile == null
                || !_profile.TryGetAction(_serverChargeIndex, out var entry) || entry.ChargeHold == null)
                return false;
            float t = now - _serverChargeStartedAt;
            foreach (var clip in entry.ChargeHold.Timeline)
                if (clip is InvincibleClip invincible && t >= invincible.StartTime) return true;
            return false;
        }

        // [서버] 모으는 중이고 모으는 자세에 '안 끊김'이 있으면 그 버틸 단계를 돌려준다.
        // 모으기는 뗄 때까지 끝이 없어서 길이는 보지 않고 시작 시각부터 계속 버틴다
        private bool TryGetChargeArmor(float now, out HitLevel resist)
        {
            resist = HitLevel.None;
            if (_serverChargeIndex < 0 || !_profile.TryGetAction(_serverChargeIndex, out var entry)
                || entry.ChargeHold == null)
                return false;
            float t = now - _serverChargeStartedAt;
            bool found = false;
            foreach (var clip in entry.ChargeHold.Timeline)
            {
                if (clip is SuperArmorClip armor && t >= armor.StartTime)
                {
                    found = true;
                    if (armor.ResistUpTo > resist) resist = armor.ResistUpTo;
                }
            }
            return found;
        }
    }
}
