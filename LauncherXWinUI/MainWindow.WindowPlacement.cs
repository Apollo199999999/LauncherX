using System;
using System.IO;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Windows.Graphics;
using LauncherXWinUI.Classes;

namespace LauncherXWinUI
{
    /// <summary>
    /// Remember the main window's size, position and maximized state across restarts.
    ///
    /// WinUIEx's built-in FilePersistence (windowPlace.json) only wrote when the window was
    /// actually CLOSED — with "Close to tray" the window is hidden, so the file was never
    /// updated and every relaunch restored the same old bounds (user: "the window size from
    /// before closing is not remembered"). This keeps its own tiny state file that is written
    /// whenever the window settles, when it is hidden to the tray and when it really closes.
    /// </summary>
    public sealed partial class MainWindow : WinUIEx.WindowEx
    {
        private string WindowPlacementPath
        {
            get { return Path.Combine(UserSettingsClass.SettingsDir, "windowState.txt"); }
        }

        private bool _placementReady;
        private bool _placementObserverHooked;
        private DispatcherQueueTimer _placementSaveTimer;
        // Last bounds seen while the window was in the NORMAL state. Maximizing or minimizing
        // changes AppWindow.Size/Position too, so the restored (normal) rect has to be kept
        // separately; otherwise a maximized exit would be remembered as a full-screen size.
        private RectInt32 _lastNormalWindowRect;

        /// <summary>
        /// Restores the saved size/position and hooks the change observers. Called once from
        /// the constructor (before the window is activated, so there is no visible jump).
        /// </summary>
        private void RestoreWindowPlacement()
        {
            try
            {
                if (!_placementObserverHooked)
                {
                    _placementObserverHooked = true;
                    this.AppWindow.Changed += WindowPlacement_AppWindowChanged;
                }

                if (File.Exists(WindowPlacementPath))
                {
                    string[] parts = File.ReadAllText(WindowPlacementPath).Trim().Split(',');
                    if (parts.Length >= 5)
                    {
                        int x, y, w, h;
                        if (int.TryParse(parts[0], out x) && int.TryParse(parts[1], out y) &&
                            int.TryParse(parts[2], out w) && int.TryParse(parts[3], out h) &&
                            w >= 320 && h >= 240)
                        {
                            bool maximized = parts[4].Trim() == "1";

                            // Keep the window on a real display (monitor removed / resolution
                            // changed since the last run): clamp into the work area of the
                            // display the saved rect touches, and require the top-left area
                            // (where the title bar lives) to stay visible.
                            DisplayArea area = DisplayArea.GetFromRect(
                                new RectInt32(x, y, w, h), DisplayAreaFallback.Primary);
                            if (area != null)
                            {
                                RectInt32 wa = area.WorkArea;
                                if (w > wa.Width) w = wa.Width;
                                if (h > wa.Height) h = wa.Height;
                                if (x < wa.X) x = wa.X;
                                if (y < wa.Y) y = wa.Y;
                                if (x + w > wa.X + wa.Width) x = wa.X + wa.Width - w;
                                if (y + h > wa.Y + wa.Height) y = wa.Y + wa.Height - h;
                            }

                            RectInt32 rect = new RectInt32(x, y, w, h);
                            this.AppWindow.MoveAndResize(rect);
                            _lastNormalWindowRect = rect;

                            if (maximized && this.AppWindow.Presenter is OverlappedPresenter presenter)
                            {
                                presenter.Maximize();
                            }
                        }
                    }
                }
            }
            catch { }
            finally
            {
                _placementReady = true;
            }
        }

        private void WindowPlacement_AppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
        {
            try
            {
                if (!_placementReady) return;
                // Fullscreen uses a borderless presenter sized to the work area; that rect must
                // never become the remembered framed bounds (ApplyWindowMode restores
                // _normalBounds when fullscreen is left).
                if (_isFullscreenMode) return;
                if (sender.Presenter is not OverlappedPresenter presenter) return;

                if (presenter.State == OverlappedPresenterState.Restored)
                {
                    if (args.DidPositionChange || args.DidSizeChange)
                    {
                        PointInt32 pos = sender.Position;
                        global::Windows.Graphics.SizeInt32 size = sender.Size;
                        if (size.Width >= 200 && size.Height >= 150)
                        {
                            _lastNormalWindowRect = new RectInt32(pos.X, pos.Y, size.Width, size.Height);
                        }
                    }
                    ScheduleWindowPlacementSave();
                }
                else if (presenter.State == OverlappedPresenterState.Maximized && args.DidPresenterChange)
                {
                    // The restored size changed, not the placed one: only the maximized flag
                    // needs to be persisted.
                    ScheduleWindowPlacementSave();
                }
            }
            catch { }
        }

        private void ScheduleWindowPlacementSave()
        {
            try
            {
                if (_placementSaveTimer == null)
                {
                    _placementSaveTimer = DispatcherQueue.CreateTimer();
                    _placementSaveTimer.Interval = TimeSpan.FromMilliseconds(600);
                    _placementSaveTimer.IsRepeating = false;
                    _placementSaveTimer.Tick += (s, _) => SaveWindowPlacement();
                }
                _placementSaveTimer.Stop();
                _placementSaveTimer.Start();
            }
            catch { }
        }

        /// <summary>
        /// Writes the current placement immediately. Called when hiding to the tray and when
        /// the window really closes.
        /// </summary>
        private void SaveWindowPlacement()
        {
            try
            {
                if (!_placementReady) return;
                AppWindow appWindow = this.AppWindow;
                if (appWindow == null) return;

                bool maximized = false;
                if (appWindow.Presenter is OverlappedPresenter presenter)
                {
                    maximized = presenter.State == OverlappedPresenterState.Maximized;
                    if (!_isFullscreenMode && presenter.State == OverlappedPresenterState.Restored)
                    {
                        PointInt32 pos = appWindow.Position;
                        global::Windows.Graphics.SizeInt32 size = appWindow.Size;
                        if (size.Width >= 200 && size.Height >= 150)
                        {
                            _lastNormalWindowRect = new RectInt32(pos.X, pos.Y, size.Width, size.Height);
                        }
                    }
                }
                else if (_isFullscreenMode)
                {
                    return;
                }

                RectInt32 rect = _lastNormalWindowRect;
                if (rect.Width < 320 || rect.Height < 240)
                {
                    if (_isFullscreenMode && _normalBounds is RectInt32 nb)
                    {
                        rect = nb;
                    }
                    else
                    {
                        PointInt32 pos = appWindow.Position;
                        global::Windows.Graphics.SizeInt32 size = appWindow.Size;
                        rect = new RectInt32(pos.X, pos.Y, size.Width, size.Height);
                    }
                }
                if (rect.Width < 320 || rect.Height < 240) return;

                Directory.CreateDirectory(UserSettingsClass.SettingsDir);
                string path = WindowPlacementPath;
                string temp = path + ".tmp";
                File.WriteAllText(temp, rect.X + "," + rect.Y + "," + rect.Width + "," + rect.Height + "," + (maximized ? "1" : "0"));
                File.Move(temp, path, true);
            }
            catch { }
        }
    }
}
