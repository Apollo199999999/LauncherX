using LauncherXWinUI.Classes;
using LauncherXWinUI.Controls.GridViewItems;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using WinUIEx.Messaging;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace LauncherXWinUI
{
    /// <summary>
    /// An empty window that can be used on its own or navigated to within a Frame.
    /// </summary>
    public sealed partial class SettingsWindow : WinUIEx.WindowEx
    {
        public SettingsWindow()
        {
            this.InitializeComponent();

            // CENTER BEFORE FIRST SHOW (user request: Settings must APPEAR centred on the main
            // window from the very first frame — opening elsewhere and then jumping to centre
            // is not acceptable). The Win32 window already exists at construction time, so the
            // window is resized to its DIP size in PHYSICAL pixels (using the MAIN window's
            // monitor DPI) and moved to the centred position BEFORE the first Activate. The
            // Container_Loaded re-centering below then stays a no-op safety net.
            try
            {
                MainWindow main = App.MainWindow;
                if (main != null)
                {
                    IntPtr mainHwnd = WinRT.Interop.WindowNative.GetWindowHandle(main);
                    int dpi = GetDpiForWindow(mainHwnd);
                    if (dpi <= 0) dpi = 96;
                    double scale = dpi / 96.0;
                    int w = (int)Math.Round(this.Width * scale);
                    int h = (int)Math.Round(this.Height * scale);
                    if (w > 0 && h > 0)
                    {
                        this.AppWindow.Resize(new Windows.Graphics.SizeInt32(w, h));
                        CenterOnMainWindow();
                    }
                }
            }
            catch { }

            // Attach event handlers in the constructor (BEFORE the window is shown / Loaded fires)
            // so that the first interaction with any ComboBox/Toggle is captured. Attaching them in
            // Container_Loaded caused the "must click twice" bug: the first selection was made before
            // the handler existed, so it was silently dropped. (User: ComboBox needs two clicks.)
            ScaleSlider.ValueChanged += ScaleSlider_ValueChanged;
            FontScaleSlider.ValueChanged += FontScaleSlider_ValueChanged;
            FontFamilyComboBox.SelectionChanged += FontFamilyComboBox_SelectionChanged;
            FullscreenToggleSwitch.Toggled += FullscreenToggleSwitch_Toggled;
            KeyComboControl.OnNewKeyboardShortcutRegistered += KeyComboControl_OnNewKeyboardShortcutRegistered;
            RunOnStartupToggleSwitch.Toggled += RunOnStartupToggleSwitch_Toggled;
            MinimiseToTaskbarToggleSwitch.Toggled += MinimiseToTaskbarToggleSwitch_Toggled;
            MinimiseToSystemTrayToggleSwitch.Toggled += MinimiseToSystemTrayToggleSwitch_Toggled;
            CloseGroupCardOnLaunchToggleSwitch.Toggled += CloseGroupCardOnLaunchToggleSwitch_Toggled;
            CloseBehaviourComboBox.SelectionChanged += CloseBehaviourComboBox_SelectionChanged;
            ShowExtensionsToggleSwitch.Toggled += ShowExtensionsToggleSwitch_Toggled;
            DoubleClickToggleSwitch.Toggled += DoubleClickToggleSwitch_Toggled;
            AutoBackupToggleSwitch.Toggled += AutoBackupToggleSwitch_Toggled;
            BackupIntervalNumberBox.ValueChanged += BackupIntervalNumberBox_ValueChanged;
            BackupIntervalUnitComboBox.SelectionChanged += BackupIntervalUnitComboBox_SelectionChanged;
            BackupMaxCountNumberBox.ValueChanged += BackupMaxCountNumberBox_ValueChanged;
            GroupColumnsComboBox.SelectionChanged += GroupColumnsComboBox_SelectionChanged;
        }

        // Event Handlers
        // True while the settings combos are being initialized programmatically, so their
        // SelectionChanged handlers don't write defaults back over the saved values.
        private bool _settingsInitializing;

        // Tracks the wire-up pass so the Unloaded lambdas below only fire once.
        private bool _unloadedHooksAttached;

        private void Container_Loaded(object sender, RoutedEventArgs e)
        {
            // Set placeholder titlebar for now, before WASDK 1.6
            this.ExtendsContentIntoTitleBar = true;
            this.SetTitleBar(AppTitleBar);

            // Set Window icon
            UIFunctionsClass.SetWindowLauncherXIcon(this);

            // Set Window Background
            UIFunctionsClass.SetWindowBackground(this, ContainerFallbackBackgroundBrush);

            // Disable maximise
            UIFunctionsClass.PreventWindowMaximise(this);

            // CENTER ON MAIN WINDOW (user request): safety-net re-center now that the window
            // is already pre-positioned in the constructor before its first show — this is a
            // no-op whenever the pre-show placement was exact (the normal case).
            CenterOnMainWindow();

            // Update the textbox and slider to show correct values.
            // _settingsInitializing guards the ValueChanged handlers: programmatically setting
            // the controls below must not write settings back or restyle the live grid.
            _settingsInitializing = true;
            try
            {
            ScaleSlider.Value = UserSettingsClass.GridScale;
            ScaleValue.Text = UserSettingsClass.GridScale.ToString("0.00");
            FontScaleSlider.Value = UserSettingsClass.FontScaleMultiplier;
            FontScaleValue.Text = UserSettingsClass.FontScaleMultiplier.ToString("0.00");
            FullscreenToggleSwitch.IsOn = UserSettingsClass.UseFullscreen;
            KeyComboControl.KeyCombo = UserSettingsClass.ActivationShortcut;
            RunOnStartupToggleSwitch.IsOn = UserSettingsClass.RunOnStartup;
            // MINIMISE-ON-LAUNCH SWITCHES (user request: Taskbar / System tray / Close group
            // card). The switches are inside the _settingsInitializing guard so the Toggled
            // handlers (which enforce the taskbar/tray exclusivity) don't fire during init.
            MinimiseToTaskbarToggleSwitch.IsOn = UserSettingsClass.MinimiseOnItemLaunch;
            MinimiseToSystemTrayToggleSwitch.IsOn = UserSettingsClass.MinimiseToTrayOnItemLaunch;
            CloseGroupCardOnLaunchToggleSwitch.IsOn = UserSettingsClass.CloseGroupCardBeforeMinimise;
            CloseBehaviourComboBox.SelectedIndex = UserSettingsClass.CloseBehaviour == "Exit" ? 1 : 0;
            ShowExtensionsToggleSwitch.IsOn = UserSettingsClass.ShowFileExtensions;
            DoubleClickToggleSwitch.IsOn = UserSettingsClass.OpenOnDoubleClick;
            AutoBackupToggleSwitch.IsOn = UserSettingsClass.AutoBackupEnabled;
            // CUSTOM INTERVAL (user request #9): split the stored minutes into (N, unit).
            (int intervalNumber, int intervalUnit) = SplitIntervalMinutes(UserSettingsClass.AutoBackupIntervalMinutes);
            BackupIntervalNumberBox.Value = intervalNumber;
            BackupIntervalUnitComboBox.SelectedIndex = intervalUnit;
            BackupIntervalHint.Text = BuildBackupScheduleHint();
            BackupMaxCountNumberBox.Value = UserSettingsClass.AutoBackupMaxCount;
            UpdateBackupLocationText();
            PopulateSearchSortList();

            // Initialise the new appearance controls (user requests #1, #10, #11)
            GroupCornerRadiusSlider.Value = UserSettingsClass.GroupCornerRadius;
            GroupCornerRadiusValue.Text = ((int)UserSettingsClass.GroupCornerRadius).ToString();
            // Select the matching font ComboBoxItem by tag
            foreach (ComboBoxItem item in FontFamilyComboBox.Items)
            {
                if (item.Tag?.ToString() == UserSettingsClass.AppFontFamily)
                {
                    FontFamilyComboBox.SelectedItem = item;
                    break;
                }
            }
            if (FontFamilyComboBox.SelectedItem == null)
            {
                FontFamilyComboBox.SelectedIndex = 0;
            }

            // Select the matching group-columns ComboBoxItem by tag (user request #9)
            _settingsInitializing = true;
            foreach (ComboBoxItem item in GroupColumnsComboBox.Items)
            {
                if (item.Tag?.ToString() == UserSettingsClass.GroupColumns.ToString())
                {
                    GroupColumnsComboBox.SelectedItem = item;
                    break;
                }
            }
            if (GroupColumnsComboBox.SelectedItem == null)
            {
                GroupColumnsComboBox.SelectedIndex = 0;
            }
            }
            finally
            {
                // try/finally: a throw while populating used to leave the flag latched, after
                // which every setting control was silently dead (handlers all return early).
                _settingsInitializing = false;
            }

            // Make sure to unsubscribe from the event handlers after
            if (!_unloadedHooksAttached)
            {
                _unloadedHooksAttached = true;
                ScaleSlider.Unloaded += (s, e) => ScaleSlider.ValueChanged -= ScaleSlider_ValueChanged;
                FontScaleSlider.Unloaded += (s, e) => FontScaleSlider.ValueChanged -= FontScaleSlider_ValueChanged;
                AutoBackupToggleSwitch.Unloaded += (s, e) => AutoBackupToggleSwitch.Toggled -= AutoBackupToggleSwitch_Toggled;
                BackupIntervalNumberBox.Unloaded += (s, e) => BackupIntervalNumberBox.ValueChanged -= BackupIntervalNumberBox_ValueChanged;
                BackupIntervalUnitComboBox.Unloaded += (s, e) => BackupIntervalUnitComboBox.SelectionChanged -= BackupIntervalUnitComboBox_SelectionChanged;
                BackupMaxCountNumberBox.Unloaded += (s, e) => BackupMaxCountNumberBox.ValueChanged -= BackupMaxCountNumberBox_ValueChanged;
            }
            FullscreenToggleSwitch.Unloaded += (s, e) => FullscreenToggleSwitch.Toggled -= FullscreenToggleSwitch_Toggled;
            KeyComboControl.Unloaded += (s, e) => KeyComboControl.OnNewKeyboardShortcutRegistered -= KeyComboControl_OnNewKeyboardShortcutRegistered;
            RunOnStartupToggleSwitch.Unloaded += (s, e) => RunOnStartupToggleSwitch.Toggled -= RunOnStartupToggleSwitch_Toggled;
            // EXCLUSIVITY-SWITCH FIX (user: toggling Taskbar on sometimes left BOTH switches
            // on): the minimise switches live INSIDE the SettingsExpander — collapsing or
            // recycling the expander raises Unloaded, and the old Unloaded lines DETACHED
            // their Toggled handlers; after re-expanding nothing re-attached them, so
            // toggles silently did nothing. These three handlers are lifetime-scoped to the
            // window now and are NEVER detached.
            CloseBehaviourComboBox.Unloaded += (s, e) => CloseBehaviourComboBox.SelectionChanged -= CloseBehaviourComboBox_SelectionChanged;
            ShowExtensionsToggleSwitch.Unloaded += (s, e) => ShowExtensionsToggleSwitch.Toggled -= ShowExtensionsToggleSwitch_Toggled;
            DoubleClickToggleSwitch.Unloaded += (s, e) => DoubleClickToggleSwitch.Toggled -= DoubleClickToggleSwitch_Toggled;
        }

        /// <summary>
        /// Fallback mouse-wheel scrolling for the settings list (user: no scroll available when
        /// Settings opens). When the ScrollViewer's built-in wheel handling works it marks the
        /// event handled and this never runs; when the host swallows it (observed in WinUI 3
        /// floating windows) we scroll manually via ChangeView.
        /// SMOOTHNESS FIX (user: wheel scrolling while Settings is open felt jerky/slow
        /// compared with the main window): scroll 3 notches per wheel click like Windows
        /// default (120 raw delta = 1 notch = 3 x 48px) and pass disableAnimation=false so
        /// ChangeView animates to the target offset instead of snapping.
        /// </summary>
        private void SettingsScrollViewer_PointerWheelChanged(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                double delta = e.GetCurrentPoint(SettingsScrollViewer).Properties.MouseWheelDelta;
                // Windows convention: one wheel notch = 3 lines; with a ~16px line this is 48px.
                double distance = (delta / 120.0) * 48.0 * 3.0;
                double target = Math.Max(0, Math.Min(
                    SettingsScrollViewer.ScrollableHeight,
                    SettingsScrollViewer.VerticalOffset - distance));
                SettingsScrollViewer.ChangeView(null, target, null, false);
                e.Handled = true;
            }
            catch { }
        }

        // ================= CENTER ON MAIN WINDOW (user request) =================
        // Settings must open in the CENTRE of the main LauncherX window — Windows' default
        // placement can cascade the window far from (or outside) the main one. The main
        // window's Win32 rect is used so a maximised main window centres the dialog on the
        // whole monitor area it covers. The result is clamped so Settings can never open
        // with its left/top edge OUTSIDE the main window even when it is larger than it.

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct CenterRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out CenterRect lpRect);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern int GetDpiForWindow(IntPtr hwnd);

        private void CenterOnMainWindow()
        {
            try
            {
                MainWindow main = App.MainWindow;
                if (main == null) return;
                IntPtr mainHwnd = WinRT.Interop.WindowNative.GetWindowHandle(main);
                IntPtr thisHwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                if (!GetWindowRect(mainHwnd, out CenterRect mainRect) ||
                    !GetWindowRect(thisHwnd, out CenterRect thisRect))
                {
                    return;
                }
                int mainW = mainRect.Right - mainRect.Left;
                int mainH = mainRect.Bottom - mainRect.Top;
                int thisW = thisRect.Right - thisRect.Left;
                int thisH = thisRect.Bottom - thisRect.Top;
                // DOCKED TO THE RIGHT EDGE (user: "I want to SEE the slider result live on the
                // UI like the corner-radius slider"): a centred Settings window covered the
                // whole grid, so live changes were invisible until Settings was closed. Sit on
                // the right side of the main window instead, leaving the left part of the grid
                // on screen while the sliders are dragged. Narrow main windows keep the old
                // centred placement.
                int y = mainRect.Top + Math.Max(0, (mainH - thisH) / 2);
                int x;
                if (mainW > thisW + 360)
                {
                    x = mainRect.Right - thisW - 24;
                }
                else
                {
                    x = mainRect.Left + Math.Max(0, (mainW - thisW) / 2);
                }
                this.AppWindow.Move(new Windows.Graphics.PointInt32(x, y));
            }
            catch { }
        }

        private void ScaleSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            // IGNORE the initialisation tick (user: opening Settings made the standalone items
            // and group names shrink until Settings closed — setting slider.Value during init
            // fired this handler, which stomped the layout-computed tile sizes back to
            // GridScale; closing Settings re-ran ApplyFromSettings and restored them).
            if (_settingsInitializing)
            {
                return;
            }

            // Update UserSettingsClass
            UserSettingsClass.GridScale = Math.Round(ScaleSlider.Value, 2);
            ScaleValue.Text = UserSettingsClass.GridScale.ToString("0.00");
            UserSettingsClass.WriteSettingsFile();

            // Apply the scale live. Setting tile.Size alone only resized the standalone tiles:
            // the folder cards ignore Size (their geometry comes from the layout engine) and the
            // next layout pass reset the tiles, so the slider looked broken for folders. Re-run
            // the layout engine, which now multiplies its cells by GridScale and re-sizes every
            // card AND every folder (whose preview is rebuilt from the new geometry).
            try
            {
                App.MainWindow.LayoutGroupBoxes(UserSettingsClass.GroupColumns);
            }
            catch { }
        }

        private void FontScaleSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            // Ignore the initialisation tick (Container_Loaded sets .Value programmatically).
            if (_settingsInitializing)
            {
                return;
            }

            // Update UserSettingsClass + persist
            UserSettingsClass.FontScaleMultiplier = Math.Round(FontScaleSlider.Value, 2);
            FontScaleValue.Text = UserSettingsClass.FontScaleMultiplier.ToString("0.00");
            UserSettingsClass.WriteSettingsFile();

            // Live re-apply: fonts derive from card size × ratio, and the card geometry did not
            // change — so refresh the fonts directly on every card and tile.
            try
            {
                if (App.MainWindow == null)
                {
                    return;
                }
                foreach (object item in App.MainWindow.ItemsGridView.Items)
                {
                    if (item is LauncherXWinUI.Controls.GridViewItems.GridViewTile tile)
                    {
                        tile.RefreshFont();
                    }
                    else if (item is LauncherXWinUI.Controls.GridViewItems.GridViewTileGroup group)
                    {
                        group.RefreshFont();
                    }
                }
            }
            catch { }
        }

        private void FullscreenToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            // Update UserSettingsClass
            UserSettingsClass.UseFullscreen = FullscreenToggleSwitch.IsOn;
            UserSettingsClass.WriteSettingsFile();

            // APPLY LIVE (user: "no way out of fullscreen mode"): switching the toggle used to
            // only take effect on the next launch, so a broken fullscreen left no way back from
            // inside the app. The main window now re-applies its window mode immediately.
            try { App.MainWindow?.ApplyWindowMode(UserSettingsClass.UseFullscreen); } catch { }
        }

        // DEBOUNCE (user: the corner-radius slider thumb jumped left/right while dragging):
        // the old handler wrote the settings file + restyled EVERY group + rebuilt the
        // container style on EVERY tick of the drag — the synchronous disk I/O stalled the UI
        // thread and the thumb appeared to fight the pointer. Live-apply is deferred to a
        // 250ms quiet period instead.
        private Microsoft.UI.Xaml.DispatcherTimer _cornerRadiusApplyTimer;

        private void GroupCornerRadiusSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            // SCROLL-RESET FIX (user: merely OPENING Settings scrolled the main grid to the
            // top): Container_Loaded sets this slider's Value programmatically and this
            // handler ran WITHOUT the _settingsInitializing guard, scheduling the debounced
            // apply — which rebuilds ItemContainerStyle and resets the grid's scroll. Ignore
            // the initialisation tick exactly like the other handlers.
            if (_settingsInitializing)
            {
                // Still mirror the number into the label during init.
                double initRadius = Math.Max(0, Math.Round(e.NewValue));
                if (GroupCornerRadiusValue != null)
                {
                    GroupCornerRadiusValue.Text = ((int)initRadius).ToString();
                }
                return;
            }

            double radius = Math.Max(0, Math.Round(e.NewValue));
            UserSettingsClass.GroupCornerRadius = radius;
            if (GroupCornerRadiusValue != null)
            {
                GroupCornerRadiusValue.Text = ((int)radius).ToString();
            }

            if (_cornerRadiusApplyTimer == null)
            {
                _cornerRadiusApplyTimer = new Microsoft.UI.Xaml.DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(250)
                };
                _cornerRadiusApplyTimer.Tick += (s, eTick) =>
                {
                    _cornerRadiusApplyTimer.Stop();
                    try
                    {
                        UserSettingsClass.WriteSettingsFile();

                        // Apply the new radius live to any already-loaded groups (user requests #2 and #8)
                        foreach (object item in App.MainWindow.ItemsGridView.Items)
                        {
                            if (item is GridViewTileGroup group)
                            {
                                group.SetCornerRadius(UserSettingsClass.GroupCornerRadius);
                            }
                            // The tiles' hover halo follows the group corner radius as well
                            else if (item is GridViewTile tile)
                            {
                                tile.SetHoverHaloRadius(UserSettingsClass.GroupCornerRadius);
                            }
                        }
                        // Keep the hover halo (GridViewItem container) rounded to match (user request #4)
                        App.MainWindow.ApplyContainerCornerRadius();
                    }
                    catch { }
                };
            }
            _cornerRadiusApplyTimer.Stop();
            _cornerRadiusApplyTimer.Start();
        }

        private void FontFamilyComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_settingsInitializing)
            {
                return;
            }
            if (FontFamilyComboBox.SelectedItem is ComboBoxItem item && item.Tag != null)
            {
                UserSettingsClass.AppFontFamily = item.Tag.ToString();
                UserSettingsClass.WriteSettingsFile();

                // LIVE APPLY (user: the font seemed to never apply and the combo reset to the
                // default — the handler was never attached at all). Apply the typography
                // resources immediately instead of waiting for the settings window to close.
                try { App.MainWindow?.ApplyAppFont(); } catch { }

                // LIVE PREVIEW in THIS window too: ApplyAppFont only walks the main window's
                // tree, so mirror the local-value pass here for the Settings UI itself.
                try
                {
                    LauncherXWinUI.Classes.FontApplier.ApplyToTree(
                        this.Content, LauncherXWinUI.Classes.FontApplier.ResolveAppFont());
                }
                catch { }
            }
        }

        private void GroupColumnsComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // IGNORE events fired while the combo is being initialized programmatically —
            // otherwise opening Settings could overwrite the saved column count with the
            // default first item and silently change the grid layout.
            if (_settingsInitializing)
            {
                return;
            }
            if (GroupColumnsComboBox.SelectedItem is ComboBoxItem item && item.Tag != null)
            {
                if (int.TryParse(item.Tag.ToString(), out int cols))
                {
                    UserSettingsClass.GroupColumns = cols;
                    UserSettingsClass.WriteSettingsFile();

                    // COMBO DOUBLE-CLICK FIX (user: after several selections the dropdown needs
                    // two clicks): LayoutGroupBoxes + file IO run synchronously inside this
                    // handler while the popup is closing, and the next click gets swallowed.
                    // Defer the heavy work one dispatcher tick so the popup closes cleanly.
                    var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                    dq?.TryEnqueue(() =>
                    {
                        try
                        {
                            App.MainWindow.LayoutGroupBoxes(cols);
                        }
                        catch { }
                    });
                }
            }
        }

        private void KeyComboControl_OnNewKeyboardShortcutRegistered(object sender, EventArgs e)
        {
            // Update UserSettingsClass
            UserSettingsClass.ActivationShortcut = KeyComboControl.KeyCombo;
            UserSettingsClass.WriteSettingsFile();
        }

        private void RunOnStartupToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            // Update UserSettingsClass
            UserSettingsClass.RunOnStartup = RunOnStartupToggleSwitch.IsOn;
            UserSettingsClass.WriteSettingsFile();
        }
        // MINIMISE-ON-LAUNCH SWITCHES (user request): Taskbar / System tray are MUTUALLY
        // EXCLUSIVE destinations. The handlers below are deliberately GUARD-FREE and
        // CONVERGING: every state change re-asserts the invariant "never both on", so any
        // interleaving — user clicks, programmatic flips, or a stale settings file — always
        // ends in a consistent state (the old guard-gated version could leave both on).

        private void MinimiseToTaskbarToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            bool on = MinimiseToTaskbarToggleSwitch.IsOn;
            UserSettingsClass.MinimiseOnItemLaunch = on;
            if (on && MinimiseToSystemTrayToggleSwitch.IsOn)
            {
                // Programmatic flip normally fires the tray handler, which writes its own
                // static and saves. The static is ALSO written here (belt and braces) so the
                // invariant holds even if the other switch's handler is momentarily detached.
                MinimiseToSystemTrayToggleSwitch.IsOn = false;
                UserSettingsClass.MinimiseToTrayOnItemLaunch = false;
            }
            UserSettingsClass.WriteSettingsFile();
        }

        private void MinimiseToSystemTrayToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            bool on = MinimiseToSystemTrayToggleSwitch.IsOn;
            UserSettingsClass.MinimiseToTrayOnItemLaunch = on;
            if (on && MinimiseToTaskbarToggleSwitch.IsOn)
            {
                MinimiseToTaskbarToggleSwitch.IsOn = false;
                UserSettingsClass.MinimiseOnItemLaunch = false;
            }
            UserSettingsClass.WriteSettingsFile();
        }

        private void CloseGroupCardOnLaunchToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            UserSettingsClass.CloseGroupCardBeforeMinimise = CloseGroupCardOnLaunchToggleSwitch.IsOn;
            UserSettingsClass.WriteSettingsFile();
        }

        private void CloseBehaviourComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // Index 0 = tray, Index 1 = exit
            UserSettingsClass.CloseBehaviour = CloseBehaviourComboBox.SelectedIndex == 1 ? "Exit" : "Tray";
            UserSettingsClass.WriteSettingsFile();
        }

        private void ShowExtensionsToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            UserSettingsClass.ShowFileExtensions = ShowExtensionsToggleSwitch.IsOn;
            UserSettingsClass.WriteSettingsFile();
            // Re-evaluate every visible tile's label NOW (user: the setting "didn't apply" because
            // tiles only re-read GetDisplayName when they were recreated).
            App.MainWindow?.RefreshTileDisplayNames();
        }

        private void DoubleClickToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            UserSettingsClass.OpenOnDoubleClick = DoubleClickToggleSwitch.IsOn;
            UserSettingsClass.WriteSettingsFile();
        }

        private async void RecacheIconsBtn_Click(object sender, RoutedEventArgs e)
        {
            // Clear the on-disk icon cache so icons are re-extracted (Issue #33/2 re-cache option).
            IconHelpers.ClearIconCache();

            ContentDialog dialog = new ContentDialog
            {
                XamlRoot = Container.XamlRoot,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                Title = "Icon cache cleared",
                PrimaryButtonText = "OK",
                DefaultButton = ContentDialogButton.Primary,
                Content = "Icons will be rebuilt automatically. Restart LauncherX (or reopen the window) to see refreshed icons."
            };
            await dialog.ShowAsync();
        }

        // BACKUP LOCATION (Issue #33/7)

        private void UpdateBackupLocationText()
        {
            // Always show the REAL path backups are written to (user request) — placed UNDER
            // the card's description text.
            string path = UserSettingsClass.GetEffectiveBackupDir();
            BackupLocationPathTextBlock.Text = path;
            BackupLocationPathToolTip.Text = path;
        }

        private void ChooseBackupLocationBtn_Click(object sender, RoutedEventArgs e)
        {
            System.Windows.Forms.FolderBrowserDialog folderDialog = new System.Windows.Forms.FolderBrowserDialog();
            folderDialog.Description = "Choose a folder to store LauncherX backups";
            if (folderDialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                if (UserSettingsClass.IsBackupLocationInsideAppData(folderDialog.SelectedPath))
                {
                    // A backup folder inside LauncherX's own data directory makes the backup
                    // zip archive itself while it is still being written (self-inclusion), and
                    // restoring it can overwrite live data. Refuse and keep the old location.
                    _ = ShowBackupLocationInvalidDialogAsync();
                    return;
                }
                UserSettingsClass.BackupLocation = folderDialog.SelectedPath;
                UserSettingsClass.WriteSettingsFile();
                UpdateBackupLocationText();
            }
        }

        private async Task ShowBackupLocationInvalidDialogAsync()
        {
            try
            {
                ContentDialog dialog = new ContentDialog
                {
                    XamlRoot = Container.XamlRoot,
                    Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                    Title = "Choose another folder",
                    PrimaryButtonText = "OK",
                    DefaultButton = ContentDialogButton.Primary,
                    Content = "A backup folder cannot be inside LauncherX's own settings or data folder (" + UserSettingsClass.SettingsDir + ")."
                };
                await dialog.ShowAsync();
            }
            catch { }
        }

        private void ResetBackupLocationBtn_Click(object sender, RoutedEventArgs e)
        {
            UserSettingsClass.BackupLocation = "";
            UserSettingsClass.WriteSettingsFile();
            UpdateBackupLocationText();
        }

        private void OpenBackupLocationBtn_Click(object sender, RoutedEventArgs e)
        {
            // OPEN LOCATION (user request): open the folder backups are actually written to
            // (the custom location, or the default app-data folder) in Windows Explorer.
            try
            {
                string path = UserSettingsClass.GetEffectiveBackupDir();
                if (string.IsNullOrWhiteSpace(path)) return;
                if (!System.IO.Directory.Exists(path))
                {
                    System.IO.Directory.CreateDirectory(path);
                }
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "\"" + path + "\"",
                    UseShellExecute = true
                });
            }
            catch { }
        }

        // SEARCH RESULT SORT ORDER (Issue #33/4)

        // SEARCH RESULT ORDER (rework): the old ListView used CanReorderItems on the raw
        // Items collection; the drag never produced a persisted change (settings file kept the
        // default order and the search results never followed the visible list). The list is
        // now bound to an ObservableCollection and reordering is handled explicitly from
        // DragItemsStarting / DragOver / Drop, so the move is deterministic and every change
        // rewrites UserSettingsClass.SearchSortOrder.
        private System.Collections.ObjectModel.ObservableCollection<string> _searchSortItems;
        private string _searchSortDragging;

        private void PopulateSearchSortList()
        {
            if (_searchSortItems != null)
            {
                _searchSortItems.CollectionChanged -= SearchSortItems_CollectionChanged;
            }
            _searchSortItems = new System.Collections.ObjectModel.ObservableCollection<string>();
            foreach (string category in UserSettingsClass.SearchSortOrder)
            {
                _searchSortItems.Add(CategoryDisplayName(category));
            }
            _searchSortItems.CollectionChanged += SearchSortItems_CollectionChanged;
            SearchSortListView.ItemsSource = _searchSortItems;
        }

        private void SearchSortItems_CollectionChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            // Only a MOVE is a reorder — the initial fill raises Add events.
            if (e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Move) return;
            PersistSearchSortOrder();
        }

        private void PersistSearchSortOrder()
        {
            if (_searchSortItems == null) return;
            List<string> newOrder = new List<string>();
            foreach (string display in _searchSortItems)
            {
                newOrder.Add(CategoryFromDisplayName(display));
            }
            if (newOrder.Count != 3) return;
            if (string.Join(",", newOrder) == string.Join(",", UserSettingsClass.SearchSortOrder)) return;
            UserSettingsClass.SearchSortOrder = newOrder;
            UserSettingsClass.WriteSettingsFile();
            try { DiagnosticsLog.Write("searchSortOrder: " + string.Join(" > ", newOrder)); } catch { }
        }

        private void SearchSortListView_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
        {
            try
            {
                _searchSortDragging = e.Items.Count > 0 ? e.Items[0] as string : null;
                e.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
            }
            catch { }
        }

        private void SearchSortListView_DragOver(object sender, DragEventArgs e)
        {
            try
            {
                e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
                if (e.DragUIOverride != null)
                {
                    e.DragUIOverride.IsCaptionVisible = false;
                    e.DragUIOverride.IsGlyphVisible = false;
                }
            }
            catch { }
            e.Handled = true;
        }

        private void SearchSortListView_Drop(object sender, DragEventArgs e)
        {
            try
            {
                if (_searchSortItems == null || string.IsNullOrEmpty(_searchSortDragging)) return;
                int from = _searchSortItems.IndexOf(_searchSortDragging);
                if (from < 0) return;

                // Which row is under the pointer? (Bounds of each realized container, in the
                // ListView's own coordinate space — no hit-test helper needed.)
                Windows.Foundation.Point pt = e.GetPosition(SearchSortListView);
                int to = -1;
                for (int i = 0; i < _searchSortItems.Count; i++)
                {
                    if (SearchSortListView.ContainerFromIndex(i) is ListViewItem container)
                    {
                        Windows.Foundation.Rect bounds = container.TransformToVisual(SearchSortListView)
                            .TransformBounds(new Windows.Foundation.Rect(0, 0, container.ActualWidth, container.ActualHeight));
                        if (pt.Y < bounds.Bottom || i == _searchSortItems.Count - 1)
                        {
                            to = i;
                            break;
                        }
                    }
                }
                if (to < 0) to = _searchSortItems.Count - 1;
                if (to != from)
                {
                    _searchSortItems.Move(from, to);
                }
            }
            catch { }
            finally
            {
                _searchSortDragging = null;
                e.Handled = true;
            }
        }

        private static string CategoryDisplayName(string category)
        {
            switch (category)
            {
                case "Folders": return "\U0001F4C1  Folders";
                case "Apps": return "\u2699  Apps";
                case "Links": return "\U0001F517  Links";
                default: return category;
            }
        }

        private static string CategoryFromDisplayName(string display)
        {
            if (display.Contains("Folders")) return "Folders";
            if (display.Contains("Apps")) return "Apps";
            if (display.Contains("Links")) return "Links";
            return display;
        }

        private void AutoBackupToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            UserSettingsClass.AutoBackupEnabled = AutoBackupToggleSwitch.IsOn;
            UserSettingsClass.WriteSettingsFile();
            // Reconfigure the backup timer to reflect the change
            AutoBackupClass.Configure();
            BackupIntervalHint.Text = BuildBackupScheduleHint();
        }

        // ---- Backup interval: CUSTOM "every N <unit>" (user request #9) ----
        // The unit ComboBox tags carry the MINUTES of one unit (hour=60, day=1440, week=10080);
        // the NumberBox carries N. The stored setting stays AutoBackupIntervalMinutes.

        /// <summary>
        /// Splits a stored minutes value into (number, unit index) for the two controls.
        /// Prefers the largest unit that divides the value evenly (weeks → days → hours →
        /// minutes — user request: minute(s) is now a selectable unit).
        /// </summary>
        private static (int number, int unitIndex) SplitIntervalMinutes(double minutes)
        {
            if (minutes <= 0)
            {
                minutes = UserSettingsClass.AutoBackupIntervalHours * 60.0;
            }
            if (minutes < 1) minutes = 1;

            int minutesInt = (int)System.Math.Round(minutes);
            int[] units = { 10080, 1440, 60, 1 }; // weeks, days, hours, minutes — largest first
            for (int u = 0; u < units.Length; u++)
            {
                if (minutesInt % units[u] == 0)
                {
                    // ComboBox order: minute(0), hour(1), day(2), week(3)
                    return (minutesInt / units[u], 3 - u);
                }
            }
            // Not an exact multiple — fall back to raw minutes.
            return (minutesInt, 0);
        }

        private static double CombineIntervalMinutes(int number, int unitIndex)
        {
            int[] units = { 1, 60, 1440, 10080 }; // minute, hour, day, week (ComboBox order)
            if (unitIndex < 0 || unitIndex >= units.Length) unitIndex = 2;
            if (number < 1) number = 1;
            return number * units[unitIndex];
        }

        private void BackupIntervalNumberBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        {
            if (_settingsInitializing || double.IsNaN(sender.Value))
            {
                return;
            }
            int number = System.Math.Max(1, (int)sender.Value);
            int unit = BackupIntervalUnitComboBox?.SelectedIndex ?? 1;
            UserSettingsClass.AutoBackupIntervalMinutes = CombineIntervalMinutes(number, unit);
            UserSettingsClass.WriteSettingsFile();
            AutoBackupClass.Configure();
            BackupIntervalHint.Text = BuildBackupScheduleHint();
        }

        /// <summary>
        /// FOCUS RELEASE FIX (user request #3: after typing in the backup-interval box,
        /// clicking outside did not drop the focus — WinUI NumberBox/TextBox inside a
        /// SettingsCard keeps focus because the surroundings are not focus-taking).
        /// Any pointer press on the window body (outside the box) clears the focus.
        /// </summary>
        public void SettingsRoot_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                if (e.OriginalSource is DependencyObject source &&
                    (IsDescendantOf(source, BackupIntervalNumberBox) || IsInsideTextInput(source)))
                {
                    return; // press inside that box — keep its focus/caret
                }
                if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(this.Content.XamlRoot) is TextBox or NumberBox)
                {
                    // Move focus to the scroll root so the box loses the caret.
                    SettingsScrollViewer.Focus(FocusState.Programmatic);
                }
            }
            catch { }
        }

        /// <summary>
        /// TRUE when the node is a TextBox/NumberBox or sits inside one (NumberBox hosts an
        /// inner TextBox). Used so a pointer press in ANY text/number input keeps its caret;
        /// previously only BackupIntervalNumberBox was exempt and clicking into
        /// BackupMaxCountNumberBox stole focus away on every click.
        /// </summary>
        private static bool IsInsideTextInput(DependencyObject node)
        {
            try
            {
                while (node != null)
                {
                    if (node is TextBox || node is NumberBox) return true;
                    node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node);
                }
            }
            catch { }
            return false;
        }

        private static bool IsDescendantOf(DependencyObject node, DependencyObject ancestor)
        {
            try
            {
                while (node != null)
                {
                    if (ReferenceEquals(node, ancestor)) return true;
                    node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node);
                }
            }
            catch { }
            return false;
        }

        private void BackupIntervalUnitComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_settingsInitializing)
            {
                return;
            }
            int number = (int)(BackupIntervalNumberBox?.Value ?? 1);
            UserSettingsClass.AutoBackupIntervalMinutes = CombineIntervalMinutes(number, BackupIntervalUnitComboBox.SelectedIndex);
            UserSettingsClass.WriteSettingsFile();
            AutoBackupClass.Configure();
            BackupIntervalHint.Text = BuildBackupScheduleHint();
        }

        /// <summary>
        /// One-line schedule summary shown under the interval selector: what the last backup
        /// produced, when it ran, and when the next one is due (requires auto-backup enabled).
        /// </summary>
        private string BuildBackupScheduleHint()
        {
            try
            {
                if (!UserSettingsClass.AutoBackupEnabled)
                {
                    return "Automatic backup is off.";
                }
                string when;
                DateTime last = UserSettingsClass.LastBackupUtc;
                if (last == DateTime.MinValue)
                {
                    when = "no backup has run yet";
                }
                else
                {
                    double mins = (DateTime.UtcNow - last).TotalMinutes;
                    if (mins < 1) { when = "last backup: just now"; }
                    else if (mins < 60) { when = "last backup: " + (int)mins + " min ago"; }
                    else if (mins < 1440) { when = "last backup: " + (int)(mins / 60) + " h ago"; }
                    else { when = "last backup: " + (int)(mins / 1440) + " d ago"; }
                }

                // Friendly "every N unit" phrasing matching the two controls.
                string cadence;
                int number = (int)(BackupIntervalNumberBox?.Value ?? 1);
                string unit = BackupIntervalUnitComboBox?.SelectedIndex switch
                {
                    0 => number == 1 ? "minute" : "minutes",
                    1 => number == 1 ? "hour" : "hours",
                    2 => number == 1 ? "day" : "days",
                    _ => number == 1 ? "week" : "weeks"
                };
                cadence = "every " + number + " " + unit;

                return "Runs " + cadence + " \u2022 " + when + ".";
            }
            catch { return ""; }
        }

        private void BackupMaxCountNumberBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
        {
            if (double.IsNaN(sender.Value))
            {
                return;
            }
            UserSettingsClass.AutoBackupMaxCount = (int)sender.Value;
            UserSettingsClass.WriteSettingsFile();
        }

        private async void BackupNowBtn_Click(object sender, RoutedEventArgs e)
        {
            BackupNowBtn.IsEnabled = false;
            BackupProgressRing.IsActive = true;
            BackupSuccessInfoBar.IsOpen = false;
            BackupFailInfoBar.IsOpen = false;

            try
            {
                // Persist current settings and the LIVE items, then wait for the background
                // item writes to land on disk — otherwise the zip could capture stale data
                // or race the tab-save writes (root cause of the old "Backup failed").
                UserSettingsClass.WriteSettingsFile();
                await App.MainWindow?.SaveItems();
                UserSettingsClass.FlushPendingTabSaves();

                string result = await Task.Run(() => UserSettingsClass.CreateBackup());

                if (result != null)
                {
                    BackupSuccessInfoBar.Message = "A backup was successfully created at: " + result;
                    BackupSuccessInfoBar.IsOpen = true;
                }
                else
                {
                    BackupFailInfoBar.IsOpen = true;
                }
            }
            finally
            {
                BackupProgressRing.IsActive = false;
                BackupNowBtn.IsEnabled = true;
            }
        }

        /// <summary>
        /// Unified restore/import: picks a LauncherX archive zip (an automatic backup OR an
        /// exported data file — same format), validates and restores it via
        /// UserSettingsClass.RestoreBackup(), then refreshes both windows' UI state.
        /// </summary>
        private async void RestoreBackupBtn_Click(object sender, RoutedEventArgs e)
        {
            BackupProgressRing.IsActive = true;
            RestoreSuccessInfoBar.IsOpen = false;
            RestoreFailInfoBar.IsOpen = false;

            // Let the user pick a backup/export zip. Default to the Backups directory.
            System.Windows.Forms.OpenFileDialog openFileDialog = new System.Windows.Forms.OpenFileDialog();
            openFileDialog.Filter = "ZIP Files (.ZIP)|*.zip";
            string restoreStartDir = UserSettingsClass.GetEffectiveBackupDir();
            if (Directory.Exists(restoreStartDir))
            {
                openFileDialog.InitialDirectory = restoreStartDir;
            }

            if (openFileDialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                string backupPath = openFileDialog.FileName;
                bool success = await Task.Run(() => UserSettingsClass.RestoreBackup(backupPath));

                if (success)
                {
                    // Refresh settings UI and reload the MainWindow items
                    UserSettingsClass.TryReadSettingsFile();
                    Container_Loaded(Container, null);
                    App.MainWindow?.Container_Loaded(App.MainWindow, null);
                    AutoBackupClass.Configure();

                    RestoreSuccessInfoBar.IsOpen = true;
                }
                else
                {
                    RestoreFailInfoBar.IsOpen = true;
                }
            }

            BackupProgressRing.IsActive = false;
        }


        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            // Close Window
            this.Close();
        }

        private async void CheckUpdatesBtn_Click(object sender, RoutedEventArgs e)
        {
            // Show infobars and progress ring depending on whether updates are available or not
            CheckUpdatesProgressRing.IsActive = true;

            // Close all InfoBars first
            UpdateInfoBar.IsOpen = false;
            UpdateFailInfoBar.IsOpen = false;
            NoUpdateInfoBar.IsOpen = false;

            bool? isUpdateAvailable = await UpdatesClass.IsUpdateAvailable();
            if (isUpdateAvailable == true)
            {
                UpdateInfoBar.IsOpen = true;
            }
            else if (isUpdateAvailable == false)
            {
                NoUpdateInfoBar.IsOpen = true;
            }
            else
            {
                UpdateFailInfoBar.IsOpen = true;
            }

            CheckUpdatesProgressRing.IsActive = false;
        }

        private void GetUpdateBtn_Click(object sender, RoutedEventArgs e)
        {
            // Navigate to GitHub releases page and exit application
            Process.Start(new ProcessStartInfo { FileName = "https://github.com/Apollo199999999/LauncherX/releases", UseShellExecute = true});
            App.ExitApplication();
        }
    }
}
