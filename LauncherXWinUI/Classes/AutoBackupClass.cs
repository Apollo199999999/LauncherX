using System;
using CommunityToolkit.WinUI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using System.Threading.Tasks;

namespace LauncherXWinUI.Classes
{
    /// <summary>
    /// Handles the periodic automatic backup feature (Issue #33 feature 5, 7, 8).
    /// Uses a DispatcherTimer on the UI thread so it integrates cleanly with the WinUI app
    /// lifecycle. Reads its configuration (enabled / interval / max count / location) from
    /// UserSettingsClass each time it is (re)configured.
    ///
    /// Startup catch-up (Issue #33/8): the interval is measured against the wall-clock time of the
    /// LAST backup (persisted in UserSettingsClass.LastBackupUtc), not against when the app was
    /// launched. So if the app was closed across a due interval, Configure() creates a backup
    /// immediately on the next start, then schedules the next tick relative to "now".
    /// </summary>
    public static class AutoBackupClass
    {
        private static DispatcherTimer _timer;

        /// <summary>
        /// The interval the timer currently runs with. Used by the Settings window to show a
        /// live "last backup / next backup" hint without recomputing the logic here.
        /// </summary>
        public static TimeSpan CurrentInterval { get; private set; } = TimeSpan.FromHours(24);

        /// <summary>
        /// (Re)configures the automatic backup timer based on the current UserSettingsClass values.
        /// Call this on startup and whenever the auto-backup settings change.
        /// </summary>
        public static void Configure()
        {
            // Stop and dispose any existing timer first
            Stop();

            if (!UserSettingsClass.AutoBackupEnabled)
            {
                return;
            }

            // MINUTES FIRST (user request: minute/hour/day/week/month presets): when the
            // minutes interval is set (> 0) it wins over the legacy hours field. DispatcherTimer's
            // minimum interval is 1 tick, so sub-second values are clamped to 1 second.
            double intervalMinutes = UserSettingsClass.AutoBackupIntervalMinutes;
            if (intervalMinutes <= 0)
            {
                // Legacy fallback: old settings files only carry the hours field.
                intervalMinutes = UserSettingsClass.AutoBackupIntervalHours * 60.0;
            }
            if (intervalMinutes < 0.0167) // ~1 second floor
            {
                intervalMinutes = 0.0167;
            }

            TimeSpan interval = TimeSpan.FromMinutes(intervalMinutes);
            CurrentInterval = interval;

            // Startup catch-up: if a backup is already overdue (the time since the last backup is
            // greater than or equal to the interval), take one now. This covers the case where the
            // app was closed while a backup was due.
            DateTime last = UserSettingsClass.LastBackupUtc;
            bool overdue = last == DateTime.MinValue || (DateTime.UtcNow - last) >= interval;
            if (overdue)
            {
                // Startup catch-up: off the UI thread — Configure() runs during startup and the
                // old synchronous RunBackup() zipped (and froze) the UI thread right there.
                _ = RunBackupAsync();
            }

            // PERSISTENT SCHEDULE (user request #10: closing/relaunching the app must NOT reset
            // the countdown): the FIRST tick fires at the time still REMAINING relative to the
            // last backup's wall-clock time, so a 24h schedule stays anchored even across
            // restarts. Subsequent ticks use the full interval.
            double remainingMinutes = intervalMinutes;
            if (last != DateTime.MinValue && !overdue)
            {
                remainingMinutes = intervalMinutes - (DateTime.UtcNow - last).TotalMinutes;
                if (remainingMinutes < 0.5) remainingMinutes = 0.5;
            }

            _timer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMinutes(remainingMinutes)
            };
            _timer.Tick += Timer_Tick;
            _timer.Start();
        }

        private static void Timer_Tick(object sender, object e)
        {
            // Fire-and-forget: RunBackup is async and off-loads the zipping to a background
            // thread, so the UI thread is never blocked by a DispatcherTimer tick.
            _ = RunBackupAsync();

            // After the catch-up/short first tick, re-arm with the FULL interval so the
            // schedule stays regular.
            try
            {
                if (_timer != null && _timer.Interval != CurrentInterval)
                {
                    _timer.Stop();
                    _timer.Interval = CurrentInterval;
                    _timer.Start();
                }
            }
            catch { }
        }

        /// <summary>
        /// Persists current settings AND items, flushes pending background writes, then creates
        /// a backup on a background thread. CreateBackup() itself updates LastBackupUtc and
        /// writes settings, so the next startup knows when the last backup ran.
        ///
        /// Previously RunBackup only wrote the settings file and zipped on the UI thread —
        /// items changed since the last save were missing from the backup and the UI froze
        /// while zipping (root cause of "auto backup doesn't work / misses items").
        /// </summary>
        public static async Task RunBackupAsync()
        {
            try
            {
                // If the previous tick died mid-write it can leave a PARTIAL zip behind; every
                // new tick would then fail on ZipFile.Open() while that corrupt file exists and
                // backups would silently stop forever (root cause of "backup doesn't work").
                // Remove any leftover in-progress file before creating the next backup.
                try
                {
                    string tmp = System.IO.Path.Combine(
                        UserSettingsClass.GetEffectiveBackupDir(), CreateBackupTempFileName);
                    if (System.IO.File.Exists(tmp))
                    {
                        System.IO.File.Delete(tmp);
                    }
                }
                catch { }

                // Persist the LIVE grid state (items may have changed since the last save) —
                // must run on the UI thread because it serialises live controls.
                var dq = LauncherXWinUI.App.UIDispatcherQueue;
                if (dq != null)
                {
                    await dq.EnqueueAsync(() =>
                    {
                        UserSettingsClass.WriteSettingsFile();
                        LauncherXWinUI.App.MainWindow?.SaveItems();
                    });
                }
                else
                {
                    // No UI thread (shouldn't happen in practice) — persist settings only.
                    UserSettingsClass.WriteSettingsFile();
                }

                // Wait for the background item writes to land on disk before zipping
                UserSettingsClass.FlushPendingTabSaves();

                // Zip on a background thread (never block the UI thread)
                await System.Threading.Tasks.Task.Run(() => UserSettingsClass.CreateBackup());
            }
            catch
            {
                // Never let a backup failure crash the app
            }
        }

        /// <summary>
        /// File name CreateBackup() writes to first, before atomically renaming to the final
        /// timestamped zip. Only relevant for detecting stale in-progress backups.
        /// </summary>
        internal const string CreateBackupTempFileName = "backup_in_progress.zip";

        /// <summary>
        /// Stops and disposes the backup timer, if running.
        /// </summary>
        public static void Stop()
        {
            if (_timer != null)
            {
                _timer.Stop();
                _timer.Tick -= Timer_Tick;
                _timer = null;
            }
        }
    }
}
