using System;
using Mirror;
using UnityEngine;

namespace MySecondWorld.Network.Chat
{
    public class ChatPlayer : NetworkBehaviour
    {
        public static ChatPlayer Local { get; private set; }
        public static event Action<ChatPlayer> LocalReady;
        public static event Action LocalStopped;
        public static event Action<string, string> MessageReceived;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Local = null;
            LocalReady = null;
            LocalStopped = null;
            MessageReceived = null;
        }

        public override void OnStartLocalPlayer()
        {
            Local = this;
            LocalReady?.Invoke(this);
        }

        public override void OnStopLocalPlayer()
        {
            if (Local != this) return;
            Local = null;
            LocalStopped?.Invoke();
        }

        public void SendChatMessage(string msg) => CmdSendMessage(msg);

        [Command(requiresAuthority = true)]
        private void CmdSendMessage(string message, NetworkConnectionToClient sender = null)
        {
            Debug.Log($"[Server] CmdSendMessage: {message}");
            Debug.Log($"observers: {netIdentity.observers.Count}");

            if (sender?.authenticationData == null)
                return;

            Debug.Log($"isClient: {isClient}, isServer: {isServer}, netId: {netId}, message: {message}");
            // 서버에서 실행 → 모든 클라이언트에게 브로드캐스트
            string name = (string)sender.authenticationData;
            RpcReceiveMessage(name, message.Trim());
        }

        [ClientRpc]
        private void RpcReceiveMessage(string playerName, string message)
        {
            Debug.Log($"[Client] RpcReceiveMessage: {message}");
            MessageReceived?.Invoke(playerName, message);
        }
    }
}