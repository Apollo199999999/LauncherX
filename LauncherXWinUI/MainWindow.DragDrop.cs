using LauncherXWinUI.Classes;
using LauncherXWinUI.Controls;
using LauncherXWinUI.Controls.GridViewItems;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.Foundation;

namespace LauncherXWinUI
{
    /// <summary>
    /// Partial of MainWindow holding the DRAG &amp; DROP ANIMATION layer.
    ///
    /// The animation redesign replaced the old "one rasterised stacked bitmap installed through
    /// DragUIOverride.SetContentFromSoftwareBitmap" approach with a live XAML deck
    /// (Controls/DragGhostLayer) driven from the native drag events:
    ///
    ///   DragItemsStarting  Ã¢â€ â€™ capture the cards, start the deck (pick-up beat)
    ///   DragOver           Ã¢â€ â€™ feed the pointer (smoothed follow), glide the insertion bar,
    ///                        magnetically pull the deck onto a hovered group card
    ///   Drop (on a group)  Ã¢â€ â€™ the deck is COLLECTED into the card, then the card pulses
    ///   Drop (elsewhere)   Ã¢â€ â€™ the deck puffs and dissolves as the grid cards land
    ///   DropResult = None  Ã¢â€ â€™ the deck flies home (cancelled with ESC / dropped outside)
    ///
    /// Everything here is visual-only: the drop RULES (what may be dropped where, the undo
    /// snapshots and the persistence) stay exactly where they were, in MainWindow.xaml.cs.
    /// </summary>
    public sealed partial class MainWindow : WinUIEx.WindowEx
    {
        // ---- deck state ---------------------------------------------------------------
        private Popup _dragGhostPopup;   // retained for API compatibility; the deck is hosted in GhostHost
        private DragGhostLayer _dragGhost;
        private readonly List<ImageSource> _dragSnapshots = new List<ImageSource>();
        private Rect _dragOriginRect;               // grabbed card's slot (window coords)
        private Point _dragGrabOffset;              // pointer offset inside the grabbed card
        private bool _dragGhostReady;
        private int _dragVisualGeneration;
        private bool _dragOutsideWindow;

        // Last pointer position in WINDOW coordinates. DragItemsStarting carries no pointer
        // position, so it is tracked continuously by the grid's pointer path and read here to
        // anchor the deck exactly under the cursor.
        private Point _lastPointerWindow;
        private bool _lastPointerWindowValid;

        /// <summary>Records the pointer in window coordinates (called from the grid's pointer path).</summary>
        internal void RememberPointerWindow(Point p)
        {
            _lastPointerWindow = p;
            _lastPointerWindowValid = true;
        }

        private void EnsureDragGhostLayer()
        {
            if (_dragGhost != null) return;
            try
            {
                _dragGhost = new DragGhostLayer
                {
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                };

                // IN-WINDOW HOST (not a Popup): the deck's coordinates must be the same content
                // coordinates used by every hit-test. A Popup lives in screen space, which is how
                // the deck could end up drawn in the corner of the window instead of under the
                // cursor.
                if (GhostHost != null)
                {
                    Canvas.SetLeft(_dragGhost, 0);
                    Canvas.SetTop(_dragGhost, 0);
                    GhostHost.Children.Add(_dragGhost);

                    // CANCEL THE HOST'S OWN OFFSET: GhostHost lives inside the page (which is inset
                    // from the window content). Measured at runtime it is (8, 29) px, so every pad,
                    // ring and the deck were drawn that much below-right of their real slot — the
                    // drop pad sat on the card below and the folder ring hung under the folder.
                    // After this the layer's coordinates ARE window-content coordinates.
                    if (this.Content is UIElement contentRoot)
                    {
                        try
                        {
                            Point hostOrigin = GhostHost.TransformToVisual(contentRoot).TransformPoint(new Point(0, 0));
                            Canvas.SetLeft(_dragGhost, -hostOrigin.X);
                            Canvas.SetTop(_dragGhost, -hostOrigin.Y);
                            Classes.DiagnosticsLog.Write("ghost layer offset corrected by " + (int)hostOrigin.X + "," + (int)hostOrigin.Y);
                        }
                        catch { }
                    }
                }

                // The layer closes itself once a landing/release/return animation finishes.
                _dragGhost.DeckHidden += () =>
                {
                    try { if (GhostHost != null) GhostHost.Visibility = Visibility.Visible; } catch { }
                };

                // (diagnostic probe removed: it proved the ghost host sits exactly at the
                // window-content origin, so the deck's coordinate space is not the problem)
            }
            catch { }
        }

        /// <summary>
        /// Window-space top-left of an element (same space as the ghost layer). Two-step
        /// transform with a fallback: <c>TransformToVisual(null)</c> can fail for an element
        /// deep inside a virtualised panel, and a silent (0,0) fallback used to pin the whole
        /// drag deck to the top-left corner of the window.
        /// </summary>
        private Point ElementTopLeftInWindow(FrameworkElement element)
        {
            try
            {
                return element.TransformToVisual(null).TransformPoint(new Point(0, 0));
            }
            catch { }
            try
            {
                Point inGrid = element.TransformToVisual(ItemsGridView).TransformPoint(new Point(0, 0));
                return ItemsGridView.TransformToVisual(null).TransformPoint(inGrid);
            }
            catch { }
            return new Point(double.NaN, double.NaN);
        }

