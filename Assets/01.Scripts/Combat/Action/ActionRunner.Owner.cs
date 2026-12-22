using Mirror;
using UnityEngine;

namespace MySecondWorld.Combat
{
    // ActionRunner — 주인 클라: 요청과 선입력
    public partial class ActionRunner
    {
        // [주인 클라] 행동 번호 index를 하고 싶다.
        // 지금 시작할 수 있으면 바로 시작하고 서버에 알린다. 아니면 선입력으로 잠깐 기억했다가 구간이 열리면 꺼낸다.
        // aimPoint: 조준 지점(범위기 중심·바라볼 곳), targetNetId: 고정한 타겟(0이면 없음)
        public bool TryRequest(int index, Vector3 aimPoint, uint targetNetId = 0)
        {
            PullProfile();
            if (!isOwned || _profile == null || !IsAliveHere) return false;
            if (!_profile.TryGetAction(index, out var entry) || entry.Kind == ActionKind.Reaction) return false;

            // 모으는 중엔 구르기만 받는다 — 모으던 힘은 버리고 구른다
            if (_localCharge.Active)
            {
                if (entry.Kind != ActionKind.Dodge) return false;
                EndChargeLocal();
            }

            // 쿨타임이 선입력 시간보다 길게 남았으면 무시한다 (곧 풀리면 아래에서 기억해 둔다)
            int step = NextStep(_localCombo, index, entry, Time.time);
            if (!ReadyFor(_localReadyAt, entry, step, Time.time + _profile.InputBuffer)) return false;

            if (CanStart(_local, entry.Kind, Time.time, 0f) && ReadyFor(_localReadyAt, entry, step, Time.time))
            {
                StartOwned(index, entry, aimPoint, targetNetId);
                return true;
            }

            // 새 버튼이 오면 예전 선입력은 덮어쓴다 (마지막 의도가 맞다)
            _bufferedIndex = index;
            WakeTick(); // 선입력을 꺼낼 수 있는지 매 프레임 본다
            _bufferedAim = aimPoint;
            _bufferedNetId = targetNetId;
            _bufferedUntil = Time.time + _profile.InputBuffer;
            return true;
        }

        // [주인 클라] 행동 번호 index로 기억해 둔 선입력을 버린다 — '누르는 동안 반복' 키를 뗐을 때, 뗀 뒤에 한 발 더 나가지 않게
        public void CancelBufferedRequest(int index)
        {
            if (_bufferedIndex == index) _bufferedIndex = -1;
        }

        // [주인 클라] 기억해 둔 선입력을 지금 시작할 수 있으면 시작한다
        private void TickBuffer()
        {
            if (_bufferedIndex < 0) return;
            if (_localCharge.Active) { _bufferedIndex = -1; return; }
            if (!isOwned || Time.time > _bufferedUntil || !IsAliveHere) { _bufferedIndex = -1; return; }
            if (!_profile.TryGetAction(_bufferedIndex, out var entry)) { _bufferedIndex = -1; return; }
            if (!CanStart(_local, entry.Kind, Time.time, 0f)) return;
            if (!ReadyFor(_localReadyAt, entry, NextStep(_localCombo, _bufferedIndex, entry, Time.time),
                Time.time))
                return;

            int index = _bufferedIndex;
            _bufferedIndex = -1;
            StartOwned(index, entry, _bufferedAim, _bufferedNetId);
        }

        // [주인 클라] 몇 번째 단계인지 정해 내 화면에서 바로 시작하고, 서버에 요청 번호·단계와 함께 알린다.
        // chargeLevel: 모으기를 뗐을 때의 단계 (그 밖엔 -1 → 콤보 규칙으로 단계를 정한다)
        private void StartOwned(int index, ActionProfileSO.Entry entry, Vector3 aim, uint targetNetId,
            int chargeLevel = -1)
        {
            float now = Time.time;
            int step = chargeLevel >= 0 ? chargeLevel : NextStep(_localCombo, index, entry, now);
            var skill = entry.GetStep(step);
            if (skill == null) return;

            byte seq = ++_nextSeq;
            var usedKey = MarkUsed(_localReadyAt, entry, step, skill, now);
            Advance(_localCombo, index, step, entry, skill, now);
            StartLocal(skill, entry, aim, seq, FindClientTarget(targetNetId));
            _local.UsedKey = usedKey;
            CmdRequest(seq, index, (byte)step, aim, targetNetId);
            if (usedKey != null) LocalCooldownChanged?.Invoke();
        }

        // [주인 클라] 서버가 거부했다 → 그 요청으로 시작한 내 화면의 행동을 끊는다 (이미 다른 행동이면 무시)
        [TargetRpc]
        private void TargetReject(byte seq)
        {
            // 모으기 시작을 서버가 거부했다 → 모으기를 취소 (뗄 때 아무것도 안 나간다)
            if (_localCharge.Active && _localCharge.Seq == seq) { EndChargeLocal(); return; }
            if (_local.Skill == null || _local.Seq != seq) return;
            // 서버가 안 받아 준 행동이라 쿨타임도 돌려준다
            if (_local.UsedKey != null) { _localReadyAt.Remove(_local.UsedKey); LocalCooldownChanged?.Invoke(); }
            _localCombo.Reset(); // 서버와 단계가 어긋났을 수 있으니 다음 입력은 1단계부터
            Stop(_local);
            LocalActionStopped?.Invoke();
        }
    }
}
