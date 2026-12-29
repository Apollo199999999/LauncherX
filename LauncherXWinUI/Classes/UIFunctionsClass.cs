using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using System;
using System.Diagnostics;
using WinUIEx.Messaging;

namespace LauncherXWinUI.Classes
{
    /// <summary>
    /// Class that handles all methods and variables relating to controlling the user interface of LauncherX
    /// </summary>
    public static class UIFunctionsClass
    {
        

        /// <summary>
        /// Method that sets the window background material (Mica, Acrylic, or Solid Color) of a window
        /// </summary>
        /// <param name="window">Window to apply background to</param>
        /// <param name="gridFallbackBrush">Fallback SolidColorBrush in the XAML of the window</param>

        public static void SetWindowBackground(Window window, SolidColorBrush gridFallbackBrush)
        {
            // Configure either Mica or Acrylic background, depending on which is available
            if (Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported())
            {
                MicaBackdrop micaBackdrop = new MicaBackdrop();
                micaBackdrop.Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.Base;
                window.SystemBackdrop = micaBackdrop;

            }
            else if (Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported())
            {
                DesktopAcrylicBackdrop DesktopAcrylicBackdrop = new DesktopAcrylicBackdrop();
                window.SystemBackdrop = DesktopAcrylicBackdrop;
                gridFallbackBrush.Opacity = 0.2;
            }
            else
            {
                // Load fallback background colour
                gridFallbackBrush.Opacity = 1.0;
            }
        }

        /// <summary>
        /// Sets the icon of a window to use the LauncherX ico file
        /// </summary>
        /// <param name="window">Window to set the icon of</param>
        // Win32 icon plumbing (user: taskbar icon showed wrong — AppWindow.SetIcon only covers
        // the titlebar; the taskbar button needs WM_SETICON).
        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr LoadImage(IntPtr hInstance, string lpFileName, uint uiType, int cx, int cy, uint fuLoad);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private const uint IMAGE_ICON = 1;
        private const uint LR_LOADFROMFILE = 0x00000010;
        private const uint WM_SETICON = 0x0080;
        private static readonly IntPtr ICON_SMALL = new IntPtr(0);
        private static readonly IntPtr ICON_BIG = new IntPtr(1);

        public static void SetWindowLauncherXIcon(Window window)
        {
            // ABSOLUTE PATH (user: taskbar icon still wrong): AppWindow.SetIcon with a RELATIVE
            // path silently fails whenever the process working directory is not the exe folder —
            // leaving the default XAML icon on the taskbar.
            try
            {
                string absoluteIco = System.IO.Path.Combine(AppContext.BaseDirectory, @"Resources\icon.ico");
                AppWindow appWindow = window.AppWindow;
                if (System.IO.File.Exists(absoluteIco))
                {
                    appWindow.SetIcon(absoluteIco);
                }
            }
            catch { }

            // TASKBAR ICON FIX: set the classic small (16px, taskbar) and big (32px, Alt-Tab)
            // icons via WM_SETICON — AppWindow.SetIcon alone does not update the taskbar button
            // on all WinAppSDK builds.
            try
            {
                string icoPath = System.IO.Path.Combine(AppContext.BaseDirectory, @"Resources\icon.ico");
                if (!System.IO.File.Exists(icoPath))
                {
                    return;
                }
                IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
                IntPtr hIconSmall = LoadImage(IntPtr.Zero, icoPath, IMAGE_ICON, 16, 16, LR_LOADFROMFILE);
                IntPtr hIconBig = LoadImage(IntPtr.Zero, icoPath, IMAGE_ICON, 32, 32, LR_LOADFROMFILE);
                if (hIconSmall != IntPtr.Zero)
                {
                    SendMessage(hwnd, WM_SETICON, ICON_SMALL, hIconSmall);
                }
                if (hIconBig != IntPtr.Zero)
                {
                    SendMessage(hwnd, WM_SETICON, ICON_BIG, hIconBig);
                }
            }
            catch { }
        }