        private Rect ElementRectInWindow(FrameworkElement element)
        {
            Point tl = ElementTopLeftInWindow(element);
            return new Rect(tl.X, tl.Y, element.ActualWidth, element.ActualHeight);
        }
        /// <summary>
        /// Starts the animated deck for an internal drag: snapshots the cards (while they are
        /// still at full brightness), positions the deck exactly over the grabbed card and
        /// fades the originals back so the slots stay visible.
        /// </summary>
        internal async Task BeginDragVisualAsync(
            IReadOnlyList<FrameworkElement> sources, int totalCount)
        {
            ResetDragVisualState();
            int generation = _dragVisualGeneration;
            try
            {
                if (sources == null || sources.Count == 0) return;

                // ------------------------------------------------------------------
                // CURSOR-FOLLOWING VISUAL = THE OS DRAG IMAGE, NOT A XAML DECK.
                //
                // Measured on Windows 11 / WinAppSDK 1.8: while a ListView drag gesture runs,
                // the app's UI thread stops servicing DispatcherQueue timers, the
                // CompositionTarget.Rendering tick AND plain background timers. The window keeps
                // painting (the compositor is independent) but in-process code is frozen until
                // the drop. A XAML deck therefore gets one pointer sample and then hangs in
                // place Ã¢â‚¬â€ the reported "the icon locks and does not follow the mouse".
                //
                // The drag image the shell draws for the gesture lives outside that modal loop,
                // so it stays glued to the cursor at full rate (this is what Explorer does, and
                // what makes an Android launcher's lift feel alive). The deck is disabled; the
                // grabbed card is dimmed and the shell image does the following. Everything that
                // happens after the gesture Ã¢â‚¬â€ neighbour glide, settle, folder absorb, landing Ã¢â‚¬â€
                // still runs here, because the UI thread is alive again by then.
                // ------------------------------------------------------------------
                FrameworkElement grabbed = sources[0];
                // THE VISIBLE CARD, not the ListView item: the item is ~20 px taller than the card
                // it paints, so a deck measured from the item hung over the row below ("the lifted
                // card overlaps the card underneath").
                FrameworkElement grabbedCard = CardElementOf(grabbed);
                _dragOriginRect = ElementRectInWindow(grabbedCard);
                _dragCardSize = new Size(
                    grabbedCard.ActualWidth > 1 ? grabbedCard.ActualWidth : (grabbed.ActualWidth > 1 ? grabbed.ActualWidth : 96),
                    grabbedCard.ActualHeight > 1 ? grabbedCard.ActualHeight : (grabbed.ActualHeight > 1 ? grabbed.ActualHeight : 96));

                // The ListView ITEM carries empty space below the card it paints (measured on
                // screen: the folder glass ends ~12 px before the item does). A deck sized from the
                // item therefore hangs over the card underneath — the reported "the lifted card
                // overlaps the card below it". Trim that slack so the deck is the visible card.
                double itemSlack = Math.Clamp(_dragCardSize.Height * 0.06, 0, 14);
                if (_dragCardSize.Height > 60 && itemSlack > 1)
                {
                    _dragCardSize = new Size(_dragCardSize.Width, _dragCardSize.Height - itemSlack);
                    _dragOriginRect = new Rect(_dragOriginRect.X, _dragOriginRect.Y, _dragOriginRect.Width,
                        Math.Max(24, _dragOriginRect.Height - itemSlack));
                }

                // ORIGIN SANITY: with a MULTI-SELECT drag the ListView detaches the grabbed item
                // for the duration of the gesture, so its container can report a zero/Ã¥Å½Å¸Ã§â€šÂ¹ rect.
                // A degenerate origin is what used to put the deck in the window's top-left
                // corner: fall back to the pointer position whenever the rect cannot be trusted.
                bool degenerate = !(_dragOriginRect.Width > 8)
                    || !(_dragOriginRect.Height > 8)
                    || (_dragOriginRect.X < 4 && _lastPointerWindow.X > 60)
                    || (_dragOriginRect.Y < 4 && _lastPointerWindow.Y > 60);
                if (degenerate && _lastPointerWindowValid)
                {
                    _dragOriginRect = new Rect(
                        _lastPointerWindow.X - (_dragCardSize.Width / 2.0),
                        _lastPointerWindow.Y - (_dragCardSize.Height / 2.0),
                        _dragCardSize.Width,
                        _dragCardSize.Height);
                    Classes.DiagnosticsLog.Write("deck origin degenerate -> pointer fallback");
                }

                if (double.IsNaN(_dragOriginRect.X))
                {
                    Point anchor = _lastPointerWindowValid ? _lastPointerWindow : new Point(0, 0);
                    _dragOriginRect = new Rect(anchor.X - (_dragCardSize.Width / 2.0),
                                               anchor.Y - (_dragCardSize.Height / 2.0),
                                               _dragCardSize.Width, _dragCardSize.Height);
                }

                if (_lastPointerWindowValid)
                {
                    double gx = Math.Clamp(_lastPointerWindow.X - _dragOriginRect.X, 0, Math.Max(1, _dragCardSize.Width));
                    double gy = Math.Clamp(_lastPointerWindow.Y - _dragOriginRect.Y, 0, Math.Max(1, _dragCardSize.Height));
                    _dragGrabOffset = new Point(gx, gy);
                }
                else
                {
                    _dragGrabOffset = new Point(_dragCardSize.Width / 2.0, _dragCardSize.Height / 2.0);
                }

                EnsureDragGhostLayer();
                if (_dragGhost != null)
                {
                    var contentElement = this.Content as FrameworkElement;                    // SNAPSHOTS: the captured card is a GPU texture (no live control to keep in
                    // sync while the pointer moves), so the deck can glide at pointer rate.
                    var snapshots = new List<ImageSource>();
                    // ONLY THE TOP CARD IS DRAWN IN THE DECK. The other carried cards stay in the
                    // grid (they shift with the preview until the drop), so drawing them here too
                    // produced a phantom duplicate of the same tile. The count badge conveys how
                    // many cards the stack carries.
                    foreach (FrameworkElement source in sources)
                    {
                        if (snapshots.Count == 5) break;
                        try
                        {
                            var rtb = new RenderTargetBitmap();
                            await rtb.RenderAsync(CardElementOf(source));
                            if (generation != _dragVisualGeneration) return;
                            if (rtb.PixelWidth > 0 && rtb.PixelHeight > 0) snapshots.Add(rtb);
                        }
                        catch { }
                    }

                    if (snapshots.Count > 0)
                    {
                        _dragSnapshots.Clear();
                        _dragSnapshots.AddRange(snapshots);

                        double contentW = (this.Content as FrameworkElement)?.ActualWidth ?? 0;
                        double contentH = (this.Content as FrameworkElement)?.ActualHeight ?? 0;
                        if (contentW <= 1 || contentH <= 1)
                        {
                            contentW = _dragOriginRect.X + _dragOriginRect.Width + 64;
                            contentH = _dragOriginRect.Y + _dragOriginRect.Height + 64;
                        }

                        _dragGhost.SetOutside(false);
                        _dragGhost.Width = Math.Max(1, contentW);
                        _dragGhost.Height = Math.Max(1, contentH);
                        _dragGhost.Prepare(_dragSnapshots, totalCount, _dragOriginRect, _dragGrabOffset, contentW, contentH);
                        _dragGhostReady = true;
                        Classes.DiagnosticsLog.Write("deck ready cards=" + snapshots.Count + " total=" + totalCount);

                        // SNAP TO THE CURSOR IMMEDIATELY: the snapshot capture is async, so the
                        // first hook samples can arrive before the deck exists. Without this the
                        // deck would flash at its creation point before it starts following.
                        if (_lastPointerWindowValid) MoveDeckTo(_lastPointerWindow);
                    }
                }

                // ORIGIN TREATMENT DEPENDS ON THE DECK: hide the real cards only when the deck is
                // actually on screen to replace them; otherwise keep them visible but dimmed. A
                // missing deck must never leave an invisible item.
                // ONLY THE TOP CARD LEAVES ITS SLOT: hiding the whole batch opened as many holes
                // as cards and only one of them can carry the drop guide. The remaining carried
                // cards behave like normal cards (they shift with the preview) until the drop.
                if (_dragGhostReady) HideReorderOrigins(sources);
                else DimReorderOrigins(sources, 0.55);
                await Task.CompletedTask;            }
            catch
            {
                if (generation == _dragVisualGeneration)
                {
                    _dragGhostReady = false;
                    RestoreDragOrigins();
                    _dragGhost?.HideNow();
                }
            }
        }

