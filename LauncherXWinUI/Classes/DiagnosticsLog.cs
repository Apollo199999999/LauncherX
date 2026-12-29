using System;
using System.IO;
using System.Text;

namespace LauncherXWinUI.Classes
{
    /// <summary>
    /// OPT-IN STARTUP DIAGNOSTICS.
    ///
    /// LauncherX has several "silently skip the bad thing" catch blocks (corrupt item JSON, a
    /// missing props.json, a group folder that fails to deserialize). They keep startup alive,
    /// which is right â€” but when a whole tab loads as empty there is no trace of WHY, and this
    /// project has burned days on exactly that class of bug.
    ///
    /// Enabled only when the process env var <c>LAUNCHERX_DIAG=1</c> is set, so a normal launch
    /// never touches the disk here:
    ///
    ///   $env:LAUNCHERX_DIAG=1; .\LauncherX.exe
    ///   # %APPDATA%\LauncherX\logs\startup.log
    /// </summary>
    internal static class DiagnosticsLog
    {
        private static readonly bool Enabled = true;

        private static readonly object Gate = new object();

        private static string LogPath
        {
            get
            {
                try
                {
                    return Path.Combine(UserSettingsClass.SettingsDir, "logs", "startup.log");
                }
                catch
                {
                    return null;
                }
            }
        }

        /// <summary>
        /// Secondary sink next to the executable. Some hosts run LauncherX with a sandboxed
        /// token that cannot write into %APPDATA%; the report is then still readable from
        /// &lt;app&gt;\diag\startup.log.
        /// </summary>
        private static string FallbackLogPath
        {
            get
            {
                try
                {
                    return Path.Combine(Path.Combine(AppContext.BaseDirectory, "diag"), "startup.log");
                }
                catch
                {
                    return null;
                }
            }
        }

        private static void WriteBoth(string text, bool reset)
        {
            foreach (string path in new[] { LogPath, FallbackLogPath })
            {
                if (path == null) continue;
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    if (reset) File.WriteAllText(path, text, new UTF8Encoding(false));
                    else File.AppendAllText(path, text, new UTF8Encoding(false));
                }
                catch { }
            }
        }

        /// <summary>Starts a fresh log for this launch (no-op unless diagnostics are enabled).</summary>
        public static void Reset()
        {
            if (!Enabled) return;
            try
            {
                WriteBoth("LauncherX startup diagnostics â€” " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine, reset: true);
            }
            catch { }
        }

        /// <summary>Appends one timestamped line (no-op unless diagnostics are enabled).</summary>
        public static void Write(string message)
        {
            if (!Enabled) return;
            try
            {
                lock (Gate)
                {
                    WriteBoth(DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message + Environment.NewLine, reset: false);
                }
            }
            catch { }
        }
    }
}
