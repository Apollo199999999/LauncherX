using LauncherXWinUI.Classes;
using LauncherXWinUI.Controls.GridViewItems;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.Foundation;

namespace LauncherXWinUI
{
    /// <summary>
    /// DRAG SESSION Ã¢â‚¬â€ the one and only owner of a drag gesture.
    ///
    /// Previous versions grew by patching: several components (the ListView's reorder, a pointer
    /// pump, a mouse hook, the deck, a "preview" and a "commit") all tried to move the same cards,
    /// so shifts were applied twice, holes appeared, cards flew to a side and drops sometimes did
    /// nothing. This file replaces that with ONE state machine and ONE source of truth:
    ///
    ///   Idle Ã¢â€ â€™ Pressed Ã¢â€ â€™ Dragging Ã¢â€ â€™ Dropping Ã¢â€ â€™ Idle
    ///
    /// Invariants that make it correct:
    ///   1. The collection (Items) is never touched while dragging. It changes exactly once, on
    ///      drop.
    ///   2. "Where the cards appear" is expressed ONLY as a translation of the container, computed
    ///      from a single number: <c>_insertIndex</c> (the drop slot in the list without the
    ///      dragged batch). Preview and commit both use that same number, so what you see is
    ///      exactly what lands.
    ///   3. After the commit the layout already equals the preview, so translations are CLEARED
    ///      (not animated) right after a forced layout pass. Clearing cannot double-apply.
    ///   4. Every exit path (drop, cancel, click, aborted gesture) goes through
    ///      <see cref="EndSession"/>, which restores cards, opacity and the native reorder flag.
    /// </summary>
    public sealed partial class MainWindow : WinUIEx.WindowEx
    {
        private enum DragPhase
        {
            None,
            Pressed,
            Dragging,
        }

        private DragPhase _dragPhase = DragPhase.None;
        private List<object> _dragBatch = new List<object>();
        private List<object> _dragOrder = new List<object>();   // Items order when the gesture began
        private int _insertIndex = -1;                          // drop slot in the "rest" list
        private bool _selectionOnlyPress;                       // in multi-select: hold ADDS, it must not lift
        private bool _liftMoved;                                // pointer travelled after the lift
        private const double LiftMoveThresholdPx = 7.0;         // below this a hold is a selection, not a drag
        private Point _pressPoint;
        private bool _originsHidden;
        private GlobalMouseHook _sessionHook;
        private Microsoft.UI.Dispatching.DispatcherQueueTimer _sessionWatchdog;
        private DateTime _buttonSeenDownUtc;
        private Point _lastGesturePoint;
        private int _previewStepCount;

        // ------------------------------------------------------------------ lifecycle

        /// <summary>
        /// POINTER-DRIVEN GESTURE (no ListView drag involved at all).
        ///
        /// The ListView's own drag machinery was the root of every failure so far: it raises
        /// DragItemsStarting only sometimes, it never raises DragOver in this app, it freezes the
        /// UI thread for the duration of an OS drag loop, and it steals the pointer capture. So it
        /// is switched off completely (CanDragItems = false) and the gesture is built on the plain
        /// pointer events, which are always delivered and never freeze anything:
        ///
        ///   PointerPressed  Ã¢â€ â€™ remember the item + press point (no visuals)
        ///   PointerMoved    Ã¢â€ â€™ past 8 px: capture the pointer, lift the cards, start previewing
        ///   PointerReleased Ã¢â€ â€™ commit exactly the previewed slot
        ///   CaptureLost     Ã¢â€ â€™ cancel and restore
        /// </summary>
        internal void OnGridPointerPressed(Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                if (_dragPhase != DragPhase.None) return;                 // already tracking
                if (e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse) return;

                var point = e.GetCurrentPoint(ItemsGridView);
                if (!point.Properties.IsLeftButtonPressed) return;

                UIElement contentRoot = this.Content as UIElement;
                if (contentRoot == null) return;
                Point content = e.GetCurrentPoint(contentRoot).Position;

                object pressedItem = HitTestDraggableItem(content);
                if (pressedItem == null) return;

                // Capture the selection BEFORE anything else can clear it. In multi-select mode
                // the hold set is the truth: the ListView may already have replaced SelectedItems
                // with the pressed card by the time this handler runs.
                bool multiMode = ItemsGridView.SelectionMode == Microsoft.UI.Xaml.Controls.ListViewSelectionMode.Multiple;
                if (!multiMode) _holdSelection.Clear();
                // In multi-select mode a hold on an UNSELECTED card means "add it to the selection",
                // not "drag it alone" (the "hold a second card, one card lifts" report).
                _selectionOnlyPress = multiMode && !ItemsGridView.SelectedItems.Contains(pressedItem);
                _selectionAtPress = multiMode
                    ? (_holdSelection.Count > 0
                        ? _holdSelection.Where(ItemsGridView.Items.Contains).ToList()
                        : ItemsGridView.SelectedItems.ToList())
                    : null;

                List<object> batch = ResolveBatchFor(pressedItem);
                if (batch.Count == 0) return;

                List<FrameworkElement> sources = batch.OfType<FrameworkElement>().ToList();
                _pendingPointer = e.Pointer;
                _pressedItem = pressedItem;
                BeginDragSession(sources, batch);
                _pressPoint = content;
                _lastGesturePoint = content;
                RememberPointerWindow(content);

                // ONE-UI BEHAVIOUR: the gesture starts on a LONG PRESS (~430 ms), not on the
                // press itself. Before that, moving the pointer is treated as "no gesture" (a
                // pass/scroll), so a quick swipe never picks a card up by accident â€” exactly how
                // the One UI home screen behaves.
                StartLongPressTimer();
            }
            catch { }
        }