        private Size _dragCardSize = new Size(96, 96);

        // ============================== CUSTOM DRAG SESSION ==============================
        //
        // WHY A CUSTOM GESTURE (user report: "the dragged icon locks in the corner and does not
        // follow the mouse; it must stay under the cursor like a Xiaomi/Huawei launcher"):
        //
        // Windows runs a modal loop for the duration of a native drag. Measured here: while that
        // loop is active, the app's dispatcher timers, CompositionTarget.Rendering and even plain
        // background timers stop firing, while the compositor keeps painting. A XAML visual can
        // therefore get ONE pointer sample and then hangs Ã¢â‚¬â€ it physically cannot follow the mouse.
        //
        // The gesture is cancelled (DragItemsStarting.Cancel) and re-implemented with a low-level
        // mouse hook, which is delivered on the app's (free) message pump. The deck then follows
        // the cursor every few milliseconds, the neighbours re-flow live, and the drop is decided
        // by our own hit-testing Ã¢â‚¬â€ the launcher behaviour the user asked for.
        private GlobalMouseHook _dragHook;
        private List<object> _customDragItems;
        private bool _customDragActive;
        private Point _customDragLast;
        private int _hookMoves;
        private bool _dragVisualStarted;
        private List<FrameworkElement> _pendingDragSources = new List<FrameworkElement>();
        private Point _dragPressPoint;

        // ------------------------------------------------------------------ legacy entry points
        // These three names are kept as thin delegating wrappers: the real gesture lives in
        // MainWindow.DragSession.cs (one state machine, one source of truth).

        internal void StartCustomDrag(IReadOnlyList<FrameworkElement> sources, IReadOnlyList<object> items)
            => BeginDragSession(sources, items);

        internal void AcceptCustomDragPointer(Windows.Foundation.Point p) => DragSessionPointer(p);

        private void FinishCustomDrag(bool commit) => EndSession(commit, restoreVisuals: true);


        /// <summary>True when the point sits in the middle of the card (the "combine" zone).</summary>
        private bool IsCenterOf(FrameworkElement card, Point windowPoint)
        {
            try
            {
                Point origin = ElementTopLeftInWindow(card);
                double x = windowPoint.X - origin.X;
                double y = windowPoint.Y - origin.Y;
                return x > card.ActualWidth * 0.24 && x < card.ActualWidth * 0.76
                    && y > card.ActualHeight * 0.18 && y < card.ActualHeight * 0.82;
            }
            catch { }
            return false;
        }

        /// <summary>Screen (physical px) Ã¢â€ â€™ window content DIPs.</summary>
        private bool ScreenToContent(int screenX, int screenY, out Point point)
        {
            point = default;
            try
            {
                IntPtr hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id);
                if (hwnd == IntPtr.Zero) return false;
                var wp = new Win32Point { X = screenX, Y = screenY };
                if (!ScreenToClient(hwnd, ref wp)) return false;

                // SCALE FROM MEASUREMENT, NOT FROM THE RUNTIME PROPERTY.
                //
                // XamlRoot.RasterizationScale can disagree with the real pixel/DIP ratio (a
                // per-monitor DPI window, a remote session, a scaled display). Dividing by a
                // wrong scale compresses every position towards the top-left Ã¢â‚¬â€ which is exactly
                // "the card goes to the top-left corner and slides there". Deriving the factor
                // from the physical client rect and the content's DIP size cannot be wrong: if
                // the two disagree, the measurement wins.
                double scaleX = 1.0, scaleY = 1.0;
                try
                {
                    if (GetClientRect(hwnd, out Win32Rect client) && client.Right > 1 && client.Bottom > 1)
                    {
                        var contentElement = this.Content as FrameworkElement;
                        double contentW = contentElement?.ActualWidth ?? 0;
                        double contentH = contentElement?.ActualHeight ?? 0;
                        if (contentW > 1) scaleX = client.Right / contentW;
                        if (contentH > 1) scaleY = client.Bottom / contentH;
                    }
                }
                catch { }

                // Sanity: a wild factor means the measurement is unusable Ã¢â‚¬â€ fall back to XAML's.
                if (scaleX < 0.5 || scaleX > 4) scaleX = ContentScaleFallback();
                if (scaleY < 0.5 || scaleY > 4) scaleY = ContentScaleFallback();

                point = new Point(wp.X / scaleX, wp.Y / scaleY);
                return true;
            }
            catch { }
            return false;
        }

