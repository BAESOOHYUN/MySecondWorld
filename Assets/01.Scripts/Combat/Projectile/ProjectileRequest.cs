using UnityEngine;

namespace MySecondWorld.Combat
{
    // 캐스터가 축1(ProjectileCastSO)에 넘기는 발사 정보 일체.
    // 이 값들이 SO 필드가 아니라 여기 있는 이유가 4축 설계의 핵심 제약이다 —
    // ProjectileCastSO 에셋 하나를 모든 몬스터와 플레이어가 공유하므로,
    // SO가 화살·속도를 필드로 들면 캐스터끼리 서로 덮어쓴다.
    public struct ProjectileRequest
    {
        public GameObject Prefab;                   // 어떤 투사체를 쓸지 (풀을 나누는 키이기도 하다)
        public INockedProjectileSource NockSource;  // 손에 든 화살 공급자. 없으면 null → 풀에서 대여
        public Vector3 Origin;
        public Vector3 Direction;
        public float Speed;
        public float SweepRadius;
        public float MaxLifetime;
        public LayerMask HitMask;                   // 데미지 대상 (몬스터가 쏘면 Player, 반대면 Monster)
        public LayerMask BlockMask;                 // 벽·지형

        // 쏜 주체. 데미지 귀속이 아니라 "어느 방(match)의 화살인가" 판정에 쓴다.
        // 인스턴싱된 던전은 방마다 몬스터가 같은 좌표에 겹쳐 있는데 SphereCast는 matchId를 모른다.
        // 이 값이 없으면 화살이 안 보이는 남의 방 몬스터에 걸려 허공에서 사라진다.
        // 비워두면(null) 방 판정을 건너뛰고 기존과 동일하게 동작한다.
        public GameObject Owner;

        // 0이면 스플래시 없음(단일 타겟 폴백). 0보다 크면 ProjectileSplashCastSO가
        // 명중 지점을 중심으로 이 반경만큼 재-OverlapSphere 한다.
        public float SplashRadius;

        // 유도(homing). Target이 null이거나 TurnRate가 0이면 유도 없이 직선 비행(게이지 0%와 동일).
        public Transform HomingTarget;
        public float HomingTurnRateDegPerSec;

        // 명중한 순간 호출된다(빗나감·벽은 호출 안 함). 인자는 화살촉이 닿은 지점.
        // Projectile이 Mirror를 직접 알 필요가 없도록 캐스터가 여기에 Rpc 호출을 꽂는다.
        // (서버가 명중한 순간을 클라에 알려야 표현 화살을 같은 지점에서 정리할 수 있다.
        //  그런데 Projectile은 네트워크를 몰라야 하므로, 콜백으로 뒤집는다.)
        // 델리게이트를 이벤트가 아니라 필드로 둔 이유: 풀에서 재사용될 때 Launch가 매번 덮어써서
        // 구독이 쌓이는 사고(이벤트의 고전적 누수)가 원리적으로 안 생긴다.
        public System.Action<Vector3> OnResolved;

        // (2026-12-11 전투 개편 소환 클립) 보여주기 화살이 유도 대상의 몸에 닿으면 그 자리에서 사라진다.
        // 보여주기 화살은 판정을 안 해서(클라에 몬스터 몸 콜라이더가 없음) 이게 없으면 대상을 뚫고 수명까지 날아간다. 기본 false = 예전 동작
        public bool StopAtHomingTarget;

        // (2026-12-11 캐스터 화염구) 0보다 크면 직선 대신 위로 곡선을 그리며 ArcDestination까지 날아간다(최고점 = 이 높이 m).
        // 걸리는 시간은 MaxLifetime — 그 순간 목적지에 닿고 끝난다. 곡선일 땐 유도를 안 쓴다
        public float ArcHeight;
        public Vector3 ArcDestination;
        // (2026-12-12 캐스터 Z) 곡선이 옆으로 휘는 양(m, +는 오른쪽). 가운데에서 가장 많이 휜다. ArcHeight와 함께 써도 된다
        public float ArcSide;
    }
}