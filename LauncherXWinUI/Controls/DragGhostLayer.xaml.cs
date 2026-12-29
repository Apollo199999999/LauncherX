using LauncherXWinUI.Classes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Threading.Tasks;
using Windows.Foundation;

namespace LauncherXWinUI.Controls
{
    /// <summary>
    /// Animated, XAML-native drag visual (see DragGhostLayer.xaml for the design notes).
    ///
    /// Motion model (drag &amp; drop motion redesign — see preview/drag-drop-motion-notes.md):
    ///   • FOLLOW   — the deck chases the pointer with tau 12 ms (essentially glued to the
    ///                cursor; the old 45 ms read as "the card is dragged behind the mouse").
    ///   • TILT     — a damped rotation spring (ω 15, ζ 0.58) driven by horizontal velocity:
    ///                the card leans into the motion and wobbles back to the hold tilt (-2.2°)
    ///                when the pointer stops.
    ///   • LIFT     — a damped scale spring (ω 22, ζ 0.55) from 0.88 to 1.065: the pick-up
    ///                overshoots a little instead of easing flat; over a folder it relaxes to
    ///                1.03 (the folder is "drawing the card in").
    ///   • TRAIL    — each tucked card lags the front one by 12 ms per depth (velocity
    ///                proportional, clamped at 24 px), so the stack leaves a soft trail.
    ///   • SOCKETS  — one dashed pad per slot the batch will occupy, gliding with tau 55 ms
    ///                and breathing (no thin insertion bar any more).
    ///   • HALO     — a breathing accent ring painted ABOVE the deck while a folder is hovered.
    ///   • LANDING  — the deck springs into the slot (ω 24, ζ 0.66 → ~4% overshoot), then
    ///                dissolves over 130 ms while the real card pops underneath.
    ///   • COLLECT  — the deck accelerates along a quadratic arc into the folder, shrinking
    ///                to 0.30 and turning 14°, then dissolves.
    ///   • RETURN   — cancel (ESC / dropped outside) springs home with the same landing spring.
    ///
    /// The layer never touches the OS drag payload: MainWindow drives it from its own pointer
    /// session (MainWindow.DragSession.cs / MainWindow.DragDrop.cs).
    /// </summary>
    public sealed partial class DragGhostLayer : UserControl
    {
        // ------------------------------------------------------------------ motion constants
        private static readonly double[] StackX = { 0, 5, 10, 15, 20 };
        private static readonly double[] StackY = { 0, 4, 8, 12, 16 };
        private static readonly double[] StackScale = { 1.0, 0.975, 0.95, 0.925, 0.90 };
        private static readonly double[] StackTilt = { 0, 2.5, 5.0, 7.5, 10.0 };

        private const double HoldTilt = -2.2;          // deg — the "carried" resting tilt
        private const double MaxTilt = 6.5;            // deg — clamp for the velocity tilt
        private const double TiltGain = 0.012;         // deg per px/s of horizontal velocity
        private const double TiltOmega = 15.0, TiltZeta = 0.58;
        private const double FollowTau = 0.012;        // s — pointer follow (was 0.045)
        private const double PickScale = 1.065;        // lifted size
        private const double HoverScale = 1.03;        // over a folder: pulled in a little
        private const double ScaleOmega = 22.0, ScaleZeta = 0.55;
        private const double TrailSeconds = 0.012;     // s of lag per stack depth (was 0.020)
        private const double MaxTrail = 24.0;          // px — clamp so the stack never stretches
        private const double SocketTau = 0.055;        // s — socket glide
        private const double LandOmega = 24.0, LandZeta = 0.66;
        private const double CollectMs = 340.0;
        private const double LandFadeMs = 130.0;

        private struct Spring1 { internal double X; internal double V; }

        private readonly Border[] _cards;           // [0] = front ... [4] = deepest
        private readonly Image[] _images;
        private readonly CompositeTransform[] _cardTransforms;

        private bool _ticking;
        private bool _animating;                    // a Storyboard owns the deck transform
        private int _animationGeneration;
        private TaskCompletionSource<bool> _storyboardCompletion;
        private Microsoft.UI.Dispatching.DispatcherQueueTimer _storyboardGuard;
        private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new Windows.UI.ViewManagement.UISettings();
        private TimeSpan _lastRenderTime = TimeSpan.MinValue;
        private readonly Stopwatch _absClock = Stopwatch.StartNew();

        private double _cardW = 72;
        private double _cardH = 72;
        private Point _grab;                        // pointer offset inside the grabbed card
        private Point _deckCurrent;
        private Point _deckTarget;
        private Spring1 _tilt = new Spring1 { X = HoldTilt };
        private Spring1 _scale = new Spring1 { X = 1.0 };
        private Vector2 _velocity;
        private double _collapse;                   // 1 = tucked cards folded onto the front one

        // Outside-the-window fade
        private double _outsideOpacity = 1.0;
        private double _outsideTarget = 1.0;

        // Landing / return (spring into a rect) and collect (arc into a folder)
        private bool _landing;
        private bool _landingCancel;
        private bool _landSettled;
        private double _landStartedMs;
        private double _landFadeStartMs;
        private Point _landTarget;
        private Spring1 _landX, _landY, _landS, _landR;

        private bool _collecting;
        private double _collectStartMs;
        private double _collectDur = CollectMs;
        private Point _collectFrom, _collectTo, _collectCtrl;
        private double _collectS0 = 1.0, _collectR0;

        // Folder hover halo
        private bool _folderHover;
        private double _haloOpacity;