        private double ContentScaleFallback()
        {
            try
            {
                double scale = (this.Content as FrameworkElement)?.XamlRoot?.RasterizationScale ?? 1.0;
                return scale > 0 ? scale : 1.0;
            }
            catch { return 1.0; }
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct Win32Rect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hWnd, out Win32Rect rect);

                private void ResetDragVisualState()
        {
            ++_dragVisualGeneration;
            StopDeckPointerPump();
            RestoreDragOrigins();
            _dragGhost?.HideNow();
            _dragGhostReady = false;
            _dragOutsideWindow = false;
            _dragSnapshots.Clear();
        }

        /// <summary>
        /// The cards the deck carries are hidden in the grid (not merely dimmed): their slots
        /// stay where they are, and the neighbours glide over them, so the grid visibly closes
        /// behind the lifted card Ã¢â‚¬â€ the launcher "pick up" behaviour.
        /// </summary>
        private void DimDragOrigins(IReadOnlyList<FrameworkElement> sources)
        {
            HideReorderOrigins(sources);
        }

        private void RestoreDragOrigins()
        {
            ShowReorderOrigins(Classes.Motion.QuickMs);
        }
        // ============================== POINTER PUMP ==============================
        //
        // THE BUG THIS FIXES (user: "the item's icon locks at the top-left of the window and it
        // does not feel alive; it must stay under the mouse like a Xiaomi/Huawei launcher"):
        //
        // A ListView's built-in drag/reorder gesture does NOT raise XAML DragOver events on the
        // grid in this Windows App SDK build. DragItemsStarting fires, Drop fires Ã¢â‚¬â€ nothing in
        // between does. The old design fed the deck from DragOver, so the deck received exactly
        // ZERO pointer updates and stayed frozen where it was created.
        //
        // The deck is now driven by a 15 ms pump that reads the PHYSICAL cursor and moves the
        // deck towards it every frame. The OS visual is hidden for the whole gesture, so what
        // the user sees is the deck glued to the cursor at refresh rate regardless of what the
        // drag infrastructure decides to report.
        private Microsoft.UI.Dispatching.DispatcherQueueTimer _deckPointerPump;

        internal void StartDeckPointerPump()
        {
            try
            {
                StopDeckPointerPump();

                // BACKGROUND PROBE removed: it only existed to prove that the UI thread is frozen
                // during the OS drag loop, which the measurement confirmed.

                // TWO SOURCES, ON PURPOSE:
                //   * CompositionTarget.Rendering fires with the compositor clock Ã¢â‚¬â€ it keeps
                //     ticking while the OS drag loop is modal (a DispatcherQueueTimer can be
                //     starved there, which is exactly how a drag visual ends up frozen).
                //   * the dispatcher timer is the fallback for the opposite case (rendering
                //     throttled while the window is occluded).
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += OnDeckRenderTick;

                var timer = DispatcherQueue.CreateTimer();
                timer.Interval = TimeSpan.FromMilliseconds(15);
                timer.IsRepeating = true;
                timer.Tick += (_, _) => PumpDeckPointer();
                _deckPointerPump = timer;
                timer.Start();
            }
            catch { }
        }

        internal void StopDeckPointerPump()
        {
            try { _bgProbe?.Dispose(); } catch { }
            _bgProbe = null;
            try
            {
                Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnDeckRenderTick;
            }
            catch { }
            try
            {
                _deckPointerPump?.Stop();
            }
            catch { }
            _deckPointerPump = null;
        }

        private void OnDeckRenderTick(object sender, object e)
        {
            // Per-frame deck tracking is cheap (one cursor read + two transform writes); the
            // heavier reorder hit-test is throttled inside PumpDeckPointer.
            PumpDeckPointer();
        }

        // LAUNCHERX_DIAG=1: proves whether the pump is starved while the OS drag loop runs.
        private int _deckPumpTicks;

        private void DiagPumpTick()
        {
            try
            {
                _deckPumpTicks++;
                if (Environment.GetEnvironmentVariable("LAUNCHERX_DIAG") != "1") return;
                if ((DateTime.UtcNow - _lastPumpDiagUtc).TotalMilliseconds < 500) return;
                _lastPumpDiagUtc = DateTime.UtcNow;
                Classes.DiagnosticsLog.Write("pump ticks=" + _deckPumpTicks + " ready=" + _dragGhostReady);
            }
            catch { }
        }

        private DateTime _lastPumpDiagUtc;

        private System.Threading.Timer _bgProbe;

        private void PumpDeckPointer()
        {
            try
            {
                if (!_dragGhostReady || _dragGhost == null)
                {
                    StopDeckPointerPump();
                    return;
                }
                if (!TryGetCursorInWindow(out Point p)) return;
                RememberPointerWindow(p);

                // CHEAP EVERY FRAME: the deck follows the cursor at compositor rate.
                MoveDeckTo(p);

                // HEAVY ~30 Hz: hit-testing the grid and re-flowing the neighbours.
                if ((DateTime.UtcNow - _lastDropPreviewUtc).TotalMilliseconds >= 16)
                {
                    _lastDropPreviewUtc = DateTime.UtcNow;
                    UpdateDropPreview(p);
                }
                DiagDeck(p);
            }
            catch { }
        }

        private DateTime _lastDropPreviewUtc;

        /// <summary>Per-frame: outside-window dimming, magnetic pull towards a folder, deck move.</summary>
        /// <summary>
        /// Accent outline on the folder card ITSELF, so the drop guide is exactly the folder's size
        /// (the floating ring was cell-sized and could sit outside the card).
        /// </summary>
        private void SetFolderDropHighlight(Controls.GridViewItems.GridViewTileGroup folder)
        {
            try
            {
                if (ReferenceEquals(_dropHighlightFolder, folder)) return;
                if (_dropHighlightFolder != null)
                {
                    try { _dropHighlightFolder.UnhighlightControl(); } catch { }
                }
                _dropHighlightFolder = folder;
                if (folder != null)
                {
                    try { folder.HighlightControl(); } catch { }
                }
            }
            catch { }
        }

        /// <summary>Drops the folder highlight (called when the gesture ends).</summary>
        internal void ClearFolderDropHighlight() => SetFolderDropHighlight(null);

