using LauncherXWinUI.Classes;
using LauncherXWinUI.Controls.GridViewItems;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using System;
using WinUIEx;

namespace LauncherXWinUI
{
    /// <summary>
    /// Partial of MainWindow holding the GROUP-BOX LAYOUT ENGINE: LayoutGroupBoxes divides the
    /// grid width into N columns and sizes group cards, standalone tiles and ItemsWrapGrid
    /// cells (uniform cells, maximise convergence via the panel own SizeChanged, one deferred
    /// re-run per resize, and scroll-position preservation across the re-measure).
    /// </summary>
    public sealed partial class MainWindow : WinUIEx.WindowEx
    {
        // Guard so a deferred LayoutGroupBoxes re-run is only ever scheduled once per resize.
        private bool _layoutReschedulePending = false;

        // REENTRANCY GUARD (performance pass): LayoutGroupBoxes is invoked from the GridView's
        // SizeChanged, the window's SizeChanged AND the ItemsWrapGrid's own SizeChanged hook —
        // inside a single resize that ran it two to three times, each pass invalidating measure
        // and re-assigning every card's size. A run started while another is in flight is now
        // coalesced into ONE trailing run.
        private bool _layoutRunning = false;
        private bool _layoutQueued = false;

        // Guard so the ItemsWrapGrid.SizeChanged convergence hook is only attached once.
        private bool _panelSizeHooked = false;

        // Guard + memory for the item-count watcher (see ContainerContentChanging below).
        private bool _itemsCountHooked = false;
        private int _lastLayoutItemCount = -1;


        /// <summary>
        /// Lays out the group boxes so they fill the window's width: the available width is divided
        /// evenly among the requested number of columns (user request #5/#9). Box size AND label
        /// font scale with the resulting box width. 0 columns = automatic (fit as many as possible).
        /// </summary>
        public void LayoutGroupBoxes(int columns)
        {
            if (_layoutRunning)
            {
                // Coalesce: one trailing run is enough to converge on the final width.
                if (!_layoutQueued)
                {
                    _layoutQueued = true;
                    this.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                    {
                        _layoutQueued = false;
                        try { LayoutGroupBoxes(columns); } catch { }
                    });
                }
                return;
            }

