using LauncherXWinUI.Classes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Foundation;

namespace LauncherXWinUI
{
    /// <summary>
    /// SLOT GEOMETRY of the launcher grid.
    ///
    /// The grid is a uniform <c>ItemsWrapGrid</c>: cell (0,0) sits at the panel origin and every
    /// item's slot is a pure function of its index. That makes "where does this card have to
    /// travel to" a subtraction instead of a layout read — the core of the drag/reorder motion
    /// (no per-frame TransformToVisual, no forced UpdateLayout).
    /// </summary>
    internal sealed class GridSlotMap
    {
        internal double CellWidth { get; private set; } = 1;
        internal double CellHeight { get; private set; } = 1;
        internal double OriginX { get; private set; }
        internal double OriginY { get; private set; }
        internal int Columns { get; private set; } = 1;

        internal bool IsValid => CellWidth > 1 && CellHeight > 1 && Columns >= 1;

        /// <summary>Top-left of slot <paramref name="index"/>, in grid coordinates.</summary>
        internal Point SlotOf(int index)
        {
            if (index < 0) index = 0;
            int col = index % Columns;
            int row = index / Columns;
            return new Point(OriginX + (col * CellWidth), OriginY + (row * CellHeight));
        }

        /// <summary>How far a card moves when it goes from slot <paramref name="from"/> to <paramref name="to"/>.</summary>
        internal Point Delta(int from, int to)
        {
            if (from == to) return new Point(0, 0);
            Point a = SlotOf(from);
            Point b = SlotOf(to);
            return new Point(b.X - a.X, b.Y - a.Y);
        }

        /// <summary>Circle through a real antialiased approximation (used for the RTL flip).</summary>
        internal bool IsSameRow(int indexA, int indexB)
            => Columns > 0 && (indexA / Columns) == (indexB / Columns);