        // Sockets
        private sealed class SocketBox
        {
            internal Grid Root;
            internal Border Fill;
            internal Rectangle Dash;
            internal double X, Y, W, H;       // current (glided)
            internal double Tx, Ty, Tw, Th;   // target
            internal double Opacity;
            internal bool Shown;
            internal bool Active;
            internal bool Faint;              // batch footprint: fill only, no dashed border
        }
        private readonly List<SocketBox> _sockets = new List<SocketBox>();
        private bool _socketsVisible;

        /// <summary>
        /// Raised every time the deck is torn down (HideNow). MainWindow uses it to know the
        /// drag visual is gone.
        /// </summary>
        public event Action DeckHidden;

        public DragGhostLayer()
        {
            this.InitializeComponent();

            // Front card first, then the tucked ones — matches the Stack* tables.
            _cards = new[] { CardFront, CardBack1, CardBack2, CardBack3, CardBack4 };
            _images = new[] { ImageFront, ImageBack1, ImageBack2, ImageBack3, ImageBack4 };
            _cardTransforms = new CompositeTransform[_cards.Length];
            for (int i = 0; i < _cards.Length; i++)
            {
                _cardTransforms[i] = _cards[i].RenderTransform as CompositeTransform
                                     ?? new CompositeTransform();
                _cards[i].RenderTransform = _cardTransforms[i];
            }

            ApplyDepthShadow();
        }

        /// <summary>True while a deck is on screen (used by MainWindow to know it owns the drag visual).</summary>
        public bool IsDeckAlive => Deck.Visibility == Visibility.Visible;

        /// <summary>Current deck top-left in window coordinates (diagnostics).</summary>
        public Windows.Foundation.Point CurrentDeckPosition => new Windows.Foundation.Point(_deckCurrent.X, _deckCurrent.Y);

        /// <summary>
        /// The deck's ACTUAL composition offset (what the GPU is drawing). Compared with
        /// <see cref="CurrentDeckPosition"/> in diagnostics.
        /// </summary>
        public Windows.Foundation.Point RenderedDeckOffset
        {
            get
            {
                try
                {
                    var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(Deck);
                    return new Windows.Foundation.Point(visual.Offset.X, visual.Offset.Y);
                }
                catch { return new Windows.Foundation.Point(double.NaN, double.NaN); }
            }
        }

        /// <summary>Size of the hosting canvas as the deck sees it (diagnostics).</summary>
        public Windows.Foundation.Size LayerSize => new Windows.Foundation.Size(LayerRoot.ActualWidth, LayerRoot.ActualHeight);

        /// <summary>The deck's position as XAML computes it (Canvas position + render transform).</summary>
        public Windows.Foundation.Point DeckXamlPosition
        {
            get
            {
                try
                {
                    return Deck.TransformToVisual(LayerRoot).TransformPoint(new Windows.Foundation.Point(0, 0));
                }
                catch { return new Windows.Foundation.Point(double.NaN, double.NaN); }
            }
        }

        /// <summary>
        /// Builds the deck from the captured card snapshots and places it exactly over the
        /// grabbed card (no visible jump), then starts the per-frame follow loop.
        /// <paramref name="totalCount"/> is the TRUE batch size — the badge shows it even when
        /// fewer cards are drawn.
        /// </summary>
        public void Prepare(
            IReadOnlyList<ImageSource> snapshots,
            int totalCount,
            Rect sourceRect,
            Point grabOffset,
            double layerWidth,
            double layerHeight)
        {
            if (snapshots == null || snapshots.Count == 0) { HideNow(); return; }

            ++_animationGeneration;
            StopStoryboard();
            _animating = false;
            _landing = false;
            _collecting = false;
            _landSettled = false;
            _collapse = 0;
            _outsideOpacity = _outsideTarget = 1.0;
            _folderHover = false;
            Halo.Visibility = Visibility.Collapsed;
            Halo.Opacity = 0;
            _haloOpacity = 0;
            HideInsertion();
            SocketLayer.Width = Math.Max(1, layerWidth);
            SocketLayer.Height = Math.Max(1, layerHeight);
            LayerRoot.Width = Math.Max(1, layerWidth);
            LayerRoot.Height = Math.Max(1, layerHeight);

            _cardW = Math.Max(24, sourceRect.Width);
            _cardH = Math.Max(24, sourceRect.Height);
            _grab = grabOffset;
            Deck.Width = _cardW;
            Deck.Height = _cardH;
            Deck.RenderTransformOrigin = new Point(_grab.X / _cardW, _grab.Y / _cardH);

            for (int i = 0; i < _cards.Length; i++)
            {
                bool used = i < snapshots.Count;
                _cards[i].Visibility = used ? Visibility.Visible : Visibility.Collapsed;
                _cards[i].Width = _cardW;
                _cards[i].Height = _cardH;
                _images[i].Source = used ? snapshots[i] : null;
                _cardTransforms[i].ScaleX = StackScale[i];
                _cardTransforms[i].ScaleY = StackScale[i];
            }

            // Count badge: real XAML text, only meaningful for an actual batch.
            CountText.Text = totalCount > 99 ? "99+" : totalCount.ToString();
            CountBadge.Visibility = totalCount > 1 ? Visibility.Visible : Visibility.Collapsed;

            ApplyDepthShadow();

            _deckCurrent = new Point(sourceRect.X, sourceRect.Y);
            _deckTarget = _deckCurrent;
            _velocity = new Vector2(0, 0);

            // PICK-UP: the deck starts small and swung back, and the two springs carry it into
            // the held pose on the very first frames — the "lifted off the grid" beat.
            _tilt = new Spring1 { X = HoldTilt - 6.0, V = 0 };
            _scale = new Spring1 { X = 0.88, V = 0 };

            Deck.Opacity = 1;
            Deck.Visibility = Visibility.Visible;

            // Clear anything a previous landing/release storyboard left behind, otherwise the
            // animation's final value would override the per-frame writes below.
            StopStoryboard();
            ApplyDeckTransform();

            StartTicking();
        }