            _layoutRunning = true;
            try
            {
                // SCROLL POSITION PRESERVATION (user: opening/closing Settings and window
                // resizes reset the grid to the top). LayoutGroupBoxes changes ItemWidth/
                // ItemHeight and calls InvalidateMeasure on the ItemsWrapGrid, which makes the
                // internal ScrollViewer re-measure and jump to offset 0. Capture the offset
                // BEFORE the layout change and restore it right after the measure pass
                // settles (deferred so the re-measure has already run).
                double savedVerticalOffset = -1;
                ScrollViewer layoutScrollViewer = FindScrollViewer(ItemsGridView);
                if (layoutScrollViewer != null && layoutScrollViewer.VerticalOffset > 0.5)
                {
                    savedVerticalOffset = layoutScrollViewer.VerticalOffset;
                }
                // Available width: PREFER THE REAL MEASURED WIDTH OF THE ITEMS PANEL. The GridView
                // in MainWindow.xaml carries Padding="0,0,12,0" and an internal ScrollViewer, so
                // BOTH the window's outer bounds AND ItemsGridView.ActualWidth overestimate the
                // space the cells actually get ï¿½ e.g. ActualWidth=807 but the panel only receives
                // 795, so with 3 columns each 269px cell row totalled 807 > 795 and the wrap grid
                // silently dropped the last column ("configured 3, shows 2"). ItemsPanelRoot (the
                // ItemsWrapGrid itself) is measured inside that viewport, so its ActualWidth is
                // the exact usable width.
                double viewport = 0;
                ItemsWrapGrid layoutWrapGrid = ItemsGridView.ItemsPanelRoot as ItemsWrapGrid;
                try
                {
                    if (layoutWrapGrid != null)
                    {
                        viewport = layoutWrapGrid.ActualWidth;
                    }
                }
                catch { }
                if (viewport <= 200)
                {
                    // Fallback before first measure: subtract the GridView's own Padding from
                    // ActualWidth (the internal ScrollViewer consumes it).
                    try { viewport = ItemsGridView.ActualWidth - ItemsGridView.Padding.Left - ItemsGridView.Padding.Right; } catch { }
                }
                if (viewport <= 200)
                {
                    double bounds = 0;
                    try { bounds = this.Bounds.Width; } catch { }
                    // Rough pre-measure estimate: window minus ControlsGrid side margins (20px
                    // each) minus ItemsGridView side margins (16px each) minus its right Padding.
                    viewport = bounds - 80;
                }
                if (viewport <= 200)
                {
                    viewport = 960; // sensible default for a typical window
                }

                double available = viewport;

                double autoUnit = 180.0 * (UserSettingsClass.GridScale > 0.05 ? Math.Min(6.0, UserSettingsClass.GridScale) : 1.0);
                int cols = columns <= 0 ? Math.Max(1, (int)Math.Floor(available / autoUnit)) : columns;

                // ALL column counts (including 1) share the same fill formula so the box size
                // scales with the available width exactly like the multi-column modes (user: a
                // single row used to stay at a fixed 320px instead of growing into the empty
                // space).
                ItemsGridView.HorizontalAlignment = HorizontalAlignment.Stretch;

                // ICON SCALE SIZES THE CARDS, NOT THE COLUMN COUNT. The old model divided the
                // requested count by the icon scale (cols = round(GroupColumns / iconScale)),
                // so picking 6 at scale 2.05 showed 3 boxes and picking 4 or 5 still showed 2 —
                // the setting looked dead (user report). Now the count is what the user picked
                // and the slider only sizes the cards through IconScaleFactor() below.
                double iconScale = UserSettingsClass.GridScale;
                if (double.IsNaN(iconScale) || iconScale <= 0.05) iconScale = 1.0;
                iconScale = Math.Max(0.25, Math.Min(6.0, iconScale));

                // "Group boxes per row" is LITERAL (user: the option "does not work correctly"):
                // choosing 6 must give 6 boxes in a row. The old rule divided the count by the
                // icon scale (cols = round(columns / scale)), so with scale 2.05 picking 6 showed
                // 3 boxes and picking 4 or 5 still showed 2 — the setting looked dead. The icon
                // scale now only sizes the icons inside the cards; the column count is the number
                // the user picked (0 = Auto still fits as many as the scaled unit allows).
                if (columns > 0)
                {
                    cols = Math.Max(1, Math.Min(40, columns));
                }

                // REQUESTED COLUMNS = MAXIMUM, ROW ALWAYS FILLS THE WIDTH (user, chosen in the
                // clarification form): with fewer cards than the chosen count, the cards GROW so
                // the row is filled edge to edge — never leave an empty strip on the right.
                // As soon as there are at least as many items as the chosen count, the chosen
                // count applies exactly (10 items + 10 => 10 columns).
                try
                {
                    int layoutItemCount = ItemsGridView.Items.Count;
                    if (columns > 0 && layoutItemCount > 0 && layoutItemCount < cols)
                    {
                        cols = layoutItemCount;
                    }
                }
                catch { }

                // ADD / REMOVE SAFETY NET (user: "the items I add don't get sized to match"):
                // every card's size — and the column count, which is capped by the real item
                // count — depends on Items.Count, so an insert/remove from ANY path (Add buttons,
                // drop, undo/redo, delete, group dialog) has to re-run this layout. WinUI's
                // ItemCollection raises no CollectionChanged, so watch the count through
                // ContainerContentChanging (fires whenever a container is realised) and only
                // re-layout when the count really differs from the one this pass used.
                _lastLayoutItemCount = ItemsGridView.Items.Count;
                if (!_itemsCountHooked)
                {
                    _itemsCountHooked = true;
                    try
                    {
                        ItemsGridView.ContainerContentChanging += (sender, args) =>
                        {
                            try
                            {
                                if (ItemsGridView.Items.Count == _lastLayoutItemCount) return;
                                if (_layoutReschedulePending || _layoutRunning) return;
                                _layoutReschedulePending = true;
                                this.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                                {
                                    _layoutReschedulePending = false;
                                    try { LayoutGroupBoxes(UserSettingsClass.GroupColumns); } catch { }
                                });
                            }
                            catch { }
                        };
                    }
                    catch { }
                }