        private Controls.GridViewItems.GridViewTileGroup _dropHighlightFolder;

        private void MoveDeckTo(Point p)
        {
            MarkGridHoverActivity();   // chrome sweep stays alive during the gesture
            if (!_dragGhostReady || _dragGhost == null) return;
            try
            {
                var contentElement = this.Content as FrameworkElement;
                double w = contentElement?.ActualWidth ?? 0;
                double h = contentElement?.ActualHeight ?? 0;
                bool outside = w > 1 && h > 1 && (p.X < -4 || p.Y < -4 || p.X > w + 4 || p.Y > h + 4);
                if (outside != _dragOutsideWindow)
                {
                    _dragOutsideWindow = outside;
                    _dragGhost.SetOutside(outside);
                    if (outside) _dragGhost.HideInsertion();
                }

                // MAGNETISM over a folder (never while a folder is open behind a scrim).
                Controls.GridViewItems.GridViewTileGroup magnet =
                    Controls.GridViewItems.GridViewTileGroup.CurrentlyOpenDialog == null
                        ? (_dragOrder.Count > 0
                            ? FolderAtCell(p)                           // drag session: natural slots only
                            : (FolderAtCell(p) ?? HitTestTarget<Controls.GridViewItems.GridViewTileGroup>(p)))
                        : null;
                Point deckTarget = p;
                bool folderHover = magnet != null && !_dragBatch.Contains(magnet);
                if (folderHover)
                {
                    // The ring must trace the folder's VISIBLE CARD. The ListView item is taller
                    // than the card (its bottom 20+ px are empty), so a ring sized from the item
                    // hangs below the folder over the row underneath — the stray guide line.
                    Rect target = magnet.CardRectInWindow();
                    if (!(target.Width > 1)) target = ElementRectInWindow(magnet);
                    if (Environment.GetEnvironmentVariable("LAUNCHERX_DIAG") == "1")
                    {
                        try
                        {
                            Rect itemRect = ElementRectInWindow(magnet);
                            GridSlotMap dm = GridSlotMap.Capture(ItemsGridView);
                            Point gp = ElementTopLeftInWindow(ItemsGridView);
                            DiagnosticsLog.Write("folder-ring card=" + (int)target.X + "," + (int)target.Y
                                + " " + (int)target.Width + "x" + (int)target.Height
                                + " item=" + (int)itemRect.X + "," + (int)itemRect.Y
                                + " " + (int)itemRect.Width + "x" + (int)itemRect.Height
                                + " panel=" + (int)dm.OriginX + "," + (int)dm.OriginY
                                + " grid=" + (int)gp.X + "," + (int)gp.Y);
                        }
                        catch { }
                    }
                    if (target.Width > 1)
                    {
                        // 0.42: the deck visibly leans into the folder (the "it wants to fall in")
                        double cx = target.X + (target.Width / 2.0);
                        double cy = target.Y + (target.Height / 2.0);
                        deckTarget = new Point(p.X + ((cx - p.X) * 0.42), p.Y + ((cy - p.Y) * 0.42));
                    }
                    // THE GUIDE IS THE FOLDER'S OWN OUTLINE: highlight the card itself (accent
                    // stroke, exactly the folder's size) instead of the floating ring, which was
                    // cell-sized and could sit outside the card.
                    SetFolderDropHighlight(magnet);
                    _dragGhost.SetFolderHover(false, default);
                }
                else
                {
                    SetFolderDropHighlight(null);
                    _dragGhost.SetFolderHover(false, default);
                }
                _dragGhost.MoveTarget(deckTarget);

                // SELF-HEALING: if the deck ever ends up far from the pointer (a detached
                // container, a lost first sample, a recycled visual), snap it back instead of
                // letting it sit in a corner for the rest of the gesture.
                Windows.Foundation.Point current = _dragGhost.CurrentDeckPosition;
                double dx = current.X - deckTarget.X;
                double dy = current.Y - deckTarget.Y;
                if (Math.Abs(dx) > 260 || Math.Abs(dy) > 220)
                {
                    _dragGhost.SnapTo(deckTarget);
                }
            }
            catch { }
        }

        /// <summary>
        /// ~30 Hz: where would the batch land at this cursor position? Drives the insertion
        /// marker and the live neighbour glide. Also called from DragOver when one arrives.
        /// </summary>
        private void UpdateDropPreview(Point p)
        {
            if (!_dragGhostReady || _dragGhost == null) return;
            try
            {
                if (_batchReorderBatch == null || _batchReorderBatch.Count == 0) return;

                // NO GUIDE LINES OVER A FOLDER (user): a folder card is a drop-into target, never a
                // reorder slot — and a folder can never go inside another folder at all (see
                // TryDropIntoFolder: it only moves GridViewTile items). Showing the insertion socket
                // there promised a move that would never happen. The same rule the pointer session
                // already applies: while the cursor is over a folder card the socket is hidden and
                // the neighbours spring back home; only the folder's own highlight marks the target.
                Controls.GridViewItems.GridViewTileGroup overFolderNow =
                    Controls.GridViewItems.GridViewTileGroup.CurrentlyOpenDialog == null ? FolderAtCell(p) : null;
                if (overFolderNow != null && !_dragBatch.Contains(overFolderNow))
                {
                    if (_insertIndex != -1 || _previewStepCount > 0)
                    {
                        _insertIndex = -1;
                        _previewStepCount = 0;
                        ReleaseAllTranslations(animate: true);
                    }
                    HideDragInsertion();
                    return;
                }

                if (TryGetSlotBoundary(p, out int boundary, out Rect slot))
                {
                    _dragGhost.SetInsertion(slot);
                    PreviewReorderAt(boundary);
                }
                else
                {
                    HideDragInsertion();
                }
            }
            catch { }
        }

        /// <summary>DragOver entry point: pointer from the event, then the same shared pipeline.</summary>
        private void DriveDragVisual(Point p)
        {
            MoveDeckTo(p);
            UpdateDropPreview(p);
        }

