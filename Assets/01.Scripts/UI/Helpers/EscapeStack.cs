using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace MySecondWorld.UI
{
    // ESC로 닫을 수 있는 창들의 줄 (2026-12-19).
    //   창이 열릴 때 Push(닫는 방법), 닫힐 때 Remove(같은 방법)를 부른다.
    //   ESC를 누르면 가장 나중에 연 창 하나만 닫는다 (예전엔 열린 창이 한꺼번에 닫혔다).
    //   예전엔 창 6개가 닫혀 있을 때도 매 프레임 ESC를 확인했다 — 이제 키 알림 하나만 듣는다.
    public static class EscapeStack
    {
        private static readonly List<Action> _stack = new();
        private static InputAction _key;

        // 창이 열렸다: 맨 위에 올린다 (이미 있으면 맨 위로 옮긴다)
        public static void Push(Action close)
        {
            if (close == null) return;
            _stack.Remove(close);
            _stack.Add(close);
            EnsureKey();
        }

        // 창이 닫혔다: 줄에서 뺀다 (없으면 아무것도 안 함)
        public static void Remove(Action close)
        {
            if (close != null) _stack.Remove(close);
        }

        // ESC 키 알림을 한 번만 만든다
        private static void EnsureKey()
        {
            if (_key != null) return;
            _key = new InputAction("UIEscape", InputActionType.Button, "<Keyboard>/escape");
            _key.started += _ => CloseTop();
            _key.Enable();
        }

        // 맨 위 창의 닫기를 부른다. 창이 닫히면서 스스로 Remove한다
        // (첫 꾸미기처럼 지금은 닫을 수 없는 창은 그대로 남는다)
        private static void CloseTop()
        {
            if (_stack.Count == 0) return;
            _stack[^1].Invoke();
        }

        // Domain Reload OFF — 지난 플레이의 창 목록을 비운다
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            _stack.Clear();
            _key?.Dispose();
            _key = null;
        }
    }
}
