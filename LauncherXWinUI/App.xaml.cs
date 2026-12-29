using LauncherXWinUI.Classes;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using WinUIEx;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace LauncherXWinUI
{
    /// <summary>
    /// Provides application-specific behavior to supplement the default Application class.
    /// </summary>
    public partial class App : Application
    {
        /// <summary>
        /// Tray icon for LauncherX to run in background
        /// </summary>
        private static TrayIcon AppTrayIcon;

        /// <summary>
        /// MainWindow instance
        /// </summary>
        public static MainWindow MainWindow;

        /// <summary>
        /// To register system hot keys to activate LauncherX
        /// </summary>
        public static HotKeyHook ActivationHotKeyHook;

        /// <summary>
        /// DispatcherQueue of the UI thread. Used to marshal calls (e.g. an activation
        /// redirected from a second instance launched via a desktop shortcut) back onto
        /// the UI thread so we can safely show/activate the MainWindow.
        /// </summary>
        public static DispatcherQueue UIDispatcherQueue;

        /// <summary>
        /// Initializes the singleton application object. This is the first line of authored code
        /// executed, and as such is the logical equivalent of main() or WinMain().
        /// </summary>
        public App()
        {
            this.InitializeComponent();

            // Log any otherwise-silent crash (native or background-task) so we can diagnose
            // startup failures that don't reach MainWindow's try/catch.
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                try
                {
                    string log = System.IO.Path.Combine(UserSettingsClass.SettingsDir, "crash.log");
                    System.IO.File.AppendAllText(log, DateTime.Now.ToString("o") + " AppDomain.UnhandledException: " + e.ExceptionObject + "\r\n");
                }
                catch { }
            };
            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                try
                {
                    string log = System.IO.Path.Combine(UserSettingsClass.SettingsDir, "crash.log");
                    System.IO.File.AppendAllText(log, DateTime.Now.ToString("o") + " UnobservedTaskException: " + e.Exception + "\r\n");
                    e.SetObserved();
                }
                catch { }
            };

            // WinUI 3 raises UI-thread failures on its own UnhandledException, NOT on
            // AppDomain.CurrentDomain.UnhandledException. Wire the WinUI one too so the
            // crash.log actually catches the "click on item → app dies" class of bugs.
            try
            {
                Microsoft.UI.Xaml.Application.Current.UnhandledException += (s, e) =>
                {
                    try
                    {
                        string log = System.IO.Path.Combine(UserSettingsClass.SettingsDir, "crash.log");
                        System.IO.File.AppendAllText(log,
                            DateTime.Now.ToString("o") + " Microsoft.UI.Xaml.UnhandledException: "
                            + (e.Exception?.ToString() ?? "<null>")
                            + " | Handled=" + e.Handled + "\r\n");
                        e.Handled = true; // keep the app alive for the next user repro
                    }
                    catch { }
                };
            }
            catch { }

            // Capture the UI thread's DispatcherQueue so that activations redirected from a
            // second instance (e.g. launched from a desktop shortcut) can be marshaled back
            // onto the UI thread before touching the window.
            UIDispatcherQueue = DispatcherQueue.GetForCurrentThread();

            // Configure FilePersistence for WinUIEx to save Window position in Unpackaged apps https://github.com/dotMorten/WinUIEx/issues/61
            WinUIEx.WindowManager.PersistenceStorage = new FilePersistence(Path.Combine(UserSettingsClass.SettingsDir, "windowPlace.json"));

            // Create an instance of HotKeyHook to watch out for activation shortcuts,
            // and create a new event handler for when the activation shortcut (hotkey) is triggered
            ActivationHotKeyHook = new HotKeyHook(0);
            ActivationHotKeyHook.KeyPressed += ActivationHotKeyHook_KeyPressed;
        }
       
        /// <summary>
        /// Creates a new MainWindow (if applicable) and activates the MainWindow
        /// </summary>
        public void GetMainWindow()
        {
            // If there is no window yet (first launch, or the previous one was closed to
            // the tray), create a fresh one. Null out the static reference when it closes
            // so the next call recreates it instead of activating a destroyed window.
            if (MainWindow == null)
            {
                MainWindow = new MainWindow();
                MainWindow.Activate();
                MainWindow.BringToFront();
                return;
            }

            // A window already exists: restore it if it was minimised and bring it forward.
            try
            {
                // If it was hidden to the tray (close-to-tray behaviour), show it again.
                MainWindow.AppWindow.Show();
                if (MainWindow.WindowState == WinUIEx.WindowState.Minimized)
                {
                    MainWindow.WindowState = WinUIEx.WindowState.Normal;
                }
                MainWindow.Activate();
                MainWindow.BringToFront();
            }
            catch
            {
                // The existing window handle is no longer valid (e.g. it was closed to the
                // tray). Recreate it.
                MainWindow = new MainWindow();
                MainWindow.Activate();
                MainWindow.BringToFront();
            }
        }

        /// <summary>
        /// Called when a second instance of LauncherX (e.g. one launched from a desktop
        /// shortcut) redirects its activation to this already-running instance. The
        /// activation event fires on a background thread, so we marshal onto the UI thread
        /// before showing the window.
        /// </summary>
        public static void ActivateFromRedirection()
        {
            if (UIDispatcherQueue == null)
            {
                return;
            }

            UIDispatcherQueue.TryEnqueue(() =>
            {
                if (Application.Current is App app)
                {
                    app.GetMainWindow();
                }
            });
        }

        /// <summary>
        /// Invoked when the application is launched.
        /// </summary>
        /// <param name="args">Details about the launch request and process.</param>
        protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
            // Register a tray icon
            AppTrayIcon = new TrayIcon(1, "Resources\\icon.ico", "LauncherX");
            AppTrayIcon.IsVisible = true;
            AppTrayIcon.Selected += (s, e) => GetMainWindow();
            // A bit messy, but its just UI stuff, so who cares?
            AppTrayIcon.ContextMenu += (w, e) =>
            {
                var flyout = new MenuFlyout();
                flyout.Items.Add(new MenuFlyoutItem() 
                { 
                    Text = "Open LauncherX",
                    Height = 36,
                    Icon = new FontIcon() 
                    { 
                        Glyph="\uE8A7"
                    } 
                });
                ((MenuFlyoutItem)flyout.Items[0]).Click += (s, e) => GetMainWindow();

                flyout.Items.Add(new MenuFlyoutItem() 
                { 
                    Text = "Quit LauncherX", 
                    Height = 36,
                    Icon = new FontIcon()
                    {
                        Glyph = "\uE711"
                    }
                });
                ((MenuFlyoutItem)flyout.Items[1]).Click += (s, e) =>
                {
                    ExitApplication();
                };
                e.Flyout = flyout;
            };

            // Launch MainWindow
            GetMainWindow();

            // Configure the periodic automatic backup timer based on user settings (Issue #33 feature 5).
            // MainWindow.Container_Loaded reads the settings file; configure again there once settings load.
            LauncherXWinUI.Classes.AutoBackupClass.Configure();
        }

        // Activate LauncherX when hot key is triggered
        private void ActivationHotKeyHook_KeyPressed(object sender, KeyPressedEventArgs e)
        {
            GetMainWindow();
        }

        /// <summary>
        /// Exits the application and cleans up the necessary objects
        /// </summary>
        public static void ExitApplication()
        {
            LauncherXWinUI.Classes.AutoBackupClass.Stop();
            AppTrayIcon.Dispose();
            ActivationHotKeyHook.Dispose();
            Application.Current.Exit();
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, System.Text.StringBuilder packageFullName);

        private class FilePersistence : IDictionary<string, object>
        {
            private readonly Dictionary<string, object> _data = new Dictionary<string, object>();
            private readonly string _file;

            public FilePersistence(string filename)
            {
                _file = filename;
                try
                {
                    if (File.Exists(filename))
                    {
                        var jo = System.Text.Json.Nodes.JsonObject.Parse(File.ReadAllText(filename)) as JsonObject;
                        foreach (var node in jo)
                        {
                            if (node.Value is JsonValue jvalue && jvalue.TryGetValue<string>(out string value))
                                _data[node.Key] = value;
                        }
                    }
                }
                catch { }
            }
            private void Save()
            {
                JsonObject jo = new JsonObject();
                foreach (var item in _data)
                {
                    if (item.Value is string s) // In this case we only need string support. TODO: Support other types
                        jo.Add(item.Key, s);
                }
                // WinUIEx persists on every window move/close; an unwritable file/locked disk
                // used to bubble an unhandled exception out of WinUIEx internals and kill the app.
                try
                {
                    File.WriteAllText(_file, jo.ToJsonString());
                }
                catch { }
            }

            public object this[string key] { get => _data[key]; set { _data[key] = value; Save(); } }

            public ICollection<string> Keys => _data.Keys;

            public ICollection<object> Values => _data.Values;

            public int Count => _data.Count;

            public bool IsReadOnly => false;

            public void Add(string key, object value)
            {
                _data.Add(key, value); Save();
            }

            public void Add(KeyValuePair<string, object> item)
            {
                _data.Add(item.Key, item.Value); Save();
            }

            public void Clear()
            {
                _data.Clear(); Save();
            }

            public bool Contains(KeyValuePair<string, object> item) => ((IDictionary<string, object>)_data).Contains(item);

            public bool ContainsKey(string key) => _data.ContainsKey(key);

            public void CopyTo(KeyValuePair<string, object>[] array, int arrayIndex) => ((IDictionary<string, object>)_data).CopyTo(array, arrayIndex);

            public IEnumerator<KeyValuePair<string, object>> GetEnumerator() => _data.GetEnumerator();

            public bool Remove(string key)
            {
                bool removed = _data.Remove(key);
                if (removed) Save();
                return removed;
            }

            public bool Remove(KeyValuePair<string, object> item) => ((IDictionary<string, object>)_data).Remove(item);

            public bool TryGetValue(string key, [MaybeNullWhen(false)] out object value)
            {
                if (_data.TryGetValue(key, out object v))
                {
                    value = v;
                    return true;
                }
                value = null;
                return false;
            }

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }
    }
}
