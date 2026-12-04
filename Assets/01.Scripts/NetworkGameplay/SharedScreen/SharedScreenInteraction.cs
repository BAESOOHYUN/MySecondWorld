using UnityEngine;
using VContainer;
using VContainer.Unity;
using MySecondWorld.Network.Player;
using MySecondWorld.Utils;
using System;

namespace MySecondWorld.Network
{
    // TODO : 차후 인터랙티브 아이템을 늘리며 확대 예정
    /// <summary>
    /// 플레이어가 월드 스크린에 다가가서 인터랙션하면 UI를 띄우는 컴포넌트
    /// 안쪽 존(InnerZone) 역할 — 클라 전용으로, 네트워크 호출 없이 UI만 켜고 끈다. (바깥 존: SharedScreenOuterZone)
    /// </summary>
    public class SharedScreenInteraction : MonoBehaviour
    {
        // UI(UIManager)가 구독해 SharedScreenUI 동적 생성/표시를 처리한다 (순환 참조 방지)
        public static event Action<SharedScreenController> ScreenEntered;
        public static event Action ScreenExited;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            ScreenEntered = null;
            ScreenExited = null;
        }

        private bool _inside;
        private SharedScreenController _controller;
     
        private void Awake()
        {
            _controller = GetComponent<SharedScreenController>();
        }
        private void OnEnable() => NetworkPlayerController.LocalTeleported += ForceExit;
        private void OnDisable() => NetworkPlayerController.LocalTeleported -= ForceExit;

        private void OnTriggerEnter(Collider other)
        {
            if (other.TryGetComponent(out NetworkPlayerController player) && player.isLocalPlayer)
            {
                if (_controller == null)
                {
                    Debug.LogError("SharedScreenController 컴포넌트가 없습니다.");
                    return;
                }

                _inside = true;
                ScreenEntered?.Invoke(_controller);
            }
        }

        private void OnTriggerExit(Collider other)
        {
            if (other.TryGetComponent(out NetworkPlayerController player) && player.isLocalPlayer)
            {
                _inside = false; 
                ScreenExited?.Invoke();
            }
        }

        private void OnDrawGizmos() => GizmoUtils.DrawCollider(GetComponent<BoxCollider>(), transform, Color.cyan, 0.15f);
        private void OnDrawGizmosSelected() => GizmoUtils.DrawCollider(GetComponent<BoxCollider>(), transform, Color.cyan, 0.35f);

        // Trigger 존 안에서 바로 순간이동으로 다른 장소로 간 사람들의 UI가 꺼지지 않고 켜진 경우 방지
        private void ForceExit()
        {
            if(!_inside) return;    // 이 존에 없던 사람은 무시

            _inside = false;        // 이제 존 밖으로 나왔음
            ScreenExited?.Invoke();
        }
    }
}
