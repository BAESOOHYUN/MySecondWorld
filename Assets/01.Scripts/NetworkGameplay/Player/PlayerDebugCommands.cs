using System;
using Mirror;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using MySecondWorld.Combat.Monster;

namespace MySecondWorld.Network.Player
{
    // 테스트용 임시 스크립트 — 골드 지급/동행 영입의 실제 인게임 트리거(퀘스트/이벤트/상점)가
    // 생기면 이 파일은 삭제한다.
    // 버튼이 부를 수 있도록 public 진입점을 두고, 에디터 편의용 단축키도 함께 유지한다.
    public class PlayerDebugCommands : NetworkBehaviour
    {
        private static GameNetworkManager Manager => (GameNetworkManager)NetworkManager.singleton;

        [Header("F8 샌드백")]
        [SerializeField] private GameObject _dummyPrefab;
        [SerializeField] private MonsterStatsSO _dummyStats;

        #region 버튼 진입점 (DebugButtonRelay가 호출)

        public void RequestStartingGold() { if (isOwned) CmdGrantStartingGold(); }

        public void RequestWeaponTestKit() { if (isOwned) CmdGrantWeaponTestKit(); }
        public void RequestArmorTestKit() { if (isOwned) CmdGrantArmorTestKit(); }
        public void RequestSpawnDummy() 
        { 
            Debug.Log($"[DebugClient] 🎯 샌드백 소환 버튼 클릭됨! isOwned={isOwned}, isLocalPlayer={isLocalPlayer}");
            if (isOwned) CmdSpawnDummy(); 
        }

        #endregion


        #region Unity 생명주기

        // F7·F8·F11·F12 디버그 키. 내 캐릭터에서만 키 알림을 만든다 (2026-12-19: 예전엔 모든 플레이어 사본이 매 프레임 키보드를 확인했다).
        // 키보드가 없는 폰에서는 알림이 그냥 오지 않는다
        private InputAction[] _debugKeys;

        // [내 화면] 디버그 키 알림을 켠다
        public override void OnStartLocalPlayer()
        {
            _debugKeys = new[]
            {
                MakeKey("<Keyboard>/f7", RequestStartingGold),
                MakeKey("<Keyboard>/f8", RequestSpawnDummy),
                MakeKey("<Keyboard>/f11", RequestArmorTestKit),
                MakeKey("<Keyboard>/f12", RequestWeaponTestKit),
            };
        }

        // [내 화면] 내 캐릭터가 사라지면 키 알림을 정리한다
        public override void OnStopLocalPlayer() => DisposeKeys();
        private void OnDestroy() => DisposeKeys();

        // 키 하나를 누르면 action을 부르는 알림
        private static InputAction MakeKey(string binding, Action action)
        {
            var key = new InputAction(binding, InputActionType.Button, binding);
            key.performed += _ => action();
            key.Enable();
            return key;
        }

        private void DisposeKeys()
        {
            if (_debugKeys == null) return;
            foreach (var key in _debugKeys) key.Dispose();
            _debugKeys = null;
        }

        #endregion

        #region Command (서버에서 실행)

        [Command]
        private void CmdGrantStartingGold()
        {
            // 🛡️ Manager.SessionService로 직접 깔끔하게 호출!
            Manager.SessionService.GrantStartingGold(connectionToClient);
        }

        [Command]
        private void CmdGrantWeaponTestKit()
        {
            Manager.SessionService.GrantWeaponTestKit(connectionToClient);
        }

        [Command]
        private void CmdGrantArmorTestKit()
        {
            Manager.SessionService.GrantArmorTestKit(connectionToClient);
        }

        [Command]
        private void CmdSpawnDummy()
        {
            Debug.Log($"[DebugServer] 📩 CmdSpawnDummy 서버 도착! 플레이어={gameObject.name}, 위치={transform.position}");

            // 플레이어 앞 2.0미터 지점 및 플레이어를 마주보는 각도 계산
            Vector3 spawnPos = transform.position + transform.forward * 2.0f;
            Quaternion spawnRot = Quaternion.LookRotation(-transform.forward, Vector3.up);

            // 네비메시 유효 위치 샘플링
            if (UnityEngine.AI.NavMesh.SamplePosition(spawnPos, out var hit, 5.0f, UnityEngine.AI.NavMesh.AllAreas))
            {
                spawnPos = hit.position;
            }

            Guid matchId = TryGetComponent(out NetworkMatch m) ? m.matchId : Guid.Empty;
            MonsterDummySpawner.SpawnDummy(_dummyPrefab, _dummyStats, spawnPos, spawnRot, matchId, gameObject.scene);
        }
        #endregion
    }
}