        private void ShowInsertionFor(FrameworkElement hovered, bool insertAfter)
        {
            if (!_dragGhostReady || _dragGhost == null || hovered == null) return;
            Rect tile = ElementRectInWindow(hovered);
            if (tile.Width < 1) return;
            // socket pad around the hovered card
            _dragGhost.SetInsertion(new Rect(tile.X + 2, tile.Y + 2, Math.Max(8, tile.Width - 4), Math.Max(8, tile.Height - 4)));
        }

        /// <summary>
        /// Slot boundary under a pointer position, computed from the GRID GEOMETRY.
        ///
        /// Hit-testing the cards cannot answer this while a drag is running: the neighbours are
        /// translated by the preview, the carried card's slot is a hole, and gaps between cells
        /// hit nothing at all â€” which is how a drop could end with "no boundary" and every card
        /// springing back to its original place. Cell arithmetic is exact, WYSIWYG and cheap.
        /// </summary>
        private bool TryGetSlotBoundary(Point windowPoint, out int boundary, out Rect slotRect)
        {
            boundary = -1;
            slotRect = default;
            try
            {
                if (ItemsGridView == null || ItemsGridView.Items.Count == 0) return false;

                GridSlotMap map = GridSlotMap.Capture(ItemsGridView);
                if (!map.IsValid) return false;

                Point gridOrigin = ElementTopLeftInWindow(ItemsGridView);
                if (double.IsNaN(gridOrigin.X)) return false;

                double localX = windowPoint.X - gridOrigin.X;
                double localY = windowPoint.Y - gridOrigin.Y;
                if (localX < -4 || localY < -4) return false;
                if (localX > ItemsGridView.ActualWidth + 4 || localY > ItemsGridView.ActualHeight + 4) return false;

                int cols = Math.Max(1, map.Columns);
                int col = Math.Max(0, Math.Min(cols - 1, (int)Math.Floor(localX / map.CellWidth)));
                int row = Math.Max(0, (int)Math.Floor(localY / map.CellHeight));
                int index = (row * cols) + col;
                if (index > ItemsGridView.Items.Count) index = ItemsGridView.Items.Count;

                double cellLeft = gridOrigin.X + (col * map.CellWidth);
                bool after = (windowPoint.X - cellLeft) >= (map.CellWidth / 2.0);

                boundary = Math.Max(0, Math.Min(ItemsGridView.Items.Count, index + (after ? 1 : 0)));
                // the socket pad covers the whole cell (the drop target), not a thin bar
                slotRect = new Rect(gridOrigin.X + (col * map.CellWidth), gridOrigin.Y + (row * map.CellHeight),
                                    map.CellWidth, map.CellHeight);
                return true;
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Hit-tests the grid at a WINDOW-space point and returns the insertion boundary the
        /// dragged batch would take. Folders are not reorder targets, so they yield false.
        /// </summary>
        private bool TryHitReorderBoundary(Point windowPoint, out int boundary,
            out FrameworkElement hoveredElement, out bool insertAfter)
        {
            boundary = -1;
            hoveredElement = null;
            insertAfter = false;
            try
            {
                if (ItemsGridView == null || ItemsGridView.Items.Count == 0) return false;
                Point gridOrigin = ElementTopLeftInWindow(ItemsGridView);
                if (double.IsNaN(gridOrigin.X)) return false;
                double gx = windowPoint.X - gridOrigin.X;
                double gy = windowPoint.Y - gridOrigin.Y;
                if (gx < 0 || gy < 0
                    || gx >= ItemsGridView.ActualWidth || gy >= ItemsGridView.ActualHeight) return false;

                foreach (object hit in VisualTreeHelper.FindElementsInHostCoordinates(windowPoint, ItemsGridView))
                {
                    if (hit is Controls.GridViewItems.GridViewTileGroup) return false;   // folder owns the drop
                    if (hit is not Controls.GridViewItems.GridViewTile tile) continue;
                    if (!ItemsGridView.Items.Contains(tile)) continue;

                    int index = ItemsGridView.Items.IndexOf(tile);
                    if (index < 0) return false;
                    Point tileOrigin = ElementTopLeftInWindow(tile);
                    bool after = (windowPoint.X - tileOrigin.X) >= tile.ActualWidth / 2;
                    boundary = index + (after ? 1 : 0);
                    hoveredElement = tile;
                    insertAfter = after;

                    // HOVERING A CARRIED CARD: previously this returned false, which switched the
                    // whole live reflow off for as long as the pointer was over the batch Ã¢â‚¬â€ the
                    // "after a while the other icons stop making room" report. Its own slot is a
                    // perfectly valid drop boundary, so keep previewing.
                    return true;
                }
            }
            catch { }
            return false;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetCursorPos(out Win32Point point);

        private const int VK_LBUTTON_DRAG = 0x01;

        /// <summary>
        /// SAFETY: is the left mouse button still physically down?
        ///
        /// A cancelled ListView drag does not always let the button-up reach the hook (the
        /// ListView keeps the pointer captured, and a multi-select drag can swallow the release).
        /// Without this check the gesture never finished: the hook stayed installed forever and
        /// every later mouse move kept re-flowing the grid Ã¢â‚¬â€ the "select two, then everything
        /// gets stuck" failure.
        /// </summary>
        private static bool IsLeftButtonDown()
        {
            try { return (GetAsyncKeyState(VK_LBUTTON_DRAG) & 0x8000) != 0; }
            catch { return true; }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool ScreenToClient(IntPtr hWnd, ref Win32Point point);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct Win32Point
        {
            public int X;
            public int Y;
        }

        /// <summary>Physical cursor position converted into window-content DIPs.</summary>
        private bool TryGetCursorInWindow(out Point point)
        {
            point = default;
            try
            {
                if (!GetCursorPos(out Win32Point p)) return false;
                IntPtr hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id);
                if (hwnd == IntPtr.Zero) return false;
                if (!ScreenToClient(hwnd, ref p)) return false;

                double scale = 1.0;
                try { scale = (this.Content as FrameworkElement)?.XamlRoot?.RasterizationScale ?? 1.0; } catch { }
                if (scale <= 0) scale = 1.0;

                point = new Point(p.X / scale, p.Y / scale);
                return true;
            }
            catch { }
            return false;
        }


        /// <summary>Pointer position in window coordinates for a drag event.</summary>
        internal Point DragPointerInWindow(Microsoft.UI.Xaml.DragEventArgs e)
        {
            try
            {
                // The grid is the coordinate anchor the rest of the drag code already uses
                // (TryLiveBatchReorder transforms through it), so the deck stays in the same
                // space as every rect computed with TransformToVisual(null).
                Point inGrid = e.GetPosition(ItemsGridView);
                return ItemsGridView.TransformToVisual(null).TransformPoint(inGrid);
            }
            catch { }
            return _lastPointerWindow;
        }

        /// <summary>
        /// Feeds the current pointer to the deck: smoothed follow, outside-window dimming and (
        /// when the pointer is over a group card) the magnetic pull that makes the batch feel
        /// like it wants to fall into that group.
        /// </summary>
        internal void UpdateDragVisual(Microsoft.UI.Xaml.DragEventArgs e)
        {
            if (!_dragGhostReady || _dragGhost == null) return;
            try
            {
                Point p = DragPointerInWindow(e);
                RememberPointerWindow(p);
                DriveDragVisual(p);
                DiagDeck(p);
            }
            catch { }
        }

        /// <summary>LAUNCHERX_DIAG=1: ~4 lines/second proving the deck tracks the pointer.</summary>
        private void DiagDeck(Point p)
        {
            try
            {
                if (Environment.GetEnvironmentVariable("LAUNCHERX_DIAG") != "1") return;
                if ((DateTime.UtcNow - _lastGhostDiagUtc).TotalMilliseconds < 240) return;
                _lastGhostDiagUtc = DateTime.UtcNow;
                Windows.Foundation.Point deck = _dragGhost.CurrentDeckPosition;
                Windows.Foundation.Point rendered = _dragGhost.DeckXamlPosition;
                Windows.Foundation.Size layer = _dragGhost.LayerSize;
                Classes.DiagnosticsLog.Write(
                    "deck ptr=" + (int)p.X + "," + (int)p.Y
                    + " deck=" + (int)deck.X + "," + (int)deck.Y
                    + " rendered=" + (int)rendered.X + "," + (int)rendered.Y
                    + " layerRect=" + (int)layer.Width + "x" + (int)layer.Height
                    + " origin=" + (int)_dragOriginRect.X + "," + (int)_dragOriginRect.Y);
            }
            catch { }
        }

        private DateTime _lastGhostDiagUtc;

        private T HitTestTarget<T>(Point windowPoint) where T : class
        {
            try
            {
                var hits = VisualTreeHelper.FindElementsInHostCoordinates(windowPoint, ItemsGridView);
                foreach (object hit in hits)
                {
                    if (hit is T match) return match;
                }
            }
            catch { }
            return null;
        }

        /// <summary>Shows the drop socket on the card the pointer hovers.</summary>
        internal void ShowDragInsertion(GridViewTile hovered, bool insertAfter)
        {
            if (!_dragGhostReady || _dragGhost == null || hovered == null) return;
            try
            {
                Rect tile = ElementRectInWindow(hovered);
                _dragGhost.SetInsertion(new Rect(tile.X + 2, tile.Y + 2, Math.Max(8, tile.Width - 4), Math.Max(8, tile.Height - 4)));
            }
            catch { }
        }

        internal void HideDragInsertion()
        {
            try { _dragGhost?.HideInsertion(); } catch { }
        }
        /// <summary>
        /// TRUE when the animated deck owns the visual for this event. The OS visual is then
        /// hidden Ã¢â‚¬â€ its static snapshot and the "Move" caption/glyph would otherwise be stamped
        /// over the deck. Every DragOver handler consults this BEFORE writing DragUIOverride,
        /// exactly like the old stacked-bitmap guard did.
        /// </summary>
        internal bool GhostOwnsDragVisual(Microsoft.UI.Xaml.DragEventArgs e)
        {
            if (!_dragGhostReady) return false;
            if (e?.DragUIOverride == null) return false;
            try
            {
                e.DragUIOverride.IsContentVisible = false;
                e.DragUIOverride.IsCaptionVisible = false;
                e.DragUIOverride.IsGlyphVisible = false;
                e.DragUIOverride.Caption = "";
                return true;
            }
            catch
            {
                return false;
            }
        }

        // ============================== LANDING / TEARDOWN ==============================

        /// <summary>Plays the "collected into the target card" animation (drop into a group).</summary>
        internal void CollectDragVisualInto(FrameworkElement target)
        {
            try
            {
                if (!_dragGhostReady || _dragGhost == null || target == null) return;
                _dragGhostReady = false;
                Rect rect = ElementRectInWindow(target);
                // The tiles were already removed from the grid, so the folder is about to glide
                // into a new slot: aim the arc at the slot it will END UP in, not at the one it
                // is leaving (the card lands as the folder arrives).
                try
                {
                    int idx = ItemsGridView.Items.IndexOf(target);
                    if (idx >= 0 && TryGetSlotCardRect(idx, out Rect slot)) rect = slot;
                }
                catch { }
                _ = _dragGhost.PlayCollectAsync(rect, target.ActualWidth, target.ActualHeight);
            }
            catch { }
        }

        /// <summary>The element that paints a card's visible face (tile/group border), or the item.</summary>
        private static FrameworkElement CardElementOf(FrameworkElement source)
        {
            try
            {
                if (source is Controls.GridViewItems.GridViewTileGroup group && group.CardElement != null) return group.CardElement;
                if (source is Controls.GridViewItems.GridViewTile tile && tile.CardElement != null) return tile.CardElement;
            }
            catch { }
            return source;
        }

        /// <summary>
        /// Window-space rect of the slot the item at <paramref name="index"/> occupies, at the
        /// size of the dragged card. Derived from the grid geometry (GridSlotMap), so it cannot
        /// be fooled by a recycled/not-yet-arranged container (the "land at 0,0" failure).
        /// </summary>
        private bool TryGetSlotCardRect(int index, out Rect rect, double inset = 0)
        {
            rect = default;
            try
            {
                if (index < 0) return false;
                GridSlotMap map = GridSlotMap.Capture(ItemsGridView);
                Point gOrigin = ElementTopLeftInWindow(ItemsGridView);
                if (!map.IsValid || double.IsNaN(gOrigin.X) || double.IsNaN(gOrigin.Y)) return false;
                // + the panel's inset inside the grid control (header strip / padding) — without
                // it the deck landed ~(8, 29) px below-right of the slot.
                gOrigin = new Point(gOrigin.X + map.OriginX, gOrigin.Y + map.OriginY);

                int cols = Math.Max(1, map.Columns);
                int col = index % cols;
                int row = index / cols;
                double maxW = Math.Max(24.0, map.CellWidth - (inset * 2));
                double maxH = Math.Max(24.0, map.CellHeight - (inset * 2));
                double w = Math.Min(_dragCardSize.Width > 8 ? _dragCardSize.Width : maxW, maxW);
                double h = Math.Min(_dragCardSize.Height > 8 ? _dragCardSize.Height : maxH, maxH);
                rect = new Rect(
                    gOrigin.X + (col * map.CellWidth) + ((map.CellWidth - w) / 2.0),
                    gOrigin.Y + (row * map.CellHeight) + ((map.CellHeight - h) / 2.0),
                    w, h);
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// MULTI-ITEM LANDING: each carried card flies to its own slot (the stack splits).
        /// </summary>
        internal void LandDragVisualStack(IReadOnlyList<object> items)
        {
            try
            {
                if (!_dragGhostReady || _dragGhost == null || items == null) return;
                try { ItemsGridView.UpdateLayout(); } catch { }

                var targets = new List<Rect>();
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i] == null) continue;
                    int index = ItemsGridView.Items.IndexOf(items[i]);
                    if (TryGetSlotCardRect(index, out Rect slot)) { targets.Add(slot); continue; }
                    if (ItemsGridView.ContainerFromItem(items[i]) is FrameworkElement container)
                    {
                        targets.Add(ElementRectInWindow(container));
                    }
                }
                if (targets.Count == 0)
                {
                    ReleaseDragVisual();
                    return;
                }

                _dragGhostReady = false;
                _ = _dragGhost.PlayLandStackAsync(targets);
                // every landed card "receives" its deck card: swell + springy settle, like the
                // single-card landing (SettlePop on each real container)
                foreach (object item in items)
                {
                    try
                    {
                        if (item != null && ItemsGridView.ContainerFromItem(item) is FrameworkElement settledContainer)
                        {
                            Motion.SettlePop(settledContainer);
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        /// <summary>
        /// REORDER LANDING: the deck flies into the slot the card was dropped on and dissolves
        /// exactly as the real card fades in underneath it. Falls back to the generic release
        /// puff when the target container is gone (virtualised away, filtered list, ...).
        /// </summary>
        internal void LandDragVisualOn(object item)
        {
            try
            {
                if (!_dragGhostReady || _dragGhost == null) return;
                if (item != null)
                {
                    // The order was committed just before this call, so containers may still be at
                    // their PRE-drop slots until the next layout pass. Force that pass once.
                    try { ItemsGridView.UpdateLayout(); } catch { }
                    FrameworkElement container = ItemsGridView.ContainerFromItem(item) as FrameworkElement;

                    // PRIMARY: slot geometry. A container that was just recycled/moved can report
                    // a stale rect (16,-1 …) which used to land the deck in the window corner.
                    Rect rect = default;
                    bool haveRect = TryGetSlotCardRect(ItemsGridView.Items.IndexOf(item), out rect);
                    if (!haveRect && container != null) rect = ElementRectInWindow(container);

                    // LAST RESORT: the slot under the pointer.
                    if (!haveRect)
                    {
                        try
                        {
                            Point gridOrigin = ElementTopLeftInWindow(ItemsGridView);
                            bool outsideGrid = double.IsNaN(gridOrigin.X) || double.IsNaN(rect.X)
                                || rect.X < gridOrigin.X - 24
                                || rect.Y < gridOrigin.Y - 24
                                || rect.X > gridOrigin.X + ItemsGridView.ActualWidth
                                || rect.Y > gridOrigin.Y + ItemsGridView.ActualHeight;
                            if (outsideGrid && _lastPointerWindowValid)
                            {
                                rect = new Rect(_lastPointerWindow.X - (_dragCardSize.Width / 2.0),
                                                _lastPointerWindow.Y - (_dragCardSize.Height / 2.0),
                                                _dragCardSize.Width, _dragCardSize.Height);
                            }
                        }
                        catch { }
                    }
                    _dragGhostReady = false;
                    Classes.DiagnosticsLog.Write("land at " + (int)rect.X + "," + (int)rect.Y);
                    _ = _dragGhost.PlayLandAsync(rect);
                    // the real card "receives" the deck: a quick swell and a springy settle
                    try { if (container != null) Motion.SettlePop(container); } catch { }
                    return;
                }
            }
            catch { }
            ReleaseDragVisual();
        }

        /// <summary>Release puff: the batch landed on a new slot or on empty space.</summary>
        internal void ReleaseDragVisual()
        {
            try
            {
                if (!_dragGhostReady || _dragGhost == null) return;
                _dragGhostReady = false;
                _ = _dragGhost.PlayReleaseAsync();
            }
            catch { }
        }

        /// <summary>Drag cancelled (ESC / dropped outside): the deck flies home to its slot.</summary>
        internal void ReturnDragVisual()
        {
            try
            {
                if (!_dragGhostReady || _dragGhost == null) return;
                _dragGhostReady = false;
                _ = _dragGhost.PlayReturnAsync(_dragOriginRect);
            }
            catch { }
        }

        /// <summary>
        /// Ends the drag session: restores the dimmed origins and clears the deck state. The popup
        /// is left open (empty and hit-test invisible) so the next drag starts instantly.
        /// </summary>
        internal void EndDragVisual()
        {
            ++_dragVisualGeneration;
            StopDeckPointerPump();
            if (_dragGhostReady) _dragGhost?.HideNow();
            _dragGhostReady = false;
            _dragOutsideWindow = false;
            _dragSnapshots.Clear();
            RestoreDragOrigins();
            HideDragInsertion();
        }
    }
}