                double cellBaseWidth = available / cols;
                double boxWidth = cellBaseWidth - 4;
                double boxHeight = boxWidth * (95.0 / 105.0); // keep the 105x95 aspect ratio
                double fontScale = boxWidth / 105.0;
                // Standalone tiles match the GROUP card size (user request: the hover-halo
                // effect must be the SAME SIZE as the group cards for visual harmony): square
                // the ratio so the tile renders EXACTLY boxWidth x boxHeight. The final tile
                // size is derived AFTER the cell clamp and the icon-scale share below.
                double tileSize = boxWidth;

                // UNIFORM CELLS (session-proven fix): explicitly size the ItemsWrapGrid cells to
                // the computed box dimensions. Without this the wrap grid measures cards at their
                // desired size and wraps unpredictably ï¿½ e.g. setting 2 columns shows 1 (user's
                // "one less row/column than configured" bug after settings restore).
                if (layoutWrapGrid != null)
                {
                    // CRITICAL: cells must FIT ï¿½ cellW*cols must be <= the REAL viewport,
                    // otherwise the wrap grid silently drops a column (the exact
                    // "one less row than configured" bug reported by the user).
                    // EXACT FILL: the cells divide the real viewport evenly (cellW*cols <= viewport
                    // is guaranteed by construction; the old shrink loop stays as a float guard).
                    double cellW = Math.Floor(available / cols);
                    while (cols > 1 && cellW * cols > viewport)
                    {
                        cellW -= 1;
                    }
                    double cellH = boxHeight + 8;
                    layoutWrapGrid.ItemWidth = cellW;
                    layoutWrapGrid.ItemHeight = cellH;
                    layoutWrapGrid.MaximumRowsOrColumns = cols;
                    layoutWrapGrid.InvalidateMeasure();
                    // Recompute boxWidth to fit inside the cell with margin.
                    boxWidth = Math.Min(boxWidth, cellW - 8);
                    // (tile size is derived below once the icon-scale share is known)
                }

                // FOLDER CARDS + TILE HALOS FOLLOW THE ICON-SCALE SLIDER (user: changing
                // "Change icon scale" must resize the folder cards too, and the hover halo of a
                // standalone item must be the SAME size as a folder card). Both the folder card
                // and the standalone tile root are sized to layout box x IconScaleFactor()
                // (0.35 .. 1.0), keeping the 105:95 ratio; the icon inside a tile then fills that
                // already-scaled card (IconScaleAppliedToCard), so the slider is applied once.
                double cardScale = UserSettingsClass.IconScaleFactor();
                if (double.IsNaN(cardScale) || cardScale <= 0) cardScale = 1.0;
                cardScale = Math.Max(0.35, Math.Min(1.0, cardScale));
                double groupBoxW = Math.Max(56.0, boxWidth * cardScale);
                double groupBoxH = groupBoxW * (95.0 / 105.0);
                // NO 640 cap: the tile root must equal the folder card EXACTLY (a capped tile
                // beside a larger folder card broke the halo-size match at low column counts).
                tileSize = Math.Max(56.0, groupBoxW);

                try
                {
                    double th = tileSize * 95.0 / 105.0;
                    double tfont = Math.Max(10.0, Math.Min(th / 105.0 * 12.0 * UserSettingsClass.FontScaleMultiplier,
                        Math.Min(Math.Max(10.0, th * (2.0 / 7.0) * 0.375), tileSize * 0.24)));
                    Classes.DiagnosticsLog.Write(string.Format(
                        "layout cols={0} scale={1:0.00} viewport={2:0} cell={3:0} box={4:0}x{5:0} tile={6:0} labelFont={7:0.0} items={8}",
                        cols, iconScale, viewport, Math.Floor(available / cols), boxWidth, boxHeight, tileSize, tfont, ItemsGridView.Items.Count));
                    Classes.DiagnosticsLog.Write("layout folder card=" + (int)Math.Round(groupBoxW) + "x" + (int)Math.Round(groupBoxH) + " scaleFactor=" + cardScale.ToString("0.00"));
                }
                catch { }

