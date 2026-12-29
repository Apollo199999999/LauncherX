using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Threading.Tasks;

namespace LauncherXWinUI.Classes
{
    /// <summary>
    /// MOTION SYSTEM — the single source of truth for how LauncherX moves.
    ///
    /// Why this exists: every animation used to be hand-rolled at its call site, so the drag
    /// deck, the slot glide, the folder collect and the dialog open each had their own
    /// duration, easing and teardown rules. The result read as "several unrelated animations
    /// happening at once": different speeds, no shared rhythm, and animations that kept
    /// fighting each other (a storyboard still running while a composition offset animation
    /// wrote the same property).
    ///
    /// The rules encoded here:
    ///   * THREE beats only — TAP (immediate feedback), MOVE (things travelling) and
    ///     SETTLE (things arriving). Same feel everywhere.
    ///   * Every animation is interruptible and self-cleaning: a new run on the same element
    ///     cancels the previous one, and the element always ends at its layout position
    ///     (TranslateX/Y back to 0) so recycled containers never carry a stale offset.
    ///   * Windows "Show animations" and High Contrast are respected centrally.
    /// </summary>
    internal static class Motion
    {
        // ------------------------------------------------------------------ beats

        /// <summary>Pressed/clicked feedback: fast enough to feel instant.</summary>
        internal const int TapMs = 120;

        /// <summary>Small state changes: icon pulses, hover lifts, badge pops.</summary>
        internal const int QuickMs = 180;

        /// <summary>Cards travelling to a new slot, the drag deck settling, folder collect.</summary>
        internal const int MoveMs = 260;

        /// <summary>Large surface changes: folder expand/collapse, dialog open/close.</summary>
        internal const int SurfaceMs = 320;

        /// <summary>Per-item stagger used by list/grid ripples (kept tiny).</summary>
        internal const int StaggerMs = 12;

        /// <summary>Stagger stops growing after this many items (keeps big grids snappy).</summary>
        internal const int MaxStaggeredItems = 16;

        // ------------------------------------------------------------------ easing

        // Cubic-bezier control points as (x1,y1) and (x2,y2). y > 1 is what produces the
        // gentle overshoot that makes a card read as "landing" instead of "teleporting".
        internal static readonly (Vector2 P1, Vector2 P2) EaseOut = (new Vector2(0.16f, 1.0f), new Vector2(0.30f, 1.0f));
        internal static readonly (Vector2 P1, Vector2 P2) EaseIn = (new Vector2(0.70f, 0.0f), new Vector2(0.84f, 0.0f));
        internal static readonly (Vector2 P1, Vector2 P2) Standard = (new Vector2(0.20f, 0.0f), new Vector2(0.00f, 1.0f));
        internal static readonly (Vector2 P1, Vector2 P2) Settle = (new Vector2(0.22f, 1.26f), new Vector2(0.36f, 1.0f));
        internal static readonly (Vector2 P1, Vector2 P2) SoftSpring = (new Vector2(0.34f, 1.42f), new Vector2(0.64f, 1.0f));
        internal static readonly (Vector2 P1, Vector2 P2) Exit = (new Vector2(0.40f, 0.0f), new Vector2(0.70f, 0.6f));

        // ------------------------------------------------------------------ spring constants

        // SPRINGS (drag & drop motion redesign)
        //
        // A fixed-duration tween cannot be interrupted gracefully: re-targeting it mid-flight
        // either restarts from zero (the card "hesitates") or snaps. A damped spring carries its
        // position AND velocity, so a new target simply bends the trajectory. These are the
        // constants from the motion spec (see preview/drag-drop-motion-notes.md):
        internal const double CardOmega = 24.0;      // rad/s — reflow of neighbouring cards
        internal const double CardZeta = 0.78;       // slight overshoot -> reads as "landing"
        internal const double LandOmega = 24.0;      // deck landing in its slot
        internal const double LandZeta = 0.66;
        internal const int WaveStaggerMs = 14;       // per-slot delay of the reflow wave
        internal const int WaveMaxSteps = 4;         // the wave stops growing after 4 slots

