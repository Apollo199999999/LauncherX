using System;
using System.Runtime.InteropServices;

namespace LauncherXWinUI.Classes
{
    /// <summary>
    /// GLOBAL LOW-LEVEL MOUSE HOOK (WH_MOUSE_LL).
    ///
    /// Why this exists: LauncherX runs its own drag gesture instead of the ListView's built-in
    /// one, because Windows freezes the whole app UI thread for the duration of an OS drag loop
    /// (timers, CompositionTarget.Rendering and even background callbacks stop). That freeze is
    /// why a XAML drag visual can never follow the cursor — it gets one sample and then hangs.
    ///
    /// A low-level mouse hook is delivered on the installing thread's message pump, which stays
    /// free during our own gesture, so the deck can be moved at pointer rate (the Android
    /// launcher feel the user asked for).
    ///
    /// The hook is installed only while a drag is active and is always removed afterwards.
    /// </summary>
    internal sealed class GlobalMouseHook : IDisposable
    {
        private const int WH_MOUSE_LL = 14;

        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONDOWN = 0x0204;

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public int ptX;
            public int ptY;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        private readonly LowLevelMouseProc _proc;   // keep a reference: GC must not collect it
        private IntPtr _hook = IntPtr.Zero;

        /// <summary>Screen-space pointer position (physical pixels).</summary>
        public event Action<int, int> Moved;

        /// <summary>Left button released (screen-space position).</summary>
        public event Action<int, int> LeftButtonUp;

        /// <summary>Right button pressed — used to cancel a drag.</summary>
        public event Action<int, int> RightButtonDown;

        internal bool IsHooked => _hook != IntPtr.Zero;

        internal GlobalMouseHook()
        {
            _proc = HookProc;
        }

        internal bool Install()
        {
            if (_hook != IntPtr.Zero) return true;
            try
            {
                IntPtr module = GetModuleHandle(null);
                _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, module, 0);
                return _hook != IntPtr.Zero;
            }
            catch
            {
                return false;
            }
        }

        internal void Uninstall()
        {
            if (_hook == IntPtr.Zero) return;
            try { UnhookWindowsHookEx(_hook); } catch { }
            _hook = IntPtr.Zero;
        }

        private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                try
                {
                    MSLLHOOKSTRUCT data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    int message = (int)wParam;
                    switch (message)
                    {
                        case WM_MOUSEMOVE:
                            Moved?.Invoke(data.ptX, data.ptY);
                            break;
                        case WM_LBUTTONUP:
                            LeftButtonUp?.Invoke(data.ptX, data.ptY);
                            break;
                        case WM_RBUTTONDOWN:
                            RightButtonDown?.Invoke(data.ptX, data.ptY);
                            break;
                    }
                }
                catch { }
            }
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            Moved = null;
            LeftButtonUp = null;
            RightButtonDown = null;
            Uninstall();
        }
    }
}
