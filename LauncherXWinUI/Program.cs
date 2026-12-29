using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace LauncherXWinUI
{
    public class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            bool isRedirect = DecideRedirection();

            if (!isRedirect)
            {
                // Continue launching application as normal if a second instance is not running
                Application.Start((p) =>
                {
                    var context = new DispatcherQueueSynchronizationContext(
                        DispatcherQueue.GetForCurrentThread());
                    SynchronizationContext.SetSynchronizationContext(context);
                    _ = new App();
                });
            }

            return 0;
        }

        /// <summary>
        /// Determines if an instance of LauncherX is already running, by registering a unique key.
        /// If the app is already running, we can then redirect the program launch to activate 
        /// the already running instance in Main()
        /// https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/applifecycle/applifecycle-single-instance
        /// </summary>
        /// <returns></returns>
        private static bool DecideRedirection()
        {
            bool isRedirect = false;
            AppActivationArguments args = AppInstance.GetCurrent().GetActivatedEventArgs();
            ExtendedActivationKind kind = args.Kind;
            AppInstance keyInstance = AppInstance.FindOrRegisterForKey("ClickPhaseLauncherX");

            if (keyInstance.IsCurrent)
            {
                // An existing running instance of LauncherX does not exist, continue the activation.
                // Also listen for future activations that get redirected here from second instances
                // (e.g. the user double-clicks a desktop shortcut while LauncherX is minimised to
                // the system tray). When that happens we must bring the window back up.
                keyInstance.Activated += OnActivated;
            }
            else
            {
                RedirectActivationTo(args, keyInstance);
                isRedirect = true;
            }

            return isRedirect;
        }

        /// <summary>
        /// Handles activations that are redirected to this (already-running) instance from a
        /// second instance of LauncherX — for example when the user launches LauncherX from a
        /// desktop shortcut while it is minimised to the system tray. This fires on a
        /// background thread, so the actual window activation is marshaled onto the UI thread
        /// inside App.ActivateFromRedirection().
        /// </summary>
        private static void OnActivated(object sender, AppActivationArguments args)
        {
            App.ActivateFromRedirection();
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateEvent(
        IntPtr lpEventAttributes, bool bManualReset,
        bool bInitialState, string lpName);

        [DllImport("kernel32.dll")]
        private static extern bool SetEvent(IntPtr hEvent);

        [DllImport("ole32.dll")]
        private static extern uint CoWaitForMultipleObjects(
            uint dwFlags, uint dwMilliseconds, ulong nHandles,
            IntPtr[] pHandles, out uint dwIndex);

        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr hObject);

        private static IntPtr redirectEventHandle = IntPtr.Zero;

        /// <summary>
        /// Bring an existing instance of LauncherX into the foreground, and do not launch a second instance of LauncherX
        /// </summary>
        /// <param name="args">Activation args</param>
        /// <param name="keyInstance">The key used to check if LauncherX is already running, in DecideRedirection()</param>
        public static void RedirectActivationTo(AppActivationArguments args,
                                                AppInstance keyInstance)
        {
            redirectEventHandle = CreateEvent(IntPtr.Zero, true, false, null);
            Task.Run(() =>
            {
                // Set the event in finally — if the redirect faults, the waiting process used to
                // block on CoWaitForMultipleObjects forever and appear as "app won't open".
                try
                {
                    keyInstance.RedirectActivationToAsync(args).AsTask().Wait();
                }
                catch
                {
                    // Redirect failures are non-fatal; the primary instance simply won't activate.
                }
                finally
                {
                    SetEvent(redirectEventHandle);
                }
            });

            uint CWMO_DEFAULT = 0;
            uint INFINITE = 0xFFFFFFFF;
            _ = CoWaitForMultipleObjects(
               CWMO_DEFAULT, INFINITE, 1,
               [redirectEventHandle], out uint handleIndex);

            if (redirectEventHandle != IntPtr.Zero)
            {
                CloseHandle(redirectEventHandle);
                redirectEventHandle = IntPtr.Zero;
            }

            // Bring the window to the foreground. The primary instance may already have exited
            // (or expose no window), so guard against Process/MainWindowHandle failures here.
            try
            {
                using Process process = Process.GetProcessById((int)keyInstance.ProcessId);
                SetForegroundWindow(process.MainWindowHandle);
            }
            catch
            {
                // Primary instance exited before we could foreground it — nothing to do.
            }
        }

    }
}