        /// <summary>
        /// Feed the current pointer position (window coordinates). The deck glides towards the
        /// matching top-left so the point the user grabbed stays under the cursor.
        /// </summary>
        public void MoveTarget(Point pointerWindow)
        {
            _deckTarget = new Point(pointerWindow.X - _grab.X, pointerWindow.Y - _grab.Y);

            // FALLBACK STEP: keeps the deck gliding even when the render tick is throttled.
            if (!_animating && _clock.Elapsed.TotalMilliseconds >= 16)
            {
                double dt = _clock.Elapsed.TotalSeconds;
                _clock.Restart();
                Step(dt);
            }
        }

        /// <summary>Snaps the follow target (used right after a grid reorder to avoid a lag spike).</summary>
        public void SnapTo(Point pointerWindow)
        {
            MoveTarget(pointerWindow);
            _deckCurrent = _deckTarget;
            _velocity = new Vector2(0, 0);
        }

        /// <summary>Dims the deck while the pointer is outside the window.</summary>
        public void SetOutside(bool outside)
        {
            _outsideTarget = outside ? 0.72 : 1.0;
        }

        /// <summary>
        /// Tells the deck that the pointer rests on a folder card: the halo ring fades in over
        /// the deck (the deck covers the folder completely, so the cue must sit on top) and the
        /// deck relaxes to the "being pulled in" scale.
        /// </summary>
        public void SetFolderHover(bool hovering, Rect folderRect)
        {
            try
            {
                if (hovering)
                {
                    _folderHover = true;
                    if (folderRect.Width > 1)
                    {
                        // INSIDE the folder rect, never on or outside its edge: the rect comes from
                        // the ListView item, which is taller than the card it paints, so a ring at
                        // the rect's edges showed a stray amber line under the folder card.
                        const double ringInset = 14.0;
                        Canvas.SetLeft(Halo, folderRect.X + ringInset);
                        Canvas.SetTop(Halo, folderRect.Y + ringInset);
                        Halo.Width = Math.Max(24, folderRect.Width - (ringInset * 2));
                        Halo.Height = Math.Max(24, folderRect.Height - (ringInset * 2));
                    }
                    Halo.Visibility = Visibility.Visible;
                }
                else
                {
                    _folderHover = false;
                }
            }
            catch { }
        }

        // ============================== DROP SOCKETS ==============================

        /// <summary>Shows one dashed socket pad per rect (the slots the batch will occupy).</summary>
        public void SetInsertion(IReadOnlyList<Rect> rects) => SetInsertion(rects, null);

        /// <summary>Marker pads + footprint pads, no card previews in the footprint.</summary>
        public void SetInsertion(IReadOnlyList<Rect> rects, IReadOnlyList<Rect> footprint)
            => SetInsertion(rects, footprint, null);

        /// <summary>
        /// <paramref name="rects"/> are drawn as dashed pads (normally ONE card-sized marker). The
        /// rest of a multi-card batch's slots are drawn as <paramref name="footprint"/> pads holding
        /// a FAINT preview of the card that will land there (<paramref name="previews"/>, one per
        /// footprint pad, may contain nulls). A bare outline in those slots read as a second empty
        /// hole next to the marker.
        /// </summary>
        public void SetInsertion(IReadOnlyList<Rect> rects, IReadOnlyList<Rect> footprint,
            IReadOnlyList<Microsoft.UI.Xaml.Media.ImageSource> previews)
        {
            var all = new List<Rect>();
            int dashed = 0;
            if (rects != null) { all.AddRange(rects); dashed = rects.Count; }
            if (footprint != null) all.AddRange(footprint);
            if (all.Count == 0) { HideInsertion(); return; }
            _socketsVisible = true;
            EnsureSockets(all.Count);

            Brush plainFill = null;
            try { plainFill = (SocketFillProto.Children[0] as Border)?.Background; } catch { }

            for (int i = 0; i < _sockets.Count; i++)
            {
                SocketBox b = _sockets[i];
                if (i < all.Count)
                {
                    b.Active = true;
                    b.Faint = i >= dashed;
                    if (b.Faint && previews != null)
                    {
                        int pi = i - dashed;
                        Microsoft.UI.Xaml.Media.ImageSource img = pi >= 0 && pi < previews.Count ? previews[pi] : null;
                        if (img != null)
                        {
                            b.Fill.Background = new Microsoft.UI.Xaml.Media.ImageBrush
                            {
                                ImageSource = img,
                                Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill,
                            };
                        }
                        else
                        {
                            b.Fill.Background = plainFill;
                        }
                    }
                    else
                    {
                        b.Fill.Background = plainFill;
                    }
                    Rect r = all[i];
                    b.Tx = r.X;
                    b.Ty = r.Y;
                    b.Tw = Math.Max(8, r.Width);
                    b.Th = Math.Max(8, r.Height);
                    if (!b.Shown)
                    {
                        b.X = b.Tx; b.Y = b.Ty; b.W = b.Tw; b.H = b.Th;
                        b.Shown = true; b.Opacity = 0;
                        Canvas.SetLeft(b.Root, b.X);
                        Canvas.SetTop(b.Root, b.Y);
                        b.Root.Width = b.W;
                        b.Root.Height = b.H;
                    }
                    b.Root.Visibility = Visibility.Visible;
                }
                else
                {
                    b.Active = false;
                }
            }
        }

        /// <summary>Single-slot convenience overload.</summary>
        public void SetInsertion(Rect rect) => SetInsertion(new[] { rect });

