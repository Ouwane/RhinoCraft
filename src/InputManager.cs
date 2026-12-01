using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace RhinoCraft
{
    /// <summary>
    /// Low-level keyboard + thread mouse input manager for RhinoCraft:
    ///  1) Uses WH_KEYBOARD_LL while mouse is captured & Rhino is foreground so raw hardware virtual keys
    ///     (ESC, F1..F12, G, R, M, T, 1..9, WASD, Space) are read BEFORE Chinese IME (VK_PROCESSKEY) and
    ///     BEFORE Rhino's accelerator table / command prompt can intercept or conflict with them!
    ///  2) Temporarily suspends IME composition on the game window while mouse is captured (restored on ESC/Stop).
    ///  3) Handles WH_MOUSE strictly on HC_ACTION (code == 0) so PeekMessage(PM_NOREMOVE) never drops clicks.
    /// </summary>
    internal sealed class InputManager : IDisposable
    {
        private IntPtr _llKbHook = IntPtr.Zero;
        private IntPtr _msHook = IntPtr.Zero;
        private readonly Win32.HookProc _llKbProc;
        private readonly Win32.HookProc _msProc;

        private readonly Queue<int> _keyPresses = new Queue<int>(64);
        private readonly bool[] _llKeyDown = new bool[256];
        private bool _prevF11Unlocked;

        // Saved IME contexts so Chinese input is cleanly restored on ESC / StopGame
        private readonly List<KeyValuePair<IntPtr, IntPtr>> _savedIme = new List<KeyValuePair<IntPtr, IntPtr>>(4);

        /// <summary>Game is running.</summary>
        public bool Listen;
        /// <summary>Mouse is captured: swallow keyboard + mouse input from reaching Rhino / IME.</summary>
        public bool Swallow;

        public int WheelDelta;
        public bool LeftClicked, RightClicked, MiddleClicked;

        public InputManager()
        {
            _llKbProc = LowLevelKeyboardProc;
            _msProc = MouseProc;
        }

        public void Install()
        {
            Uninstall();
            IntPtr hMod = Win32.GetModuleHandle(null);
            _llKbHook = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, _llKbProc, hMod, 0);

            uint tid = Win32.GetCurrentThreadId();
            _msHook = Win32.SetWindowsHookEx(Win32.WH_MOUSE, _msProc, IntPtr.Zero, tid);
        }

        public void Uninstall()
        {
            RestoreIme();
            Array.Clear(_llKeyDown, 0, _llKeyDown.Length);
            if (_llKbHook != IntPtr.Zero) { Win32.UnhookWindowsHookEx(_llKbHook); _llKbHook = IntPtr.Zero; }
            if (_msHook != IntPtr.Zero) { Win32.UnhookWindowsHookEx(_msHook); _msHook = IntPtr.Zero; }
        }

        public void SuspendIme(IntPtr viewHwnd, IntPtr mainHwnd)
        {
            RestoreIme();
            SuspendImeSingle(viewHwnd);
            if (mainHwnd != viewHwnd) SuspendImeSingle(mainHwnd);
        }

        private void SuspendImeSingle(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                IntPtr prev = Win32.ImmAssociateContext(hwnd, IntPtr.Zero);
                if (prev != IntPtr.Zero)
                    _savedIme.Add(new KeyValuePair<IntPtr, IntPtr>(hwnd, prev));
            }
            catch { }
        }

        public void RestoreIme()
        {
            for (int i = _savedIme.Count - 1; i >= 0; i--)
            {
                var kv = _savedIme[i];
                try { Win32.ImmAssociateContext(kv.Key, kv.Value); } catch { }
            }
            _savedIme.Clear();
        }

        public void ClearEvents()
        {
            _keyPresses.Clear();
            Array.Clear(_llKeyDown, 0, _llKeyDown.Length);
            WheelDelta = 0;
            LeftClicked = RightClicked = MiddleClicked = false;
        }

        /// <summary>Call once per frame to also catch F11 when paused (mouse unlocked).</summary>
        public void PollUnlockedHotkeys()
        {
            if (!Listen || Swallow || !Win32.IsOurProcessForeground())
            {
                _prevF11Unlocked = false;
                return;
            }
            bool f11 = Win32.IsKeyDown(Win32.VK_F11);
            if (f11 && !_prevF11Unlocked)
            {
                if (_keyPresses.Count < 64) _keyPresses.Enqueue(Win32.VK_F11);
            }
            _prevF11Unlocked = f11;
        }

        public bool TryGetKeyPress(out int vk)
        {
            if (_keyPresses.Count > 0) { vk = _keyPresses.Dequeue(); return true; }
            vk = 0;
            return false;
        }

        public bool IsKeyDown(int vk)
        {
            if ((uint)vk < 256u && _llKeyDown[vk]) return true;
            return Win32.IsKeyDown(vk);
        }

        public static bool IsDown(int vk)
        {
            var inst = GameManager.Instance;
            if (inst != null) return inst.IsKeyDown(vk);
            return Win32.IsKeyDown(vk);
        }

        private IntPtr LowLevelKeyboardProc(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code == Win32.HC_ACTION && Listen && Swallow && Win32.IsOurProcessForeground())
            {
                var kb = Marshal.PtrToStructure<Win32.KBDLLHOOKSTRUCT>(lParam);
                int vk = (int)kb.vkCode;
                bool altDown = (kb.flags & 0x20u) != 0; // LLKHF_ALTDOWN

                // Always let system shortcuts (Win key, Alt+Tab, Alt+F4) pass through to Windows!
                if (vk == Win32.VK_LWIN || vk == Win32.VK_RWIN ||
                    (altDown && (vk == Win32.VK_TAB || vk == Win32.VK_F4)))
                {
                    return Win32.CallNextHookEx(_llKbHook, code, wParam, lParam);
                }

                int msg = (int)wParam.ToInt64();
                bool isDownMsg = (msg == Win32.WM_KEYDOWN || msg == Win32.WM_SYSKEYDOWN);
                bool isUpMsg = (msg == Win32.WM_KEYUP || msg == Win32.WM_SYSKEYUP);

                if ((uint)vk < 256u)
                {
                    if (isDownMsg)
                    {
                        if (!_llKeyDown[vk])
                        {
                            _llKeyDown[vk] = true;
                            if (_keyPresses.Count < 64) _keyPresses.Enqueue(vk);
                        }
                        SyncModifierAliases();
                        return (IntPtr)1; // Swallow before IME and before Rhino accelerators/command line!
                    }
                    if (isUpMsg)
                    {
                        _llKeyDown[vk] = false;
                        SyncModifierAliases();
                        return (IntPtr)1;
                    }
                }
            }
            return Win32.CallNextHookEx(_llKbHook, code, wParam, lParam);
        }

        private void SyncModifierAliases()
        {
            _llKeyDown[Win32.VK_SHIFT] = _llKeyDown[Win32.VK_LSHIFT] || _llKeyDown[Win32.VK_RSHIFT];
            _llKeyDown[Win32.VK_CONTROL] = _llKeyDown[Win32.VK_LCONTROL] || _llKeyDown[Win32.VK_RCONTROL];
            _llKeyDown[Win32.VK_MENU] = _llKeyDown[Win32.VK_LMENU] || _llKeyDown[Win32.VK_RMENU];
        }

        private IntPtr MouseProc(int code, IntPtr wParam, IntPtr lParam)
        {
            // IMPORTANT: Only swallow on HC_ACTION (0), NEVER on HC_NOREMOVE (3), so PeekMessage works cleanly!
            if (code == Win32.HC_ACTION && Listen && Swallow)
            {
                int msg = (int)wParam.ToInt64();
                switch (msg)
                {
                    case Win32.WM_LBUTTONDOWN:
                    case Win32.WM_LBUTTONDBLCLK:
                        LeftClicked = true;
                        return (IntPtr)1;
                    case Win32.WM_RBUTTONDOWN:
                    case Win32.WM_RBUTTONDBLCLK:
                        RightClicked = true;
                        return (IntPtr)1;
                    case Win32.WM_MBUTTONDOWN:
                    case Win32.WM_MBUTTONDBLCLK:
                        MiddleClicked = true;
                        return (IntPtr)1;
                    case Win32.WM_MOUSEWHEEL:
                        {
                            int offset = IntPtr.Size == 8 ? 32 : 20;
                            int data = Marshal.ReadInt32(lParam, offset);
                            WheelDelta += (short)((data >> 16) & 0xFFFF);
                        }
                        return (IntPtr)1;
                    case Win32.WM_LBUTTONUP:
                    case Win32.WM_RBUTTONUP:
                    case Win32.WM_MBUTTONUP:
                    case Win32.WM_MOUSEMOVE:
                        return (IntPtr)1;
                }
            }
            return Win32.CallNextHookEx(_msHook, code, wParam, lParam);
        }

        public void Dispose() => Uninstall();
    }
}