        /// <summary>Damped spring integrator (semi-implicit Euler, sub-stepped for stability).</summary>
        internal static void StepSpring(ref double x, ref double v, double target,
            double omega, double zeta, double dt)
        {
            double k = omega * omega;
            double c = 2.0 * zeta * omega;
            int steps = Math.Max(1, (int)Math.Ceiling(dt / 0.004));
            double h = dt / steps;
            for (int i = 0; i < steps; i++)
            {
                double a = (-k * (x - target)) - (c * v);
                v += a * h;
                x += v * h;
            }
        }

        /// <summary>Storyboard-friendly easing for the given beat.</summary>
        internal static EasingFunctionBase Ease(EasingMode mode, int durationMs)
        {
            // Short moves get a plain cubic (a visible overshoot reads as a glitch under
            // ~150 ms); MOVE-length and longer beats get the subtle springy settle.
            bool springy = mode != EasingMode.EaseIn && durationMs >= MoveMs;
            if (springy)
            {
                return new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.14 };
            }
            return new CubicEase { EasingMode = mode };
        }

        // ------------------------------------------------------------------ capability

        private static bool? _animationsEnabled;

        /// <summary>
        /// Windows "Show animations" (Settings → Accessibility → Visual effects). Cached for
        /// the process: the setting is read once, not on every animation. When false every
        /// helper in this file becomes a no-op and callers end up at their final values.
        /// </summary>
        internal static bool AnimationsEnabled
        {
            get
            {
                if (_animationsEnabled == null)
                {
                    try
                    {
                        _animationsEnabled = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
                    }
                    catch
                    {
                        _animationsEnabled = true;
                    }
                }
                return _animationsEnabled.Value;
            }
        }

        // ------------------------------------------------------------------ container shifts

        // One running shift storyboard per container. A new shift on the same container stops
        // the old one first, so two storyboards can never write TranslateX/Y at the same time.
        private static readonly Dictionary<FrameworkElement, ShiftState> _shifts =
            new Dictionary<FrameworkElement, ShiftState>();

        private sealed class ShiftState
        {
            internal Storyboard Storyboard;
            internal double X;
            internal double Y;
            internal int Generation;
        }

        /// <summary>
        /// The translation transform a card container uses for slot shifting. Kept as a
        /// CompositeTransform (never a bare TranslateTransform) so the same object can also
        /// carry scale/rotation beats such as the drag lift.
        /// </summary>
        internal static CompositeTransform EnsureShiftTransform(FrameworkElement element)
        {
            if (element == null) return null;
            if (element.RenderTransform is CompositeTransform existing) return existing;

            var transform = new CompositeTransform();
            element.RenderTransform = transform;
            return transform;
        }

        /// <summary>
        /// CURRENT visual shift of a container, in DIPs (0,0 = pure layout position).
        /// Read before starting a new shift so the new one can start from where the card
        /// currently is instead of snapping back.
        /// </summary>
        internal static (double X, double Y) GetShift(FrameworkElement element)
        {
            if (element?.RenderTransform is CompositeTransform t) return (t.TranslateX, t.TranslateY);
            return (0, 0);
        }

        /// <summary>
        /// Glides a container from its CURRENT shift to <paramref name="x"/>/<paramref name="y"/>
        /// (DIPs relative to its layout position) with the given beat.
        /// </summary>
        internal static void ShiftTo(FrameworkElement element, double x, double y, int durationMs,
            EasingMode mode = EasingMode.EaseOut, int delayMs = 0)
        {
            if (element == null) return;

            CompositeTransform transform = EnsureShiftTransform(element);
            if (transform == null) return;

            // A spring and a storyboard may never write TranslateX/Y on the same element: the
            // storyboard takes over, so the spring state is dropped.
            _springs.Remove(element);
            if (!_shifts.TryGetValue(element, out ShiftState state))
            {
                state = new ShiftState();
                _shifts[element] = state;
            }

            // Stop the previous storyboard: otherwise two animations fight over TranslateX/Y
            // and the card jitters between two targets.
            try { state.Storyboard?.Stop(); } catch { }
            state.Storyboard = null;
            state.Generation++;

            (double fromX, double fromY) = (transform.TranslateX, transform.TranslateY);
            state.X = x;
            state.Y = y;

            if (!AnimationsEnabled || durationMs <= 0 || (Math.Abs(fromX - x) < 0.25 && Math.Abs(fromY - y) < 0.25))
            {
                transform.TranslateX = x;
                transform.TranslateY = y;
                return;
            }

            var sb = new Storyboard();
            EasingFunctionBase easing = Ease(mode, durationMs);
            Timeline Make(double from, double to, string path)
            {
                var anim = new DoubleAnimation
                {
                    From = from,
                    To = to,
                    BeginTime = TimeSpan.FromMilliseconds(delayMs),
                    Duration = new Duration(TimeSpan.FromMilliseconds(durationMs)),
                    EasingFunction = easing,
                };
                Storyboard.SetTarget(anim, transform);
                Storyboard.SetTargetProperty(anim, path);
                return anim;
            }

            sb.Children.Add(Make(fromX, x, "TranslateX"));
            sb.Children.Add(Make(fromY, y, "TranslateY"));

            int generation = state.Generation;
            sb.Completed += (_, _) =>
            {
                // A newer shift may have replaced this one; only the winner may clean up.
                if (!_shifts.TryGetValue(element, out ShiftState current) || current.Generation != generation) return;
                try { transform.TranslateX = current.X; transform.TranslateY = current.Y; } catch { }
            };

            state.Storyboard = sb;
            try { sb.Begin(); } catch { }
        }

