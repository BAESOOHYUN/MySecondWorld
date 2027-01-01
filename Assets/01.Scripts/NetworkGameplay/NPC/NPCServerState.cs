using UnityEngine;
using Mirror;

namespace MySecondWorld.Network
{
    /// <summary>
    /// 모든 플레이어가 함께 보는 NPC의 월드 상태 (서버 권한, SyncVar).
    /// 플레이어마다 다른 값(호감도·퀘스트·기억)은 여기 두지 않는다 → NpcMemorySave
    /// </summary>
    [RequireComponent(typeof(NetworkIdentity))]
    [RequireComponent(typeof(NetworkMatch))]
    public class NPCServerState : NetworkBehaviour, INPCServerState
    {
        // 에디터에서 호출하면 서버 인스턴스에서 실행된다
        [ContextMenu("테스트 : NPC 사망")]
        private void DebugKill() => SetAlive(false);
        [ContextMenu("테스트 : NPC 부활")]
        private void DebugRevive() => SetAlive(true);

        // 서버에서 _isAlive를 바꾸면 클라이언트에서 OnAliveChanged()가 호출
        [SyncVar(hook = nameof(OnAliveChanged))]
        private bool _isAlive = true;

        public bool IsAlive => _isAlive;

        [Server] public void SetAlive(bool value) => _isAlive = value;

        private void OnAliveChanged(bool oldValue, bool newValue)
        {
            Debug.Log($"[NPCServerState] OnAliveChanged: {oldValue} → {newValue}");
            gameObject.SetActive(newValue);
        }

        // NPCBrain이 systemPrompt를 만들 때 부른다
        public string GetContextLine() => $"[서버 상태] 생존 : {_isAlive}";
    }
}
