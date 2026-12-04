using VContainer;
using VContainer.Unity;
using MessagePipe;
using MySecondWorld.Network.Player;
using MySecondWorld.Move;
using MySecondWorld.CameraSystem;
using MySecondWorld.Customization;
using MySecondWorld.Network;
using MySecondWorld.Combat.Player;

namespace MySecondWorld.DI
{
    /// <summary>
    /// Mirror-spawned 플레이어 프리팹 전용 LifetimeScope.
    /// 프리팹 루트에 부착하고 Inspector에서 Parent = ProjectLifetimeScope 연결.
    /// </summary>
    public class PlayerScope : LifetimeScope
    {
        protected override void Configure(IContainerBuilder builder)
        {
            // ProjectLifetimeScope가 이미 RegisterMessagePipe()로 공용 인프라를 등록해 두었으므로,
            // 여기서 다시 호출하면 오픈 제네릭(IPublisher<>/ISubscriber<>)이 부모 이벤트를 가로챈다.
            // 따라서 플레이어 개체별로 격리할 브로커 4종만 Scoped로 직접 등록한다.
            // "지금부터 등록할 점프/낙하/착지/속도 브로커 4종은, 이 PlayerScope(플레이어 프리팹 인스턴스 1개) 안에서만 살아있는 Scoped 수명으로 등록해라"
            // 덕분에
            // 멀티플레이어 격리: 플레이어 A의 PlayerBase와 플레이어 B의 PlayerBase가 각자 자기만의 브로커를 갖기 때문에, A가 점프해도 B의 애니메이터가 반응하지 않음
            // 자동 정리(Dispose): 플레이어가 씬에서 파괴(디스폰)되어 PlayerScope가 사라질 때 브로커도 함께 깔끔하게 해제됨
            var options = new MessagePipeOptions { InstanceLifetime = InstanceLifetime.Scoped };

            builder.RegisterMessageBroker<PlayerJumpedEvent>(options);
            builder.RegisterMessageBroker<PlayerFalledEvent>(options);
            builder.RegisterMessageBroker<PlayerLandedEvent>(options);
            builder.RegisterMessageBroker<PlayerSpeedChangedEvent>(options);

            // PlayerBase 프리팹에 붙어 있는 컴포넌트들을 DI 컨테이너에 등록
            builder.RegisterComponent(GetComponent<MovementController>());
            builder.RegisterComponent(GetComponent<PlayerAnimationController>());
            builder.RegisterComponent(GetComponentInChildren<ThirdPersonCameraController>());
            builder.RegisterComponent(GetComponent<ObservableCharacterCustomizer>());
            builder.RegisterComponent(GetComponent<NetworkCharacterAppearance>());
            builder.RegisterComponent(GetComponent<NetworkPlayerController>());
            builder.RegisterComponent(GetComponent<NetworkInventoryActions>());
            builder.RegisterComponent(GetComponent<NetworkWeaponEquip>());
            builder.RegisterComponent(GetComponent<PlayerHealthState>());
        }
    }
}