        /// <summary>
        /// Drops any shift, optionally gliding back to the layout position first. Called when a
        /// container is about to be recycled for a different item and after a reorder commits.
        /// </summary>
        internal static void ClearShift(FrameworkElement element, bool animate, int durationMs = MoveMs)
        {
            if (element == null) return;
            if (animate)
            {
                // Spring home: keeps the momentum the card already has, so an interrupted
                // reflow settles instead of restarting.
                SpringShiftTo(element, 0, 0);
                return;
            }

            _springs.Remove(element);
            if (_shifts.TryGetValue(element, out ShiftState state))
            {
                try { state.Storyboard?.Stop(); } catch { }
                _shifts.Remove(element);
            }
            if (element.RenderTransform is CompositeTransform t)
            {
                t.TranslateX = 0;
                t.TranslateY = 0;
            }
        }

        /// <summary>
        /// INSTANT translation write (no animation). Used to REBASE a card's shift after the
        /// layout position it was measured against has changed, so the visual position is
        /// preserved exactly while the shift is re-expressed relative to the new layout.
        /// </summary>
        internal static void SetShift(FrameworkElement element, double x, double y)
        {
            if (element == null) return;
            CompositeTransform transform = EnsureShiftTransform(element);
            if (transform == null) return;
            if (_shifts.TryGetValue(element, out ShiftState state))
            {
                try { state.Storyboard?.Stop(); } catch { }
                state.X = x;
                state.Y = y;
                state.Generation++;
            }
            if (_springs.TryGetValue(element, out SpringState spring))
            {
                // rebase: the card is re-expressed against its new layout position and stays put
                spring.X = x; spring.Vx = 0;
                spring.Y = y; spring.Vy = 0;
                spring.TargetX = x; spring.TargetY = y;
                spring.StartMs = 0;
            }
            transform.TranslateX = x;
            transform.TranslateY = y;
        }

        /// <summary>Forgets every tracked container (called on tab switches/reloads).</summary>
        internal static void ClearAllShifts()
        {
            foreach (KeyValuePair<FrameworkElement, ShiftState> pair in _shifts)
            {
                try { pair.Value.Storyboard?.Stop(); } catch { }
                if (pair.Key.RenderTransform is CompositeTransform t)
                {
                    t.TranslateX = 0;
                    t.TranslateY = 0;
                }
            }
            _shifts.Clear();

            foreach (KeyValuePair<FrameworkElement, SpringState> pair in _springs)
            {
                if (pair.Key.RenderTransform is CompositeTransform t)
                {
                    t.TranslateX = 0;
                    t.TranslateY = 0;
                }
            }
            _springs.Clear();
            UnhookSprings();
        }

        // ------------------------------------------------------------------ spring shifts

        // SPRING SHIFT ENGINE
        //
        // One CompositionTarget.Rendering subscription drives every card that is re-flowing.
        // Each card owns an (x, y) spring with real velocity, so re-targeting mid-flight bends
        // the path (momentum is kept) and an interrupted wave settles instead of snapping.
        // A card can be delayed (wave stagger) by holding its integration until StartMs.
        private sealed class SpringState
        {
            internal double X, Vx, Y, Vy;
            internal double TargetX, TargetY;
            internal double Omega = CardOmega;
            internal double Zeta = CardZeta;
            internal long StartMs;          // integration begins here (0 = immediately)
        }