        private Microsoft.UI.Dispatching.DispatcherQueueTimer _longPressTimer;
        private bool _longPressFired;

        private void StartLongPressTimer()
        {
            try
            {
                StopLongPressTimer();
                _longPressFired = false;
                var timer = DispatcherQueue.CreateTimer();
                timer.Interval = TimeSpan.FromMilliseconds(430);
                timer.IsRepeating = false;
                timer.Tick += (_, _) =>
                {
                    try
                    {
                        if (_dragPhase == DragPhase.None) return;
                        FireLongPress();
                    }
                    catch { }
                };
                _longPressTimer = timer;
                timer.Start();
            }
            catch { }
        }

        private void StopLongPressTimer()
        {
            try { _longPressTimer?.Stop(); } catch { }
            _longPressTimer = null;
        }

        /// <summary>Hold completed: lift the card(s) and start following the pointer.</summary>
        private void FireLongPress()
        {
            if (_dragPhase == DragPhase.None || _longPressFired) return;
            _longPressFired = true;
            _liftMoved = false;
            _suppressNextClick = true;

            if (_selectionOnlyPress)
            {
                // Selection hold: no deck, no reflow. The release adds the card to the selection.
                DiagnosticsLog.Write("selection-only hold at " + (int)_pressPoint.X + "," + (int)_pressPoint.Y);
                return;
            }

            _dragPhase = DragPhase.Dragging;
            try { if (_pendingPointer != null) ItemsGridView.CapturePointer(_pendingPointer); } catch { }
            _ = StartSessionVisualsAsync();
            DiagnosticsLog.Write("long-press lift at " + (int)_pressPoint.X + "," + (int)_pressPoint.Y);
        }

        private Microsoft.UI.Xaml.Input.Pointer _pendingPointer;
        private object _pressedItem;

        /// <summary>The item whose card sits under a content-space point (topmost).</summary>
        private object HitTestDraggableItem(Point contentPoint)
        {
            try
            {
                foreach (object hit in VisualTreeHelper.FindElementsInHostCoordinates(contentPoint, ItemsGridView))
                {
                    if (hit is GridViewTile tile && ItemsGridView.Items.Contains(tile)) return tile;
                    if (hit is GridViewTileGroup group && ItemsGridView.Items.Contains(group)) return group;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Batch for a press: the whole selection when the pressed card is part of it, otherwise
        /// just the pressed card. This guarantees the gesture always carries what was grabbed.
        /// </summary>
        private List<object> ResolveBatchFor(object pressedItem)
        {
            var batch = new List<object>();
            try
            {
                bool multiple = ItemsGridView.SelectionMode == Microsoft.UI.Xaml.Controls.ListViewSelectionMode.Multiple;
                var selected = _selectionAtPress != null && _selectionAtPress.Count > 0
                    ? _selectionAtPress
                    : ItemsGridView.SelectedItems.ToList();

                if (multiple && selected.Count > 1 && selected.Contains(pressedItem)
                    && selected.All(ItemsGridView.Items.Contains))
                {
                    batch.AddRange(selected);
                }
                else
                {
                    batch.Add(pressedItem);
                }
            }
            catch
            {
                if (batch.Count == 0) batch.Add(pressedItem);
            }
            return batch;
        }

        /// <summary>Press released: commit if a drag happened, otherwise leave it as a click.</summary>
        internal void OnGridPointerReleased(Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                if (_dragPhase == DragPhase.None) return;

                // PHANTOM RELEASE: WinUI raises PointerReleased when an ancestor takes the pointer
                // capture (the ListView does exactly that on press). Ending the session there killed
                // every real drag ~70 ms after the press — the long-press never even had time to
                // fire, which is why "nothing dragged at all". The physical button decides.
                if (IsLeftButtonDown())
                {
                    DiagnosticsLog.Write("ignored phantom release (button still down)");
                    return;
                }

                Point content = this.Content is UIElement root
                    ? e.GetCurrentPoint(root).Position
                    : _lastGesturePoint;

                bool dragged = _dragPhase == DragPhase.Dragging && _liftMoved;
                bool held = _longPressFired;
                object pressed = _pressedItem;
                _lastGesturePoint = content;

                EndSession(commit: dragged, restoreVisuals: true);

                if (dragged)
                {
                    _suppressNextClick = true;
                }
                else if (held && pressed != null)
                {
                    // ONE UI: a hold that did not move enters edit mode and selects the card.
                    // Additional taps then toggle the selection (delegated to the tile's own
                    // multi-select handling, which is already wired to the grid's selection).
                    SelectFromHold(pressed);
                    _suppressNextClick = true;
                }
            }
            catch { }
        }

        /// <summary>Cards the HOLD gesture has put into multi-selection (source of truth).</summary>
        private readonly List<object> _holdSelection = new List<object>();

        /// <summary>
        /// HOLD-RELEASE selection ("edit mode"): the first hold switches the grid to multi-select
        /// with THAT card selected; further holds ADD cards. Never removes.
        ///
        /// WHY OUR OWN LIST: the ListView processes the very same mouse-up right after this (the
        /// global hook fires first) and replaces the selection with the clicked card. Restoring
        /// only the clicked card was a race that sometimes left a single item selected, so the
        /// "multi" drag carried one card. The set of cards is kept here and re-applied once the
        /// input has been fully processed.
        /// </summary>
        private void SelectFromHold(object item)
        {
            try
            {
                if (item == null) return;
                _holdSelection.RemoveAll(x => !ItemsGridView.Items.Contains(x));
                if (ItemsGridView.SelectionMode != Microsoft.UI.Xaml.Controls.ListViewSelectionMode.Multiple)
                {
                    ItemsGridView.SelectionMode = Microsoft.UI.Xaml.Controls.ListViewSelectionMode.Multiple;
                    _holdSelection.Clear();
                    ItemsGridView.SelectedItems.Clear();
                }
                foreach (object live in ItemsGridView.SelectedItems.ToList())
                {
                    if (!_holdSelection.Contains(live)) _holdSelection.Add(live);
                }
                if (!_holdSelection.Contains(item)) _holdSelection.Add(item);
                ApplyHoldSelection();
                SyncMultiSelectVisuals();
                ReassertSelectionSoon();
            }
            catch { }
        }

        private void ApplyHoldSelection()
        {
            try
            {
                foreach (object want in _holdSelection)
                {
                    if (ItemsGridView.Items.Contains(want) && !ItemsGridView.SelectedItems.Contains(want))
                    {
                        ItemsGridView.SelectedItems.Add(want);
                    }
                }
            }
            catch { }
        }

        /// <summary>Re-applies the hold selection after the ListView's own click handling ran.</summary>
        private void ReassertSelectionSoon()
        {
            try
            {
                List<object> want = _holdSelection.ToList();
                if (want.Count == 0) return;
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    try
                    {
                        if (_dragPhase != DragPhase.None) return;
                        if (ItemsGridView.SelectionMode != Microsoft.UI.Xaml.Controls.ListViewSelectionMode.Multiple) return;
                        foreach (object w in want)
                        {
                            if (ItemsGridView.Items.Contains(w) && !ItemsGridView.SelectedItems.Contains(w))
                            {
                                ItemsGridView.SelectedItems.Add(w);
                            }
                        }
                        SyncMultiSelectVisuals();
                    }
                    catch { }
                });
            }
            catch { }
        }

