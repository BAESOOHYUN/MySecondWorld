using Cysharp.Threading.Tasks;
using Mirror;
using UnityEngine;

namespace MySecondWorld.Combat.Sandbox
{
    // 전투 시험용 씬 전용 체력 동기화 (2026-12-11 전투 개편).
    // 플레이어·허수아비 모두에 붙인다. 옛 PlayerHealth/MonsterHealth의 피격 처리(경직·조준 취소)를 거치지 않아
    // 새 행동 실행기(ActionRunner)의 피격 반응만 시험할 수 있다. 죽으면 몇 초 뒤 제자리에서 다시 일어난다.
    public class SandboxActorHealth : NetworkActorHealth, AI.IServerHealthRestore, MySecondWorld.Foundation.IHealable
    {
        [Tooltip("쓰러진 뒤 다시 일어날 때까지(초)")]
        [Min(0f)] [SerializeField] private float _reviveDelay = 3f;

        // [서버] 회복 효과를 받는다 (2026-12-12 R3)
        public bool TryHeal(float amount) => TryHealCore(amount);

        // [서버] HP 0: 모든 화면에 사망 이펙트·모션, 잠시 뒤 부활
        protected override void OnServerDied()
        {
            PlayDeathVfxForAll();
            SetAlive(false);
            PlayDeathAnimationOnAuthority();
            ReviveLater().Forget();
        }

        // [서버] 기다렸다가 HP를 채우고 일으킨다
        [Server]
        private async UniTaskVoid ReviveLater()
        {
            await UniTask.Delay(System.TimeSpan.FromSeconds(_reviveDelay), cancellationToken: destroyCancellationToken);
            GetComponent<AI.CombatAIBrain>()?.ServerPlaceForRevive(); // 컴패니언: 주인과 멀면 주인 곁에서 일어난다
            ReviveHealthFull();
            ResetMoveOnAuthority();
        }

        // [서버] 애니메이터 권한자가 사망 모션을 건다 (서버 권한이면 여기서, 주인 권한이면 주인 화면에서)
        [Server]
        private void PlayDeathAnimationOnAuthority()
        {
            if (ServerOwnsAnimator) Visual.PlayDeathAnimation();
            else RpcPlayDeathAnimation();
        }

        // [서버] 애니메이터 권한자가 이동 모션으로 되돌린다
        [Server]
        private void ResetMoveOnAuthority()
        {
            if (ServerOwnsAnimator) Visual.ResetToMoveBlendTree();
            else RpcResetMove();
        }

        // 서버가 애니메이터 권한자인가 (NetworkAnimator 없음 = 각 화면이 알아서, 여기선 서버가 건다고 본다)
        private bool ServerOwnsAnimator
        {
            get
            {
                var na = GetComponent<NetworkAnimator>();
                return na == null || !na.clientAuthority;
            }
        }

        // [모든 화면] 주인 화면만 사망 모션을 건다 (NetworkAnimator가 남의 화면에 퍼뜨린다)
        [ClientRpc]
        private void RpcPlayDeathAnimation()
        {
            if (isOwned) Visual.PlayDeathAnimation();
        }

        // [모든 화면] 주인 화면만 이동 모션으로 되돌린다
        [ClientRpc]
        private void RpcResetMove()
        {
            if (isOwned) Visual.ResetToMoveBlendTree();
        }

        // [서버] 살아 있으면 체력을 가득 채운다 (AI가 제자리로 돌아왔을 때, 2026-12-12 5단계 S5-3)
        [Server]
        public void ServerRestoreFull()
        {
            if (ServerHealth == null || ServerHealth.IsDead) return;
            RestoreHPCore(ServerHealth.MaxHP);
        }
    }
}