        public void HideInsertion()
        {
            _socketsVisible = false;
        }

        private void EnsureSockets(int count)
        {
            count = Math.Clamp(count, 1, 5);
            Brush fillBrush = null, dashBrush = null;
            try
            {
                fillBrush = (SocketFillProto.Children[0] as Border)?.Background;
                dashBrush = (SocketDashProto.Children[0] as Rectangle)?.Stroke;
            }
            catch { }

            while (_sockets.Count < count)
            {
                var root = new Grid { Visibility = Visibility.Collapsed, Opacity = 0, IsHitTestVisible = false };
                var fill = new Border
                {
                    CornerRadius = new CornerRadius(14),
                    Background = fillBrush,
                    Opacity = 0.10,
                    IsHitTestVisible = false,
                };
                var dash = new Rectangle
                {
                    RadiusX = 14,
                    RadiusY = 14,
                    Stroke = dashBrush,
                    StrokeThickness = 1.6,
                    StrokeDashArray = new DoubleCollection { 4, 3 },
                    Opacity = 0.75,
                    IsHitTestVisible = false,
                };
                root.Children.Add(fill);
                root.Children.Add(dash);
                SocketLayer.Children.Add(root);
                _sockets.Add(new SocketBox { Root = root, Fill = fill, Dash = dash });
            }
        }

        // ============================== PER-FRAME ENGINE ==============================

        private readonly System.Diagnostics.Stopwatch _clock = new System.Diagnostics.Stopwatch();
        private Storyboard _runningStoryboard;

        private void StartTicking()
        {
            if (_ticking) return;
            _ticking = true;
            _clock.Restart();
            _lastRenderTime = TimeSpan.MinValue;
            try { Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnRendering; }
            catch { }
        }

        private void StopTicking()
        {
            if (!_ticking) return;
            _ticking = false;
            try { Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnRendering; }
            catch { }
        }

        private void OnRendering(object sender, object e)
        {
            try
            {
                double dt = 1.0 / 60.0;
                if (e is Microsoft.UI.Xaml.Media.RenderingEventArgs args
                    && args.RenderingTime != TimeSpan.Zero)
                {
                    if (_lastRenderTime != TimeSpan.MinValue)
                    {
                        dt = (args.RenderingTime - _lastRenderTime).TotalSeconds;
                    }
                    _lastRenderTime = args.RenderingTime;
                }
                else if (_clock.IsRunning)
                {
                    dt = _clock.Elapsed.TotalSeconds;
                    _clock.Restart();
                }
                _clock.Restart();
                Step(dt);
            }
            catch { }
        }

        /// <summary>
        /// One frame. Runs the follow loop, the landing spring or the collect arc, plus the
        /// sockets and the folder halo. Also called from every pointer sample (MoveTarget), so
        /// the deck keeps gliding even if the render tick is throttled.
        /// </summary>
        private void Step(double dt)
        {
            try
            {
                dt = Math.Clamp(dt, 1.0 / 240.0, 0.05);

                if (_animating)
                {
                    // a scripted storyboard (release puff / multi landing) owns the deck
                    StepSockets(dt);
                    StepHalo(dt);
                    return;
                }

                if (_collecting)
                {
                    StepCollect();
                    StepSockets(dt);
                    StepHalo(dt);
                    return;
                }

                if (_landing)
                {
                    StepLanding(dt);
                    StepSockets(dt);
                    StepHalo(dt);
                    return;
                }

                bool anim = _uiSettings.AnimationsEnabled;

                // FOLLOW — tau 12 ms: tight enough that the card sits under the finger.
                double k = anim ? 1.0 - Math.Exp(-dt / FollowTau) : 1.0;
                double prevX = _deckCurrent.X;
                double prevY = _deckCurrent.Y;
                _deckCurrent.X += (_deckTarget.X - _deckCurrent.X) * k;
                _deckCurrent.Y += (_deckTarget.Y - _deckCurrent.Y) * k;

                // Velocity (px/s, smoothed) feeds the tilt and the stack trail.
                float vx = (float)((_deckCurrent.X - prevX) / dt);
                float vy = (float)((_deckCurrent.Y - prevY) / dt);
                _velocity.X += (vx - _velocity.X) * 0.32f;
                _velocity.Y += (vy - _velocity.Y) * 0.32f;

                // TILT + LIFT — damped springs (they overshoot, then settle).
                double tiltTarget = anim ? Math.Clamp(HoldTilt + (_velocity.X * TiltGain), -MaxTilt, MaxTilt) : 0;
                if (anim)
                {
                    Motion.StepSpring(ref _tilt.X, ref _tilt.V, tiltTarget, TiltOmega, TiltZeta, dt);
                    Motion.StepSpring(ref _scale.X, ref _scale.V, _folderHover ? HoverScale : PickScale,
                        ScaleOmega, ScaleZeta, dt);
                }
                else
                {
                    _tilt.X = tiltTarget; _tilt.V = 0;
                    _scale.X = 1.0; _scale.V = 0;
                }

                _outsideOpacity += (_outsideTarget - _outsideOpacity) * (1.0 - Math.Exp(-dt / 0.09));
                Deck.Opacity = _outsideOpacity;
                _collapse += (0 - _collapse) * (1.0 - Math.Exp(-dt / 0.06));

                ApplyDeckTransform();
                StepSockets(dt);
                StepHalo(dt);
            }
            catch { }
        }

