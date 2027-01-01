using UnityEngine;

namespace MySecondWorld.Network
{
    public interface IUIManager
    {
        T GetCanvas<T>() where T : Component;
        void ResetToLobbyState();
    }
}