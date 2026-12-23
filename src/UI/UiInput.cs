using System;
using System.Collections.Generic;
using ClimbTogether.Game.World;
using HarmonyLib;
using UnityEngine;

namespace ClimbTogether.UI
{
    internal static class UiInput
    {
        private static bool _menuWantsCursor;
        private static bool _chatTyping;
        private static bool _pauseMenu;
        private static int _releaseFrame = -1;

        private static bool _cursorTaken;
        private static bool _savedShowCursor;
        private static CursorLockMode _savedLock;
        private static bool _savedVisible;
        private static bool _savedPaused;
        private static int _savedScene;

        internal static readonly Dictionary<string, bool> FrozenPressed = new Dictionary<string, bool>();
        internal static bool FreezeSnapshotPending;

        private static bool Held => _menuWantsCursor || _chatTyping || _pauseMenu;

        public static bool Capturing => _menuWantsCursor || _chatTyping || Time.frameCount <= _releaseFrame;

        public static bool BlocksGameplay => Capturing || WorldPause.MenuOpen;

        public static void SetMenuOpen(bool open)
        {
            if (open == _menuWantsCursor) return;
            bool wasHeld = Held;
            _menuWantsCursor = open;
            if (open) TakeCursor(); else RestoreCursor();
            OnHeldChanged(wasHeld);
        }

        public static void SetChatTyping(bool typing)
        {
            if (typing == _chatTyping) return;
            bool wasHeld = Held;
            _chatTyping = typing;
            OnHeldChanged(wasHeld);
        }

        internal static void SyncPauseMenu()
        {
            bool open = WorldPause.MenuOpen;
            if (open == _pauseMenu) return;
            bool wasHeld = Held;
            _pauseMenu = open;
            OnHeldChanged(wasHeld);
        }

        private static void OnHeldChanged(bool wasHeld)
        {
            bool now = Held;
            if (now && !wasHeld && Time.frameCount > _releaseFrame) { FrozenPressed.Clear(); FreezeSnapshotPending = true; }
            if (!now && wasHeld) _releaseFrame = Time.frameCount + 2;
        }

        public static void Tick()
        {
            if (!_menuWantsCursor) return;
            if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
            if (!Cursor.visible) Cursor.visible = true;
            try { if (!CL_GameManager.showCursor) CL_GameManager.showCursor = true; } catch { }
        }

        private static void TakeCursor()
        {
            if (_cursorTaken) return;
            _cursorTaken = true;
            _savedLock = Cursor.lockState;
            _savedVisible = Cursor.visible;
            try { _savedShowCursor = CL_GameManager.showCursor; } catch { _savedShowCursor = true; }
            _savedPaused = IsGamePaused();
            _savedScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle;
            Tick();
        }

        private static void RestoreCursor()
        {
            if (!_cursorTaken) return;
            _cursorTaken = false;
            bool paused = IsGamePaused();
            bool same = paused == _savedPaused && UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle == _savedScene;
            bool show = same ? _savedShowCursor : paused;
            CursorLockMode lockMode = same ? _savedLock : (paused ? CursorLockMode.None : CursorLockMode.Locked);
            if (InMainMenu()) { show = true; lockMode = CursorLockMode.None; }
            try { CL_GameManager.showCursor = show; } catch { }
            Cursor.lockState = lockMode;
            Cursor.visible = same ? _savedVisible && show : show;
        }

        public static bool IsGamePaused()
        {
            if (WorldPause.MenuOpen) return true;
            try { return CL_GameManager.gMan != null && CL_GameManager.gMan.isPaused; } catch { return false; }
        }

        public static bool InMainMenu()
        {
            var s = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            return s != null && s.IndexOf("Menu", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static bool GameTextInputActive()
        {
            try { return CommandConsole.IsConsoleVisible() || OS_Manager.inUse; } catch { return false; }
        }
    }

    [HarmonyPatch(typeof(InputManager), nameof(InputManager.UpdateInputs))]
    internal static class InputBlockPatch
    {
        private static readonly AccessTools.FieldRef<InputManager, List<InputManager.ButtonInput>> ButtonsRef =
            AccessTools.FieldRefAccess<InputManager, List<InputManager.ButtonInput>>("buttonInputs");
        private static readonly AccessTools.FieldRef<InputManager, List<InputManager.VectorInput>> VectorsRef =
            AccessTools.FieldRefAccess<InputManager, List<InputManager.VectorInput>>("vectorInputs");

        private static readonly HashSet<string> MenuActions = new HashSet<string> { "Pause", "Submit", "Cancel", "UIBackButton", "Navigate" };

        private static bool IsGrip(string name) => name == "Hand-Left" || name == "Hand-Right";

        private static void Postfix(InputManager __instance)
        {
            UiInput.SyncPauseMenu();
            if (!UiInput.BlocksGameplay || __instance == null) return;
            bool menuActionsPass = !UiInput.Capturing;
            var buttons = ButtonsRef(__instance);
            if (buttons != null)
            {
                if (UiInput.FreezeSnapshotPending)
                {
                    UiInput.FreezeSnapshotPending = false;
                    foreach (var b in buttons)
                        if (b != null && b.name != null && IsGrip(b.name)) UiInput.FrozenPressed[b.name] = b.Pressed;
                }
                foreach (var b in buttons)
                {
                    if (b == null || menuActionsPass && MenuActions.Contains(b.name ?? "")) continue;
                    b.Down = false;
                    b.Up = false;
                    b.Pressed = b.name != null && UiInput.FrozenPressed.TryGetValue(b.name, out bool held) && held;
                }
            }
            var vectors = VectorsRef(__instance);
            if (vectors != null)
            {
                foreach (var v in vectors)
                {
                    if (v == null || menuActionsPass && MenuActions.Contains(v.name ?? "")) continue;
                    v.vector = Vector2.zero;
                    v.axis = 0f;
                    v.Pressed = false; v.Down = false; v.Up = false;
                }
            }
        }
    }

    [HarmonyPatch(typeof(InputManager), nameof(InputManager.GetLookVector))]
    internal static class LookBlockPatch
    {
        private static void Postfix(ref Vector2 __result)
        {
            if (UiInput.BlocksGameplay) __result = Vector2.zero;
        }
    }

    [HarmonyPatch(typeof(ENT_Player), "MouseLook")]
    internal static class LookVelocityBlockPatch
    {
        private static void Prefix(ref Vector2 ___currentLookVelocity)
        {
            if (UiInput.BlocksGameplay) ___currentLookVelocity = Vector2.zero;
        }
    }
}