        internal static GridSlotMap Capture(ListViewBase grid)
        {
            var map = new GridSlotMap();
            if (grid == null) return map;
            try
            {
                if (grid.ItemsPanelRoot is ItemsWrapGrid panel)
                {
                    double itemW = panel.ItemWidth;
                    double itemH = panel.ItemHeight;
                    if (!double.IsNaN(itemW) && itemW > 1 && !double.IsNaN(itemH) && itemH > 1)
                    {
                        map.CellWidth = itemW;
                        map.CellHeight = itemH;
                    }
                    Point origin = panel.TransformToVisual(grid).TransformPoint(new Point(0, 0));
                    map.OriginX = origin.X;
                    map.OriginY = origin.Y;

                    double panelWidth = panel.ActualWidth;
                    if (panelWidth > 1 && map.CellWidth > 1)
                    {
                        map.Columns = Math.Max(1, (int)Math.Floor((panelWidth / map.CellWidth) + 0.01));
                    }
                }

                // FALLBACK: derive cell size from two realised containers on the same row.
                if (!map.IsValid)
                {
                    FrameworkElement first = null;
                    FrameworkElement second = null;
                    int firstIndex = -1;
                    for (int i = 0; i < grid.Items.Count && i < 64; i++)
                    {
                        if (grid.ContainerFromIndex(i) is not FrameworkElement fe || fe.ActualWidth <= 0) continue;
                        if (first == null)
                        {
                            first = fe;
                            firstIndex = i;
                        }
                        else
                        {
                            second = fe;
                            break;
                        }
                    }
                    if (first != null && second != null)
                    {
                        Point p1 = LayoutPoint(first, grid);
                        Point p2 = LayoutPoint(second, grid);
                        double dx = Math.Abs(p2.X - p1.X);
                        double dy = Math.Abs(p2.Y - p1.Y);
                        if (dx > 1) map.CellWidth = dx;
                        if (dy > 1) map.CellHeight = dy;
                        map.OriginX = p1.X - ((firstIndex % Math.Max(1, map.Columns)) * map.CellWidth);
                        map.OriginY = p1.Y;
                    }
                }

                if (map.Columns <= 1 && map.CellWidth > 1)
                {
                    double width = PanelWidthOf(grid);
                    if (width <= 1 && grid is FrameworkElement gfe)
                    {
                        // Last resort: the grid's own width minus its padding.
                        width = gfe.ActualWidth - 32;
                    }
                    if (width > 1) map.Columns = Math.Max(1, (int)Math.Floor((width / map.CellWidth) + 0.01));
                }

                // DERIVE COLUMNS FROM THE REALISED CONTAINERS when the panel width is unknown.
                // A wrong column count turns every row-hop into a diagonal jump — exactly the
                // "one card flies right, another drops down, a hole stays in the middle" report.
                if (map.Columns <= 1 && map.CellWidth > 1)
                {
                    double gridWidth = (grid as FrameworkElement)?.ActualWidth ?? 0;
                    if (gridWidth > 1) map.Columns = Math.Max(1, (int)Math.Floor((gridWidth / map.CellWidth) + 0.01));
                }

                // AUTHORITATIVE CHECK: count the containers that share the first realised row.
                // This is measured from real layout, so it beats any width/ceil arithmetic.
                try
                {
                    double firstRowY = double.NaN;
                    int inRow = 0;
                    for (int i = 0; i < grid.Items.Count && i < 64; i++)
                    {
                        if (grid.ContainerFromIndex(i) is not FrameworkElement fe || fe.ActualWidth <= 0) continue;
                        // LAYOUT position: a container translated by the live drag preview keeps
                        // its layout slot. Measuring the visual position made a preview (cards
                        // slid by one cell, some across a row) read as ONE row of 6 -> Columns=6
                        // mid-drag -> cell->index math wrong -> previews stopped reacting / cards
                        // landed on each other and left holes.
                        Point p = LayoutPoint(fe, grid);
                        if (double.IsNaN(firstRowY)) { firstRowY = p.Y; inRow = 1; continue; }
                        if (Math.Abs(p.Y - firstRowY) < 4) inRow++;
                        else break;
                    }
                    if (inRow >= 2) map.Columns = inRow;
                }
                catch { }

                if (map.Columns < 1) map.Columns = 1;
            }
            catch { }
            return map;

            // Position of an element as LAYOUT placed it: the transform point minus the drag
            // preview's translation (RenderTransform TranslateX/Y). Never fooled by animation.
            static Point LayoutPoint(FrameworkElement fe, ListViewBase grid)
            {
                Point p = fe.TransformToVisual(grid).TransformPoint(new Point(0, 0));
                try
                {
                    if (fe.RenderTransform is CompositeTransform ct)
                    {
                        p.X -= ct.TranslateX;
                        p.Y -= ct.TranslateY;
                    }
                }
                catch { }
                return p;
            }

            static double PanelWidthOf(ListViewBase g)
            {
                try
                {
                    if (g.ItemsPanelRoot is ItemsWrapGrid p) return p.ActualWidth;
                }
                catch { }
                return 0;
            }
        }
    }

    /// <summary>
    /// SLOT MOTION ENGINE — the drag/reorder choreography.
    ///
    /// Live drag: cards re-flow the moment the pointer crosses a cell, by TRANSLATING their
    /// container (a render transform — layout is untouched, so nothing fights the layout pass
    /// and the drag itself can never be cancelled by a collection change). The grid's Items
    /// collection is not modified until the drop, which is what makes this safe: one move
    /// instead of a stream of Remove/Insert calls per pointer event, and the container that the
    /// OS is currently dragging never disappears from under it.
    ///
    /// Drop: the committed order is applied in one shot and every translated card is released
    /// to its layout position (which is exactly where the preview already put it, so the
    /// release is invisible), then the dropped cards land with a settle beat.
    /// </summary>
    internal static class SlotMotion
    {
        /// <summary>Live-drag slot glide (kept for callers that still pass a duration).</summary>
        internal const int LiveShiftMs = 170;

        /// <summary>Delay of the reflow wave for a card whose new slot is d slots from the gap.</summary>
        internal static int WaveDelay(int distanceInSlots)
            => Math.Min(Math.Max(0, distanceInSlots), Motion.WaveMaxSteps) * Motion.WaveStaggerMs;

