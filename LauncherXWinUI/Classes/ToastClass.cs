using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.Collections.Generic;
using WinUIEx;

namespace LauncherXWinUI.Classes
{
    /// <summary>
    /// LIGHTWEIGHT IN-APP TOASTS (replaces the modal "OK" dialogs — user request: nicer,
    /// non-blocking feedback with an inline UNDO button).
    ///
    /// Toasts slide up from the bottom-centre of the main window, auto-dismiss after a few
    /// seconds (hover pauses the timer), stack gracefully (max 3 visible), and support one
    /// action button (e.g. "Undo") plus an optional accent icon and severity colour.
    /// </summary>
    public static class ToastClass
    {
        private class ToastEntry
        {
            public Border Card;
            public DispatcherQueueTimer Timer;
        }

        private static readonly StackPanel _host = CreateHost();
        private static readonly List<ToastEntry> _active = new List<ToastEntry>();
        private const int MaxVisible = 3;
        private const int AutoDismissMs = 4500;

        /// <summary>Bottom-centre overlay panel that hosts the toast cards.</summary>
        private static StackPanel CreateHost()
        {
            return new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 28),
                Spacing = 8,
                IsHitTestVisible = true
            };
        }

        /// <summary>
        /// Installs the toast host into the window's content tree (call once from
        /// MainWindow's constructor — after InitializeComponent).
        /// </summary>
        public static void Install(WindowEx window)
        {
            try
            {
                if (_host.Parent != null) return;
                if ((window.Content as Grid) is Grid root)
                {
                    // Last child = topmost, above all content. IsHitTestVisible stays true
                    // on the host so the Undo button is clickable, but the host only covers
                    // its own compact area (bottom-centre) — it never blocks the window.
                    root.Children.Add(_host);
                }
            }
            catch { }
        }

        /// <summary>
        /// Shows a toast. Pass <paramref name="actionText"/> (e.g. "Undo") and
        /// <paramref name="onAction"/> to add an inline action button.
        /// </summary>
        public static void Show(string message, string actionText = null, Action onAction = null, bool isError = false)
        {
            try
            {
                if (_host.Parent == null) return;

                // Bound the stack: drop the oldest toast beyond MaxVisible.
                while (_active.Count >= MaxVisible)
                {
                    Dismiss(_active[0], animated: false);
                }

                Border card = new Border
                {
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(14, 10, 10, 10),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    // FROSTED CARD: solid enough to read on any background.
                    Background = new SolidColorBrush(GetCardColor()),
                    BorderBrush = new SolidColorBrush(GetStrokeColor(isError)),
                    BorderThickness = new Thickness(1)
                };

                StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };

                // Severity icon.
                FontIcon icon = new FontIcon
                {
                    Glyph = isError ? "\uEA39" : "\uE73E",
                    FontSize = 16,
                    Foreground = new SolidColorBrush(isError
                        ? Windows.UI.Color.FromArgb(0xFF, 0xE8, 0x5D, 0x5D)
                        : Windows.UI.Color.FromArgb(0xFF, 0x6C, 0xCB, 0x7F))
                };
                row.Children.Add(icon);

                TextBlock text = new TextBlock
                {
                    Text = message,
                    FontSize = 13,
                    VerticalAlignment = VerticalAlignment.Center,
                    MaxWidth = 360,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = new SolidColorBrush(GetTextColor())
                };
                row.Children.Add(text);

                // Inline action button (e.g. Undo).
                if (!string.IsNullOrEmpty(actionText) && onAction != null)
                {
                    Button actionBtn = new Button
                    {
                        Content = actionText,
                        Padding = new Thickness(14, 4, 14, 6),
                        MinHeight = 0,
                        FontSize = 13,
                        VerticalAlignment = VerticalAlignment.Center,
                        Style = Application.Current.Resources["AccentButtonStyle"] as Style
                    };
                    actionBtn.Click += (s, e) =>
                    {
                        try
                        {
                            ToastEntry entry = null;
                            foreach (ToastEntry te in _active)
                            {
                                if (ReferenceEquals(te.Card, card)) { entry = te; break; }
                            }
                            Dismiss(entry, animated: true);
                        }
                        catch { }
                        try { onAction(); } catch { }
                    };
                    row.Children.Add(actionBtn);
                }

                // Close (×) button.
                Button closeBtn = new Button
                {
                    Content = new FontIcon { Glyph = "\uE711", FontSize = 12 },
                    Padding = new Thickness(4),
                    MinWidth = 24,
                    MinHeight = 24,
                    Background = null,
                    BorderThickness = new Thickness(0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                closeBtn.Click += (s, e) =>
                {
                    ToastEntry entry = null;
                    foreach (ToastEntry te in _active)
                    {
                        if (ReferenceEquals(te.Card, card)) { entry = te; break; }
                    }
                    Dismiss(entry, animated: true);
                };
                row.Children.Add(closeBtn);

                card.Child = row;

                ToastEntry newEntry = new ToastEntry { Card = card };
                _active.Add(newEntry);

                // AUTO-DISMISS timer (hover pauses it).
                DispatcherQueueTimer timer = _host.DispatcherQueue.CreateTimer();
                timer.Interval = System.TimeSpan.FromMilliseconds(AutoDismissMs);
                timer.IsRepeating = false;
                timer.Tick += (s, e) => Dismiss(newEntry, animated: true);
                newEntry.Timer = timer;

                // Hover pauses the auto-dismiss; leave resumes it.
                card.PointerEntered += (s, e) => { try { timer.Stop(); } catch { } };
                card.PointerExited += (s, e) =>
                {
                    try
                    {
                        DispatcherQueueTimer restart = _host.DispatcherQueue.CreateTimer();
                        restart.Interval = System.TimeSpan.FromMilliseconds(2500);
                        restart.IsRepeating = false;
                        restart.Tick += (s2, e2) => Dismiss(newEntry, animated: true);
                        restart.Start();
                    }
                    catch { }
                };

                _host.Children.Add(card);

                // SLIDE-UP + FADE-IN entrance.
                card.Opacity = 0;
                card.RenderTransform = new TranslateTransform { Y = 24 };
                Storyboard sb = new Storyboard();
                DoubleAnimation fade = new DoubleAnimation
                {
                    From = 0.0,
                    To = 1.0,
                    Duration = new Duration(System.TimeSpan.FromMilliseconds(220)),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                Storyboard.SetTarget(fade, card);
                Storyboard.SetTargetProperty(fade, "Opacity");
                DoubleAnimation slide = new DoubleAnimation
                {
                    From = 24.0,
                    To = 0.0,
                    Duration = new Duration(System.TimeSpan.FromMilliseconds(260)),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                Storyboard.SetTarget(slide, card);
                Storyboard.SetTargetProperty(slide, "(UIElement.RenderTransform).(TranslateTransform.Y)");
                sb.Children.Add(fade);
                sb.Children.Add(slide);
                sb.Begin();

                timer.Start();
            }
            catch { }
        }

        /// <summary>Slides the toast down/out and removes it from the stack.</summary>
        private static void Dismiss(ToastEntry entry, bool animated)
        {
            if (entry == null) return;
            try
            {
                try { entry.Timer?.Stop(); } catch { }
                _active.Remove(entry);

                if (!animated || entry.Card == null)
                {
                    try { _host.Children.Remove(entry.Card); } catch { }
                    return;
                }

                Storyboard sb = new Storyboard();
                DoubleAnimation fade = new DoubleAnimation
                {
                    From = 1.0,
                    To = 0.0,
                    Duration = new Duration(System.TimeSpan.FromMilliseconds(180)),
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
                };
                Storyboard.SetTarget(fade, entry.Card);
                Storyboard.SetTargetProperty(fade, "Opacity");
                DoubleAnimation slide = new DoubleAnimation
                {
                    From = 0.0,
                    To = 20.0,
                    Duration = new Duration(System.TimeSpan.FromMilliseconds(180)),
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
                };
                Storyboard.SetTarget(slide, entry.Card);
                Storyboard.SetTargetProperty(slide, "(UIElement.RenderTransform).(TranslateTransform.Y)");
                sb.Children.Add(fade);
                sb.Children.Add(slide);
                sb.Completed += (s, e) =>
                {
                    try { _host.Children.Remove(entry.Card); } catch { }
                };
                sb.Begin();
            }
            catch
            {
                try { if (entry.Card != null) _host.Children.Remove(entry.Card); } catch { }
            }
        }

        private static Windows.UI.Color GetCardColor()
        {
            try
            {
                bool dark = Application.Current.RequestedTheme == ApplicationTheme.Dark;
                return dark
                    ? Windows.UI.Color.FromArgb(0xF2, 0x2C, 0x2C, 0x2C)
                    : Windows.UI.Color.FromArgb(0xFA, 0xFF, 0xFF, 0xFF);
            }
            catch
            {
                return Windows.UI.Color.FromArgb(0xF2, 0x2C, 0x2C, 0x2C);
            }
        }

        private static Windows.UI.Color GetStrokeColor(bool isError)
        {
            return isError
                ? Windows.UI.Color.FromArgb(0x66, 0xE8, 0x5D, 0x5D)
                : Windows.UI.Color.FromArgb(0x33, 0x80, 0x80, 0x80);
        }

        private static Windows.UI.Color GetTextColor()
        {
            try
            {
                bool dark = Application.Current.RequestedTheme == ApplicationTheme.Dark;
                return dark
                    ? Windows.UI.Color.FromArgb(0xFF, 0xF0, 0xF0, 0xF0)
                    : Windows.UI.Color.FromArgb(0xFF, 0x1A, 0x1A, 0x1A);
            }
            catch
            {
                return Windows.UI.Color.FromArgb(0xFF, 0xF0, 0xF0, 0xF0);
            }
        }
    }
}