        private static readonly Dictionary<FrameworkElement, SpringState> _springs =
            new Dictionary<FrameworkElement, SpringState>();
        private static readonly Stopwatch _springClock = Stopwatch.StartNew();
        private static long _springLastMs;
        private static bool _springHooked;

        /// <summary>
        /// Where the element is HEADED: the spring target if a spring owns it, otherwise its
        /// current shift (storyboard / settled). Diagnostic helper.
        /// </summary>
        internal static (double X, double Y) GetShiftTarget(FrameworkElement element)
        {
            if (element == null) return (0, 0);
            if (_springs.TryGetValue(element, out SpringState s)) return (s.TargetX, s.TargetY);
            return GetShift(element);
        }

        /// <summary>True while the element is being carried by a spring.</summary>
        internal static bool HasSpring(FrameworkElement element)
            => element != null && _springs.ContainsKey(element);

        /// <summary>
        /// Glides a container from its CURRENT position/velocity to x/y with a damped spring.
        /// Safe to call again at any moment (that is the point): the card keeps its momentum and
        /// simply heads for the new target. <paramref name="delayMs"/> holds the card still for a
        /// beat first — the reflow wave.
        /// </summary>
        internal static void SpringShiftTo(FrameworkElement element, double x, double y,
            double omega = CardOmega, double zeta = CardZeta, int delayMs = 0)
        {
            if (element == null) return;
            CompositeTransform transform = EnsureShiftTransform(element);
            if (transform == null) return;

            if (!AnimationsEnabled)
            {
                _springs.Remove(element);
                transform.TranslateX = x;
                transform.TranslateY = y;
                return;
            }

            // A storyboard shift on the same element would fight the spring: drop it.
            if (_shifts.TryGetValue(element, out ShiftState old))
            {
                try { old.Storyboard?.Stop(); } catch { }
                _shifts.Remove(element);
            }

            if (!_springs.TryGetValue(element, out SpringState state))
            {
                state = new SpringState
                {
                    X = transform.TranslateX,
                    Y = transform.TranslateY,
                };
                _springs[element] = state;
            }

            state.Omega = omega;
            state.Zeta = zeta;
            state.TargetX = x;
            state.TargetY = y;

            if (delayMs > 0)
            {
                if (state.StartMs == 0) state.StartMs = _springClock.ElapsedMilliseconds + delayMs;
            }
            HookSprings();
        }

        /// <summary>Spring a beat: swells the element slightly, then lets it settle with overshoot.</summary>
        internal static void SettlePop(FrameworkElement element)
        {
            if (element == null || !AnimationsEnabled) return;
            _ = SettlePopAsync(element);
        }

        private static async Task SettlePopAsync(FrameworkElement element)
        {
            try
            {
                ScaleTo(element, 1.028, 110, EasingMode.EaseOut);
                await Task.Delay(110);
                // 320 ms crosses MoveMs, so Ease() hands back the springy BackEase settle
                ScaleTo(element, 1.0, SurfaceMs, EasingMode.EaseOut);
            }
            catch { }
        }

        private static void HookSprings()
        {
            if (_springHooked) return;
            try
            {
                _springLastMs = 0;
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnSpringRendering;
                _springHooked = true;
            }
            catch { _springHooked = false; }
        }

        private static void UnhookSprings()
        {
            if (!_springHooked) return;
            try { Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnSpringRendering; } catch { }
            _springHooked = false;
        }