        /// <summary>
        /// Method that shows a window as a modal window, similar to ShowDialog() in WPF
        /// </summary>
        /// <param name="modalWindow">Window to show as the modal window</param>
        /// <param name="parentWindow">Parent window of the modal window</param>
        /// <param name="disableParent">
        /// True (default) disables the parent Win32 window while the modal is open — the
        /// classic modal behaviour. Pass FALSE for windows that must keep RECEIVING input
        /// on the parent (feature 2: the main window must stay enabled so WM_MOUSEWHEEL
        /// reaches it while Settings is open); the caller then implements its own modal
        /// scrim (see MainWindow.ModalScrim).
        /// </param>
        public static void CreateModalWindow(Window modalWindow, Window parentWindow, bool disableParent = true)
        {
            // DOUBLE-CLICK FIX (user: ComboBoxes needed two clicks): disabling the parent while it
            // still owns foreground made the CHILD window inactive — the first click anywhere only
            // activated the child window and never reached the control. Order matters: activate
            // the child FIRST, force it foreground, THEN disable the parent.
            modalWindow.Activate();
            try
            {
                IntPtr childHwnd = WinRT.Interop.WindowNative.GetWindowHandle(modalWindow);
                SetForegroundWindow(childHwnd);
                SetActiveWindow(childHwnd);

                // OWNED WINDOW (user: Settings must ALWAYS stay above the main window, even when
                // the main window is activated from the taskbar): make the child an OWNED window
                // — Windows then keeps it above its owner automatically (and minimises/restores
                // it together with the owner).
                IntPtr parentHwnd = WinRT.Interop.WindowNative.GetWindowHandle(parentWindow);
                SetWindowLongW(childHwnd, GWL_HWNDPARENT, (int)parentHwnd);

                // FIRST-CLICK FIX (user: expanders/cards in the modal window needed two clicks):
                // re-assert activation one dispatcher tick later — the first click after the
                // window opens can otherwise be consumed by the WM_MOUSEACTIVATE pass.
                var activateDq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                activateDq?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    try { modalWindow.Activate(); } catch { }
                });
            }
            catch { }
            if (disableParent)
            {
                // Disable parent window using Win32 API
                Shell32.EnableWindow(WinRT.Interop.WindowNative.GetWindowHandle(parentWindow), false);
                // Enable parent window when the modalWindow is closed
                modalWindow.Closed += (s, e) =>
                {
                    Shell32.EnableWindow(WinRT.Interop.WindowNative.GetWindowHandle(parentWindow), true);
                    try
                    {
                        IntPtr parentHwnd = WinRT.Interop.WindowNative.GetWindowHandle(parentWindow);
                        SetForegroundWindow(parentHwnd);
                    }
                    catch { }
                };
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SetActiveWindow(IntPtr hWnd);

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern int SetWindowLongW(IntPtr hWnd, int nIndex, int dwNewLong);

        private const int GWL_HWNDPARENT = -8;

        /// <summary>
        /// Method to prevent a window from maximising, even if the user double clicks on the titlebar
        /// </summary>
        /// <param name="window">Window to prevent from maximising</param>
        // LEAK FIX (user: Settings loaded slower every time): a NEW WindowMessageMonitor was
        // created on every call and abandoned — one message hook stacked per open, growing
        // overhead indefinitely. Keep ONE monitor per window: dispose the old before a new one.
        private static readonly System.Collections.Generic.Dictionary<Window, WindowMessageMonitor> _maximiseBlockMonitors
            = new System.Collections.Generic.Dictionary<Window, WindowMessageMonitor>();

        public static void PreventWindowMaximise(Window window)
        {
            // Use WinUIEx to intercept the WM_NCLBUTTONDBLCLK event
            if (_maximiseBlockMonitors.TryGetValue(window, out WindowMessageMonitor existing))
            {
                existing.Dispose();
                _maximiseBlockMonitors.Remove(window);
            }

            var monitor = new WindowMessageMonitor(window);
            _maximiseBlockMonitors[window] = monitor;
            monitor.WindowMessageReceived += (s, e) =>
            {
                int WM_NCLBUTTONDBLCLK = 0x00A3;

                if (e.Message.MessageId == WM_NCLBUTTONDBLCLK)
                {
                    e.Handled = true;
                    e.Result = IntPtr.Zero;
                }
            };
        }

    }
}
