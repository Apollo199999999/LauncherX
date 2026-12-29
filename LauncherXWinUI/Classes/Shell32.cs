using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LauncherXWinUI.Classes
{
    /// <summary>
    /// Shell32 Class, to contain functions for long ass Win32 API GARBAGE
    /// WHY THE FUCK DO I STILL HAVE TO DO THIS, I THOUGHT WINAPPSDK WAS SUPPOSED TO BE A FUCKING REPLACEMENT FOR THIS
    /// STOP MAKING MORE USELESS AIS MICROSOFT, FOCUS ON MAKING ACTUAL PROPER WINDOWS DEV TOOLS PLEASE FOR FUCKS SAKE
    /// </summary>
    public static class Shell32
    {
        public const int SHIL_LARGE = 0x0;
        public const int SHIL_SMALL = 0x1;
        public const int SHIL_EXTRALARGE = 0x2;
        public const int SHIL_SYSSMALL = 0x3;
        public const int SHIL_JUMBO = 0x4;
        public const int SHIL_LAST = 0x4;
        public const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;

        public const int ILD_TRANSPARENT = 0x00000001;
        public const int ILD_IMAGE = 0x00000020;

        [DllImport("shell32.dll", EntryPoint = "#727")]
        public extern static int SHGetImageList(int iImageList, ref Guid riid, ref IImageList ppv);

        [DllImport("user32.dll", EntryPoint = "DestroyIcon", SetLastError = true)]
        public static unsafe extern int DestroyIcon(IntPtr hIcon);

        [DllImport("shell32.dll")]
        public static extern uint SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)] object iUnknown, out IntPtr ppidl);

        // DWM window attributes (Windows 11 22000+): used to switch off the 1-2 px white DWM
        // border that otherwise frames the borderless fullscreen window.
        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        // Used to minimize/restore the Settings window alongside the main window without
        // stealing activation from the main window's own minimize transition.
        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hwnd, int nCmdShow);

        // CharSet.Unicode: the ANSI marshalling converted non-ANSI paths (Persian/CJK/emoji) to
        // '?' and SHGetFileInfo failed on them (blank/wrong icon for every non-image file).
        [DllImport("Shell32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SHGetFileInfo(
            string pszPath,
            uint dwFileAttributes,
            ref SHFILEINFO psfi,
            uint cbFileInfo,
            uint uFlags
        );

        [DllImport("User32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool EnableWindow(IntPtr hWnd, bool bEnable);

        // ================= CURSOR HELPERS (context-menu resize-cursor fix) =================

        [DllImport("User32.dll")]
        private static extern IntPtr LoadCursor(IntPtr hInstance, IntPtr lpCursorName);

        [DllImport("User32.dll")]
        private static extern bool SetCursor(IntPtr hCursor);

        // IDC_ARROW = standard arrow cursor resource (MAKEINTRESOURCE(32512)).
        private static readonly IntPtr IDC_ARROW = new IntPtr(32512);

        /// <summary>
        /// Forces the standard ARROW cursor for the calling thread (RESIZE-CURSOR FIX:
        /// right after a context menu opens, the popup's edge grips leave the mouse
        /// showing the composite SIZE cursor until the next mouse-move; setting the
        /// arrow explicitly right when the menu opens clears it immediately).
        /// The cursor set here applies until the next Win32/WPF cursor evaluation
        /// (any mouse move re-evaluates it as usual).
        /// </summary>
        public static void SetArrowCursor()
        {
            try
            {
                IntPtr arrow = LoadCursor(IntPtr.Zero, IDC_ARROW);
                if (arrow != IntPtr.Zero)
                {
                    SetCursor(arrow);
                }
            }
            catch { }
        }

        // ================= DRAG GHOST POSITION POLLING (Win32) =================

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("User32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("User32.dll")]
        public static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

        // NOTE: GetDpiForWindow is already declared above (returns uint).

        [DllImport("wininet.dll")]
        public extern static bool InternetGetConnectedState(out int Description, int ReservedValue);

        // THANK GOD FOR STACKOVERFLOW: https://stackoverflow.com/questions/28525925/get-icon-128128-file-type-c-sharp/28530403#28530403
        // Get high-resolution icon index of a file using Shell32/Win32 API
        public static int GetFileIconIndex(string pszFile)
        {
            SHFILEINFO sfi = new SHFILEINFO();
            Shell32.SHGetFileInfo(pszFile
                , 0
                , ref sfi
                , (uint)System.Runtime.InteropServices.Marshal.SizeOf(sfi)
                , (uint)(SHGFI.SysIconIndex | SHGFI.LargeIcon | SHGFI.UseFileAttributes));
            return sfi.iIcon;
        }

        // Get high-resolution icon index of a folder using Shell32/Win32 API
        public static int GetFolderIconIndex(string pszFolder)
        {
            SHFILEINFO sfi = new SHFILEINFO();
            Shell32.SHGetFileInfo(pszFolder
                , FILE_ATTRIBUTE_DIRECTORY
                , ref sfi
                , (uint)System.Runtime.InteropServices.Marshal.SizeOf(sfi)
                , (uint)(SHGFI.SysIconIndex | SHGFI.LargeIcon | SHGFI.UseFileAttributes));
            return sfi.iIcon;
        }

        // 256*256
        public static IntPtr GetJumboIcon(int iImage)
        {
            const string IID_IImageList2 = "192B9D83-50FC-457B-90A0-2B82A8B5DAE1";

            IImageList spiml = null;
            Guid guil = new Guid(IID_IImageList2);//or IID_IImageList

            IntPtr hIcon = IntPtr.Zero;

            int hr = Shell32.SHGetImageList(Shell32.SHIL_JUMBO, ref guil, ref spiml);
            if (hr != 0 || spiml == null)
            {
                // SHGetImageList failed — return a null handle rather than dereferencing a null
                // COM pointer (which used to throw a NullReferenceException per failed icon).
                return IntPtr.Zero;
            }

            try
            {
                spiml.GetIcon(iImage, Shell32.ILD_TRANSPARENT | Shell32.ILD_IMAGE, ref hIcon); //
            }
            finally
            {
                // The COM image list is shared system state acquired per call; release it so it
                // doesn't leak once per icon extraction.
                if (spiml != null)
                {
                    Marshal.ReleaseComObject(spiml);
                }
            }

            return hIcon;
        }

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool SetPropW(IntPtr hWnd, string lpString, IntPtr hData);

        /// <summary>
		///	Checks if the taskbar is set to auto-hide.
		/// </summary>
		public static bool IsAutoHideTaskbarEnabled()
        {
            const string registryKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StuckRects3";
            const string valueName = "Settings";

            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(registryKey);

            var value = key?.GetValue(valueName) as byte[];

            // The least significant bit of the 9th byte controls the auto-hide setting
            // (guard the length: a truncated Settings blob used to throw IndexOutOfRangeException
            // straight from the MainWindow constructor and crash startup).
            return value != null && value.Length > 8 && ((value[8] & 0x01) == 1);
        }

        // Get DPI
        [DllImport("User32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern int GetDpiForWindow(IntPtr hwnd);
     
        public static int GetDPI(Window window)
        {
            IntPtr hWnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
            int dpi = GetDpiForWindow(hWnd);
            return dpi;
        }

        /// <summary>
        /// Sets LauncherX to run on Windows startup using Registry
        /// </summary>
        public static void InstallAppOnStartUp()
        {
            try
            {
                UninstallAppOnStartUp();

                // Dispose the key — an undisposed RegistryKey leaked a registry handle every
                // time the startup setting was applied.
                using Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run", true);
                if (key != null)
                {
                    key.SetValue("LauncherX", System.Environment.ProcessPath);
                }
            }
            catch { }
        }

        /// <summary>
        /// Removes LauncherX from running on Windows startup using Registry
        /// </summary>
        public static void UninstallAppOnStartUp()
        {
            try
            {
                // Dispose the key — an undisposed RegistryKey leaked a registry handle every
                // time the startup setting was toggled.
                using Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run", true);

                if (key != null && key.GetValue("LauncherX") != null)
                {
                    key.DeleteValue("LauncherX");
                }
            }
            catch { }
        }
    }

    [Flags]
    enum SHGFI : uint
    {
        /// <summary>get icon</summary>
        Icon = 0x000000100,
        /// <summary>get display name</summary>
        DisplayName = 0x000000200,
        /// <summary>get type name</summary>
        TypeName = 0x000000400,
        /// <summary>get attributes</summary>
        Attributes = 0x000000800,
        /// <summary>get icon location</summary>
        IconLocation = 0x000001000,
        /// <summary>return exe type</summary>
        ExeType = 0x000002000,
        /// <summary>get system icon index</summary>
        SysIconIndex = 0x000004000,
        /// <summary>put a link overlay on icon</summary>
        LinkOverlay = 0x000008000,
        /// <summary>show icon in selected state</summary>
        Selected = 0x000010000,
        /// <summary>get only specified attributes</summary>
        Attr_Specified = 0x000020000,
        /// <summary>get large icon</summary>
        LargeIcon = 0x000000000,
        /// <summary>get small icon</summary>
        SmallIcon = 0x000000001,
        /// <summary>get open icon</summary>
        OpenIcon = 0x000000002,
        /// <summary>get shell size icon</summary>
        ShellIconSize = 0x000000004,
        /// <summary>pszPath is a pidl</summary>
        PIDL = 0x000000008,
        /// <summary>use passed dwFileAttribute</summary>
        UseFileAttributes = 0x000000010,
        /// <summary>apply the appropriate overlays</summary>
        AddOverlays = 0x000000020,
        /// <summary>Get the index of the overlay in the upper 8 bits of the iIcon</summary>
        OverlayIndex = 0x000000040,
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SHFILEINFO
    {
        public const int NAMESIZE = 80;
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    };


    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int left, top, right, bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        int x;
        int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct IMAGELISTDRAWPARAMS
    {
        public int cbSize;
        public IntPtr himl;
        public int i;
        public IntPtr hdcDst;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public int xBitmap;    // x offest from the upperleft of bitmap
        public int yBitmap;    // y offset from the upperleft of bitmap
        public int rgbBk;
        public int rgbFg;
        public int fStyle;
        public int dwRop;
        public int fState;
        public int Frame;
        public int crEffect;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct IMAGEINFO
    {
        public IntPtr hbmImage;
        public IntPtr hbmMask;
        public int Unused1;
        public int Unused2;
        public RECT rcImage;
    }
    [ComImportAttribute()]
    [GuidAttribute("46EB5926-582E-4017-9FDF-E8998DAA0950")]
    [InterfaceTypeAttribute(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IImageList
    {
        [PreserveSig]
        int Add(
        IntPtr hbmImage,
        IntPtr hbmMask,
        ref int pi);

        [PreserveSig]
        int ReplaceIcon(
        int i,
        IntPtr hicon,
        ref int pi);

        [PreserveSig]
        int SetOverlayImage(
        int iImage,
        int iOverlay);

        [PreserveSig]
        int Replace(
        int i,
        IntPtr hbmImage,
        IntPtr hbmMask);

        [PreserveSig]
        int AddMasked(
        IntPtr hbmImage,
        int crMask,
        ref int pi);

        [PreserveSig]
        int Draw(
        ref IMAGELISTDRAWPARAMS pimldp);

        [PreserveSig]
        int Remove(
    int i);

        [PreserveSig]
        int GetIcon(
        int i,
        int flags,
        ref IntPtr picon);

        [PreserveSig]
        int GetImageInfo(
        int i,
        ref IMAGEINFO pImageInfo);

        [PreserveSig]
        int Copy(
        int iDst,
        IImageList punkSrc,
        int iSrc,
        int uFlags);

        [PreserveSig]
        int Merge(
        int i1,
        IImageList punk2,
        int i2,
        int dx,
        int dy,
        ref Guid riid,
        ref IntPtr ppv);

        [PreserveSig]
        int Clone(
        ref Guid riid,
        ref IntPtr ppv);

        [PreserveSig]
        int GetImageRect(
        int i,
        ref RECT prc);

        [PreserveSig]
        int GetIconSize(
        ref int cx,
        ref int cy);

        [PreserveSig]
        int SetIconSize(
        int cx,
        int cy);

        [PreserveSig]
        int GetImageCount(
    ref int pi);

        [PreserveSig]
        int SetImageCount(
        int uNewCount);

        [PreserveSig]
        int SetBkColor(
        int clrBk,
        ref int pclr);

        [PreserveSig]
        int GetBkColor(
        ref int pclr);

        [PreserveSig]
        int BeginDrag(
        int iTrack,
        int dxHotspot,
        int dyHotspot);

        [PreserveSig]
        int EndDrag();

        [PreserveSig]
        int DragEnter(
        IntPtr hwndLock,
        int x,
        int y);

        [PreserveSig]
        int DragLeave(
        IntPtr hwndLock);

        [PreserveSig]
        int DragMove(
        int x,
        int y);

        [PreserveSig]
        int SetDragCursorImage(
        ref IImageList punk,
        int iDrag,
        int dxHotspot,
        int dyHotspot);

        [PreserveSig]
        int DragShowNolock(
        int fShow);

        [PreserveSig]
        int GetDragImage(
        ref POINT ppt,
        ref POINT pptHotspot,
        ref Guid riid,
        ref IntPtr ppv);

        [PreserveSig]
        int GetItemFlags(
        int i,
        ref int dwFlags);

        [PreserveSig]
        int GetOverlayImage(
        int iOverlay,
        ref int piIndex);
    };
}