        private void StepLanding(double dt)
        {
            double now = _absClock.Elapsed.TotalMilliseconds;

            if (!_landSettled)
            {
                Motion.StepSpring(ref _landX.X, ref _landX.V, _landTarget.X, LandOmega, LandZeta, dt);
                Motion.StepSpring(ref _landY.X, ref _landY.V, _landTarget.Y, LandOmega, LandZeta, dt);
                Motion.StepSpring(ref _landS.X, ref _landS.V, 1.0, 26.0, 0.55, dt);
                Motion.StepSpring(ref _landR.X, ref _landR.V, 0.0, 18.0, 0.70, dt);

                _deckCurrent = new Point(_landX.X, _landY.X);
                _tilt.X = _landR.X;
                _scale.X = _landS.X;
                _velocity = Vector2.Zero;
                _collapse += (1.0 - _collapse) * (1.0 - Math.Exp(-dt / 0.05));
                ApplyDeckTransform();

                bool settled = Math.Abs(_landX.X - _landTarget.X) < 0.6
                            && Math.Abs(_landY.X - _landTarget.Y) < 0.6
                            && Math.Abs(_landX.V) < 40 && Math.Abs(_landY.V) < 40
                            && Math.Abs(_landS.X - 1.0) < 0.004
                            && Math.Abs(_landR.X) < 0.25;
                if (settled && now - _landStartedMs > 170)
                {
                    _landSettled = true;
                    _landFadeStartMs = now;
                }
            }
            else
            {
                // hand-off: the real card is already in the slot underneath, the deck dissolves
                double f = Math.Clamp((now - _landFadeStartMs) / LandFadeMs, 0, 1);
                Deck.Opacity = 1.0 - f;
                if (f >= 1.0) HideNow();
            }
        }

        private void StepCollect()
        {
            double now = _absClock.Elapsed.TotalMilliseconds;
            double t = Math.Clamp((now - _collectStartMs) / _collectDur, 0, 1);
            double e = t * t;                       // accelerating into the folder
            double u = 1.0 - e;

            double cx = (u * u * _collectFrom.X) + (2 * u * e * _collectCtrl.X) + (e * e * _collectTo.X);
            double cy = (u * u * _collectFrom.Y) + (2 * u * e * _collectCtrl.Y) + (e * e * _collectTo.Y);

            _deckCurrent = new Point(cx - (_cardW / 2.0), cy - (_cardH / 2.0));
            _tilt.X = (_collectR0 * (1.0 - e)) + (14.0 * e);
            _scale.X = _collectS0 + ((0.30 - _collectS0) * e);
            _collapse = e;
            Deck.Opacity = t < 0.72 ? 1.0 : Math.Max(0.0, 1.0 - ((t - 0.72) / 0.28));

            ApplyDeckTransform();
            if (t >= 1.0) HideNow();
        }

        private void StepSockets(double dt)
        {
            if (_sockets.Count == 0) return;
            double k = 1.0 - Math.Exp(-dt / SocketTau);
            double fade = 1.0 - Math.Exp(-dt / 0.10);
            double breath = 0.5 + 0.5 * Math.Sin(_absClock.Elapsed.TotalSeconds * (2.0 * Math.PI / 1.9));

            foreach (SocketBox b in _sockets)
            {
                if (b.Root.Visibility != Visibility.Visible) continue;

                double target = _socketsVisible && b.Active ? 1.0 : 0.0;
                b.X += (b.Tx - b.X) * k;
                b.Y += (b.Ty - b.Y) * k;
                b.W += (b.Tw - b.W) * k;
                b.H += (b.Th - b.H) * k;
                b.Opacity += (target - b.Opacity) * fade;

                Canvas.SetLeft(b.Root, b.X);
                Canvas.SetTop(b.Root, b.Y);
                b.Root.Width = b.W;
                b.Root.Height = b.H;
                b.Root.Opacity = b.Opacity;
                if (b.Faint)
                {
                    // batch footprint: a dimmed preview of the card that will land there — never a
                    // bare outline (that read as a second empty space)
                    b.Fill.Opacity = 0.34;
                    b.Dash.Opacity = 0.0;
                }
                else
                {
                    b.Fill.Opacity = 0.07 + (0.06 * breath);
                    b.Dash.Opacity = 0.55 + (0.30 * breath);
                }

                if (target <= 0.0 && b.Opacity < 0.02)
                {
                    b.Root.Visibility = Visibility.Collapsed;
                    b.Shown = false;
                    b.Opacity = 0;
                }
            }
        }

        private void StepHalo(double dt)
        {
            if (Halo.Visibility != Visibility.Visible) return;

            double target = _folderHover ? 1.0 : 0.0;
            _haloOpacity += (target - _haloOpacity) * (1.0 - Math.Exp(-dt / 0.10));
            Halo.Opacity = _haloOpacity;

            double breath = 0.5 + 0.5 * Math.Sin(_absClock.Elapsed.TotalSeconds * (2.0 * Math.PI / 1.1));
            HaloGlow.Opacity = 0.14 + (0.10 * breath);
            HaloRing.Opacity = 0.78 + (0.18 * breath);

            if (!_folderHover && _haloOpacity < 0.02)
            {
                Halo.Visibility = Visibility.Collapsed;
                Halo.Opacity = 0;
                _haloOpacity = 0;
            }
        }

