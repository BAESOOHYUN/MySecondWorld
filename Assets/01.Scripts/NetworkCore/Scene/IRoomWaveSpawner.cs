using System;

namespace MySecondWorld.Network
{
    /// <summary>
    /// 방(match) 단위로 몬스터 웨이브를 켜고 끄는 스포너의 계약.
    ///
    /// MySecondWorld.Combat → MySecondWorld.Network.Core 참조만 있고 역방향은 없다.
    /// 계약만 Network.Core에 두고 Combat의 MonsterWaveSpawner가 구현하게 해서
    /// NetworkCore의 방 레지스트리(DungeonRoomRegistry)와 스포너가 느슨하게 연결되도록 한다.
    /// </summary>
    public interface IRoomWaveSpawner
    {
        /// <summary>해당 match(방)의 웨이브를 시작한다. 이미 돌고 있으면 무시한다.</summary>
        void StartWaves(Guid matchId);

        /// <summary>해당 match(방)의 몬스터를 전부 정리하고 웨이브를 멈춘다.</summary>
        void StopWaves(Guid matchId);
    }
}