        /// <summary>
        /// Glides every card that changes slot from the CURRENT order to <paramref name="desired"/>.
        /// Returns the number of cards that moved.
        /// </summary>
        internal static int ShiftToOrder(ListViewBase grid, IReadOnlyList<object> currentOrder,
            IReadOnlyList<object> desiredOrder, ICollection<object> skip = null)
        {
            if (grid == null || currentOrder == null || desiredOrder == null) return 0;
            if (!Motion.AnimationsEnabled) return 0;

            var map = GridSlotMap.Capture(grid);
            if (!map.IsValid) return 0;

            // Index lookup: desired position for every item, one pass.
            var desiredIndex = new Dictionary<object, int>(desiredOrder.Count);
            for (int i = 0; i < desiredOrder.Count; i++)
            {
                if (!desiredIndex.ContainsKey(desiredOrder[i])) desiredIndex[desiredOrder[i]] = i;
            }

            // WAVE ORIGIN: the block the carried batch will occupy. Cards are delayed in
            // proportion to their slot distance from that block, so the gap visibly "opens"
            // outwards instead of every card twitching at once.
            int blockStart = -1, blockLength = 0;
            if (skip != null && skip.Count > 0)
            {
                for (int i = 0; i < desiredOrder.Count; i++)
                {
                    if (!skip.Contains(desiredOrder[i])) continue;
                    if (blockStart < 0) blockStart = i;
                    blockLength++;
                }
            }

            int moved = 0;
            for (int i = 0; i < currentOrder.Count; i++)
            {
                object item = currentOrder[i];
                if (skip != null && skip.Contains(item)) continue;
                if (!desiredIndex.TryGetValue(item, out int target)) continue;
                if (target == i) continue;

                if (grid.ContainerFromItem(item) is not FrameworkElement container) continue;
                if (container.ActualWidth <= 0) continue;

                Point delta = map.Delta(i, target);
                if (Math.Abs(delta.X) < 0.5 && Math.Abs(delta.Y) < 0.5) continue;

                // SPRING, NOT A TWEEN. The card keeps its current position and velocity, so a
                // boundary that flips back and forth mid-flight bends the path instead of
                // restarting it. The wave delay is applied only when the card is not already
                // travelling towards this target.
                int delay = 0;
                if (blockStart >= 0)
                {
                    int d = target < blockStart ? blockStart - target
                          : (target > blockStart + blockLength - 1 ? target - (blockStart + blockLength - 1) : 0);
                    delay = WaveDelay(d);
                }
                Motion.SpringShiftTo(container, delta.X, delta.Y, Motion.CardOmega, Motion.CardZeta, delay);
                moved++;
            }
            return moved;
        }

