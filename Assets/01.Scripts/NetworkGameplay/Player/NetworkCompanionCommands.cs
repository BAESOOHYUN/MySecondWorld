using UnityEngine;
using Mirror;
using MySecondWorld.Foundation;

namespace MySecondWorld.Network.Player
{
    public class NetworkCompanionCommands : NetworkBehaviour, ICompanionOwner, ICompanionPotionUser
    {
        private static GameNetworkManager Manager => (GameNetworkManager)NetworkManager.singleton;

        public void RequestRecruit(string companionId) { if (isOwned) CmdRecruit(companionId); }
        [ContextMenu("테스트/컴패니언 처치")] // 플레이 중 컴포넌트 우클릭 메뉴에서 실행
        public void RequestKill() { if (isOwned) CmdKill(); }
        public void RequestRevive() { if (isOwned) CmdRevive(); }
        public void RequestDismiss() { if (isOwned) CmdDismiss(); }
        public void RequestToggleFollow() { if (isOwned) CmdToggleFollow(); }
        public void RequestUsePotion() { if (isOwned) CmdUsePotion(); }

        public bool TryGetCompanion(out GameObject companion)
            => Manager.CompanionService.TryGetCompanion(connectionToClient, out companion);


        [Command]
        private void CmdRecruit(string companionId) => Manager.CompanionService.Recruit(connectionToClient, companionId);

        [Command]
        private void CmdKill() => Manager.CompanionService.Kill(connectionToClient);

        [Command]
        private void CmdRevive() => Manager.CompanionService.Revive(connectionToClient);

        [Command]
        private void CmdDismiss() => Manager.CompanionService.Dismiss(connectionToClient);

        [Command]
        private void CmdToggleFollow() => Manager.CompanionService.ToggleFollow(connectionToClient);

        [Command]
        private void CmdUsePotion() => Manager.CompanionService.UsePotion(connectionToClient);
    }
}