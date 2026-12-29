using LauncherXWinUI.Classes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.Collections.Generic;
using WinUIEx;

namespace LauncherXWinUI
{
    /// <summary>
    /// Partial of MainWindow holding animation logic (user request #10).
    /// Split out of MainWindow.xaml.cs to keep that file manageable (user request #11).
    /// </summary>
    public sealed partial class MainWindow : WindowEx
    {
        /// <summary>
        /// Plays a short fade-in animation on the item grid so TAB SWITCHES and RELOADS feel
        /// smooth instead of popping in. (User request #10.)
        /// NOT called when the Settings window closes — re-fading an unchanged grid reads as a
        /// blink (user report), so ApplyFromSettings now calls RefreshLayoutQuietly instead.
        /// </summary>
        public void AnimateGridIn()
        {
            try
            {
                if (ItemsGridView == null) return;
                var sb = new Storyboard();
                var fade = new DoubleAnimation
                {
                    From = 0.0,
                    To = 1.0,
                    Duration = new Duration(System.TimeSpan.FromMilliseconds(280)),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                Storyboard.SetTarget(fade, ItemsGridView);
                Storyboard.SetTargetProperty(fade, "Opacity");
                sb.Children.Add(fade);
                ItemsGridView.Opacity = 0;
                sb.Begin();
            }
            catch { }
        }

        // SKELETON SHIMMER (beautification): ghost-card pulse inside the loading dialog.
        private Microsoft.UI.Dispatching.DispatcherQueueTimer _shimmerTimer;
        private List<Border> _shimmerCards = new List<Border>();

        public void StartLoadingShimmer()
        {
            try
            {
                if (LoadingShimmerHost == null) return;
                StopLoadingShimmer();
                _shimmerCards.Clear();
                LoadingShimmerHost.Children.Clear();

                for (int i = 0; i < 5; i++)
                {
                    Border ghost = new Border
                    {
                        Width = 72,
                        Height = 66,
                        CornerRadius = new CornerRadius(10),
                        Background = new SolidColorBrush(
                            Windows.UI.Color.FromArgb(40, 128, 128, 128))
                    };
                    LoadingShimmerHost.Children.Add(ghost);
                    _shimmerCards.Add(ghost);
                }

                if (_shimmerTimer == null)
                {
                    _shimmerTimer = DispatcherQueue.CreateTimer();
                    _shimmerTimer.Interval = System.TimeSpan.FromMilliseconds(40);
                    _shimmerTimer.IsRepeating = true;
                    _shimmerTimer.Tick += (s, e) =>
                    {
                        try
                        {
                            double t = (DateTime.UtcNow.TimeOfDay.TotalMilliseconds % 1400) / 1400.0;
                            for (int i = 0; i < _shimmerCards.Count; i++)
                            {
                                // Sine wave travelling across the cards.
                                double phase = (t + i * 0.18) % 1.0;
                                double pulse = 0.5 - 0.5 * Math.Cos(phase * 2 * Math.PI);
                                byte alpha = (byte)(30 + pulse * 70);
                                if (_shimmerCards[i].Background is SolidColorBrush brush)
                                {
                                    brush.Color = Windows.UI.Color.FromArgb(alpha, 128, 128, 128);
                                }
                            }
                        }
                        catch { }
                    };
                }
                _shimmerTimer.Start();
            }
            catch { }
        }

        public void StopLoadingShimmer()
        {
            try { _shimmerTimer?.Stop(); } catch { }
        }

        /// <summary>
        /// STAGGERED CARD ENTRANCE (beautification pass): after a tab switch / reload /
        /// undo-restore, every card fades in and drifts up 14px with a small per-card delay
        /// (30ms steps, capped so a 100-item grid doesn't take forever). Runs on the
        /// CONTAINERS so the live cards themselves animate — soft, Windows-11-ish entrance
        /// without ever blocking input (animations are non-holding).
        /// </summary>
        public void AnimateCardsIn()
        {
            try
            {
                const int maxCards = 24;      // animate the first N cards; the rest appear at once
                const int stepMs = 30;        // per-card stagger
                const int cardMs = 320;       // per-card animation length

                for (int i = 0; i < ItemsGridView.Items.Count && i < maxCards; i++)
                {
                    if (ItemsGridView.ContainerFromIndex(i) is not FrameworkElement container) continue;
                    if (container.RenderTransform is not TranslateTransform)
                    {
                        container.RenderTransform = new TranslateTransform();
                    }
                    TranslateTransform transform = (TranslateTransform)container.RenderTransform;
                    transform.Y = 14;

                    Storyboard sb = new Storyboard();
                    DoubleAnimation fade = new DoubleAnimation
                    {
                        From = 0.0,
                        To = 1.0,
                        BeginTime = System.TimeSpan.FromMilliseconds(i * stepMs),
                        Duration = new Duration(System.TimeSpan.FromMilliseconds(cardMs)),
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    };
                    Storyboard.SetTarget(fade, container);
                    Storyboard.SetTargetProperty(fade, "Opacity");
                    DoubleAnimation drift = new DoubleAnimation
                    {
                        From = 14.0,
                        To = 0.0,
                        BeginTime = System.TimeSpan.FromMilliseconds(i * stepMs),
                        Duration = new Duration(System.TimeSpan.FromMilliseconds(cardMs)),
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    };
                    Storyboard.SetTarget(drift, container);
                    Storyboard.SetTargetProperty(drift, "(UIElement.RenderTransform).(TranslateTransform.Y)");
                    sb.Children.Add(fade);
                    sb.Children.Add(drift);
                    // Note: the CONTAINER (GridViewItem) animates, not the card control, so the
                    // card's own opacity/hover state stays intact during the entrance.
                    sb.Begin();
                }
            }
            catch { }
        }

        // ================= BUTTON PULSE ANIMATIONS (user request: the beautiful animation on
        // the Settings button must also exist on the main window's MultiSelect + MoreTools
        // buttons AND the group dialog's ⋯ / multiselect buttons) =================
        // The Settings button uses AnimatedIcon (a Lottie-style Fluent visual). There is no
        // built-in AnimatedIcon source for the checkmark-list / three-dot glyphs, so these
        // buttons get a storyboard "spring pulse": quick scale-down → overshoot → settle,
        // with a subtle rotation on the three-dot buttons. Non-blocking, theme-safe.

        /// <summary>
        /// Plays a one-shot spring pulse on a button: scale 0.85 → 1.08 → 1.0 (back-eased
        /// overshoot), plus an optional tiny rotation. Shared by the main window's and the
        /// group dialog's toolbar buttons.
        /// ICON-ONLY PULSE (user: "the ICONS should animate like the Settings icon — not the
        /// buttons"): PlayButtonPulse now resolves the button's ICON (the first Viewbox or
        /// FontIcon under it) and animates THAT instead of the whole button — the button's
        /// bounds/pressed-state never move, exactly like the Settings button whose
        /// AnimatedIcon visual scales inside a fixed button.
        /// </summary>
        public static void PlayButtonPulse(FrameworkElement target, bool withRotation = false)
        {
            try
            {
                if (target == null) return;

                // Resolve the icon to pulse: prefer the first Viewbox (the Settings button
                // hosts its AnimatedIcon in a Viewbox; MultiSelect/MoreTools host FontIcons
                // in Viewboxes too), then a bare FontIcon child.
                FrameworkElement iconTarget = FindButtonIcon(target);
                if (iconTarget == null)
                {
                    iconTarget = target; // fall back to the button itself
                }

                // Prepare the transform (scale around the icon's centre). Only replace
                // neutral/absent transforms — never clobber a meaningful one.
                bool useComposite = withRotation;
                if (useComposite)
                {
                    if (iconTarget.RenderTransform is not CompositeTransform)
                    {
                        iconTarget.RenderTransform = new CompositeTransform();
                    }
                    if (iconTarget.RenderTransform is CompositeTransform cc)
                    {
                        cc.CenterX = iconTarget.ActualWidth > 0 ? iconTarget.ActualWidth / 2 : 9;
                        cc.CenterY = iconTarget.ActualHeight > 0 ? iconTarget.ActualHeight / 2 : 9;
                    }
                }
                else
                {
                    if (iconTarget.RenderTransform is not ScaleTransform)
                    {
                        iconTarget.RenderTransform = new ScaleTransform();
                    }
                    if (iconTarget.RenderTransform is ScaleTransform sc)
                    {
                        sc.CenterX = iconTarget.ActualWidth > 0 ? iconTarget.ActualWidth / 2 : 9;
                        sc.CenterY = iconTarget.ActualHeight > 0 ? iconTarget.ActualHeight / 2 : 9;
                    }
                }

                var sb = new Storyboard();
                string transformPrefix = useComposite
                    ? "(UIElement.RenderTransform).(CompositeTransform."
                    : "(UIElement.RenderTransform).(ScaleTransform.";

                DoubleAnimationUsingKeyFrames MakeKeyed(string propertyPath, double v0, double vMid, double vEnd)
                {
                    DoubleAnimationUsingKeyFrames anim = new DoubleAnimationUsingKeyFrames
                    {
                        Duration = new Duration(System.TimeSpan.FromMilliseconds(420))
                    };
                    anim.KeyFrames.Add(new DiscreteDoubleKeyFrame
                    {
                        KeyTime = System.TimeSpan.FromMilliseconds(0),
                        Value = v0
                    });
                    anim.KeyFrames.Add(new EasingDoubleKeyFrame
                    {
                        KeyTime = System.TimeSpan.FromMilliseconds(190),
                        Value = vMid,
                        EasingFunction = new BackEase
                        {
                            Amplitude = 0.4,
                            EasingMode = EasingMode.EaseOut
                        }
                    });
                    anim.KeyFrames.Add(new EasingDoubleKeyFrame
                    {
                        KeyTime = System.TimeSpan.FromMilliseconds(420),
                        Value = vEnd,
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    });
                    Storyboard.SetTarget(anim, iconTarget);
                    Storyboard.SetTargetProperty(anim, propertyPath);
                    return anim;
                }

                sb.Children.Add(MakeKeyed(transformPrefix + "ScaleX)", 0.85, 1.08, 1.0));
                sb.Children.Add(MakeKeyed(transformPrefix + "ScaleY)", 0.85, 1.08, 1.0));

                if (useComposite)
                {
                    DoubleAnimationUsingKeyFrames rot = new DoubleAnimationUsingKeyFrames
                    {
                        Duration = new Duration(System.TimeSpan.FromMilliseconds(420))
                    };
                    rot.KeyFrames.Add(new DiscreteDoubleKeyFrame
                    {
                        KeyTime = System.TimeSpan.FromMilliseconds(0),
                        Value = 0
                    });
                    rot.KeyFrames.Add(new EasingDoubleKeyFrame
                    {
                        KeyTime = System.TimeSpan.FromMilliseconds(150),
                        Value = 8,
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    });
                    rot.KeyFrames.Add(new EasingDoubleKeyFrame
                    {
                        KeyTime = System.TimeSpan.FromMilliseconds(420),
                        Value = 0,
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    });
                    Storyboard.SetTarget(rot, iconTarget);
                    Storyboard.SetTargetProperty(rot, "(UIElement.RenderTransform).(CompositeTransform.Rotation)");
                    sb.Children.Add(rot);
                }

                sb.Begin();
            }
            catch { }
        }

        /// <summary>
        /// Resolves the visual ICON inside a toolbar button for the icon-only pulse: the
        /// first Viewbox descendant (hosts both the Settings AnimatedIcon and the plain
        /// FontIcons), or the first FontIcon when there is no Viewbox.
        /// </summary>
        private static FrameworkElement FindButtonIcon(FrameworkElement button)
        {
            try
            {
                int count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(button);
                for (int i = 0; i < count; i++)
                {
                    if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(button, i) is FrameworkElement child)
                    {
                        if (child is Viewbox)
                        {
                            return child;
                        }
                    }
                }
                for (int i = 0; i < count; i++)
                {
                    if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(button, i) is FontIcon fi)
                    {
                        return fi;
                    }
                }
            }
            catch { }
            return null;
        }
    }
}