        /// <summary>Releases every translated container back to its layout position.</summary>
        internal static void ReleaseAll(ListViewBase grid, bool animate = true)
        {
            if (grid == null) return;
            try
            {
                foreach (object item in grid.Items)
                {
                    if (grid.ContainerFromItem(item) is FrameworkElement container)
                    {
                        (double x, double y) = Motion.GetShift(container);
                        if (Math.Abs(x) < 0.5 && Math.Abs(y) < 0.5) continue;
                        Motion.ClearShift(container, animate);
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// Computes the order the grid will have when the <paramref name="batch"/> is dropped at
        /// <paramref name="boundary"/> (an insertion index in the CURRENT list). Pure function —
        /// no collection is touched, so it is safe to call on every DragOver.
        /// </summary>
        internal static List<object> OrderWithBatchAt(IReadOnlyList<object> currentOrder,
            IReadOnlyList<object> batch, int boundary)
        {
            var batchSet = new HashSet<object>(batch);
            var rest = currentOrder.Where(item => !batchSet.Contains(item)).ToList();
            int insertAt = currentOrder.Take(Math.Max(0, Math.Min(boundary, currentOrder.Count)))
                                        .Count(item => !batchSet.Contains(item));
            insertAt = Math.Max(0, Math.Min(insertAt, rest.Count));
            rest.InsertRange(insertAt, batch.Where(currentOrder.Contains));
            return rest;
        }

        /// <summary>Slot rect of the insertion boundary, for the drop indicator.</summary>
        internal static Rect BoundaryRect(ListViewBase grid, int boundary, int itemCount, double height)
        {
            var map = GridSlotMap.Capture(grid);
            if (!map.IsValid || itemCount <= 0) return new Rect(0, 0, 0, 0);

            int clamped = Math.Max(0, Math.Min(boundary, itemCount));
            Point slot;
            double width = 3;
            if (clamped >= itemCount)
            {
                Point last = map.SlotOf(itemCount - 1);
                slot = new Point(last.X + map.CellWidth - 2, last.Y);
            }
            else
            {
                slot = map.SlotOf(clamped);
                slot = new Point(slot.X - 1, slot.Y);
            }
            return new Rect(slot.X, slot.Y + 6, width, Math.Max(24, height - 12));
        }
    }

    /// <summary>
    /// Legacy-compatible façade over <see cref="SlotMotion"/> used by the group dialog's own
    /// grid, which still reorders through the native ListView pipeline. Kept because that code
    /// path is well tested; the main grid uses the live preview above instead.
    /// </summary>
    internal static class ReorderAnimator
    {
        internal static bool AnimationsEnabled => Motion.AnimationsEnabled;

        /// <summary>Snapshot of every realised container's slot, keyed by item.</summary>
        internal static Dictionary<object, Point> CaptureSlots(ItemsControl grid)
        {
            var slots = new Dictionary<object, Point>();
            if (grid == null) return slots;
            try
            {
                foreach (object item in grid.Items)
                {
                    if (grid.ContainerFromItem(item) is FrameworkElement fe && fe.ActualWidth > 0)
                    {
                        try { slots[item] = fe.TransformToVisual(grid).TransformPoint(new Point(0, 0)); }
                        catch { }
                    }
                }
            }
            catch { }
            return slots;
        }

        /// <summary>
        /// FLIP glide for a grid whose order already changed through the native pipeline: every
        /// container that moved translates from its old slot into its new one and is released
        /// exactly on arrival.
        /// </summary>
        internal static void PlayReorder(ItemsControl grid, Dictionary<object, Point> before,
            IEnumerable<object> exclude = null)
        {
            if (grid == null || before == null || before.Count == 0 || !Motion.AnimationsEnabled) return;
            try
            {
                var excludeSet = exclude == null ? null : new HashSet<object>(exclude);
                int index = 0;
                foreach (object item in grid.Items)
                {
                    if (excludeSet != null && excludeSet.Contains(item)) continue;
                    if (grid.ContainerFromItem(item) is not FrameworkElement fe || fe.ActualWidth <= 0) continue;
                    if (!before.TryGetValue(item, out Point old)) continue;

                    Point now;
                    try { now = fe.TransformToVisual(grid).TransformPoint(new Point(0, 0)); }
                    catch { continue; }

                    double dx = old.X - now.X;
                    double dy = old.Y - now.Y;
                    if (Math.Abs(dx) < 0.5 && Math.Abs(dy) < 0.5) continue;

                    // Start ON the old slot, then fly home.
                    CompositeTransform transform = Motion.EnsureShiftTransform(fe);
                    if (transform == null) continue;
                    (double existingX, double existingY) = Motion.GetShift(fe);
                    transform.TranslateX = existingX + dx;
                    transform.TranslateY = existingY + dy;
                    Motion.ShiftTo(fe, 0, 0, Motion.MoveMs, EasingMode.EaseOut, Motion.Stagger(index));
                    index++;
                }
            }
            catch { }
        }

        /// <summary>Drag lift: the grabbed card rises slightly under the deck.</summary>
        internal static void LiftForDrag(FrameworkElement fe)
        {
            if (fe == null || !Motion.AnimationsEnabled) return;
            Motion.ScaleTo(fe, 1.06, Motion.QuickMs, EasingMode.EaseOut);
        }

        /// <summary>Drag settle: the grabbed card lands back at rest with a soft bounce.</summary>
        internal static void SettleFromDrag(FrameworkElement fe)
        {
            if (fe == null || !Motion.AnimationsEnabled) return;
            Motion.ScaleTo(fe, 1.0, Motion.MoveMs, EasingMode.EaseOut);
        }
    }

    /// <summary>
    /// MainWindow wiring of the slot engine: preview while the pointer moves, commit on drop,
    /// restore on cancel. See <see cref="SlotMotion"/> for the choreography itself.
    /// </summary>
    public sealed partial class MainWindow : WinUIEx.WindowEx
    {
        // Order snapshot taken when the drag starts (the collection is NOT mutated while the
        // pointer moves, so Items itself stays authoritative; this is only for change detection).
        private List<object> _reorderOrderAtDragStart;

        // The insertion boundary the live preview is currently showing (int.MinValue = none).
        private int _reorderPreviewBoundary = int.MinValue;

        // Cards currently hidden because the drag deck is carrying them.
        private readonly List<FrameworkElement> _reorderHiddenOrigins = new List<FrameworkElement>();

        /// <summary>
        /// Starts a reorder session: remembers the order and clears any translation left over
        /// from a previous drag so every card begins from a clean layout position.
        /// </summary>
        private void BeginReorderSession()
        {
            try
            {
                _reorderOrderAtDragStart = ItemsGridView.Items.ToList();
                _reorderPreviewBoundary = int.MinValue;
                SlotMotion.ReleaseAll(ItemsGridView, animate: false);

                // PRE-DRAG SLOTS: the native reorder moves the collection during the gesture, so
                // this is the only moment the "before" layout is available. The drop then glides
                // every moved card from here to its final slot.
                _preDragSlots = ReorderAnimator.CaptureSlots(ItemsGridView);
            }
            catch
            {
                _reorderOrderAtDragStart = null;
                _preDragSlots = null;
            }
        }

        private Dictionary<object, Point> _preDragSlots;

        /// <summary>
        /// LIVE PREVIEW: re-flows the grid for <paramref name="boundary"/> without touching the
        /// Items collection. Cheap enough to run on every DragOver.
        /// </summary>
        /// <returns>True when the preview moved cards (i.e. the boundary changed).</returns>
        private bool PreviewReorderAt(int boundary)
        {
            if (_batchReorderBatch == null || _batchReorderBatch.Count == 0) return false;
            if (boundary < 0) return false;
            if (boundary == _reorderPreviewBoundary) return false;
            if (_reorderOrderAtDragStart == null) BeginReorderSession();
            if (_reorderOrderAtDragStart == null) return false;

            List<object> current = _reorderOrderAtDragStart;
            List<object> desired = SlotMotion.OrderWithBatchAt(current, _batchReorderBatch, boundary);
            if (desired == null) return false;

            _reorderPreviewBoundary = boundary;
            int shifted = SlotMotion.ShiftToOrder(ItemsGridView, current, desired, _batchReorderBatch);
            if (Environment.GetEnvironmentVariable("LAUNCHERX_DIAG") == "1")
            {
                var m = GridSlotMap.Capture(ItemsGridView);
                DiagnosticsLog.Write("preview boundary=" + boundary + " shifted=" + shifted
                    + " cols=" + m.Columns + " cell=" + (int)m.CellWidth + "x" + (int)m.CellHeight
                    + " origin=" + (int)m.OriginX + "," + (int)m.OriginY);
            }
            return shifted > 0;
        }

        /// <summary>Clears the live preview (cancel, drop outside, ESC).</summary>
        private void CancelReorderPreview(bool animate = true)
        {
            _reorderPreviewBoundary = int.MinValue;
            SlotMotion.ReleaseAll(ItemsGridView, animate);
        }

        /// <summary>
        /// COMMITS the previewed order into the grid's Items collection with ONE pass of
        /// Remove/Insert, then REBASES every translation so no card jumps: a card's shift is
        /// re-expressed against its new layout position, and whatever travel is left (a drop
        /// that landed mid-preview) is glided out.
        /// </summary>
        private bool CommitReorderPreview(int boundary)
        {
            if (_batchReorderBatch == null || _batchReorderBatch.Count == 0) return false;

            var current = ItemsGridView.Items.ToList();
            var batch = _batchReorderBatch.Where(current.Contains).ToList();
            if (batch.Count == 0) return false;

            List<object> desired = SlotMotion.OrderWithBatchAt(current, batch, boundary);
            if (desired == null || current.SequenceEqual(desired))
            {
                // Nothing to change: just release the cards to their layout positions.
                CancelReorderPreview();
                return false;
            }

            // FLIP SOURCE: where every card sits right now (layout position), plus the translation
            // the live preview has already applied to it. Both are needed: the preview shift must
            // be SUBTRACTED when the layout changes, otherwise the card ends up double-shifted and
            // the grid splits apart with a hole in the middle.
            GridSlotMap map = GridSlotMap.Capture(ItemsGridView);
            var moves = new List<(FrameworkElement Container, double ShiftX, double ShiftY, double TravelX, double TravelY)>();
            if (map.IsValid)
            {
                for (int i = 0; i < current.Count; i++)
                {
                    object item = current[i];
                    if (ItemsGridView.ContainerFromItem(item) is not FrameworkElement c) continue;
                    int target = desired.IndexOf(item);
                    if (target < 0 || target == i) continue;
                    (double sx, double sy) = Motion.GetShift(c);
                    Point travel = map.Delta(i, target);
                    moves.Add((c, sx, sy, travel.X, travel.Y));
                }
            }

            var selected = ItemsGridView.SelectedItems.ToList();
            _batchReorderUpdating = true;
            try
            {
                // Remove the whole batch first, then insert it as a block — layout is
                // invalidated but only runs once per render pass, so this is one arrange.
                foreach (object item in batch) ItemsGridView.Items.Remove(item);
                int insertAt = desired.IndexOf(batch[0]);
                foreach (object item in batch.OrderBy(desired.IndexOf))
                {
                    ItemsGridView.Items.Insert(insertAt++, item);
                }

                foreach (object item in selected)
                {
                    if (ItemsGridView.Items.Contains(item) && !ItemsGridView.SelectedItems.Contains(item))
                    {
                        ItemsGridView.SelectedItems.Add(item);
                    }
                }
                _batchReorderCommitted = true;
            }
            finally
            {
                FinishBatchReorderUpdate();
            }

            // REBASE + GLIDE: keep the visual position exactly where the preview left it (shift
            // minus the layout travel) and then relax to zero, so every card settles into a
            // contiguous slot instead of flying off to one side.
            foreach ((FrameworkElement container, double shiftX, double shiftY, double travelX, double travelY) in moves)
            {
                Motion.SetShift(container, shiftX - travelX, shiftY - travelY);
                Motion.ShiftTo(container, 0, 0, 220);
            }

            _reorderPreviewBoundary = int.MinValue;
            DiagnosticsLog.Write("commit reordered " + batch.Count + " item(s) to " + desired.IndexOf(batch[0])
                + " now-first=" + (ItemsGridView.Items.Count > 0 ? DescribeItem(ItemsGridView.Items[0]) : "-"));
            return true;
        }

        private static string DescribeItem(object item)
        {
            try
            {
                if (item is Controls.GridViewItems.GridViewTile tile) return tile.DisplayText ?? "(tile)";
                if (item is Controls.GridViewItems.GridViewTileGroup group) return "group:" + group.DisplayText;
            }
            catch { }
            return item?.GetType().Name ?? "-";
        }

        /// <summary>
        /// Hides the real cards that the deck is carrying so their slots can be filled by the
        /// neighbours (the launcher "pick up and the grid closes behind you" behaviour).
        /// </summary>
        private void HideReorderOrigins(IEnumerable<FrameworkElement> cards)
        {
            try
            {
                foreach (FrameworkElement card in cards)
                {
                    if (card == null || _reorderHiddenOrigins.Contains(card)) continue;
                    _reorderHiddenOrigins.Add(card);
                    Motion.FadeTo(card, 0.0, Motion.TapMs);
                }
            }
            catch { }
        }

        /// <summary>
        /// Keeps the dragged cards visible but recessed (used when the floating deck is not on
        /// screen, e.g. its snapshot could not be captured). Tracked in the same list as the
        /// hidden ones, so <see cref="ShowReorderOrigins"/> always restores them.
        /// </summary>
        private void DimReorderOrigins(IEnumerable<FrameworkElement> cards, double opacity)
        {
            try
            {
                foreach (FrameworkElement card in cards)
                {
                    if (card == null) continue;
                    if (!_reorderHiddenOrigins.Contains(card)) _reorderHiddenOrigins.Add(card);
                    Motion.FadeTo(card, opacity, Motion.TapMs);
                }
            }
            catch { }
        }

        /// <summary>
        /// SAFETY NET: after any gesture, no card may stay translucent/hidden. Runs in one pass
        /// over the items so a missed restore can never leave an item invisible.
        /// </summary>
        private void EnsureAllCardsVisible()
        {
            try
            {
                foreach (object item in ItemsGridView.Items)
                {
                    if (item is FrameworkElement element && element.Opacity < 0.999)
                    {
                        element.Opacity = 1.0;
                    }
                }
                _reorderHiddenOrigins.Clear();
            }
            catch { }
        }

        /// <summary>
        /// SETTLE SWEEP: after the drop animations have had time to finish, every card is put
        /// exactly on its layout position with full opacity. The glide and the container
        /// recycling can race, and a single stale offset shows up as a hole in the row — this
        /// pass makes that impossible, at the cost of one cheap loop per drop.
        /// </summary>
        private void ScheduleSettleSweep()
        {
            try
            {
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    try
                    {
                        int i = 0;
                        var report = new System.Text.StringBuilder("settle:");
                        foreach (object item in ItemsGridView.Items)
                        {
                            if (item is not FrameworkElement element) continue;
                            double opBefore = element.Opacity;
                            element.Opacity = 1.0;

                            double sx = 0, sy = 0;
                            if (ItemsGridView.ContainerFromItem(item) is FrameworkElement container)
                            {
                                (sx, sy) = Motion.GetShift(container);
                                Motion.ClearShift(container, animate: false);
                            }
                            report.Append(' ').Append(i).Append('=').Append(DescribeItem(item))
                                  .Append("(op").Append((int)(opBefore * 100))
                                  .Append(",dx").Append((int)sx)
                                  .Append(",dy").Append((int)sy).Append(')');
                            i++;
                        }
                        _reorderHiddenOrigins.Clear();
                        DiagnosticsLog.Write(report.ToString());
                    }
                    catch { }
                });
            }
            catch { }
        }

        /// <summary>Brings every hidden card back (drop, cancel, or a new session).</summary>
        private void ShowReorderOrigins(int durationMs = Motion.MoveMs)
        {
            try
            {
                foreach (FrameworkElement card in _reorderHiddenOrigins)
                {
                    Motion.FadeTo(card, 1.0, durationMs);
                    Motion.ScaleTo(card, 1.0, durationMs, EasingMode.EaseOut);
                }
            }
            catch { }
            _reorderHiddenOrigins.Clear();
        }

        /// <summary>
        /// Final glide after the native reorder: neighbours travel from the last captured slots
        /// to their final positions, then every translation is released so layout owns the cards
        /// again (a recycled container must never inherit a stale offset).
        /// </summary>
        private void PlayNativeReorderFlight(IEnumerable<object> items)
        {
            try
            {
                Dictionary<object, Point> slots = _preDragSlots ?? _liveSlots;
                if (slots != null && slots.Count > 0)
                {
                    // Gesture is over and the UI thread is free again: every card glides from its
                    // pre-drag slot into the slot the native reorder gave it.
                    ReorderAnimator.PlayReorder(ItemsGridView, slots, items);
                }
                else
                {
                    SlotMotion.ReleaseAll(ItemsGridView);
                }
                _liveSlots = null;
                _preDragSlots = null;
            }
            catch { }
        }
    }
}