        private void ApplyDeckTransform()
        {
            // POSITION VIA CANVAS, NOT A TRANSLATE TRANSFORM: Canvas.Left/Top is what XAML lays
            // out from, so nothing (layout pass, container recycling) can ignore it. The
            // CompositeTransform below carries rotation and scale only.
            Canvas.SetLeft(Deck, _deckCurrent.X);
            Canvas.SetTop(Deck, _deckCurrent.Y);
            DeckTransform.Rotation = _tilt.X;
            DeckTransform.ScaleX = _scale.X;
            DeckTransform.ScaleY = _scale.X;

            // Depth cue grows with the lift: a picked-up deck reads as "closer to the glass".
            double lift = Math.Clamp((_scale.X - 0.9) / 0.165, 0.0, 1.0);
            ShadowFar.Opacity = 0.07 + (0.05 * lift);
            ShadowNear.Opacity = 0.12 + (0.07 * lift);

            // STACK + TRAIL: tucked cards sit a few px behind the front one and lag by a few ms
            // per depth, so a moving stack leaves a soft trail that settles when it stops.
            for (int i = 0; i < _cards.Length; i++)
            {
                if (_cards[i].Visibility != Visibility.Visible) continue;

                double depth = Math.Min(i, StackX.Length - 1);
                double lagX = Math.Clamp(_velocity.X * TrailSeconds * (depth + 1), -MaxTrail, MaxTrail);
                double lagY = Math.Clamp(_velocity.Y * TrailSeconds * (depth + 1), -MaxTrail, MaxTrail);
                double open = 1.0 - _collapse;          // 1 = stacked, 0 = folded onto the front

                _cardTransforms[i].TranslateX = (StackX[i] * open) - lagX;
                _cardTransforms[i].TranslateY = (StackY[i] * open) - lagY;
                double cardScale = 1.0 - ((1.0 - StackScale[i]) * open);
                _cardTransforms[i].ScaleX = cardScale;
                _cardTransforms[i].ScaleY = cardScale;
                // a hint of rotation per depth, kept small so the stack reads as "neat"
                _cardTransforms[i].Rotation = i == 0 ? 0 : StackTilt[i] * 0.35 * (_tilt.X >= 0 ? 1 : -1);
            }
        }

        // ============================== SCRIPTED ANIMATIONS ==============================

        /// <summary>
        /// Landing on the slot the card was dropped on: the deck SPRINGS into the target rect
        /// (with a little overshoot), squares up and dissolves there — the real card underneath
        /// pops at the same moment, so the deck visibly "becomes" the card in the grid.
        /// </summary>
        public Task PlayLandAsync(Rect targetRect)
        {
            try
            {
                if (!_uiSettings.AnimationsEnabled) { HideNow(); return Task.CompletedTask; }
                ++_animationGeneration;
                StopStoryboard();
                _animating = false;
                _collecting = false;
                HideInsertion();
                BeginLanding(targetRect);
                StartTicking();
            }
            catch { HideNow(); }
            return Task.CompletedTask;
        }

        /// <summary>
        /// Drag cancelled (ESC / dropped outside): the deck springs home to the slot it came
        /// from and dissolves there, so the user sees the items return.
        /// </summary>
        public Task PlayReturnAsync(Rect originRect)
        {
            try
            {
                if (!_uiSettings.AnimationsEnabled) { HideNow(); return Task.CompletedTask; }
                ++_animationGeneration;
                StopStoryboard();
                _animating = false;
                _collecting = false;
                HideInsertion();
                BeginLanding(originRect);
                _landingCancel = true;
                StartTicking();
            }
            catch { HideNow(); }
            return Task.CompletedTask;
        }

        private void BeginLanding(Rect targetRect)
        {
            // Land exactly over the target slot (top-left), at 1:1 card size: the deck and the
            // real card must be indistinguishable at the moment of the hand-off.
            double tx = targetRect.Width > 1
                ? targetRect.X + ((targetRect.Width - _cardW) / 2.0)
                : targetRect.X;
            double ty = targetRect.Height > 1
                ? targetRect.Y + ((targetRect.Height - _cardH) / 2.0)
                : targetRect.Y;

            _landing = true;
            _landingCancel = false;
            _landSettled = false;
            _landFadeStartMs = -1;
            _landStartedMs = _absClock.Elapsed.TotalMilliseconds;
            _landTarget = new Point(tx, ty);

            // Carry a little of the release momentum into the spring (capped so a fast flick
            // cannot overshoot across two cells).
            _landX = new Spring1 { X = _deckCurrent.X, V = Math.Clamp(_velocity.X * 0.35, -420, 420) };
            _landY = new Spring1 { X = _deckCurrent.Y, V = Math.Clamp(_velocity.Y * 0.35, -420, 420) };
            _landS = new Spring1 { X = _scale.X, V = _scale.V };
            _landR = new Spring1 { X = _tilt.X, V = 0 };
            _velocity = Vector2.Zero;
            _collapse = 0;
            Deck.Opacity = 1.0;

            _folderHover = false;
            Halo.Visibility = Visibility.Collapsed;
            Halo.Opacity = 0;
            _haloOpacity = 0;
        }

