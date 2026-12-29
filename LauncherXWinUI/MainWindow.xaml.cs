using CommunityToolkit.WinUI;
using LauncherXWinUI.Classes;
using LauncherXWinUI.Controls.Dialogs;
using LauncherXWinUI.Controls.GridViewItems;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace LauncherXWinUI
{
    /// <summary>
    /// An empty window that can be used on its own or navigated to within a Frame.
    /// </summary>
    public sealed partial class MainWindow : WinUIEx.WindowEx
    {
        /// <summary>
        /// To watch for changes in linked folders
        /// </summary>
        public MultiFileSystemWatcher multiFileSystemWatcher = new MultiFileSystemWatcher();

        /// <summary>
        /// Guards against data loss (Issue #33 follow-up): the initial item load is async, so any
        /// save that fires before it finishes would wipe the tab directory and rewrite it empty.
        /// We only allow saves once the initial load has completed.
        /// </summary>
        private bool _initialLoadComplete = false;

        public MainWindow()
        {
            this.InitializeComponent();

            // Follow the main window's presenter state so the Settings window minimizes and
            // restores together with it (user: "when the UI window is minimized the settings
            // window is not minimized"). Hooked here, once per main window instance.
            try { this.AppWindow.Changed += MainAppWindow_Changed; } catch { }

            // FONT-INDEPENDENT SEARCH ICON: now declared in XAML (MainWindow.xaml) as a
            // PathIcon whose ContentTemplate hosts VectorSnappedIcon Family="Search" ï¿½
            // the pixel-snapped vector engine. Do NOT overwrite QueryIcon here.

            // ESC TOOLTIP FIX (user: hovering the top of the window showed an "Esc" bubble):
            // that bubble is the key-tip advertised for the ESC KeyboardAccelerator attached to
            // the Container grid. Hide accelerator key-tips on the host content and the grid.
            try
            {
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAcceleratorKey(this.Content, "");
                // KeyboardAcceleratorPlacementMode lives in Microsoft.UI.Xaml.Input (WinUI 3).
                this.Content.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
            }
            catch { }

            // ESC exits multi-select mode (user request: ESC should leave group multi-select).
            // Window itself has no KeyDown/KeyboardAccelerators; subscribe on the root Container grid.
            if (Container != null)
            {
                Container.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
                var escAccel = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
                {
                    Key = Windows.System.VirtualKey.Escape
                };
                escAccel.Invoked += (s, args) =>
                {
                    if (ItemsGridView.SelectionMode == ListViewSelectionMode.Multiple)
                    {
                        ExitMultiSelectMode();
                        args.Handled = true;
                    }
                };
                Container.KeyboardAccelerators.Add(escAccel);
                Container.IsTabStop = true;

                // UNDO/REDO SHORTCUTS (Ctrl+Z / Ctrl+Y): global accelerators on the window
                // root so they work regardless of which control has focus. They are skipped
                // while a text box has focus (Ctrl+Z there means "undo typing", not "undo
                // item changes") and are debounced against repeats (holding the keys must
                // not undo 30 snapshots per second).
                var undoAccel = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
                {
                    Key = Windows.System.VirtualKey.Z,
                    Modifiers = Windows.System.VirtualKeyModifiers.Control
                };
                undoAccel.Invoked += (s, args) =>
                {
                    if (IsTextBoxFocused()) { args.Handled = false; return; }
                    _ = UndoAsync();
                    args.Handled = true;
                };
                Container.KeyboardAccelerators.Add(undoAccel);

                var redoAccel = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
                {
                    Key = Windows.System.VirtualKey.Y,
                    Modifiers = Windows.System.VirtualKeyModifiers.Control
                };
                redoAccel.Invoked += (s, args) =>
                {
                    if (IsTextBoxFocused()) { args.Handled = false; return; }
                    _ = RedoAsync();
                    args.Handled = true;
                };
                Container.KeyboardAccelerators.Add(redoAccel);

                // MOUSE BACK BUTTON exits multi-select mode (user request: pressing the
                // thumb button 2 / "back" mouse button must behave like ESC). The back
                // key maps to XButton2 → VirtualKey.GoBack in XAML. The same handler also
                // covers the keyboard BrowserBack key.
                var backAccel = new Microsoft.UI.Xaml.Input.KeyboardAccelerator
                {
                    Key = Windows.System.VirtualKey.GoBack
                };
                backAccel.Invoked += (s, args) =>
                {
                    if (ItemsGridView.SelectionMode == ListViewSelectionMode.Multiple)
                    {
                        ExitMultiSelectMode();
                        args.Handled = true;
                    }
                };
                Container.KeyboardAccelerators.Add(backAccel);

                // BELT-AND-BRACES (accelerators can be unreliable for mouse-mapped keys):
                // a handled-eventsToo PointerPressed hook catches the raw XButton2 press
                // wherever it lands in the window (grid, tiles, titlebar strip...). Attached
                // to the WINDOW ROOT so even input that a control marks Handled still
                // reaches the check.
                Microsoft.UI.Xaml.Input.PointerEventHandler backBtnHandler = (s, args) =>
                {
                    try
                    {
                        var pt = args.GetCurrentPoint(null);
                        if (pt.Properties.PointerUpdateKind ==
                            Microsoft.UI.Input.PointerUpdateKind.XButton2Pressed)
                        {
                            if (ItemsGridView.SelectionMode == ListViewSelectionMode.Multiple)
                            {
                                ExitMultiSelectMode();
                                args.Handled = true;
                            }
                        }
                    }
                    catch { }
                };
                if (Content is Microsoft.UI.Xaml.UIElement rootElement)
                {
                    rootElement.RemoveHandler(
                        Microsoft.UI.Xaml.UIElement.PointerPressedEvent, backBtnHandler);
                    rootElement.AddHandler(
                        Microsoft.UI.Xaml.UIElement.PointerPressedEvent, backBtnHandler,
                        handledEventsToo: true);
                }
                Container.RemoveHandler(
                    Microsoft.UI.Xaml.UIElement.PointerPressedEvent, backBtnHandler);
                Container.AddHandler(
                    Microsoft.UI.Xaml.UIElement.PointerPressedEvent, backBtnHandler,
                    handledEventsToo: true);
            }
            ItemsGridView.Items.VectorChanged += ItemsGridViewItems_VectorChanged;
            // MULTI-SELECT SNAPSHOT (selection keeper): the ListView clears/rewrites the
            // selection as soon as the drag starts, so the batch has to be captured on
            // PointerPressed — otherwise "select two, then drag" carries only one item.
            ItemsGridView.AddHandler(
                Microsoft.UI.Xaml.UIElement.PointerPressedEvent,
                new Microsoft.UI.Xaml.Input.PointerEventHandler(ItemsGridView_PointerPressedSnapshot),
                handledEventsToo: true);
            ItemsGridView.DragEnter += ItemsGridView_MultiReorderDragEnter;
            ItemsGridView.DragLeave += ItemsGridView_MultiReorderDragLeave;

            // ---------------------------------------------------------------------------
            // POINTER-DRIVEN DRAG (see MainWindow.DragSession.cs).
            //
            // The ListView's drag machinery is switched OFF for good: it raises
            // DragItemsStarting only sometimes, never raises DragOver here, freezes the UI thread
            // while an OS drag loop runs and steals the pointer capture. Plain pointer events are
            // always delivered, never freeze anything, and keep the cards exactly under the
            // cursor. This is the "redesign" the gesture needed.
            // ---------------------------------------------------------------------------
            ItemsGridView.CanDragItems = false;
            ItemsGridView.CanReorderItems = false;
            ItemsGridView.AddHandler(
                Microsoft.UI.Xaml.UIElement.PointerPressedEvent,
                new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => OnGridPointerPressed(e)),
                handledEventsToo: true);
            ItemsGridView.AddHandler(
                Microsoft.UI.Xaml.UIElement.PointerReleasedEvent,
                new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => OnGridPointerReleased(e)),
                handledEventsToo: true);
            ItemsGridView.AddHandler(
                Microsoft.UI.Xaml.UIElement.PointerCaptureLostEvent,
                new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => OnGridPointerCaptureLost(e)),
                handledEventsToo: true);
            ItemsGridView.AddHandler(
                Microsoft.UI.Xaml.UIElement.TappedEvent,
                new Microsoft.UI.Xaml.Input.TappedEventHandler((s, e) => OnGridTappedForClickSuppression(e)),
                handledEventsToo: true);

            // NOTE: no PointerReleased completion here. Cancelling the ListView's drag releases
            // its capture, which raises an immediate PointerReleased — hooking it ended every
            // custom gesture after a couple of pixels. The hook's LBUTTONUP plus the 700 ms
            // button watchdog are the reliable completion sources.

            // Create a new event handler for when contents of linked folder changes
            multiFileSystemWatcher.WatchedChanged += MultiFileSystemWatcher_WatchedChanged;

            // Workaround for full screen window messing up the taskbar
            // https://github.com/microsoft/microsoft-ui-xaml/issues/8431
            // This property should only be set if the "Automatically hide the taskbar" in Windows 11,
            // or "Automatically hide the taskbar in desktop mode" in Windows 10 is enabled.
            // Setting this property when the setting is disabled will result in the taskbar overlapping the application
            if (Shell32.IsAutoHideTaskbarEnabled())
                Shell32.SetPropW(WinRT.Interop.WindowNative.GetWindowHandle(this), "NonRudeHWND", new IntPtr(1));

            // Used in-tandem with the code in App.xaml.cs, for WinUIEx to save window position: https://github.com/dotMorten/WinUIEx/issues/61
            // (Window placement persistence now lives in MainWindow.WindowPlacement.cs; the
            // WinUIEx PersistenceId/FilePersistence path only saved on a real close, so with
            // "Close to tray" the saved bounds were never updated.)

            // Start polling the active keyboard layout for the indicator (Issue #33/14)
            StartKeyboardLayoutPolling();

            // Intercept the window's close button so that, depending on the user's chosen
            // close behaviour (Issue #33 feature 6), we either hide to the system tray or
            // exit the whole program. AppWindow.Closing can cancel the close.
            this.AppWindow.Closing += AppWindow_Closing;

            // FOLDER BROWSER (Linked folders): the contents list was missing its ItemsSource â€”
            // entries were collected but never displayed (user: linked folder showed nothing).
            FolderBrowserGridView.ItemsSource = FolderBrowserEntries;

            // TOASTS (user: nicer non-blocking feedback with an inline Undo button instead of
            // the modal "OK" dialogs). Installs the bottom-centre toast host above everything.
            Classes.ToastClass.Install(this);

            // Note: the taskbar icon is provided via <ApplicationIcon> in the csproj
            // (Resources/icon.ico), which is embedded into the .exe. We intentionally do NOT
            // call AppWindow.SetIcon here â€” on some WinAppSDK builds it triggers a native crash
            // on startup (the app exited before reaching Container_Loaded). (User request #5.)

            // Restore the remembered size/position/maximized state before the window is shown.
            RestoreWindowPlacement();
        }

        /// <summary>
        /// Self-calibrates the DragZone so the SetTitleBar caption band matches the window's
        /// visible top strip.
        ///
        /// Background (user: titlebar wasn't draggable): with ExtendsContentIntoTitleBar the
        /// client area starts at the window top, but WinUI's caption passthrough rectangle is
        /// computed from the DragZone's rect PLUS a system caption-frame height (~28px at
        /// 96 DPI), so the real strip 0..28 was dead (HTCLIENT) and dragging only worked from
        /// ~28px down. Probing WM_NCHITTEST finds where the caption band actually starts; the
        /// DragZone is then shifted up and stretched by exactly that amount, making the whole
        /// visible strip draggable. Re-running stays correct because the probe is repeated
        /// from the current (already compensated) layout and the correction is relative.
        /// </summary>
        private void ApplyDragZoneOffset()
        {
            try
            {
                IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                if (!GetWindowRect(hwnd, out RECT win) || !GetClientRect(hwnd, out RECT client))
                {
                    return;
                }
                var origin = new POINT { X = 0, Y = 0 };
                ClientToScreen(hwnd, ref origin);
                int clientTop = origin.Y - win.Top;

                double scale = 1.0;
                try { scale = this.Content.XamlRoot.RasterizationScale; } catch { }
                if (scale <= 0) scale = 1.0;

                // Probe down the client area (away from the caption buttons on the right)
                // to find the first row the system treats as HTCAPTION.
                // PROBE-COORDINATE FIX (user: "can't drag the title bar with the mouse"):
                // WM_NCHITTEST expects ABSOLUTE SCREEN pixels in lParam. The old code packed
                // the WINDOW-RELATIVE row into the high word, so the probe only ever hit
                // this window while it sat in the top ~160px of the screen â€” at any lower
                // position (e.g. the persisted placement at y=164) every probe landed ABOVE
                // the window, captionStartPx stayed -1, and this method early-returned
                // leaving the top ~36px strip dead. Pack win.Top + row instead.
                int probeX = win.Left + (int)((client.Right - client.Left) * 0.4);
                int captionStartPx = -1;
                for (int y = clientTop + 4; y < clientTop + 160; y += 2)
                {
                    int screenY = win.Top + y;
                    var lp = (IntPtr)((screenY << 16) | (probeX & 0xFFFF));
                    int hit = SendMessageW(hwnd, WM_NCHITTEST, IntPtr.Zero, lp).ToInt32();
                    if (hit == HTCAPTION)
                    {
                        captionStartPx = y - clientTop;
                        break;
                    }
                }
                if (captionStartPx <= 4)
                {
                    // Already aligned: the caption band begins at (or above) the first
                    // probeable row. Skipping here also prevents calibration drift when
                    // ApplyFromSettings re-runs (the probe can't see rows 0..3 because the
                    // top resize border reports HTTOP there, not HTCAPTION).
                    return;
                }

                // The passthrough rectangle equals the DragZone rect shifted down by K
                // (WinUI's caption-frame offset). With the current lift L the probe found
                // the band at S, so K = S + L. Lift the element by K and stretch it by the
                // same amount so its BOTTOM stays glued to the design height: the caption
                // band then covers exactly the visible strip [0, 48] in window space and
                // scales automatically because margins/height are DIP-based.
                double liftDip = (_dragZoneLiftDip + captionStartPx) / scale;
                _dragZoneLiftDip = liftDip;
                DragZone.Margin = new Thickness(0, -liftDip, 0, 0);
                DragZone.Height = DragZoneBaseHeight + liftDip;
            }
            catch { }
        }

        /// <summary>Design height of the drag strip in DIPs (matches the Titlebar row).</summary>
        private const double DragZoneBaseHeight = 48.0;

        /// <summary>Current upward compensation applied to the DragZone, in DIPs.</summary>
        private double _dragZoneLiftDip = 0.0;

        private const int WM_NCHITTEST = 0x0084;
        private const int HTCAPTION = 0x0002;
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern IntPtr SendMessageW(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        private const int WM_SYSCOMMAND = 0x0112;
        private const int SC_MOVE = 0xF010;

        // ================= TITLEBAR DRAG WHILE GROUP DIALOG IS OPEN (manual move) =================
        // The OS caption-move loops (WM_SYSCOMMAND/SC_MOVE and WM_NCLBUTTONDOWN+HTCAPTION)
        // enter a MODAL loop that pumps input INSIDE the window's message queue. The group
        // dialog's watchdog fires on a 40ms timer tick — by then the user has often already
        // RELEASED the button, so the modal loop sticks in "dragging" state: the window
        // glued to the mouse, the cursor stuck at the loading spinner (UI thread blocked in
        // the move loop). (User report — log-proven.)
        // FIX: a purely TIMER-DRIVEN manual move. While the physical left button is down we
        // poll the cursor at ~60fps and reposition the window with SetWindowPos. No modal
        // loop, no capture, releases cleanly the instant the button goes up, and the window
        // NEVER follows the mouse after release.

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);
        private const int VK_LBUTTON_MAIN = 0x01;

        // Manual-move session state (one at a time).
        private Microsoft.UI.Dispatching.DispatcherQueueTimer _dialogDragTimer;
        private int _dialogDragGrabDX;   // cursor minus window-left  (physical px)
        private int _dialogDragGrabDY;   // cursor minus window-top   (physical px)
        private int _dialogDragPressCursorX; // cursor at the press (drag threshold reference)
        private int _dialogDragPressCursorY;
        private long _dialogDragStartTick;   // Environment.TickCount64 at the press (60s safety stop)
        private bool _dialogDragActive;      // pointer travelled past the drag threshold

        /// <summary>
        /// DRAG-WHILE-DIALOG-OPEN (user request): starts a TIMER-DRIVEN window move from the
        /// titlebar while the group dialog stays open. The window follows the mouse only
        /// while the physical left button stays pressed; the polling stops on release (or
        /// after a 60s safety timeout), so the window can never stick to the mouse.
        /// </summary>
        public void BeginWindowDragFromDialog()
        {
            try
            {
                IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                if (!Shell32.GetCursorPos(out Shell32.POINT cur)) return;
                if (!GetWindowRect(hwnd, out RECT win)) return;

                // Native title bars only start moving once the pointer leaves the system drag
                // threshold; a plain press/click must leave the window alone. This matters in
                // BOTH states:
                //  * restored  — a single click on the header must not move the window;
                //  * maximised — restoring on the press itself (what the first drag-restore
                //    patch did) turned a DOUBLE-CLICK on a maximised header into
                //    "restore to the cursor-relative spot", so the double-tap never restored
                //    the window to its previous normal rect.
                // So: remember the press, and only when the pointer has really travelled past
                // the threshold do we restore (if maximised) and start following the mouse.
                _dialogDragPressCursorX = cur.X;
                _dialogDragPressCursorY = cur.Y;
                _dialogDragStartTick = Environment.TickCount64;
                _dialogDragActive = false;
                _dialogDragGrabDX = cur.X - win.Left;
                _dialogDragGrabDY = cur.Y - win.Top;

                StopDialogDragTimer();
                _dialogDragTimer = DispatcherQueue.CreateTimer();
                _dialogDragTimer.Interval = TimeSpan.FromMilliseconds(15); // ~60fps
                _dialogDragTimer.IsRepeating = true;
                _dialogDragTimer.Tick += (s, e) =>
                {
                    try
                    {
                        // STOP THE MOMENT the button is released — even mid-tick.
                        if ((GetAsyncKeyState(VK_LBUTTON_MAIN) & 0x8000) == 0)
                        {
                            StopDialogDragTimer();
                            return;
                        }
                        // 60 s safety stop so the window can never stick to the mouse.
                        if (Environment.TickCount64 - _dialogDragStartTick > 60000)
                        {
                            StopDialogDragTimer();
                            return;
                        }
                        if (!Shell32.GetCursorPos(out Shell32.POINT p) ||
                            !GetWindowRect(hwnd, out RECT r)) return;

                        if (!_dialogDragActive)
                        {
                            // Still inside the drag threshold: a press, a click or the two
                            // clicks of a double-click — do not touch the window.
                            if (Math.Abs(p.X - _dialogDragPressCursorX) < 4 && Math.Abs(p.Y - _dialogDragPressCursorY) < 4) return;
                            _dialogDragActive = true;

                            // DRAGGING A MAXIMISED WINDOW (user: "I dragged the window while it
                            // was maximized and a white line stayed at the top"): SetWindowPos
                            // on a maximized window slides the full-screen frame instead of
                            // restoring it (what the native caption does). Restore first,
                            // placing the normal-size window so the cursor keeps the same
                            // relative spot — then the normal drag follows.
                            try
                            {
                                if (this.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter op &&
                                    op.State == Microsoft.UI.Windowing.OverlappedPresenterState.Maximized)
                                {
                                    Microsoft.UI.Windowing.DisplayArea area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(
                                        this.AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary);
                                    Windows.Graphics.RectInt32 wa = area != null
                                        ? area.WorkArea
                                        : new Windows.Graphics.RectInt32(0, 0, 1009, 710);
                                    Windows.Graphics.RectInt32 normal = _lastNormalWindowRect;
                                    if (normal.Width < 320 || normal.Height < 240)
                                    {
                                        // No remembered normal rect: never fall back to the
                                        // maximised rect (that would restore to a full-screen
                                        // "normal" window); derive a sane three-quarter window
                                        // inside the work area instead.
                                        int fw = Math.Max(320, wa.Width * 3 / 4);
                                        int fh = Math.Max(240, wa.Height * 3 / 4);
                                        normal = new Windows.Graphics.RectInt32(wa.X + (wa.Width - fw) / 2, wa.Y + (wa.Height - fh) / 2, fw, fh);
                                    }
                                    double fx = Math.Clamp((p.X - (double)wa.X) / Math.Max(1, wa.Width), 0.0, 1.0);
                                    double fy = Math.Clamp((p.Y - (double)wa.Y) / Math.Max(1, wa.Height), 0.0, 1.0);
                                    op.Restore();
                                    int nx = (int)Math.Round(p.X - fx * normal.Width);
                                    int ny = (int)Math.Round(p.Y - fy * normal.Height);
                                    this.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(nx, ny, normal.Width, normal.Height));
                                }
                            }
                            catch { }
                            if (!GetWindowRect(hwnd, out r)) return;

                            // Grab offset = where the user grabbed inside the window (kept
                            // CONSTANT so the window does not jump to centre itself under the
                            // cursor).
                            _dialogDragGrabDX = p.X - r.Left;
                            _dialogDragGrabDY = p.Y - r.Top;
                        }

                        int targetX = p.X - _dialogDragGrabDX;
                        int targetY = p.Y - _dialogDragGrabDY;
                        if (targetX != r.Left || targetY != r.Top)
                        {
                            SetWindowPos(hwnd, IntPtr.Zero, targetX, targetY, 0, 0,
                                SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                        }
                    }
                    catch { StopDialogDragTimer(); }
                };
                _dialogDragTimer.Start();
            }
            catch { }
        }

        private void StopDialogDragTimer()
        {
            bool wasRunning = _dialogDragTimer != null;
            try { _dialogDragTimer?.Stop(); } catch { }
            _dialogDragTimer = null;
            if (wasRunning) ScheduleWindowPlacementSave();
        }

        /// <summary>
        /// Returns the windows-space rectangle (in DIPs, relative to the window's top-left
        /// client origin) covered by the DragZone titlebar strip. Used by the open group dialog
        /// to decide whether a press belongs to the titlebar (and should start a window drag)
        /// rather than closing the dialog.
        /// </summary>
        public Windows.Foundation.Rect GetDragZoneRect()
        {
            try
            {
                if (DragZone != null && DragZone.Visibility == Visibility.Visible && DragZone.ActualWidth > 0)
                {
                    Windows.Foundation.Point tl = DragZone.TransformToVisual(Content)
                        .TransformPoint(new Windows.Foundation.Point(0, 0));
                    return new Windows.Foundation.Rect(tl.X, tl.Y, DragZone.ActualWidth, DragZone.ActualHeight);
                }
                // Framed window: the overlay strip is gone; the header row (its empty middle)
                // is the drag handle, so a press there still drags instead of dismissing.
                if (HeaderGrid != null && HeaderGrid.ActualWidth > 0)
                {
                    Windows.Foundation.Point hp = HeaderGrid.TransformToVisual(Content)
                        .TransformPoint(new Windows.Foundation.Point(0, 0));
                    return new Windows.Foundation.Rect(hp.X, hp.Y, HeaderGrid.ActualWidth, HeaderGrid.ActualHeight);
                }
                return new Windows.Foundation.Rect(0, 0, 0, 0);
            }
            catch { return new Windows.Foundation.Rect(0, 0, 0, 0); }
        }

        /// <summary>
        /// Minimises LauncherX after an item is launched, honouring the Settings switches
        /// (user request): "Taskbar" â†’ normal taskbar minimise; "System tray" â†’ hide the
        /// window so LauncherX keeps running in the tray (restored via the tray icon or the
        /// activation hotkey, exactly like the close-to-tray behaviour). If "Close Group Card"
        /// is on, an open group-card dialog is closed FIRST, then the minimise happens.
        /// </summary>
        public void MinimiseAfterItemLaunch()
        {
            try
            {
                // CLOSE GROUP CARD FIRST (user request): the dialog must be gone before the
                // window minimises. HideOpenDialog is a no-op unless the group that owns the
                // currently open dialog is the one addressed.
                if (UserSettingsClass.CloseGroupCardBeforeMinimise)
                {
                    Controls.GridViewItems.GridViewTileGroup.CurrentlyOpenDialog?.HideOpenDialog();
                }

                if (UserSettingsClass.MinimiseToTrayOnItemLaunch && !UserSettingsClass.MinimiseOnItemLaunch)
                {
                    // System tray destination: hide the window entirely (the always-visible
                    // tray icon from App.xaml.cs and the hotkey bring it back).
                    this.AppWindow.Hide();
                }
                else
                {
                    // Taskbar destination (default; also wins if both switches are on).
                    // Minimize is a WinUIEx EXTENSION method (this file has no using WinUIEx,
                    // so call it fully qualified â€” same call App.MainWindow.Minimize() made).
                    WinUIEx.WindowExtensions.Minimize(this);
                }
            }
            catch { }
        }

        /// <summary>
        /// Handles the native window close request. When the user has chosen "Tray" as the
        /// close behaviour, we cancel the actual close and just hide the window so LauncherX
        /// keeps running in the system tray. When "Exit" is chosen, we let the close proceed
        /// and quit the whole application.
        /// </summary>
        private void AppWindow_Closing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
        {
            if (UserSettingsClass.CloseBehaviour == "Tray")
            {
                // Don't actually close: save items and hide to tray instead.
                args.Cancel = true;
                SaveWindowPlacement();
                if (_initialLoadComplete)
                {
                    UserSettingsClass.SaveLauncherXItems(ItemsGridView.Items);
                }
                this.AppWindow.Hide();
            }
            else
            {
                // "Exit": allow the window to close, then fully quit LauncherX (dispose tray icon + hotkey).
                // WindowEx_Closed still runs to save items. Defer the app exit so the close completes first.
                this.DispatcherQueue.TryEnqueue(() => App.ExitApplication());
            }
        }

        // Helper methods
        /// <summary>
        /// Applies the application font (Settings ? Application font) by overriding the WinUI
        /// typography resources at app level. Public so the Settings window can apply the font
        /// LIVE when the user picks a new one.
        ///
        /// CRASH FIX (history): this used to set TextElement.FontFamilyProperty directly on the
        /// window's root content, which intermittently crashed with AccessViolationException
        /// inside the native SetValue. Updating the app-level resources is safe.
        /// </summary>
        public void ApplyAppFont()
        {
            try
            {
                // Shared resolver (MainWindow + Settings window must agree): MiSans uses the
                // packaged-file URI form so the shipped TTF is used.
                Microsoft.UI.Xaml.Media.FontFamily appFont = LauncherXWinUI.Classes.FontApplier.ResolveAppFont();

                string[] typographyKeys = new[]
                {
                    "ContentControlThemeFontFamily", "BodyStrongTextBlockFontFamily",
                    "CaptionTextBlockFontFamily", "DisplayTextBlockFontFamily",
                    "HeaderTextBlockFontFamily", "SubtitleTextBlockFontFamily",
                    "TitleTextBlockFontFamily", "BodyTextBlockFontFamily",
                    "PivotHeaderItemFontFamily", "MiSansFontFamily"
                };
                foreach (string key in typographyKeys)
                {
                    if (Application.Current.Resources.ContainsKey(key))
                    {
                        Application.Current.Resources[key] = appFont;
                    }
                }

                // LIVE PREVIEW (user: font change must be visible immediately): the resource
                // update above only reaches elements created LATER ï¿½ already-rendered elements
                // keep the old resolved font until restart. Walk the live visual tree and set
                // FontFamily as a local value on every text element (local beats style setter).
                // Icon controls (FontIcon/SymbolIcon/AnimatedIcon) are skipped inside the walk
                // so their Segoe glyphs stay intact.
                LauncherXWinUI.Classes.FontApplier.ApplyToTree(this.Content, appFont);
            }
            catch { }
        }

        /// <summary>
        /// Switches between the two window modes. Every failure this replaces came from WinUI's
        /// title-bar plumbing, so both branches are spelled out here:
        ///  * Fullscreen: ExtendsContentIntoTitleBar is FALSE. With it set to true and no
        ///    SetTitleBar call, WinUI falls back to "the whole window is the title bar": every
        ///    pointer event becomes a caption drag, so the toolbar row and the tiles stopped
        ///    answering clicks. With it false there are no drag rectangles at all, the presenter
        ///    carries no border and no title bar (see ApplyBorderlessWorkArea), and the window is
        ///    stretched over the work area so the taskbar stays reachable.
        ///  * Normal: the custom title strip is back (AppTitleBar + SetTitleBar(DragZone) with the
        ///    calibrated offset) and the default presenter restores frame + taskbar button.
        /// </summary>
        /// <summary>
        /// Normal (framed) window bounds remembered before the window is stretched over the work
        /// area in fullscreen. Without this, leaving fullscreen left the framed window at the full
        /// work-area size — indistinguishable from fullscreen except for its title bar.
        /// </summary>
        private Windows.Graphics.RectInt32? _normalBounds;

        // TRUE while the window is in fullscreen mode. Guards the "remember the framed window
        // bounds" step: ApplyWindowMode(true) is called more than once per fullscreen session
        // and the second call measured the ALREADY fullscreen (work-area + oversize) rect,
        // overwrote _normalBounds and made "exit fullscreen" restore the fullscreen size again
        // (user: leaving fullscreen must return the window to its pre-fullscreen size).
        private bool _isFullscreenMode;

        public void ApplyWindowMode(bool fullscreen)
        {
            bool justLeftFullscreen = false;
            if (fullscreen)
            {
                // Remember where the framed window was, so leaving fullscreen can put it back.
                if (!_isFullscreenMode)
                {
                    try
                    {
                        Windows.Graphics.RectInt32 here = new Windows.Graphics.RectInt32(
                            this.AppWindow.Position.X, this.AppWindow.Position.Y,
                            this.AppWindow.Size.Width, this.AppWindow.Size.Height);
                        Microsoft.UI.Windowing.DisplayArea da = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(
                            this.AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary);
                        bool alreadyWorkArea = da != null && here.X == da.WorkArea.X && here.Y == da.WorkArea.Y &&
                            here.Width == da.WorkArea.Width && here.Height == da.WorkArea.Height;
                        if (!alreadyWorkArea && here.Width > 200 && here.Height > 200) _normalBounds = here;
                        Classes.DiagnosticsLog.Write("fullscreen: saved normal bounds " +
                            (alreadyWorkArea ? "(work area - ignored)" : here.X + "," + here.Y + " " + here.Width + "x" + here.Height));
                    }
                    catch { }
                }
                _isFullscreenMode = true;
                // The header X leaves fullscreen in fullscreen mode (not closes the app), so its
                // tooltip must say that instead of the default "Close LauncherX" (user: wrong hover text).
                try { ToolTipService.SetToolTip(CloseButton, "Exit fullscreen"); } catch { }

                // NO RESERVED TITLE-BAR BAND IN FULLSCREEN: ExtendsContentIntoTitleBar = false made
                // WinUI reserve a ~32 px strip above the content (it stayed pure black because the
                // borderless presenter draws no caption there) — user: "in fullscreen there is a
                // black band at the top that should be the same colour as the rest of the
                // window". Extend the content into the title bar instead; the borderless
                // presenter still draws no title bar and no caption buttons, and the toolbar's
                // own X button leaves fullscreen.
                this.ExtendsContentIntoTitleBar = true;
                try { this.AppWindow.TitleBar.ExtendsContentIntoTitleBar = true; } catch { }
                // ...and collapse the title-bar height: WinUI still inset the whole XAML root by
                // 28 px (log: container@0,28 while the root is 0,0 1914x1025) even with
                // ExtendsContentIntoTitleBar = true. Collapsed height = 0 removes that strip.
                try { this.AppWindow.TitleBar.PreferredHeightOption = Microsoft.UI.Windowing.TitleBarHeightOption.Collapsed; } catch { }
                AppTitleBar.Visibility = Visibility.Collapsed;
                // THE ACTUAL CULPRIT (log-proven): DragZone is a separate 48px transparent Grid laid
                // over the top of the window as the last child, so it wins the hit-test there.
                // In normal mode the toolbar row starts at y=48 and stays clear; in fullscreen the
                // toolbar sits at the top (margin 10) straight UNDER that strip — every press on
                // the search box, Settings and Close buttons was swallowed by DragZone.
                // hitprobe SettingsButton at 1680,64 -> DragZone > ContentPresenter > SettingsButton
                // With no title bar and no drag needed in fullscreen, the strip simply goes away.
                DragZone.Visibility = Visibility.Collapsed;
                CloseButton.Visibility = Visibility.Visible;
                ControlsGrid.Margin = new Thickness(20, 10, 20, 0);
                try { if (ToolbarRow != null) ToolbarRow.Margin = new Thickness(0, 8, 0, 0); } catch { }
                SetSearchBoxFrame(true);
                ApplyBorderlessWorkArea();
                HookFullscreenEscape();
                SetFullscreenFrame(true);
                FitContentUnderTitleStrip();
                // Re-measure once the UI has settled (the first pass runs before layout).
                try
                {
                    this.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                    {
                        SetFullscreenFrame(true);
                        FitContentUnderTitleStrip();
                    });
                }
                catch { }
            }
            else
            {
                // MAXIMIZED MUST SURVIVE A SETTINGS CLOSE (user: opening and closing Settings
                // while the window is maximized dropped it back to its restored size):
                // ApplyFromSettings() calls this method on EVERY Settings close, and
                // SetPresenter(Default) + MoveAndResize(_normalBounds) un-maximized the window.
                // Remember the state here and re-maximize once the frame is back.
                bool wasMaximized = false;
                try
                {
                    if (this.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter preMax
                        && preMax.State == Microsoft.UI.Windowing.OverlappedPresenterState.Maximized)
                    {
                        wasMaximized = true;
                    }
                }
                catch { }
                // FLASH FIX (user: closing Settings still "jumped" once even though the window
                // ended up maximized again): the un-maximize + re-maximize pair was visible.
                // Rebuilding the presenter and rewriting the bounds is only needed when we are
                // actually LEAVING fullscreen; in plain framed mode (Settings close, startup)
                // the presenter and the bounds are left completely untouched.
                bool leavingFullscreen = _isFullscreenMode;
                justLeftFullscreen = leavingFullscreen;

                // Set custom titlebar.
                // NO RESERVED TOP BAND (user: "remove the unused empty space at the top"): the
                // invisible 48px AppTitleBar row is gone and the 28px XAML-root title-bar inset
                // is pulled up by FitContentUnderTitleStrip, so the toolbar starts at y=8.
                // The system caption buttons (min/max/close) stay at the top-right and overlay
                // the content; ToolbarRow keeps clear of them via AppWindow.TitleBar.RightInset.
                // No overlay DragZone either — it would sit on top of the toolbar now; the
                // window is moved by dragging the empty part of the header row instead.
                this.ExtendsContentIntoTitleBar = true;
                AppTitleBar.Visibility = Visibility.Collapsed;
                // SetTitleBar must be given an element (null makes WinUI use the whole top band
                // as caption), but we want NO caption band over the content at all. WinUI's
                // passthrough rect = the element rect + the caption-frame offset, so the
                // DragZone is parked far below the window: every client pixel stays HTCLIENT
                // and the window is moved by dragging the header row (manual timer move).
                DragZone.Margin = new Thickness(0);
                DragZone.Height = 48;
                DragZone.RenderTransform = new Microsoft.UI.Xaml.Media.TranslateTransform { Y = 10000 };
                DragZone.Visibility = Visibility.Visible;
                this.SetTitleBar(DragZone);

                // REMOVE APP TITLE+ICON (user request #13 + #11: nothing should read
                // "LauncherX - ..." in the main window NOR show through behind the group
                // dialog): keep the Titlebar control as an invisible drag region, but hide
                // its icon and caption text.
                try
                {
                    Microsoft.UI.Xaml.Controls.Control titlebar = AppTitleBar;
                    if (titlebar.FindName("IconElement") is FrameworkElement icon) icon.Visibility = Visibility.Collapsed;
                    if (titlebar.FindName("TitleElement") is FrameworkElement title) title.Visibility = Visibility.Collapsed;
                }
                catch { }

                // Adjust controls
                CloseButton.Visibility = Visibility.Collapsed;
                ControlsGrid.Margin = new Thickness(20, 0, 20, 0);
                SetSearchBoxFrame(false);

                // Fullscreen dropped the Mica backdrop (diagonal seam); bring it back for the
                // framed window and let the shared helper pick Mica / Acrylic / solid fallback.
                try
                {
                    this.SystemBackdrop = null;
                    ContainerFallbackBackgroundBrush.Opacity = 0.0;
                    UIFunctionsClass.SetWindowBackground(this, ContainerFallbackBackgroundBrush);
                }
                catch { }

                _isFullscreenMode = false;
                ApplyToolbarCaptionInset();
                try { ToolTipService.SetToolTip(CloseButton, "Close LauncherX"); } catch { }

                // Set normal windowing mode (fresh default presenter: frame + taskbar button)
                // — only when leaving fullscreen. In normal mode this call made the maximized
                // window drop to restored and back on every Settings close (the visible "jump").
                if (leavingFullscreen)
                {
                    this.AppWindow.SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind.Default);

                    // SetPresenter(Default) hands back the SAME OverlappedPresenter whose border and
                    // title bar fullscreen had switched off (SetBorderAndTitleBar(false, false)), so
                    // the window kept no frame and — with no caption area — no minimise / maximise /
                    // close buttons at all after leaving fullscreen (user: "the title bar buttons
                    // disappeared too"). Turn the frame and the title bar back on explicitly.
                    if (this.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter framedPresenter)
                    {
                        framedPresenter.SetBorderAndTitleBar(true, true);
                        framedPresenter.IsResizable = true;
                        framedPresenter.IsMaximizable = true;
                    }
                }
                try { this.AppWindow.TitleBar.PreferredHeightOption = Microsoft.UI.Windowing.TitleBarHeightOption.Standard; } catch { }
                SetFullscreenFrame(false);

                // Give the framed window its old bounds back (the fullscreen rect is the work area;
                // keeping it made "exit fullscreen" look like nothing happened). A fresh default
                // presenter is resizable/maximizable again, but the fullscreen one had them off.
                try
                {
                    if (!leavingFullscreen)
                    {
                        // Nothing to restore: framed mode keeps its own bounds / maximized state.
                    }
                    else if (wasMaximized)
                    {
                        // Stay maximized: MoveAndResize would have restored the small framed
                        // bounds and thrown the maximized state away.
                        if (this.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter maxAgain)
                        {
                            maxAgain.Maximize();
                        }
                        Classes.DiagnosticsLog.Write("window mode: kept maximized after settings close");
                    }
                    else if (_normalBounds is Windows.Graphics.RectInt32 b)
                    {
                        this.AppWindow.MoveAndResize(b);
                        Classes.DiagnosticsLog.Write("fullscreen: restored normal bounds " + b.X + "," + b.Y + " " + b.Width + "x" + b.Height);
                    }
                    else
                    {
                        Microsoft.UI.Windowing.DisplayArea da = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(
                            this.AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary);
                        if (da != null)
                        {
                            Windows.Graphics.RectInt32 wa = da.WorkArea;
                            int w = Math.Min(1400, (int)(wa.Width * 0.72));
                            int h = Math.Min(900, (int)(wa.Height * 0.78));
                            this.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
                                wa.X + (wa.Width - w) / 2, wa.Y + (wa.Height - h) / 2, w, h));
                        }
                    }
                }
                catch { }

                // A fresh Default presenter resets the extended-title-bar state, so the custom
                // title strip has to be re-applied AFTER the presenter switch. Without this the
                // window keeps no caption buttons at all once it has been in fullscreen — the
                // minimise / maximise / close buttons simply vanish (user: "the title bar
                // buttons disappeared too").
                try
                {
                    this.ExtendsContentIntoTitleBar = true;
                    this.AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;
                    AppTitleBar.Visibility = Visibility.Collapsed;
                    DragZone.Margin = new Thickness(0);
                    DragZone.Height = 48;
                    DragZone.RenderTransform = new Microsoft.UI.Xaml.Media.TranslateTransform { Y = 10000 };
                    DragZone.Visibility = Visibility.Visible;
                    this.SetTitleBar(DragZone);
                }
                catch { }
            }

            FitContentUnderTitleStrip();
            ApplyHeaderScale();
            ClipHaloToGrid();
            // Re-measure the caption inset AFTER the presenter / title bar rebuild above (the old
            // call, before the switch, read the fullscreen borderless title bar whose RightInset is
            // 0), and once more after the frame has settled, because WinUI only publishes the new
            // inset after a layout pass.
            ApplyToolbarCaptionInset();
            try
            {
                this.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                    () => { try { ApplyToolbarCaptionInset(); } catch { } });
                if (justLeftFullscreen)
                {
                    Microsoft.UI.Dispatching.DispatcherQueueTimer settle = this.DispatcherQueue.CreateTimer();
                    settle.Interval = System.TimeSpan.FromMilliseconds(250);
                    settle.IsRepeating = false;
                    settle.Tick += (sender, args) => { try { ApplyToolbarCaptionInset(); } catch { } };
                    settle.Start();
                }
            }
            catch { }
        }

        /// <summary>
        /// WinUI 1.8 insets the window's XAML root by a ~28 px strip for the title bar even with
        /// ExtendsContentIntoTitleBar = true and a collapsed AppWindow title bar (log:
        /// container@0,28 inside a root that is 0,0 1914x1025, titleH=0). In fullscreen that
        /// strip is pure black and holds no title bar at all (user: "in fullscreen there is a
        /// black band at the top that must be the colour of the rest of the window; and we
        /// should not have a title bar"). Pull the root up by exactly that band so the content
        /// fills the window to the top edge; in the framed window the band goes back to 0.
        /// </summary>
        private void FitContentUnderTitleStrip()
        {
            try
            {
                if (DragDropParent == null || Container == null) return;
                double band = 0;
                if (this.Content is FrameworkElement fe && fe.ActualHeight > 1)
                {
                    // Measure the framework inset itself, not what is left of it after our own
                    // negative margin has already pulled the container up (otherwise the second
                    // pass would read 0 and bounce the content back down).
                    band = Container.TransformToVisual(fe).TransformPoint(new Windows.Foundation.Point(0, 0)).Y
                        - DragDropParent.Margin.Top;
                    if (double.IsNaN(band) || band < 0 || band > 64) band = 0;
                }
                DragDropParent.Margin = new Thickness(0, -band, 0, 0);
            }
            catch { }
        }

        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_BORDER_COLOR = 34;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

        /// <summary>
        /// Fullscreen must be edge to edge, but Windows 11 still paints the DWM window frame as
        /// a 1-2 px WHITE outline around it (window capture rows 0-1 were (227,227,227) /
        /// (240,240,240)) — user: "in fullscreen there is a white bar around the window that I
        /// don't want". While fullscreen: no border colour (DWMWA_COLOR_NONE) and square
        /// corners; the framed window gets the defaults back.
        /// </summary>
        private void SetFullscreenFrame(bool fullscreen)
        {
            try
            {
                IntPtr hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);

                // THE WHITE LINE AT THE TOP OF THE MAXIMISED WINDOW (user: "when I maximise a
                // white line shows at the top"): with the user's light Windows theme DWM paints
                // the window's hidden top frame/caption band — the 8 px strip above the client —
                // in the LIGHT caption colour (241,243,249). A normal maximised window parks that
                // strip off-screen at y=-8, but whenever the work area does not start at screen
                // y=0 (top-docked taskbar / app bar) the strip lands on-screen and shows as a
                // bright white line above the dark app. The app is always dark, so tell DWM the
                // window uses the dark frame: the band then takes the same dark tinted colour as
                // the WinUI backdrop (measured 26,32,48 against content 28,32,43) and the caption
                // buttons get light glyphs, so the strip blends in instead of glaring. Measured in
                // the seat: before = 241,243,249; after = backdrop colour. Restored state is
                // unaffected (caption height is zero, no band is drawn over the content).
                int dark = 1;
                Shell32.DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

                int border = fullscreen ? unchecked((int)0xFFFFFFFE) : unchecked((int)0xFFFFFFFF); // NONE / DEFAULT
                Shell32.DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref border, sizeof(int));
                int corners = fullscreen ? 1 : 2; // DWMWCP_DONOTROUND / DWMWCP_ROUND
                Shell32.DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corners, sizeof(int));
            }
            catch { }
        }

        /// <summary>
        /// Clips the window-level hover halo to the tile grid's viewport (user: with a row half
        /// scrolled out of view, hovering one of those cut-off tiles drew its halo at FULL size,
        /// so it spilled up over the tab strip and the header. Group cards were fine because
        /// their halo lives inside the group box). The halo is a top-level overlay, so the
        /// canvas it lives on is clipped to the grid's own rect instead.
        /// </summary>
        private void ClipHaloToGrid()
        {
            try
            {
                if (HoverHaloCanvas == null || ItemsGridView == null) return;
                if (ItemsGridView.ActualWidth < 1 || ItemsGridView.ActualHeight < 1) return;
                Windows.Foundation.Rect vp = ItemsGridView.TransformToVisual(HoverHaloCanvas).TransformBounds(
                    new Windows.Foundation.Rect(0, 0, ItemsGridView.ActualWidth, ItemsGridView.ActualHeight));
                HoverHaloCanvas.Clip = new Microsoft.UI.Xaml.Media.RectangleGeometry { Rect = vp };
            }
            catch { }
        }

        private double _headerScale = 1.0;

        /// <summary>
        /// Keeps the toolbar row's right end clear of the system caption buttons (min/max/close),
        /// which still overlay the top-right corner of the window when ExtendsContentIntoTitleBar
        /// is on. AppWindow.TitleBar.RightInset reports their width in physical pixels.
        /// </summary>
        private void ApplyToolbarCaptionInset()
        {
            try
            {
                if (ToolbarRow == null) return;
                double insetDip = 0;
                if (!_isFullscreenMode)
                {
                    double scale = 1.0;
                    try { scale = this.Content.XamlRoot.RasterizationScale; } catch { }
                    if (scale <= 0) scale = 1.0;
                    double px = 0;
                    try { px = this.AppWindow.TitleBar.RightInset; } catch { }
                    // LEAVING FULLSCREEN (user: "after exiting fullscreen the close / minimise /
                    // maximise buttons are tangled with the buttons underneath them"): the fresh
                    // Default presenter reports RightInset = 0 until its title bar has been laid
                    // out again, and a 0 here sets the toolbar's right margin to 0 — the header
                    // controls then slide under the caption buttons. A framed window ALWAYS has
                    // the three caption buttons, so never trust a non-positive reading: fall back
                    // to the standard caption width (3 buttons x 46 epx) and let the deferred
                    // re-apply below pick up the real value when it arrives.
                    if (px <= 0) px = 138 * scale;
                    insetDip = px / scale;
                    if (insetDip < 0) insetDip = 0;
                }
                ToolbarRow.Margin = new Thickness(0, 8, insetDip, 0);
            }
            catch { }
        }

        /// <summary>
        /// Window move from the empty part of the header row (Add buttons / count text are the
        /// only controls there; presses on the buttons are handled by the buttons and never
        /// reach this handler). Uses the timer-driven manual move so no modal caption loop runs.
        /// </summary>
        private void HeaderDragArea_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                if (_isFullscreenMode) return;
                if (!e.GetCurrentPoint((UIElement)sender).Properties.IsLeftButtonPressed) return;
                e.Handled = true;
                BeginWindowDragFromDialog();
            }
            catch { }
        }

        /// <summary>
        /// Double-click on the header row still maximizes/restores the window (the native
        /// HTCAPTION strip that used to do this is gone).
        /// </summary>
        private void HeaderDragArea_DoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
        {
            try
            {
                if (_isFullscreenMode) return;
                StopDialogDragTimer();
                if (this.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter p)
                {
                    if (p.State == Microsoft.UI.Windowing.OverlappedPresenterState.Maximized) p.Restore();
                    else p.Maximize();
                }
                e.Handled = true;
            }
            catch { }
        }

        /// <summary>
        /// Scales the header controls with the window (user: "the title bar buttons must change
        /// size in proportion to the window size"). The gear / select / tools / add / close
        /// buttons, the FA keyboard badge and the search box were pinned at 35 px and 14 px no
        /// matter how large the window was, so on a maximised window or in fullscreen they sat
        /// tiny next to a stretched search box. Factor = client width / 1382 (the default
        /// windowed width), clamped so a narrow window does not squash the buttons and a 4K
        /// window does not turn them into giants.
        /// </summary>
        private void ApplyHeaderScale()
        {
            try
            {
                double s = Math.Clamp(this.Bounds.Width / 1382.0, 0.85, 2.0);
                if (Math.Abs(s - _headerScale) < 0.01 && _headerScaleApplied) return;
                _headerScale = s;
                _headerScaleApplied = true;

                double btn = 35.0 * s;
                foreach (ContentControl c in new ContentControl[] { SettingsButton, MultiSelectButton, MoreToolsButton })
                {
                    if (c == null) continue;
                    c.Width = btn;
                    c.Height = btn;
                    c.Margin = new Thickness(10 * s, 0, 0, 0);
                    c.Padding = new Thickness(6 * s);
                    if (c.Content is Viewbox vb)
                    {
                        vb.Width = 18 * s;
                        vb.Height = 18 * s;
                    }
                }

                if (AddAllDropdownButton != null)
                {
                    AddAllDropdownButton.Height = btn;
                    AddAllDropdownButton.Margin = new Thickness(10 * s, 0, 0, 0);
                    AddAllDropdownButton.Padding = new Thickness(6 * s);
                    if (AddAllDropdownButton.Content is SnappedIconElement addIcon)
                        addIcon.FontSize = 18 * s;
                }

                if (CloseButton != null)
                {
                    CloseButton.Width = btn;
                    CloseButton.Height = btn;
                    CloseButton.Margin = new Thickness(10 * s, 0, 0, 0);
                    CloseButton.Padding = new Thickness(6 * s);
                    if (CloseButton.Content is FontIcon closeIcon) closeIcon.FontSize = 14 * s;
                }

                if (KeyboardLayoutIndicator != null)
                {
                    KeyboardLayoutIndicator.Width = 34 * s;
                    KeyboardLayoutIndicator.Height = 34 * s;
                    KeyboardLayoutIndicator.Margin = new Thickness(0, 0, 10 * s, 0);
                    KeyboardLayoutIndicator.CornerRadius = new CornerRadius(6 * s);
                }
                if (KeyboardLayoutText != null) KeyboardLayoutText.FontSize = 13 * s;

                if (SearchBox != null)
                {
                    SearchBox.Height = btn;
                    SearchBox.FontSize = 14 * s;
                    if (SearchBox.QueryIcon is SnappedIconElement qi) qi.FontSize = 16 * s;
                }
            }
            catch { }
        }

        private bool _headerScaleApplied;

        /// <summary>
        /// Diagnostics: logs the XAML hit-test stack (topmost first) at the centre of the header
        /// controls. Used to tell "an overlay swallows the click" from "the caption band does".
        /// </summary>
        private void DiagHeaderHitTest()
        {
            try
            {
                if (this.Content is not UIElement rootEl) return;
                foreach (FrameworkElement probe in new FrameworkElement[] { SearchBox, SettingsButton, CloseButton })
                {
                    if (probe == null) continue;
                    Windows.Foundation.Point c = probe.TransformToVisual(rootEl).TransformPoint(
                        new Windows.Foundation.Point(probe.ActualWidth / 2.0, probe.ActualHeight / 2.0));
                    System.Collections.Generic.IEnumerable<UIElement> hits =
                        VisualTreeHelper.FindElementsInHostCoordinates(c, rootEl);
                    string stack = "";
                    int n = 0;
                    foreach (UIElement e in hits)
                    {
                        string nm = (e is FrameworkElement fe && !string.IsNullOrEmpty(fe.Name)) ? fe.Name : e.GetType().Name;
                        stack += (n == 0 ? "" : " > ") + nm + (e.IsHitTestVisible ? "" : "(noHit)");
                        if (++n >= 6) break;
                    }
                    Classes.DiagnosticsLog.Write("hitprobe " + probe.Name + " at " +
                        c.X.ToString("0") + "," + c.Y.ToString("0") + " -> " + stack);
                }
            }
            catch (Exception ex) { Classes.DiagnosticsLog.Write("hitprobe FAILED " + ex.Message); }
        }

        /// <summary>
        /// Fullscreen only: give the search box its own rounded frame instead of the default
        /// bottom-only underline, which reads as a stray line cutting across the window once the
        /// box stretches over the whole work area (user: "a line is drawn right through it").
        /// </summary>
        private void SetSearchBoxFrame(bool framed)
        {
            try
            {
                if (SearchBox == null) return;
                if (framed)
                {
                    SearchBox.BorderThickness = new Thickness(1);
                    SearchBox.CornerRadius = new CornerRadius(6);
                    if (Application.Current.Resources.TryGetValue("TextControlBorderBrush", out object brush) &&
                        brush is Brush b)
                    {
                        SearchBox.BorderBrush = b;
                    }
                }
                else
                {
                    SearchBox.BorderThickness = new Thickness(0, 0, 0, 1);
                    SearchBox.CornerRadius = new CornerRadius(4);
                    SearchBox.ClearValue(Control.BorderBrushProperty);
                }
            }
            catch { }
        }

        private bool _fullscreenEscapeHooked;

        /// <summary>
        /// Esc leaves fullscreen: the setting is saved as off and the window switches back to its
        /// normal frame right away (user: there was no way out of fullscreen mode). Skipped while
        /// a dialog is open, since Esc closes dialogs.
        /// </summary>
        private void HookFullscreenEscape()
        {
            if (_fullscreenEscapeHooked) return;
            _fullscreenEscapeHooked = true;
            if (this.Content is UIElement root)
            {
                UIElement rootEl = root;
                root.AddHandler(UIElement.KeyDownEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler((s, k) =>
                {
                    if (k.Key != Windows.System.VirtualKey.Escape) return;
                    if (!UserSettingsClass.UseFullscreen) return;
                    try
                    {
                        if (GridViewTileGroup.CurrentlyOpenDialog != null) return;
                    }
                    catch { }
                    k.Handled = true;
                    ExitFullscreen("Esc");
                }), true);

                // Double-click on the top strip leaves fullscreen too, the way double-clicking a
                // real title bar would. A borderless fullscreen window has no caption to
                // double-tap (user: "double click on the title bar doesn't leave fullscreen").
                root.AddHandler(UIElement.DoubleTappedEvent, new Microsoft.UI.Xaml.Input.DoubleTappedEventHandler((s2, e) =>
                {
                    if (!UserSettingsClass.UseFullscreen) return;
                    try
                    {
                        // Only the toolbar band at the top of the window, never the item grid.
                        // (The band is measured, not hard-coded: the header scales with the
                        // window, so a fixed 120 px would drift above or below the grid edge.)
                        double bandBottom = 120;
                        try
                        {
                            if (rootEl != null && ItemsGridView != null && ItemsGridView.ActualHeight > 1)
                                bandBottom = ItemsGridView.TransformToVisual(rootEl).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
                        }
                        catch { }
                        if (rootEl != null && e.GetPosition(rootEl).Y > bandBottom) return;
                        // Leave interactive controls alone: a quick double click on Settings /
                        // Close / the search box must still do what that control does.
                        DependencyObject src = e.OriginalSource as DependencyObject;
                        while (src != null)
                        {
                            if (src is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase ||
                                src is TextBox || src is AutoSuggestBox) return;
                            src = VisualTreeHelper.GetParent(src);
                        }
                    }
                    catch { return; }
                    ExitFullscreen("title-bar double click");
                }), true);
            }
        }

        /// <summary>Leaves fullscreen for good: persists the setting and re-applies the normal frame.</summary>
        private void ExitFullscreen(string why = "Esc")
        {
            try
            {
                UserSettingsClass.UseFullscreen = false;
                UserSettingsClass.WriteSettingsFile();
                ApplyWindowMode(false);
                Classes.DiagnosticsLog.Write("fullscreen: exited with " + why);
            }
            catch (Exception ex)
            {
                Classes.DiagnosticsLog.Write("fullscreen exit: " + ex.Message);
            }
        }

        /// <summary>
        /// Borderless, chrome-less window stretched over the current display's work area. Used by
        /// the "Use fullscreen" setting (see ApplyFromSettings): no system caption buttons, no
        /// coordinate shift, taskbar still visible.
        /// </summary>
        private void ApplyBorderlessWorkArea()
        {
            try
            {
                if (this.AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter presenter)
                {
                    this.AppWindow.SetPresenter(Microsoft.UI.Windowing.AppWindowPresenterKind.Default);
                    presenter = this.AppWindow.Presenter as Microsoft.UI.Windowing.OverlappedPresenter;
                }
                if (presenter == null) return;

                presenter.SetBorderAndTitleBar(false, false);
                presenter.IsResizable = false;
                presenter.IsMaximizable = false;

                Microsoft.UI.Windowing.DisplayArea area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(
                    this.AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary);
                if (area == null) return;
                Windows.Graphics.RectInt32 wa = area.WorkArea;
                this.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(wa.X, wa.Y, wa.Width, wa.Height));

                // Windows 11 still wraps the borderless window in a 3 px DWM frame that paints as
                // a WHITE ring around fullscreen (capture rows 0-2 (227,255,240), right/bottom
                // shadow gradient); DWMWA_BORDER_COLOR and the corner preference do not remove
                // it (user: "in fullscreen there is a white bar around the window that I don't
                // want"). Oversize the window by exactly the measured frame so only the CLIENT
                // area stays on screen and the frame falls outside the work area.
                Windows.Graphics.SizeInt32 cs = this.AppWindow.ClientSize;
                int fw = this.AppWindow.Size.Width - cs.Width;
                int fh = this.AppWindow.Size.Height - cs.Height;
                if (fw >= 0 && fh >= 0 && fw <= 16 && fh <= 16 && (fw > 0 || fh > 0))
                {
                    this.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
                        wa.X - fw / 2, wa.Y - fh / 2, wa.Width + fw, wa.Height + fh));
                    Classes.DiagnosticsLog.Write("fullscreen: frame " + fw + "x" + fh + " pushed off screen");
                }

                // Mica has to go in fullscreen: once the window is stretched over the work area,
                // DWM keeps the backdrop surface at its old scale and draws a thin bright seam
                // along the window's diagonal (the user's "nazok khat" in fullscreen). Re-creating
                // the backdrop (immediately or after a delay) does not remove it — only dropping
                // the backdrop does. Use the theme's solid fallback fill instead; it matches the
                // look the window already has when Mica is unsupported.
                this.SystemBackdrop = null;
                ContainerFallbackBackgroundBrush.Opacity = 1.0;
                Classes.DiagnosticsLog.Write("fullscreen: borderless work area " + wa.X + "," + wa.Y + " " + wa.Width + "x" + wa.Height);
            }
            catch (Exception ex)
            {
                Classes.DiagnosticsLog.Write("fullscreen: FAILED " + ex.Message);
            }
        }

        /// <summary>
        /// Method that applies settings (UI, functionality, etc.) based on the UserSettingsClass
        /// </summary>
        private void ApplyFromSettings()
        {
            // Set header text (Update from HeaderText)
            HeaderTextBlock.Text = UserSettingsClass.HeaderText;

            // ITEM SIZING: LayoutGroupBoxes below is the single source of truth (cell size from
            // the window width + "Group boxes per row", then x IconScaleFactor). The old loop
            // here assigned Size = GridScale (e.g. 6.0 => a 630px tile) to every tile and folder
            // BEFORE LayoutGroupBoxes corrected it — on every Settings close all cards ballooned
            // for a frame and shrank back, the "refresh/flash" the user saw (and it also resized
            // the tiles inside folders, overriding ApplyDialogItemLayout).

            // Window mode: fullscreen (borderless over the monitor work area) or the normal
            // framed window. Applied from the "Use fullscreen" setting at startup and, since the
            // toggle now applies live, also whenever the user flips it in Settings.
            ApplyWindowMode(UserSettingsClass.UseFullscreen == true);
            if (UserSettingsClass.UseFullscreen == true) HookFullscreenEscape();

            // Minimalist mode was removed (user: "delete this — Minimalist mode"): the header
            // and the individual add buttons are always shown, the merged dropdown never is.
            HeaderGrid.Visibility = Visibility.Visible;
            AddAllDropdownButton.Visibility = Visibility.Collapsed;

            // Group box layout (size + column count) is handled by LayoutGroupBoxes, which fills the
            // window width. We no longer use AlignGridViewLeft/Center because they fixed the width
            // and left large empty margins on both sides. (User request: fill the width evenly.)
            LayoutGroupBoxes(UserSettingsClass.GroupColumns);

            // The grid may not have been measured yet at this point (ActualWidth can still be 0 right
            // after load), which would make LayoutGroupBoxes fall back to a single column. Re-run once
            // the layout has settled so the correct column count is applied. (User: first launch shows 1 row.)
            try
            {
                this.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    LayoutGroupBoxes(UserSettingsClass.GroupColumns);
                });
            }
            catch { }

            // Keep the hover halo (GridViewItem container) rounded to match the group box radius.
            ApplyContainerCornerRadius();

            // Update the activation shortcut
            App.ActivationHotKeyHook.UnregisterHotKey();
            KeyClass.TryRegisterHotKeyFromList(
                KeyClass.StringToKeysList(UserSettingsClass.ActivationShortcut), 
                App.ActivationHotKeyHook);

            // Sets LauncherX to run on startup if applicable
            if (UserSettingsClass.RunOnStartup == true)
            {
                Shell32.InstallAppOnStartUp();
            }
            else if (UserSettingsClass.RunOnStartup == false)
            {
                Shell32.UninstallAppOnStartUp();
            }

            // Sets LauncherX to minimise after item launch if applicable (user request: the
            // destination is chosen in Settings â€” Taskbar OR System tray; the tile DP is the
            // combined "minimise on launch is enabled" flag and MinimiseAfterItemLaunch picks
            // the destination at launch time).
            bool minimiseOnLaunchEnabled = UserSettingsClass.MinimiseOnItemLaunch || UserSettingsClass.MinimiseToTrayOnItemLaunch;
            foreach (var gridViewItem in ItemsGridView.Items)
            {
                if (gridViewItem is GridViewTile)
                {
                    ((GridViewTile)gridViewItem).MinimiseOnItemLaunch = minimiseOnLaunchEnabled;
                }
                else if (gridViewItem is GridViewTileGroup)
                {
                    GridViewTileGroup gridViewTileGroup = gridViewItem as GridViewTileGroup;

                    // Update the items in the GridViewTileGroup as well
                    foreach (GridViewTile gridViewTile in gridViewTileGroup.Items)
                    {
                        gridViewTile.MinimiseOnItemLaunch = minimiseOnLaunchEnabled;
                    }
                }
            }

            // (Re)configure the automatic backup timer to reflect current settings (Issue #33 feature 5)
            LauncherXWinUI.Classes.AutoBackupClass.Configure();

            // Apply the application font family (user request #10) by overriding the SAME WinUI
            // typography resources that App.xaml uses for the bundled MiSans font.
            ApplyAppFont();

            // Apply the Reveal hover effect toggle (user request #11). When on, the GridView items
            // use the built-in WinUI RevealBorderBrush (spotlight on hover); when off, transparent.
            ApplyRevealEffect(UserSettingsClass.RevealEffectEnabled);

            // Apply the group box corner radius to all loaded groups AND to the GridView item
            // containers so the hover halo stays rounded to match (user requests #1 and #2)
            try
            {
                if (ItemsGridView.ItemContainerStyle != null)
                {
                    // Reuse the style's own CornerRadius setter (its value is the corner
                    // radius now). Adding a NEW Setter on every Settings close piled up
                    // duplicates in the style's setter list.
                    Setter existingRadius = null;
                    foreach (Setter candidate in ItemsGridView.ItemContainerStyle.Setters)
                    {
                        if (candidate.Property == GridViewItem.CornerRadiusProperty) { existingRadius = candidate; break; }
                    }
                    if (existingRadius != null)
                    {
                        existingRadius.Value = new CornerRadius(UserSettingsClass.GroupCornerRadius);
                    }
                    else
                    {
                        ItemsGridView.ItemContainerStyle.Setters.Add(new Setter(GridViewItem.CornerRadiusProperty, new CornerRadius(UserSettingsClass.GroupCornerRadius)));
                    }
                }
            }
            catch { }
            for (int idx = 0; idx < (ItemsGridView.Items?.Count ?? 0); idx++)
            {
                try
                {
                    var gvi = ItemsGridView.ContainerFromIndex(idx) as Microsoft.UI.Xaml.Controls.GridViewItem;
                    if (gvi?.ContentTemplateRoot is GridViewTileGroup group)
                    {
                        group.SetCornerRadius(UserSettingsClass.GroupCornerRadius);
                    }
                    else if (gvi?.ContentTemplateRoot is GridViewTile tileItem)
                    {
                        tileItem.SetHoverHaloRadius(UserSettingsClass.GroupCornerRadius);
                    }
                }
                catch { }
            }

            // (LayoutGroupBoxes already ran above, with one deferred re-run queued — a third
            // pass here re-measured and re-sized the whole grid for nothing on every Settings
            // close.)

            // Update the item/group counts shown in the UI (Issue #33 feature 11)
            UpdateItemCounts();
        }

        /// <summary>
        /// Installs a BARE GridViewItem container style (user request): the default GridViewItem
        /// template paints a SQUARE hover halo behind the rounded cards and shows its own small
        /// selection checkmark in multi-select mode next to the cards' custom orange tick. The
        /// bare template renders only the content, so the container contributes no chrome ï¿½ the
        /// cards draw all hover/selection visuals themselves.
        /// </summary>
        public void ApplyContainerCornerRadius()
        {
            try
            {
                // Minimal GridViewItem template: content only (WinUI 3 has no
                // FrameworkElementFactory, so the template is parsed from XAML).
                string templateXaml =
                    "<ControlTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
                    "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" " +
                    "TargetType=\"GridViewItem\">" +
                    "<ContentPresenter " +
                    "Content=\"{TemplateBinding Content}\" " +
                    "ContentTemplate=\"{TemplateBinding ContentTemplate}\" " +
                    "ContentTransitions=\"{TemplateBinding ContentTransitions}\" " +
                    "HorizontalContentAlignment=\"{TemplateBinding HorizontalContentAlignment}\" " +
                    "VerticalContentAlignment=\"{TemplateBinding VerticalContentAlignment}\" />" +
                    "</ControlTemplate>";
                ControlTemplate bareTemplate =
                    (ControlTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(templateXaml);

                Style bareStyle = new Style(typeof(GridViewItem))
                {
                    // Base on the default style so layout-relevant setters (Margin,
                    // content alignment, MinWidth/Heightï¿½) are preserved; only the template ï¿½
                    // i.e. the hover rectangle, selection background and built-in checkmark ï¿½
                    // is replaced.
                    BasedOn = Application.Current.Resources["DefaultGridViewItemStyle"] as Style
                };
                bareStyle.Setters.Add(new Setter(Control.TemplateProperty, bareTemplate));
                // Center each card inside its wrap-grid cell: cells are sized cellW*cols ï¿½
                // viewport (=1px slack in multi-column), and in single-column mode the cell spans
                // the whole row, so without this the lone card would hug the left edge.
                bareStyle.Setters.Add(new Setter(GridViewItem.HorizontalContentAlignmentProperty, HorizontalAlignment.Center));

                ItemsGridView.ItemContainerStyle = bareStyle;
            }
            catch { }
        }

        // ================= GLASS HOVER HALO TRACKING (user request: the sheen must move
        // seamlessly as the pointer travels across neighbouring items) =================
        // Each hovered card registers itself here; the PREVIOUS card is de-highlighted first so
        // at most one halo is ever visible and the glow visibly slides from card to card.

        /// <summary>
        /// De-highlights the card that currently owns the hover halo (if any).
        /// </summary>
        public void DehighlightHoverHalo()
        {
            try
            {
                if (_currentHaloCard is GridViewTile tile)
                {
                    tile.HideHoverHalo();
                }
                _currentHaloCard = null;
            }
            catch { }
        }

        /// <summary>
        /// Marks this tile as the current owner of the hover halo (after the previous owner
        /// has been de-highlighted).
        /// </summary>
        public void HighlightHoverHalo(GridViewTile tile)
        {
            _currentHaloCard = tile;
        }

        private Controls.GridViewItems.GridViewTile _currentHaloCard;
        private Microsoft.UI.Xaml.Controls.Border _hoveredContainerBorder;

        // PointerMoved on ItemsGridView fires dozens of times per second. To avoid
        // a hide/show race between Dehighlight and ApplyHoverHaloFromGrid (which is
        // what was producing the visible flicker), we throttle the handler with a
        // 60ms debounce ï¿½ the halo is set/changed at most ~16 times/second, which
        // is faster than the eye can perceive as discrete updates.
        private DateTime _lastHoverDispatch = DateTime.MinValue;

        private void ApplyRevealEffect(bool enabled)
        {
            try
            {
                // Reveal = a visible blue hover border on each group box. We handle the hover on the
                // group's own ControlBorder (see GridViewTileGroup.SetRevealHover) so the GridViewItem
                // visual state can't swallow it. (User feedback: previous attempt was invisible.)
                foreach (object item in ItemsGridView.Items)
                {
                    if (item is GridViewTileGroup group)
                    {
                        group.SetRevealHover(enabled);
                    }
                }

                // Keep the GridViewItem container corner rounded to match (user request #2/#4).
                // This is the hover halo; it must be rounded so it doesn't appear square over a
                // rounded group box.
                ApplyContainerCornerRadius();
            }
            catch { }
        }

        /// <summary>
        /// Updates the counter TextBlock that shows how many groups and links (items) exist.
        /// A "link" here means any launchable GridViewTile (file/folder/website), whether it is
        /// top-level or inside a group. A "group" is a GridViewTileGroup. (Issue #33 feature 11)
        /// </summary>
        /// <summary>
        /// Re-computes every card's display text from its path per the ShowFileExtensions
        /// setting (Issue #33/9). Covers top-level tiles, tiles inside groups, and group card
        /// labels. Called when the Settings toggle changes.
        /// </summary>
        public void RefreshTileDisplayNames()
        {
            try
            {
                foreach (object item in ItemsGridView.Items)
                {
                    if (item is GridViewTileGroup g)
                    {
                        // Recompute the tiles INSIDE the group's dialog, then the card label.
                        g.RefreshTileDisplayNames();
                        g.RefreshDisplayTextFromSettings();
                    }
                    else if (item is GridViewTile tile)
                    {
                        UpdateTileDisplayTextForExtensionSetting(tile);
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// Recomputes one tile's display text per the ShowFileExtensions setting. Only touches
        /// AUTO-DERIVED names (equal to the raw filename with OR without extension) so custom
        /// user-renamed labels like "My App" are never overwritten. URLs are left alone and
        /// folder names never get an "extension" stripped.
        /// </summary>
        public static void UpdateTileDisplayTextForExtensionSetting(GridViewTile tile)
        {
            try
            {
                string path = tile.ExecutingPath;
                if (string.IsNullOrEmpty(path))
                {
                    return;
                }
                if (path.StartsWith("http://") || path.StartsWith("https://"))
                {
                    return;
                }

                string desired;
                if (System.IO.Directory.Exists(path))
                {
                    // Folders never show an "extension" ï¿½ their name is used as-is.
                    desired = new System.IO.DirectoryInfo(path).Name;
                }
                else
                {
                    string fileName = System.IO.Path.GetFileName(path);
                    if (string.IsNullOrEmpty(fileName))
                    {
                        return;
                    }
                    desired = UserSettingsClass.GetDisplayName(fileName);
                }

                // Only overwrite auto-derived names: the raw filename (extensions shown) or the
                // stripped filename (extensions hidden). Anything else is a custom rename.
                string raw = System.IO.Path.GetFileName(path);
                string stripped = System.IO.Path.GetFileNameWithoutExtension(raw);
                if (tile.DisplayText == raw || tile.DisplayText == stripped || tile.DisplayText == desired)
                {
                    if (tile.DisplayText != desired)
                    {
                        tile.DisplayText = desired; // DP callback updates label + tooltip
                    }
                }
            }
            catch { }
        }

        public void UpdateItemCounts()
        {
            if (_batchReorderUpdating) return;
            int groupCount = 0;
            int itemCount = 0;

            foreach (var gridViewItem in ItemsGridView.Items)
            {
                if (gridViewItem is GridViewTile)
                {
                    itemCount++;
                }
                else if (gridViewItem is GridViewTileGroup)
                {
                    groupCount++;
                    GridViewTileGroup group = gridViewItem as GridViewTileGroup;
                    itemCount += group.Items.Count;
                }
            }

            if (CountTextBlock != null)
            {
                // \u2022 = bullet separator (the literal "ï¿½" in the source got mojibake'd to
                // "â€¢" by an encoding round-trip ï¿½ user saw an unrecognisable character).
                CountTextBlock.Text = itemCount + (itemCount == 1 ? " item" : " items")
                    + " \u2022 " + groupCount + (groupCount == 1 ? " group" : " groups");
            }
        }

        /// <summary>
        /// Method that tries to show the DragDropInterface, if the data dragged in is valid
        /// </summary>
        /// <param name="e">The DragEventArgs from the event handler</param>
        public void TryShowDragDropInterface(DragEventArgs e)
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems) || e.DataView.Contains(StandardDataFormats.WebLink))
            {
                // User is dragging files/folders/websites into LauncherX
                DragDropInterface.Visibility = Visibility.Visible;
            }
            else
            {
                DragDropInterface.Visibility = Visibility.Collapsed;
            }

        }

        /// <summary>
        /// Method that adds a new GridViewTile to the ItemsGridView
        /// </summary>
        /// <param name="executingPath">ExecutingPath in GridViewTile</param>
        /// <param name="executingArguments">ExecutingArguments in GridViewTile</param>
        /// <param name="displayText">DisplayText in GridViewTile</param>
        /// <param name="imageSource">ImageSource in GridViewTile</param>
        /// <returns>The GridViewTile created</returns>
        private GridViewTile AddGridViewTile(string executingPath, string executingArguments, string displayText, BitmapImage imageSource)
        {
            // Create new GridViewTile for each item
            GridViewTile gridViewTile = new GridViewTile();
            gridViewTile.ExecutingPath = executingPath;
            gridViewTile.ExecutingArguments = executingArguments;
            gridViewTile.DisplayText = displayText;
            gridViewTile.ImageSource = imageSource;
            // NEW-TILE SIZE FIX (user: "the items I add don't get sized to match"): a freshly
            // created tile kept the raw GridScale size (~105 px) because nothing re-ran the
            // layout engine after an item was added — only new GROUPS did that below. Give it
            // the default size and run the same two-pass deferred layout so the new tile takes
            // the current cell size (and the column count capped by the new item count) at once.
            gridViewTile.Size = 1.0;
            try { LayoutGroupBoxes(UserSettingsClass.GroupColumns); } catch { }
            this.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                try { LayoutGroupBoxes(UserSettingsClass.GroupColumns); } catch { }
            });
            // Hover halo follows the group corner radius (user request)
            gridViewTile.SetHoverHaloRadius(UserSettingsClass.GroupCornerRadius);
            gridViewTile.Drop += GridViewTile_Drop;
            gridViewTile.DragOver += GridViewTile_DragOver;
            gridViewTile.DragEnter += GridViewTile_DragEnter;
            gridViewTile.DragLeave += GridViewTile_DragLeave;
            ItemsGridView.Items.Add(gridViewTile);

            return gridViewTile;
        }

        /// <summary>
        /// Creates a new (empty) GridViewTileGroup with the given display name, wires up its events,
        /// and adds it to the ItemsGridView (user requests #5 and #8). Returns the created group.
        /// </summary>
        private GridViewTileGroup AddGridViewTileGroup(string displayText)
        {
            GridViewTileGroup group = new GridViewTileGroup();
            group.DisplayText = displayText;
            group.Size = UserSettingsClass.GridScale;
            group.SetCornerRadius(UserSettingsClass.GroupCornerRadius);
            group.SetRevealHover(UserSettingsClass.RevealEffectEnabled);
            // Size/position is finalised by LayoutGroupBoxes() which runs in ApplyFromSettings and
            // whenever the column count changes; give it a sensible default width for now.
            group.ApplyGroupBoxSize(105 * Math.Sqrt(UserSettingsClass.GridScale), 95 * Math.Sqrt(UserSettingsClass.GridScale), Math.Sqrt(UserSettingsClass.GridScale));
            group.Drop += GridViewTileGroup_Drop;
            group.DragOver += GridViewTileGroup_DragOver;
            // DRAG AFFORDANCE PARITY: deserialized groups and drop-created groups wire all four
            // drag events; groups created through this path used to wire only two, so they had
            // no hover affordance and could keep a stale highlight. One consistent wiring now.
            group.DragEnter += GridViewTileGroup_DragEnter;
            group.DragLeave += GridViewTileGroup_DragLeave;
            group.Tapped += (s, e) => { /* handled inside the control */ };
            ItemsGridView.Items.Add(group);

            // NEW-GROUP CARD SIZE FIX (user: groups created via the Add-folder / drop flows
            // rendered tiny until Settings was opened): same deferred LayoutGroupBoxes pass
            // as CreateGroupFromTilesWithDialog — the wrap grid has not measured the new
            // card yet, so run once now and once after the layout settles.
            try { LayoutGroupBoxes(UserSettingsClass.GroupColumns); } catch { }
            this.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                try { LayoutGroupBoxes(UserSettingsClass.GroupColumns); } catch { }
            });

            return group;
        }

        /// <summary>
        /// Generates the next default group name "Group N" where N is one higher than any existing
        /// "Group N" already present (user requests #7 and #8).
        /// </summary>
        private string GenerateDefaultGroupName()
        {
            int maxNumber = 0;
            foreach (object obj in ItemsGridView.Items)
            {
                if (obj is GridViewTileGroup group)
                {
                    string name = group.DisplayText ?? string.Empty;
                    if (name.StartsWith("Group ", StringComparison.OrdinalIgnoreCase))
                    {
                        string numPart = name.Substring(6).Trim();
                        if (int.TryParse(numPart, out int n))
                        {
                            maxNumber = Math.Max(maxNumber, n);
                        }
                    }
                }
            }
            return "Group " + (maxNumber + 1);
        }

        /// <summary>
        /// Method that converts the items in the ItemsGridView to a List of UserControls (containing both GridViewTile and GridViewTileGroups, in order)
        /// </summary>
        /// <returns>List of UserControls in ItemsGridView</returns>
        private List<UserControl> SerialiseGridViewItemsToList()
        {
            List<UserControl> controls = new List<UserControl>(); 

            // Retrieve all the items in LauncherX
            foreach (UserControl gridViewItem in ItemsGridView.Items)
            {
                if (gridViewItem is GridViewTile)
                {
                    GridViewTile gridViewTile = gridViewItem as GridViewTile;
                    controls.Add(gridViewTile);
                }
                else if (gridViewItem is GridViewTileGroup)
                {
                    GridViewTileGroup gridViewTileGroup = gridViewItem as GridViewTileGroup;
                    controls.Add(gridViewTileGroup);
                }
            }

            return controls;
        }

        /// <summary>
        /// Converts a list of UserControls (containing both GridViewTile and GridViewTileGroups, in order) to items in the ItemsGridView
        /// </summary>
        /// <param name="controls"></param>
        private void DeserialiseListToGridViewItems(List<UserControl> controls)
        {
            ItemsGridView.Items.Clear();

            // Add the loaded controls to the ItemsGridView
            foreach (UserControl control in controls)
            {
                if (control is GridViewTile)
                {
                    // Hook up event handlers
                    GridViewTile gridViewTile = (GridViewTile)control;
                    gridViewTile.Drop += GridViewTile_Drop;
            gridViewTile.DragOver += GridViewTile_DragOver;
                    gridViewTile.DragEnter += GridViewTile_DragEnter;
                    gridViewTile.DragLeave += GridViewTile_DragLeave;
                    // Hover halo follows the group corner radius (user request)
                    gridViewTile.SetHoverHaloRadius(UserSettingsClass.GroupCornerRadius);
                    ItemsGridView.Items.Add(gridViewTile);
                }
                else if (control is GridViewTileGroup)
                {
                    // Hook up event handlers
                    GridViewTileGroup gridViewTileGroup = (GridViewTileGroup)control;
                    gridViewTileGroup.DragEnter += GridViewTileGroup_DragEnter;
                    gridViewTileGroup.DragOver += GridViewTileGroup_DragOver;
                    gridViewTileGroup.DragLeave += GridViewTileGroup_DragLeave;
                    gridViewTileGroup.Drop += GridViewTileGroup_Drop;
                    // FIRST-LAUNCH RADIUS FIX (user: corners stayed square until the Settings
                    // window was opened): the group cards' rounding was only pushed in
                    // ApplyFromSettings â€” which runs BEFORE the items are loaded, so no group
                    // existed yet. Apply it here, right after each group is added, so the
                    // stored "group box corner radius" is honoured from the very first paint.
                    gridViewTileGroup.SetCornerRadius(UserSettingsClass.GroupCornerRadius);
                    ItemsGridView.Items.Add(gridViewTileGroup);

                    // Hook up event handlers for GridViewTiles inside the group as well, 
                    // in case the user chooses to remove them from the group 
                    // and dragging and dropping should work in that case
                    foreach (GridViewTile gridViewTile in gridViewTileGroup.Items)
                    {
                        gridViewTile.Drop += GridViewTile_Drop;
            gridViewTile.DragOver += GridViewTile_DragOver;
                        gridViewTile.DragEnter += GridViewTile_DragEnter;
                        gridViewTile.DragLeave += GridViewTile_DragLeave;
                    }
                }
            }
        }

        // Event Handlers
        public async void Container_Loaded(object sender, RoutedEventArgs e)
        {
            Classes.DiagnosticsLog.Write("Container_Loaded fired");
            try
            {
                StartMainChromeWatchdog();
                StartIdleWorkingSetTrim();
                await LoadEverythingAsync();
            }
            catch (Exception ex)
            {
                // Never leave the app stuck on the loading dialog. Log the error and surface it.
                Classes.DiagnosticsLog.Write("Container_Loaded FAILED: " + ex);
                try
                {
                    string logPath = System.IO.Path.Combine(UserSettingsClass.SettingsDir, "crash.log");
                    System.IO.File.AppendAllText(logPath,
                        DateTime.Now.ToString("o") + " Container_Loaded: " + ex + Environment.NewLine);
                }
                catch { }

                try { LoadingDialog.Visibility = Visibility.Collapsed; StopLoadingShimmer(); } catch { }
            }
        }

        /// <summary>
        /// Core startup load logic, wrapped by Container_Loaded so exceptions can't leave the app
        /// stuck on the "Loading your items..." dialog.
        /// </summary>
        private async Task LoadEverythingAsync()
        {
            // A load (re)start invalidates the "safe to save" state until it completes again.
            // This also protects manual Container_Loaded re-runs (restore/import) from saving
            // a partially-loaded grid over fresh data.
            _initialLoadComplete = false;

            // Set Window icon
            UIFunctionsClass.SetWindowLauncherXIcon(this);

            // Set Window Background
            UIFunctionsClass.SetWindowBackground(this, ContainerFallbackBackgroundBrush);

            // Show LoadingDialog while loading items and settings
            LoadingDialog.Visibility = Visibility.Visible;
            StartLoadingShimmer();

            // OPT-IN DIAGNOSTICS (LAUNCHERX_DIAG=1): resets %APPDATA%\LauncherX\logs\startup.log
            // so an empty tab / skipped item can be explained instead of silently missing.
            Classes.DiagnosticsLog.Reset();
            Classes.DiagnosticsLog.Write("SettingsDir='" + UserSettingsClass.SettingsDir + "' DataDir='" + UserSettingsClass.DataDir + "'");
            Classes.DiagnosticsLog.Write("Tabs=" + UserSettingsClass.Tabs.Count + " CurrentTabIndex=" + UserSettingsClass.CurrentTabIndex + " UpgradeRequired=" + UserSettingsClass.UpgradeRequired());

            // Create settings directories
            UserSettingsClass.CreateSettingsDirectories();

            // Ensure the per-tab data directories exist (and migrate legacy items into tab_0)
            // before we load items. This must happen after settings are read below, but the
            // legacy migration needs to run regardless; we call it again after reading settings.
            UserSettingsClass.EnsureTabDirectories();

            // Upgrade settings and write new settings file if necessary
            if (UserSettingsClass.UpgradeRequired())
            {
                UserSettingsClass.UpgradeUserSettings();
                UserSettingsClass.WriteSettingsFile();
                UserSettingsClass.ClearOldTempDirectories();

                // Retrieve user settings from file
                UserSettingsClass.TryReadSettingsFile();

                // Once we have initialised the UserSettingsClass with the correct values, update from UserSettingsClass
                ApplyFromSettings();

                // Monitor when the window is resized so that we can adjust the position of the GridView as necesssary
                // (unsubscribe first so a repeated Container_Loaded can never stack duplicate handlers)
                this.SizeChanged -= WindowEx_SizeChanged;
                this.SizeChanged += WindowEx_SizeChanged;

                // Upgrade items as well
                List<Dictionary<string, object>> oldLauncherXItems = await UserSettingsClass.UpgradeOldLauncherXItems();

                foreach (Dictionary<string, object> gridViewTileProps in oldLauncherXItems)
                {
                    string executingPath = gridViewTileProps["ExecutingPath"] as string;
                    string executingArguments = gridViewTileProps["ExecutingArguments"] as string;
                    string displayText = gridViewTileProps["DisplayText"] as string;
                    BitmapImage imageSource = gridViewTileProps["ImageSource"] as BitmapImage;
                    AddGridViewTile(executingPath, executingArguments, displayText, imageSource);
                }

                // Save items after
                await UserSettingsClass.SaveLauncherXItems(ItemsGridView.Items);

                // Build the tab strip UI from the saved tabs
                RebuildTabStrip();

                // Hide LoadingDialog once done (the upgrade path previously never hid it,
                // leaving the user stuck behind the "Loading your items..." overlay).
                await Task.Delay(20);
                LoadingDialog.Visibility = Visibility.Collapsed; StopLoadingShimmer();
            }
            else
            {
                // Retrieve user settings from file
                UserSettingsClass.TryReadSettingsFile();
                Classes.DiagnosticsLog.Write("settings read: Tabs=" + UserSettingsClass.Tabs.Count + " tab=" + UserSettingsClass.CurrentTabIndex);

                // Now that settings (incl. tab list) are known, make sure the tab directories exist
                UserSettingsClass.EnsureTabDirectories();

                // Once we have initialised the UserSettingsClass with the correct values, update from UserSettingsClass
                Classes.DiagnosticsLog.Write("ApplyFromSettings begin");
                ApplyFromSettings();
                Classes.DiagnosticsLog.Write("ApplyFromSettings done");

                // Monitor when the window is resized so that we can adjust the position of the GridView as necesssary
                // (unsubscribe first so a repeated Container_Loaded can never stack duplicate handlers)
                this.SizeChanged -= WindowEx_SizeChanged;
                this.SizeChanged += WindowEx_SizeChanged;

                // Build the tab strip UI from the saved tabs
                RebuildTabStrip();
                Classes.DiagnosticsLog.Write("RebuildTabStrip done");

                // Load LauncherX items for the current tab
                List<UserControl> controls = await UserSettingsClass.LoadLauncherXItems();
                Classes.DiagnosticsLog.Write("loaded controls=" + (controls?.Count ?? -1));

                DeserialiseListToGridViewItems(controls);

                // The items were just added, so re-apply the group-box layout (size + column count)
                // to them â€” LayoutGroupBoxes ran earlier when the grid was still empty. (User: first
                // launch showed 1 full-width column because the boxes kept their default size.)
                LayoutGroupBoxes(UserSettingsClass.GroupColumns);

                // STAGGERED ENTRANCE (beautification): cards glide in after startup load.
                this.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, AnimateCardsIn);

            }

            // Monitor the linked folders to check for changes (all tabs, not just this one)
            SyncLinkedFolderWatchers();
           
            // Check if there were errors adding files
            if (UserSettingsClass.ErrorAddingItems() == true)
            {
                AddItemsErrorWindow addItemsErrorWindow = new AddItemsErrorWindow();

                foreach (string path in UserSettingsClass.ErrorPaths)
                {
                    addItemsErrorWindow.Items.Add(path);
                }

                UIFunctionsClass.CreateModalWindow(addItemsErrorWindow, this);
            }

            // Hide LoadingDialog once done
            await Task.Delay(20);
            LoadingDialog.Visibility = Visibility.Collapsed; StopLoadingShimmer();

            // MARK THE LOAD COMPLETE BEFORE THE UPDATE CHECK: IsUpdateAvailable() awaits the
            // network (seconds when offline), and until the flag was set every user action in
            // that window silently skipped its undo snapshot and its save (CanPushUndoSnapshot
            // / save paths return early). The grid is fully built at this point.
            _initialLoadComplete = true;
            UpdateUndoRedoMenuState();

            // Check for updates and display the InfoBar if necessary. This must never crash startup
            // (e.g. when the network is blocked / GitHub unreachable) â€” wrap it defensively.
            try
            {
                bool? isUpdateAvailable = await UpdatesClass.IsUpdateAvailable();
                if (isUpdateAvailable == true)
                {
                    UpdateInfoBar.IsOpen = true;
                }
            }
            catch
            {
                // Network/API failures are non-fatal; just skip the update check.
            }

            // (_initialLoadComplete was already set right after the grid finished loading, before
            // the network update check — see above.)
        }

        private async void MultiFileSystemWatcher_WatchedChanged(object sender, EventArgs e)
        {
            // DEBOUNCE (performance pass): FileSystemWatcher raises one event per changed file
            // with no coalescing, and each event used to rebuild the ENTIRE grid. Unzipping 200
            // files into a linked folder therefore ran 200 full teardown/rebuild cycles. One
            // trailing reload 400 ms after the last change is what the user actually needs.
            try
            {
                if (_watchDebounce == null)
                {
                    _watchDebounce = DispatcherQueue.CreateTimer();
                    _watchDebounce.Interval = TimeSpan.FromMilliseconds(400);
                    _watchDebounce.IsRepeating = false;
                    _watchDebounce.Tick += (s, _) =>
                    {
                        try { _ = ReloadFromLinkedFoldersAsync(); } catch { }
                    };
                }
                _watchDebounce.Stop();
                _watchDebounce.Start();
            }
            catch { }
        }

        private Microsoft.UI.Dispatching.DispatcherQueueTimer _watchDebounce;

        private async Task ReloadFromLinkedFoldersAsync()
        {
            // Update the ItemsGridView
            await DispatcherQueue.EnqueueAsync(async () =>
            {
                List<UserControl> gridViewItems = SerialiseGridViewItemsToList();
                await UserSettingsClass.UpdateItemsFromLinkedFolders(gridViewItems);
                DeserialiseListToGridViewItems(gridViewItems);
            });
        }

        private void GetUpdateBtn_Click(object sender, RoutedEventArgs e)
        {
            // Navigate to GitHub releases page and exit application
            Process.Start(new ProcessStartInfo { FileName = "https://github.com/Apollo199999999/LauncherX/releases", UseShellExecute = true });
            App.ExitApplication();
        }

        private void ItemsGridViewItems_VectorChanged(Windows.Foundation.Collections.IObservableVector<object> sender, Windows.Foundation.Collections.IVectorChangedEventArgs @event)
        {
            if (_batchReorderUpdating)
            {
                _batchReorderItemsChanged = true;
                return;
            }

            // COALESCE (performance pass): loading a 60-item tab fires this 60 times, and each
            // run used to walk every item for the counter and re-layout the header text. Only
            // the final state matters, so the refresh runs once, after the batch settles.
            if (_countsUpdateQueued) return;
            _countsUpdateQueued = true;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                _countsUpdateQueued = false;
                try
                {
                    // Show/Hide the EmptyNotice depending on whether there are items in the grid
                    EmptyNotice.Visibility = ItemsGridView.Items.Count > 0
                        ? Visibility.Collapsed
                        : Visibility.Visible;

                    // Keep the item/group counter up to date (Issue #33 feature 11)
                    UpdateItemCounts();
                }
                catch { }
            });
        }

        private bool _countsUpdateQueued;

        private DateTime _lastGridDragOverUtc;

        private async void AddFileBtn_Click(object sender, RoutedEventArgs e)
        {
            AddFileDialog addFileDialog = new AddFileDialog()
            {
                XamlRoot = Container.XamlRoot
            };

            ContentDialogResult result = await addFileDialog.ShowAsync();

            if (result == ContentDialogResult.Primary)
            {
                // Allow undoing the addition (undo/redo feature)
                await PushUndoSnapshotAsync();

                // Show LoadingDialog while loading items and settings
                LoadingDialog.Visibility = Visibility.Visible;
                await Task.Delay(10);

                // Add the files from the addFileDialog
                foreach (AddFileDialogListViewItem fileItem in addFileDialog.AddedFiles)
                {
                    // Create new GridViewTile for each item
                    AddGridViewTile(fileItem.ExecutingPath, fileItem.ExecutingArguments, fileItem.DisplayText, fileItem.FileIcon);
                }

                // Save items
                await UserSettingsClass.SaveLauncherXItems(ItemsGridView.Items);

                // Hide LoadingDialog
                await Task.Delay(20);
                LoadingDialog.Visibility = Visibility.Collapsed; StopLoadingShimmer();
            }
        }

        private async void AddFolderBtn_Click(object sender, RoutedEventArgs e)
        {
            AddFolderDialog addFolderDialog = new AddFolderDialog()
            {
                XamlRoot = Container.XamlRoot
            };

            ContentDialogResult result = await addFolderDialog.ShowAsync();

            if (result != ContentDialogResult.Primary)
            {
                return;    
            }

            // Allow undoing the addition (undo/redo feature)
            await PushUndoSnapshotAsync();
            // Show LoadingDialog while loading items and settings
            LoadingDialog.Visibility = Visibility.Visible;
            await Task.Delay(10);

            // DUPLICATE FOLDER GUARD (user request): warn when a folder of the SAME TYPE
            // (Linked / Shortcut) with the SAME PATH is already in LauncherX; "No" skips the
            // duplicates and still adds the new ones.
            List<AddFolderDialogListViewItem> foldersToAddItems = addFolderDialog.AddedFolders.ToList();
            foreach (AddFolderDialogListViewItem folderItem in foldersToAddItems.ToList())
            {
                bool isLinked = folderItem.FolderType == "Linked";
                if (FolderTileExists(folderItem.ExecutingPath, isLinked))
                {
                    bool addAnyway = await ConfirmAddDuplicateFoldersAsync(1);
                    if (!addAnyway)
                    {
                        foldersToAddItems.Remove(folderItem);
                    }
                }
            }

            // GROUP OPTIONS (user request): the dialog offers "without a group" vs "into a new
            // group" â€” exactly like the Add-executables dialog. The group is created only when
            // at least one folder survived the duplicate guard (an empty group would linger).
            GridViewTileGroup folderTargetGroup = null;
            if (addFolderDialog.CreateGroup && foldersToAddItems.Count > 0)
            {
                string groupName = string.IsNullOrWhiteSpace(addFolderDialog.GroupName)
                    ? GenerateDefaultGroupName()
                    : addFolderDialog.GroupName;
                folderTargetGroup = AddGridViewTileGroup(groupName);
            }

            // Add the folders from the addFolderDialog
            foreach (AddFolderDialogListViewItem folderItem in foldersToAddItems)
            {
                // Create the tile(s) for this folder, then route them into the target group.
                // Depending on FolderType we add the folder differently:
                //   Shortcut â†’ ONE tile; clicking opens the folder in File Explorer.
                //   Linked (NEW semantics, user request) â†’ ONE tile; clicking opens the
                //   folder's contents INSIDE LauncherX (in-app browser with Back/Forward,
                //   rename, copy/paste, ... â€” all applied to the real folder).
                if (folderItem.FolderType == "Shortcut")
                {
                    GridViewTile shortcutTile = AddGridViewTile(folderItem.ExecutingPath, "", folderItem.DisplayText, folderItem.FolderIcon);
                    MoveTileIntoGroup(shortcutTile, folderTargetGroup);
                }
                else if (folderItem.FolderType == "Linked")
                {
                    GridViewTile linkedTile = AddGridViewTile(folderItem.ExecutingPath, "", folderItem.DisplayText, folderItem.FolderIcon);
                    linkedTile.IsAppFolderLink = true;
                    MoveTileIntoGroup(linkedTile, folderTargetGroup);
                }
            }

            // Save items
            await UserSettingsClass.SaveLauncherXItems(ItemsGridView.Items);

            // Hide LoadingDialog
            await Task.Delay(20);
            LoadingDialog.Visibility = Visibility.Collapsed; StopLoadingShimmer();
        }

        /// <summary>
        /// Helper for the folder-add flows: when a target group was requested, the tile is
        /// pulled out of the grid and placed into the group's canonical Items collection
        /// (the group dialog renders them from there).
        /// </summary>
        private void MoveTileIntoGroup(GridViewTile tile, GridViewTileGroup targetGroup)
        {
            try
            {
                if (tile == null || targetGroup == null) return;
                // Wire the tile to the group (size, association, halo radius) and move it out
                // of the main grid — mirrors GridViewTileGroup.AddTileToGroup.
                tile.Size = targetGroup.Size;
                tile.AssociateGroup(targetGroup);
                tile.SetHoverHaloRadius(UserSettingsClass.GroupCornerRadius);
                ItemsGridView.Items.Remove(tile);
                targetGroup.Items.Add(tile);
            }
            catch { }
        }

        /// <summary>
        /// Rebuilds the linked-folder watch list from the LIVE grid of the current tab plus every
        /// other tab's item files on disk. Called whenever the set of linked folders can change
        /// (startup, tab switch, undo/redo restore, tab removal, adding a linked folder).
        /// </summary>
        private void SyncLinkedFolderWatchers()
        {
            try
            {
                if (multiFileSystemWatcher == null) return;
                List<string> wanted = new List<string>();
                try
                {
                    List<GridViewTile> liveLinked = UserSettingsClass.FindAllLinkedFolderGridViewTiles(SerialiseGridViewItemsToList());
                    foreach (string folder in UserSettingsClass.FindLinkedFolderPaths(liveLinked))
                    {
                        if (!wanted.Contains(folder)) wanted.Add(folder);
                    }
                }
                catch { }
                try
                {
                    foreach (string folder in UserSettingsClass.FindAllLinkedFolderPathsOnDisk())
                    {
                        if (!wanted.Contains(folder)) wanted.Add(folder);
                    }
                }
                catch { }

                List<string> current = new List<string>(multiFileSystemWatcher.WatchedPaths);
                if (current.Count == wanted.Count && current.All(w => wanted.Contains(w))) return;

                multiFileSystemWatcher.WatchedPaths.Clear();
                foreach (string folder in wanted)
                {
                    multiFileSystemWatcher.WatchedPaths.Add(folder);
                }
            }
            catch { }
        }

        private async void AddWebsiteBtn_Click(object sender, RoutedEventArgs e)
        {
            AddWebsiteDialog addWebsiteDialog = new AddWebsiteDialog()
            {
                XamlRoot = Container.XamlRoot
            };

            ContentDialogResult result = await addWebsiteDialog.ShowAsync();

            if (result == ContentDialogResult.Primary)
            {
                // Allow undoing the addition (undo/redo feature)
                await PushUndoSnapshotAsync();

                // Show LoadingDialog while loading items and settings
                LoadingDialog.Visibility = Visibility.Visible;
                await Task.Delay(10);

                // Get the icon of the website
                BitmapImage websiteIcon = IconHelpers.GetWebsiteIcon(addWebsiteDialog.InputWebsiteUrl);

                // Create new GridViewTile to display the website
                AddGridViewTile(addWebsiteDialog.InputWebsiteUrl, "", addWebsiteDialog.InputWebsiteUrl, websiteIcon);

                // Save items (previously this ran even when the dialog was cancelled, which
                // could persist a partial grid over good data during startup)
                await UserSettingsClass.SaveLauncherXItems(ItemsGridView.Items);

                // Hide LoadingDialog
                await Task.Delay(20);
                LoadingDialog.Visibility = Visibility.Collapsed; StopLoadingShimmer();
            }
        }

        // SINGLE-INSTANCE SETTINGS (user: repeated Settings clicks opened multiple windows):
        // while a Settings window is open, further clicks just bring it to the foreground.
        private static SettingsWindow _openSettingsWindow;

        /// <summary>
        /// MoreTools (â‹¯) toolbar button: plays the spring pulse (user request: the Settings
        /// button's animation must exist here too) and makes sure the flyout never slices
        /// against the bottom of the window â€” it flips UP when there is not enough room.
        /// </summary>
        private void MoreToolsButton_Click(object sender, RoutedEventArgs e)
        {
            try { PlayButtonPulse(sender as FrameworkElement, withRotation: true); } catch { }

            try
            {
                bool multi = ItemsGridView.SelectionMode == ListViewSelectionMode.Multiple &&
                             ItemsGridView.SelectedItems.Count > 0;

                // MULTI-SELECT (user request: the batch actions that the per-tile RIGHT-CLICK
                // menu offers must also exist behind the ⋯ button while multi-select is on):
                // swap the ⋯ flyout content for the same batch entries (Add N to group /
                // Open N / Remove N) positioned under the button.
                if (multi)
                {
                    MenuFlyout batchMenu = BuildBatchSelectionMenu();
                    if (batchMenu != null && sender is Button batchButton)
                    {
                        batchButton.ContextFlyout = null; // keep the default flyout unused
                        var options = new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
                        {
                            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom
                        };
                        batchMenu.ShowAt(batchButton, options);
                        return;
                    }
                }

                UpdateMoreToolsMenuState();

                if (sender is Button button && button.Flyout is MenuFlyout menu)
                {
                    // Estimate the open menu's height from its visible entries.
                    double estimatedHeight = 8;
                    foreach (object rawItem in menu.Items)
                    {
                        if (rawItem is MenuFlyoutItem item && item.Visibility == Visibility.Visible)
                        {
                            estimatedHeight += 34;
                        }
                        else if (rawItem is MenuFlyoutSeparator sep && sep.Visibility == Visibility.Visible)
                        {
                            estimatedHeight += 9;
                        }
                    }

                    if (this.Content is FrameworkElement root)
                    {
                        Windows.Foundation.Point btnBottomInWindow = button
                            .TransformToVisual(root)
                            .TransformPoint(new Windows.Foundation.Point(0, button.ActualHeight));
                        double roomBelow = root.ActualHeight - btnBottomInWindow.Y;
                        menu.Placement = roomBelow < estimatedHeight
                            ? Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Top
                            : Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom;
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// Builds the batch-selection menu (the same entries the per-tile right-click menu
        /// offers while multi-select is active): Add N items to group / Open N items /
        /// Remove N items from LauncherX. Shown from the ⋯ button while multi-select is on.
        /// </summary>
        private MenuFlyout BuildBatchSelectionMenu()
        {
            try
            {
                List<object> selected = ItemsGridView.SelectedItems.ToList();

                int groupableCount = 0;
                foreach (object item in selected)
                {
                    if (item is GridViewTile t && !t.IsLinkedFolder)
                    {
                        groupableCount++;
                    }
                }

                MenuFlyout flyout = new MenuFlyout();

                if (groupableCount > 0)
                {
                    MenuFlyoutItem addGroup = new MenuFlyoutItem
                    {
                        Text = groupableCount == 1 ? "Add to group" : "Add " + groupableCount + " items to group",
                        Icon = new FontIcon { Glyph = "\uE8F4" }
                    };
                    addGroup.Click += (s, args) => { try { _ = AddSelectedItemsToNewGroup(); } catch { } };
                    flyout.Items.Add(addGroup);
                    flyout.Items.Add(new MenuFlyoutSeparator());
                }

                MenuFlyoutItem openAll = new MenuFlyoutItem
                {
                    Text = selected.Count == 1 ? "Open" : "Open " + selected.Count + " items",
                    Icon = new FontIcon { Glyph = "\uE8E5" }
                };
                openAll.Click += (s, args) => { try { _ = OpenSelectedItems(); } catch { } };
                flyout.Items.Add(openAll);

                MenuFlyoutItem removeAll = new MenuFlyoutItem
                {
                    Text = selected.Count == 1 ? "Remove from LauncherX" : "Remove " + selected.Count + " items from LauncherX",
                    Icon = new FontIcon { Glyph = "\uE74D" }
                };
                removeAll.Click += (s, args) => { try { _ = RemoveSelectedItems(); } catch { } };
                flyout.Items.Add(removeAll);

                return flyout;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// ADD-TO-GROUP (user request): the "Add to group" menu entry is available while one
        /// or more items are selected in multi-select mode — EXCLUDING tiles that belong to
        /// a linked folder (they must stay in sync with their folder) and excluding group
        /// cards (they cannot be nested).
        /// </summary>
        private void UpdateMoreToolsMenuState()
        {
            try
            {
                bool multi = ItemsGridView.SelectionMode == ListViewSelectionMode.Multiple;
                bool hasEligible = false;
                int eligibleCount = 0;
                if (multi)
                {
                    foreach (object item in ItemsGridView.SelectedItems)
                    {
                        if (item is GridViewTile tile && !tile.IsLinkedFolder)
                        {
                            eligibleCount++;
                            hasEligible = true;
                        }
                    }
                }
                AddSelectedToGroupMenuItem.Visibility = hasEligible ? Visibility.Visible : Visibility.Collapsed;
                AddSelectedToGroupSeparator.Visibility = hasEligible ? Visibility.Visible : Visibility.Collapsed;
                if (hasEligible)
                {
                    AddSelectedToGroupMenuItem.Text = eligibleCount == 1
                        ? "Add to group"
                        : "Add " + eligibleCount + " items to group";
                }
            }
            catch { }
        }

        /// <summary>
        /// ADD-TO-GROUP (user request): opens the group-naming dialog and, on Save, moves
        /// all selected (non-linked) tiles into the newly created group. Linked-folder tiles
        /// are skipped (they must stay in sync with their folder) and a toast explains it.
        /// </summary>
        private async void AddSelectedToGroupMenuItem_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Only standalone tiles may be grouped (not groups, not linked-folder items).
                List<GridViewTile> selectedTiles = new List<GridViewTile>();
                int skipped = 0;
                int firstIndex = -1;
                foreach (object item in ItemsGridView.SelectedItems.ToList())
                {
                    if (item is GridViewTile tile)
                    {
                        if (tile.IsLinkedFolder)
                        {
                            skipped++;
                            continue;
                        }
                        selectedTiles.Add(tile);
                        int idx = ItemsGridView.Items.IndexOf(tile);
                        if (firstIndex < 0 || (idx >= 0 && idx < firstIndex))
                        {
                            firstIndex = idx;
                        }
                    }
                }

                if (selectedTiles.Count == 0)
                {
                    if (skipped > 0)
                    {
                        Classes.ToastClass.Show(
                            "The selected item" + (skipped == 1 ? "" : "s") + " belong" + (skipped == 1 ? "s" : "") +
                            " to a linked folder and cannot be moved into a group.",
                            null, null, isError: true);
                    }
                    return;
                }

                // Create the group (naming dialog inside; insert at the first selected tile's spot).
                await CreateGroupFromTilesWithDialog(selectedTiles, firstIndex);

                // Leave multi-select after grouping
                ExitMultiSelectMode();

                if (skipped > 0)
                {
                    Classes.ToastClass.Show(
                        skipped + (skipped == 1 ? " linked-folder item was" : " linked-folder items were") +
                        " left in place (they stay in sync with their folder).",
                        null, null);
                }
            }
            catch { }
        }

        private void SettingsButton_Click(object sender, RoutedEventArgs e)
        {
            if (_openSettingsWindow != null)
            {
                try { _openSettingsWindow.Activate(); } catch { }
                return;
            }

            // Open Settings Window as a modal window
            SettingsWindow settingsWindow = new SettingsWindow();
            _openSettingsWindow = settingsWindow;
            // Feature 2: keep the main window ENABLED so the mouse wheel reaches it while
            // Settings is open ï¿½ the ModalScrim overlay provides the modal click-blocking.
            UIFunctionsClass.CreateModalWindow(settingsWindow, this, false);
            // Feature 2: raise the scrim over the whole main window while Settings is open.
            if (ModalScrim != null)
            {
                ModalScrim.Visibility = Visibility.Visible;
            }

            // ALWAYS-ON-TOP RELATIVE TO MAIN (user: activating the main window from the taskbar
            // let the main window cover Settings): every time THIS window is activated while
            // Settings is open, re-raise Settings. (Ownership via GWL_HWNDPARENT is also set in
            // CreateModalWindow; this is the belt-and-braces re-assertion.)
            this.Activated += SettingsOpen_Activated;

            // "SETTINGS CALLED ALONE" FIX (user: Settings open -> both minimized -> the user
            // brings back ONLY the Settings window (taskbar / tray) -> the main UI window must
            // come back with it). Settings' Activated fires when the user restores or clicks
            // its taskbar button; if the main window is still minimized at that point, restore
            // it too.
            settingsWindow.Activated += SettingsWindow_Activated;

            // Apply user settings once the SettingsWindow is closed
            settingsWindow.Closed += (s, e) =>
            {
                _openSettingsWindow = null;
                _settingsMinimizedWithMain = false;
                this.Activated -= SettingsOpen_Activated;
                try { settingsWindow.Activated -= SettingsWindow_Activated; } catch { }
                if (ModalScrim != null)
                {
                    ModalScrim.Visibility = Visibility.Collapsed;
                }
                ApplyFromSettings();
            };
        }

        // ===== SETTINGS FOLLOWS MAIN MINIMIZE/RESTORE =====
        private bool _settingsMinimizedWithMain = false;

        /// <summary>
        /// Main window presenter state changed: when the main window minimizes, minimize the open
        /// Settings window too; when the main window comes back, restore Settings — but only if we
        /// were the ones who minimized it (the user's own minimize of Settings must survive).
        /// </summary>
        private void MainAppWindow_Changed(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowChangedEventArgs args)
        {
            try
            {
                if (_openSettingsWindow == null) return;
                if (sender.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter mainPresenter) return;
                if (_openSettingsWindow.AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter setPresenter) return;
                // NOTE: Win32 ShowWindow(SW_SHOWMINNOACTIVE) is used instead of
                // OverlappedPresenter.Minimize(): the presenter call activated the main window
                // again, so the main window popped back out of the taskbar while Settings was
                // the one minimized. SW_SHOWMINNOACTIVE minimizes Settings without touching
                // the main window's minimized state.
                IntPtr settingsHwnd = WinRT.Interop.WindowNative.GetWindowHandle(_openSettingsWindow);
                if (mainPresenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
                {
                    if (setPresenter.State != Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
                    {
                        Shell32.ShowWindow(settingsHwnd, 7); // SW_SHOWMINNOACTIVE
                        _settingsMinimizedWithMain = true;
                    }
                }
                else if (_settingsMinimizedWithMain)
                {
                    _settingsMinimizedWithMain = false;
                    if (setPresenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
                    {
                        Shell32.ShowWindow(settingsHwnd, 9); // SW_RESTORE
                    }
                }
            }
            catch { }
        }

        private void SettingsOpen_Activated(object sender, object e)
        {
            if (_openSettingsWindow != null)
            {
                try { _openSettingsWindow.Activate(); } catch { }
            }
        }

        /// <summary>
        /// Settings window got activated (restored from the taskbar, clicked, or invoked on its
        /// own). If the main window is minimized at that moment, bring it back as well so the
        /// pair is never split (user requirement).
        /// </summary>
        private void SettingsWindow_Activated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs args)
        {
            try
            {
                if (_openSettingsWindow == null) return;
                if (args.WindowActivationState == Microsoft.UI.Xaml.WindowActivationState.Deactivated) return;
                if (this.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter mainPresenter &&
                    mainPresenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
                {
                    _settingsMinimizedWithMain = false;
                    IntPtr mainHwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                    Shell32.ShowWindow(mainHwnd, 9); // SW_RESTORE
                    Classes.DiagnosticsLog.Write("settings: activated alone while main minimized -> main restored");
                }
            }
            catch { }
        }

        // ================= MODAL SCRIM (feature 2) =================
        // While Settings is open this transparent overlay covers the main window: pointer
        // presses are eaten (Settings stays modal), but wheel deltas scroll the item grid.

        private void ModalScrim_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            // Block all clicks (including titlebar drag) from reaching the main window.
            e.Handled = true;
        }

        private void ModalScrim_PointerWheelChanged(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                int delta = e.GetCurrentPoint(ModalScrim).Properties.MouseWheelDelta;
                ScrollViewer sv = FindScrollViewer(ItemsGridView);
                if (sv != null)
                {
                    // Standard wheel-notation: 3 notches per wheel click x 16px per notch = 48px.
                    double offset = Math.Max(0, Math.Min(
                        sv.VerticalOffset - (delta / 120.0) * 48,
                        sv.ScrollableHeight));
                    sv.ChangeView(null, offset, null);
                }
                e.Handled = true;
            }
            catch { }
        }

        /// <summary>
        /// Recursively finds the first ScrollViewer in the visual tree (feature 2: the main
        /// ItemsGridView's internal scroll host).
        /// </summary>
        private static ScrollViewer FindScrollViewer(Microsoft.UI.Xaml.DependencyObject root)
        {
            if (root == null)
            {
                return null;
            }
            if (root is ScrollViewer sv)
            {
                return sv;
            }
            int count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                ScrollViewer result = FindScrollViewer(
                    Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i));
                if (result != null)
                {
                    return result;
                }
            }
            return null;
        }

        // This section of event handlers handles dragging items in the GridView to make groups
        // The code within the event handlers for GridViewTile will only fire when
        // they are in MainWindow's ItemsGridView, since e.Data.Properties["DraggedControl"] == null
        // if the GridViewTile is in the ItemsGridView of the GridViewTileControl
        // (ItemsGridView_DragItemsStarting is not fired)

        // When an item in the GridView is being dragged, add the selected controls to the data package that is transferred in Drag-Drop operations
        private void ItemsGridView_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
        {
            Classes.DiagnosticsLog.Write("DragItemsStarting items=" + e.Items.Count + " multi=" + (ItemsGridView.SelectionMode == ListViewSelectionMode.Multiple));

            // CUSTOM GESTURE: the ListView's own drag is a dead end in this app — measured, it
            // raises DragItemsStarting and then nothing else at all (no DragOver, no Drop, no
            // DragItemsCompleted), because the modal OS loop freezes the app. The gesture is
            // therefore cancelled and re-implemented with the low-level mouse hook.
            e.Cancel = true;
            Classes.DiagnosticsLog.Write("DragItemsStarting -> custom gesture");
            // UNDO REORDER: a pure drag-reorder rewrites the grid BEFORE DragItemsCompleted
            // runs, so the only place to capture the PRE-drop order is here. Fire-and-forget:
            // the snapshot completes on its own (it must not stall the drag operation).
            _ = PushUndoSnapshotAsync();

            // SLOT MOTION: remember the order and clear stale translations BEFORE the drag can
            // touch anything.
            BeginReorderSession();

            // MULTI-SELECT DRAG (user request): when the grid is in Multiple selection mode
            // and more than one item is selected, dragging ANY selected tile must carry ALL
            // selected tiles (so the user can pick several, then drop them into a group at
            // once). The native e.Items only contains the single tile the pointer went down
            // on; we expand it to the full SelectedItems set. This also means the ghost and
            // the drop logic operate on the whole batch.
            // BATCH-FIRST: resolve the batch BEFORE taking the ghost snapshot so the ghost
            // can carry the batch count badge (amber chip "N") — the user sees how many
            // items are in hand, not just the one under the pointer.
            // MULTI-SELECT DRAG: the ListView clears the selection when the gesture starts, so the
            // batch captured on PointerPressed is the reliable source. Falling back to
            // e.Items (the single pressed card) is what made "select two, then drag" carry one.
            bool multiSelectActive = ItemsGridView.SelectionMode == ListViewSelectionMode.Multiple;

            List<object> sourceItems = new List<object>();
            ResetBatchReorder();
            if (multiSelectActive)
            {
                List<object> pressBatch = _selectionAtPress;

                // A DRAG MUST CARRY THE PRESSED CARD. If the pressed item is not part of the
                // remembered selection (the user pressed a third card, or a folder), the gesture
                // is a single-item drag — otherwise the selection would move/land instead of the
                // card the user actually grabbed.
                bool pressedInsideBatch = pressBatch != null && pressBatch.Count > 0
                    && e.Items.Count > 0 && e.Items.All(item => pressBatch.Contains(item));

                if (pressedInsideBatch && pressBatch.Count > 1
                    && pressBatch.All(item => ItemsGridView.Items.Contains(item)))
                {
                    sourceItems.AddRange(pressBatch);
                }
                else if (ItemsGridView.SelectedItems.Count > 1
                    && e.Items.Count > 0 && e.Items.All(item => ItemsGridView.SelectedItems.Contains(item)))
                {
                    sourceItems.AddRange(ItemsGridView.SelectedItems.Cast<object>());
                }
            }
            if (sourceItems.Count == 0)
            {
                sourceItems.AddRange(e.Items.Cast<object>());
            }

            // REORDER BATCH for this gesture: the live preview and the commit both work on this
            // list. It must be assigned AFTER ResetBatchReorder (which clears it) and after the
            // multi-select expansion — the earlier order silently left it null, so the preview
            // and the commit did nothing and the drag "moved nothing".
            _batchReorderBatch = new List<object>(sourceItems);
            _selectionAtPress = null;

            // If any of the dragged items contain a GridViewTileGroup, simply dont assign DraggedControl
            // to prevent GridViewTileGroups from being added to an existing group/used to create a new group
            bool batchContainsGroup = false;
            List<GridViewTile> draggedItems = new List<GridViewTile>();
            foreach (object draggedItem in sourceItems)
            {
                if (draggedItem is GridViewTileGroup)
                {
                    batchContainsGroup = true;
                }
                else
                {
                    GridViewTile gridViewTile = draggedItem as GridViewTile;
                    if (gridViewTile != null && !draggedItems.Contains(gridViewTile))
                    {
                        draggedItems.Add(gridViewTile);
                    }
                }
            }

            // DRAG VISUALS (split by batch size) — visual is INDEPENDENT of drop rules:
            //   SINGLE item → standard OS drag visual (the item itself under the cursor,
            //     IsContentVisible=true in ItemsGridView_DragOver) + origin dimmed to 0.7.
            //   MULTI-SELECT batch → ONE stacked composite bitmap (MultiDragStack: a
            //     snapshot of each selected card, offset right/down like mobile launchers,
            //     + amber count badge), installed via DragUIOverride.SetContentFromSoftwareBitmap
            //     on DragOver. Applies to EVERY batch: tiles, groups, or mixed, inside or
            //     outside group dialogs. Origins dimmed to 0.7 (slots stay put — nothing
            //     hidden, no popup). Restored in ItemsGridView_DragItemsCompleted.
            //   DROP RULES are separate (below): a batch containing a group carries no
            //     "DraggedControl" payload, so it can never drop INTO a group — but it
            //     still LOOKS like a stack while dragging.
            // DRAG VISUAL: the custom hook-driven deck (the only gesture that works here).
            try
            {
                List<FrameworkElement> stackVisuals = new List<FrameworkElement>();
                foreach (object draggedItem in sourceItems)
                {
                    if (draggedItem is FrameworkElement fe && !stackVisuals.Contains(fe)) stackVisuals.Add(fe);
                }
                if (e.Items.Count > 0 && e.Items[0] is FrameworkElement nativeAnchor)
                {
                    stackVisuals.Remove(nativeAnchor);
                    stackVisuals.Insert(0, nativeAnchor);
                }
                if (stackVisuals.Count > 0) StartCustomDrag(stackVisuals, sourceItems);
            }
            catch { }

            // DROP RULES: a drag that contains a group card must not carry a "DraggedControl"
            // payload (groups can never be nested into other groups); a tile drag must, so the
            // folder cards can accept it.
            if (!batchContainsGroup)
            {
                try { e.Data.Properties.Add("DraggedControl", draggedItems); } catch { }
            }
        }

        // SELECTION SNAPSHOT (see the PointerPressed hook): the batch of items that were
        // selected when the user pressed, before the drag machinery rewrites the selection.
        private List<object> _selectionAtPress;

        private void ItemsGridView_PointerPressedSnapshot(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                MarkGridHoverActivity();
                _selectionAtPress = ItemsGridView.SelectionMode == ListViewSelectionMode.Multiple
                    ? ItemsGridView.SelectedItems.ToList()
                    : null;
            }
            catch
            {
                _selectionAtPress = null;
            }
        }

        // SELECTION KEEPER: the batch of a multi-select drag (tiles AND/OR group cards).
        // Re-selected in ItemsGridView_DragItemsCompleted after an abandoned (no-op) drop
        // so the user's whole selection survives; cleared when the items leave the grid.
        private List<object> _lastMultiDragBatch;

        // DROP-INTO-GROUP landing cue (set in GridViewTileGroup_Drop, consumed in
        // ItemsGridView_DragItemsCompleted): the target group card to pulse on drop.
        private Controls.GridViewItems.GridViewTileGroup _lastGroupDropTarget;

        /// <summary>
        /// DROP-INTO-GROUP landing cue: the group card GULPS the batch.
        ///
        /// Squash and stretch, not a uniform pop: it flattens and widens on impact
        /// (1.15 x 0.845 — the "swallow"), rebounds a little taller and narrower, then settles.
        /// It starts a beat AFTER the drop so the impact lands while the carried cards arrive in
        /// the folder's mouth (PlayCollectAsync takes ~340 ms to arc them in).
        /// </summary>
        private async void PlayGroupLandingPulse(Controls.GridViewItems.GridViewTileGroup group)
        {
            try
            {
                if (group == null) return;
                await System.Threading.Tasks.Task.Delay(240);
                if (!Classes.Motion.AnimationsEnabled) return;

                if (group.RenderTransform is not CompositeTransform xf)
                {
                    xf = new CompositeTransform();
                    group.RenderTransform = xf;
                }
                group.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);

                var kx = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimationUsingKeyFrames
                {
                    Duration = new Microsoft.UI.Xaml.Duration(TimeSpan.FromMilliseconds(540))
                };
                var ky = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimationUsingKeyFrames
                {
                    Duration = new Microsoft.UI.Xaml.Duration(TimeSpan.FromMilliseconds(540))
                };

                // impact (instant), rebound (overshoot), settle
                kx.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 1.15 });
                ky.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 0.845 });
                kx.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.EasingDoubleKeyFrame
                {
                    KeyTime = TimeSpan.FromMilliseconds(240), Value = 0.955,
                    EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut }
                });
                ky.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.EasingDoubleKeyFrame
                {
                    KeyTime = TimeSpan.FromMilliseconds(240), Value = 1.06,
                    EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut }
                });
                kx.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.EasingDoubleKeyFrame
                {
                    KeyTime = TimeSpan.FromMilliseconds(400), Value = 1.02,
                    EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut }
                });
                ky.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.EasingDoubleKeyFrame
                {
                    KeyTime = TimeSpan.FromMilliseconds(400), Value = 0.985,
                    EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut }
                });
                kx.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.EasingDoubleKeyFrame
                {
                    KeyTime = TimeSpan.FromMilliseconds(540), Value = 1.0,
                    EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut }
                });
                ky.KeyFrames.Add(new Microsoft.UI.Xaml.Media.Animation.EasingDoubleKeyFrame
                {
                    KeyTime = TimeSpan.FromMilliseconds(540), Value = 1.0,
                    EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut }
                });

                var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
                Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(kx, group);
                Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(kx, "(UIElement.RenderTransform).(CompositeTransform.ScaleX)");
                sb.Children.Add(kx);
                Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(ky, group);
                Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(ky, "(UIElement.RenderTransform).(CompositeTransform.ScaleY)");
                sb.Children.Add(ky);
                // NOTE: the transform is deliberately left in place (scaled back to 1): it is the
                // same CompositeTransform Motion's spring shifts use, so it must not be nulled.
                sb.Completed += (_, _) => { try { Classes.DiagnosticsLog.Write("gulp done " + group.DisplayText); } catch { } };
                sb.Begin();
                Classes.DiagnosticsLog.Write("gulp start " + group.DisplayText);
            }
            catch (Exception gulpEx)
            {
                try { Classes.DiagnosticsLog.Write("gulp failed: " + gulpEx.Message); } catch { }
            }
        }

        // NOTE: the drag-visual state now lives in MainWindow.DragDrop.cs (the animated deck).
        // The rasterised multi-drag bitmap (_multiDragBitmap) and the simple dim list
        // (_dragDimmedItems) were removed with the drag & drop animation redesign.

        /// <summary>
        /// Applies the drag visual for the ACTIVE drag session — ONE place, called from EVERY
        /// DragOver handler (grid, tiles, groups, drop overlay, dialog).
        /// Returns true when the animated deck owns the visual: the handlers must then NOT write
        /// IsContentVisible/Caption/glyph, or the OS snapshot would be stamped over the deck.
        /// False lets the handler fall back to the standard OS visual.
        /// </summary>
        private bool TryApplyMultiDragVisual(Microsoft.UI.Xaml.DragEventArgs e, string caller = "?")
        {
            return GhostOwnsDragVisual(e);
        }

        // Drag event handlers for GridViewTile: When something is dragged over a GridViewTile, highlight it
        // When a GridViewTile is dropped over a GridViewTile, create a new group
        // Prevent anything from happening when a GridViewTileGroup is dragged over a GridViewTile
        private void GridViewTile_DragEnter(object sender, DragEventArgs e)
        {
            if (e.Data != null && e.Data.Properties["DraggedControl"] is List<GridViewTile> draggedTiles)
            {
                // MULTI-DRAG: a batch reorders instead of creating a group — no highlight.
                if (draggedTiles.Count > 1)
                {
                    return;
                }

                GridViewTile DraggedOverTile = sender as GridViewTile;

                foreach (GridViewTile DraggedTile in draggedTiles)
                {
                    if (DraggedTile == DraggedOverTile)
                    {
                        return;
                    }
                }

                // Show some indication that a group can be formed
                DraggedOverTile.ShowCreateGroupIndicator();
            }

        }

        /// <summary>
        /// DROP-ON-TILE GROUP CREATION (user request: dropping one item ONTO another must
        /// open the create-group dialog): without an explicit DragOver acceptance, the
        /// GridView's native reorder can swallow the drop so the tile's Drop never fires.
        /// Accept the MOVE operation for internal tile-to-tile drags.
        /// MULTI-DRAG EXEMPTION (user report: neighbours did not glide out of the way during
        /// a multi-drag): a batch of 2+ tiles must NOT be swallowed here — the tile's
        /// accepted Move would freeze the live batch reorder and turn every hover into a
        /// "create group" drop target. Multi-drag reorders the batch instead; group creation
        /// from a batch stays available via the right-click "Add to group" menu.
        /// </summary>
        private void GridViewTile_DragOver(object sender, DragEventArgs e)
        {
            try
            {
                // Keep the animated deck following the pointer even while it is over a tile.
                UpdateDragVisual(e);

                TryApplyMultiDragVisual(e, "Tile");

                if (e.Data != null && e.Data.Properties["DraggedControl"] is List<GridViewTile> multiBatch)
                {
                    // Batch drag: let the grid's live batch reorder own the preview.
                    if (multiBatch.Count > 1)
                    {
                        return;
                    }

                    GridViewTile draggedOverTile = sender as GridViewTile;
                    foreach (GridViewTile draggedTile in multiBatch)
                    {
                        if (draggedTile == draggedOverTile)
                        {
                            return; // hovering over itself: let the grid reorder
                        }
                    }

                    // TWO ZONES, TWO GESTURES (this is what used to freeze the reorder
                    // animation): the CARD CENTRE is the "drop here to create a folder" target
                    // and must swallow the event, while the EDGES/GAPS belong to the live slot
                    // preview. The old handler swallowed EVERY position over a tile, so a normal
                    // drag never showed the neighbours gliding out of the way.
                    Windows.Foundation.Point pos = e.GetPosition(draggedOverTile);
                    double w = draggedOverTile.ActualWidth;
                    double h = draggedOverTile.ActualHeight;
                    bool centerZone = w > 1 && h > 1
                        && pos.X > w * 0.24 && pos.X < w * 0.76
                        && pos.Y > h * 0.18 && pos.Y < h * 0.82;

                    if (!centerZone)
                    {
                        // Edge zone: the live slot preview owns the hover. Handled stays false so
                        // the grid still sees the event, but the operation is ACCEPTED so the
                        // shell keeps delivering DragOver to this window.
                        draggedOverTile.HideCreateGroupIndicator();
                        e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
                        return;
                    }

                    draggedOverTile.ShowCreateGroupIndicator();
                    e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
                    e.Handled = true;
                }
            }
            catch { }
        }
        private void GridViewTile_DragLeave(object sender, DragEventArgs e)
        {
            if (e.Data != null && e.Data.Properties["DraggedControl"] is List<GridViewTile> draggedTiles)
            {
                // MULTI-DRAG: no group-creation indicator was shown — nothing to hide.
                if (draggedTiles.Count > 1)
                {
                    return;
                }

                GridViewTile DraggedOverTile = sender as GridViewTile;

                foreach (GridViewTile DraggedTile in draggedTiles)
                {
                    if (DraggedTile == DraggedOverTile)
                    {
                        return;
                    }
                }

                // Show some indication that a group can be formed
                DraggedOverTile.HideCreateGroupIndicator();
            }
        }

        List<UserControl> GridViewItemsToRemove = new List<UserControl>();

        private async void GridViewTile_Drop(object sender, DragEventArgs e)
        {
            if (e.Data != null && e.Data.Properties["DraggedControl"] is List<GridViewTile> droppedTiles)
            {
                // MULTI-DRAG: a batch never creates a group via drop-on-tile (the batch
                // reorders instead); the right-click "Add N items to group" menu covers it.
                if (droppedTiles.Count > 1)
                {
                    if (OwnsBatchReorder(e)) CommitBatchReorder(e);
                    return;
                }

                GridViewTile DroppedOnTile = sender as GridViewTile;

                foreach (GridViewTile DraggedTile in droppedTiles)
                {
                    if (DraggedTile == DroppedOnTile)
                    {
                        return;
                    }
                }

                // ZONE RULE: only a drop on the card's CENTRE creates a folder. A drop on its
                // edge belongs to the live slot preview and must fall through to the grid's
                // Drop handler (which commits the reorder) — otherwise the two gestures fight
                // and the reorder silently turns into a folder every time.
                Windows.Foundation.Point dropPos = e.GetPosition(DroppedOnTile);
                double zW = DroppedOnTile.ActualWidth;
                double zH = DroppedOnTile.ActualHeight;
                bool dropOnCenter = zW > 1 && zH > 1
                    && dropPos.X > zW * 0.24 && dropPos.X < zW * 0.76
                    && dropPos.Y > zH * 0.18 && dropPos.Y < zH * 0.82;
                if (!dropOnCenter)
                {
                    DroppedOnTile.HideCreateGroupIndicator();
                    return;
                }

                DroppedOnTile.HideCreateGroupIndicator();

                // Collect the tiles that will go into the group: the dropped-on tile + all dragged tiles.
                List<GridViewTile> tilesForGroup = new List<GridViewTile> { DroppedOnTile };
                foreach (GridViewTile DraggedTile in droppedTiles)
                {
                    DraggedTile.UnhighlightControl();
                    if (!tilesForGroup.Contains(DraggedTile))
                    {
                        tilesForGroup.Add(DraggedTile);
                    }
                }

                // Ask for a group name first; only create the group if the user confirms (Issue #33/11).
                await CreateGroupFromTilesWithDialog(tilesForGroup, ItemsGridView.Items.IndexOf(DroppedOnTile));
            }
        }

        /// <summary>
        /// Shows a naming dialog (Issue #33/11 &amp; /12) and, on Save, creates a new group at the
        /// given index containing the supplied tiles. On Cancel, nothing is changed. Passing
        /// insertIndex = -1 appends the group at the end.
        /// </summary>
        private async Task CreateGroupFromTilesWithDialog(List<GridViewTile> tiles, int insertIndex)
        {
            if (tiles == null || tiles.Count == 0)
            {
                return;
            }

            TextBox nameBox = new TextBox { PlaceholderText = "Folder name", Text = "New group" };
            ContentDialog dialog = new ContentDialog
            {
                XamlRoot = Container.XamlRoot,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                Title = "Create folder",
                PrimaryButtonText = "Save",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                Content = nameBox
            };

            ContentDialogResult result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary)
            {
                // Cancelled: do not create the group; leave items where they were.
                return;
            }

            // Allow undoing the group creation (undo/redo feature)
            await PushUndoSnapshotAsync();

            string groupName = string.IsNullOrWhiteSpace(nameBox.Text) ? "New group" : nameBox.Text.Trim();

            GridViewTileGroup newGroup = new GridViewTileGroup();
            newGroup.Size = UserSettingsClass.GridScale;
            // VISUAL PARITY (user report: a group card created by drop-on-tile had sharper
            // corners and an off shadow, ignoring the Settings): apply the exact same
            // appearance passes the deserialised cards get — corner radius, hover reveal,
            // box size, shadow layers. LayoutGroupBoxes (below) then sizes the cells.
            newGroup.SetCornerRadius(UserSettingsClass.GroupCornerRadius);
            newGroup.SetRevealHover(UserSettingsClass.RevealEffectEnabled);
            newGroup.SetHoverHaloRadius(UserSettingsClass.GroupCornerRadius);
            newGroup.ApplyGroupBoxSize(
                105 * Math.Sqrt(UserSettingsClass.GridScale),
                95 * Math.Sqrt(UserSettingsClass.GridScale),
                Math.Sqrt(UserSettingsClass.GridScale));
            newGroup.DisplayText = groupName;
            newGroup.DragEnter += GridViewTileGroup_DragEnter;
            newGroup.DragOver += GridViewTileGroup_DragOver;
            newGroup.DragLeave += GridViewTileGroup_DragLeave;
            newGroup.Drop += GridViewTileGroup_Drop;

            foreach (GridViewTile tile in tiles)
            {
                tile.AssociateGroup(newGroup);
                newGroup.Items.Add(tile);
                // Remove the tile from the main grid
                ItemsGridView.Items.Remove(tile);
            }

            // Insert the new group. Clamp the index since removals above may have shifted it.
            int idx = insertIndex;
            if (idx < 0 || idx > ItemsGridView.Items.Count)
            {
                idx = ItemsGridView.Items.Count;
            }
            ItemsGridView.Items.Insert(idx, newGroup);

            // NEW-GROUP CARD SIZE FIX (user: a freshly created group card rendered tiny —
            // only a Settings open/close fixed it): the new GridViewTileGroup never got its
            // ApplyGroupBoxSize pass because LayoutGroupBoxes had already run for the OLD
            // item set. Re-run the layout so the new card gets the correct cell/box size
            // immediately; the panel's SizeChanged safety net re-runs it again after measure.
            try { LayoutGroupBoxes(UserSettingsClass.GroupColumns); } catch { }
            this.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                try { LayoutGroupBoxes(UserSettingsClass.GroupColumns); } catch { }
            });

            // Persist and refresh
            await UserSettingsClass.SaveLauncherXItems(ItemsGridView.Items);
            UpdateItemCounts();
        }

        // GridViewTileGroup drag events
        private void GridViewTileGroup_DragEnter(object sender, DragEventArgs e)
        {
            UpdateDragVisual(e);
            HideDragInsertion();
            if (e.Data != null && e.Data.Properties["DraggedControl"] != null)
            {
                // ACCEPT ON ENTER: without an explicit acceptance this frame still paints the
                // "no drop" cursor over the folder the user is about to drop into.
                e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
                GridViewTileGroup DraggedOverTileGroup = sender as GridViewTileGroup;

                // Show some indication that a item can be added to the group
                DraggedOverTileGroup?.ShowAddItemIndicator();
            }
        }

        /// <summary>
        /// DROP-ON-GROUP (multi-select drag fix): without an explicit DragOver acceptance the
        /// GridView's native reorder can swallow the drop, so the group's Drop handler never
        /// fires — the dragged tile(s) silently reorder instead of joining the group. Mirrors
        /// GridViewTile_DragOver: accept the MOVE operation for internal tile-to-group drags
        /// (single tile OR the whole multi-select batch carried in "DraggedControl").
        /// </summary>
        private void GridViewTileGroup_DragOver(object sender, DragEventArgs e)
        {
            try
            {
                // VISUAL FIRST (independent of the drop payload): the animated deck keeps
                // following the pointer over ANY hover target — tiles, groups, or empty
                // space — and is magnetically pulled towards this card.
                // Handled=true stops the GridView's built-in DragOver (which would stamp
                // the "Move" caption/glyph and revert to a static snapshot).
                // The group's own drop acceptance below still runs (deck hover must not
                // break drop-into-group) — only the VISUAL rewrite is skipped.
                UpdateDragVisual(e);
                HideDragInsertion();
                bool stackOwned = TryApplyMultiDragVisual(e, "Group");
                if (stackOwned) { e.Handled = true; }

                if (e.Data != null && (e.Data.Properties["DraggedControl"] != null
                    || e.Data.Properties["LauncherXInternal"] != null))
                {
                    // Single item or tile-only batch → standard OS visual (only when the
                    // stack above did not already own this event).
                    if (!stackOwned && e.DragUIOverride != null)
                    {
                        e.DragUIOverride.IsContentVisible = true;
                        e.DragUIOverride.IsCaptionVisible = false;
                    }
                    e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
                    e.Handled = true;
                }
            }
            catch { }
        }

        private void GridViewTileGroup_DragLeave(object sender, DragEventArgs e)
        {
            if (e.Data != null && e.Data.Properties["DraggedControl"] != null)
            {
                GridViewTileGroup DraggedOverTileGroup = sender as GridViewTileGroup;

                // Show some indication that a item can be added to the group
                DraggedOverTileGroup.HideAddItemIndicator();
            }
        }

        private void GridViewTileGroup_Drop(object sender, DragEventArgs e)
        {
            if (OwnsBatchReorder(e))
            {
                e.Handled = true;
                if (_batchReorderDropProcessed) return;
                _batchReorderDropProcessed = true;
                e.AcceptedOperation = DataPackageOperation.Move;
                HideDragInsertion();
            }
            // DROP-INTO-GROUP landing cue: remember the target group so
            // ItemsGridView_DragItemsCompleted can pulse the card (the "landed in" feel).
            if (sender is GridViewTileGroup dropTarget)
            {
                try { _lastGroupDropTarget = dropTarget; } catch { _lastGroupDropTarget = null; }
            }

            if (e.Data != null && e.Data.Properties["DraggedControl"] != null)
            {
                GridViewTileGroup existingGridViewTileGroup = sender as GridViewTileGroup;
                existingGridViewTileGroup.HideAddItemIndicator();

                // MULTI-SELECT DRAG (user request): dropping a whole selected batch onto a
                // group must move every tile of the batch at once. Tiles already inside this
                // group are skipped. The PRE-move undo snapshot was already pushed in
                // ItemsGridView_DragItemsStarting; the coalescing window folds every later
                // per-tile push (AddTileToGroup hooks) into that single snapshot.
                List<GridViewTile> batch = e.Data.Properties["DraggedControl"] as List<GridViewTile>;
                List<GridViewTile> tilesToMove = new List<GridViewTile>();
                if (batch != null)
                {
                    foreach (GridViewTile DraggedTile in batch)
                    {
                        if (DraggedTile != null && DraggedTile.GroupParent != existingGridViewTileGroup)
                        {
                            tilesToMove.Add(DraggedTile);
                        }
                    }
                }

                if (tilesToMove.Count > 0)
                {
                    // Fold all snapshot pushes triggered by this batch into one undo step.
                    BeginUndoCoalescing();

                    // Iterate through controls dragged
                    foreach (GridViewTile DraggedTile in tilesToMove)
                    {
                        DraggedTile.UnhighlightControl();
                        DraggedTile.AssociateGroup(existingGridViewTileGroup);
                        existingGridViewTileGroup.Items.Add(DraggedTile);

                        // OPEN-DIALOG MIRROR (user: dropping tiles onto a group whose dialog
                        // is already open must show them inside it immediately): the dialog's
                        // ItemsGridView is NOT bound to Items — add the tile there too, with
                        // the dialog's current multi-select state pushed to it.
                        try { existingGridViewTileGroup.AddTileToGroupMirror(DraggedTile); } catch { }

                        // Mark the old GridViewTile objects for deletion
                        GridViewItemsToRemove.Add(DraggedTile);
                    }
                    // NOTE: no UpdateItemCounts here — while the drop handler runs the tiles
                    // are still top-level items too (they are removed in
                    // ItemsGridView_DragItemsCompleted, which refreshes counts and persists).
                    // LANDING ANIMATION: the deck is collected INTO this card — it flies to the
                    // card's centre, shrinks to its size and dissolves, while the card plays its
                    // absorb pulse in ItemsGridView_DragItemsCompleted.
                    CollectDragVisualInto(existingGridViewTileGroup);
                }
            }
        }

        private void ItemsGridView_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
        {
            // The native gesture is cancelled in DragItemsStarting; the custom session owns the
            // drag and its own teardown. This handler must not tear that state down.
            if (_customDragActive) return;

            bool batchReorder = _batchReorderBatch != null;
            if (batchReorder) _batchReorderUpdating = true;
            try
            {
                CompleteItemsGridViewDrag(sender, args);
            }
            finally
            {
                try
                {
                    if (batchReorder) FinishBatchReorderUpdate();
                }
                finally
                {
                    ResetBatchReorder();
                    _lastMultiDragBatch = null;
                    _lastGroupDropTarget = null;
                }
            }
        }

        private async void CompleteItemsGridViewDrag(ListViewBase sender, DragItemsCompletedEventArgs args)
        {
            // AWAIT-SAFETY: this is an async void handler, so the caller's `finally` (which
            // clears the drag bookkeeping) runs as soon as the first await below yields. Every
            // field read after that point must therefore be captured HERE, before any await —
            // otherwise the "landed in the folder" pulse and the multi-drag selection restore
            // silently never fire (they were reading fields that had already been nulled).
            Controls.GridViewItems.GridViewTileGroup groupDropTarget = _lastGroupDropTarget;
            List<object> multiDragBatch = _lastMultiDragBatch;
            bool batchReorderAtDrop = _batchReorderBatch != null;

            // Remove the old GridView items if applicable
            foreach (UserControl control in GridViewItemsToRemove)
            {
                ItemsGridView.Items.Remove(control);
            }

            // MOVE-INTO-GROUP PERSIST (multi-select drag): when a batch was dropped onto a
            // group, Drop filled GridViewItemsToRemove — the grid state is only final NOW.
            // Persist the membership change and refresh the counts once, here.
            bool movedIntoGroup = GridViewItemsToRemove.Count > 0;
            GridViewItemsToRemove.Clear();

            // LANDING BEATS (all decided BEFORE the first await — ResetBatchReorder runs in the
            // caller's finally as soon as this method yields, which would clear the batch state
            // this decision reads). The reorder preview already placed the neighbours, so the
            // only thing left is the card that was in hand: it settles into its new slot.
            bool wasBatchReorder = batchReorderAtDrop;
            if (!movedIntoGroup && args.Items.Count > 0)
            {
                // Final glide for the last hop (the order may have changed after the last
                // DragOver, e.g. when the drop itself re-ordered).
                PlayNativeReorderFlight(args.Items);
            }
            foreach (object draggedItem in args.Items)
            {
                try
                {
                    if (ItemsGridView.ContainerFromItem(draggedItem) is FrameworkElement settledContainer)
                    {
                        ReorderAnimator.SettleFromDrag(settledContainer);
                    }
                }
                catch { }
            }

            // REORDER SAVE (user: dynamic drag-reordering for groups and items ï¿½ with
            // CanReorderItems now enabled, a plain drag reorders the grid live; persist the
            // new order when the drop was a pure reorder, not a group-creation drop).
            if (!movedIntoGroup && (wasBatchReorder
                ? _batchReorderCommitted : args.Items.Count > 0))
            {
                try
                {
                    // Allow undoing the reorder (undo/redo feature). The snapshot must be
                    // pushed BEFORE the reorder landed... but DragItemsCompleted fires after
                    // the grid already reordered, so we compare against the saved order: the
                    // snapshot captured here reflects the NEW order. To make undo restore the
                    // OLD order we capture the pre-drop order in DragItemsStarting instead.
                    // (UndoReorder snapshot is pushed there; nothing to do here beyond saving.)
                    await UserSettingsClass.SaveLauncherXItems(ItemsGridView.Items);
                }
                catch { }
            }
            else if (movedIntoGroup)
            {
                try
                {
                    await UserSettingsClass.SaveLauncherXItems(ItemsGridView.Items);
                    UpdateItemCounts();
                }
                catch { }
            }

            // Unhighlight all controls, just in case
            foreach (UserControl gridViewItem in ItemsGridView.Items)
            {
                if (gridViewItem is GridViewTile)
                {
                    GridViewTile gridViewTile = gridViewItem as GridViewTile;
                    gridViewTile.UnhighlightControl();
                }
                else if (gridViewItem is GridViewTileGroup)
                {
                    GridViewTileGroup gridViewTileGroup = gridViewItem as GridViewTileGroup;
                    gridViewTileGroup.UnhighlightControl();
                }
            }

            // DRAG END — LANDING BEATS:
            //   * cancelled (DropResult None: ESC / dropped outside) → the deck flies home and
            //     the previewed slots glide back;
            //   * collected into a group → the deck already flew into the card (the group's Drop
            //     calls CollectDragVisualInto) and the card pulses here;
            //   * reordered → the deck flies into the card's NEW slot and cross-fades with it.
            try
            {
                if (movedIntoGroup && groupDropTarget != null)
                {
                    PlayGroupLandingPulse(groupDropTarget);
                }
            }
            catch { }

            try
            {
                if (args.DropResult == Windows.ApplicationModel.DataTransfer.DataPackageOperation.None)
                {
                    CancelReorderPreview();
                    ReturnDragVisual();
                }
                else if (!movedIntoGroup)
                {
                    // Land on the card that was actually dropped (the batch's grabbed card).
                    object anchor = args.Items.Count > 0 ? args.Items[0] : null;
                    LandDragVisualOn(anchor);
                }
            }
            catch { }

            // Restore the dragged item(s) to full opacity, release the slot preview and clear
            // the deck state. The dropped cards fade back in immediately: the deck lands ON TOP
            // of them, so the cross-fade reads as one continuous arrival.
            EndDragVisual();

            // SELECTION KEEPER (user request: abandoning a multi-drag in place must keep
            // ALL the selected controls selected — tiles AND group cards): after a NO-OP
            // drop (pure reorder in place / abort) the items are still top-level — re-assert
            // the remembered batch as the grid's selection so the checkmark overlays stay
            // on every dragged card. After a real move-into-group the tiles are gone from
            // the grid, so nothing to re-select.
            if (multiDragBatch != null && !movedIntoGroup)
            {
                try
                {
                    foreach (object item in multiDragBatch)
                    {
                        if (ItemsGridView.Items.Contains(item) && !ItemsGridView.SelectedItems.Contains(item))
                        {
                            ItemsGridView.SelectedItems.Add(item);
                        }
                    }
                    // Mirror the native selection into the tiles'/groups' checkbox overlays.
                    SyncMultiSelectVisuals();
                }
                catch { }
            }
            _lastMultiDragBatch = null;
            _lastGroupDropTarget = null;
        }

        // This section of event handlers handles the AutoSuggestBox, which allows the user to search for things in LauncherX
        // Global search across ALL tabs (Issue #33 features 2, 3, 4, 6).

        // Full index of every item across every tab, rebuilt when the search box gains focus.
        private List<SearchResultItem> GlobalSearchIndex = new List<SearchResultItem>();
        // The results currently shown in the dropdown.
        private List<SearchResultItem> CurrentSearchResults = new List<SearchResultItem>();
        // Remember the last typed query so refocusing the box re-runs it (Issue #33/6).
        private string LastSearchQuery = "";
        // SEARCH PLACEHOLDER FOCUS TRACK: FocusState is unreliable inside TextChanged, so
        // the box's focus is tracked by its own GotFocus/LostFocus handlers (the placeholder
        // must stay hidden while the caret is in the box — user report).
        private bool _searchBoxHasFocus;

        private async void SearchBox_GotFocus(object sender, RoutedEventArgs e)
        {
            _searchBoxHasFocus = true;
            // PLACEHOLDER HIDE ON FOCUS (user request #5: clicking the box must hide
            // "Search through everything in LauncherX" immediately — not only when typing).
            SearchBox.PlaceholderText = "";

            // CARET SNAPPINESS (user: clicking the search box took a moment to show the caret):
            // yield first so the caret renders instantly, then build the index on a BACKGROUND
            // thread (pure disk/JSON work ï¿½ no UI objects), then hydrate icons from in-memory
            // tiles with fast dictionary lookups.
            await System.Threading.Tasks.Task.Yield();
            if (!_initialLoadComplete)
            {
                return;
            }

            List<SearchResultItem> index = await System.Threading.Tasks.Task.Run(
                () =>
                {
                    // A tab save runs in the background; wait for it so an item that was just
                    // added inside a folder (or anywhere) is already on disk when indexing.
                    try { UserSettingsClass.FlushPendingTabSaves(3000); } catch { }
                    return UserSettingsClass.BuildGlobalSearchIndexFromDisk();
                });

            // Items that are live in the current tab but not on disk yet are merged in as well.
            MergeLiveItemsIntoSearchIndex(index);
            // Hydrate the icons (the disk-built index has Icon = null everywhere): live tiles
            // first, then the shared icon cache for the rest (other tabs). Without this the
            // search dropdown showed the names only (user report).
            HydrateIconsFromLiveTiles(index);
            await HydrateMissingSearchIconsAsync(index);
            GlobalSearchIndex = index;
            _searchIndexStampUtc = System.DateTime.UtcNow;

            // Issue #33/6: if there is a previous query, immediately re-run it so results reappear.
            if (!string.IsNullOrEmpty(SearchBox.Text))
            {
                RunSearch(SearchBox.Text);
            }
        }


        private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            // Only re-filter on genuine user input.
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
            {
                RunSearch(sender.Text);
            }
        }

        /// <summary>
        /// PLACEHOLDER RESTORE (user request #5): when the search box loses focus and is
        /// empty, the standard placeholder text comes back.
        /// </summary>
        private void SearchBox_LostFocus(object sender, RoutedEventArgs e)
        {
            _searchBoxHasFocus = false;
            try
            {
                if (string.IsNullOrEmpty(SearchBox.Text))
                {
                    SearchBox.PlaceholderText = "Search through everything in LauncherX";
                }
            }
            catch { }
        }

        private void SearchBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
        {
            if (args.SelectedItem is SearchResultItem item)
            {
                sender.Text = item.DisplayText;
            }
        }

        private async void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        {
            SearchResultItem chosen = null;

            if (args.ChosenSuggestion is SearchResultItem chosenItem)
            {
                chosen = chosenItem;
            }
            else if (CurrentSearchResults.Count > 0)
            {
                chosen = CurrentSearchResults[0];
            }

            if (chosen == null)
            {
                return;
            }

            await ActivateSearchResult(chosen);
        }

        /// <summary>
        /// Activates a chosen search result. Groups/items on other tabs cause a tab switch first;
        /// a group opens its dialog, an item runs directly (Issue #33/2).
        /// </summary>
        private async Task ActivateSearchResult(SearchResultItem result)
        {
            // If it's a group entry, switch to its tab and open the group dialog.
            bool isGroupEntry = string.IsNullOrEmpty(result.ExecutingPath) && !string.IsNullOrEmpty(result.GroupName);

            if (result.TabIndex != UserSettingsClass.CurrentTabIndex)
            {
                // Folder/group results should navigate to their tab; items on another tab also
                // need their tab loaded so the live control exists before we act on it.
                await SwitchToTab(result.TabIndex);
                RebuildTabStrip();
            }

            if (isGroupEntry)
            {
                // Find the group in the (now current) tab and open it.
                foreach (object obj in ItemsGridView.Items)
                {
                    if (obj is GridViewTileGroup g && g.DisplayText == result.GroupName)
                    {
                        g.OpenGroupDialog();
                        break;
                    }
                }
                return;
            }

            // Otherwise it's a launchable item. Find the matching live tile and run it; if we can't
            // find it (edge cases), fall back to launching the stored path directly.
            GridViewTile match = FindTileByPath(result.ExecutingPath, result.GroupName);
            if (match != null)
            {
                await match.StartAssociatedProcess();
            }
            else
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = result.ExecutingPath,
                        Arguments = result.ExecutingArguments ?? "",
                        UseShellExecute = true
                    });
                }
                catch { }
            }
        }

        /// <summary>
        /// Finds a live GridViewTile in the current tab by its executing path, optionally within a
        /// named group.
        /// </summary>
        private GridViewTile FindTileByPath(string executingPath, string groupName)
        {
            foreach (object obj in ItemsGridView.Items)
            {
                if (obj is GridViewTile tile && tile.ExecutingPath == executingPath && string.IsNullOrEmpty(groupName))
                {
                    return tile;
                }
                if (obj is GridViewTileGroup group && group.DisplayText == groupName)
                {
                    foreach (GridViewTile t in group.Items)
                    {
                        if (t.ExecutingPath == executingPath)
                        {
                            return t;
                        }
                    }
                }
            }
            return null;
        }

        // This section of event handlers handles the user dragging files/folders/websites into LauncherX
        private void DragDropParent_DragEnter(object sender, DragEventArgs e)
        {
            TryShowDragDropInterface(e);
        }

        private void DragDropParent_DragOver(object sender, DragEventArgs e)
        {
            TryShowDragDropInterface(e);
        }

        private void DragDropParent_DragLeave(object sender, DragEventArgs e)
        {
            DragDropInterface.Visibility = Visibility.Collapsed;
        }

        private void DragDropInterface_DragEnter(object sender, DragEventArgs e)
        {
            // Multi-batch stack owns the visual — the overlay must never replace it.
            if (TryApplyMultiDragVisual(e, "OverlayEnter")) return;
            // Modify the caption that shows when something is dragged into LauncherX
            e.AcceptedOperation = DataPackageOperation.Copy;
            if (e.DragUIOverride != null)
            {
                e.DragUIOverride.Caption = "Add to LauncherX";
                e.DragUIOverride.IsContentVisible = true;
            }
        }

        private void DragDropInterface_DragOver(object sender, DragEventArgs e)
        {
            // Multi-batch stack owns the visual — the overlay must never replace it.
            if (TryApplyMultiDragVisual(e, "OverlayOver")) return;
            // Modify the caption that shows when something is dragged into LauncherX
            e.AcceptedOperation = DataPackageOperation.Copy;
            if (e.DragUIOverride != null)
            {
                e.DragUIOverride.Caption = "Add to LauncherX";
                e.DragUIOverride.IsContentVisible = true;
            }
        }

        // ================= DROP CHOICE DIALOGS (user request) =================
        // Destination modes for dropped folders: auto-pick executables / in-app Linked
        // folders / classic Explorer shortcuts.
        private enum FolderAddMode { None, Executables, Linked, Shortcut }

        /// <summary>
        /// DUPLICATE FOLDER GUARD (user request): true when a tile for <paramref name="path"/>
        /// ALREADY exists in LauncherX with the same folder type â€” wantLinked=true matches the
        /// new in-app Linked tiles, wantLinked=false matches classic Explorer-shortcut tiles.
        /// Checks top-level items AND every group's items.
        /// </summary>
        private bool FolderTileExists(string path, bool wantLinked)
        {
            try
            {
                string normalized = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                bool Matches(GridViewTile tile)
                {
                    if (tile == null) return false;
                    string tilePath = (tile.ExecutingPath ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (!string.Equals(tilePath, normalized, StringComparison.OrdinalIgnoreCase)) return false;
                    return wantLinked ? tile.IsAppFolderLink
                        : (Directory.Exists(tilePath) && !tile.IsAppFolderLink && !tile.IsLinkedFolder);
                }

                foreach (object item in ItemsGridView.Items)
                {
                    if (item is GridViewTile tile && Matches(tile)) return true;
                    if (item is GridViewTileGroup group)
                    {
                        foreach (GridViewTile groupTile in group.Items)
                        {
                            if (Matches(groupTile)) return true;
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Warns the user that one or more folders already exist with the same path and type
        /// and asks whether to create them again anyway. Returns false to add only the NEW
        /// folders (duplicates skipped).
        /// </summary>
        private async Task<bool> ConfirmAddDuplicateFoldersAsync(int duplicateCount)
        {
            try
            {
                ContentDialog dialog = new ContentDialog
                {
                    XamlRoot = Container.XamlRoot,
                    Style = Microsoft.UI.Xaml.Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                    Title = "Folder already exists",
                    Content = new TextBlock
                    {
                        Text = duplicateCount == 1
                            ? "A folder of this type with the same path already exists in LauncherX. Do you want to create it anyway?"
                            : duplicateCount + " of the folders already exist in LauncherX with the same path and type. Do you want to create them anyway?",
                        TextWrapping = TextWrapping.Wrap
                    },
                    PrimaryButtonText = "Yes, add again",
                    CloseButtonText = "No",
                    DefaultButton = ContentDialogButton.Close
                };
                return await dialog.ShowAsync() == ContentDialogResult.Primary;
            }
            catch { return false; }
        }

        /// <summary>
        /// Asks how the dropped folder(s) should be added: executables, Linked (in-app
        /// browser) or Shortcut (open in Explorer). Singular/plural button labels per count.
        ///
        /// LIGHT-DISMISS POPUP, NOT A CONTENTDIALOG (user): (a) ContentDialog command buttons
        /// split the dialog width three ways and CLIPPED the last letters of the longest label
        /// ("Add executables Filâ€¦"); here each option is a FULL-WIDTH button that wraps. (b)
        /// Clicking outside the popup cancels the operation (light dismiss).
        /// </summary>
        private Task<FolderAddMode> ShowFolderAddModeDialog(int folderCount)
        {
            TaskCompletionSource<FolderAddMode> tcs =
                new TaskCompletionSource<FolderAddMode>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                bool plural = folderCount > 1;
                void Complete(FolderAddMode mode, Popup popup)
                {
                    // RESULT FIRST: closing the popup raises Closed synchronously, whose
                    // handler would otherwise win the TrySetResult race with None.
                    tcs.TrySetResult(mode);
                    try { popup.IsOpen = false; } catch { }
                }

                Button MakeOption(string label, FolderAddMode mode, Popup popup, bool accent)
                {
                    Button button = new Button
                    {
                        Content = label,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Center,
                        MinHeight = 44,
                        Margin = new Thickness(0, 0, 0, 10),
                        // Allow the label to WRAP instead of trimming â€” every letter stays visible.
                        FontSize = 14
                    };
                    if (accent)
                    {
                        button.Style = Microsoft.UI.Xaml.Application.Current.Resources["AccentButtonStyle"] as Style;
                    }
                    button.Click += (s, e) => Complete(mode, popup);
                    return button;
                }

                TextBlock prompt = new TextBlock
                {
                    Text = plural
                        ? "How do you want to add the " + folderCount + " dropped folders?"
                        : "How do you want to add the dropped folder?",
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 14)
                };
                TextBlock title = new TextBlock
                {
                    Text = plural ? "Add folders" : "Add folder",
                    FontSize = 18,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Margin = new Thickness(0, 0, 0, 10)
                };

                // The popup is created first so the option buttons can close it on click.
                Popup choicePopup = new Popup { IsLightDismissEnabled = true };
                StackPanel cardContent = new StackPanel { Orientation = Orientation.Vertical };
                cardContent.Children.Add(title);
                cardContent.Children.Add(prompt);
                cardContent.Children.Add(MakeOption(plural ? "Add executables Files" : "Add executables File", FolderAddMode.Executables, choicePopup, true));
                cardContent.Children.Add(MakeOption(plural ? "Add Linked Folders" : "Add Linked Folder", FolderAddMode.Linked, choicePopup, false));
                cardContent.Children.Add(MakeOption(plural ? "Add Shortcut Folders" : "Add Shortcut Folder", FolderAddMode.Shortcut, choicePopup, false));

                Border card = new Border
                {
                    Width = 380,
                    Padding = new Thickness(20),
                    CornerRadius = new CornerRadius(12),
                    Background = Microsoft.UI.Xaml.Application.Current.Resources["SolidBackgroundFillColorBaseBrush"] as Brush,
                    BorderBrush = Microsoft.UI.Xaml.Application.Current.Resources["ControlStrokeColorSecondaryBrush"] as Brush,
                    BorderThickness = new Thickness(1),
                    Child = cardContent
                };

                choicePopup.Child = card;
                choicePopup.XamlRoot = Container.XamlRoot;
                // LIGHT DISMISS: clicking outside the card closes the popup â†’ cancel.
                choicePopup.Closed += (s, e) =>
                {
                    tcs.TrySetResult(FolderAddMode.None);
                };
                card.Loaded += (s, e) =>
                {
                    try
                    {
                        double windowW = App.MainWindow?.Bounds.Width ?? 800;
                        double windowH = App.MainWindow?.Bounds.Height ?? 600;
                        choicePopup.HorizontalOffset = Math.Max(0, (windowW - card.ActualWidth) / 2.0);
                        choicePopup.VerticalOffset = Math.Max(0, (windowH - card.ActualHeight) / 2.0);
                    }
                    catch { }
                };
                choicePopup.IsOpen = true;
            }
            catch
            {
                tcs.TrySetResult(FolderAddMode.None);
            }
            return tcs.Task;
        }

        /// <summary>
        /// MULTI-FILE DROP PROMPT (user request): add all dropped files without a group or
        /// collect them into a new group (which is created by the follow-up naming dialog).
        /// BUTTON TEXT TRUNCATION FIX (user: "Add items without a Add items into a ne" —
        /// the long button labels were clipped): ContentDialog buttons are capped by the
        /// dialog's min width, so (a) shorten the labels to "Without a group"/"Into a new
        /// group" — the question text already says "Add", and (b) raise the dialog's
        /// MaxWidth via its Resources so both buttons fit on one line each.
        /// </summary>
        private async Task<ContentDialogResult> ShowMultiFileChoiceDialog(int fileCount)
        {
            try
            {
                ContentDialog dialog = new ContentDialog
                {
                    XamlRoot = Container.XamlRoot,
                    Style = Microsoft.UI.Xaml.Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                    Title = "Add " + fileCount + " items",
                    Content = new TextBlock
                    {
                        Text = "Add all " + fileCount + " dropped items without a group, or collect them into a new group?",
                        TextWrapping = TextWrapping.Wrap
                    },
                    PrimaryButtonText = "Without a group",
                    SecondaryButtonText = "Into a new group",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary
                };
                // Let the buttons use the full 800px dialog width instead of the default
                // cramped command row (the other dialogs here already override this key).
                try
                {
                    dialog.Resources["ContentDialogMaxWidth"] = 800;
                }
                catch { }
                return await dialog.ShowAsync();
            }
            catch { return ContentDialogResult.None; }
        }

        /// <summary>
        /// Group naming dialog used by the drop flows. Returns the chosen name (never empty)
        /// or null when the user cancels.
        /// </summary>
        private async Task<string> ShowNewGroupNameDialogAsync()
        {
            try
            {
                TextBox nameBox = new TextBox
                {
                    Header = "Group name (leave blank for default)",
                    PlaceholderText = GenerateDefaultGroupName()
                };
                ContentDialog dialog = new ContentDialog
                {
                    XamlRoot = Container.XamlRoot,
                    Style = Microsoft.UI.Xaml.Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                    Title = "Add group",
                    Content = nameBox,
                    PrimaryButtonText = "OK",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary
                };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                {
                    return null;
                }
                return string.IsNullOrWhiteSpace(nameBox.Text) ? GenerateDefaultGroupName() : nameBox.Text.Trim();
            }
            catch { return null; }
        }

        private async void DragDropInterface_Drop(object sender, DragEventArgs e)
        {
            DragDropInterface.Visibility = Visibility.Collapsed;

            // Allow undoing the addition (undo/redo feature). Remembered so a cancelled drop
            // (user dismisses the choice dialogs, nothing is added) can drop this snapshot
            // again instead of leaving a no-op undo step on the stack.
            int undoDepthBeforeDrop = _undoStack.Count;
            int dropItemCountBefore = ItemsGridView.Items.Count;
            await PushUndoSnapshotAsync();

            // Show LoadingDialog while loading items and settings
            LoadingDialog.Visibility = Visibility.Visible;
            await Task.Delay(10);

            // When a URL is dragged in, it technically qualifies as both a internet shortcut (.url) file, and a WebLink
            // Thus, we check if the DataView contains a WebLink first, so that URLs dragged in are added as websites instead of files
            // Source: https://stackoverflow.com/questions/66973410/drag-and-drop-items-in-windows-application-and-get-the-standarddataformats-of-th
            if (e.DataView.Contains(StandardDataFormats.WebLink))
            {
                // Dragged item is a website
                Uri websiteUri = await e.DataView.GetWebLinkAsync();

                // Add the website
                BitmapImage websiteIcon = IconHelpers.GetWebsiteIcon(websiteUri.ToString());

                // Create new GridViewTile to display the website
                AddGridViewTile(websiteUri.ToString(), "", websiteUri.ToString(), websiteIcon);
            }
            else if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                // Dragged item(s) are folders/files
                var items = await e.DataView.GetStorageItemsAsync();
                List<StorageFile> droppedFiles = items.OfType<StorageFile>().ToList();
                List<string> droppedFolders = items.OfType<StorageFolder>().Select(f => f.Path).ToList();

                // ================= FILES FLOW =================
                // MULTI-FILE GROUP PROMPT (user request): dropping SEVERAL files asks whether
                // they go in WITHOUT a group or INTO A NEW GROUP â€” in the group case the group
                // naming dialog is shown first and the files land INSIDE the created group. A
                // single file is still added directly (no prompt).
                GridViewTileGroup fileTargetGroup = null;
                bool addFiles = droppedFiles.Count == 1;
                if (droppedFiles.Count > 1)
                {
                    LoadingDialog.Visibility = Visibility.Collapsed; StopLoadingShimmer();
                    ContentDialogResult fileChoice = await ShowMultiFileChoiceDialog(droppedFiles.Count);
                    if (fileChoice == ContentDialogResult.Primary)
                    {
                        addFiles = true;
                    }
                    else if (fileChoice == ContentDialogResult.Secondary)
                    {
                        string groupName = await ShowNewGroupNameDialogAsync();
                        if (groupName != null)
                        {
                            fileTargetGroup = AddGridViewTileGroup(groupName);
                            addFiles = true;
                        }
                    }
                    // Cancel (None): no files are added.

                    if (addFiles)
                    {
                        LoadingDialog.Visibility = Visibility.Visible;
                        await Task.Delay(10);
                    }
                }

                if (addFiles)
                {
                    foreach (var storageItem in droppedFiles)
                    {
                        string filePath = storageItem.Path;
                        BitmapImage fileIcon = await IconHelpers.GetFileIcon(filePath);
                        GridViewTile tile = AddGridViewTile(filePath, "", UserSettingsClass.GetDisplayName(storageItem.Name), fileIcon);
                        if (fileTargetGroup != null)
                        {
                            // Move the tile into the newly created group (helper also wires
                            // Size / AssociateGroup / halo radius — the bare Remove+Add left
                            // GroupParent null until a reload).
                            MoveTileIntoGroup(tile, fileTargetGroup);
                        }
                    }
                }

                // ================= FOLDERS FLOW =================
                if (droppedFolders.Count > 0)
                {
                    // 3-CHOICE FOLDER DIALOG (user request): Add executables / Add Linked
                    // folders / Add Shortcut folders â€” singular labels for a single folder.
                    LoadingDialog.Visibility = Visibility.Collapsed; StopLoadingShimmer();
                    FolderAddMode folderMode = await ShowFolderAddModeDialog(droppedFolders.Count);

                    if (folderMode == FolderAddMode.Executables)
                    {
                        // Per Issue #33/15: auto-pick an executable inside each folder; the user
                        // confirms/adjusts, then we add shortcuts to those executables.
                        FolderExeSelectionDialog exeDialog = new FolderExeSelectionDialog(droppedFolders)
                        {
                            XamlRoot = Container.XamlRoot
                        };

                        ContentDialogResult exeResult = await exeDialog.ShowAsync();
                        if (exeResult == ContentDialogResult.Primary)
                        {
                            LoadingDialog.Visibility = Visibility.Visible;
                            await Task.Delay(10);

                            // User request #7: optionally collect the dropped executables into a new group.
                            GridViewTileGroup targetGroup = null;
                            if (exeDialog.CreateGroup)
                            {
                                string groupName = string.IsNullOrWhiteSpace(exeDialog.GroupName)
                                    ? GenerateDefaultGroupName()
                                    : exeDialog.GroupName;
                                targetGroup = AddGridViewTileGroup(groupName);
                            }

                            foreach (FolderExeEntry entry in exeDialog.ConfirmedEntries)
                            {
                                BitmapImage icon = await IconHelpers.GetFileIcon(entry.ExePath);
                                GridViewTile tile = AddGridViewTile(entry.ExePath, "", UserSettingsClass.GetDisplayName(Path.GetFileName(entry.ExePath)), icon);
                                if (targetGroup != null)
                                {
                                    // Move the tile into the new group (wire Size/GroupParent too)
                                    MoveTileIntoGroup(tile, targetGroup);
                                }
                            }
                        }
                    }
                    else if (folderMode == FolderAddMode.Linked || folderMode == FolderAddMode.Shortcut)
                    {
                        // LINKED (user request, NEW semantics): ONE tile per folder; clicking it
                        // opens the folder's contents INSIDE LauncherX (in-app browser).
                        // SHORTCUT: ONE tile per folder; clicking it opens the folder in Explorer
                        // (classic shortcut behaviour — the plain StartAssociatedProcess path).
                        bool wantLinked = folderMode == FolderAddMode.Linked;
                        List<string> duplicates = droppedFolders
                            .Where(f => FolderTileExists(f, wantLinked))
                            .ToList();
                        List<string> foldersToAdd = droppedFolders;
                        if (duplicates.Count > 0)
                        {
                            // DUPLICATE FOLDER GUARD (user request): warn before re-adding.
                            bool addAnyway = await ConfirmAddDuplicateFoldersAsync(duplicates.Count);
                            if (!addAnyway)
                            {
                                foldersToAdd = droppedFolders
                                    .Where(f => !duplicates.Contains(f))
                                    .ToList();
                            }
                        }

                        if (foldersToAdd.Count > 0)
                        {
                            // MULTI-FOLDER GROUP PROMPT (user request: when SEVERAL folders are
                            // added as Linked/Shortcut, offer to collect ALL of them into ONE
                            // new group — mirrors the multi-file flow).
                            GridViewTileGroup folderTargetGroup = null;
                            if (foldersToAdd.Count > 1)
                            {
                                ContentDialogResult folderChoice = await ShowMultiFileChoiceDialog(foldersToAdd.Count);
                                if (folderChoice == ContentDialogResult.Secondary)
                                {
                                    string groupName = await ShowNewGroupNameDialogAsync();
                                    if (groupName != null)
                                    {
                                        folderTargetGroup = AddGridViewTileGroup(groupName);
                                    }
                                }
                                else if (folderChoice == ContentDialogResult.None)
                                {
                                    // Cancelled the choice: add nothing.
                                    return;
                                }
                                // Primary: add without a group.
                            }

                            LoadingDialog.Visibility = Visibility.Visible;
                            await Task.Delay(10);

                            foreach (string folderPath in foldersToAdd)
                            {
                                BitmapImage folderIcon = await IconHelpers.GetFolderIcon(folderPath);
                                GridViewTile tile = AddGridViewTile(folderPath, "", new DirectoryInfo(folderPath).Name, folderIcon);
                                if (wantLinked)
                                {
                                    tile.IsAppFolderLink = true;
                                }
                                if (folderTargetGroup != null)
                                {
                                    // Collect the folder tile into the new group.
                                    MoveTileIntoGroup(tile, folderTargetGroup);
                                }
                            }
                            // Linked folders added at runtime must be watched right away.
                            SyncLinkedFolderWatchers();
                        }
                    }
                    // None: the dialog was dismissed â€” nothing is added.
                }
            }

            // A drop that ended in a cancelled dialog added nothing: remove the snapshot that
            // was pushed before the dialogs so Ctrl+Z does not need a pointless first press.
            try
            {
                if (_undoStack.Count == undoDepthBeforeDrop + 1 && ItemsGridView.Items.Count == dropItemCountBefore)
                {
                    _undoStack.Pop();
                    UpdateUndoRedoMenuState();
                }
            }
            catch { }

            // Persist whatever the drop produced so it survives restarts (the legacy handler
            // relied on the close-time save; with dialogs involved an explicit save is safer).
            _ = UserSettingsClass.SaveLauncherXItems(ItemsGridView.Items);

            // Hide LoadingDialog
            await Task.Delay(20);
            LoadingDialog.Visibility = Visibility.Collapsed; StopLoadingShimmer();
        }

        // The header X: in fullscreen it LEAVES fullscreen (user: "that X button should get us
        // out of fullscreen mode") instead of quitting the app; in the framed window there is no
        // X in the header (the system caption covers it) and a close request just closes.
        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            if (UserSettingsClass.UseFullscreen)
            {
                ExitFullscreen("header X");
                return;
            }
            this.Close();
        }

        // When window resized, re-layout the group boxes so they fill the new width evenly
        // Grid resized: keep group boxes filling the width evenly (session fix â€” DPI-safe).
        public void ItemsGridView_SizeChanged(object sender, Microsoft.UI.Xaml.SizeChangedEventArgs e)
        {
            try { ClipHaloToGrid(); } catch { }
            try { LayoutGroupBoxes(UserSettingsClass.GroupColumns); } catch { }
        }

        // Hover halo for the main grid: tile-level PointerEntered does not fire on GridViewTile
        // when it is hosted inside a GridViewItem container (WinUI 3 routing). We poll pointer
        // position from the grid level and re-light whichever tile owns the cursor. The pointer
        // moved handler runs on every mouse move; on stationary pointer, the chrome watchdog
        // (see StartChromeWatchdog in this file) is responsible for keeping the halo lit.
        // Hover halo for the main grid: instead of using PointerMoved (which fires dozens of
        // times per second and used to fight with the chrome watchdog for visibility/opacity
        // state, producing flicker), the chrome watchdog (StartMainChromeWatchdog) is the
        // SOLE source of truth for hover halo state. It runs at 500ms, checks pointer position
        // via CoreWindow, and re-lights whichever tile owns the cursor. This is the same
        // approach the dialog uses (see GridViewTileGroup.RefreshCurrentHoveredHalo).
        public void ItemsGridView_PointerMoved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                MarkGridHoverActivity();
                // DRAG TRACKING VIA XAML POINTER EVENTS.
                //
                // The low-level mouse hook needs a screen→content conversion (ScreenToClient +
                // DPI), and that conversion is the only place where a per-monitor DPI difference
                // can pull the drag visual towards the window origin — the "the card goes to the
                // top-left and slides there" report. A pointer event already carries the position
                // in exactly the coordinate space XAML lays out in, so it is used FIRST whenever
                // it arrives; the hook stays as the fallback for the cases where the pointer is
                // captured away from the grid.
                if (IsDragSessionActive)
                {
                    if (this.Content is UIElement contentRoot)
                    {
                        Windows.Foundation.Point inContent = e.GetCurrentPoint(contentRoot).Position;
                        if (!double.IsNaN(inContent.X) && !double.IsNaN(inContent.Y))
                        {
                            DragSessionPointer(inContent);
                            return;
                        }
                    }
                }

                // DRAG ANCHOR: remember the pointer in WINDOW coordinates. DragItemsStarting
                // carries no pointer position, so this sample is what anchors the animated drag
                // deck exactly under the cursor (see MainWindow.DragDrop.cs). Cheap — always runs.
                try
                {
                    Windows.Foundation.Point pointerWindow = ItemsGridView.TransformToVisual(null)
                        .TransformPoint(e.GetCurrentPoint(ItemsGridView).Position);
                    RememberPointerWindow(pointerWindow);
                }
                catch { }

                // HALO FOLLOW (user: the tile halo lagged behind the mouse — it stepped instead of
                // gliding — while the folder cards' halo, which runs on their own PointerMoved with
                // no throttle, tracks the cursor perfectly). The 45 ms throttle below exists for the
                // hit-tests and the recursive chrome strip, NOT for the sheen itself. While the
                // pointer stays on the same card, re-centre the halo on EVERY sample: one transform
                // plus one brush update, exactly what ApplyGroupHoverHalo does per event.
                if (_currentHaloCard != null)
                {
                    Windows.Foundation.Point fastLocal = e.GetCurrentPoint(_currentHaloCard).Position;
                    if (fastLocal.X >= 0 && fastLocal.Y >= 0 &&
                        fastLocal.X <= _currentHaloCard.ActualWidth && fastLocal.Y <= _currentHaloCard.ActualHeight)
                    {
                        MainWindowHoverHalo_Update(_currentHaloCard, e);
                        return;
                    }
                }

                // THROTTLE (performance pass): this handler fires at mouse-move rate (hundreds of
                // times a second on a high-polling-rate mouse) and used to run TWO full visual-tree
                // hit-tests plus a recursive chrome strip plus a recursive border search per event.
                // The halo and the chrome strip only need to converge a few times per frame.
                if (_hoverTick.IsRunning && _hoverTick.ElapsedMilliseconds < 45) return;
                _hoverTick.Restart();

                Windows.Foundation.Point pt = e.GetCurrentPoint(ItemsGridView).Position;
                if (double.IsNaN(pt.X) || double.IsNaN(pt.Y)) return;

                // ONE hit-test pass feeds both jobs (container chrome + hover halo).
                Microsoft.UI.Xaml.Controls.GridViewItem hoveredContainer = null;
                Controls.GridViewItems.GridViewTile hoveredTile = null;
                foreach (object hit in Microsoft.UI.Xaml.Media.VisualTreeHelper.FindElementsInHostCoordinates(pt, ItemsGridView))
                {
                    if (hit is Microsoft.UI.Xaml.Controls.GridViewItem gvi && hoveredContainer == null)
                    {
                        hoveredContainer = gvi;
                    }
                    if (hit is Controls.GridViewItems.GridViewTile tile)
                    {
                        hoveredTile = tile;
                        break;
                    }
                }

                // Strip the chrome off the container the pointer is over, and remember its
                // ControlBorder so the watchdog can blank just this card.
                if (hoveredContainer?.ContentTemplateRoot is Controls.GridViewItems.GridViewTile)
                {
                    _hoveredContainerBorder = FindNamedBorder(hoveredContainer, "ControlBorder");
                    if (_hoveredContainerBorder != null)
                        KillMainChromeRecursive(hoveredContainer, _hoveredContainerBorder);
                }

                if (hoveredTile == null)
                {
                    if (_currentHaloCard != null)
                    {
                        _currentHaloCard = null;
                        if (MainWindowHoverHalo != null)
                            MainWindowHoverHalo.Visibility = Visibility.Collapsed;
                    }
                    return;
                }

                // EDGE GUARD: a leftover hit from a previous neighbour would put the halo on the
                // wrong card; treat "pointer outside the tile" as "nothing hovered".
                Windows.Foundation.Point localP = e.GetCurrentPoint(hoveredTile).Position;
                if (localP.X < 0 || localP.Y < 0 ||
                    localP.X > hoveredTile.ActualWidth || localP.Y > hoveredTile.ActualHeight)
                {
                    if (_currentHaloCard != null)
                    {
                        _currentHaloCard = null;
                        if (MainWindowHoverHalo != null)
                            MainWindowHoverHalo.Visibility = Visibility.Collapsed;
                    }
                    return;
                }

                if (!ReferenceEquals(_currentHaloCard, hoveredTile))
                {
                    DehighlightHoverHalo();
                    _currentHaloCard = hoveredTile;
                }
                MainWindowHoverHalo_Update(hoveredTile, e);
            }
            catch { }
        }

        // Throttle clock for the pointer-move halo/chrome pass (45 ms ≈ one rendered frame at
        // 22 fps; smooth to the eye, a fraction of the previous per-event cost).
        private readonly System.Diagnostics.Stopwatch _hoverTick = new System.Diagnostics.Stopwatch();

        // Positions and sizes the single global hover halo to overlay the given tile.
        // Brush is a RadialGradientBrush so the glass sheen is centred on the cursor.
        private Microsoft.UI.Xaml.Media.RadialGradientBrush _mainWindowHaloBrush;

        private void MainWindowHoverHalo_Update(Controls.GridViewItems.GridViewTile tile, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                if (MainWindowHoverHalo == null || tile == null || HoverHaloCanvas == null) return;
                if (e != null)
                {
                    var localPt = e.GetCurrentPoint(tile).Position;
                    if (localPt.X < 0 || localPt.Y < 0 || localPt.X > tile.ActualWidth || localPt.Y > tile.ActualHeight)
                    { MainWindowHoverHalo.Visibility = Visibility.Collapsed; return; }
                }
                var transform = tile.TransformToVisual(HoverHaloCanvas);
                var p = transform.TransformPoint(new Windows.Foundation.Point(0, 0));
                MainWindowHoverHalo.Width = tile.ActualWidth;
                MainWindowHoverHalo.Height = tile.ActualHeight;
                Microsoft.UI.Xaml.Controls.Canvas.SetLeft(MainWindowHoverHalo, p.X);
                Microsoft.UI.Xaml.Controls.Canvas.SetTop(MainWindowHoverHalo, p.Y);

                try
                {
                    double maxR = Math.Min(tile.ActualWidth, tile.ActualHeight) / 2.0;
                    // UNIFORM RADIUS (user: standalone tiles and group cards must share ONE
                    // rounding, driven by the "Group box corner radius" setting): the old
                    // hard-coded 12 ignored the setting, so tiles kept a fixed rounding no
                    // matter what the user chose while group cards followed it.
                    double r = Math.Max(0, UserSettingsClass.GroupCornerRadius);
                    r = Math.Min(r, maxR);
                    MainWindowHoverHalo.CornerRadius = new Microsoft.UI.Xaml.CornerRadius(r);
                }
                catch { }
                if (_mainWindowHaloBrush == null)
                {
                    _mainWindowHaloBrush = new Microsoft.UI.Xaml.Media.RadialGradientBrush
                    {
                        MappingMode = Microsoft.UI.Xaml.Media.BrushMappingMode.RelativeToBoundingBox,
                        SpreadMethod = Microsoft.UI.Xaml.Media.GradientSpreadMethod.Pad,
                        GradientOrigin = new Windows.Foundation.Point(0.5, 0.45),
                        RadiusX = 0.85,
                        RadiusY = 0.85
                    };
                    _mainWindowHaloBrush.GradientStops.Add(new Microsoft.UI.Xaml.Media.GradientStop
                    {
                        Color = Windows.UI.Color.FromArgb(0x3E, 0xFF, 0xFF, 0xFF), Offset = 0.0
                    });
                    _mainWindowHaloBrush.GradientStops.Add(new Microsoft.UI.Xaml.Media.GradientStop
                    {
                        Color = Windows.UI.Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF), Offset = 0.55
                    });
                    _mainWindowHaloBrush.GradientStops.Add(new Microsoft.UI.Xaml.Media.GradientStop
                    {
                        Color = Windows.UI.Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), Offset = 1.0
                    });
                    MainWindowHoverHalo.Background = _mainWindowHaloBrush;
                }
                if (e != null)
                {
                    var local = e.GetCurrentPoint(tile).Position;
                    // HALO SIZE SYNC (user: standalone tiles' hover effect must match the group
                    // cards'): the old 60px edge dead-zone hid the halo near tile borders. The
                    // group cards' halo (GroupHoverHalo) has NO dead-zone, so remove the hard
                    // hide and just clamp the gradient centre ï¿½ the sheen now behaves
                    // identically on standalone tiles and group cards.
                    const double edgeMargin = 0.0;
                    bool tooCloseToEdge = local.X < edgeMargin || local.Y < edgeMargin ||
                                           local.X > tile.ActualWidth - edgeMargin ||
                                           local.Y > tile.ActualHeight - edgeMargin;
                    if (tooCloseToEdge)
                    {
                        if (MainWindowHoverHalo.Visibility != Visibility.Collapsed)
                            MainWindowHoverHalo.Visibility = Visibility.Collapsed;
                        return;
                    }
                    // Clamp to keep the bright stop inside the tile.
                    double rx = Math.Clamp(local.X / Math.Max(1, tile.ActualWidth), 0.2, 0.8);
                    double ry = Math.Clamp(local.Y / Math.Max(1, tile.ActualHeight), 0.2, 0.8);
                    var newCenter = new Windows.Foundation.Point(rx, ry);
                    _mainWindowHaloBrush.Center = newCenter;
                    // GradientOrigin must follow Center, otherwise the bright stop stays
                    // at (0.5, 0.45) and the visible glow looks pinned to a fixed point
                    // inside the tile even as the pointer moves around.
                    _mainWindowHaloBrush.GradientOrigin = newCenter;
                }
                if (MainWindowHoverHalo.Visibility != Visibility.Visible)
                    MainWindowHoverHalo.Visibility = Visibility.Visible;
            }
            catch { }
        }

        public void ItemsGridView_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            // Body moved up to the new version above (line 1880) ï¿½ the global hover halo
            // is hidden here. The old version calling DehighlightHoverHalo was removed
            // because per-tile hover halos no longer exist (they were moved to a single
            // MainWindow overlay).
            try
            {
                _currentHaloCard = null;
                _hoveredContainerBorder = null;
                if (MainWindowHoverHalo != null)
                    MainWindowHoverHalo.Visibility = Visibility.Collapsed;
            }
            catch { }
        }

        // Chrome watchdog for the MAIN grid: keeps the no-chrome container (BorderBrush=0,
        // PointerOverBackground=Transparent, focus rectangle, ...) actually transparent. WinUI 3
        // re-asserts theme brushes at unpredictable times; the only reliable win is a fast
        // sweep. This is the same trick the dialog uses (see GridViewTileGroup). The sweep is
        // scoped to GridViewItem containers only, and any Border named HoverHalo or GroupHoverHalo
        // is skipped so the glassy halos survive.
        private Microsoft.UI.Xaml.DispatcherTimer _mainChromeWatchdog;

        /// <summary>
        /// Timestamp of the last pointer activity over the grid. The chrome watchdog exists to
        /// repair WinUI's default chrome after a hover, so it has work only for a moment after the
        /// pointer moved; with the pointer parked it walked every container's visual tree 8 times a
        /// second for nothing — the largest idle CPU cost of the app.
        /// </summary>
        private long _lastGridHoverMs;

        internal void MarkGridHoverActivity() => System.Threading.Interlocked.Exchange(ref _lastGridHoverMs, Environment.TickCount64);

        /// <summary>
        /// A launcher spends the day minimised or hidden. Once the window has been out of sight for
        /// a few seconds its touched pages go back to the OS: the working set falls from ~190MB to a
        /// few tens of MB while nothing is on screen. Activated pages fault back in on demand.
        /// </summary>
        [System.Runtime.InteropServices.DllImport("psapi.dll")]
        private static extern bool EmptyWorkingSet(IntPtr hProcess);

        private Microsoft.UI.Xaml.DispatcherTimer _trimTimer;

        private void StartIdleWorkingSetTrim()
        {
            try
            {
                if (_trimTimer != null) return;
                _trimTimer = new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
                _trimTimer.Tick += (s, e) =>
                {
                    try
                    {
                        _trimTimer.Stop();
                        if (IsDragSessionActive) return;
                        bool hidden = false;
                        try { hidden = !AppWindow.IsVisible; } catch { }
                        try
                        {
                            if (!hidden && AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter pr
                                && pr.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
                            {
                                hidden = true;
                            }
                        }
                        catch { }
                        if (!hidden) return;
                        using (System.Diagnostics.Process me = System.Diagnostics.Process.GetCurrentProcess())
                        {
                            EmptyWorkingSet(me.Handle);
                        }
                    }
                    catch { }
                };
                AppWindow.Changed += (s, args) =>
                {
                    try
                    {
                        if (!args.DidVisibilityChange && !args.DidPresenterChange) return;
                        _trimTimer.Stop();
                        _trimTimer.Start();       // 4 s of quiet, then trim once
                    }
                    catch { }
                };
            }
            catch { }
        }

        private void StartMainChromeWatchdog()
        {
            try
            {
                if (_mainChromeWatchdog != null) return;
                _mainChromeWatchdog = new Microsoft.UI.Xaml.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                _mainChromeWatchdog.Tick += (s, e) =>
                {
                    try
                    {
                        if (ItemsGridView == null) return;

                        // COST GATE (performance pass): this sweep walks the visual tree of every
                        // realized container ~8 times a second. There is nothing to keep clean
                        // while the window is minimised, hidden to the tray, or the grid is
                        // off-screen — so it simply does not run then.
                        if (!ItemsGridView.IsLoaded || ItemsGridView.Visibility != Visibility.Visible) return;
                        try
                        {
                            if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter p
                                && p.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
                            {
                                return;
                            }
                        }
                        catch { }
                        try { if (!AppWindow.IsVisible) return; } catch { }

                        // IDLE GATE: nothing to repair while the pointer has not touched the grid
                        // for a moment (drag sessions mark activity themselves). Before this the
                        // sweep walked every container's visual tree 8 times a second forever.
                        if (Environment.TickCount64 - System.Threading.Interlocked.Read(ref _lastGridHoverMs) > 1500) return;

                        for (int i = 0; i < ItemsGridView.Items.Count; i++)
                        {
                            if (ItemsGridView.ContainerFromIndex(i) is not Microsoft.UI.Xaml.Controls.GridViewItem gvi) continue;
                            // Only kill chrome on items OUTSIDE groups (GridViewTile, not
                            // GridViewTileGroup). The group cards have dividers between them
                            // that the user wants to keep visible; only the hovered card's
                            // ControlBorder is blanked in ItemsGridView_PointerMoved.
                            if (gvi.ContentTemplateRoot is Controls.GridViewItems.GridViewTile)
                            {
                                // Pass null hoveredBorder so the recursive killer strips the
                                // BORDER too (not just the hovered card's ControlBorder).
                                KillMainChromeRecursive(gvi, null);
                            }
                        }
                    }
                    catch { }
                };
                _mainChromeWatchdog.Start();
            }
            catch { }
        }

        private static Microsoft.UI.Xaml.Controls.Border FindNamedBorder(DependencyObject root, string name)
        {
            if (root == null) return null;
            int n = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var c = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
                if (c is Microsoft.UI.Xaml.Controls.Border b && b.Name == name) return b;
                var inner = FindNamedBorder(c, name);
                if (inner != null) return inner;
            }
            return null;
        }

        private static Microsoft.UI.Xaml.Shapes.Rectangle FindNamedRectangle(DependencyObject root, string name)
        {
            if (root == null) return null;
            int n = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var c = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
                if (c is Microsoft.UI.Xaml.Shapes.Rectangle r && r.Name == name) return r;
                var inner = FindNamedRectangle(c, name);
                if (inner != null) return inner;
            }
            return null;
        }

        private static bool KillMainChromeRecursive(DependencyObject root, Microsoft.UI.Xaml.Controls.Border hoveredBorder = null)
        {
            if (root == null) return false;
            // Also strip the GridViewItem container's own PointerOver background ï¿½ that's
            // what produces the faint square outline at the bottom of an out-of-group tile
            // when the mouse reaches the bottom corners. Skip the glassy halos.
            if (root is Microsoft.UI.Xaml.Controls.GridViewItem gviRoot)
            {
                try
                {
                    var curBg = gviRoot.Background as Microsoft.UI.Xaml.Media.SolidColorBrush;
                    if (curBg != null && curBg.Color.A > 0)
                    {
                        gviRoot.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                        return true;
                    }
                }
                catch { }
            }
            if (root is FrameworkElement fe &&
                (fe.Name == "HoverHalo" || fe.Name == "GroupHoverHalo" || fe.Name == "SelectionCheckBox")) return false;
            int count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
            bool changed = false;
            for (int i = 0; i < count; i++)
            {
                var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
                // Skip the glassy halos AND the multi-select checkbox overlay â€” blanking the
                // checkbox made it invisible on standalone tiles (user bug report: the box
                // never showed when multi-select was toggled).
                if (child is FrameworkElement childFe &&
                    (childFe.Name == "HoverHalo" || childFe.Name == "GroupHoverHalo" || childFe.Name == "SelectionCheckBox")) continue;
                switch (child)
                {
                    case Microsoft.UI.Xaml.Controls.Border b:
                        // Blank every NAMED border that has a non-default background or
                        // border brush ï¿½ the persistent "square line" at the grid corners
                        // is ControlBorder.BorderBrush on the TileGroup card, which is a
                        // NAMED border. Keep BorderThickness alone so layout doesn't
                        // change. Skip the glassy halos. Skip ControlBorder of the
                        // group dialog (it has its own chrome). Skip ControlBorder
                        // when NOT in pointer-over state so the dividers between group
                        // cards stay visible.
                        bool bIsHalo = b.Name == "HoverHalo" || b.Name == "GroupHoverHalo" || b.Name == "SelectionCheckBox";
                        if (bIsHalo) break;
                        if (string.IsNullOrEmpty(b.Name)) break;
                        if (b.Name == "GroupDialog" || b.Name == "Container" || b.Name == "LayoutRoot" || b.Name == "BackgroundElement") break;
                        // Only blank borders on the container that the pointer is over
                        // (their BG/BR is changed by the PointerOver visual state). When
                        // hoveredBorder is null (timer path), blank every named ControlBorder
                        // so the per-tile outline brush is fully suppressed.
                        if (hoveredBorder != null && !ReferenceEquals(b, hoveredBorder)) break;
                        var curBg = b.Background as Microsoft.UI.Xaml.Media.SolidColorBrush;
                        var curBr = b.BorderBrush as Microsoft.UI.Xaml.Media.SolidColorBrush;
                        bool needsReset = false;
                        if (curBg != null && curBg.Color.A > 0) needsReset = true;
                        if (curBr != null && curBr.Color.A > 0) needsReset = true;
                        if (needsReset)
                        {
                            b.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                            b.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                            changed = true;
                        }
                        break;
                    case Microsoft.UI.Xaml.Shapes.Rectangle r:
                        if (string.IsNullOrEmpty(r.Name))
                        {
                            r.Fill = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                            r.Stroke = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                            r.StrokeThickness = 0;
                            changed = true;
                        }
                        break;
                }
                if (KillMainChromeRecursive(child, hoveredBorder)) changed = true;
            }
            return changed;
        }

        private void RefreshCurrentHoveredHaloMain()
        {
            try
            {
                Windows.Foundation.Point pt;
                try
                {
                    var coreWin = Windows.UI.Core.CoreWindow.GetForCurrentThread();
                    if (coreWin == null) return;
                    pt = new Windows.Foundation.Point(coreWin.PointerPosition.X, coreWin.PointerPosition.Y);
                }
                catch { return; }
                if (double.IsNaN(pt.X) || double.IsNaN(pt.Y)) return;
                var hits = Microsoft.UI.Xaml.Media.VisualTreeHelper.FindElementsInHostCoordinates(pt, ItemsGridView);
                foreach (var h in hits)
                {
                    if (h is Controls.GridViewItems.GridViewTile tile)
                    {
                        if (tile.FindName("HoverHalo") is Microsoft.UI.Xaml.Controls.Border halo)
                        {
                            // Re-light the halo. We do NOT touch the brush center here ï¿½ the
                            // gradient center only needs to update when the pointer actually
                            // moves to a different spot, and that work belongs in
                            // ItemsGridView_PointerMoved (which has a 60ms debounce). Doing
                            // it from the watchdog on every tick was the source of the flicker.
                            if (halo.Visibility != Visibility.Visible) halo.Visibility = Visibility.Visible;
                            if (halo.Opacity < 1) halo.Opacity = 1;
                        }
                        return;
                    }
                }
            }
            catch { }
        }

        // GridView container recycling hook.
        public void ItemsGridView_ContainerContentChanging(
            Microsoft.UI.Xaml.Controls.ListViewBase sender,
            Microsoft.UI.Xaml.Controls.ContainerContentChangingEventArgs args)
        {
            // A recycled container must never inherit the slot translation of the item it used to
            // show: that stale offset is what leaves a "hole" in a row while another card sits
            // where it should not.
            try
            {
                if (args.ItemContainer is FrameworkElement container)
                {
                    Motion.ClearShift(container, animate: false);
                }
            }
            catch { }
        }

        // Multi-select bookkeeping: mirror grid selection onto each card's checkmark.
        public void ItemsGridView_SelectionChanged(object sender, Microsoft.UI.Xaml.Controls.SelectionChangedEventArgs e)
        {
            if (_batchReorderUpdating)
            {
                _batchReorderSelectionChanged = true;
                return;
            }
            try
            {
                // KEEP THE GESTURE'S SELECTION SNAPSHOT IN SYNC. Cards can also be selected by a
                // plain tap (the ListView toggles them on its own, our hold list never sees it), so
                // without this mirror a drag started on a selected card carried only the cards that
                // had been selected by HOLDS — "two items selected, only one lifts".
                if (!IsDragSessionActive)
                {
                    // IGNORE THE LISTVIEW'S PRESS-COLLAPSE: on pointer-down the grid reduces the
                    // selection to the pressed card before our own press handler runs, which wiped
                    // the batch and made a 2-card drag lift 1 ("two selected, only one lifts").
                    // While the button is down a SHRINK is never a user decision — keep the batch.
                    var live = new List<object>();
                    if (ItemsGridView.SelectionMode == Microsoft.UI.Xaml.Controls.ListViewSelectionMode.Multiple)
                    {
                        foreach (object selected in ItemsGridView.SelectedItems)
                        {
                            if (selected != null && ItemsGridView.Items.Contains(selected)) live.Add(selected);
                        }
                    }
                    if (IsLeftButtonDown() && live.Count < _holdSelection.Count) return;
                    _holdSelection.Clear();
                    _holdSelection.AddRange(live);
                }

                foreach (object item in ItemsGridView.Items)
                {
                    if (item is Controls.GridViewItems.GridViewTileGroup g)
                    {
                        g.IsSelected = ItemsGridView.SelectedItems.Contains(item);
                    }
                    else if (item is Controls.GridViewItems.GridViewTile t)
                    {
                        // Standalone tiles render their own checkbox overlay (bare container
                        // template has no built-in checkmark).
                        t.UpdateSelectionVisual(ItemsGridView.SelectedItems.Contains(item));
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// Pushes the current multi-select mode onto every card so the custom checkboxes appear
        /// (empty square on every card) or hide in sync with SelectionMode. The built-in
        /// GridViewItem checkbox no longer exists (bare container template), so the cards render
        /// the empty state themselves. Call after every SelectionMode change.
        /// </summary>
        public void SyncMultiSelectVisuals()
        {
            try
            {
                bool multi = ItemsGridView.SelectionMode == ListViewSelectionMode.Multiple;
                foreach (object item in ItemsGridView.Items)
                {
                    if (item is Controls.GridViewItems.GridViewTileGroup g)
                    {
                        g.SetMultiSelectMode(multi);
                    }
                    else if (item is Controls.GridViewItems.GridViewTile t)
                    {
                        t.SetMultiSelectMode(multi);
                    }
                }
            }
            catch { }
        }

        // Accept external file/folder drops anywhere on the grid.
        public void ItemsGridView_DragOver(object sender, Microsoft.UI.Xaml.DragEventArgs e)
        {
            try
            {
                if (Environment.GetEnvironmentVariable("LAUNCHERX_DIAG") == "1"
                    && (DateTime.UtcNow - _lastGridDragOverUtc).TotalMilliseconds > 300)
                {
                    _lastGridDragOverUtc = DateTime.UtcNow;
                    Classes.DiagnosticsLog.Write("grid DragOver payload="
                        + (e.DataView.Properties.ContainsKey("ReorderPayload") ? "reorder" : "-")
                        + " ghost=" + _dragGhostReady);
                }
                if (e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
                {
                    e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
                }
                // INTERNAL DRAG: always accept, so the shell keeps routing DragOver to us.
                if (e.DataView.Properties.ContainsKey("LauncherXInternal"))
                {
                    e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
                }
                // DRAG VISUAL — the animated deck owns the visual for the whole session
                // (MainWindow.DragDrop.cs). TryApplyMultiDragVisual hides the OS snapshot so it
                // cannot be stamped over the deck; UpdateDragVisual feeds the pointer to the
                // deck's smoothed follow loop (plus outside-window dimming and magnetism).
                bool stackOwned = TryApplyMultiDragVisual(e, "Grid");
                if (!stackOwned
                    && (e.DataView.Contains("DraggedControl") || e.DataView.Properties.ContainsKey("DraggedControl")))
                {
                    // No deck (e.g. the snapshot capture failed): standard OS visual.
                    if (e.DragUIOverride != null)
                    {
                        e.DragUIOverride.IsContentVisible = true;
                        e.DragUIOverride.IsCaptionVisible = false;
                    }
                }
                UpdateDragVisual(e);

                PreviewBatchReorder(e);
            }
            catch { }
        }

        // SLOT-PREVIEW state. The batch is the set of items the drag carries (tiles and/or
        // group cards) — the LIVE PREVIEW reorders nothing until the drop, so these fields are
        // pure bookkeeping for the preview + commit decision.
        private List<object> _batchReorderBatch;
        private List<object> _batchReorderPayload;
        private bool _batchReorderNativeEnabled;
        private bool _batchReorderDropProcessed;
        private bool _batchReorderCommitted;
        private bool _batchReorderUpdating;
        private bool _batchReorderItemsChanged;
        private bool _batchReorderSelectionChanged;

        private bool OwnsBatchReorder(DragEventArgs e)
        {
            if (_batchReorderBatch == null || _batchReorderPayload == null) return false;
            try
            {
                if (e.DataView.Properties.TryGetValue("ReorderPayload", out object marker))
                {
                    return ReferenceEquals(marker, _batchReorderPayload);
                }
                if (!e.DataView.Properties.TryGetValue("DraggedControl", out object payload)) return false;
                if (ReferenceEquals(payload, _batchReorderPayload)) return true;
            }
            catch { }
            return false;
        }

        private void ResetBatchReorder()
        {
            try
            {
                if (_batchReorderBatch != null)
                    ItemsGridView.CanReorderItems = _batchReorderNativeEnabled;
            }
            finally
            {
                _batchReorderBatch = null;
                _batchReorderPayload = null;
                _batchReorderDropProcessed = false;
                _batchReorderCommitted = false;
                _reorderOrderAtDragStart = null;
                _reorderPreviewBoundary = int.MinValue;
                _liveSlots = null;
                HideDragInsertion();
            }
        }

        private void FinishBatchReorderUpdate()
        {
            _batchReorderUpdating = false;
            bool itemsChanged = _batchReorderItemsChanged;
            bool selectionChanged = _batchReorderSelectionChanged;
            _batchReorderItemsChanged = false;
            _batchReorderSelectionChanged = false;
            if (itemsChanged) ItemsGridViewItems_VectorChanged(null, null);
            if (selectionChanged) ItemsGridView_SelectionChanged(null, null);
        }

        private void ItemsGridView_MultiReorderDragEnter(object sender, DragEventArgs e)
        {
            if (OwnsBatchReorder(e)) ItemsGridView_DragOver(sender, e);
        }

        private void ItemsGridView_MultiReorderDragLeave(object sender, DragEventArgs e)
        {
            if (OwnsBatchReorder(e)) HideDragInsertion();
        }

        private bool TryGetBatchReorderTarget(DragEventArgs e, out int boundary,
            out FrameworkElement target, out bool insertAfter)
        {
            boundary = -1;
            target = null;
            insertAfter = false;
            var point = e.GetPosition(ItemsGridView);
            if (point.X < 0 || point.Y < 0 || point.X >= ItemsGridView.ActualWidth
                || point.Y >= ItemsGridView.ActualHeight) return false;

            var hostPoint = ItemsGridView.TransformToVisual(null).TransformPoint(point);
            var hits = VisualTreeHelper.FindElementsInHostCoordinates(hostPoint, ItemsGridView).ToList();
            if (hits.OfType<GridViewTileGroup>().Any() || hits.OfType<ScrollBar>().Any()) return false;

            var hovered = hits.OfType<GridViewTile>()
                .FirstOrDefault(tile => ItemsGridView.Items.Contains(tile));
            if (hovered != null)
            {
                if (_batchReorderBatch.Contains(hovered)) return true;
                target = hovered;
                insertAfter = e.GetPosition(hovered).X >= hovered.ActualWidth / 2;
                if (ItemsGridView.FlowDirection == FlowDirection.RightToLeft) insertAfter = !insertAfter;
                boundary = ItemsGridView.Items.IndexOf(hovered) + (insertAfter ? 1 : 0);
                return true;
            }

            if (ItemsGridView.Items.Count == 0) return false;
            boundary = ItemsGridView.Items.Count;
            target = ItemsGridView.Items.LastOrDefault() as FrameworkElement;
            insertAfter = true;
            return true;
        }

        private void PreviewBatchReorder(DragEventArgs e)
        {
            // FLIP SOURCE: snapshot where every card sits BEFORE the native reorder moves it.
            // The Items change then arrives through ItemsGridViewItems_VectorChanged, which glides
            // each card from these slots to its new one — the "cards move out of the way" feel,
            // without ever touching the collection ourselves.
            if (_batchReorderBatch != null) CaptureLiveSlots();

            if (!TryGetBatchReorderTarget(e, out int boundary, out FrameworkElement target, out bool insertAfter))
            {
                HideDragInsertion();
                return;
            }
            if (boundary < 0 || target == null || !_dragGhostReady || _dragGhost == null)
            {
                HideDragInsertion();
                return;
            }

            // INSERTION SOCKET: around the hovered card (the grid owns the real order).
            Windows.Foundation.Rect rect = ElementRectInWindow(target);
            _dragGhost.SetInsertion(new Windows.Foundation.Rect(
                rect.X + 2, rect.Y + 2, Math.Max(8, rect.Width - 4), Math.Max(8, rect.Height - 4)));
        }

        // Slots captured on the last DragOver, used to glide the neighbours when the native
        // reorder mutates the collection.
        private Dictionary<object, Windows.Foundation.Point> _liveSlots;
        private DateTime _lastSlotCaptureUtc;

        private void CaptureLiveSlots()
        {
            // ~30 Hz is plenty: the native reorder fires at most once per hovered cell.
            if ((DateTime.UtcNow - _lastSlotCaptureUtc).TotalMilliseconds < 28 && _liveSlots != null) return;
            _lastSlotCaptureUtc = DateTime.UtcNow;
            _liveSlots = ReorderAnimator.CaptureSlots(ItemsGridView);
        }

        private void CommitBatchReorder(DragEventArgs e)
        {
            e.Handled = true;
            e.AcceptedOperation = DataPackageOperation.None;
            HideDragInsertion();
            if (_batchReorderDropProcessed) return;
            _batchReorderDropProcessed = true;
            if (!TryGetBatchReorderTarget(e, out int boundary, out _, out _)) return;
            e.AcceptedOperation = DataPackageOperation.Move;
            if (boundary < 0) return;

            CommitReorderPreview(boundary);
        }

        private async void ItemsGridView_Drop(object sender, Microsoft.UI.Xaml.DragEventArgs e)
        {
            try
            {
                Classes.DiagnosticsLog.Write("grid Drop owns=" + OwnsBatchReorder(e) + " handled=" + e.Handled
                    + " payload=" + e.DataView.Properties.ContainsKey("ReorderPayload"));
                if (OwnsBatchReorder(e))
                {
                    if (!e.Handled) CommitBatchReorder(e);
                    return;
                }
                if (!e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
                    return;
                // Allow undoing the addition (undo/redo feature); coalesce multi-drops.
                BeginUndoCoalescing();
                await PushUndoSnapshotAsync();
                var items = await e.DataView.GetStorageItemsAsync();
                foreach (var item in items)
                {
                    string p = item.Path;
                    string name = item.Name;
                    var img = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(p));
                    AddGridViewTile(p, "", name, img);
                }
                UpdateItemCounts();
            }
            catch { }
        }

        private void WindowEx_SizeChanged(object sender, WindowSizeChangedEventArgs args)
        {
            try
            {
                FitContentUnderTitleStrip();
                ApplyHeaderScale();
                ClipHaloToGrid();
            }
            catch { }
            try
            {
                LayoutGroupBoxes(UserSettingsClass.GroupColumns);
            }
            catch { }
        }

        /// <summary>
        /// RIGHT-CLICK = ESC (user request): exits multi-select mode exactly like the ESC key
        /// does — called by the ESC accelerator AND by right-clicks on tiles/groups while
        /// multi-select is active.
        /// NOTE (updated): right-clicks no longer exit multi-select (user: the selection was
        /// lost before a batch action could run) — the tiles'/groups' right-click menus now
        /// offer batch actions instead. ESC and the MultiSelect toggle remain the exits.
        /// </summary>
        public void ExitMultiSelectMode()
        {
            try
            {
                ItemsGridView.SelectionMode = ListViewSelectionMode.Single;
                if (MultiSelectButton != null) MultiSelectButton.IsChecked = false;
                try { ItemsGridView.SelectedItems.Clear(); } catch { }
                SyncMultiSelectVisuals();
            }
            catch { }
        }

        /// <summary>
        /// MULTI-SELECT STAYS ON (user: right-clicking a GROUP CARD while multi-select is
        /// active must keep the selection and offer the batch menu). The menu offers the
        /// same batch entries as a tile right-click (group cards are excluded from
        /// "Add to group" — they cannot be nested).
        /// FALLBACK (user: after several batch-Opens the right-click stopped responding —
        /// the native menu relied on per-element capture that a window hide/restore cycle
        /// left stale): when the grid's selection is empty the menu falls back to the
        /// plain per-group menu instead of silently doing nothing.
        /// </summary>
        public void ShowGroupCardMultiSelectMenu(Controls.GridViewItems.GridViewTileGroup sourceGroup, Windows.Foundation.Point positionInPanel)
        {
            try
            {
                List<object> selected = ItemsGridView.SelectedItems.ToList();

                MenuFlyout flyout = new MenuFlyout();

                int groupableCount = 0;
                foreach (object item in selected)
                {
                    if (item is GridViewTile t && !t.IsLinkedFolder)
                    {
                        groupableCount++;
                    }
                }

                if (groupableCount > 0)
                {
                    MenuFlyoutItem addGroup = new MenuFlyoutItem
                    {
                        Text = groupableCount == 1 ? "Add to group" : "Add " + groupableCount + " items to group",
                        Icon = new FontIcon { Glyph = "\uE8F4" }
                    };
                    addGroup.Click += (s, args) => { try { _ = AddSelectedItemsToNewGroup(); } catch { } };
                    flyout.Items.Add(addGroup);
                    flyout.Items.Add(new MenuFlyoutSeparator());
                }

                if (selected.Count > 0)
                {
                    MenuFlyoutItem openAll = new MenuFlyoutItem
                    {
                        Text = selected.Count == 1 ? "Open" : "Open " + selected.Count + " items",
                        Icon = new FontIcon { Glyph = "\uE8E5" }
                    };
                    openAll.Click += (s, args) => { try { _ = OpenSelectedItems(); } catch { } };
                    flyout.Items.Add(openAll);

                    MenuFlyoutItem removeAll = new MenuFlyoutItem
                    {
                        Text = selected.Count == 1 ? "Remove from LauncherX" : "Remove " + selected.Count + " items from LauncherX",
                        Icon = new FontIcon { Glyph = "\uE74D" }
                    };
                    removeAll.Click += (s, args) => { try { _ = RemoveSelectedItems(); } catch { } };
                    flyout.Items.Add(removeAll);
                }
                else
                {
                    // FALLBACK: nothing selected — show the plain per-group menu so the
                    // right-click NEVER silently does nothing.
                    MenuFlyoutItem ungroup = new MenuFlyoutItem
                    {
                        Text = "Ungroup (move items out, delete group)",
                        Icon = new FontIcon { Glyph = "\uE8F0" }
                    };
                    ungroup.Click += (s, args) => { try { sourceGroup.InvokeUngroupFromHost(); } catch { } };
                    flyout.Items.Add(ungroup);

                    MenuFlyoutItem remove = new MenuFlyoutItem
                    {
                        Text = "Remove group from LauncherX",
                        Icon = new FontIcon { Glyph = "\uE74D" }
                    };
                    remove.Click += (s, args) => { try { sourceGroup.RemoveFromGridView(); } catch { } };
                    flyout.Items.Add(remove);
                }

                // Position: translate the group-local point into the window's coordinate
                // space and show there — independent of the source element's capture state.
                Windows.Foundation.Point windowPoint = positionInPanel;
                try
                {
                    if (Content is FrameworkElement root)
                    {
                        windowPoint = sourceGroup.TransformToVisual(root).TransformPoint(positionInPanel);
                    }
                }
                catch { }
                FlyoutShowOptions options = new FlyoutShowOptions { Position = windowPoint };
                flyout.ShowAt(Content as FrameworkElement, options);
                Classes.Shell32.SetArrowCursor();
            }
            catch { }
        }

        // ================= MULTI-SELECT BATCH ACTIONS (right-click menu entries) =================
        // These back the per-tile right-click menu that appears while multi-select is active
        // (user: right-click on a selection must KEEP the selection and offer the actions).

        /// <summary>
        /// Opens the naming dialog and moves all selected groupable tiles (top-level
        /// GridViewTiles, excluding linked-folder items) into the newly created group.
        /// Mirrors AddSelectedToGroupMenuItem_Click but is callable from the tile menu.
        /// </summary>
        public async Task AddSelectedItemsToNewGroup()
        {
            try
            {
                List<GridViewTile> selectedTiles = new List<GridViewTile>();
                int skipped = 0;
                int firstIndex = -1;
                foreach (object item in ItemsGridView.SelectedItems.ToList())
                {
                    if (item is GridViewTile tile)
                    {
                        if (tile.IsLinkedFolder)
                        {
                            skipped++;
                            continue;
                        }
                        selectedTiles.Add(tile);
                        int idx = ItemsGridView.Items.IndexOf(tile);
                        if (firstIndex < 0 || (idx >= 0 && idx < firstIndex))
                        {
                            firstIndex = idx;
                        }
                    }
                }

                if (selectedTiles.Count == 0)
                {
                    if (skipped > 0)
                    {
                        Classes.ToastClass.Show(
                            "The selected item" + (skipped == 1 ? "" : "s") + " belong" + (skipped == 1 ? "s" : "") +
                            " to a linked folder and cannot be moved into a group.",
                            null, null, isError: true);
                    }
                    return;
                }

                await CreateGroupFromTilesWithDialog(selectedTiles, firstIndex);

                // Leave multi-select after grouping
                ExitMultiSelectMode();
            }
            catch { }
        }

        /// <summary>
        /// Opens every selected item (tiles launch; groups launch all contained tiles).
        /// </summary>
        public async Task OpenSelectedItems()
        {
            try
            {
                foreach (object item in ItemsGridView.SelectedItems.ToList())
                {
                    if (item is GridViewTile tile)
                    {
                        await tile.StartAssociatedProcess();
                    }
                    else if (item is GridViewTileGroup group)
                    {
                        foreach (GridViewTile groupTile in group.Items.ToList())
                        {
                            await groupTile.StartAssociatedProcess();
                        }
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// Removes every selected item from LauncherX (linked-folder tiles are skipped to
        /// keep their folders in sync, with a toast explaining it). Undo is offered inline.
        /// </summary>
        public async Task RemoveSelectedItems()
        {
            try
            {
                List<object> selectedItems = ItemsGridView.SelectedItems.ToList();

                // Skip linked-folder tiles — removing them desyncs the linked folder.
                bool containsLinkedFolder = false;
                List<object> removable = new List<object>();
                foreach (object item in selectedItems)
                {
                    if (item is GridViewTile t && t.IsLinkedFolder)
                    {
                        containsLinkedFolder = true;
                        continue;
                    }
                    removable.Add(item);
                }

                if (removable.Count == 0)
                {
                    if (containsLinkedFolder)
                    {
                        Classes.ToastClass.Show(
                            "The selected item belongs to a linked folder and cannot be removed here.",
                            null, null, isError: true);
                    }
                    return;
                }

                await PushUndoSnapshotAsync();

                foreach (object item in removable)
                {
                    ItemsGridView.Items.Remove(item);
                }

                await UserSettingsClass.SaveLauncherXItems(ItemsGridView.Items);
                UpdateItemCounts();

                if (containsLinkedFolder)
                {
                    Classes.ToastClass.Show(
                        "One or more selected items belong to a linked folder and could not be removed.",
                        null, null, isError: true);
                }
                else
                {
                    Classes.ToastClass.Show(
                        "Removed " + removable.Count + (removable.Count == 1 ? " item." : " items."),
                        "Undo", () => _ = UndoAsync());
                }
            }
            catch { }
        }

        // Event handlers for multiselect
        private void MultiSelectButton_Click(object sender, RoutedEventArgs e)
        {
            // BUTTON PULSE (user request: same playful feel as the Settings button): a quick
            // spring scale bounce on the toggle itself.
            try { PlayButtonPulse(sender as FrameworkElement, withRotation: false); } catch { }

            // We enable multiselect for batch opening/removal of icons
            if (MultiSelectButton.IsChecked == true)
            {
                // STALE SINGLE-SELECTION FLUSH: entering multi-select must start from a
                // clean slate, otherwise the first tap on the previously-selected item
                // DESELECTS it instead of selecting.
                try { ItemsGridView.SelectedItems.Clear(); } catch { }
                ItemsGridView.SelectionMode = ListViewSelectionMode.Multiple;
            }
            else
            {
                ItemsGridView.SelectionMode = ListViewSelectionMode.Single;
                // Clear any selected groups when leaving multi-select
                try
                {
                    ItemsGridView.SelectedItems.Clear();
                }
                catch { }
            }

            // Show/hide the empty checkbox square on every card (bare container template has no
            // built-in multi-select checkbox, so the cards render it themselves).
            SyncMultiSelectVisuals();
        }

        /// <summary>
        /// Removes duplicate shortcuts from LauncherX (Issue #33 feature 9). Two tiles are
        /// considered duplicates when they share the same ExecutingPath AND ExecutingArguments
        /// (case-insensitive). The first occurrence is kept. Duplicates are removed both at the
        /// top level and inside groups. Items belonging to a linked folder are left untouched so
        /// linked folders stay in sync.
        /// </summary>
        private async void RemoveDuplicatesMenuItem_Click(object sender, RoutedEventArgs e)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int removedCount = 0;

            string KeyFor(GridViewTile tile)
            {
                return (tile.ExecutingPath ?? "") + "\u0000" + (tile.ExecutingArguments ?? "");
            }

            // Allow undoing the de-duplication (undo/redo feature)
            await PushUndoSnapshotAsync();

            // Work on a snapshot because we modify collections while iterating
            List<object> topLevelItems = ItemsGridView.Items.ToList();

            foreach (object item in topLevelItems)
            {
                if (item is GridViewTile tile)
                {
                    // Skip linked-folder items so we don't desync linked folders
                    if (tile.IsLinkedFolder)
                    {
                        continue;
                    }

                    string key = KeyFor(tile);
                    if (!seen.Add(key))
                    {
                        // Already seen this path+args â†’ duplicate
                        ItemsGridView.Items.Remove(tile);
                        removedCount++;
                    }
                }
                else if (item is GridViewTileGroup group)
                {
                    // De-dupe within the group
                    List<GridViewTile> groupTiles = group.Items.ToList();
                    foreach (GridViewTile groupTile in groupTiles)
                    {
                        if (groupTile.IsLinkedFolder)
                        {
                            continue;
                        }

                        string key = KeyFor(groupTile);
                        if (!seen.Add(key))
                        {
                            group.Items.Remove(groupTile);
                            removedCount++;
                        }
                    }
                }
            }

            // Persist and refresh counts
            await UserSettingsClass.SaveLauncherXItems(ItemsGridView.Items);
            UpdateItemCounts();

            // TOAST (user: non-blocking feedback with inline Undo instead of the OK dialog)
            Classes.ToastClass.Show(removedCount == 0
                ? "No duplicate shortcuts were found."
                : "Removed " + removedCount + (removedCount == 1 ? " duplicate shortcut." : " duplicate shortcuts."),
                removedCount > 0 ? "Undo" : null,
                removedCount > 0 ? () => _ = UndoAsync() : null);
        }

        /// <summary>
        /// Opens a naming dialog and creates a brand-new empty group (user request #8). If the user
        /// leaves the name blank and confirms, the group is created with an auto-generated name
        /// "Group N" (N increments past existing Group numbers).
        /// </summary>
        private async void AddGroupMenuItem_Click(object sender, RoutedEventArgs e)
        {
            TextBox nameBox = new TextBox
            {
                Header = "Group name (leave blank for default)",
                PlaceholderText = GenerateDefaultGroupName()
            };

            ContentDialog dialog = new ContentDialog
            {
                XamlRoot = Container.XamlRoot,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                Title = "Add group",
                PrimaryButtonText = "OK",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                Content = nameBox
            };

            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            // Allow undoing the group addition (undo/redo feature)
            await PushUndoSnapshotAsync();

            string name = string.IsNullOrWhiteSpace(nameBox.Text) ? GenerateDefaultGroupName() : nameBox.Text.Trim();
            AddGridViewTileGroup(name);
            await UserSettingsClass.SaveLauncherXItems(ItemsGridView.Items);
            UpdateItemCounts();
        }

        /// <summary>
        /// Sorts the grid: all top-level groups alphabetically FIRST, then all standalone tiles
        /// alphabetically (user request: groups before items).
        /// </summary>
        private async void SortGroupsMenuItem_Click(object sender, RoutedEventArgs e)
        {
            // Allow undoing the sort (undo/redo feature)
            await PushUndoSnapshotAsync();

            List<object> items = ItemsGridView.Items.ToList();
            List<GridViewTileGroup> groups = items.OfType<GridViewTileGroup>().OrderBy(g => g.DisplayText, StringComparer.CurrentCultureIgnoreCase).Cast<GridViewTileGroup>().ToList();
            List<object> others = items.Where(i => i is not GridViewTileGroup)
                .OrderBy(i => (i as GridViewTile)?.DisplayText ?? "", StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            ItemsGridView.Items.Clear();

            // GROUPS FIRST (user request), then the standalone items
            foreach (GridViewTileGroup g in groups)
            {
                ItemsGridView.Items.Add(g);
            }
            foreach (object o in others)
            {
                ItemsGridView.Items.Add(o);
            }

            await UserSettingsClass.SaveLauncherXItems(ItemsGridView.Items);
            UpdateItemCounts();
        }

        /// <summary>
        /// Removes all groups that contain zero items (user request #5).
        /// </summary>
        private async void RemoveEmptyGroupsMenuItem_Click(object sender, RoutedEventArgs e)
        {
            // Allow undoing the removal (undo/redo feature)
            await PushUndoSnapshotAsync();

            List<object> items = ItemsGridView.Items.ToList();
            int removed = 0;
            foreach (object item in items)
            {
                if (item is GridViewTileGroup group && group.Items.Count == 0)
                {
                    ItemsGridView.Items.Remove(group);
                    removed++;
                }
            }

            await UserSettingsClass.SaveLauncherXItems(ItemsGridView.Items);
            UpdateItemCounts();

            // TOAST (user: non-blocking feedback with inline Undo instead of the OK dialog)
            Classes.ToastClass.Show(removed == 0
                ? "No empty groups were found."
                : "Removed " + removed + (removed == 1 ? " empty group." : " empty groups."),
                removed > 0 ? "Undo" : null,
                removed > 0 ? () => _ = UndoAsync() : null);
        }

        // Events for right click menu when multiselect is enabled
        private void ItemsGridView_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
        {
            // MULTI-SELECT STAYS ON (user: right-clicking anywhere used to exit multi-select;
            // the selection must survive so batch right-click menus work). Right-clicks on
            // TILES/GROUP CARDS are handled by those controls (they open batch menus now) —
            // this handler only fires for blank-space clicks, which keep the mode and show
            // no menu (same as before in single-select mode).
            if (ItemsGridView.SelectionMode == ListViewSelectionMode.Multiple)
            {
                // Keep the mode active; swallow the event so nothing opens/clears.
                e.Handled = true;
            }
        }

        /// <summary>
        /// Enables multi-select mode and pre-selects the given tile (Issue #33/1). Invoked from a
        /// tile's right-click "Select multiple items" option.
        /// </summary>
        public void EnableMultiSelectFromTile(GridViewTile tile)
        {
            MultiSelectButton.IsChecked = true;
            ItemsGridView.SelectionMode = ListViewSelectionMode.Multiple;
            if (ItemsGridView.Items.Contains(tile))
            {
                ItemsGridView.SelectedItems.Add(tile);
            }
            SyncMultiSelectVisuals();
        }

        // ================= CTRL/SHIFT+CLICK MULTI-SELECT (feature 1) =================
        // Ctrl+click enters multi-select and toggles/adds the clicked item WITHOUT clearing
        // the selection; Shift+click selects the range from the anchor item to the clicked one.
        // The anchor is the last item entered/ctrl-clicked; a plain Shift+click without an
        // anchor falls back to toggle behaviour (native GridView handles membership).

        private int _multiSelectAnchorIndex = -1;

        /// <summary>
        /// Records the multi-select anchor (the item subsequent Shift+clicks range from).
        /// </summary>
        public void SetMultiSelectAnchor(object item)
        {
            _multiSelectAnchorIndex = item == null ? -1 : ItemsGridView.Items.IndexOf(item);
        }

        /// <summary>
        /// Enters multi-select mode and selects the given item, preserving nothing (fresh entry).
        /// </summary>
        private void EnterMultiSelectAndSelect(object item)
        {
            try { ItemsGridView.SelectedItems.Clear(); } catch { }
            ItemsGridView.SelectionMode = ListViewSelectionMode.Multiple;
            if (MultiSelectButton != null)
            {
                MultiSelectButton.IsChecked = true;
            }
            SyncMultiSelectVisuals();
            _multiSelectAnchorIndex = ItemsGridView.Items.IndexOf(item);
            if (ItemsGridView.Items.Contains(item))
            {
                ItemsGridView.SelectedItems.Add(item);
            }
        }

        /// <summary>
        /// Handles a Ctrl/Shift+click on a main-grid item (feature 1). MUST be called from the
        /// Tapped handlers with Handled=true so the native GridView does not also toggle.
        /// </summary>
        public void HandleModifierClick(object item, bool ctrl, bool shift)
        {
            try
            {
                if (ItemsGridView.SelectionMode != ListViewSelectionMode.Multiple)
                {
                    // First modifier click: enter multi-select and select this item.
                    EnterMultiSelectAndSelect(item);
                    return;
                }

                int itemIndex = ItemsGridView.Items.IndexOf(item);
                if (itemIndex < 0)
                {
                    return;
                }

                if (shift && _multiSelectAnchorIndex >= 0)
                {
                    // Range select from anchor to clicked item, ADDITIVELY (existing selection
                    // outside the range stays selected; anchor unchanged).
                    int from = Math.Min(_multiSelectAnchorIndex, itemIndex);
                    int to = Math.Max(_multiSelectAnchorIndex, itemIndex);
                    for (int i = from; i <= to; i++)
                    {
                        object rangeItem = ItemsGridView.Items[i];
                        if (!ItemsGridView.SelectedItems.Contains(rangeItem))
                        {
                            ItemsGridView.SelectedItems.Add(rangeItem);
                        }
                    }
                    return;
                }

                // Plain Ctrl+click (or Shift with no anchor): toggle membership manually ï¿½ the
                // Tapped handler already set e.Handled so the grid did not touch it ï¿½ and move
                // the anchor to this item.
                if (ItemsGridView.SelectedItems.Contains(item))
                {
                    if (ItemsGridView.SelectedItems.Count > 1 || !ctrl)
                    {
                        // Keep at least the clicked item selected on entry; otherwise deselect.
                        if (ctrl)
                        {
                            ItemsGridView.SelectedItems.Remove(item);
                        }
                    }
                    else if (ctrl)
                    {
                        ItemsGridView.SelectedItems.Remove(item);
                    }
                }
                else
                {
                    ItemsGridView.SelectedItems.Add(item);
                }
                _multiSelectAnchorIndex = itemIndex;
            }
            catch { }
        }

        /// <summary>
        /// Right-click "Add to folder" on a multi-selection (Issue #33/12): opens the naming dialog
        /// and, on Save, groups the selected top-level tiles into a new folder.
        /// </summary>
        private async void GroupMenuAddToFolderOption_Click(object sender, RoutedEventArgs e)
        {
            // Only top-level GridViewTiles can be grouped (not existing groups).
            List<GridViewTile> selectedTiles = new List<GridViewTile>();
            int firstIndex = -1;
            foreach (object item in ItemsGridView.SelectedItems)
            {
                if (item is GridViewTile tile)
                {
                    selectedTiles.Add(tile);
                    int idx = ItemsGridView.Items.IndexOf(tile);
                    if (firstIndex < 0 || (idx >= 0 && idx < firstIndex))
                    {
                        firstIndex = idx;
                    }
                }
            }

            if (selectedTiles.Count == 0)
            {
                return;
            }

            await CreateGroupFromTilesWithDialog(selectedTiles, firstIndex);

            // Leave multi-select mode after grouping
            MultiSelectButton.IsChecked = false;
            ItemsGridView.SelectionMode = ListViewSelectionMode.Single;
            SyncMultiSelectVisuals();
        }

        private async void GroupMenuOpenOption_Click(object sender, RoutedEventArgs e)
        {
            // Open all selected items
            foreach (UserControl gridViewItem in ItemsGridView.SelectedItems)
            {
                // Assert that the gridViewItem is a GridViewTile in order for us to launch stuff
                if (gridViewItem is GridViewTile)
                {
                    GridViewTile gridViewTile = gridViewItem as GridViewTile;
                    await gridViewTile.StartAssociatedProcess();
                }
                // If a GridViewTileGroup is selected, open all items in the GridViewTileGroup
                else if (gridViewItem is GridViewTileGroup)
                {
                    GridViewTileGroup gridViewTileGroup = gridViewItem as GridViewTileGroup;
                    foreach (GridViewTile tile in gridViewTileGroup.Items)
                    {
                        await tile.StartAssociatedProcess();
                    }
                }
            }
        }

        private async void GroupMenuRemoveOption_Click(object sender, RoutedEventArgs e)
        {
            // Remove all selected items from LauncherX
            // Since we are modifying ItemsGridView.SelectedItems in place, make a copy of the list
            List<object> selectedItems = ItemsGridView.SelectedItems.ToList();

            // First, check if there are any items selected that are part of a linked folder
            // If so, don't allow them to remove those items, otherwise the linked folder will no longer be "in sync"
            bool containsLinkedFolder = false;

            foreach (UserControl gridViewItem in ItemsGridView.Items)
            {
                if (gridViewItem is GridViewTile)
                {
                    GridViewTile gridViewTile = gridViewItem as GridViewTile;
                    if (gridViewTile.IsLinkedFolder == true)
                    {
                        selectedItems.Remove(gridViewTile);
                        containsLinkedFolder = true;
                    }
                }
            }

            // Allow undoing the removal (undo/redo feature)
            await PushUndoSnapshotAsync();

            foreach (object gridViewItem in selectedItems)
            {
                ItemsGridView.Items.Remove(gridViewItem);
            }

            // Persist so the removal survives (and can be undone after a restart)
            await UserSettingsClass.SaveLauncherXItems(ItemsGridView.Items);
            UpdateItemCounts();

            // Finally, show an error message if we were unable to remove linked folder items
            if (containsLinkedFolder)
            {
                Classes.ToastClass.Show(
                    "One or more selected items belong to a linked folder and could not be removed.",
                    null, null, isError: true);
            }
            else if (selectedItems.Count > 0)
            {
                // TOAST with inline Undo (user: non-blocking feedback instead of OK dialogs)
                Classes.ToastClass.Show(
                    "Removed " + selectedItems.Count + (selectedItems.Count == 1 ? " item." : " items."),
                    "Undo", () => _ = UndoAsync());
            }
        }

        // The last event handler - save items when the window is closed
        private void WindowEx_Closed(object sender, WindowEventArgs args)
        {
            // A pending 400 ms folder-watch reload must not fire into a closed window (it
            // rebuilt the grid and saved items for a disposed MainWindow).
            try { _watchDebounce?.Stop(); } catch { }
            try { _placementSaveTimer?.Stop(); } catch { }
            SaveWindowPlacement();
            multiFileSystemWatcher.Dispose();

            // Only save once the initial load has completed. Saving earlier would persist a
            // partially-loaded (or empty) grid and wipe the user's data. The save writes on a
            // background thread ï¿½ give it up to 1s to finish before the process exits.
            if (_initialLoadComplete)
            {
                try { UserSettingsClass.SaveLauncherXItems(ItemsGridView.Items).Wait(1000); } catch { }
            }

            // Clear the static reference so that the app keeps running in the system tray with
            // no dangling handle to a destroyed window. The next time the user opens LauncherX
            // (via the tray icon, the activation hotkey, or a desktop shortcut), GetMainWindow()
            // will construct a fresh MainWindow instead of trying to re-activate this disposed one.
            if (ReferenceEquals(App.MainWindow, this))
            {
                App.MainWindow = null;
            }
        }

        /// <summary>
        /// Public helper to persist the current items to disk. Used by the backup feature so it
        /// can capture the latest state before creating a backup. Returns the background save
        /// Task so callers (backup/export) can await it before zipping; unrelated fire-and-forget
        /// callers can simply discard it.
        /// </summary>
        public Task SaveItems()
        {
            // Saving before the initial load completed would persist a partially-loaded (or
            // empty) grid and wipe data ï¿½ same guard as the close handler.
            if (!_initialLoadComplete)
            {
                return Task.CompletedTask;
            }
            return UserSettingsClass.SaveLauncherXItems(ItemsGridView.Items);
        }

        // KEYBOARD LAYOUT INDICATOR (Issue #33/14)

        private DispatcherTimer _keyboardLayoutTimer;

        /// <summary>
        /// Polls the active keyboard layout roughly twice a second and updates the orange indicator
        /// box next to the search bar.
        /// </summary>
        /// <summary>
        /// Called by a GridViewTileGroup when the user Ctrl/Shift+clicks it (user request #6). Enters
        /// multi-select mode and reveals the checkboxes on all groups so several can be picked.
        /// </summary>
        public void EnterGroupMultiSelect(GridViewTileGroup source)
        {
            try
            {
                ItemsGridView.SelectionMode = ListViewSelectionMode.Multiple;
                if (MultiSelectButton != null)
                {
                    MultiSelectButton.IsChecked = true;
                }
                // The cards render their own checkbox overlay (the container template is bare and
                // has no built-in multi-select checkbox) ï¿½ show the empty squares on every card.
                SyncMultiSelectVisuals();
            }
            catch { }
        }

        private void KeyboardLayoutIndicator_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            // Cycle to the next keyboard layout (user request #9)
            try
            {
                KeyboardLayoutHelper.CycleToNextLayout();
                UpdateKeyboardLayoutIndicator();
            }
            catch { }
        }

        /// <summary>
        /// Polls the active keyboard layout roughly twice a second and updates the orange indicator
        /// box next to the search bar.
        /// </summary>
        private void StartKeyboardLayoutPolling()
        {
            UpdateKeyboardLayoutIndicator();

            _keyboardLayoutTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(500)
            };
            _keyboardLayoutTimer.Tick += (s, e) => UpdateKeyboardLayoutIndicator();
            _keyboardLayoutTimer.Start();

            // Stop the timer when the window closes to avoid touching a disposed UI.
            this.Closed += (s, e) =>
            {
                if (_keyboardLayoutTimer != null)
                {
                    _keyboardLayoutTimer.Stop();
                    _keyboardLayoutTimer = null;
                }
            };
        }

        private void UpdateKeyboardLayoutIndicator()
        {
            try
            {
                string code = KeyboardLayoutHelper.GetActiveLayoutCode();
                if (KeyboardLayoutText != null && KeyboardLayoutText.Text != code)
                {
                    KeyboardLayoutText.Text = code;
                }
            }
            catch
            {
                // Ignore transient failures
            }
        }

    }
}
