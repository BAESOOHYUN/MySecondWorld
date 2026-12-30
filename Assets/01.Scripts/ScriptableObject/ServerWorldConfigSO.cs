using UnityEngine;
using UnityEngine.Serialization;

namespace MySecondWorld.Network
{
    /// <summary>
    /// 서버·월드 운영 수치 설정 SO (존 판정, 낙하 구조, 스폰·광장 순간이동, 포탈 전환, 자동 저장, 시작 골드).
    /// GameNetworkManager 인스펙터 비대화를 막고 프리팹 수정 없이 수치를 튜닝하기 위해 분리한다.
    /// </summary>
    [CreateAssetMenu(fileName = "ServerWorldConfigSO", menuName = "Network/Server World Config")]
    public class ServerWorldConfigSO : ScriptableObject
    {
        [Header("존 / 낙하 안전망")]
        public float zoneCheckInterval = 0.5f;
        public LayerMask groundLayer;
        [Tooltip("이 Y 아래로 떨어지면 존 판정과 무관하게 마지막 안전 위치로 구조한다")]
        public float fallRescueY = -50f;
        [Tooltip("던전 방 하나의 정원. 접속 순서대로 앞 방부터 채운다.\n" +
                 "5명 입장 기준 → 정원 4: 4+1 / 정원 3: 3+2 / 정원 2: 2+2+1")]
        [Range(1, 8)]
        public int maxPlayersPerRoom = 4;

        [Header("스폰 / 순간이동 포인트 (FieldScene)")]
        [Tooltip("신규 캐릭터 초기 스폰 · 메뉴 탈출 버튼 · 마을 부활 목적지 (FieldScene 던전 포탈 앞)")]
        public Vector3 portalSpawnPoint = new Vector3(25.43f, 25f, 5.01f);
        [Tooltip("메뉴의 '광장(NPC 앞) 이동' 버튼 목적지 (FieldScene NPC_Ari 앞 광장)")]
        [FormerlySerializedAs("npcTeleportPoint")]
        public Vector3 plazaTeleportPoint = new Vector3(-210f, 50f, 150f);

        [Header("포탈 전환")]
        public float portalFadeDuration = 0.3f;
        public float portalAckTimeoutSeconds = 15f;
        public float portalReentryCooldownSeconds = 2f;
        public float portalCheckInterval = 0.1f;

        [Header("자동 저장")]
        [Tooltip("접속 중인 모든 플레이어를 주기적으로 저장하는 간격(초)")]
        public float autoSaveInterval = 60f;

        [Header("신규 플레이어")]
        [Tooltip("신규 캐릭터 첫 스폰 시 지급하는 시작 골드")]
        public int startingGoldAmount = 1000;
    }
}