        internal void OnGridPointerCaptureLost(Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                if (_dragPhase == DragPhase.None) return;

                // Same rule as the phantom release: while the physical button is still down, a
                // capture change is not the end of the gesture.
                if (IsLeftButtonDown())
                {
                    DiagnosticsLog.Write("ignored capture-lost (button still down)");
                    return;
                }

                EndSession(commit: false, restoreVisuals: true);
            }
            catch { }
        }

        /// <summary>True right after a drag: the release must not also "open" the item.</summary>
        private bool _suppressNextClick;

        internal void OnGridTappedForClickSuppression(Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            if (!_suppressNextClick) return;
            _suppressNextClick = false;
            e.Handled = true;
        }

        /// <summary>Starts watching a press. NOTHING visual happens until the pointer moves.</summary>
        internal void BeginDragSession(IReadOnlyList<FrameworkElement> sources, IReadOnlyList<object> items)
        {
            EndSession(commit: false, restoreVisuals: false);

            _dragBatch = items?.ToList() ?? new List<object>();
            if (_dragBatch.Count == 0) return;

            _dragOrder = ItemsGridView.Items.ToList();
            _dragPhase = DragPhase.Pressed;
            _insertIndex = -1;
            _liftMoved = false;
            _originsHidden = false;
            _previewStepCount = 0;

            GridSlotMap probe = GridSlotMap.Capture(ItemsGridView);
            _lastGesturePoint = _lastPointerWindowValid ? _lastPointerWindow : new Point(0, 0);
            _pressPoint = _lastGesturePoint;
            _buttonSeenDownUtc = DateTime.UtcNow;

            _sessionSources = sources?.ToList() ?? new List<FrameworkElement>();

            InstallSessionHook();
            StartSessionWatchdog();

            DiagnosticsLog.Write("session begin items=" + _dragBatch.Count
                + " press=" + (int)_pressPoint.X + "," + (int)_pressPoint.Y
                + " cell=" + (int)probe.CellWidth + "x" + (int)probe.CellHeight
                + " cols=" + probe.Columns);
        }

        private List<FrameworkElement> _sessionSources = new List<FrameworkElement>();

        /// <summary>True while a press/drag is being tracked (used by the pointer feed).</summary>
        internal bool IsDragSessionActive => _dragPhase != DragPhase.None;

        /// <summary>Feeds a pointer sample (window-content coordinates) into the session.</summary>
        internal void DragSessionPointer(Point p)
        {
            if (_dragPhase == DragPhase.None) return;

            _lastGesturePoint = p;
            RememberPointerWindow(p);

            if (_dragPhase == DragPhase.Pressed)
            {
                if (!_longPressFired)
                {
                    // ONE UI: moving before the hold completes is NOT a drag. Cancel the pending
                    // gesture so the pointer can scroll/pass without lifting anything.
                    double dx0 = p.X - _pressPoint.X;
                    double dy0 = p.Y - _pressPoint.Y;
                    if ((dx0 * dx0) + (dy0 * dy0) > 400)   // 20 px tolerance for hand jitter
                    {
                        EndSession(commit: false, restoreVisuals: false);
                        return;
                    }
                    return;
                }
            }

            if (_dragPhase != DragPhase.Dragging) return;

            if (!_liftMoved)
            {
                double mdx = p.X - _pressPoint.X;
                double mdy = p.Y - _pressPoint.Y;
                if ((mdx * mdx) + (mdy * mdy) > LiftMoveThresholdPx * LiftMoveThresholdPx) _liftMoved = true;
            }

            MoveDeckTo(p);

            // STILL PARKED ON THE LIFT POINT: no gap, no socket, no reflow. Opening a preview at
            // the press point would already shift the card (the press lands in the right half of
            // a tile → boundary = index+1), and a hold released without travel would "commit"
            // that shift. A hold that stays put is a selection toggle, not a reorder.
            if (!_liftMoved)
            {
                HideDragInsertion();
                return;
            }

            // HOVERING A FOLDER: the grid settles flat under it and the insertion preview is
            // dropped. Without this the socket slides under the cursor and pushes the folder one
            // slot away, so the drop target dodges the pointer (the gap/pad "never triggers" bug).
            //
            // NATURAL CELLS ONLY — no live hit test: while the preview is in flight the cards
            // are translated by real springs, and a moving folder card can pass under the cursor
            // for a frame, which used to drop the preview (index -1) and SWALLOW the drop.
            Controls.GridViewItems.GridViewTileGroup overFolder =
                Controls.GridViewItems.GridViewTileGroup.CurrentlyOpenDialog == null
                    ? FolderAtCell(p)
                    : null;
            if (overFolder != null && !_dragBatch.Contains(overFolder))
            {
                if (Environment.GetEnvironmentVariable("LAUNCHERX_DIAG") == "1")
                {
                    try
                    {
                        GridSlotMap fm = GridSlotMap.Capture(ItemsGridView);
                        Point fo = ElementTopLeftInWindow(ItemsGridView);
                        DiagnosticsLog.Write("folder-hover at=" + (int)p.X + "," + (int)p.Y
                            + " origin=" + (int)fo.X + "," + (int)fo.Y
                            + " cell=" + (int)fm.CellWidth + "x" + (int)fm.CellHeight + " cols=" + fm.Columns
                            + " -> '" + overFolder.DisplayText + "' indexOf=" + _dragOrder.IndexOf(overFolder));
                    }
                    catch { }
                }
                if (_insertIndex != -1 || _previewStepCount > 0)
                {
                    _insertIndex = -1;
                    _previewStepCount = 0;
                    ReleaseAllTranslations(animate: true);
                }
                HideDragInsertion();
                DiagSession(p);
                return;
            }

            int target = ComputeInsertIndex(p);
            if (target >= 0 && target != _insertIndex) ApplyPreview(target);

            DiagSession(p);
        }

        internal void CompleteDragSessionFromPointer()
        {
            if (_dragPhase == DragPhase.None) return;
            EndSession(commit: true, restoreVisuals: true);
        }

        internal void CancelDragSession()
        {
            if (_dragPhase == DragPhase.None) return;
            EndSession(commit: false, restoreVisuals: true);
        }

        private async Task StartSessionVisualsAsync()
        {
            int generation = _dragVisualGeneration;
            try
            {
                await BeginDragVisualAsync(_sessionSources, _dragBatch.Count);
            }
            catch { }

            // The rasterisation above is async: the pointer may have been released (or the
            // session cancelled) while it ran. Dimming a dead session's origins left the cards
            // stuck at 55% opacity with no ghost and no restore.
            if (_dragPhase == DragPhase.None || generation != _dragVisualGeneration) return;

            // The deck only replaces the cards when it really exists.
            if (_dragGhostReady)
            {
                HideReorderOrigins(_sessionSources);
                _originsHidden = true;
            }
            else
            {
                DimReorderOrigins(_sessionSources, 0.55);
                _originsHidden = true;
            }

            if (_lastPointerWindowValid) MoveDeckTo(_lastPointerWindow);
        }

        // ------------------------------------------------------------------ preview

        /// <summary>
        /// The drop slot under the pointer, in the list WITHOUT the dragged batch. Pure geometry:
        /// no hit-testing, so a gap or a hidden card's empty slot cannot "cancel" the preview.
        /// </summary>
        private int ComputeInsertIndex(Point p)
        {
            GridSlotMap map = GridSlotMap.Capture(ItemsGridView);
            if (!map.IsValid) return -1;

            Point origin = ElementTopLeftInWindow(ItemsGridView);
            if (double.IsNaN(origin.X)) return -1;

            double lx = p.X - (origin.X + map.OriginX);
            double ly = p.Y - (origin.Y + map.OriginY);
            if (lx < -6 || ly < -6) return -1;
            if (lx > ItemsGridView.ActualWidth + 6 || ly > ItemsGridView.ActualHeight + 6) return -1;

            int cols = Math.Max(1, map.Columns);
            int col = Math.Max(0, Math.Min(cols - 1, (int)Math.Floor(lx / map.CellWidth)));
            int row = Math.Max(0, (int)Math.Floor(ly / map.CellHeight));
            int cell = (row * cols) + col;

            var batch = new HashSet<object>(_dragBatch);
            int restCount = _dragOrder.Count(item => !batch.Contains(item));
            int k = 0;
            for (int i = 0; i < Math.Min(cell, _dragOrder.Count); i++)
            {
                if (!batch.Contains(_dragOrder[i])) k++;
            }

            // Dropping past the horizontal middle of the cell lands after it.
            double cellLeft = col * map.CellWidth;
            if (lx - cellLeft >= (map.CellWidth / 2.0)) k++;

            return Math.Clamp(k, 0, restCount);
        }

        /// <summary>
        /// The folder card whose NATURAL slot (its index in the un-previewed order) sits under
        /// <paramref name="p"/>, or null.
        ///
        /// WHY CELL MATH: while a preview gap is open, neighbours are TRANSLATED by one slot —
        /// so hit-testing the live visuals makes a folder dodge the pointer exactly as it is
        /// approached (the gap slides under the cursor and the folder is pushed away, so a
        /// folder drop "never triggers"). The item's index in <see cref="_dragOrder"/> is the
        /// stable truth; once the pointer is over the folder the preview is released, the
        /// folder springs back under the pointer and the drop lands in it.
        /// </summary>
        private GridViewTileGroup FolderAtCell(Point p)
        {
            try
            {
                if (_dragOrder == null || _dragOrder.Count == 0) return null;
                GridSlotMap map = GridSlotMap.Capture(ItemsGridView);
                if (!map.IsValid) return null;
                Point origin = ElementTopLeftInWindow(ItemsGridView);
                if (double.IsNaN(origin.X)) return null;

                double lx = p.X - (origin.X + map.OriginX);
                double ly = p.Y - (origin.Y + map.OriginY);
                if (lx < 0 || ly < 0 || lx > ItemsGridView.ActualWidth || ly > ItemsGridView.ActualHeight) return null;

                int cols = Math.Max(1, map.Columns);
                int col = Math.Max(0, Math.Min(cols - 1, (int)Math.Floor(lx / map.CellWidth)));
                int row = Math.Max(0, (int)Math.Floor(ly / map.CellHeight));
                int cell = (row * cols) + col;
                if (cell < 0 || cell >= _dragOrder.Count) return null;

                var folder = _dragOrder[cell] as GridViewTileGroup;
                if (folder == null || _dragBatch.Contains(folder)) return null;
                return folder;
            }
            catch { return null; }
        }

        /// <summary>Builds the preview order (rest + batch at the slot) and glides every card there.</summary>
        private void ApplyPreview(int insertIndex)
        {
            _insertIndex = insertIndex;
            _previewStepCount++;

            // FULL FOOTPRINT: every carried card leaves its slot, the rest shift into those slots
            // and the grid opens ONE contiguous region at the drop point (the guide spans it).
            List<object> preview = SlotMotion.OrderWithBatchAt(_dragOrder, _dragBatch, BoundaryForPreview(insertIndex));
            if (preview == null) return;
            int leadIndex = preview.IndexOf(_dragBatch[0]);
            if (leadIndex < 0) leadIndex = insertIndex;

            GridSlotMap map = GridSlotMap.Capture(ItemsGridView);
            if (!map.IsValid) return;

            var layoutIndex = new Dictionary<object, int>(_dragOrder.Count);
            for (int i = 0; i < _dragOrder.Count; i++) layoutIndex[_dragOrder[i]] = i;

            var batch = new HashSet<object>(_dragBatch);
            int batchCount = Math.Max(1, _dragBatch.Count);
            int moved = 0;
            for (int target = 0; target < preview.Count; target++)
            {
                object item = preview[target];
                if (batch.Contains(item)) continue;                       // carried: lifted, hidden
                if (!layoutIndex.TryGetValue(item, out int current)) continue;
                if (ItemsGridView.ContainerFromItem(item) is not FrameworkElement container) continue;

                double wantX = 0, wantY = 0;
                int delay = 0;
                if (current != target)
                {
                    Point delta = map.Delta(current, target);
                    if (Math.Abs(delta.X) < 0.5 && Math.Abs(delta.Y) < 0.5) continue;
                    wantX = delta.X;
                    wantY = delta.Y;

                    // WAVE: the gap the carried cards will occupy starts at `insertIndex`; cards are
                    // delayed by their slot distance from it, so the row visibly opens outwards.
                    int d = target < insertIndex ? insertIndex - target
                          : (target > insertIndex + batchCount - 1 ? target - (insertIndex + batchCount - 1) : 0);
                    delay = SlotMotion.WaveDelay(d);
                }
                else
                {
                    // BACK AT ITS LAYOUT SLOT in this preview: a card that is still displaced from
                    // the previous preview has to spring HOME. Skipping it (what "no move needed"
                    // used to mean) left it one slot away from its layout for good — the hole
                    // that never fills, and the two cards stacked on one slot, that show up after
                    // the gap has been dragged back and forth a few times.
                    (double curX, double curY) = Motion.GetShift(container);
                    if (Math.Abs(curX) < 0.5 && Math.Abs(curY) < 0.5 && !Motion.HasSpring(container)) continue;
                }

                Motion.SpringShiftTo(container, wantX, wantY, Motion.CardOmega, Motion.CardZeta, delay);
                moved++;
            }

            // DIAGNOSTIC: every non-carried card must be headed exactly to its preview slot
            // (or to 0,0 when it is already home). Anything else is a stale offset.
            try
            {
                if (Environment.GetEnvironmentVariable("LAUNCHERX_DIAG") == "1")
                {
                    int mismatch = 0;
                    for (int target = 0; target < preview.Count; target++)
                    {
                        object item = preview[target];
                        if (ReferenceEquals(item, _dragBatch[0])) continue;
                        if (ItemsGridView.ContainerFromItem(item) is not FrameworkElement c) continue;
                        if (!layoutIndex.TryGetValue(item, out int cur)) continue;
                        Point want = cur == target ? new Point(0, 0) : map.Delta(cur, target);
                        (double tx, double ty) = Motion.GetShiftTarget(c);
                        if (Math.Abs(tx - want.X) > 1.0 || Math.Abs(ty - want.Y) > 1.0) mismatch++;
                    }
                    DiagnosticsLog.Write("preview idx=" + insertIndex + " moved=" + moved + " mismatch=" + mismatch);
                }
            }
            catch { }

            ShowInsertionMarker(leadIndex, map);
            if (moved == 0 && batchCount == 1) HideDragInsertion();
        }

        /// <summary>
        /// OrderWithBatchAt expects an index in the FULL current list; the session thinks in
        /// "rest index", so convert: after the batch's original block, positions shift.
        /// </summary>
        private int BoundaryForPreview(int insertIndex)
        {
            var batch = new HashSet<object>(_dragBatch);
            int seen = 0;
            for (int i = 0; i < _dragOrder.Count; i++)
            {
                if (batch.Contains(_dragOrder[i])) continue;
                if (seen == insertIndex) return i;
                seen++;
            }
            return _dragOrder.Count;
        }

        /// <summary>
        /// The drop socket: a dashed rounded landing pad over the slot(s) the batch will occupy.
        /// For a single card it sits exactly where the card will land (card-sized, centred in
        /// the cell); for a batch it spans one pad per slot.
        /// </summary>
        private void ShowInsertionMarker(int insertIndex, GridSlotMap map)
        {
            try
            {
                if (!_dragGhostReady || _dragGhost == null) return;
                Point origin = ElementTopLeftInWindow(ItemsGridView);
                if (double.IsNaN(origin.X)) return;
                // The items PANEL is inset inside the grid control (header strip + padding):
                // map.OriginX/Y is its offset. Without it every slot rect sat ~(8, 29) px too low
                // and too far right — the pad dropped half-way onto the card below.
                origin = new Point(origin.X + map.OriginX, origin.Y + map.OriginY);

                int cols = Math.Max(1, map.Columns);
                // The grabbed container is a FULL CELL (265x244) and the tile itself has no card
                // chrome, so a cell-sized pad put its dashed border on the cell edge — and with
                // the breathing scale it spilled over the card/folder below (the socket visibly
                // sat on top of the next row). Keep the pad INSIDE its cell, like a real card.
                const double padInset = 12.0;
                double w = _dragCardSize.Width > 8 ? _dragCardSize.Width : map.CellWidth - (padInset * 2);
                double h = _dragCardSize.Height > 8 ? _dragCardSize.Height : map.CellHeight - (padInset * 2);
                w = Math.Min(w, Math.Max(24.0, map.CellWidth - (padInset * 2)));
                h = Math.Min(h, Math.Max(24.0, map.CellHeight - (padInset * 2)));

                // ONE GUIDE SPANNING THE WHOLE FOOTPRINT: a multi-card batch opens as many cells as
                // cards, so the socket covers that entire region as ONE dashed box (one per row when
                // it wraps). One box per card read as "several guide lines"; a one-cell marker left
                // the rest of the footprint as bare empty cells ("two empty spaces").
                int count = Math.Max(1, Math.Min(5, _dragBatch.Count));
                int first = Math.Max(0, insertIndex);
                int last = first + count - 1;
                int firstRow = first / cols;
                int lastRow = last / cols;
                var rects = new List<Rect>(2);
                for (int row = firstRow; row <= lastRow; row++)
                {
                    int colStart = row == firstRow ? first % cols : 0;
                    int colEnd = row == lastRow ? last % cols : cols - 1;
                    double left = origin.X + (colStart * map.CellWidth) + ((map.CellWidth - w) / 2.0);
                    double right = origin.X + (colEnd * map.CellWidth) + ((map.CellWidth - w) / 2.0) + w;
                    double top = origin.Y + (row * map.CellHeight) + ((map.CellHeight - h) / 2.0);
                    rects.Add(new Rect(left, top, Math.Max(w, right - left), h));
                }
                _dragGhost.SetInsertion(rects);
                if (Environment.GetEnvironmentVariable("LAUNCHERX_DIAG") == "1")
                {
                    try
                    {
                        DiagnosticsLog.Write("pad0=" + (int)rects[0].X + "," + (int)rects[0].Y
                            + " " + (int)rects[0].Width + "x" + (int)rects[0].Height
                            + " idx=" + insertIndex);
                    }
                    catch { }
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------ end

        /// <summary>
        /// Ends the gesture. <paramref name="commit"/> applies the previewed order; otherwise the
        /// cards glide back. Every exit path runs through here.
        /// </summary>
        internal void EndSession(bool commit, bool restoreVisuals = true)
        {
            DragPhase phase = _dragPhase;
            if (phase == DragPhase.None) return;
            _dragPhase = DragPhase.None;

            StopLongPressTimer();
            _longPressFired = false;
            _selectionOnlyPress = false;
            StopSessionHook();
            StopSessionWatchdog();

            try { ItemsGridView.ReleasePointerCaptures(); } catch { }
            _pendingPointer = null;
            _pressedItem = null;

            List<object> batch = _dragBatch;
            int insertIndex = _insertIndex;
            bool dragging = phase == DragPhase.Dragging;
            bool droppedIntoFolder = false;

            try
            {
                if (dragging && commit)
                {
                    // A folder card under the cursor owns the drop: the batch goes INSIDE.
                    // Natural cells only (see FolderAtCell): a live hit test on moving cards can
                    // pick a folder that is merely flying past and swallow the gesture.
                    GridViewTileGroup folder = _dragOrder.Count > 0
                        ? FolderAtCell(_lastGesturePoint)
                        : HitTestTarget<GridViewTileGroup>(_lastGesturePoint);
                    if (folder != null && !ReferenceEquals(folder, _pressedItem))
                    {
                        droppedIntoFolder = TryDropIntoFolder(folder, batch);
                    }
                }

                if (dragging && commit && !droppedIntoFolder && insertIndex < 0)
                {
                    // The preview was released for a folder hover that turned out to be a plain
                    // cell: fall back to the boundary under the pointer so the drop still lands.
                    insertIndex = ComputeInsertIndex(_lastGesturePoint);
                    DiagnosticsLog.Write("commit: derived index " + insertIndex);
                }

                if (droppedIntoFolder)
                {
                    // handled by TryDropIntoFolder (collection + visuals + counts)
                }
                else if (dragging && commit && insertIndex >= 0)
                {
                    CommitPreview(batch, insertIndex);
                }
                else
                {
                    // Click (no drag) or cancel: everything returns to its layout position.
                    ReleaseAllTranslations(animate: dragging);
                }
            }
            catch { }

            if (restoreVisuals && _originsHidden)
            {
                // INSTANT restore, not a fade: the deck is still dissolving over these cells, so an
                // animated fade-in would leave the dropped card's slot EMPTY for ~180 ms Ã¢â‚¬â€ the
                // "middle stays empty" artefact. Setting opacity directly makes the hand-off
                // invisible.
                try
                {
                    foreach (FrameworkElement element in _reorderHiddenOrigins) element.Opacity = 1.0;
                }
                catch { }
                _reorderHiddenOrigins.Clear();
                EnsureAllCardsVisible();
            }
            _originsHidden = false;

            // LANDING / RETURN BEATS: let the deck finish the gesture visibly instead of
            // vanishing on mouse-up (the landing is the "it arrived" moment of the gesture).
            // Runs while the ghost layer is still alive; EndDragVisual only hides it when
            // nothing is flying.
            if (dragging && commit && !droppedIntoFolder)
            {
                try
                {
                    if (batch.Count > 1) LandDragVisualStack(batch);
                    else if (batch.Count == 1) LandDragVisualOn(batch[0]);
                }
                catch { }
            }
            else if (dragging && !commit)
            {
                try { ReturnDragVisual(); } catch { }
            }

            EndDragVisual();
            try { ClearFolderDropHighlight(); } catch { }

            _dragBatch = new List<object>();
            _dragOrder = new List<object>();
            _insertIndex = -1;
            _sessionSources = new List<FrameworkElement>();

            ScheduleSettleSweep();
            DiagnosticsLog.Write("session end phase=" + phase + " commit=" + commit
                + " at=" + (int)_lastGesturePoint.X + "," + (int)_lastGesturePoint.Y);
        }

        /// <summary>
        /// Applies the previewed order in ONE collection change, then clears the translations
        /// after a forced layout so nothing can be applied twice (the layout already matches the
        /// preview, therefore clear == no visible motion).
        /// </summary>
        private void CommitPreview(List<object> batch, int insertIndex)
        {
            var current = ItemsGridView.Items.ToList();
            var live = batch.Where(current.Contains).ToList();
            if (live.Count == 0) return;

            int boundary = BoundaryForPreview(insertIndex);
            List<object> desired = SlotMotion.OrderWithBatchAt(current, batch, boundary);
            if (desired == null) return;

            if (current.SequenceEqual(desired))
            {
                // Nothing changes position: release the preview translations smoothly.
                ReleaseAllTranslations(animate: true);
                DiagnosticsLog.Write("commit: order unchanged (index " + insertIndex + ")");
                return;
            }

            // A drag reorder is a user edit: snapshot BEFORE mutating so Ctrl+Z returns to the
            // pre-drag order, and save after so the new order survives a crash. Neither call
            // existed on the live drag path (only the dead legacy path pushed/saved).
            try
            {
                BeginUndoCoalescing();
                _ = PushUndoSnapshotAsync();
            }
            catch { }

            var selected = ItemsGridView.SelectedItems.ToList();
            try
            {
                foreach (object item in live) ItemsGridView.Items.Remove(item);
                int at = desired.IndexOf(live[0]);
                foreach (object item in live.OrderBy(desired.IndexOf)) ItemsGridView.Items.Insert(at++, item);

                foreach (object item in selected)
                {
                    if (ItemsGridView.Items.Contains(item) && !ItemsGridView.SelectedItems.Contains(item))
                    {
                        ItemsGridView.SelectedItems.Add(item);
                    }
                }
            }
            catch { }

            // Force the new layout, then drop every translation: no double-shift, no hole.
            try { ItemsGridView.UpdateLayout(); } catch { }
            ReleaseAllTranslations(animate: false);

            try { SaveItems(); } catch { }

            DiagnosticsLog.Write("commit order: " + string.Join(" ", ItemsGridView.Items.Cast<object>().Take(8).Select(DescribeItem)));
        }

        /// <summary>
        /// Moves the carried TILES into a folder card. A tile is removed from the grid only after
        /// it is really inside the group â€” a failed add must never delete it (that was the
        /// "the selected items disappeared" bug).
        /// </summary>
        private bool TryDropIntoFolder(GridViewTileGroup folder, List<object> batch)
        {
            try
            {
                List<GridViewTile> tiles = batch.OfType<GridViewTile>().ToList();
                if (tiles.Count == 0) return false;

                foreach (GridViewTile tile in tiles)
                {
                    bool landed = false;
                    try
                    {
                        folder.AddTilesFromDrag(tile);
                        landed = folder.Items.Contains(tile);
                    }
                    catch { landed = false; }

                    if (landed) ItemsGridView.Items.Remove(tile);
                    else DiagnosticsLog.Write("drop-into-folder: kept '" + tile.DisplayText + "'");
                }

                // SAVE AGAIN AFTER THE TOP-LEVEL COPIES ARE REMOVED: AddTileToGroup saved while
                // the tile was still in the main grid too (group child + loose tile). If the
                // process died before the next save the tab reloaded with the tile twice.
                try { SaveItems(); } catch { }
                try { CollectDragVisualInto(folder); } catch { }
                try { PlayGroupLandingPulse(folder); } catch { }
                try { UpdateItemCounts(); } catch { }
                DiagnosticsLog.Write("drop-into-folder: moved " + tiles.Count + " item(s) into '" + folder.DisplayText + "'");
                return true;
            }
            catch { return false; }
        }

        private void ReleaseAllTranslations(bool animate)
        {
            try
            {
                foreach (object item in ItemsGridView.Items)
                {
                    if (ItemsGridView.ContainerFromItem(item) is not FrameworkElement container) continue;
                    (double x, double y) = Motion.GetShift(container);
                    if (Math.Abs(x) < 0.5 && Math.Abs(y) < 0.5) continue;
                    Motion.ClearShift(container, animate);
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------ hook + watchdog

        private void InstallSessionHook()
        {
            try
            {
                StopSessionHook();
                _sessionHook = new GlobalMouseHook();
                _sessionHook.Moved += OnSessionHookMove;
                _sessionHook.LeftButtonUp += OnSessionHookUp;
                _sessionHook.RightButtonDown += OnSessionHookCancel;
                _sessionHook.Install();
            }
            catch { }
        }

        private void StopSessionHook()
        {
            try { _sessionHook?.Dispose(); } catch { }
            _sessionHook = null;
        }

        private void OnSessionHookMove(int screenX, int screenY)
        {
            if (_dragPhase == DragPhase.None) return;
            if (!ScreenToContent(screenX, screenY, out Point p)) return;
            DragSessionPointer(p);
        }

        private void OnSessionHookUp(int screenX, int screenY)
        {
            if (_dragPhase == DragPhase.None) return;
            if (ScreenToContent(screenX, screenY, out Point p)) _lastGesturePoint = p;

            bool wasDragging = _dragPhase == DragPhase.Dragging;
            bool moved = _liftMoved;
            object pressed = _pressedItem;

            if (!wasDragging)
            {
                bool held = _longPressFired;
                EndSession(commit: false, restoreVisuals: true);
                if (held && pressed != null) SelectFromHold(pressed);
                return;
            }

            if (wasDragging && !moved)
            {
                // HOLD WITHOUT TRAVEL = selection gesture, not a reorder. Without this the plain
                // long-press "committed" the gap that opens at the press point and shifted the
                // card one slot right — and multi-select could never be reached at all.
                EndSession(commit: false, restoreVisuals: true);
                if (pressed != null) SelectFromHold(pressed);
                _suppressNextClick = true;
                return;
            }

            EndSession(commit: true, restoreVisuals: true);
            if (wasDragging) _suppressNextClick = true;
        }

        private void OnSessionHookCancel(int screenX, int screenY)
        {
            if (_dragPhase == DragPhase.None) return;
            EndSession(commit: false, restoreVisuals: true);
        }

        private void StartSessionWatchdog()
        {
            try
            {
                StopSessionWatchdog();
                _buttonSeenDownUtc = DateTime.UtcNow;
                var timer = DispatcherQueue.CreateTimer();
                timer.Interval = TimeSpan.FromMilliseconds(120);
                timer.IsRepeating = true;
                timer.Tick += (_, _) =>
                {
                    try
                    {
                        if (_dragPhase == DragPhase.None) { StopSessionWatchdog(); return; }
                        if (IsLeftButtonDown()) { _buttonSeenDownUtc = DateTime.UtcNow; return; }
                        if ((DateTime.UtcNow - _buttonSeenDownUtc).TotalMilliseconds > 900)
                        {
                            bool wdDragging = _dragPhase == DragPhase.Dragging;
                            bool wdMoved = _liftMoved;
                            object wdPressed = _pressedItem;
                            // The release was never observed (hook missed it or the drag died):
                            // do not commit a drop the user never made.
                            EndSession(commit: false, restoreVisuals: true);
                            if (wdDragging && !wdMoved && wdPressed != null)
                            {
                                SelectFromHold(wdPressed);
                                _suppressNextClick = true;
                            }
                        }
                    }
                    catch { }
                };
                _sessionWatchdog = timer;
                timer.Start();
            }
            catch { }
        }

        private void StopSessionWatchdog()
        {
            try { _sessionWatchdog?.Stop(); } catch { }
            _sessionWatchdog = null;
        }

        // ------------------------------------------------------------------ diagnostics

        private DateTime _lastSessionDiagUtc;

        private void DiagSession(Point p)
        {
            try
            {
                if (Environment.GetEnvironmentVariable("LAUNCHERX_DIAG") != "1") return;
                if ((DateTime.UtcNow - _lastSessionDiagUtc).TotalMilliseconds < 250) return;
                _lastSessionDiagUtc = DateTime.UtcNow;

                Point deck = _dragGhost?.CurrentDeckPosition ?? new Point(double.NaN, double.NaN);
                Point rendered = _dragGhost?.DeckXamlPosition ?? new Point(double.NaN, double.NaN);
                DiagnosticsLog.Write("session ptr=" + (int)p.X + "," + (int)p.Y
                    + " index=" + _insertIndex + " steps=" + _previewStepCount
                    + " deck=" + (int)deck.X + "," + (int)deck.Y
                    + " rendered=" + (int)rendered.X + "," + (int)rendered.Y);
            }
            catch { }
        }
    }
}
