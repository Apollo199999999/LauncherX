using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace LauncherXWinUI.Classes
{
    /// <summary>
    /// Detects the keyboard layout (input language) of the foreground window's thread, so the UI
    /// can show a small "EN" / "FA" style indicator (Issue #33/14).
    /// </summary>
    public static class KeyboardLayoutHelper
    {
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern IntPtr GetKeyboardLayout(uint idThread);

        /// <summary>
        /// Returns a short uppercase code (e.g. "EN", "FA", "AR", "DE") for the keyboard layout
        /// currently active in the foreground window. Falls back to "EN" on any error.
        /// </summary>
        public static string GetActiveLayoutCode()
        {
            try
            {
                IntPtr fgWindow = GetForegroundWindow();
                uint threadId = GetWindowThreadProcessId(fgWindow, out _);
                IntPtr hkl = GetKeyboardLayout(threadId);

                // The low word of the HKL is the language identifier (LCID).
                int langId = (int)((long)hkl & 0xFFFF);

                CultureInfo culture = new CultureInfo(langId);
                // TwoLetterISOLanguageName gives e.g. "en", "fa", "ar". Uppercase for display.
                string code = culture.TwoLetterISOLanguageName;
                if (string.IsNullOrEmpty(code) || code == "iv")
                {
                    return "EN";
                }
                return code.ToUpperInvariant();
            }
            catch
            {
                return "EN";
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr LoadKeyboardLayout(string pwszKLID, uint Flags);

        [DllImport("user32.dll")]
        private static extern IntPtr ActivateKeyboardLayout(IntPtr hkl, uint Flags);

        [DllImport("user32.dll")]
        private static extern int GetKeyboardLayoutList(int nBuff, IntPtr[] lpList);

        private const uint KLF_ACTIVATE = 0x00000001;

        /// <summary>
        /// Cycles to the next installed keyboard layout for the foreground window's thread (user request #9).
        /// Returns the new layout code, or null on failure.
        /// </summary>
        public static string CycleToNextLayout()
        {
            try
            {
                // Enumerate installed layouts
                int count = GetKeyboardLayoutList(0, null);
                if (count <= 0)
                {
                    return null;
                }
                IntPtr[] layouts = new IntPtr[count];
                GetKeyboardLayoutList(count, layouts);

                // Find current index
                IntPtr fgWindow = GetForegroundWindow();
                uint threadId = GetWindowThreadProcessId(fgWindow, out _);
                IntPtr current = GetKeyboardLayout(threadId);

                int currentIndex = -1;
                for (int i = 0; i < layouts.Length; i++)
                {
                    if (layouts[i] == current)
                    {
                        currentIndex = i;
                        break;
                    }
                }

                IntPtr next = layouts[(currentIndex + 1) % layouts.Length];
                ActivateKeyboardLayout(next, KLF_ACTIVATE);

                int langId = (int)((long)next & 0xFFFF);
                CultureInfo culture = new CultureInfo(langId);
                string code = culture.TwoLetterISOLanguageName;
                if (string.IsNullOrEmpty(code) || code == "iv")
                {
                    return "EN";
                }
                return code.ToUpperInvariant();
            }
            catch
            {
                return null;
            }
        }
    }
}