                foreach (object item in ItemsGridView.Items)
                {
                    if (item is GridViewTileGroup group)
                    {
                        group.Size = Math.Pow(groupBoxW / 105.0, 2);
                        group.ApplyGroupBoxSize(groupBoxW, groupBoxH, fontScale * cardScale);
                        // TILES INSIDE GROUPS are NOT sized here: the folder dialog owns their
                        // geometry (GridViewTileGroup.ApplyDialogItemLayout) — card size from the
                        // dialog window's width, icon fills the free box, independent of the main
                        // grid's icon-scale slider.
                    }
                    else if (item is GridViewTile tile)
                    {
                        // Size is a scale factor applied as 105 x sqrt(Size); square it so the tile
                        // root (and therefore its hover halo) is EXACTLY the folder card size.
                        tile.IconScaleAppliedToCard = true;
                        tile.Size = Math.Pow(tileSize / 105.0, 2);
                        tile.RefreshIconScale();
                    }
                }

                // HOVER-HALO SIZE SYNC (user: standalone items' hover effect must equal the
                // group cards'): the halo geometry is recomputed on every pointer move, so
                // nothing else is needed here ï¿½ resizing the tile automatically resizes the
                // halo because both MainWindowHoverHalo_Update and the tile-level HoverHalo
                // stretch to the tile's ActualWidth/ActualHeight.

                // NOTE: deliberately NOT writing GroupColumns back to userSettings.json here.
                // This method runs on every load AND every window-resize tick; persisting from
                // here caused constant synchronous disk writes during resizes. The Settings
                // window persists the value when the user actually changes it.

                // MAXIMISE CONVERGENCE (user: sizes not divided correctly when maximised).
                // During a window resize the ItemsWrapGrid's ActualWidth is still the PRE-resize
                // value when SizeChanged handlers run (the XAML layout pass hasn't re-measured
                // the panel yet), so the cells get computed for the old width and stay wrong ï¿½
                // e.g. 265px cells on a 1876px maximised grid.
                //
                // Authoritative fix: hook the panel's OWN SizeChanged ï¿½ it fires AFTER the panel
                // has been re-arranged with its fresh width, so the re-run reads the real value.
                if (layoutWrapGrid != null && !_panelSizeHooked)
                {
                    _panelSizeHooked = true;
                    layoutWrapGrid.SizeChanged += (s, e) =>
                    {
                        try { LayoutGroupBoxes(UserSettingsClass.GroupColumns); } catch { }
                    };
                }

                // Secondary safety net: if the panel width moved on from the viewport we just
                // used, schedule ONE deferred re-run (executes after the layout pass settles).
                if (layoutWrapGrid != null && !_layoutReschedulePending)
                {
                    double freshViewport = 0;
                    try { freshViewport = layoutWrapGrid.ActualWidth; } catch { }
                    if (freshViewport > 10 && Math.Abs(freshViewport - viewport) > 1)
                    {
                        _layoutReschedulePending = true;
                        int columnsForRerun = columns;
                        this.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                        {
                            _layoutReschedulePending = false;
                            try { LayoutGroupBoxes(columnsForRerun); } catch { }
                        });
                    }
                }

                // SCROLL POSITION PRESERVATION (continued): after the cells changed and the
                // wrap grid re-measures, the ScrollViewer resets its offset to 0. Restore the
                // captured offset once the layout pass has settled (two ticks: the first tick
                // runs the re-measure, the second one is safely after it).
                if (savedVerticalOffset >= 0)
                {
                    double offsetToRestore = savedVerticalOffset;
                    this.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                    {
                        try
                        {
                            ScrollViewer sv = FindScrollViewer(ItemsGridView);
                            if (sv != null && sv.ScrollableHeight > 0)
                            {
                                double clamped = Math.Min(offsetToRestore, sv.ScrollableHeight);
                                if (Math.Abs(sv.VerticalOffset - clamped) > 0.5)
                                {
                                    sv.ChangeView(null, clamped, null, disableAnimation: true);
                                }
                            }
                        }
                        catch { }
                    });
                }
            }
            catch { }
            finally
            {
                _layoutRunning = false;
            }
        }
    }
}