        /// <summary>
        /// MULTI LANDING: the stack SPLITS — each carried card flies to its own slot, shrinking
        /// to 1:1 and dissolving a beat after the previous one. That is the "the cards go to
        /// their places" ending a multi-item drop needs.
        /// </summary>
        public async Task PlayLandStackAsync(IReadOnlyList<Windows.Foundation.Rect> targets)
        {
            int generation = ++_animationGeneration;
            if (!_uiSettings.AnimationsEnabled || targets == null || targets.Count == 0)
            {
                HideNow();
                return;
            }
            try
            {
                StopTicking();
                StopStoryboard();
                _animating = true;
                HideInsertion();

                var sb = new Storyboard();
                int n = Math.Min(_cards.Length, targets.Count);
                for (int i = 0; i < n; i++)
                {
                    if (_cards[i].Visibility != Visibility.Visible) continue;

                    Windows.Foundation.Rect t = targets[i];
                    double toX = t.X - _deckCurrent.X + Math.Max(0, (t.Width - _cardW) / 2.0);
                    double toY = t.Y - _deckCurrent.Y + Math.Max(0, (t.Height - _cardH) / 2.0);
                    double delay = i * 26;
                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

                    AddCardAnim(sb, i, "TranslateX", _cardTransforms[i].TranslateX, toX, 300, delay, ease);
                    AddCardAnim(sb, i, "TranslateY", _cardTransforms[i].TranslateY, toY, 300, delay, ease);
                    AddCardAnim(sb, i, "ScaleX", _cardTransforms[i].ScaleX, 0.98, 300, delay, ease);
                    AddCardAnim(sb, i, "ScaleY", _cardTransforms[i].ScaleY, 0.98, 300, delay, ease);

                    var fade = new DoubleAnimation
                    {
                        From = 1.0,
                        To = 0.0,
                        BeginTime = TimeSpan.FromMilliseconds(200 + delay),
                        Duration = new Duration(TimeSpan.FromMilliseconds(130)),
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
                    };
                    Storyboard.SetTarget(fade, _cards[i]);
                    Storyboard.SetTargetProperty(fade, "Opacity");
                    sb.Children.Add(fade);
                }

                AddDeckAnim(sb, "Rotation", _tilt.X, 0.0, 220, EasingMode.EaseOut);
                AddDeckAnim(sb, "ScaleX", _scale.X, 1.0, 220, EasingMode.EaseOut);
                AddDeckAnim(sb, "ScaleY", _scale.X, 1.0, 220, EasingMode.EaseOut);
                await RunStoryboardAsync(sb, 900);
            }
            catch { }
            if (generation == _animationGeneration) HideNow();
        }

        private void AddCardAnim(Storyboard sb, int cardIndex, string property, double from, double to,
            double durationMs, double delayMs, EasingFunctionBase ease)
        {
            var anim = new DoubleAnimation
            {
                From = from,
                To = to,
                BeginTime = TimeSpan.FromMilliseconds(delayMs),
                Duration = new Duration(TimeSpan.FromMilliseconds(durationMs)),
                EasingFunction = ease,
            };
            Storyboard.SetTarget(anim, _cards[cardIndex]);
            Storyboard.SetTargetProperty(anim, "(UIElement.RenderTransform).(CompositeTransform." + property + ")");
            sb.Children.Add(anim);
        }

        /// <summary>
        /// "Collected" into a folder card: the deck accelerates along an arc into the folder's
        /// centre while shrinking into it (to 0.30) and turning 14°, then dissolves — the folder
        /// card then plays its own gulp (PlayGroupLandingPulse), so the batch reads as having
        /// fallen INTO the folder.
        /// </summary>
        public Task PlayCollectAsync(Rect targetRect, double targetWidth, double targetHeight)
        {
            try
            {
                if (!_uiSettings.AnimationsEnabled) { HideNow(); return Task.CompletedTask; }
                ++_animationGeneration;
                StopStoryboard();
                _animating = false;
                _landing = false;
                HideInsertion();

                _collecting = true;
                _collectStartMs = _absClock.Elapsed.TotalMilliseconds;
                _collectDur = CollectMs;
                _collectFrom = new Point(_deckCurrent.X + (_cardW / 2.0), _deckCurrent.Y + (_cardH / 2.0));
                _collectTo = new Point(targetRect.X + (targetRect.Width / 2.0), targetRect.Y + (targetRect.Height / 2.0));

                double dx = _collectTo.X - _collectFrom.X;
                double dy = _collectTo.Y - _collectFrom.Y;
                double len = Math.Max(1.0, Math.Sqrt((dx * dx) + (dy * dy)));
                // arc: bulge upwards and slightly forward, so the card visibly "falls" into it
                _collectCtrl = new Point(
                    _collectFrom.X + (dx * 0.5) + ((dx >= 0 ? 1.0 : -1.0) * 0.16 * len),
                    _collectFrom.Y + (dy * 0.5) - (0.20 * len));
                _collectS0 = _scale.X;
                _collectR0 = _tilt.X;
                _velocity = Vector2.Zero;

                _folderHover = false;
                Halo.Visibility = Visibility.Collapsed;
                Halo.Opacity = 0;
                _haloOpacity = 0;

                StartTicking();
            }
            catch { HideNow(); }
            return Task.CompletedTask;
        }

        /// <summary>
        /// Release puff (drop on empty space with no target slot): a short "puff" — the deck
        /// swells slightly, tilts upright and dissolves as the grid cards land.
        /// </summary>
        public async Task PlayReleaseAsync()
        {
            int generation = ++_animationGeneration;
            if (!_uiSettings.AnimationsEnabled) { HideNow(); return; }
            try
            {
                StopTicking();
                StopStoryboard();
                _animating = true;
                HideInsertion();
                var sb = new Storyboard();
                AddKeyedDeckAnim(sb, "ScaleX", new[] { (0d, _scale.X), (80d, _scale.X * 1.07), (250d, _scale.X * 0.90) });
                AddKeyedDeckAnim(sb, "ScaleY", new[] { (0d, _scale.X), (80d, _scale.X * 1.07), (250d, _scale.X * 0.90) });
                AddDeckAnim(sb, "Rotation", _tilt.X, HoldTilt + 2.0, 250, EasingMode.EaseOut);
                AddDeckOpacityAnim(sb, 1.0, 0.0, 130, 140);
                await RunStoryboardAsync(sb, 700);
            }
            catch { }
            if (generation == _animationGeneration) HideNow();
        }

        // ============================== HELPERS ==============================

