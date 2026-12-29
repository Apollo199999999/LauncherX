using System;

namespace LauncherXWinUI.Classes
{
    /// <summary>
    /// RIGHT-CLICK RELIABILITY (user: context menus sometimes needed several clicks, "check
    /// that right-click works everywhere instantly"). WinUI 3 occasionally suppresses
    /// RightTapped (pointer capture / container press states / virtualization), so every
    /// context-menu surface now listens to BOTH RightTapped AND ContextRequested — the two
    /// triggers fire back-to-back for one physical right-click, and this helper makes the
    /// duplicate harmless: only the first trigger within the dedup window shows the menu.
    /// </summary>
    internal static class ContextMenuDedup
    {
        private static readonly DateTime _epoch = DateTime.MinValue;
        private static DateTime _lastShowUtc = _epoch;

        /// <summary>True when a menu may be shown now (no menu shown in the last 400ms).</summary>
        public static bool ShouldShow()
        {
            try
            {
                return (DateTime.UtcNow - _lastShowUtc).TotalMilliseconds > 400;
            }
            catch { return true; }
        }

        /// <summary>Records that a context menu is being shown right now.</summary>
        public static void MarkShown()
        {
            try { _lastShowUtc = DateTime.UtcNow; } catch { }
        }
    }
}