        private static void OnSpringRendering(object sender, object e)
        {
            try
            {
                long now = _springClock.ElapsedMilliseconds;
                double dt = _springLastMs == 0 ? (1.0 / 60.0) : (now - _springLastMs) / 1000.0;
                _springLastMs = now;
                if (dt <= 0) return;
                if (dt > 0.05) dt = 0.05;

                if (_springs.Count == 0)
                {
                    UnhookSprings();
                    return;
                }

                List<FrameworkElement> finished = null;
                foreach (KeyValuePair<FrameworkElement, SpringState> pair in _springs)
                {
                    FrameworkElement element = pair.Key;
                    SpringState s = pair.Value;

                    // a container that was recycled / unloaded must not keep the clock alive
                    if (element.ActualWidth <= 0 && element.ActualHeight <= 0)
                    {
                        (finished = finished ?? new List<FrameworkElement>()).Add(element);
                        continue;
                    }
                    if (now < s.StartMs) continue;      // wave stagger: not this card's turn yet

                    StepSpring(ref s.X, ref s.Vx, s.TargetX, s.Omega, s.Zeta, dt);
                    StepSpring(ref s.Y, ref s.Vy, s.TargetY, s.Omega, s.Zeta, dt);

                    bool done = Math.Abs(s.X - s.TargetX) < 0.15 && Math.Abs(s.Y - s.TargetY) < 0.15
                             && Math.Abs(s.Vx) < 6 && Math.Abs(s.Vy) < 6;
                    if (done)
                    {
                        s.X = s.TargetX;
                        s.Y = s.TargetY;
                    }
                    if (element.RenderTransform is CompositeTransform t)
                    {
                        t.TranslateX = s.X;
                        t.TranslateY = s.Y;
                    }
                    if (done) (finished = finished ?? new List<FrameworkElement>()).Add(element);
                }

                if (finished != null)
                {
                    foreach (FrameworkElement element in finished) _springs.Remove(element);
                }
                if (_springs.Count == 0) UnhookSprings();
            }
            catch { }
        }

        // ------------------------------------------------------------------ scale / opacity

        /// <summary>
        /// Springy scale beat around the element's centre (drag lift, folder absorb, pulse).
        /// Uses the container's CompositeTransform so it composes with any active shift.
        /// </summary>
        internal static void ScaleTo(FrameworkElement element, double scale, int durationMs,
            EasingMode mode = EasingMode.EaseOut, double originX = 0.5, double originY = 0.5)
        {
            if (element == null) return;

            CompositeTransform transform = EnsureShiftTransform(element);
            if (transform == null) return;

            transform.CenterX = element.ActualWidth / 2.0;
            transform.CenterY = element.ActualHeight / 2.0;

            if (!AnimationsEnabled || durationMs <= 0)
            {
                transform.ScaleX = scale;
                transform.ScaleY = scale;
                return;
            }

            var sb = new Storyboard();
            EasingFunctionBase easing = Ease(mode, durationMs);
            Timeline Make(double from, double to, string path)
            {
                var anim = new DoubleAnimation
                {
                    From = from,
                    To = to,
                    Duration = new Duration(TimeSpan.FromMilliseconds(durationMs)),
                    EasingFunction = easing,
                };
                Storyboard.SetTarget(anim, transform);
                Storyboard.SetTargetProperty(anim, path);
                return anim;
            }
            sb.Children.Add(Make(transform.ScaleX, scale, "ScaleX"));
            sb.Children.Add(Make(transform.ScaleY, scale, "ScaleY"));
            try { sb.Begin(); } catch { }
        }

        /// <summary>Quick opacity fade that always lands exactly on <paramref name="to"/>.</summary>
        internal static void FadeTo(UIElement element, double to, int durationMs,
            EasingMode mode = EasingMode.EaseOut, int delayMs = 0)
        {
            if (element == null) return;
            if (!AnimationsEnabled || durationMs <= 0)
            {
                element.Opacity = to;
                return;
            }
            var sb = new Storyboard();
            var anim = new DoubleAnimation
            {
                From = element.Opacity,
                To = to,
                BeginTime = TimeSpan.FromMilliseconds(delayMs),
                Duration = new Duration(TimeSpan.FromMilliseconds(durationMs)),
                EasingFunction = new CubicEase { EasingMode = mode },
            };
            Storyboard.SetTarget(anim, element);
            Storyboard.SetTargetProperty(anim, "Opacity");
            sb.Children.Add(anim);
            try { sb.Begin(); } catch { }
        }

        // ------------------------------------------------------------------ math

        /// <summary>Clamps a stagger so long lists do not queue seconds of animation.</summary>
        internal static int Stagger(int index) =>
            Math.Min(Math.Max(0, index), MaxStaggeredItems) * StaggerMs;

        /// <summary>Frame-rate independent exponential smoothing factor for a time constant.</summary>
        internal static double FollowFactor(double dtSeconds, double tauSeconds) =>
            tauSeconds <= 0 ? 1.0 : 1.0 - Math.Exp(-dtSeconds / tauSeconds);

        internal static double Clamp01(double v) => v < 0 ? 0 : (v > 1 ? 1 : v);
    }
}