        /// <summary>Tears the deck down immediately (no animation).</summary>
        public void HideNow()
        {
            ++_animationGeneration;
            StopTicking();
            StopStoryboard();
            HideInsertion();
            foreach (SocketBox b in _sockets)
            {
                b.Root.Visibility = Visibility.Collapsed;
                b.Opacity = 0;
                b.Shown = false;
                b.Active = false;
            }
            Halo.Visibility = Visibility.Collapsed;
            Halo.Opacity = 0;
            _haloOpacity = 0;
            _folderHover = false;
            _landing = false;
            _collecting = false;
            _landSettled = false;
            Deck.Visibility = Visibility.Collapsed;
            Deck.Opacity = 1;
            _animating = false;
            foreach (Image image in _images) image.Source = null;
            try { DeckHidden?.Invoke(); } catch { }
        }

        /// <summary>
        /// Stops the running storyboard and clears the values it left on the deck transform,
        /// so the per-frame loop can write those properties locally again.
        /// </summary>
        private void StopStoryboard()
        {
            _storyboardGuard?.Stop();
            _storyboardGuard = null;
            var completion = _storyboardCompletion;
            _storyboardCompletion = null;
            completion?.TrySetResult(false);
            try
            {
                _runningStoryboard?.Stop();
            }
            catch { }
            _runningStoryboard = null;
            try
            {
                DeckTransform.ClearValue(CompositeTransform.TranslateXProperty);
                DeckTransform.ClearValue(CompositeTransform.TranslateYProperty);
                DeckTransform.ClearValue(CompositeTransform.RotationProperty);
                DeckTransform.ClearValue(CompositeTransform.ScaleXProperty);
                DeckTransform.ClearValue(CompositeTransform.ScaleYProperty);
                Deck.ClearValue(UIElement.OpacityProperty);
            }
            catch { }
        }

        private Task RunStoryboardAsync(Storyboard sb, int timeoutMs)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _storyboardCompletion = tcs;
            _runningStoryboard = sb;
            sb.Completed += (s, e) =>
            {
                if (ReferenceEquals(_runningStoryboard, sb))
                {
                    _storyboardGuard?.Stop();
                    _storyboardGuard = null;
                    _storyboardCompletion = null;
                }
                tcs.TrySetResult(true);
            };
            sb.Begin();

            // Safety net: a storyboard that never completes must not wedge the drag teardown.
            try
            {
                var guard = DispatcherQueue.CreateTimer();
                _storyboardGuard = guard;
                guard.Interval = TimeSpan.FromMilliseconds(timeoutMs);
                guard.IsRepeating = false;
                guard.Tick += (s, e) =>
                {
                    guard.Stop();
                    tcs.TrySetResult(false);
                };
                guard.Start();
            }
            catch { }
            return tcs.Task;
        }

        private void AddDeckAnim(
            Storyboard sb, string property, double from, double to,
            double durationMs, EasingMode mode, double exponent = 0)
        {
            var anim = new DoubleAnimation
            {
                From = from,
                To = to,
                Duration = new Duration(TimeSpan.FromMilliseconds(durationMs))
            };
            anim.EasingFunction = exponent > 0
                ? new ExponentialEase { EasingMode = mode, Exponent = exponent }
                : new CubicEase { EasingMode = mode };
            Storyboard.SetTarget(anim, Deck);
            // Translation is expressed as the Canvas position (see ApplyDeckTransform).
            Storyboard.SetTargetProperty(anim,
                property == "TranslateX" ? "(Canvas.Left)"
                : property == "TranslateY" ? "(Canvas.Top)"
                : DeckPropertyPath(property));
            sb.Children.Add(anim);
        }

        private void AddKeyedDeckAnim(
            Storyboard sb, string property, (double TimeMs, double Value)[] frames)
        {
            var anim = new DoubleAnimationUsingKeyFrames();
            foreach ((double timeMs, double value) in frames)
            {
                if (timeMs <= 0)
                {
                    anim.KeyFrames.Add(new DiscreteDoubleKeyFrame
                    {
                        KeyTime = TimeSpan.Zero,
                        Value = value
                    });
                }
                else
                {
                    anim.KeyFrames.Add(new EasingDoubleKeyFrame
                    {
                        KeyTime = TimeSpan.FromMilliseconds(timeMs),
                        Value = value,
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                    });
                }
            }
            Storyboard.SetTarget(anim, Deck);
            Storyboard.SetTargetProperty(anim, DeckPropertyPath(property));
            sb.Children.Add(anim);
        }

        private void AddDeckOpacityAnim(Storyboard sb, double from, double to, double beginMs, double durationMs)
        {
            var anim = new DoubleAnimation
            {
                From = from,
                To = to,
                BeginTime = TimeSpan.FromMilliseconds(beginMs),
                Duration = new Duration(TimeSpan.FromMilliseconds(durationMs)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            Storyboard.SetTarget(anim, Deck);
            Storyboard.SetTargetProperty(anim, "Opacity");
            sb.Children.Add(anim);
        }

        private static string DeckPropertyPath(string property)
            => "(UIElement.RenderTransform).(CompositeTransform." + property + ")";

        /// <summary>
        /// Sizes the two translucent shadow layers that sit behind the deck, so the stacked
        /// cards read as "lifted off the grid".
        /// </summary>
        private void ApplyDepthShadow()
        {
            try
            {
                ShadowFar.Width = _cardW + 16;
                ShadowFar.Height = _cardH + 18;
                ShadowNear.Width = _cardW + 8;
                ShadowNear.Height = _cardH + 10;

                if (ShadowFar.RenderTransform is CompositeTransform far)
                {
                    far.TranslateX = -8;
                    far.TranslateY = 16;
                }
                if (ShadowNear.RenderTransform is CompositeTransform near)
                {
                    near.TranslateX = -4;
                    near.TranslateY = 7;
                }
            }
            catch { }
        }
    }
}
