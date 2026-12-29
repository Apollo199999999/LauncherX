using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using LauncherXWinUI.Classes;
using LauncherXWinUI.Controls.Dialogs;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Security.Cryptography.Certificates;
using Windows.UI;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace LauncherXWinUI.Controls.GridViewItems
{
    public sealed partial class GridViewTileGroup : UserControl
    {
        public GridViewTileGroup()
        {
            this.InitializeComponent();

            // Set the unique id to some guid
            this.UniqueId = System.Guid.NewGuid().ToString();

            // For some reason, StackPanel needs a background for events to work properly
            GroupPanel.Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));

            // SUBTLE CARD BACKGROUND (user feedback on fully-transparent: cards looked broken
            // / naked). BEAUTIFICATION PASS: the fill is now THEME-AWARE â€” soft dark glass in
            // dark mode, soft white glass in light mode â€” and the card carries a soft
            // elevation shadow so it visibly floats above the grid background.
            try
            {
                ApplyThemeAwareGlass();
                ApplyCardShadow();
                // Re-apply when the app theme changes (Settings can't change theme at runtime,
                // but the system theme can â€” belt and braces).
                this.ActualThemeChanged += (s, e) => { ApplyThemeAwareGlass(); };
            }
            catch { }

            // BEAUTIFICATION: the dialog's dim scrim gets a subtle transparency tweak â€” full
            // acrylic SystemBackdrop is not available on ContentDialog in this WASDK version,
            // so we soften the scrim instead (the dialog card keeps its theme acrylic look).
            try
            {
                GroupDialog.Resources["ContentDialogSmokeLightBackdrop"] =
                    new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0x66, 0x00, 0x00, 0x00));
                GroupDialog.Resources["ContentDialogSmokeDarkBackdrop"] =
                    new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0x66, 0x00, 0x00, 0x00));
            }
            catch { }

            // Subscribe to the event to notify us when new items are added/removed to the GridViewTileGroup
            Items.CollectionChanged += Items_CollectionChanged;

            // LIFECYCLE: subscribe ONCE here. UpdatePreview used to append a fresh
            // `Unloaded +=` lambda on every rebuild, so a group that was edited N times carried
            // N handlers forever (and every one of them ran on unload).
            this.Unloaded += (s, e) =>
            {
                try { StopPreviewRotation(); } catch { }
                try { StopChromeWatchdog(); } catch { }
                try { StopGroupHaloKeeper(); } catch { }
            };
            // Rotation used to be restarted only from UpdatePreview, so a group scrolled out of
            // the viewport (Unloaded) and back in came back with a frozen preview.
            this.Loaded += (s, e) =>
            {
                try { StartPreviewRotation(); } catch { }
            };

            // The rest stroke colour is the value declared in XAML; capture it once so
            // UnhighlightControl can restore the real hairline instead of a hardcoded alpha.
            try { _restStrokeColor = ControlStroke.Color; } catch { }

            // Allow the group dialog to be dismissed by clicking outside it (Issue #33 feature 8)
            HookGroupDialogLightDismiss();

            // CENTERING (user request: items inside a group must be centered): the dialog's
            // GridView uses the default full-width ItemsWrapGrid, which packs tiles against the
            // LEFT edge. Recompute the wrap panel's content width every time the grid's size or
            // item count changes (see CenterDialogItems) so the tile block sits centred.
            ItemsGridView.SizeChanged += (s, e) => CenterDialogItems();
            // Also kill chrome whenever a new container is realised (selection change does
            // not fire on every click in single-selection mode with IsItemClickEnabled=True,
            // so the theme brush border otherwise re-asserts itself a few hundred ms later).
            ItemsGridView.ContainerContentChanging += (s, e) =>
            {
                if (e.InRecycleQueue) return;
                DispatcherQueue?.TryEnqueue(DispatcherQueuePriority.Low, () =>
                {
                    if (e.ItemContainer is GridViewItem gvi) KillChromeRecursive(gvi);
                });
            };
            // Plus a one-shot pass on Loaded to cover the initial containers.
            this.Loaded += (s, e) =>
            {
                DispatcherQueue?.TryEnqueue(DispatcherQueuePriority.Low, () =>
                {
                    if (ItemsGridView == null) return;
                    for (int i = 0; i < ItemsGridView.Items.Count; i++)
                    {
                        if (ItemsGridView.ContainerFromIndex(i) is GridViewItem gvi)
                            KillChromeRecursive(gvi);
                    }
                    StartChromeWatchdog();
                });
            };
        }

        private DispatcherTimer _chromeWatchdog;

        /// <summary>
        /// The card's resting hairline colour, captured from XAML at construction. Restoring a
        /// hardcoded <c>0x24</c> alpha (as the old code did) made the outline permanently
        /// fainter after the first hover or drag, because the XAML declares <c>#6E808080</c>.
        /// </summary>
        private Windows.UI.Color _restStrokeColor = Windows.UI.Color.FromArgb(0x6E, 0x80, 0x80, 0x80);

        /// <summary>
        /// Continuous chrome-killer: WinUI 3 keeps re-applying its theme brushes (selection
        /// ring, focus rectangle, hover border) a few hundred ms after our last sweep. The
        /// only guaranteed cure is to re-strip the brushes faster than the framework can
        /// paint them. 500ms is a good cadence: cheap (one pass per beat) and tight enough
        /// to win every race against the theme brush re-assertion.
        /// </summary>
        private void StartChromeWatchdog()
        {
            try
            {
                if (_chromeWatchdog != null) return;
                _chromeWatchdog = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                _chromeWatchdog.Tick += (s, e) =>
                {
                    try
                    {
                        if (ItemsGridView == null) return;

                        // COST GATE: a collapsed/offscreen/unloaded card must not sweep its
                        // visual tree twice a second. (The card stays in the visual tree while
                        // the grid scrolls it out, so the timer used to run forever.)
                        if (!this.IsLoaded || this.Visibility != Visibility.Visible || this.ActualWidth <= 0) return;
                        if (App.MainWindow != null)
                        {
                            try
                            {
                                if (App.MainWindow.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter p
                                    && p.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
                                {
                                    return;
                                }
                            }
                            catch { }
                        }

                        for (int i = 0; i < ItemsGridView.Items.Count; i++)
                        {
                            if (ItemsGridView.ContainerFromIndex(i) is GridViewItem gvi)
                                KillChromeRecursive(gvi);
                        }
                        // Re-apply the hover halo to whichever tile currently owns the
                        // pointer. WinUI 3 keeps stealing pointer capture / dimming the
                        // halo even when the pointer is parked, so we MUST re-light it
                        // from the chrome watchdog (the only event source that fires on
                        // a stationary cursor). The user wants the glass overlay to stay
                        // lit as long as the mouse is on an item, not just while moving.
                        RefreshCurrentHoveredHalo();
                    }
                    catch { }
                };
                _chromeWatchdog.Start();
            }
            catch { }
        }

        /// <summary>Stops the chrome sweep (on unload / removal from the grid).</summary>
        private void StopChromeWatchdog()
        {
            try
            {
                if (_chromeWatchdog == null) return;
                _chromeWatchdog.Stop();
                _chromeWatchdog = null;
            }
            catch { }
        }

        /// <summary>
        /// Re-apply the hover halo to whichever tile currently owns the pointer. The
        /// chrome sweep in StartChromeWatchdog can collapse pointer capture or reset
        /// visual state on a tile, which dims the halo even when the pointer is still
        /// over it. Refreshing it here keeps the glass overlay lit whenever the pointer
        /// is parked over a tile (user request: "hover should stay on while the mouse is
        /// on the item, not only while it is moving").
        /// </summary>
        private void RefreshCurrentHoveredHalo()
        {
            try
            {
                if (ItemsGridView == null) return;
                // Find the GridViewItem container under the current pointer.
                Windows.Foundation.Point pt;
                try
                {
                    var coreWin = Windows.UI.Core.CoreWindow.GetForCurrentThread();
                    if (coreWin == null) return;
                    pt = new Windows.Foundation.Point(coreWin.PointerPosition.X, coreWin.PointerPosition.Y);
                }
                catch { return; }
                if (double.IsNaN(pt.X) || double.IsNaN(pt.Y)) return;
                var hits = Microsoft.UI.Xaml.Media.VisualTreeHelper.FindElementsInHostCoordinates(pt, ItemsGridView);
                GridViewTile hovered = null;
                foreach (var h in hits)
                {
                    if (h is GridViewTile t) { hovered = t; break; }
                }
                if (hovered != null)
                {
                    if (hovered.FindName("HoverHalo") is Microsoft.UI.Xaml.Controls.Border halo)
                    {
                        if (halo.Opacity < 1) halo.Opacity = 1;
                    }
                }
            }
            catch { }
        }

        // Declare properties that this control will have

        /// <summary>
        /// A unique GUID to identify each item in the ItemsGridView
        /// </summary>
        public string UniqueId
        {
            get => (string)GetValue(UniqueIdProperty);
            set => SetValue(UniqueIdProperty, value);
        }

        DependencyProperty UniqueIdProperty = DependencyProperty.Register(
            nameof(UniqueId),
            typeof(string),
            typeof(GridViewTileGroup),
            new PropertyMetadata(default(string)));

        /// <summary>
        /// Whether this group is selected in multi-select mode (user request #6). Two-way bound to
        /// the visible SelectionCheckBox.
        /// </summary>
        public bool IsSelected
        {
            get => (bool)GetValue(IsSelectedProperty);
            set => SetValue(IsSelectedProperty, value);
        }

        DependencyProperty IsSelectedProperty = DependencyProperty.Register(
            nameof(IsSelected),
            typeof(bool),
            typeof(GridViewTileGroup),
            new PropertyMetadata(false, OnIsSelectedChanged));

        private static void OnIsSelectedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            // CUSTOM SELECTION VISUAL (user: square checkbox inside the card): in multiselect
            // mode the checkbox is ALWAYS visible (empty square = unselected, filled with
            // check glyph = selected). Outside multiselect it hides completely.
            if (d is GridViewTileGroup group && group.CheckMarkBorder != null)
            {
                // Feature 6: keep the checkbox's top-right corner in sync with the card radius.
                group.ApplyCheckMarkCornerRadius();
                bool multi = App.MainWindow != null &&
                    App.MainWindow.ItemsGridView.SelectionMode == ListViewSelectionMode.Multiple;
                if (!multi)
                {
                    group.CheckMarkBorder.Visibility = Visibility.Collapsed;
                    return;
                }
                bool selected = (bool)e.NewValue;
                // SELECTED COLOR = ORANGE (user request) with a bolder tick.
                group.CheckMarkBorder.Background = selected
                    ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE8, 0x7A, 0x1E))
                    : new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xB3, 0x1C, 0x1C, 0x20));
                group.CheckMarkBorder.BorderBrush = selected
                    ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE8, 0x7A, 0x1E))
                    : new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0x9E, 0x8A, 0x8A, 0x8A));
                group.CheckMarkBorder.Visibility = Visibility.Visible;
                var selIcon = group.CheckMarkBorder.Child as FontIcon;
                if (selIcon != null)
                {
                    selIcon.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
                }

                // SELECTION POP (user request #7: group cards get the SAME spring-pop animation
                // the tiles have when selected).
                group.AnimateCheckMarkPop(selected);
            }
        }

        /// <summary>
        /// BEAUTIFICATION: spring-pop on the group card's checkbox when it fills with the
        /// orange tick (mirrors GridViewTile.ApplySelectionVisual's pop).
        /// </summary>
        private void AnimateCheckMarkPop(bool selected)
        {
            try
            {
                if (!selected || CheckMarkBorder == null) return;
                if (CheckMarkBorder.RenderTransform is not ScaleTransform)
                {
                    CheckMarkBorder.RenderTransform = new ScaleTransform
                    {
                        CenterX = 13,
                        CenterY = 13
                    };
                }
                Microsoft.UI.Xaml.Media.Animation.Storyboard sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
                for (int i = 0; i < 2; i++)
                {
                    Microsoft.UI.Xaml.Media.Animation.DoubleAnimation pop =
                        new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
                        {
                            From = 0.7,
                            To = 1.0,
                            Duration = new Duration(System.TimeSpan.FromMilliseconds(240)),
                            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.BackEase
                            {
                                Amplitude = 0.9,
                                EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut
                            }
                        };
                    Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(pop, CheckMarkBorder);
                    Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(
                        pop, "(UIElement.RenderTransform).(ScaleTransform." + (i == 0 ? "ScaleX" : "ScaleY") + ")");
                    sb.Children.Add(pop);
                }
                sb.Begin();
            }
            catch { }
        }

        /// <summary>
        /// Shows or hides the multi-select checkbox (user request #6). We rely on the GridView's own
        /// selection checkboxes (top-right of each item) rather than a custom one, so there is only
        /// ever a single checkbox per group. Toggling here just flips the item's selected state.
        /// </summary>
        /// <summary>The border that paints the folder card in the grid (the visible card).</summary>
        public FrameworkElement CardElement => ControlBorder;

        /// <summary>
        /// The folder CARD's visible rectangle in window-content coordinates. Drop feedback must
        /// trace THIS: the ListView item is taller than the card it paints, so a ring or deck
        /// sized from the item hangs below the folder and reads as a stray guide line.
        /// </summary>
        public Windows.Foundation.Rect CardRectInWindow()
        {
            try
            {
                FrameworkElement card = ControlBorder;
                if (card != null && card.ActualWidth > 1 && card.ActualHeight > 1)
                {
                    return card.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(
                        0, 0, card.ActualWidth, card.ActualHeight));
                }
                if (ActualWidth > 1)
                {
                    return TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, ActualWidth, ActualHeight));
                }
            }
            catch { }
            return new Windows.Foundation.Rect(0, 0, 0, 0);
        }

        public void SetMultiSelectMode(bool enabled)
        {
            try
            {
                if (!enabled)
                {
                    IsSelected = false;
                    if (CheckMarkBorder != null)
                    {
                        CheckMarkBorder.Visibility = Visibility.Collapsed;
                    }
                }
                else
                {
                // Feature 6: checkbox top-right corner matches the card radius on entry.
                ApplyCheckMarkCornerRadius();
                // In multiselect mode show the EMPTY checkbox square on every card;
                // OnIsSelectedChanged fills it when the card gets selected.
                if (CheckMarkBorder != null)
                {
                    CheckMarkBorder.Background = IsSelected
                        ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE8, 0x7A, 0x1E))
                        : new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xB3, 0x1C, 0x1C, 0x20));
                    CheckMarkBorder.BorderBrush = IsSelected
                        ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE8, 0x7A, 0x1E))
                        : new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0x9E, 0x8A, 0x8A, 0x8A));
                    CheckMarkBorder.Visibility = Visibility.Visible;
                    // HALO FIX: hide the check glyph on unselected boxes â€” only selected cards
                    // show the tick.
                    var icon = CheckMarkBorder.Child as FontIcon;
                    if (icon != null)
                    {
                        icon.Visibility = IsSelected ? Visibility.Visible : Visibility.Collapsed;
                    }
                }
            }
            }
            catch { }
        }

        // ================= ITEM CENTERING INSIDE THE GROUP DIALOG (user request: the items
        // inside a group must be centred) =================

        /// <summary>
        /// CENTRING: the dialog's ItemsWrapGrid is full-width by default, so its rows pack
        /// against the LEFT edge. Shrink the wrap panel to exactly the content size and centre
        /// it inside the scroll host, so the tile block sits in the middle of the dialog.
        /// Runs when the grid resizes AND after every populate/add/remove (see call sites).
        /// </summary>
        /// <summary>
        /// FOLDER-DIALOG ITEM SIZE (user: "icons and names inside folders must follow the
        /// folder window size and be independent of the icon-scale setting"): the tiles shown
        /// inside the dialog get their card size from the DIALOG's own width (~170 px per
        /// column, exact fill) and their icon fills the free box (UseDialogSizing ignores the
        /// "Change icon scale" slider). Recomputed whenever the dialog grid resizes so the
        /// folder scales with its window.
        /// </summary>
        private double _dialogCellPx;

        private void ApplyDialogItemLayout()
        {
            try
            {
                if (Items == null || Items.Count == 0) return;
                double gridW = ItemsGridView.ActualWidth;
                if (gridW < 80) return;
                const double unit = 200.0;
                int cols = Math.Max(1, (int)Math.Floor(gridW / unit));
                double pitch = gridW / cols;
                double cell = Math.Max(96.0, Math.Min(280.0, Math.Floor(pitch - 6.0)));
                double size = Math.Pow(cell / 105.0, 2);
                bool cellChanged = Math.Abs(cell - _dialogCellPx) >= 0.5;
                if (!cellChanged)
                {
                    // Same cell pitch: a full pass is only needed if some tile was added while
                    // the dialog was open (or between opens) and never got the dialog sizing.
                    // The old unconditional return here left such tiles at icon-scale size.
                    bool allApplied = true;
                    foreach (GridViewTile t in Items)
                    {
                        if (t == null) continue;
                        if (!t.UseDialogSizing || Math.Abs(t.Size - size) > 1e-6) { allApplied = false; break; }
                    }
                    if (allApplied) return;
                }
                _dialogCellPx = cell;
                if (cellChanged)
                {
                    LauncherXWinUI.Classes.DiagnosticsLog.Write("folder dialog: gridW=" + (int)gridW + " cols=" + cols + " cell=" + (int)cell + " items=" + Items.Count);
                }
                foreach (GridViewTile tile in Items)
                {
                    if (tile == null) continue;
                    tile.UseDialogSizing = true;
                    tile.Size = size;
                    tile.RefreshIconScale();
                }
            }
            catch { }
        }

        private void CenterDialogItems()
        {
            try
            {
                ApplyDialogItemLayout();
                ItemsWrapGrid panel = ItemsGridView.ItemsPanelRoot as ItemsWrapGrid;
                if (panel == null || ItemsGridView.ActualWidth <= 0)
                {
                    return;
                }

                // One wrap cell = the FIRST REALISED container's size + its margin (the true
                // cell pitch); fall back to the panel's own metrics / a sane default before
                // first measure.
                double cellW = 0;
                double cellH = 0;
                if (ItemsGridView.Items.Count > 0 &&
                    ItemsGridView.ContainerFromIndex(0) is GridViewItem firstContainer &&
                    firstContainer.ActualWidth > 0 && firstContainer.ActualHeight > 0)
                {
                    Thickness m = firstContainer.Margin;
                    cellW = firstContainer.ActualWidth + Math.Max(0, m.Left + m.Right);
                    cellH = firstContainer.ActualHeight + Math.Max(0, m.Top + m.Bottom);
                }
                if (cellW <= 0 && Items.Count > 0 && Items[0].ActualWidth > 0 && Items[0].ActualHeight > 0)
                {
                    cellW = Items[0].ActualWidth + 4;
                    cellH = Items[0].ActualHeight + 4;
                }
                if (cellW <= 0)
                {
                    cellW = panel.ItemWidth > 0 ? panel.ItemWidth : 120;
                }
                if (cellH <= 0)
                {
                    cellH = panel.ItemHeight > 0 ? panel.ItemHeight : 110;
                }

                int count = Math.Max(1, ItemsGridView.Items.Count);
                double gridW = ItemsGridView.ActualWidth;
                int cols = Math.Max(1, Math.Min(count, (int)Math.Floor((gridW + 4) / cellW)));
                int rows = (int)Math.Ceiling(count / (double)cols);

                panel.Width = Math.Min(gridW, cols * cellW);
                panel.Height = rows * cellH;
                panel.HorizontalAlignment = HorizontalAlignment.Center;
                panel.VerticalAlignment = VerticalAlignment.Center;
            }
            catch { }
        }

        /// <summary>
        /// Recomputes the centred wrap panel after the dialog's layout has settled (deferred to
        /// Low priority so tile measurement has completed).
        /// </summary>
        private void CenterDialogItemsDeferred()
        {
            try
            {
                this.DispatcherQueue.TryEnqueue(
                    Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                    {
                        ApplyDialogItemLayout();
                        CenterDialogItems();
                    });
            }
            catch
            {
                CenterDialogItems();
            }
        }


        /// <summary>
        /// Size of the control
        /// </summary>
        public double Size
        {
            get => (double)GetValue(SizeProperty);
            set => SetValue(SizeProperty, value);
        }

        DependencyProperty SizeProperty = DependencyProperty.Register(
            nameof(Size),
            typeof(double),
            typeof(GridViewTileGroup),
            new PropertyMetadata(default(double), new PropertyChangedCallback(OnSizeChanged)));

        private static void OnSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            GridViewTileGroup gridViewTileGroup = d as GridViewTileGroup;
            double? newScale = e.NewValue as double?;
            if (newScale != null)
            {
                // ICON SCALE INDEPENDENCE (user: changing "Change icon scale" must NOT resize the
                // item previews inside the group card). The preview icons are sized exclusively
                // from the CARD GEOMETRY (ApplyGroupBoxSize â†’ UpdatePreview), so this handler no
                // longer touches them at all. The card size itself is driven by the "Group boxes
                // per row" setting (LayoutGroupBoxes), not by the icon scale.
            }
        }

        /// <summary>
        /// ONE LABEL RULE FOR TILES AND FOLDERS (user: the font sizes were not proportionate).
        /// Desired size is 12px per 105px of card height times the user's font ratio, but it is
        /// capped so TWO lines always fit inside the label row (2/7 of the card): a 1.33 line
        /// height times two lines = 2.66 * font <= 2/7 * cardHeight, so font <= 0.107 * cardHeight.
        /// Tiles and folder cards call this with the same card height, so an N-pixel tile and an
        /// N-pixel folder now carry exactly the same label size at every icon scale.
        /// </summary>
        private static double LabelFont(double cardHeight, double cardWidth, double ratio)
        {
            double wanted = (cardHeight > 10 ? cardHeight : 105) / 105.0 * 12.0 * ratio;
            double rowH = cardHeight > 10 ? cardHeight * (2.0 / 7.0) : 30.0;
            double fit = Math.Max(10.0, rowH * 0.375);
            double cap = cardWidth > 10 ? cardWidth * 0.24 : fit;
            return Math.Max(10.0, Math.Min(wanted, Math.Min(fit, cap)));
        }

        public void ApplyGroupBoxSize(double width, double height, double fontScale)
        {
            try
            {
                ControlBorder.Width = width;
                ControlBorder.Height = height;
                // CONTENT-FIT FIX (user: bottom icon row and label clipped inside cards):
                // the preview images had EXPLICIT Width/Height from an earlier pass. When the
                // card shrinks, the 2x2 grid's desired height (2Ã—cell + margins) exceeds the
                // preview row (5/7 of card) and overflows over the label â€” looking "cut off".
                // Derive the cell budget from THIS card's real geometry so content always fits:
                // preview row = height * 5/7; each of its 2 rows gets (rowH - margins) / 2.
                _previewCellBudget = Math.Max(28, Math.Min(width * 0.34, (height * 5.0 / 7.0 - 12) / 2.0));
                // Also constrain the control (GridViewItem) itself so the wrap grid allocates the
                // correct number of columns. Without this the GridViewItem can stretch wider than
                // the box, pushing everything into a single column. (User: first launch shows 1 column.)
                this.Width = width;
                this.Height = height;
                // Font scales with the card, multiplied by the user's font-size ratio
                // (Settings â†’ Font size ratio; 1.0 = automatic).
                // FONT PROPORTIONALITY (user: font sizes were not proportionate): the folder label
                // now uses the very same 12/105-of-card-width rule as the standalone tiles, so a
                // 190px tile and a 190px folder carry the same label size at any icon scale. The
                // upper clamp keeps an extreme "font size ratio" from spilling out of the card.
                TileText.FontSize = LabelFont(height, width, UserSettingsClass.FontScaleMultiplier); // fontScale kept for the preview/text-scale maths above

                // PREVIEW RESCALE (user: single-column cards grew but the icon previews stayed
                // at their small load-time size). The preview is built ONCE during item load,
                // before the card has real dimensions, so its icons keep the tiny fallback cell.
                // Re-run it whenever the applied size actually changes the preview cell â€” the
                // delta guard keeps resize storms from rebuilding every card on every tick.
                double newCell = ComputePreviewCell();
                if (Math.Abs(newCell - _lastPreviewCell) > 0.5)
                {
                    UpdatePreview();
                }
            }
            catch { }
        }

        /// <summary>
        /// Re-applies the label font from the CURRENT card width and font-size ratio â€” used when
        /// only the ratio changes (the card geometry is untouched, so ApplyGroupBoxSize's size
        /// delta guards would skip the update).
        /// </summary>
        public void RefreshFont()
        {
            try
            {
                double fontScale = ControlBorder.Width > 10 ? ControlBorder.Width / 105.0 : Math.Sqrt(Size);
                TileText.FontSize = LabelFont(ControlBorder.Height > 10 ? ControlBorder.Height : ControlBorder.Width * 95.0 / 105.0, ControlBorder.Width, UserSettingsClass.FontScaleMultiplier);
            }
            catch { }
        }

        // Cell size the preview icons were last built with (-1 = never built from real dims).
        private double _lastPreviewCell = -1;

        /// <summary>
        /// Computes the per-icon cell size for the 2x2 preview from the card's current geometry
        /// (shared by UpdatePreview and ApplyGroupBoxSize so both agree on the value).
        /// MAX-SIZE (user request): the icons use the LARGEST cell that still fits the preview
        /// area completely â€” independent of the icon-scale setting (fixed margin instead).
        /// </summary>
        private double ComputePreviewCell()
        {
            const double iconMargin = 4; // fixed â€” previews must not follow the icon-scale setting
            double previewRowH = ControlBorder.Height > 10 ? ControlBorder.Height * 5.0 / 7.0 : _previewCellBudget * 2;
            // Width: 2 columns Ã— (cell + 2Ã—margin) must fit the card width (92% for breathing room).
            double widthBound = (ControlBorder.Width > 10 ? ControlBorder.Width * 0.92 : _previewCellBudget * 2) / 2.0 - iconMargin * 2;
            // Height: 2 rows Ã— (cell + 2Ã—margin) + top margin must fit the preview row.
            double heightBound = (previewRowH - 12) / 2.0 - iconMargin * 2;
            // FOLDER PREVIEWS stay MAX-SIZE (user: "the icon preview inside folders is
            // small"): the 2x2 preview keeps the largest cell that fits, independent of the
            // "Change icon scale" slider — that slider drives standalone tiles and the tiles
            // shown INSIDE the folder dialog, not this thumbnail.
            return Math.Max(24, Math.Min(widthBound, heightBound));
        }

        // Latest per-card preview icon budget â€” used by UpdatePreview instead of the stale
        // ControlBorder-dims heuristic.
        private double _previewCellBudget = 48;

        /// <summary>
        /// Text that is displayed below the ItemsPreviewGridView
        /// </summary>
        public string DisplayText
        {
            get => (string)GetValue(DisplayTextProperty);
            set => SetValue(DisplayTextProperty, value);
        }

        DependencyProperty DisplayTextProperty = DependencyProperty.Register(
            nameof(DisplayText),
            typeof(string),
            typeof(GridViewTileGroup),
            new PropertyMetadata(default(string), new PropertyChangedCallback(OnDisplayTextChanged)));

        private static void OnDisplayTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            GridViewTileGroup gridViewTileGroup = d as GridViewTileGroup;
            string newDisplayText = e.NewValue as string;

            if (newDisplayText != null)
            {
                // Update textblock
                gridViewTileGroup.TileText.Text = newDisplayText;

                // TOOLTIP REMOVED (user request): no more hover tooltip showing the name â€”
                // item details live in the right-click "About" entry instead.

                // CLICK-TO-EDIT: keep the dialog header's display text in sync with the name.
                try { gridViewTileGroup.GroupDialogNameDisplay.Text = newDisplayText; } catch { }
            }
        }

        /// <summary>
        /// List of GridViewTile objects in this GridViewTileGroup 
        /// </summary>
        /// Name the property "Items" for parity with GridView.Items and ListView.Items
        public ObservableCollection<GridViewTile> Items
        {
            get
            {
                ObservableCollection<GridViewTile> items = (ObservableCollection<GridViewTile>)GetValue(ItemsProperty);
                if (items == null)
                {
                    // Per-instance collection. The DP default used to be a single shared
                    // ObservableCollection object, so every group without an explicit set shared
                    // ONE list: adding a tile to any group added it to every group, and every
                    // group's CollectionChanged handler fired for everyone else's edits.
                    items = new ObservableCollection<GridViewTile>();
                    SetValue(ItemsProperty, items);
                }
                return items;
            }
            set => SetValue(ItemsProperty, value);
        }

        DependencyProperty ItemsProperty = DependencyProperty.Register(
            nameof(Items),
            typeof(ObservableCollection<GridViewTile>),
            typeof(GridViewTileGroup),
            new PropertyMetadata(null));

        private void Items_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            UpdatePreview();
        }

        /// <summary>
        /// Effective cell budget for one preview icon. Prefers ControlBorder's real size; falls
        /// back to this control's ActualWidth (known after arrange) so late preview rebuilds
        /// (async item adds) still get capped even if ApplyGroupBoxSize hasn't run again.
        /// Returns 0 when nothing is measured yet (first build during deserialisation).
        /// </summary>
        private double PreviewCellBudget()
        {
            double bw = ControlBorder.Width;
            double bh = ControlBorder.Height;
            if (bw > 10 && bh > 10 && !double.IsNaN(bw) && !double.IsNaN(bh))
            {
                return Math.Min(bw * 0.34, bh * 0.30);
            }
            double aw = this.ActualWidth;
            double ah = this.ActualHeight;
            if (aw > 10 && ah > 10 && !double.IsNaN(aw) && !double.IsNaN(ah))
            {
                return Math.Min(aw * 0.34, ah * 0.30);
            }
            return 0;
        }

        // Methods

        /// <summary>
        /// Updates the preview of items shown in the GridViewTileGroup
        /// </summary>
        public void UpdatePreview()
        {
            ItemsPreviewGrid.Children.Clear();

            // PREVIEW OVERFLOW FIX (user: icons inside group cards clip past the card's right
            // edge). The preview images are JUMBO shell icons (up to 256px natural size). With
            // only Stretch=Uniform they drove the grid's desired size far beyond the card and
            // got clipped. Constrain every image to a fixed cell budget derived from the card.
            // GUARD: ControlBorder.Width is 0/NaN until ApplyGroupBoxSize runs â€” setting MaxWidth
            // to a non-positive value throws ArgumentException (crash.log: set_MaxWidth) and
            // kills the whole item load (which also broke backup import). PreviewCellBudget()
            // falls back to ActualWidth so late rebuilds still get capped; 0 = skip capping.
            // FIXED MARGIN (user: previews must not follow the icon-scale setting) â€” the cell
            // size itself comes from ComputePreviewCell (card-geometry driven, maximised).
            double iconMargin = 4;

            // CONTENT-FIT v2 (user: preview icons cut top/bottom): the 2x2 grid's total desired
            // height = 2*(cell + 2*iconMargin) + grid top-margin. It must fit inside the
            // preview row (card height * 5/7). Derive the cell from that constraint directly:
            double cell = ComputePreviewCell();
            _lastPreviewCell = cell;
            bool cap = true;

            for (int i = 0; i < Items.Count; i++)
            {
                if (i >= 4)
                {
                    break;
                }

                Image image = new Image();
                image.Source = Items[i].ImageSource;
                image.Margin = new Thickness(iconMargin);
                image.Stretch = Stretch.Uniform;
                // Hard cap: set EXPLICIT Width/Height (not just Max*) so a jumbo bitmap can never
                // push the cell â€” and give the grid a fixed size so it truly centers.
                if (cap)
                {
                    image.Width = cell;
                    image.Height = cell;
                }
                image.HorizontalAlignment = HorizontalAlignment.Center;
                image.VerticalAlignment = VerticalAlignment.Center;
                image.SetValue(Grid.RowProperty, Math.Floor((double)i / 2));
                image.SetValue(Grid.ColumnProperty, i % 2);
                ItemsPreviewGrid.Children.Add(image);
            }

            if (cap)
            {
                // Fixed-size preview grid, centered in the card. With star rows/cols and explicit
                // image sizes this guarantees symmetric layout inside any card width.
                ItemsPreviewGrid.HorizontalAlignment = HorizontalAlignment.Center;
                ItemsPreviewGrid.VerticalAlignment = VerticalAlignment.Center;
            }

            // ROTATING PREVIEW (beautification): groups with MORE than 4 items slowly rotate
            // the 2x2 window through the group's items every ~4s with a soft crossfade â€”
            // hints that the group holds more than meets the eye. Only when the card is
            // visible (not while the dialog is open) and only for populated groups.
            StartPreviewRotation();
        }

        /// <summary>
        /// Starts or stops the 2x2 preview rotation for populated groups (>4 items).
        /// </summary>
        private Microsoft.UI.Dispatching.DispatcherQueueTimer _previewRotationTimer;
        private int _previewRotationOffset;
        private bool _previewRotationFading;

        private void StartPreviewRotation()
        {
            try
            {
                StopPreviewRotation();
                _previewRotationFading = false;
                if (Items.Count <= 4)
                {
                    return; // everything already visible â€” nothing to rotate
                }

                _previewRotationOffset = 0;
                _previewRotationTimer = DispatcherQueue.CreateTimer();
                _previewRotationTimer.Interval = System.TimeSpan.FromMilliseconds(4000);
                _previewRotationTimer.IsRepeating = true;
                _previewRotationTimer.Tick += async (s, e) =>
                {
                    try
                    {
                        // Pause while the dialog is open (the full list is visible there).
                        if (_dialogActuallyOpen || Items.Count <= 4 || ItemsPreviewGrid == null) return;

                        // VISIBILITY GATE: an off-screen / unloaded / minimised card must not
                        // rebuild four Images and run two storyboards every 4 s.
                        if (!this.IsLoaded || this.Visibility != Visibility.Visible || this.ActualWidth <= 0) return;
                        if (App.MainWindow != null)
                        {
                            try
                            {
                                if (App.MainWindow.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter p
                                    && p.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
                                {
                                    return;
                                }
                            }
                            catch { }
                        }

                        if (!_previewRotationFading)
                        {
                            // Fade the preview out (150ms), swap to the next 2x2 window, fade in.
                            _previewRotationFading = true;
                            Microsoft.UI.Xaml.Media.Animation.Storyboard fadeOut =
                                new Microsoft.UI.Xaml.Media.Animation.Storyboard();
                            Microsoft.UI.Xaml.Media.Animation.DoubleAnimation anim =
                                new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
                                {
                                    To = 0.0,
                                    Duration = new Duration(System.TimeSpan.FromMilliseconds(150))
                                };
                            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(anim, ItemsPreviewGrid);
                            Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(anim, "Opacity");
                            fadeOut.Children.Add(anim);
                            fadeOut.Completed += (s2, e2) =>
                            {
                                try
                                {
                                    _previewRotationOffset = (_previewRotationOffset + 4) % Items.Count;
                                    RebuildPreviewWindow();

                                    Microsoft.UI.Xaml.Media.Animation.Storyboard fadeIn =
                                        new Microsoft.UI.Xaml.Media.Animation.Storyboard();
                                    Microsoft.UI.Xaml.Media.Animation.DoubleAnimation animIn =
                                        new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
                                        {
                                            To = 1.0,
                                            Duration = new Duration(System.TimeSpan.FromMilliseconds(220))
                                        };
                                    Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animIn, ItemsPreviewGrid);
                                    Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animIn, "Opacity");
                                    fadeIn.Children.Add(animIn);
                                    fadeIn.Completed += (s3, e3) => _previewRotationFading = false;
                                    fadeIn.Begin();
                                }
                                catch { _previewRotationFading = false; }
                            };
                            fadeOut.Begin();
                        }
                    }
                    catch { }
                };
                _previewRotationTimer.Start();
            }
            catch { }
        }

        private void StopPreviewRotation()
        {
            try
            {
                _previewRotationTimer?.Stop();
                _previewRotationTimer = null;
            }
            catch { }
        }

        /// <summary>
        /// Renders the 2x2 preview window starting at _previewRotationOffset (the rotation
        /// variant of UpdatePreview's static render).
        /// </summary>
        private void RebuildPreviewWindow()
        {
            try
            {
                double iconMargin = 4;
                double cell = ComputePreviewCell();

                // REUSE, DON'T REBUILD: the four Image children already exist after the first
                // render — swapping their Source is a texture swap, while Clear()+new Image
                // forces four element allocations and a fresh layout pass every rotation tick.
                if (ItemsPreviewGrid.Children.Count == 4
                    && ItemsPreviewGrid.Children[0] is Image
                    && ItemsPreviewGrid.Children[3] is Image)
                {
                    for (int i = 0; i < 4; i++)
                    {
                        int itemIndex = (_previewRotationOffset + i) % Items.Count;
                        if (ItemsPreviewGrid.Children[i] is Image existing)
                        {
                            existing.Source = Items[itemIndex].ImageSource;
                            existing.Width = cell;
                            existing.Height = cell;
                        }
                    }
                    return;
                }

                ItemsPreviewGrid.Children.Clear();
                for (int i = 0; i < 4; i++)
                {
                    int itemIndex = (_previewRotationOffset + i) % Items.Count;
                    Image image = new Image
                    {
                        Source = Items[itemIndex].ImageSource,
                        Margin = new Thickness(iconMargin),
                        Stretch = Stretch.Uniform,
                        Width = cell,
                        Height = cell,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    image.SetValue(Grid.RowProperty, Math.Floor((double)i / 2));
                    image.SetValue(Grid.ColumnProperty, i % 2);
                    ItemsPreviewGrid.Children.Add(image);
                }
            }
            catch { }
        }

        /// <summary>
        /// Check if we should allow clicking interaction with this item, based on the selection mode of the parent GridView
        /// </summary>
        /// <returns>true if GridView is single select</returns>
        private bool IsInteractionEnabled()
        {
            GridView parentGridView = this.Parent as GridView;
            if (parentGridView.SelectionMode == ListViewSelectionMode.Single)
            {
                return true;
            }
            return false;
        }

        /// <summary>
        /// Highlights the control by drawing a border around it
        /// </summary>
        public void HighlightControl()
        {
            // Use OUR named stroke brush so the card keeps a visible outline. Never assign
            // theme-resource brushes here: that lookup can yield a null/near-invisible brush
            // and the card loses its outline entirely after a dialog close (user-reported bug).
            if (ControlBorder != null && ControlStroke != null)
            {
                ControlBorder.BorderBrush = ControlStroke;
                try
                {
                    ControlStroke.Color = (Windows.UI.Color)Application.Current.Resources["SystemAccentColor"];
                }
                catch
                {
                    ControlStroke.Color = Windows.UI.Color.FromArgb(0xFF, 0x00, 0x67, 0xC0);
                }
            }
        }

        /// <summary>
        /// Unhighlights the control by removing the border around it
        /// </summary>
        public void UnhighlightControl()
        {
            // Restore our own persistent hairline stroke (declared in XAML as ControlStroke).
            // Swapping in theme resource brushes here made the outline vanish after the group
            // dialog closed (user: "Ø®Ø·ÙˆØ· Ø¨Ø±Ø¬Ø³ØªÙ‡ Ù†Ø§Ù¾Ø¯ÛŒØ¯ Ù…ÛŒâ€ŒØ´ÙˆØ¯").
            if (ControlBorder != null && ControlStroke != null)
            {
                ControlBorder.BorderBrush = ControlStroke;
                ControlStroke.Color = _restStrokeColor;
            }
        }

        /// <summary>
        /// Sets the corner radius of the group's translucent box (user request #1). Called from
        /// MainWindow.ApplyFromSettings so the radius follows the user's setting.
        /// </summary>
        public void SetCornerRadius(double radius)
        {
            try
            {
                ControlBorder.CornerRadius = new CornerRadius(Math.Max(0, radius));
                // Feature 6: the multi-select checkbox inherits the same radius so its
                // top-right corner matches the card's rounding.
                ApplyCheckMarkCornerRadius();
                // SHADOW MASK SYNC: the card shadow's rounded mask follows the visible
                // corner radius so the glow never shows square corners.
                SyncShadowRadius(Math.Max(0, radius));
            }
            catch { }
        }

        /// <summary>
        /// Feature 6: rounds the multi-select checkbox's TOP-RIGHT corner with the same radius
        /// as the group card (clamped to half the 26px box so it stays a valid square arc).
        /// </summary>
        private void ApplyCheckMarkCornerRadius()
        {
            try
            {
                if (CheckMarkBorder != null)
                {
                    double r = Math.Clamp(Math.Max(0, UserSettingsClass.GroupCornerRadius), 0, 13);
                    CheckMarkBorder.CornerRadius = new CornerRadius(0, r, 0, 0);
                }
            }
            catch { }
        }

        public void RefreshDisplayTextFromSettings()
        {
            try { TileText.Text = DisplayText; } catch { }
        }

        /// <summary>
        /// BEAUTIFICATION: theme-aware glass fill for the group card â€” dark glass in dark
        /// mode, soft white glass in light mode. Re-run on ActualThemeChanged.
        /// </summary>
        private void ApplyThemeAwareGlass()
        {
            try
            {
                bool dark = ActualTheme == ElementTheme.Dark;
                ControlGlass.Color = dark
                    ? Windows.UI.Color.FromArgb(0x5A, 0x1C, 0x1C, 0x20)   // dark glass (existing look)
                    : Windows.UI.Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF);  // light glass
            }
            catch { }
        }

        /// <summary>
        /// BEAUTIFICATION: soft elevation shadow under the group card so it floats above the
        /// grid. Uses Composition APIs (drop shadow on a visual behind the card) because
        /// XAML ThemeShadow inside a virtualizing GridView needs a shared caster that is not
        /// practical here. Kept very subtle (30% black, 16px blur, 6px offset).
        /// </summary>
        // Card shadow state (rebuilt in ApplyCardShadow; radius follows SetCornerRadius).
        private readonly List<Border> _shadowLayers = new List<Border>();
        private double _cardShadowRadius = 12;

        /// <summary>
        /// SOFT, SHAPE-FOLLOWING CARD SHADOW (user report: the old composition DropShadow
        /// rendered as a SHARP-EDGED rectangle poking out below AND above the card — it read
        /// as a square plate, not a shadow). Fix: a LAYERED XAML shadow — three
        /// rounded-corner Borders (same CornerRadius as the visible card) stacked with
        /// growing offsets and falling opacity. Each layer is itself a rounded rect, so the
        /// shadow silhouette is rounded at EVERY corner; the three overlapping washes give a
        /// soft, natural falloff that reads as a real 3D elevation — no square edges
        /// anywhere, and the shadow can never poke out above the card.
        /// Pure XAML → works in the virtualizing GridView, theme-safe, cheap to render.
        /// </summary>
        private void ApplyCardShadow()
        {
            try
            {
                // Clear any previous layers (size/radius changes rebuild them).
                for (int i = _shadowLayers.Count - 1; i >= 0; i--)
                {
                    try { ShadowHost.Children.Remove(_shadowLayers[i]); } catch { }
                }
                _shadowLayers.Clear();

                // Three concentric washes: tight+deep → wide+faint. The offsets descend so
                // the shadow hugs the bottom of the card and is barely present at the top
                // (light-from-above) — while staying FULLY ROUNDED at every corner.
                (double dy, double shrink, byte alpha)[] layers =
                {
                    ( 3.0,  -0.0, (byte)0x30), // core wash — hugs the card
                    ( 7.0,  -4.0, (byte)0x1E), // mid wash — small spread
                    (11.0,  -9.0, (byte)0x12), // outer wash — wide, faint
                };

                foreach (var (dy, shrink, alpha) in layers)
                {
                    var layer = new Border
                    {
                        IsHitTestVisible = false,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        VerticalAlignment = VerticalAlignment.Stretch,
                        Background = new SolidColorBrush(
                            Windows.UI.Color.FromArgb(alpha, 0x00, 0x00, 0x00)),
                        CornerRadius = new CornerRadius(Math.Max(0, _cardShadowRadius + shrink / 2.0))
                    };

                    // Stacked margins: each outer wash sits a bit lower and is slightly
                    // narrower, so the union looks like a smooth blur gradient.
                    layer.Margin = new Thickness(
                        -shrink * 0.5,
                        dy - 2.0,
                        -shrink * 0.5,
                        -shrink - dy);

                    ShadowHost.Children.Add(layer);
                    _shadowLayers.Add(layer);
                }
            }
            catch { }
        }

        /// <summary>
        /// Keeps the shadow layers' corner radius in sync with the card's visible
        /// GroupCornerRadius setting (called from SetCornerRadius).
        /// </summary>
        private void SyncShadowRadius(double radius)
        {
            try
            {
                _cardShadowRadius = Math.Max(0, radius);
                // Layer radii were derived at build time; rebuild them for the new radius.
                ApplyCardShadow();
            }
            catch { }
        }

        public void SetRevealHover(bool enabled)
        {
            // Placeholder — reveal effect visual handled by card pointer handlers.
        }

        /// <summary>
        /// Rounds the group card's hover halo with the same "Group box corner radius"
        /// setting (called from MainWindow alongside SetCornerRadius, mirroring
        /// GridViewTile.SetHoverHaloRadius so the halo never shows square corners).
        /// </summary>
        public void SetHoverHaloRadius(double radius)
        {
            try
            {
                if (GroupHoverHalo != null)
                {
                    GroupHoverHalo.CornerRadius = new CornerRadius(Math.Max(0, radius));
                }
            }
            catch { }
        }

        /// <summary>
        /// Show the "drop here to add to this group" affordance and highlight the card.
        /// NOTE (drop fix): the old implementation OPENED a MenuFlyout â€” a top-layer popup
        /// that stole the drop from the card underneath. Highlight only now.
        /// </summary>
        public void ShowAddItemIndicator()
        {
            HighlightControl();
        }

        /// <summary>
        /// Hide the "drop here to add to this group" affordance.
        /// </summary>
        public void HideAddItemIndicator()
        {
            UnhighlightControl();
        }

        /// <summary>
        /// Re-computes the tiles INSIDE this group (ShowFileExtensions support).
        /// Uses the shared MainWindow helper so custom renamed labels are never overwritten.
        /// IMPORTANT: iterate the group's canonical Items collection â€” NOT ItemsGridView.Items.
        /// The dialog's grid is CLEARED whenever the dialog closes, so iterating it made this
        /// method a silent no-op for every closed dialog (user: the Show-File-Extensions toggle
        /// had "no effect" on items inside groups, which is the common layout). Tiles are shared
        /// instances between Items and the dialog grid, so updating them here also refreshes an
        /// open dialog's labels live via the DisplayText DP callback.
        /// </summary>
        public void RefreshTileDisplayNames()
        {
            try
            {
                foreach (GridViewTile tile in Items)
                {
                    if (tile != null && !string.IsNullOrEmpty(tile.ExecutingPath))
                    {
                        LauncherXWinUI.MainWindow.UpdateTileDisplayTextForExtensionSetting(tile);
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// The group whose ContentDialog is currently shown (feature 5: global undo closes it
        /// before restoring a snapshot so a stale dialog can't leak removed tiles back).
        /// Managed in OpenGroupDialogAsync / the dialog Closing handler.
        /// </summary>
        public static GridViewTileGroup CurrentlyOpenDialog { get; private set; }

        /// <summary>
        /// Hides the group dialog if this group's dialog is the one currently open (feature 5).
        /// </summary>
        public void HideOpenDialog()
        {
            try
            {
                if (ReferenceEquals(CurrentlyOpenDialog, this) && GroupDialog != null)
                {
                    GroupDialog.Hide();
                }
            }
            catch { }
        }

        // ================= BROWSER SESSION (linked folder opened from INSIDE the dialog) =================
        // The folder browser covers the whole window, but this dialog is a ContentDialog whose
        // popup layer renders above ALL page content — so the browser cannot cover it. When a
        // linked folder inside this group is clicked, MainWindow hides this dialog for the
        // browsing session and re-opens it when the browser closes (Back at the linked root or
        // the X button).

        /// <summary>
        /// Hides the dialog WITHOUT the normal Closing pipeline (items stay in this group,
        /// state stays intact) so the folder browser can take the whole window.
        /// </summary>
        public void HideGroupDialogForBrowser()
        {
            try
            {
                _dialogActuallyOpen = false;
                GroupDialog.Hide();
            }
            catch { }
        }

        /// <summary>
        /// Re-shows the dialog after the folder browser session ends (user: Back returns to
        /// the group dialog exactly as it was). GroupDialog.Hide() above ALREADY ran the
        /// normal Closing cleanup (items handed back to this.Items, handlers detached) — so
        /// re-opening through the STANDARD OpenGroupDialog path is safe and correct: it
        /// re-populates the grid from this.Items and re-attaches every handler.
        /// </summary>
        public void ReopenGroupDialogAfterBrowser()
        {
            try
            {
                _ = OpenGroupDialogAsync();
            }
            catch { }
        }

        /// <summary>
        /// Removes this group from the parent GridView
        /// </summary>
        public void RemoveFromGridView()
        {
            // Allow undoing the removal (undo/redo feature). Fire-and-forget:
            // this method must stay synchronous (called from menu handlers), the snapshot task
            // completes on its own. NEVER block on it here (.Result hung the app).
            _ = App.MainWindow?.PushUndoSnapshotAsync();
            // Remove this group
            GridView parentGridView = this.Parent as GridView;
            if (parentGridView != null)
            {
                parentGridView.Items.Remove(this);
                // Persist so the removal survives (and can be undone after a restart)
                App.MainWindow?.SaveItems();
            }
        }

        // Event Handlers
        // Similar to GridViewTile.
        // For event handlers relating to left/right clicking the GridViewTile,
        // we only enable them if the parent GridView has "Single" selection mode,
        // as if we are in multiselect, we want the users to be able to select multiple items
        private void GroupPanel_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
        }

        private void GroupPanel_PointerReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
        }

        // ================= HOVER HIGHLIGHT (visual separation effect) =================
        // Each group card brightens its glass and tints the hairline stroke with the accent
        // colour on hover. NOTE: deliberately NO scale/transform animation â€” scaling resamples
        // the icon bitmaps every frame and made the icons look wobbly/distorted (user report).

        private Windows.UI.Color _glassRestColor = Windows.UI.Color.FromArgb(0x1F, 0, 0, 0);
        private bool _isLifted = false;

        private void ControlBorder_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            // SPURIOUS-ENTER GUARD (user: card must NOT re-lift when the pointer merely
            // MOVES over it): WinUI 3 re-fires PointerEntered after our own visual-tree
            // changes (halo keeper, chrome sweeps) steal pointer capture. Without the guard
            // each re-entry stopped the previous lift storyboard (snap to 0) and replayed
            // the 0â†’-3px drift, so the card wiggled on every mouse move. The _isLifted
            // state guard in SetGroupLift is the real fix; this comment documents it.
            SetGroupLift(true);
            try
            {
                ApplyGroupHoverHalo(e);
                StartGroupHaloKeeper();
            }
            catch { }
        }

        /// <summary>
        /// True when the physical pointer is currently INSIDE this card's bounds â€” used to
        /// veto spurious PointerExited events (WinUI 3 fires them when our own visual-tree
        /// sweeps steal pointer capture even though the mouse never left the card).
        /// </summary>
        private bool PhysicalPointerInsideCard()
        {
            try
            {
                var coreWin = Windows.UI.Core.CoreWindow.GetForCurrentThread();
                if (coreWin == null) return _isLifted;
                var pt = new Windows.Foundation.Point(coreWin.PointerPosition.X, coreWin.PointerPosition.Y);
                var hits = Microsoft.UI.Xaml.Media.VisualTreeHelper.FindElementsInHostCoordinates(pt, ControlBorder);
                foreach (var h in hits)
                {
                    if (h == ControlBorder) return true;
                }
                return false;
            }
            catch { return _isLifted; }
        }

        private void ControlBorder_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            // SPURIOUS-EXIT GUARD: only drop the lift when the pointer is REALLY outside
            // the card. WinUI 3 fires PointerExited spuriously after capture-stealing
            // visual-tree changes while the mouse is still parked on the card â€” honouring
            // it made the card sag back to 0 and re-lift (the visible wiggle).
            if (!PhysicalPointerInsideCard())
            {
                SetGroupLift(false);
            }
            try
            {
                StopGroupHaloKeeper();
                HideGroupHoverHalo();
            }
            catch { }
        }

        private void ControlBorder_PointerMoved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            // Reposition the radial gradient center on every pointer move so the halo
            // follows the cursor smoothly. Without this, the halo freezes on the entry
            // point and feels laggy.
            try
            {
                ApplyGroupHoverHalo(e);
            }
            catch { }
        }

        private Microsoft.UI.Dispatching.DispatcherQueueTimer _groupHaloKeeper;
        private Microsoft.UI.Xaml.Media.RadialGradientBrush _groupHaloBrush;

        private void StartGroupHaloKeeper()
        {
            try
            {
                if (_groupHaloKeeper != null)
                {
                    _groupHaloKeeper.Start();
                    return;
                }
                var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                if (dq == null) return;
                _groupHaloKeeper = dq.CreateTimer();
                _groupHaloKeeper.Interval = TimeSpan.FromMilliseconds(100);
                _groupHaloKeeper.IsRepeating = true;
                _groupHaloKeeper.Tick += (s, e) =>
                {
                    try
                    {
                        if (GroupHoverHalo == null) return;
                        if (GroupHoverHalo.Visibility != Visibility.Visible)
                            GroupHoverHalo.Visibility = Visibility.Visible;
                        if (GroupHoverHalo.Opacity < 1)
                            GroupHoverHalo.Opacity = 1;
                    }
                    catch { }
                };
                _groupHaloKeeper.Start();
            }
            catch { }
        }

        private void StopGroupHaloKeeper()
        {
            try
            {
                if (_groupHaloKeeper != null) _groupHaloKeeper.Stop();
            }
            catch { }
        }

        public void ApplyGroupHoverHalo(Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                if (GroupHoverHalo == null) return;
                // Lazy build the radial brush once.
                if (_groupHaloBrush == null)
                {
                    _groupHaloBrush = new Microsoft.UI.Xaml.Media.RadialGradientBrush
                    {
                        RadiusX = 0.85,
                        RadiusY = 0.85,
                        GradientOrigin = new Windows.Foundation.Point(0.5, 0.45)
                    };
                    _groupHaloBrush.GradientStops.Add(new Microsoft.UI.Xaml.Media.GradientStop
                    {
                        Color = Windows.UI.Color.FromArgb(0x3E, 0xFF, 0xFF, 0xFF),
                        Offset = 0.0
                    });
                    _groupHaloBrush.GradientStops.Add(new Microsoft.UI.Xaml.Media.GradientStop
                    {
                        Color = Windows.UI.Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF),
                        Offset = 0.55
                    });
                    _groupHaloBrush.GradientStops.Add(new Microsoft.UI.Xaml.Media.GradientStop
                    {
                        Color = Windows.UI.Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF),
                        Offset = 1.0
                    });
                    GroupHoverHalo.Background = _groupHaloBrush;
                }
                if (e != null && GroupHoverHalo.Background is Microsoft.UI.Xaml.Media.RadialGradientBrush brush)
                {
                    Windows.Foundation.Point p = e.GetCurrentPoint(GroupHoverHalo).Position;
                    brush.Center = new Windows.Foundation.Point(
                        Math.Clamp(p.X / Math.Max(1, GroupHoverHalo.ActualWidth), 0, 1),
                        Math.Clamp(p.Y / Math.Max(1, GroupHoverHalo.ActualHeight), 0, 1));
                    brush.RadiusX = 0.85;
                    brush.RadiusY = 0.85;
                }
                GroupHoverHalo.Visibility = Visibility.Visible;
                GroupHoverHalo.Opacity = 1;
            }
            catch { }
        }

        public void HideGroupHoverHalo()
        {
            try
            {
                if (GroupHoverHalo != null)
                {
                    GroupHoverHalo.Visibility = Visibility.Collapsed;
                    GroupHoverHalo.Opacity = 0;
                }
            }
            catch { }
        }

        private void ControlBorder_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            // Press feedback: slightly stronger glass while pressed â€” SINGLE-CLICK MODE ONLY
            // (user: with double-click-to-open a tap launches nothing, so there is no
            // guaranteed code path to restore the glass and the darkening stuck on the card).
            // Released/CaptureLost below DO restore unconditionally, but the tap that opens the
            // dialog can legitimately fire neither (dialog steals the pointer), so gating the
            // paint is the only safe option. Mirrors the tile-side fix in GridViewTile.
            if (ControlGlass != null &&
                IsInteractionEnabled() &&
                !UserSettingsClass.OpenOnDoubleClick)
            {
                ControlGlass.Color = Windows.UI.Color.FromArgb(0x40, 0, 0, 0);
            }
        }

        private void ControlBorder_PointerReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            SetGroupLift(_isLifted);
            // STUCK-PRESS FIX: Released can legitimately never fire (GridView steals pointer
            // capture mid-press), so wherever the press state ends we also restore the pressed
            // glass â€” otherwise the card stays darkened after every click.
            RestoreGroupGlass();
        }

        private void ControlBorder_PointerCaptureLost(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            // SPURIOUS-EXIT GUARD (same as PointerExited): capture is stolen constantly by
            // our own chrome sweeps â€” only unlift when the pointer is genuinely off-card.
            if (!PhysicalPointerInsideCard())
            {
                SetGroupLift(false);
            }
            RestoreGroupGlass();
        }

        private void RestoreGroupGlass()
        {
            try
            {
                if (ControlGlass != null)
                {
                    ControlGlass.Color = _glassRestColor;
                }
            }
            catch { }
        }

        // ================= HOVER LIFT â€” REMOVED (user request) =================
        // The card must NOT move when the pointer enters it (user: on the FIRST hover the
        // card shifted up a few px). The old 3px spring lift animation is gone entirely.
        // SetGroupLift now only records the hover STATE (_isLifted) that the
        // spurious-pointer-event guards and the dialog-open reset rely on. The remaining
        // hover visuals (glass halo) are pure overlays and never move the card.

        public void SetGroupLift(bool lifted)
        {
            // STATE ONLY â€” deliberately no transform / no animation here (user: the card
            // must not shift up on hover).
            _isLifted = lifted;
        }

        private async void GroupPanel_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            // Feature 1: Ctrl+Click / Shift+Click enters multi-select (or extends it) instead
            // of opening the group dialog. In multi-select mode a plain click just refreshes
            // the anchor â€” the native GridView owns membership, the SelectionChanged mirror
            // paints the checkmarks (the old manual IsSelected toggle double-toggled against
            // it, clearing the very items the user had just selected).
            bool ctrlDown = Microsoft.UI.Input.InputKeyboardSource
                .GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            bool shiftDown = Microsoft.UI.Input.InputKeyboardSource
                .GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

            if (App.MainWindow != null &&
                App.MainWindow.ItemsGridView.SelectionMode == ListViewSelectionMode.Multiple)
            {
                // Anchor refresh only — the native GridView already toggled this card's
                // selection during pointer processing; toggling again here would deselect.
                App.MainWindow.SetMultiSelectAnchor(this);
                e.Handled = true;
                return;
            }

            if (ctrlDown || shiftDown)
            {
                try
                {
                    App.MainWindow?.HandleModifierClick(this, ctrlDown, shiftDown);
                }
                catch { }
                e.Handled = true;
                return;
            }

            if (IsInteractionEnabled() == false)
            {
                return;
            }

            // Normal tap opens the group dialog.
            await OpenGroupDialogAsync();
        }

        /// <summary>
        /// Opens this group's dialog. Public so the global search (Issue #33/2) can open a group
        /// found on another tab after switching to it. Fire-and-forget wrapper.
        /// </summary>
        public void OpenGroupDialog()
        {
            _ = OpenGroupDialogAsync();
        }

        /// <summary>
        /// True ONLY while THIS group's ContentDialog is actually shown. Visibility stays
        /// "Visible" forever after the first ShowAsync, so it can't be used to detect an open
        /// dialog â€” we track it explicitly via Opened/Closing instead.
        /// </summary>
        private bool _dialogActuallyOpen;

        // DIALOG SESSION: bumped on every open. Closing runs AFTER a close animation with a
        // deferral; if the dialog was reopened in that window the stale close continuation must
        // not wipe the fresh ItemsGridView.Items / CurrentlyOpenDialog.
        private int _dialogSession;
        private TaskCompletionSource<bool> _dialogClosedTcs;

        private Task WaitForGroupDialogClosedAsync()
        {
            TaskCompletionSource<bool> tcs = _dialogClosedTcs;
            return tcs != null ? tcs.Task : Task.CompletedTask;
        }
// OUTSIDE-CLICK WATCHDOG â€” the single authoritative "click outside to close" path.
//
// Why polling instead of XAML events: a shown ContentDialog lives in a modal popup layer,
// so pointer presses on the backdrop NEVER reach the main window's visual tree (proven by
// logs: CONTAINER-PRESS never fired while a dialog was open). GetAsyncKeyState + GetCursorPos
// see the physical click regardless of XAML input routing.
//
// Logic (user spec):
//   click INSIDE  BackgroundElement rect â†’ do nothing (dialog stays open)
//   click OUTSIDE BackgroundElement rect (but inside the app window) â†’ close dialog
//   click on OTHER apps' windows â†’ do nothing
//
// Geometry is DPI/resize-safe: the card rect comes from the live BackgroundElement via
// TransformToVisual (actual rendered position), cursor pixels are divided by
// RasterizationScale to convert to DIPs before comparison.


public void StopOutsideClickWatchdog()
{
    // CLICK-OUTSIDE-TO-CLOSE (user spec): physical-input polling â€” the ONLY channel that
    // works, because session logs prove NEITHER PointerPressed NOR Tapped from the dialog's
    // popup layer ever reaches the dialog ancestors or the window root. This reads the real
    // cursor + button state from Win32, so XAML input routing is irrelevant.
    if (_outsideClickTimer != null)
    {
        try { _outsideClickTimer.Stop(); } catch { }
        _outsideClickTimer.Tick -= OutsideClickWatchdog_Tick;
        _outsideClickTimer = null;
    }
}

// True while the physical left button is held â€” tracked per tick so a click is the
// falseâ†’true EDGE (immune to other GetAsyncKeyState callers consuming the edge bit).
private bool _watchdogWasLeftDown;

// POPUP-CLICK GRACE (user: "About inside the group dialog" still closed the dialog):
// the watchdog polls every 40ms and can MISS the frame in which a menu flyout was still
// open (clicking a MenuFlyoutItem closes the flyout at press-time, so by the next tick
// the popup list is empty and the click looks like a plain backdrop click). Any tile
// menu click inside this dialog stamps a short grace window during which outside-click
// dismissal is suppressed â€” timing-race-proof by construction.
internal DateTime _suppressOutsideClickUntil = DateTime.MinValue;

/// <summary>
/// Called by hosted tiles whenever one of their context-menu entries is clicked (About,
/// Remove, Edit, ...): the click physically happened ON A POPUP, so it must never count
/// as an outside-click that closes the dialog.
/// </summary>
internal void NotifyDialogPopupInteraction()
{
    try
    {
        _suppressOutsideClickUntil = DateTime.Now.AddMilliseconds(700);
    }
    catch { }
}

/// <summary>
/// Starts the outside-click poller (40ms). Called from the dialog Opened handler once the
/// card (BackgroundElement) is found; stopped by StopOutsideClickWatchdog on Closing.
/// </summary>
private void StartOutsideClickWatchdog()
{
StopOutsideClickWatchdog();
// Seed the button state so the click that is still physically held from OPENING the
// dialog can't instantly register as a fresh click.
_watchdogWasLeftDown = (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;
_outsideClickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
_outsideClickTimer.Tick += OutsideClickWatchdog_Tick;
_outsideClickTimer.Start();
}

        // GEOMETRY SOURCE (user-confirmed via hatched screenshot): the dialog the user sees is
        // the template's BackgroundElement â€” INCLUDING its padding strips around our content
        // (above "Name", beside the grid, below the Close button). GroupDialogContent is just
        // the inner content and is SMALLER than the visible card. The correct instance is the
        // BackgroundElement ANCESTOR of our own content (found by walking up â€” name-searching
        // the whole tree can return a wrong/zero-sized instance).
        private FrameworkElement _visibleCardElement;
        private FrameworkElement _groupDialogSpaceCard;

        /// <summary>
        /// Resolves the geometry element for the light-dismiss bounds check.
        /// ALWAYS the template's BackgroundElement (the FULL visible card incl. padding strips
        /// and command space). NEVER falls back to GroupDialogContent: that fallback was the
        /// "dialog closes by itself" bug â€” BackgroundElement reports ActualWidth/Height = 0 in
        /// some open sessions, so the old fallback chain swapped in the smaller content grid
        /// and the bottom strip + margins of the real card were then classified as "outside"
        /// (layout.log: GroupDialogContent@78,115+684x480 vs the true card 53,90+734x611 â€”
        /// clicks at yâ‰ˆ647-673 closed the dialog although they were inside it).
        /// </summary>
        private FrameworkElement LightDismissGeometryElement()
        {
            // PREFER the instance proven to be the visible card: the BackgroundElement ANCESTOR
            // of our own content (walked up in the Opened handler).
            if (_visibleCardElement != null)
            {
                return _visibleCardElement;
            }
            // Rare template variation: use the dialog-space card if one was captured.
            if (_groupDialogSpaceCard != null)
            {
                return _groupDialogSpaceCard;
            }
            // LAST resort: the template card found by name in the dialog's popup layer. This is
            // still the full card; only its measured bounds may be stale â€” and the caller
            // already skips closing when bounds are missing/zero (never closes on a guess).
            return _groupDialogCard ?? GroupDialogContent;
        }

        /// <summary>
        /// Watchdog tick: on a fresh left-click, compare the cursor position (converted to window
        /// DIPs) against the LIVE rect of the dialog card. Outside the card and
        /// inside the app window â†’ close the dialog. Clicks on other apps / the title bar / inside
        /// the card do nothing.
        /// </summary>
private void OutsideClickWatchdog_Tick(object sender, object e)
{
    try
    {
        if (!_dialogActuallyOpen || _groupDialogCard == null)
        {
            return;
        }

        // Fresh left-click = down edge since the previous tick.
        bool down = (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;
        bool clicked = down && !_watchdogWasLeftDown;
        _watchdogWasLeftDown = down;
        if (!clicked)
        {
            return;
        }

        // POPUP-CLICK GRACE (user: About/menu clicks inside the dialog still closed it):
        // a tile menu item was clicked moments ago â€” the click landed on a popup (the menu),
        // even though the flyout may have already closed by the time this tick ran. Never
        // treat it as an outside click.
        if (DateTime.Now < _suppressOutsideClickUntil)
        {
            return;
        }

        // REOPEN GUARD: ignore clicks in the first moment after opening (the trailing click
        // of the double-click that opened the dialog, plus slow release/move events that
        // trail the opening tap). Shortened to 350ms â€” the user must be able to click
        // outside and have the dialog close WITHOUT feeling ignored (user report: clicks
        // outside did not close the dialog).
        if ((DateTime.Now - _dialogOpenedAt).TotalMilliseconds < 350)
        {
            return;
        }

        // Cursor â†’ window CLIENT physical pixels â†’ DIPs.
        if (App.MainWindow == null)
        {
            return;
        }
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        POINT p = default;
        if (!GetCursorPos(ref p) || !ScreenToClient(hwnd, ref p))
        {
            return;
        }
        double scale = 1.0;
        try { scale = GroupDialog.XamlRoot.RasterizationScale; } catch { }
        if (scale <= 0) scale = 1.0;
        double dx = p.X / scale;
        double dy = p.Y / scale;

        // Clicks outside the app's own client area (other apps, title bar) never close.
        double winW = 0, winH = 0;
        try { winW = GroupDialog.XamlRoot.Size.Width; winH = GroupDialog.XamlRoot.Size.Height; } catch { }

        if (dx < 0 || dy < 0 || dx > winW || dy > winH)
        {
            return;
        }

        // TITLEBAR DRAG WHILE DIALOG OPEN (user request — MUST run BEFORE the popup
        // exemption and card hit-test): a press inside the DragZone (the titlebar strip)
        // starts a WINDOW MOVE and keeps the dialog open. The old position (after the
        // popup exemption) let a stale non-interactive popup parked over the titlebar
        // swallow every titlebar press — log-proven (WD-CLICK pt=458,43 hit the DragZone
        // yet no drag branch ran).
        // NOTE: negative dy is expected here when the titlebar strip extends above the
        // client origin — the DragZone rect itself decides membership, not the sign.
        try
        {
            Windows.Foundation.Rect dz = App.MainWindow?.GetDragZoneRect() ?? new Windows.Foundation.Rect(0, 0, 0, 0);
            if (dz.Width > 0 && dz.Height > 0 &&
                dx >= dz.X && dy >= dz.Y &&
                dx <= dz.X + dz.Width && dy <= dz.Y + dz.Height)
            {
                // Press is on the titlebar: begin a window move and keep the dialog open.
                App.MainWindow?.BeginWindowDragFromDialog();
                return;
            }
        }
        catch { }

        // TAP-ON-POPUP EXEMPTION (user: clicking "About" / a context-menu item positioned
        // OUTSIDE the dialog card closed the whole group dialog): this Win32 watchdog is
        // blind to popups â€” GetCursorPos sees only raw coordinates. Exclude clicks that land
        // inside ANY open popup except the dialog's own popup layer (context menus, the About
        // popup, flyouts...). The Tapped-based light dismiss got the same exemption earlier,
        // but popup taps never route there â€” THIS watchdog was the real closer.
        // HIT-TEST-VISIBLE ONLY: non-interactive popups (the drag ghost, decorative layers)
        // never block the click-through.
        try
        {
            Popup ownPopup = FindDialogOwnPopup();
            var openPopups = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(GroupDialog.XamlRoot);
            foreach (Popup popup in openPopups)
            {
                if (ReferenceEquals(popup, ownPopup)) continue;
                if (popup.Child is FrameworkElement popupChild && popupChild.ActualWidth > 0 &&
                    popupChild.IsHitTestVisible)
                {
                    Windows.Foundation.Point popupTopLeft = popupChild.TransformToVisual(null)
                        .TransformPoint(new Windows.Foundation.Point(0, 0));
                    if (dx >= popupTopLeft.X && dy >= popupTopLeft.Y &&
                        dx <= popupTopLeft.X + popupChild.ActualWidth &&
                        dy <= popupTopLeft.Y + popupChild.ActualHeight)
                    {
                        return; // click on a foreign popup (menu / About / flyout) â†’ dialog stays open
                    }
                }
            }
        }
        catch { }

        // LIVE card rect in window space (DPI/resize-safe by construction).
        // GEOMETRY SOURCE FIX (log-proven): BackgroundElement reports ActualWidth/Height = 0
        // (the Max-width override stretches the template surface, so its own bounds are
        // useless) â€” with a 0x0 rect EVERY click classified as "outside" and the dialog closed
        // on any click. The VISIBLE card is GroupDialogContent (our own content grid), whose
        // Actual* values are reliably measured.
        // GEOMETRY: resolve the best available "visible card" element.
        FrameworkElement geoElement = LightDismissGeometryElement();
        if (geoElement.ActualWidth <= 0 || geoElement.ActualHeight <= 0)
        {
            return; // no geometry yet â€” never close on a guess
        }
        var topLeft = geoElement.TransformToVisual(null)
            .TransformPoint(new Windows.Foundation.Point(0, 0));

        // Small chrome tolerance only matters on the GroupDialogContent fallback (the template
        // card elements already cover the full visible card).
        double chrome = geoElement == GroupDialogContent ? 8 : 2;
        bool insideCard = dx >= topLeft.X - chrome && dy >= topLeft.Y - chrome
            && dx <= topLeft.X + geoElement.ActualWidth + chrome
            && dy <= topLeft.Y + geoElement.ActualHeight + chrome;
        if (insideCard)
        {
            return; // inside the visible dialog card â†’ dialog stays open
        }

        // OUTSIDE the card â†’ close once, then stop polling.
        // TITLEBAR DRAG WHILE DIALOG OPEN (user request): if the press landed inside the
        // (TITLEBAR DRAG branch moved ABOVE the popup exemption — see the WD-DRAGZONE
        // check right after the window-bounds guard. The stale duplicate here never ran
        // for presses a parked popup had swallowed, so it was removed.)
        StopOutsideClickWatchdog();

        var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        dq?.TryEnqueue(() =>
        {
            try
            {
                if (GroupDialog.Visibility == Visibility.Visible)
                {
                    GroupDialog.Hide();
                }
            }
            catch { }
        });
    }
    catch { }
}

private DispatcherTimer _outsideClickTimer;

// Win32 inputs for the OUTSIDE-CLICK WATCHDOG above: GetCursorPos/ScreenToClient feed the
// physical click position, GetAsyncKeyState detects the fresh left-button edge. The old
// "BACKDROP CLICK-EATER" layered-window P/Invoke block that lived here was DEAD CODE â€”
// nothing ever created its window (_eaterHwnd was never assigned) â€” so it was removed.
[System.Runtime.InteropServices.DllImport("user32.dll")]
private static extern bool GetCursorPos(ref POINT p);

[System.Runtime.InteropServices.DllImport("user32.dll")]
private static extern bool ScreenToClient(IntPtr hWnd, ref POINT p);

[System.Runtime.InteropServices.DllImport("user32.dll")]
private static extern short GetAsyncKeyState(int vKey);
private const int VK_LBUTTON = 0x01;

[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
public struct POINT { public int X; public int Y; }


        private async Task OpenGroupDialogAsync()
        {
            // RE-ENTRANCY GUARD: a second tap (double-click / double-tap) used to start a
            // second ShowAsync on the SAME ContentDialog instance, which throws and then runs
            // the stale `finally` that collapses the freshly opened dialog. One open at a time.
            if (_groupDialogOpening || _dialogActuallyOpen) return;
            _groupDialogOpening = true;
            _dialogSession++;

            // FLIP source: the folder card's geometry, captured BEFORE the dialog exists, so the
            // dialog can grow out of this exact spot and shrink back into it on close.
            _dialogOpenSourceRect = ElementRectInWindow(this);

            // A card that is about to be covered must not keep its hover halo or its 100 ms
            // keeper timer running underneath the dialog.
            try
            {
                StopGroupHaloKeeper();
                HideGroupHoverHalo();
                UnhighlightControl();
            }
            catch { }

            // Feature 1 + 5: the dialog grid is tagged with its owning group so tiles can
            // route modifier-clicks to the right host, and registered as the currently-open
            // dialog so global undo can close it before restoring a snapshot.
            try
            {
                ItemsGridView.Tag = this;
                CurrentlyOpenDialog = this;
            }
            catch { }

            // Show the ContentDialog to display the items in this Group
            // RE-ENTRANCY GUARD: suspend VectorChanged sync while populating â€” otherwise each
            // Add fires the handler which wipes and rebuilds Items mid-loop (items vanish).
            _syncingDialogItems = true;
            try
            {
            ItemsGridView.Items.Clear();
            // MULTI-SELECT RESET: the Closing handler clears the toggle, but a dialog
            // force-closed via Hide() from a stale state (or a first open after a
            // crash) could still carry checked state â€” re-assert the default here so
            // the dialog always opens in single-select mode with no overlays.
            try
            {
                GroupMultiSelectButton.IsChecked = false;
                ItemsGridView.SelectionMode = ListViewSelectionMode.Single;
                UpdateGroupMoreToolsMenuState();
                // THREE-DOT FLYOUT REFRESH HOOK (menu slice fix): state + placement are
                // recomputed on every open of the â‹¯ flyout.
                HookGroupMoreToolsFlyout();
            }
            catch { }
            foreach (GridViewTile gridViewTile in Items)
            {
                // Hover halo follows the group corner radius (user request)
                gridViewTile.SetHoverHaloRadius(UserSettingsClass.GroupCornerRadius);
                gridViewTile.SetMultiSelectMode(false);
                ItemsGridView.Items.Add(gridViewTile);
            }
            }
            finally
            {
                // try/finally: throwing while populating used to leave this guard latched for
                // the whole session, after which the dialog grid stopped syncing entirely.
                _syncingDialogItems = false;
            }

            // CENTRING: recompute once the populate has settled (deferred so the tiles measure).
            CenterDialogItemsDeferred();

            ItemsGridView.Items.VectorChanged -= ItemsGridViewItems_VectorChanged;
            ItemsGridView.Items.VectorChanged += ItemsGridViewItems_VectorChanged;

            // When the dialog is closed, do 3 things:
            // 1. Unsubscribe from the necessary events
            // 2. Clear the items in the ItemsGridView, so that when GridViewTiles from this control are added to a new GridViewTileGroup control to add more GridViewTiles (see MainWindow.xaml.cs),
            // there won't be a case where a GridViewTile has 2 parents
            // 3. Unselect this control in the ItemsGridView in MainWindow
            //
            // LEAK FIX: these handlers used to be fresh anonymous lambdas on EVERY open, so opening
            // a group N times left N Closing handlers + N MainWindow.SizeChanged handlers attached
            // forever. Keep them in fields and detach before re-attaching so only one ever exists.
            if (_groupDialogClosing == null)
            {
                _groupDialogClosing = async (s, e) =>
                {
                    int mySession = _dialogSession;
                    TaskCompletionSource<bool> myTcs = new TaskCompletionSource<bool>();
                    _dialogClosedTcs = myTcs;
                    try
                    {
                    _dialogActuallyOpen = false;
                    _groupDialogOpening = false;

                    // FOLDER CLOSE FLIP: hold the dialog open for one short beat while the card
                    // shrinks back into the folder. Guarded so a forced Hide() that skips the
                    // animation can never leave the closure half-run.
                    if (!_groupDialogCloseHandled)
                    {
                        _groupDialogCloseHandled = true;
                        try
                        {
                            var deferral = e.GetDeferral();
                            try
                            {
                                await AnimateGroupDialogCloseAsync();
                            }
                            catch { }
                            finally
                            {
                                deferral.Complete();
                            }
                        }
                        catch { }
                    }

                    // A newer open took over while the close animation was awaited: its state
                    // owns the grid and CurrentlyOpenDialog now, so this continuation must stop.
                    if (mySession != _dialogSession) return;

                    // DYNAMIC CLOSE BUTTON: stop the breathing-halo timer so no orphan pulse
                    // keeps ticking after the dialog closed.
                    try { StopCloseHaloBreathing(); } catch { }
                    GroupDialogTitleTextBox.TextChanged -= GroupDialogTitleTextBox_TextChanged;
                    ItemsGridView.Items.VectorChanged -= ItemsGridViewItems_VectorChanged;
                    if (_groupDialogResize != null && App.MainWindow != null)
                    {
                        App.MainWindow.SizeChanged -= _groupDialogResize;
                    }
                    // WATCHDOG CLEANUP: stop the outside-click poller when the dialog closes,
                    // otherwise it keeps running for every group ever opened.
                    StopOutsideClickWatchdog();
                    // GEOMETRY RESET: the dialog popup layer tears down on close, so cached card
                    // elements from THIS open are dead. Drop them; the next Opened re-resolves
                    // fresh instances (prevents the watchdog measuring a detached/stale card).
                    _visibleCardElement = null;
                    _groupDialogSpaceCard = null;
                    _groupDialogCard = null;
                    ItemsGridView.Items.Clear();

                    // MULTI-SELECT RESET: don't leak the toggle state into the next open
                    // (checkbox overlays would show with the button unchecked).
                    try
                    {
                        GroupMultiSelectButton.IsChecked = false;
                        ItemsGridView.SelectionMode = ListViewSelectionMode.Single;
                        foreach (GridViewTile gridViewTile in Items)
                        {
                            gridViewTile.SetMultiSelectMode(false);
                        }
                        UpdateGroupMoreToolsMenuState();
                    }
                    catch { }

                    // Feature 1: dialog anchor resets with the dialog.
                    _dialogMultiSelectAnchorIndex = -1;
                    // UNDO GROUP RENAME: persist the (possibly renamed) display text so it
                    // survives and can be undone after a restart.
                    try { App.MainWindow?.SaveItems(); } catch { }
                    // Feature 5: this dialog is no longer open.
                    if (ReferenceEquals(CurrentlyOpenDialog, this))
                    {
                        CurrentlyOpenDialog = null;
                    }

                    // Unselect this item
                    GridView parentGridView = this.Parent as GridView;
                    if (parentGridView != null)
                    {
                        parentGridView.SelectedItem = null;
                    }
                    }
                    finally
                    {
                        if (ReferenceEquals(_dialogClosedTcs, myTcs)) _dialogClosedTcs = null;
                        myTcs.TrySetResult(true);
                    }
                };
            }
            GroupDialog.Closing -= _groupDialogClosing;
            GroupDialog.Closing += _groupDialogClosing;

            // Configure the title of the GroupDialog
            _committedGroupName = DisplayText ?? "";
            GroupDialogTitleTextBox.Text = DisplayText;
            // CLICK-TO-EDIT: the header shows the name as TEXT; the edit box stays hidden
            // until the user taps the name.
            try
            {
                GroupDialogNameDisplay.Text = DisplayText ?? "";
                GroupDialogNameDisplay.Visibility = Visibility.Visible;
                GroupDialogTitleTextBox.Visibility = Visibility.Collapsed;
            }
            catch { }
            GroupDialogTitleTextBox.TextChanged -= GroupDialogTitleTextBox_TextChanged;
            GroupDialogTitleTextBox.TextChanged += GroupDialogTitleTextBox_TextChanged;
            // UNDO GROUP RENAME: reset the once-per-session flag and hook GotFocus.
            _groupRenameUndoPushed = false;
            GroupDialogTitleTextBox.GotFocus -= GroupDialogTitleTextBox_GotFocus;
            GroupDialogTitleTextBox.GotFocus += GroupDialogTitleTextBox_GotFocus;

            // Configure the size of the GroupDialog
            // CLAMPED SIZE (DPI/window-size safety): 80% x 60% with no bounds produced a card
            // narrower than its own header (220px name box + three 36px buttons) on a small or
            // split-screen window, and a 1300px wide card on a maximised 4K display.
            void SizeDialogToWindow()
            {
                try
                {
                    if (App.MainWindow == null) return;
                    GroupDialogContent.Width = Math.Clamp(App.MainWindow.Width * 0.8, 420, 1100);
                    GroupDialogContent.Height = Math.Clamp(App.MainWindow.Height * 0.6, 320, 900);
                }
                catch { }
            }

            if (_groupDialogResize == null)
            {
                _groupDialogResize = (s, e) => SizeDialogToWindow();
            }
            SizeDialogToWindow();
            if (App.MainWindow != null)
            {
                // Guarded: an unguarded dereference here threw BEFORE the try/finally below and
                // latched _groupDialogOpening = true for the rest of the session.
                App.MainWindow.SizeChanged -= _groupDialogResize;
                App.MainWindow.SizeChanged += _groupDialogResize;
            }

            // REOPEN FIX (user: group opens once, then never again + items vanish):
            // 1) Ensure the dialog is fully closed/completed before showing again.
            // 2) Explicitly (re)set XamlRoot â€” after container recycling the dialog may lose
            //    its XamlRoot binding and ShowAsync throws (swallowed by fire-and-forget).
            try { GroupDialog.Hide(); } catch { }
            GroupDialog.XamlRoot = this.XamlRoot;

            // POPUP-DRIFT FIX (originally: the card's hover-lift translate dragged the dialog's
            // popup layer down right after open). The lift animation is REMOVED (user request:
            // the card must not move on hover), but the defensive reset stays: freeze the card
            // at the unlifted position and clear the hover state before ShowAsync so the
            // popup's origin is provably clean.
            try
            {
                if (this.RenderTransform is TranslateTransform rt)
                {
                    rt.Y = 0;
                }
                _isLifted = false;
            }
            catch { }

            // LAYOUT CRASH FIX (crash.log: COMException in MeasureOverride at startup):
            // the inline ContentDialog must never be MEASURED as part of the card (it hosts
            // a full-width dialog grid whose native measure E_FAILs inside the virtualized
            // GridView), so it is declared Collapsed in XAML. ShowAsync however requires the
            // dialog to stay rooted in the visual tree â€” detaching it makes XamlRoot resolve
            // to nothing and ShowAsync fails. So: keep it attached, just make it Visible for
            // the duration of the show and Collapsed again afterwards.
            GroupDialog.Visibility = Visibility.Visible;

            try
            {
                await GroupDialog.ShowAsync();
                UnhighlightControl();
            }
            catch (Exception ex)
            {
                // Log instead of silently swallowing â€” this hid the reopen bug for days.
                try
                {
                    System.IO.File.AppendAllText(
                        System.IO.Path.Combine(UserSettingsClass.SettingsDir, "crash.log"),
                        DateTime.Now + " ShowAsync failed: " + ex.GetType().Name + " hresult=0x" +
                        ex.HResult.ToString("X8") + " :: " + ex.Message + "\r\n" + ex.StackTrace + "\r\n");
                }
                catch { }
                UnhighlightControl();
            }
            finally
            {
                // Collapse again so the dialog never participates in the card's layout.
                try { GroupDialog.Visibility = Visibility.Collapsed; } catch { }
                _groupDialogOpening = false;
            }
        }

        /// <summary>
        /// Makes the group ContentDialog dismissable by clicking outside its card, and keeps the
        /// window title bar draggable while the dialog is open (Issue #33 features 8 + 5).
        ///
        /// The WinUI ContentDialog template contains a full-window dimmed Grid named "LayoutRoot"
        /// and the centered card named "BackgroundElement". We: (a) offset LayoutRoot down by the
        /// title-bar height so the top strip stays draggable; (b) on a tap in LayoutRoot that is
        /// NOT within the card bounds, close the dialog.
        /// </summary>
        private void HookGroupDialogLightDismiss()
        {
            // CLICK-OUTSIDE-TO-CLOSE (user spec): the visible card (BackgroundElement) is found
            // on Opened below; its TOP-MOST ancestor inside the dialog's popup layer spans the
            // whole window (the Max-width override stretches the dialog), so pointer presses on
            // the dimmed backdrop bubble through it. The handler is attached to that element
            // (and defensively to the GroupDialog itself) and decides purely from the LIVE
            // geometry of the card: press inside its bounds â†’ stay open; press outside â†’ close.
            // Remove-before-Add on every Open prevents handler stacking.
            GroupDialog.Opened += (s, e) =>
            {
                _dialogActuallyOpen = true;
                _groupDialogOpening = false;
                _groupDialogCloseHandled = false;

                // CLICK-EATER: installed AFTER the card is found below (needs _groupDialogCard).
                // (Moved to the end of this handler â€” see "_groupDialogCard = card".)

                try
                {
                    // REOPEN GUARD: ignore light-dismiss for a short window after opening â€”
                    // the same click that closed the dialog previously (or its trailing
                    // events) must not instantly re-close the freshly opened dialog
                    // (user: group opens once, then never again).
                    _dialogOpenedAt = DateTime.Now;

                    // LIGHT-DISMISS FIX (user: clicking outside the group dialog must close it).
                    // The old approach searched the main visual tree for the ContentDialog
                    // template parts "LayoutRoot"/"BackgroundElement" â€” but a shown ContentDialog
                    // lives in a SEPARATE popup layer, so those lookups returned null and the
                    // hook silently did nothing. Instead, hook Tapped on the XamlRoot content and
                    // hit-test: if no descendant of THIS dialog contains the tap point, close.
                    UIElement root = GroupDialog.XamlRoot?.Content as UIElement;

                    // CRITICAL FIX: FindDescendantByName(root, "LayoutRoot") was returning the
                    // MAIN WINDOW's search AutoSuggestBox's inner LayoutRoot (log-proven:
                    // PARENT-OF-LAYOUTROOT type=AutoSuggestBox) â€” NOT the dialog template part!
                    // The dialog lives in its own popup layer; walk from the ContentDialog
                    // instance itself.
                    // Walk from the dialog instance's own visual tree: find the ContentDialog
                    // element under root first (its x:Name is "GroupDialog"), then search
                    // inside it for the template part.
                    var dialogElement = FindDescendantByName(root as DependencyObject, "GroupDialog");

                    // Smooth open animation (user request #3): fade of the card.
                    FrameworkElement card = FindDescendantByName(root as DependencyObject, "BackgroundElement")
                        ?? GroupDialogContent;
                    if (card != null)
                    {
                        _groupDialogCard = card; // geometry source for light-dismiss hit-testing

                        // GEOMETRY SOURCE (user: right/bottom card clicks closed the dialog):
                        // searching the whole tree BY NAME found a wrong/zero-sized instance of
                        // BackgroundElement. The reliable one is the ANCESTOR of our own
                        // content: walk UP from GroupDialogContent until the template's
                        // BackgroundElement is reached â€” that instance is guaranteed to be the
                        // visible card that hosts this dialog's content.
                        try
                        {
                            Microsoft.UI.Xaml.DependencyObject walker = GroupDialogContent;
                            while (walker != null)
                            {
                                if (walker is FrameworkElement fe && fe.Name == "BackgroundElement")
                                {
                                    _visibleCardElement = fe;
                                    break;
                                }
                                walker = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(walker);
                            }
                        }
                        catch { }

                        // GEOMETRY PREFERENCE (user: group dialog closed by itself after clicking
                        // an item): the ancestor-walked BackgroundElement is the authoritative
                        // FULL-card geometry. Prefer it for light-dismiss hit-testing over the
                        // name-searched instance (which can be a wrong/zero-sized node) â€” the
                        // watchdog must never measure the smaller GroupDialogContent, or the
                        // card's own padding/command-space strips read as "outside".
                        if (_visibleCardElement != null)
                        {
                            _groupDialogCard = _visibleCardElement;
                        }

                        // CLICK-OUTSIDE-TO-CLOSE: start the Win32 physical-input poller â€” the
                        // only channel that works (XAML PointerPressed/Tapped from the dialog's
                        // popup layer never reach any hookable ancestor; session-log proven).
                        StartOutsideClickWatchdog();

                        // Make the card a focus target so clicking outside the name TextBox can
                        // blur it (caret removal â€” user request).
                        try { card.IsTabStop = true; } catch { }

                        // BLUR HOOK ON THE CARD CONTENT (caret fix â€” user: clicking outside the
                        // name box left the caret blinking): the blur handler used to be attached
                        // to the name-searched BackgroundElement instance â€” which is the WRONG
                        // (zero-hit-test) node, so in-card presses never reached it. Attach to
                        // GroupDialogContent instead: it is our own element and EVERY in-card
                        // press bubbles through it.
                        GroupDialogContent.RemoveHandler(
                            Microsoft.UI.Xaml.UIElement.PointerPressedEvent,
                            Card_PointerPressed_Blur_Handler);
                        GroupDialogContent.AddHandler(
                            Microsoft.UI.Xaml.UIElement.PointerPressedEvent,
                            Card_PointerPressed_Blur_Handler,
                            handledEventsToo: true);
                        AnimateGroupDialogOpen(_visibleCardElement ?? card);

                        // DYNAMIC CLOSE BUTTON (user request #3 — "حالت پویا"): wire the
                        // breathing-halo dynamic state on the Close button. The XAML template
                        // brushes handle the colour shifts (hover/press), the halo adds visible
                        // MOTION that survives the button's visual-state resets.
                        try
                        {
                            if (FindDescendantByName(GroupDialog, "CloseButton") is Button closeBtn)
                            {
                                WireCloseButtonDynamicState(closeBtn);
                            }
                        }
                        catch { }

                    }

                    // CARET FIX (user report): the name TextBox must NOT show a blinking caret
                    // until the user actually clicks into it (same behaviour as the search box).
                    // Focusing ItemsGridView (behind the dialog) never worked â€” focus stayed on
                    // the TextBox. Use the proven disable/re-enable trick instead.
                    var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                    dq?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                    {
                        try
                        {
                            if (GroupDialog.Visibility == Visibility.Visible)
                            {
                                GroupDialogTitleTextBox.IsEnabled = false;
                                dq?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                                {
                                    try { GroupDialogTitleTextBox.IsEnabled = true; } catch { }
                                });
                            }
                        }
                        catch { }
                    });
                }
                catch
                {
                    // If the template layout differs, silently ignore; the dialog still works.
                }
            };
        }

        // AddHandler-compatible delegate field (stable reference so RemoveHandler works).
        private Microsoft.UI.Xaml.Input.PointerEventHandler _layoutRootPointerPressedHandler;

        private Microsoft.UI.Xaml.Input.PointerEventHandler LayoutRoot_PointerPressedHandler =>
            _layoutRootPointerPressedHandler ??= LayoutRoot_PointerPressed;

        // CLICK-OUTSIDE-TO-CLOSE: stable delegate + element reference so the handler can be
        // removed before re-adding on every dialog open (no stacking).
        private Microsoft.UI.Xaml.Input.TappedEventHandler _windowRootTappedHandler;

        private Microsoft.UI.Xaml.Input.TappedEventHandler WindowRoot_Tapped_LightDismissHandler =>
            _windowRootTappedHandler ??= WindowRoot_Tapped_LightDismiss;

        /// <summary>
        /// CLICK-OUTSIDE-TO-CLOSE (user spec): Tapped at the window root â€” the only event that
        /// (per session logs) escapes the dialog's popup layer. Decides from the LIVE bounds of
        /// the real dialog card (BackgroundElement): tap inside â†’ do nothing (dialog stays
        /// open, buttons/TextBox/GridView keep working); tap outside â†’ close the dialog once.
        /// </summary>
        private void WindowRoot_Tapped_LightDismiss(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            try
            {
                // Only while the dialog is actually shown (inert while closed).
                if (!_dialogActuallyOpen)
                {
                    return;
                }

                var card = _groupDialogCard;
                if (card == null)
                {
                    return;
                }

                // REOPEN GUARD: ignore taps in the first moment after opening â€” the trailing
                // click of the double-click that OPENED the dialog must not instantly close it.
                if ((DateTime.Now - _dialogOpenedAt).TotalMilliseconds < 300)
                {
                    return;
                }

                // POPUP-CLICK GRACE (user: About/menu clicks inside the dialog closed it):
                // a tile menu item was clicked moments ago â€” that tap landed on a popup, not
                // on the backdrop. Never treat it as an outside tap.
                if (DateTime.Now < _suppressOutsideClickUntil)
                {
                    return;
                }

                // Tap position relative to the card's live bounds. Negative coordinates or
                // coordinates beyond ActualWidth/ActualHeight mean the tap landed on the dimmed
                // backdrop OUTSIDE the card.
                Windows.Foundation.Point pt = e.GetPosition(card);
                bool insideCard = pt.X >= 0 && pt.Y >= 0
                    && pt.X <= card.ActualWidth && pt.Y <= card.ActualHeight;

                if (insideCard)
                {
                    // Inside BackgroundElement â†’ dialog stays open. In-card blur/caret handling
                    // is done by the existing card handlers.
                    return;
                }

                // TAP-ON-POPUP EXEMPTION (user: right-clicking an item inside the group put the
                // context menu (and its About entry) OUTSIDE the card bounds, and clicking
                // About closed the whole group dialog): a tap that landed on an open POPUP is
                // NOT a dismiss click. Every flyout/context-menu/popup (the tile context menu,
                // the About popup, ...) except the dialog's OWN popup counts as "inside".
                try
                {
                    Popup ownPopup = FindDialogOwnPopup();
                    var openPopups = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(this.XamlRoot);
                    foreach (Popup popup in openPopups)
                    {
                        if (ReferenceEquals(popup, ownPopup)) continue;
                        if (popup.Child is FrameworkElement popupChild)
                        {
                            Windows.Foundation.Point rel = e.GetPosition(popupChild);
                            if (rel.X >= 0 && rel.Y >= 0 &&
                                rel.X <= popupChild.ActualWidth && rel.Y <= popupChild.ActualHeight)
                            {
                                return; // tap landed on a foreign popup â†’ keep the dialog open
                            }
                        }
                    }
                }
                catch { }

                // OUTSIDE the card â†’ close immediately, exactly once (Visibility guard prevents
                // a second Hide while the closing animation runs).
                var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                dq?.TryEnqueue(() =>
                {
                    try
                    {
                        if (GroupDialog.Visibility == Visibility.Visible)
                        {
                            GroupDialog.Hide();
                        }
                    }
                    catch { }
                });
            }
            catch { }
        }

        // (The older Root_Tapped_LightDismiss hit-test variant was dead code â€” nothing ever
        // subscribed it â€” and was removed 2026-08-30.)

        /// <summary>
        /// Finds the popup that currently HOSTS the ContentDialog (when shown, the dialog is
        /// reparented into its own popup layer). Used by the light-dismiss exemption so taps
        /// on OTHER popups (context menus, the About popup) never close the dialog.
        /// </summary>
        private Popup FindDialogOwnPopup()
        {
            try
            {
                Microsoft.UI.Xaml.DependencyObject walker = GroupDialog;
                while (walker != null)
                {
                    walker = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(walker);
                    if (walker is Popup popup)
                    {
                        return popup;
                    }
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Content grid of the group dialog card â€” exposed so hosted tiles can keep their
        /// context menu INSIDE the dialog card bounds (see GridViewTile.BuildFlyoutShowOptions).
        /// </summary>
        internal Grid DialogCardContent => GroupDialogContent;

        /// <summary>
        /// Blur handler hooked DIRECTLY on the dialog content: clicking anywhere inside the
        /// dialog card that is not the name TextBox removes its caret. Lives on the popup-side
        /// element because routed events from dialog internals never reach window-root.
        /// </summary>
        private void DialogContent_Tapped_Blur(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            try
            {
                var pt = e.GetPosition(null);

                // HIT-TEST-BASED CARD DETECTION v2: 'Root' is always first in the enumeration,
                // so instead of the top name, check whether ANY hit element is a descendant of
                // GroupDialogContent (the card subtree). Outside-card taps only hit Root/LayoutRoot.
                bool insideCard = false;
                var hitList = Microsoft.UI.Xaml.Media.VisualTreeHelper.FindElementsInHostCoordinates(
                    pt, null);
                foreach (var el in hitList)
                {
                    if (el == GroupDialogContent)
                    {
                        insideCard = true;
                        break;
                    }
                    // Walk up: is this element inside the card's subtree?
                    var parent = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(el);
                    while (parent != null)
                    {
                        if (parent == GroupDialogContent)
                        {
                            insideCard = true;
                            break;
                        }
                        parent = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(parent);
                    }
                    if (insideCard) break;
                }

                if (!insideCard)
                {
                    // HATCHED AREA â†’ same as pressing Close.
                    var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                    dq?.TryEnqueue(() =>
                    {
                        try { if (GroupDialog.Visibility == Visibility.Visible) GroupDialog.Hide(); } catch { }
                    });
                    return;
                }

                // If the tap landed on the name TextBox itself, keep focus (user clicked INTO it).
                var hit = Microsoft.UI.Xaml.Media.VisualTreeHelper.FindElementsInHostCoordinates(
                    pt, GroupDialogContent);
                foreach (var el in hit)
                {
                    if (el == GroupDialogTitleTextBox)
                    {
                        return; // clicked into the box â€” caret should stay
                    }
                }

                // Disable/re-enable clears the WinUI TextBox caret reliably.
                GroupDialogTitleTextBox.IsEnabled = false;
                var blurDq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                blurDq?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    try { GroupDialogTitleTextBox.IsEnabled = true; } catch { }
                });
            }
            catch { }
        }

        // Stable delegate so the blur hook can be RemoveHandler'd before re-adding (no stacking).
        private Microsoft.UI.Xaml.Input.PointerEventHandler _cardPointerPressedBlurHandler;
        private Microsoft.UI.Xaml.Input.PointerEventHandler Card_PointerPressed_Blur_Handler =>
            _cardPointerPressedBlurHandler ??= Card_PointerPressed_Blur;

        /// <summary>
        /// PointerPressed on the dialog card content (GroupDialogContent). Fires for every
        /// in-card click. If the press is not on the name TextBox, blur it (caret removal).
        /// </summary>
        private void Card_PointerPressed_Blur(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                // Where did the press land? Coordinates relative to OUR content grid â€” the same
                // element the handler is attached to, so the transform is always valid (the old
                // code transformed against the wrong BackgroundElement instance).
                var pt = e.GetCurrentPoint(GroupDialogContent).Position;
                bool inCardContent = pt.X >= 0 && pt.Y >= 0
                    && pt.X <= GroupDialogContent.ActualWidth
                    && pt.Y <= GroupDialogContent.ActualHeight;
                if (!inCardContent)
                {
                    return; // press on the backdrop â€” light-dismiss handles it, not the blur
                }

                // Blur unless the press was exactly on the name TextBox (hit-test its bounds).
                var tbRect = GroupDialogTitleTextBox.TransformToVisual(GroupDialogContent)
                    .TransformPoint(new Windows.Foundation.Point(0, 0));
                bool pressOnName = pt.X >= tbRect.X && pt.X <= tbRect.X + GroupDialogTitleTextBox.ActualWidth
                    && pt.Y >= tbRect.Y && pt.Y <= tbRect.Y + GroupDialogTitleTextBox.ActualHeight;
                if (pressOnName)
                {
                    return; // user clicked INTO the box â€” caret should appear
                }

                // Disable/re-enable clears the WinUI TextBox caret reliably.
                GroupDialogTitleTextBox.IsEnabled = false;
                var blurDq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                blurDq?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    try { GroupDialogTitleTextBox.IsEnabled = true; } catch { }
                });
            }
            catch { }
        }

        private void Root_PointerPressed_LightDismiss(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                if (GroupDialog.Visibility != Visibility.Visible)
                {
                    return;
                }
                // REOPEN GUARD: ignore presses within 500ms of the dialog opening.
                if ((DateTime.Now - _dialogOpenedAt).TotalMilliseconds < 500)
                {
                    return;
                }
                Windows.Foundation.Point pt = e.GetCurrentPoint(null).Position;
                if (!TapIsInsideGroupDialog(pt))
                {
                    // Defer Hide; only hide if the dialog has been open â‰¥500ms (a stale enqueued
                    // Hide must never kill a freshly reopened dialog).
                    var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                    dq?.TryEnqueue(() =>
                    {
                        try
                        {
                            if (GroupDialog.Visibility == Visibility.Visible &&
                                (DateTime.Now - _dialogOpenedAt).TotalMilliseconds >= 500)
                            {
                                GroupDialog.Hide();
                            }
                        }
                        catch { }
                    });
                }
                else
                {
                    // Click INSIDE the card but NOT into the name box: blur the name TextBox so
                    // its caret stops blinking (same behaviour as the search box).
                    // BLUR FIX v3 (user: caret kept blinking after clicking outside the name box):
                    // The only 100%-reliable way to clear a WinUI TextBox caret is to disable
                    // it, let the focus manager react, then re-enable â€” all in one tick proved
                    // too fast, so the re-enable is deferred.
                    try
                    {
                        GroupDialogTitleTextBox.IsEnabled = false;
                        var blurDq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                        blurDq?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                        {
                            try { GroupDialogTitleTextBox.IsEnabled = true; } catch { }
                        });
                    }
                    catch { }
                }
            }
            catch { }
        }

        /// <summary>
        /// True when the window-space point falls within the open group dialog's card.
        /// Uses the card's TRANSFORMED RECT (geometry), not element hit-testing â€” hit-testing
        /// proved unreliable across the ContentDialog popup layer (user's reopen bug).
        /// </summary>
        private bool TapIsInsideGroupDialog(Windows.Foundation.Point windowPoint)
        {
            try
            {
                // CARD-RECT FIX (user: outside clicks never closed the dialog): _groupDialogCard
                // is BackgroundElement, which the Max-width overrides stretch across the WHOLE
                // window â€” so every point tested "inside" and light-dismiss never fired. The
                // VISIBLE card is GroupDialogContent (80% x 60% of the window, centered).
                double cardW = GroupDialogContent.Width;
                double cardH = GroupDialogContent.Height;
                if (cardW <= 0 || cardH <= 0)
                {
                    return true; // no geometry yet â€” do not close on a guess
                }
                var winSz = GroupDialog.XamlRoot.Size;
                var topLeft = new Windows.Foundation.Point(
                    (winSz.Width - cardW) / 2.0,
                    (winSz.Height - cardH) / 2.0);

                return windowPoint.X >= topLeft.X - 8
                    && windowPoint.X <= topLeft.X + cardW + 8
                    && windowPoint.Y >= topLeft.Y - 8
                    && windowPoint.Y <= topLeft.Y + cardH + 8;
            }
            catch
            {
                return true; // On any doubt, do NOT close (safer than losing user input).
            }
        }

        private void LayoutRoot_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                if (_groupDialogCard == null)
                {
                    return; // Tapped handler covers the null-card case.
                }

                Windows.Foundation.Point pressPoint = e.GetCurrentPoint(_groupDialogCard).Position;
                bool insideCard = pressPoint.X >= 0 && pressPoint.Y >= 0
                    && pressPoint.X <= _groupDialogCard.ActualWidth
                    && pressPoint.Y <= _groupDialogCard.ActualHeight;

                if (!insideCard)
                {
                    GroupDialog.Hide();
                }
                else
                {
                    // Click INSIDE the card but NOT into the name box: drop focus from it so its
                    // caret stops blinking (user: clicking outside the name box must unfocus it,
                    // like the search box). We hit-test to see whether the press landed on the
                    // name box itself; if not, move focus to the dialog (its Close button), which
                    // reliably clears the TextBox caret. Clicking back into the box refocuses it.
                    Windows.Foundation.Point pt = e.GetCurrentPoint(null).Position;
                    var hit = Microsoft.UI.Xaml.Media.VisualTreeHelper.FindElementsInHostCoordinates(pt, GroupDialog.XamlRoot.Content as UIElement);
                    bool hitNameBox = false;
                    foreach (var el in hit)
                    {
                        if (el == GroupDialogTitleTextBox)
                        {
                            hitNameBox = true;
                            break;
                        }
                    }
                    if (!hitNameBox)
                    {
                        try { GroupDialog.Focus(FocusState.Programmatic); } catch { }
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// FOLDER OPEN — the card EXPANDS out of the folder it was clicked on.
        ///
        /// The previous implementation was a bare 110 ms opacity fade applied to the WRONG
        /// element (a tree search under <c>XamlRoot.Content</c>, which is the main window, not
        /// the dialog's popup layer), so the frame, its background and the Close button popped
        /// in with no animation at all while only the tiles faded.
        ///
        /// This version is a proper FLIP: the visible card is placed exactly over the source
        /// card (same centre, scaled to its size) and then grows into its final geometry while
        /// fading in. It is a pure RenderTransform, so no layout is measured mid-animation.
        /// </summary>
        private void AnimateGroupDialogOpen(FrameworkElement card)
        {
            try
            {
                if (card == null) return;

                // Clear any leftover transform/opacity from a previous open.
                card.RenderTransform = null;
                card.Opacity = 0;

                if (!Classes.Motion.AnimationsEnabled)
                {
                    card.Opacity = 1;
                    return;
                }

                Windows.Foundation.Rect src = _dialogOpenSourceRect;
                Windows.Foundation.Rect dst = ElementRectInWindow(card);
                double dw = Math.Max(1, dst.Width);
                double dh = Math.Max(1, dst.Height);

                bool haveSource = src.Width > 8 && src.Height > 8 && dst.Width > 8 && dst.Height > 8;
                double sx = haveSource ? Math.Clamp(src.Width / dw, 0.18, 1.0) : 0.86;
                double sy = haveSource ? Math.Clamp(src.Height / dh, 0.18, 1.0) : 0.86;
                double cx = haveSource ? (src.X + (src.Width / 2.0)) - (dst.X + (dw / 2.0)) : 0;
                double cy = haveSource ? (src.Y + (src.Height / 2.0)) - (dst.Y + (dh / 2.0)) : 0;

                var transform = new CompositeTransform
                {
                    CenterX = dw / 2.0,
                    CenterY = dh / 2.0,
                    ScaleX = sx,
                    ScaleY = sy,
                    TranslateX = cx,
                    TranslateY = cy,
                };
                card.RenderTransform = transform;
                Classes.DiagnosticsLog.Write("dialog open flip scale=" + sx.ToString("0.00") + " from=" + (int)cx + "," + (int)cy);

                var sb = new Storyboard();
                EasingFunctionBase ease = new CubicEase { EasingMode = EasingMode.EaseOut };

                void Add(string path, double from, double to, int ms, EasingFunctionBase easing = null)
                {
                    var anim = new DoubleAnimation
                    {
                        From = from,
                        To = to,
                        Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
                        EasingFunction = easing ?? ease,
                    };
                    Storyboard.SetTarget(anim, transform);
                    Storyboard.SetTargetProperty(anim, path);
                    sb.Children.Add(anim);
                }

                Add("ScaleX", sx, 1.0, Classes.Motion.SurfaceMs, new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.08 });
                Add("ScaleY", sy, 1.0, Classes.Motion.SurfaceMs, new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.08 });
                Add("TranslateX", cx, 0.0, Classes.Motion.SurfaceMs);
                Add("TranslateY", cy, 0.0, Classes.Motion.SurfaceMs);

                var fade = new DoubleAnimation
                {
                    From = 0,
                    To = 1,
                    Duration = new Duration(TimeSpan.FromMilliseconds(Classes.Motion.QuickMs)),
                    EasingFunction = ease,
                };
                Storyboard.SetTarget(fade, card);
                Storyboard.SetTargetProperty(fade, "Opacity");
                sb.Children.Add(fade);

                sb.Completed += (_, _) =>
                {
                    // Hand the card back to layout with its final geometry.
                    try
                    {
                        card.RenderTransform = null;
                        card.Opacity = 1;
                    }
                    catch { }
                };
                sb.Begin();
            }
            catch
            {
                try { card.Opacity = 1; } catch { }
            }
        }

        /// <summary>
        /// FOLDER CLOSE — the exact reverse of the open FLIP: the card shrinks back into the
        /// folder it came from and fades. Runs under a ContentDialog closing deferral so the
        /// dialog is not torn down mid-animation.
        /// </summary>
        private async System.Threading.Tasks.Task AnimateGroupDialogCloseAsync()
        {
            if (!Classes.Motion.AnimationsEnabled) return;
            FrameworkElement card = _visibleCardElement ?? _groupDialogCard ?? GroupDialogContent;
            if (card == null) return;

            try
            {
                Windows.Foundation.Rect src = _dialogOpenSourceRect;
                Windows.Foundation.Rect dst = ElementRectInWindow(card);
                double dw = Math.Max(1, dst.Width);
                double dh = Math.Max(1, dst.Height);
                bool haveSource = src.Width > 8 && src.Height > 8 && dst.Width > 8 && dst.Height > 8;
                if (!haveSource) return;

                double sx = Math.Clamp(src.Width / dw, 0.18, 1.0);
                double sy = Math.Clamp(src.Height / dh, 0.18, 1.0);
                double cx = (src.X + (src.Width / 2.0)) - (dst.X + (dw / 2.0));
                double cy = (src.Y + (src.Height / 2.0)) - (dst.Y + (dh / 2.0));

                var transform = new CompositeTransform
                {
                    CenterX = dw / 2.0,
                    CenterY = dh / 2.0,
                    ScaleX = 1.0,
                    ScaleY = 1.0,
                };
                card.RenderTransform = transform;

                var sb = new Storyboard();
                EasingFunctionBase ease = new CubicEase { EasingMode = EasingMode.EaseIn };
                void Add(string path, double from, double to, int ms)
                {
                    var anim = new DoubleAnimation
                    {
                        From = from,
                        To = to,
                        Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
                        EasingFunction = ease,
                    };
                    Storyboard.SetTarget(anim, transform);
                    Storyboard.SetTargetProperty(anim, path);
                    sb.Children.Add(anim);
                }

                Add("ScaleX", 1.0, sx, Classes.Motion.QuickMs + 60);
                Add("ScaleY", 1.0, sy, Classes.Motion.QuickMs + 60);
                Add("TranslateX", 0.0, cx, Classes.Motion.QuickMs + 60);
                Add("TranslateY", 0.0, cy, Classes.Motion.QuickMs + 60);

                var fade = new DoubleAnimation
                {
                    From = card.Opacity,
                    To = 0,
                    Duration = new Duration(TimeSpan.FromMilliseconds(Classes.Motion.QuickMs)),
                    EasingFunction = ease,
                };
                Storyboard.SetTarget(fade, card);
                Storyboard.SetTargetProperty(fade, "Opacity");
                sb.Children.Add(fade);

                sb.Begin();
                await System.Threading.Tasks.Task.Delay(Classes.Motion.QuickMs + 80);
                Classes.DiagnosticsLog.Write("dialog close flip done");
            }
            catch { }
        }

        /// <summary>Window-space rect of an element (same space as the drag deck).</summary>
        private static Windows.Foundation.Rect ElementRectInWindow(FrameworkElement element)
        {
            try
            {
                Windows.Foundation.Point topLeft = element.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
                return new Windows.Foundation.Rect(topLeft.X, topLeft.Y,
                    Math.Max(0, element.ActualWidth), Math.Max(0, element.ActualHeight));
            }
            catch
            {
                return new Windows.Foundation.Rect(0, 0, 0, 0);
            }
        }

        private FrameworkElement _groupDialogCard;

        // FLIP source: the folder card's window rect at the moment the dialog was requested.
        private Windows.Foundation.Rect _dialogOpenSourceRect;

        // Re-entrancy guard for OpenGroupDialogAsync: a second open while the first is still
        // awaiting ShowAsync would throw and then collapse the live dialog.
        private bool _groupDialogOpening;

        // True once the close FLIP has run for the current dialog session.
        private bool _groupDialogCloseHandled;

        // Timestamp of the last dialog open â€” light-dismiss ignores events for 500ms after
        // opening so trailing clicks from the open gesture can't instantly re-close it.
        private DateTime _dialogOpenedAt = DateTime.MinValue;

        // Detachable handlers for the group dialog (leak fix â€” see OpenGroupDialogAsync).
        private Windows.Foundation.TypedEventHandler<ContentDialog, ContentDialogClosingEventArgs> _groupDialogClosing;
        private Windows.Foundation.TypedEventHandler<object, Microsoft.UI.Xaml.WindowSizeChangedEventArgs> _groupDialogResize;

        private void LayoutRoot_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            try
            {
                if (_groupDialogCard == null)
                {
                    GroupDialog.Hide();
                    return;
                }

                // Determine whether the tap landed inside the dialog card. If not, close.
                Windows.Foundation.Point tapPoint = e.GetPosition(_groupDialogCard);
                bool insideCard = tapPoint.X >= 0 && tapPoint.Y >= 0
                    && tapPoint.X <= _groupDialogCard.ActualWidth
                    && tapPoint.Y <= _groupDialogCard.ActualHeight;

                if (!insideCard)
                {
                    GroupDialog.Hide();
                }
            }
            catch
            {
                GroupDialog.Hide();
            }
        }

        /// <summary>
        /// Recursively searches the visual tree for a FrameworkElement with the given x:Name.
        /// </summary>
        private static FrameworkElement FindDescendantByName(DependencyObject root, string name)
        {
            if (root == null)
            {
                return null;
            }

            int count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
                if (child is FrameworkElement fe && fe.Name == name)
                {
                    return fe;
                }

                FrameworkElement result = FindDescendantByName(child, name);
                if (result != null)
                {
                    return result;
                }
            }

            return null;
        }

        // Only fires when the GroupDialog is open
        private string _committedGroupName = "";

        private void GroupDialogTitleTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            // UNDO GROUP RENAME: snapshot the PRE-rename state once per dialog session â€”
            // typing fires this handler on every keystroke, so push only when the title
            // box takes focus for the first time (see GroupDialogTitleTextBox_GotFocus).
            // Live-typing must NOT commit: DisplayText is the committed name, written only by
            // CommitGroupNameEdit. Writing it here made Escape and the empty-name revert
            // "restore" the already-mutated value, so a cancelled edit was persisted.
            try { GroupDialogNameDisplay.Text = GroupDialogTitleTextBox.Text; } catch { }
        }

        /// <summary>
        /// CLICK-TO-EDIT NAME (user request): tapping the group-name text swaps it for the
        /// edit box; committing (Enter / focus loss) swaps back to the text display.
        /// </summary>
        private void GroupDialogNameDisplay_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
        {
            EnterGroupNameEditMode();
        }

        private void EnterGroupNameEditMode()
        {
            try
            {
                // While editing, the dialog's DefaultButton (Close) must NOT swallow Enter —
                // otherwise pressing Enter commits the edit by closing the whole dialog.
                GroupDialog.DefaultButton = ContentDialogButton.None;
                _committedGroupName = DisplayText ?? "";
                GroupDialogTitleTextBox.Text = _committedGroupName;
                GroupDialogNameDisplay.Visibility = Visibility.Collapsed;
                GroupDialogTitleTextBox.Visibility = Visibility.Visible;

                // CLICK-OUTSIDE COMMITS (user: clicking the EMPTY area to the RIGHT of the
                // text box did not leave edit mode — the empty Grid space is not focusable,
                // so LostFocus never fired and the caret stayed). A pointer press anywhere
                // inside the dialog content that is NOT on the text box commits the edit.
                // Remove-before-Add guards against duplicate subscriptions across sessions.
                GroupDialogContent.PointerPressed -= DialogContent_PointerPressed_CommitRename;
                GroupDialogContent.PointerPressed += DialogContent_PointerPressed_CommitRename;

                // FIRST-CLICK CARET FIX (user: on the very first click the caret appeared
                // BELOW the box â€” later clicks were fine): the caret's position is computed
                // from the PRE-LAYOUT geometry when Focus runs immediately after the
                // visibility swap. Force a synchronous layout pass so the box sits at its
                // final position BEFORE it takes focus and shows the caret.
                this.UpdateLayout();
                GroupDialogTitleTextBox.Focus(FocusState.Programmatic);
                // USER REQUEST: no edit chrome, caret goes to the END of the current name so
                // the user can continue typing right away.
                GroupDialogTitleTextBox.Select(GroupDialogTitleTextBox.Text.Length, 0);
            }
            catch { }
        }

        /// <summary>
        /// CLICK-OUTSIDE COMMITS THE GROUP RENAME (user: clicking the empty area beside the
        /// name text box left the caret active). WinUI only moves focus to focusable
        /// elements, so pressing a non-focusable region kept the box focused and LostFocus
        /// never fired. This handler runs for ANY pointer press inside the dialog content:
        /// if the press is not ON the text box, the edit is committed.
        /// </summary>
        private void DialogContent_PointerPressed_CommitRename(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                if (GroupDialogTitleTextBox.Visibility != Visibility.Visible)
                {
                    return; // not editing — nothing to commit
                }
                // Is the pressed point inside the text box? If so, let the caret move.
                try
                {
                    Windows.Foundation.Point p = e.GetCurrentPoint(GroupDialogTitleTextBox).Position;
                    bool insideBox = p.X >= 0 && p.Y >= 0 &&
                        p.X <= GroupDialogTitleTextBox.ActualWidth &&
                        p.Y <= GroupDialogTitleTextBox.ActualHeight;
                    if (insideBox)
                    {
                        return;
                    }
                }
                catch { }
                // Outside the box → commit the edit.
                CommitGroupNameEdit();
            }
            catch { }
        }

        private void CommitGroupNameEdit()
        {
            try
            {
                // Detach the click-outside hook — the edit session is over.
                GroupDialogContent.PointerPressed -= DialogContent_PointerPressed_CommitRename;
                string newName = GroupDialogTitleTextBox.Text;
                if (string.IsNullOrWhiteSpace(newName))
                {
                    // Empty edit: revert to the name that was committed before the edit began.
                    GroupDialogTitleTextBox.Text = _committedGroupName ?? "";
                }
                else
                {
                    DisplayText = newName;
                    _committedGroupName = newName;
                }
                GroupDialogNameDisplay.Text = DisplayText ?? "";
                GroupDialogTitleTextBox.Visibility = Visibility.Collapsed;
                GroupDialogNameDisplay.Visibility = Visibility.Visible;
                GroupDialog.DefaultButton = ContentDialogButton.Close;
            }
            catch { }
        }

        private void GroupDialogTitleTextBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            try
            {
                if (e.Key == Windows.System.VirtualKey.Enter)
                {
                    CommitGroupNameEdit();
                    e.Handled = true;
                }
                else if (e.Key == Windows.System.VirtualKey.Escape)
                {
                    // Escape cancels the edit: restore the committed name.
                    GroupDialogTitleTextBox.Text = _committedGroupName ?? "";
                    CommitGroupNameEdit();
                    e.Handled = true;
                }
            }
            catch { }
        }

        private void GroupDialogTitleTextBox_LostFocusEdit(object sender, RoutedEventArgs e)
        {
            try
            {
                CommitGroupNameEdit();
            }
            catch { }
        }

        /// <summary>
        /// Pushes the undo snapshot for a group rename the first time the title box is
        /// edited in this dialog session (undo/redo feature).
        /// </summary>
        private void GroupDialogTitleTextBox_GotFocus(object sender, RoutedEventArgs e)
        {
            if (!_groupRenameUndoPushed)
            {
                _groupRenameUndoPushed = true;
                _ = App.MainWindow?.PushUndoSnapshotAsync();
            }
        }

        // Whether the undo snapshot for this dialog session's rename was already pushed.
        private bool _groupRenameUndoPushed;

        // Only fires when the GroupDialog is open
        private bool _syncingDialogItems;
        private void ItemsGridViewItems_VectorChanged(Windows.Foundation.Collections.IObservableVector<object> sender, Windows.Foundation.Collections.IVectorChangedEventArgs @event)
        {
            // RE-ENTRANCY GUARD (user: group items vanish / dialog won't reopen): while we
            // populate or clear the dialog grid, this handler would wipe and rebuild the
            // group's Items collection mid-operation â€” corrupting it (items=0 on next open).
            if (_syncingDialogItems)
            {
                return;
            }
            _syncingDialogItems = true;
            try
            {
                Items.Clear();
                foreach (GridViewTile gridViewTile in ItemsGridView.Items)
                {
                    Items.Add(gridViewTile);
                }
            }
            finally
            {
                _syncingDialogItems = false;
            }

            // CENTRING: item added/removed/reordered â€” recompute the centred block.
            CenterDialogItemsDeferred();
        }

        // SELECTION KEEPER (dialog): the multi-select batch of an in-dialog drag. After an
        // abandoned (no-op) drop, the whole selection is re-asserted so the checkmark
        // overlays stay on every dragged tile (mirrors MainWindow's _lastMultiDragBatch).
        private List<GridViewTile> _dialogLastMultiDragBatch;

        // ANIMATION REDESIGN: container slots captured in ItemsGridView_DragItemsStarting;
        // ReorderAnimator glides neighbours from these slots on the reorder completion.
        private Dictionary<object, Windows.Foundation.Point> _preReorderSlots;

        private void ItemsGridView_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
        {
            // UNDO GROUP REORDER: persist a pure reorder so it survives (and can be undone
            // after a restart). The PRE-reorder snapshot was pushed in DragItemsStarting.
            if (args.Items.Count > 0)
            {
                try { App.MainWindow?.SaveItems(); } catch { }
            }

            // Unhighlight all controls, just in case
            foreach (UserControl gridViewItem in ItemsGridView.Items)
            {
                if (gridViewItem is GridViewTile)
                {
                    GridViewTile gridViewTile = gridViewItem as GridViewTile;
                    gridViewTile.UnhighlightControl();
                }
            }

            // DRAG END — LANDING ANIMATION (drag & drop animation redesign): the shared deck
            // either flies home (cancelled with ESC / dropped outside) or puffs on release,
            // exactly like the main grid; the dimmed origins fade back in either way.
            try
            {
                if (App.MainWindow != null)
                {
                    if (args.DropResult == Windows.ApplicationModel.DataTransfer.DataPackageOperation.None)
                    {
                        App.MainWindow.ReturnDragVisual();
                    }
                    else
                    {
                        App.MainWindow.ReleaseDragVisual();
                    }
                    App.MainWindow.EndDragVisual();
                }
            }
            catch { }

            // ANIMATION REDESIGN: the neighbours glide into their final slots (composition
            // flight) and every dropped tile settles with a springy bounce. Excluding the
            // dropped tiles themselves — their deck already told that story.
            try
            {
                ReorderAnimator.PlayReorder(ItemsGridView, _preReorderSlots, args.Items);
                foreach (object draggedItem in args.Items)
                {
                    if (ItemsGridView.ContainerFromItem(draggedItem) is FrameworkElement settledContainer)
                    {
                        ReorderAnimator.SettleFromDrag(settledContainer);
                    }
                }
            }
            catch { }
            _preReorderSlots = null;

            // SELECTION KEEPER (user request: abandoning a multi-drag in place must keep
            // ALL selected tiles selected): re-assert the remembered batch — every tile is
            // still in this dialog's grid after a no-op drop, so re-select them all.
            if (_dialogLastMultiDragBatch != null)
            {
                try
                {
                    foreach (GridViewTile tile in _dialogLastMultiDragBatch)
                    {
                        if (ItemsGridView.Items.Contains(tile) && !ItemsGridView.SelectedItems.Contains(tile))
                        {
                            ItemsGridView.SelectedItems.Add(tile);
                        }
                    }
                }
                catch { }
            }
            _dialogLastMultiDragBatch = null;
        }

        /// <summary>
        /// UNDO GROUP REORDER: capture the PRE-reorder order (undo/redo feature). A pure
        /// drag-reorder inside the group dialog rewrites the grid before DragItemsCompleted
        /// fires, so the only place to snapshot the old order is here.
        /// DRAG CUE (split): single tile → dimmed to 0.7 (WinUI 3 has no DragUI handle
        /// on DragItemsStartingEventArgs, so the dim is our visual cue); multi-tile
        /// batch → the stacked MultiDragStack bitmap with origins at 0.7.
        /// </summary>
        private void ItemsGridView_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
        {
            _ = App.MainWindow?.PushUndoSnapshotAsync();

            // ANIMATION REDESIGN: snapshot the slots before the drag can move anything so
            // the completion flight (ReorderAnimator.PlayReorder) has a source to glide from.
            _preReorderSlots = ReorderAnimator.CaptureSlots(ItemsGridView);

            // LIFT BEAT: the grabbed tile's container springs up slightly while its deck
            // copy flies under the pointer.
            try
            {
                if (e.Items.Count > 0 && ItemsGridView.ContainerFromItem(e.Items[0]) is FrameworkElement liftContainer)
                {
                    ReorderAnimator.LiftForDrag(liftContainer);
                }
            }
            catch { }

            // MULTI-SELECT DECK (user request: multi-select drags INSIDE the group dialog
            // get the same fanned-deck fly-in animation as the main window). Resolve the
            // batch BEFORE capture: in Multiple selection mode with more than one item
            // selected, dragging any tile carries ALL selected tiles.
            bool multiSelectActive = ItemsGridView.SelectionMode == ListViewSelectionMode.Multiple;
            List<object> sourceItems = new List<object>();
            if (multiSelectActive && ItemsGridView.SelectedItems.Count > 1)
            {
                sourceItems.AddRange(ItemsGridView.SelectedItems.Cast<object>());
            }
            else
            {
                sourceItems.AddRange(e.Items.Cast<object>());
            }

            // Resolve the pure-tile batch (deduplicated, grabbed tile first).
            List<FrameworkElement> deckItems = new List<FrameworkElement>();
            if (e.Items.Count > 0 && e.Items[0] is GridViewTile grabbedTile)
            {
                deckItems.Add(grabbedTile);
            }
            foreach (object draggedItem in sourceItems)
            {
                if (draggedItem is GridViewTile tile && !deckItems.Contains(tile))
                {
                    deckItems.Add(tile);
                }
            }

            // DRAG DECK (drag & drop animation redesign): the SAME animated deck as the main
            // grid — a single tile and a whole batch alike (pick-up, tilt, fan-out, landing).
            // MainWindow owns the layer (a Popup rendered above this dialog as well) and the
            // deck works from window-space rects, so tiles inside the dialog land correctly.
            // The DROP RULES of this dialog are untouched.
            try
            {
                if (deckItems.Count > 1)
                {
                    // SELECTION KEEPER: remember the batch so an abandoned (no-op) drop
                    // re-selects every tile (see ItemsGridView_DragItemsCompleted).
                    _dialogLastMultiDragBatch = new List<GridViewTile>();
                    foreach (FrameworkElement deckItem in deckItems)
                    {
                        if (deckItem is GridViewTile t)
                        {
                            _dialogLastMultiDragBatch.Add(t);
                        }
                    }
                }

                if (deckItems.Count > 0 && App.MainWindow != null)
                {
                    _ = App.MainWindow.BeginDragVisualAsync(deckItems, deckItems.Count);
                }
            }
            catch { }
        }

        // NOTE: the in-dialog drag visual state now lives in MainWindow.DragDrop.cs (the shared
        // animated deck). The rasterised dialog bitmap (_dialogMultiDragBitmap) and the simple
        // dim list (_dialogDragDimmedItems) were removed with the animation redesign.

        // ADD ITEMS INTO THE GROUP (Issue #33 feature 2)

        /// <summary>
        /// Adds a tile to this group from the CUSTOM drag gesture (MainWindow's low-level mouse
        /// hook path, which has no DragEventArgs to reuse). Mirrors the old drop handler: the
        /// tile is associated, the open dialog is mirrored and the counts/persistence run once.
        /// </summary>
        public void AddTilesFromDrag(GridViewTile tile)
        {
            try
            {
                if (tile == null || ReferenceEquals(tile.GroupParent, this)) return;
                AddTileToGroup(tile);
                AddTileToGroupMirror(tile);
            }
            catch { }
        }

        /// <summary>
        /// Adds a GridViewTile into this group, wiring it up and refreshing the open dialog's GridView.
        /// </summary>
        private void AddTileToGroup(GridViewTile tile)
        {
            // Allow undoing the addition (undo/redo feature). Coalesce multi-adds into one
            // snapshot; fire-and-forget so callers that loop stay unaffected.
            App.MainWindow?.BeginUndoCoalescing();
            _ = App.MainWindow?.PushUndoSnapshotAsync();

            tile.Size = Size;
            tile.AssociateGroup(this);
            // Hover halo follows the group corner radius (user request)
            tile.SetHoverHaloRadius(UserSettingsClass.GroupCornerRadius);
            Items.Add(tile);

            // If the dialog is open, mirror the change into its ItemsGridView
            if (ItemsGridView != null && ItemsGridView.Items.Contains(tile) == false)
            {
                ItemsGridView.Items.Add(tile);
                // Push the dialog's CURRENT multi-select state into the new tile so it
                // immediately shows/hides its checkbox overlay like its siblings.
                try
                {
                    tile.SetMultiSelectMode(ItemsGridView.SelectionMode == ListViewSelectionMode.Multiple);
                }
                catch { }
            }

            // A tile added while the dialog is open must get the dialog sizing immediately.
            if (_dialogActuallyOpen)
            {
                try { ApplyDialogItemLayout(); } catch { }
            }

            // Keep MainWindow's item/group counts in sync
            App.MainWindow?.UpdateItemCounts();
            App.MainWindow?.SaveItems();
        }

        /// <summary>
        /// OPEN-DIALOG MIRROR: call after externally adding an ALREADY-ASSOCIATED tile to
        /// this group's Items collection (e.g. MainWindow's drop-onto-group flow). If this
        /// group's dialog is currently open, the tile is mirrored into the dialog's
        /// ItemsGridView so the user sees it appear immediately; if the dialog is closed this
        /// is a safe no-op (the dialog repopulates from Items when it opens).
        /// </summary>
        public void AddTileToGroupMirror(GridViewTile tile)
        {
            try
            {
                if (tile == null || ItemsGridView == null || !_dialogActuallyOpen)
                {
                    return;
                }
                if (ItemsGridView.Items.Contains(tile))
                {
                    return;
                }
                ItemsGridView.Items.Add(tile);
                // Push the dialog's CURRENT multi-select state into the tile so it shows
                // (or hides) its checkbox overlay like its siblings.
                try
                {
                    tile.SetMultiSelectMode(ItemsGridView.SelectionMode == ListViewSelectionMode.Multiple);
                }
                catch { }
                try { ApplyDialogItemLayout(); } catch { }
            }
            catch { }
        }

        /// <summary>
        /// Shows an ADD dialog from inside the open group dialog. Only one ContentDialog may be
        /// shown per XamlRoot, so the group dialog is hidden and fully closed first, the sub
        /// dialog is shown, and the group dialog is reopened afterwards. Without this the second
        /// ShowAsync threw (inside an async void handler, so it vanished) and the button did
        /// nothing.
        /// </summary>
        private async Task<ContentDialogResult> ShowSubDialogFromGroupAsync(ContentDialog subDialog)
        {
            try { GroupDialog.Hide(); } catch { }
            try { await WaitForGroupDialogClosedAsync(); } catch { }
            ContentDialogResult result = ContentDialogResult.None;
            try
            {
                subDialog.XamlRoot = this.XamlRoot;
                result = await subDialog.ShowAsync();
            }
            catch { result = ContentDialogResult.None; }
            // Reopen the group dialog: the user was inside the group.
            try { _ = OpenGroupDialogAsync(); } catch { }
            return result;
        }

        private async void AddFileToGroup_Click(object sender, RoutedEventArgs e)
        {
            AddFileDialog addFileDialog = new AddFileDialog();

            ContentDialogResult result = await ShowSubDialogFromGroupAsync(addFileDialog);
            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            foreach (AddFileDialogListViewItem fileItem in addFileDialog.AddedFiles)
            {
                GridViewTile tile = new GridViewTile();
                tile.ExecutingPath = fileItem.ExecutingPath;
                tile.ExecutingArguments = fileItem.ExecutingArguments;
                tile.DisplayText = fileItem.DisplayText;
                tile.ImageSource = fileItem.FileIcon;
                AddTileToGroup(tile);
            }
        }

        private async void AddFolderToGroup_Click(object sender, RoutedEventArgs e)
        {
            AddFolderDialog addFolderDialog = new AddFolderDialog();

            ContentDialogResult result = await ShowSubDialogFromGroupAsync(addFolderDialog);
            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            foreach (AddFolderDialogListViewItem folderItem in addFolderDialog.AddedFolders)
            {
                // Only support shortcut folders inside groups (linked folders are managed at top level)
                GridViewTile tile = new GridViewTile();
                tile.ExecutingPath = folderItem.ExecutingPath;
                tile.ExecutingArguments = "";
                tile.DisplayText = folderItem.DisplayText;
                tile.ImageSource = folderItem.FolderIcon;
                AddTileToGroup(tile);
            }
        }

        private async void AddWebsiteToGroup_Click(object sender, RoutedEventArgs e)
        {
            AddWebsiteDialog addWebsiteDialog = new AddWebsiteDialog();

            ContentDialogResult result = await ShowSubDialogFromGroupAsync(addWebsiteDialog);
            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            BitmapImage websiteIcon = IconHelpers.GetWebsiteIcon(addWebsiteDialog.InputWebsiteUrl);
            GridViewTile tile = new GridViewTile();
            tile.ExecutingPath = addWebsiteDialog.InputWebsiteUrl;
            tile.ExecutingArguments = "";
            tile.DisplayText = addWebsiteDialog.InputWebsiteUrl;
            tile.ImageSource = websiteIcon;
            AddTileToGroup(tile);
        }

        // MULTI-SELECT + BATCH REMOVE WITHIN THE GROUP (Issue #33 feature 2)

        // Feature 1: Ctrl/Shift+click multi-select INSIDE the group dialog.
        private int _dialogMultiSelectAnchorIndex = -1;

        /// <summary>
        /// Records the dialog grid's multi-select anchor (feature 1).
        /// </summary>
        public void SetDialogMultiSelectAnchor(GridViewTile tile)
        {
            _dialogMultiSelectAnchorIndex = tile == null ? -1 : ItemsGridView.Items.IndexOf(tile);
        }

        /// <summary>
        /// Handles a Ctrl/Shift+click on a tile inside this group's OPEN dialog (feature 1).
        /// Must be called with e.Handled=true on the tap so the native grid does not also toggle.
        /// </summary>
        public void HandleDialogModifierClick(GridViewTile tile, bool ctrl, bool shift)
        {
            try
            {
                if (ItemsGridView.SelectionMode != ListViewSelectionMode.Multiple)
                {
                    // First modifier click: enter multi-select inside the dialog.
                    // SHIFT FIX ORDER: enable the tile overlays BEFORE the mode change so all
                    // layout happens in one pass (items must not jump â€” user request).
                    GroupMultiSelectButton.IsChecked = true;
                    foreach (object item in ItemsGridView.Items)
                    {
                        if (item is GridViewTile t)
                        {
                            t.SetMultiSelectMode(true);
                        }
                    }
                    try { ItemsGridView.SelectedItems.Clear(); } catch { }
                    ItemsGridView.SelectionMode = ListViewSelectionMode.Multiple;
                    UpdateGroupMoreToolsMenuState();
                    _dialogMultiSelectAnchorIndex = ItemsGridView.Items.IndexOf(tile);
                    if (ItemsGridView.Items.Contains(tile))
                    {
                        ItemsGridView.SelectedItems.Add(tile);
                    }
                    return;
                }

                int tileIndex = ItemsGridView.Items.IndexOf(tile);
                if (tileIndex < 0)
                {
                    return;
                }

                if (shift && _dialogMultiSelectAnchorIndex >= 0)
                {
                    // Additive range select from the anchor.
                    int from = Math.Min(_dialogMultiSelectAnchorIndex, tileIndex);
                    int to = Math.Max(_dialogMultiSelectAnchorIndex, tileIndex);
                    for (int i = from; i <= to; i++)
                    {
                        object rangeItem = ItemsGridView.Items[i];
                        if (!ItemsGridView.SelectedItems.Contains(rangeItem))
                        {
                            ItemsGridView.SelectedItems.Add(rangeItem);
                        }
                    }
                    return;
                }

                // Ctrl toggle (or Shift with no anchor): manual membership + move anchor.
                if (ItemsGridView.SelectedItems.Contains(tile))
                {
                    if (ctrl)
                    {
                        ItemsGridView.SelectedItems.Remove(tile);
                    }
                }
                else
                {
                    ItemsGridView.SelectedItems.Add(tile);
                }
                _dialogMultiSelectAnchorIndex = tileIndex;
            }
            catch { }
        }

        /// <summary>
        /// THREE-DOT MENU â€” MENU SLICE FIX (user: the menu opened by the â‹¯ button in the group
        /// dialog looked like it was cut off by a line at the bottom): two root causes fixed
        /// here â€” (a) a STALE stale separator/option set rendered a stray trailing line, and
        /// (b) Placement="Bottom" pushed the menu against the bottom window edge. The menu's
        /// state is refreshed and its placement computed on the Click AND the flyout Opening
        /// (right-clicks open flyouts without raising Click).
        /// </summary>
        private void GroupMoreToolsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // BUTTON PULSE (user request: the ⋯ button gets the same playful animation as
                // the Settings button).
                MainWindow.PlayButtonPulse(sender as FrameworkElement, withRotation: true);
            }
            catch { }

            try
            {
                RefreshGroupMoreToolsFlyout(sender as Button);
            }
            catch { }
        }

        /// <summary>
        /// Wires the three-dot flyout so its content state and placement are refreshed EVERY
        /// time it opens (left-click, right-click, keyboard). Called once per dialog open.
        /// </summary>
        private void HookGroupMoreToolsFlyout()
        {
            try
            {
                if (GroupMoreToolsButton?.Flyout is MenuFlyout menu)
                {
                    menu.Opening -= GroupMoreToolsFlyout_Opening;
                    menu.Opening += GroupMoreToolsFlyout_Opening;
                }
            }
            catch { }
        }

        private void GroupMoreToolsFlyout_Opening(object sender, object e)
        {
            try
            {
                RefreshGroupMoreToolsFlyout(GroupMoreToolsButton);
            }
            catch { }
        }

        /// <summary>
        /// Recomputes the â‹¯ menu: hides the trailing separator when the destructive options
        /// are collapsed (the stray line that read as a "sliced" bottom), and flips the
        /// flyout UP when there is not enough room below the button inside the window.
        /// </summary>
        private void RefreshGroupMoreToolsFlyout(Button button)
        {
            if (button == null || button.Flyout is not MenuFlyout menu)
            {
                return;
            }

            // Fresh dynamic state (separator visibility follows the remove options).
            UpdateGroupMoreToolsMenuState();

            // Estimate the menu's height from the VISIBLE items.
            double estimatedHeight = 8;
            try
            {
                foreach (object rawItem in menu.Items)
                {
                    if (rawItem is MenuFlyoutItem item && item.Visibility == Visibility.Visible)
                    {
                        estimatedHeight += 34;
                    }
                    else if (rawItem is MenuFlyoutSeparator sep && sep.Visibility == Visibility.Visible)
                    {
                        estimatedHeight += 9;
                    }
                }
            }
            catch { }

            // Room below the button's bottom edge inside the WINDOW.
            if (App.MainWindow?.Content is FrameworkElement root)
            {
                Windows.Foundation.Point btnBottomInWindow = button
                    .TransformToVisual(root)
                    .TransformPoint(new Windows.Foundation.Point(0, button.ActualHeight));
                double roomBelow = root.ActualHeight - btnBottomInWindow.Y;
                menu.Placement = roomBelow < estimatedHeight
                    ? FlyoutPlacementMode.Top
                    : FlyoutPlacementMode.Bottom;
            }
        }

        private void GroupMultiSelectButton_Click(object sender, RoutedEventArgs e)
        {
            // BUTTON PULSE (user request: the dialog's multiselect toggle gets the same
            // playful spring animation as the Settings button).
            try { MainWindow.PlayButtonPulse(sender as FrameworkElement, withRotation: false); } catch { }

            bool multi = GroupMultiSelectButton.IsChecked == true;
            try
            {
                if (multi)
                {
                    // STALE SINGLE-SELECTION FLUSH: the grid carried a selection from its
                    // Single mode; in multi-select the FIRST tap on that tile would then
                    // DEselect it instead of selecting. Enter multi-select with a clean slate.
                    try { ItemsGridView.SelectedItems.Clear(); } catch { }

                    // MULTI-SELECT SHIFT FIX (user: items must NOT move when multi-select is
                    // toggled): the bare ContentPresenter container template (see the XAML)
                    // reserves no checkbox strip, so flipping SelectionMode cannot shift the
                    // items. Order matters — enable the per-tile overlays BEFORE the mode
                    // change so all layout work happens in a single pass.
                    foreach (object item in ItemsGridView.Items)
                    {
                        if (item is GridViewTile tile)
                        {
                            tile.SetMultiSelectMode(true);
                        }
                    }
                    ItemsGridView.SelectionMode = ListViewSelectionMode.Multiple;
                    UpdateGroupMoreToolsMenuState();
                }
                else
                {
                    ItemsGridView.SelectedItems.Clear();
                    ItemsGridView.SelectionMode = ListViewSelectionMode.Single;
                    _dialogMultiSelectAnchorIndex = -1;
                    foreach (object item in ItemsGridView.Items)
                    {
                        if (item is GridViewTile tile)
                        {
                            tile.SetMultiSelectMode(false);
                        }
                    }
                    UpdateGroupMoreToolsMenuState();
                }
            }
            catch { }
        }

        /// <summary>
        /// Public hook so tiles (batch right-click remove) can tell the dialog multi-select
        /// mode ended â€” resets the toggle, the dialog grid's selection mode, and the
        /// three-dot menu state. Also the RIGHT-CLICK = ESC exit path (user request).
        /// </summary>
        public void NotifyMultiSelectExited()
        {
            try
            {
                // GRID MODE RESET (right-click-exits-multiselect): the old body only flipped
                // the toggle â€” the dialog's ItemsGridView stayed in Multiple mode, so the very
                // next right-click re-entered the batch menu instead of the normal one.
                try { ItemsGridView.SelectedItems.Clear(); } catch { }
                ItemsGridView.SelectionMode = ListViewSelectionMode.Single;
                GroupMultiSelectButton.IsChecked = false;
                foreach (object item in ItemsGridView.Items)
                {
                    if (item is GridViewTile tile)
                    {
                        tile.SetMultiSelectMode(false);
                    }
                }
                _dialogMultiSelectAnchorIndex = -1;
                UpdateGroupMoreToolsMenuState();
            }
            catch { }
        }

        /// <summary>
        /// Shows/hides the destructive options in the group dialog's three-dot menu â€” they
        /// only make sense while one or more items are selected (user request: "Remove from
        /// group" appears when one or several items are selected).
        /// </summary>
        private void UpdateGroupMoreToolsMenuState()
        {
            try
            {
                bool hasSelection = ItemsGridView.SelectionMode == ListViewSelectionMode.Multiple &&
                    ItemsGridView.SelectedItems.Count > 0;
                if (GroupMenuRemoveFromGroupOption != null)
                {
                    GroupMenuRemoveFromGroupOption.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
                }
                if (GroupMenuRemoveFromLauncherOption != null)
                {
                    GroupMenuRemoveFromLauncherOption.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
                }
                // MENU CUT-LINE FIX (user: the menu looked sliced off at the bottom): with no
                // selection the destructive items collapse and this separator would be the last
                // rendered element â€” a stray line at the menu's bottom. Hide it with them.
                if (GroupMenuToolsSeparator != null)
                {
                    GroupMenuToolsSeparator.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            catch { }
        }

        /// <summary>
        /// THREE-DOT MENU "Sort items by name" (user request): alphabetises the tiles inside
        /// this group.
        /// </summary>
        private void GroupMenuSortOption_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Allow undoing the sort (undo/redo feature)
                _ = App.MainWindow?.PushUndoSnapshotAsync();

                List<GridViewTile> sorted = Items.OrderBy(t => t.DisplayText ?? "", StringComparer.CurrentCultureIgnoreCase).ToList();
                bool wasMulti = ItemsGridView.SelectionMode == ListViewSelectionMode.Multiple;
                try { ItemsGridView.SelectedItems.Clear(); } catch { }
                if (wasMulti)
                {
                    ItemsGridView.SelectionMode = ListViewSelectionMode.Single;
                    GroupMultiSelectButton.IsChecked = false;
                    foreach (GridViewTile tile in Items)
                    {
                        tile.SetMultiSelectMode(false);
                    }
                }

                Items.Clear();
                foreach (GridViewTile tile in sorted)
                {
                    Items.Add(tile);
                }

                // Refresh the open dialog's grid to the new order.
                _syncingDialogItems = true;
                try
                {
                    ItemsGridView.Items.Clear();
                    foreach (GridViewTile tile in Items)
                    {
                        ItemsGridView.Items.Add(tile);
                    }
                }
                finally
                {
                    _syncingDialogItems = false;
                }

                App.MainWindow?.UpdateItemCounts();
                App.MainWindow?.SaveItems();
            }
            catch { }
        }

        /// <summary>
        /// THREE-DOT MENU "Remove from group" (user request): moves all selected tiles back
        /// to the main grid (they stay in LauncherX).
        /// </summary>
        private void GroupMenuRemoveFromGroupOption_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (ItemsGridView.SelectedItems.Count == 0)
                {
                    return;
                }

                // Allow undoing the un-grouping (undo/redo feature)
                _ = App.MainWindow?.PushUndoSnapshotAsync();

                List<object> selected = ItemsGridView.SelectedItems.Cast<object>().ToList();
                GridView mainWindowGridView = App.MainWindow.ItemsGridView;
                foreach (object item in selected)
                {
                    if (item is GridViewTile tile)
                    {
                        ItemsGridView.Items.Remove(tile);
                        tile.UnassociateGroup();
                        mainWindowGridView.Items.Add(tile);
                    }
                }

                NotifyMultiSelectExited();
                App.MainWindow?.UpdateItemCounts();
                App.MainWindow?.SaveItems();
            }
            catch { }
        }

        /// <summary>
        /// THREE-DOT MENU "Remove from LauncherX" (user request): deletes all selected tiles
        /// from LauncherX entirely.
        /// </summary>
        private void GroupMenuRemoveFromLauncherOption_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (ItemsGridView.SelectedItems.Count == 0)
                {
                    return;
                }

                // Allow undoing the removal (undo/redo feature)
                _ = App.MainWindow?.PushUndoSnapshotAsync();

                List<object> selected = ItemsGridView.SelectedItems.Cast<object>().ToList();
                foreach (object item in selected)
                {
                    if (item is GridViewTile tile)
                    {
                        ItemsGridView.Items.Remove(tile);
                        // ItemsGridViewItems_VectorChanged keeps Items in sync
                    }
                }

                NotifyMultiSelectExited();
                App.MainWindow?.UpdateItemCounts();
                App.MainWindow?.SaveItems();
            }
            catch { }
        }

        private void GroupRemoveSelectedButton_Click(object sender, RoutedEventArgs e)
        {
            // DEPRECATED UI: the "Remove selected" button was replaced by the three-dot menu
            // (user request). Kept as a thin shim so any lingering references keep working â€”
            // it just triggers the menu's remove-from-group path.
            GroupMenuRemoveFromGroupOption_Click(sender, e);
        }

        /// <summary>
        /// Close button of the group dialog (restored 2026-08-30 â€” user: "Ø¯Ú©Ù…Ù‡ Ú©Ù„ÙˆØ² Ù†Ø¯Ø§Ø±Ù…").
        /// Hide() runs the normal Closing pipeline (event cleanup, item hand-back, selection
        /// reset) exactly like the old native CloseButtonText did.
        /// </summary>
        private void GroupDialogCloseButton_Click(object sender, RoutedEventArgs e)
        {
            try { GroupDialog.Hide(); } catch { }
        }

        // DRAG & DROP EXTERNAL ITEMS INTO THE GROUP (Issue #33 feature 1 + 4)

        private void ItemsGridView_DragOver(object sender, DragEventArgs e)
        {
            // INTERNAL drag: the shared animated deck owns the visual (drag & drop animation
            // redesign) — it is rendered ABOVE this dialog (its own Popup) and follows the
            // pointer from the native DragOver stream. Hiding the OS snapshot here keeps the
            // system's static tile/stack from being stamped over the deck. Single-tile drags
            // get the very same deck, so both feel identical.
            bool stackOwned = false;
            try
            {
                if (App.MainWindow != null)
                {
                    App.MainWindow.UpdateDragVisual(e);
                    stackOwned = App.MainWindow.GhostOwnsDragVisual(e);
                }
            }
            catch { }

            // Accept files/folders and web links dragged in from outside
            if (e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)
                || e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.WebLink))
            {
                e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
                if (!stackOwned && e.DragUIOverride != null)
                {
                    e.DragUIOverride.Caption = "Add to group";
                    e.DragUIOverride.IsContentVisible = true;
                }
                return;
            }
        }

        // DYNAMIC CLOSE BUTTON (user request #3 — "حالت پویا"): the Close button must feel
        // alive while the dialog is open and the pointer hovers it. Two layers:
        //   1. XAML template brushes: PointerOver brightens clearly (#FFD24F + amber stroke);
        //      Press deepens (#D98A0F). These ride the button's OWN visual states, so they
        //      always apply (a code-behind Background/RenderTransform write was repeatedly
        //      swallowed by the re-templated button's state transitions — log-proven).
        //   2. CODE-BEHIND BREATHING HALO: an Ellipse ("CloseHalo", declared in the template
        //      as the button's SIBLING) pulses in scale/opacity while the pointer stays on
        //      the button (30fps sine breath, ~1.6s cycle). Being a separate element, the
        //      button's visual states cannot reset it. This is the unmissable "dynamic
        //      state" the user asked for — visible motion, not just a colour shift.

        // Close-button visual state (recreated on each dialog open — see WireCloseButtonDynamicState).
        private Microsoft.UI.Xaml.Shapes.Ellipse _closeHalo;
        private DispatcherTimer _closeHaloTimer;
        private long _closeHaloPhaseStart;

        /// <summary>Base colour of the Close button (amber family).</summary>
        private static readonly Windows.UI.Color CloseBtnBaseColor =
            Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xB6, 0x34);

        /// <summary>
        /// Wires the Close-button dynamic state for THIS dialog session: resolves the
        /// template's CloseHalo ellipse, resets leftovers, and attaches the hover/press
        /// handlers. Called from the dialog Opened hook.
        /// </summary>
        private void WireCloseButtonDynamicState(Button closeBtn)
        {
            try
            {
                if (closeBtn == null) return;

                // Resolve the halo: the Ellipse is a named SIBLING inside the wrapping Grid
                // of the template — walk up from the button until a Grid owns it.
                _closeHalo = null;
                try
                {
                    Microsoft.UI.Xaml.DependencyObject walker = closeBtn;
                    while (walker != null)
                    {
                        if (walker is Microsoft.UI.Xaml.Controls.Grid g &&
                            g.FindName("CloseHalo") is Microsoft.UI.Xaml.Shapes.Ellipse halo)
                        {
                            _closeHalo = halo;
                            break;
                        }
                        walker = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(walker);
                    }
                }
                catch { }

                // Stable brush + reset leftovers from a previous session.
                if (!(closeBtn.Background is SolidColorBrush))
                {
                    closeBtn.Background = new SolidColorBrush(CloseBtnBaseColor);
                }
                closeBtn.Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black);
                try { closeBtn.RenderTransform = null; } catch { }
                StopCloseHaloBreathing();

                closeBtn.PointerEntered -= CloseButton_PointerEntered;
                closeBtn.PointerEntered += CloseButton_PointerEntered;
                closeBtn.PointerExited -= CloseButton_PointerExited;
                closeBtn.PointerExited += CloseButton_PointerExited;
                closeBtn.PointerPressed -= CloseButton_PointerPressed;
                closeBtn.PointerPressed += CloseButton_PointerPressed;
                closeBtn.PointerReleased -= CloseButton_PointerReleased;
                closeBtn.PointerReleased += CloseButton_PointerReleased;
                closeBtn.Click -= GroupDialogCloseButton_Click;
                closeBtn.Click += GroupDialogCloseButton_Click;
            }
            catch { }
        }

        /// <summary>Starts the breathing-halo pulse while the pointer stays on the button.</summary>
        private void StartCloseHaloBreathing()
        {
            try
            {
                if (_closeHalo == null) return;
                StopCloseHaloBreathing();

                if (_closeHalo.RenderTransform is not CompositeTransform xf)
                {
                    xf = new CompositeTransform
                    {
                        CenterX = _closeHalo.Width > 0 ? _closeHalo.Width / 2 : 22,
                        CenterY = _closeHalo.Height > 0 ? _closeHalo.Height / 2 : 22
                    };
                    _closeHalo.RenderTransform = xf;
                }

                _closeHaloPhaseStart = DateTime.Now.Ticks;
                _closeHaloTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) }; // ~30fps
                _closeHaloTimer.Tick += (s, e) =>
                {
                    try
                    {
                        if (_closeHalo == null) { StopCloseHaloBreathing(); return; }
                        double t = (DateTime.Now.Ticks - _closeHaloPhaseStart) / TimeSpan.TicksPerMillisecond;
                        double phase = (t % 1600) / 1600.0;                        // 1.6s breath cycle
                        double pulse = 0.5 - 0.5 * Math.Cos(phase * 2 * Math.PI);  // 0..1
                        double scale = 1.0 + pulse * 0.18;                          // 1.00 .. 1.18
                        double opacity = 0.35 + pulse * 0.45;                       // 0.35 .. 0.80

                        if (_closeHalo.RenderTransform is CompositeTransform cx)
                        {
                            cx.ScaleX = scale;
                            cx.ScaleY = scale;
                        }
                        _closeHalo.Opacity = opacity;
                    }
                    catch { }
                };
                _closeHaloTimer.Start();
            }
            catch { }
        }

        /// <summary>Collapses the breathing halo (pointer left the button / dialog closed).</summary>
        private void StopCloseHaloBreathing()
        {
            try { _closeHaloTimer?.Stop(); } catch { }
            _closeHaloTimer = null;
            try
            {
                if (_closeHalo != null)
                {
                    _closeHalo.Opacity = 0;
                    if (_closeHalo.RenderTransform is CompositeTransform cx)
                    {
                        cx.ScaleX = 1.0;
                        cx.ScaleY = 1.0;
                    }
                }
            }
            catch { }
        }

        private void CloseButton_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                StartCloseHaloBreathing();
            }
            catch { }
        }

        private void CloseButton_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                StopCloseHaloBreathing();
            }
            catch { }
        }

        private void CloseButton_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                // Press cue: dent the halo so the press visibly squeezes the glow.
                if (_closeHalo != null && _closeHalo.RenderTransform is CompositeTransform cx)
                {
                    cx.ScaleX = 0.92;
                    cx.ScaleY = 0.92;
                }
            }
            catch { }
        }

        private void CloseButton_PointerReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                StartCloseHaloBreathing();
            }
            catch { }
        }
        private async void ItemsGridView_Drop(object sender, DragEventArgs e)
        {
            // Website link takes priority (a URL also qualifies as a .url storage item)
            if (e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.WebLink))
            {
                Uri websiteUri = await e.DataView.GetWebLinkAsync();
                BitmapImage websiteIcon = IconHelpers.GetWebsiteIcon(websiteUri.ToString());
                GridViewTile tile = new GridViewTile();
                tile.ExecutingPath = websiteUri.ToString();
                tile.ExecutingArguments = "";
                tile.DisplayText = websiteUri.ToString();
                tile.ImageSource = websiteIcon;
                AddTileToGroup(tile);
            }
            else if (e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
            {
                var items = await e.DataView.GetStorageItemsAsync();

                foreach (var storageItem in items.OfType<Windows.Storage.StorageFolder>())
                {
                    BitmapImage folderIcon = await IconHelpers.GetFolderIcon(storageItem.Path);
                    GridViewTile tile = new GridViewTile();
                    tile.ExecutingPath = storageItem.Path;
                    tile.ExecutingArguments = "";
                    tile.DisplayText = storageItem.Name;
                    tile.ImageSource = folderIcon;
                    AddTileToGroup(tile);
                }

                foreach (var storageItem in items.OfType<Windows.Storage.StorageFile>())
                {
                    GridViewTile tile = new GridViewTile();
                    tile.ExecutingPath = storageItem.Path;
                    tile.ExecutingArguments = "";
                    tile.DisplayText = UserSettingsClass.GetDisplayName(storageItem.Name);
                    tile.ImageSource = await IconHelpers.GetFileIcon(storageItem.Path);
                    AddTileToGroup(tile);
                }
            }
        }

        /// <summary>
        /// PointerMoved on the dialog's ItemsGridView. Finds the GridViewTile under the
        /// pointer and refreshes its HoverHalo. We listen on the GridView (not on each
        /// tile) because the no-chrome container template that kills the selection
        /// rectangle also means tile-level pointer events can be unreliable once the
        /// user has clicked once (capture-steal by the GridView).
        /// </summary>
        private void ItemsGridView_PointerMoved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                if (ItemsGridView == null) return;
                var pp = e.GetCurrentPoint(ItemsGridView);
                try
                {
                    Windows.Foundation.Point pointerWindow = ItemsGridView.TransformToVisual(null)
                        .TransformPoint(pp.Position);
                    App.MainWindow?.RememberPointerWindow(pointerWindow);
                }
                catch { }
                // Find the topmost UI element under the pointer in the grid's coordinate space.
                var hits = Microsoft.UI.Xaml.Media.VisualTreeHelper.FindElementsInHostCoordinates(
                    new Windows.Foundation.Point(pp.Position.X, pp.Position.Y), ItemsGridView);
                GridViewTile tile = null;
                foreach (var h in hits)
                {
                    if (h is GridViewTile t) { tile = t; break; }
                }
                if (tile != null)
                {
                    // De-highlight the previous holder so only one halo glows at a time.
                    App.MainWindow?.DehighlightHoverHalo();
                    if (tile.FindName("HoverHalo") is Microsoft.UI.Xaml.Controls.Border halo)
                    {
                        if (halo.Background is Microsoft.UI.Xaml.Media.RadialGradientBrush brush)
                        {
                            Windows.Foundation.Point p = e.GetCurrentPoint(halo).Position;
                            brush.Center = new Windows.Foundation.Point(
                                Math.Clamp(p.X / Math.Max(1, halo.ActualWidth), 0, 1),
                                Math.Clamp(p.Y / Math.Max(1, halo.ActualHeight), 0, 1));
                            brush.RadiusX = 0.85;
                            brush.RadiusY = 0.85;
                        }
                        halo.Opacity = 1;
                    }
                    App.MainWindow?.HighlightHoverHalo(tile);
                }
            }
            catch { }
        }

        /// <summary>
        /// Pointer left the grid â€” hide whatever halo was lit. The tile's own
        /// PointerExited on its root will also fire, but the grid-level handler covers
        /// the case where the pointer leaves the grid entirely without crossing a
        /// tile border (e.g. moves into the dialog's padding strip).
        /// </summary>
        private void ItemsGridView_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                App.MainWindow?.DehighlightHoverHalo();
            }
            catch { }
        }

        /// <summary>
        /// Final attempt to suppress the persistent thin grey frame WinUI 3 draws around
        /// a clicked GridViewItem. Style setters + container template overrides are
        /// unreliable because the theme brushes (GridViewItemBackground* /
        /// GridViewItemBorder*) re-paint AFTER the template is applied and after any
        /// SelectionChanged handler runs. Walking the visual tree to find the named
        /// parts the ListViewItemPresenter uses internally is the only guaranteed path.
        /// </summary>
        private void ItemsGridView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // TILE OVERLAY SYNC: the no-chrome container template removed the built-in
            // checkmark, so refresh each tile's own checkbox overlay from the dialog
            // grid's SelectedItems. Without this, tapping a tile never filled the box.
            try
            {
                if (ItemsGridView != null &&
                    ItemsGridView.SelectionMode == ListViewSelectionMode.Multiple)
                {
                    foreach (object item in ItemsGridView.Items)
                    {
                        if (item is GridViewTile t)
                        {
                            t.UpdateSelectionVisual(ItemsGridView.SelectedItems.Contains(item));
                        }
                    }
                }
                // THREE-DOT MENU: "Remove from group" / "Remove from LauncherX" appear only
                // while items are selected (user request).
                UpdateGroupMoreToolsMenuState();
            }
            catch { }

            DispatcherQueue?.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                try
                {
                    if (ItemsGridView == null) return;
                    for (int i = 0; i < ItemsGridView.Items.Count; i++)
                    {
                        if (ItemsGridView.ContainerFromIndex(i) is GridViewItem gvi)
                        {
                            KillChromeRecursive(gvi);
                        }
                    }
                }
                catch { }
            });
        }

        /// <summary>
        /// Keyboard focus landed on a container inside the grid (e.g. the user pressed
        /// Tab, or arrow keys, or a click that the GridView turned into a focus shift).
        /// The WinUI 3 focus rectangle re-asserts itself a few hundred milliseconds after
        /// a focus change, so we must re-strip the chrome here too â€” otherwise the
        /// square frame appears after a brief pause while the pointer sits still on a
        /// clicked tile.
        /// </summary>
        private void ItemsGridView_GotFocus(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        {
            DispatcherQueue?.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                try
                {
                    if (ItemsGridView == null) return;
                    for (int i = 0; i < ItemsGridView.Items.Count; i++)
                    {
                        if (ItemsGridView.ContainerFromIndex(i) is GridViewItem gvi)
                        {
                            KillChromeRecursive(gvi);
                        }
                    }
                }
                catch { }
            });
        }

        /// <summary>
        /// Walk the visual tree of one GridViewItem and force every Border / Rectangle /
        /// ContentControl / Panel to a transparent brush + zero border thickness.
        /// Catches the theme-defined chrome no matter what the template looked like.
        ///
        /// IMPORTANT: skips any element named "HoverHalo" â€” that's our own glass
        /// pointer-follow overlay (see GridViewTile.xaml) and is meant to remain
        /// visible when the user hovers. Without this guard the chrome-killer
        /// would also blank the halo.
        /// </summary>
        private static void KillChromeRecursive(DependencyObject root)
        {
            if (root == null) return;
            // Skip our own overlays â€” HoverHalo (glass hover) and SelectionCheckBox
            // (multi-select tick box) are OUR chrome, not the WinUI 3 selection chrome.
            if (root is FrameworkElement fe && (fe.Name == "HoverHalo" || fe.Name == "SelectionCheckBox")) return;
            int count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
                // CRITICAL: HoverHalo / SelectionCheckBox are Borders. The switch below
                // would clobber their Background/BorderBrush to Transparent every sweep,
                // killing the halo and blanking the multi-select checkbox. The top-of-
                // function guard only fires when root IS the overlay; we also need to
                // bail out here, BEFORE the switch touches the child.
                if (child is FrameworkElement childFe && (childFe.Name == "HoverHalo" || childFe.Name == "SelectionCheckBox")) continue;
                switch (child)
                {
                    case Microsoft.UI.Xaml.Controls.Border b:
                        b.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                        b.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                        b.BorderThickness = new Thickness(0);
                        break;
                    case Microsoft.UI.Xaml.Shapes.Rectangle r:
                        r.Fill = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                        r.Stroke = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                        r.StrokeThickness = 0;
                        break;
                    case Microsoft.UI.Xaml.Controls.ContentControl cc:
                        cc.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                        cc.BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                        cc.BorderThickness = new Thickness(0);
                        break;
                    case Microsoft.UI.Xaml.Controls.Panel p:
                        p.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                        break;
                }
                KillChromeRecursive(child);
            }
        }

        // ================= RELIABLE RIGHT-CLICK (user: sometimes the menu needed several
        // clicks AND the group menu looked sliced off at the bottom) =================
        // GroupPanel listens to BOTH RightTapped AND ContextRequested â€” WinUI 3 occasionally
        // suppresses RightTapped (pointer capture / container press state / virtualization),
        // and ContextRequested is the dedicated context-menu event that fires for the same
        // physical right-click. ContextMenuDedup makes the double trigger harmless.

        private void GroupPanel_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
        {
            try
            {
                ShowGroupContextMenu(e.GetPosition(GroupPanel));
                e.Handled = true;
            }
            catch
            {
                // NEVER let an exception swallow the menu â€” plain fallback show.
                try { ((MenuFlyout)FlyoutBase.GetAttachedFlyout(GroupPanel)).ShowAt(GroupPanel); } catch { }
            }
        }

        /// <summary>
        /// SECOND right-click trigger (user: the menu sometimes needed several clicks):
        /// fires for the same physical right-click â€” dedup makes it harmless.
        /// </summary>
        private void GroupPanel_ContextRequested(Microsoft.UI.Xaml.UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs e)
        {
            try
            {
                Windows.Foundation.Point pos = e.TryGetPosition(GroupPanel, out Windows.Foundation.Point p)
                    ? p
                    : new Windows.Foundation.Point(GroupPanel.ActualWidth / 2, GroupPanel.ActualHeight / 2);
                ShowGroupContextMenu(pos);
                e.Handled = true;
            }
            catch { }
        }

        /// <summary>
        /// Shows the group's right-click menu reliably: deduped (RightTapped + ContextRequested
        /// both fire), deferred one dispatcher tick (showing synchronously raced with the
        /// GridView's own right-tap pipeline and the popup could be dismissed before it
        /// rendered), and placed so the menu NEVER gets clipped at the bottom of the window
        /// (MENU SLICE FIX: it flips UP when there is not enough room below the pointer).
        /// </summary>
        private void ShowGroupContextMenu(Windows.Foundation.Point positionInPanel)
        {
            try
            {
                // MULTI-SELECT STAYS ON (user: right-clicking a group card while multi-select
                // is active used to exit the mode; now the mode is kept and a BATCH menu for
                // the current selection is shown instead — ESC / the toggle still exit).
                if (App.MainWindow != null &&
                    App.MainWindow.ItemsGridView.SelectionMode == ListViewSelectionMode.Multiple)
                {
                    if (!Classes.ContextMenuDedup.ShouldShow())
                    {
                        return;
                    }
                    Classes.ContextMenuDedup.MarkShown();
                    try
                    {
                        App.MainWindow.ShowGroupCardMultiSelectMenu(this, positionInPanel);
                    }
                    catch { }
                    return;
                }
            }
            catch { }

            // DEDUP: RightTapped AND ContextRequested both fire for one physical right-click â€”
            // only the first trigger within the dedup window shows the menu.
            if (!Classes.ContextMenuDedup.ShouldShow())
            {
                return;
            }
            Classes.ContextMenuDedup.MarkShown();
            try
            {
                MenuFlyout flyoutBase = (MenuFlyout)FlyoutBase.GetAttachedFlyout(GroupPanel);

                // RESIZE-CURSOR FIX (user: right after right-click the mouse cursor showed
                // the SIZE/resize arrows until the pointer moved): the menu was nudged
                // up-left so the pointer sat exactly ON the popup's top-left resize grip —
                // the popup's edge-adjacent region advertises the COMPOSITE resize cursor
                // before any mouse-move re-evaluates it. Place the menu at the RAW pointer
                // position with Placement=Bottom/Top (the menu opens BELOW or ABOVE the
                // point, so the pointer lands on the menu's first item like native Windows
                // menus) and force the popup's own cursor to Arrow for its lifetime.
                Windows.Foundation.Point pos = new Windows.Foundation.Point(
                    positionInPanel.X, positionInPanel.Y);

                var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                if (dispatcher == null)
                {
                    flyoutBase.ShowAt(GroupPanel, pos);
                    ForceArrowCursorOnFlyout(flyoutBase);
                    return;
                }
                dispatcher.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
                {
                    try
                    {
                        flyoutBase.ShowAt(GroupPanel, BuildGroupFlyoutShowOptions(pos));
                        ForceArrowCursorOnFlyout(flyoutBase);
                    }
                    catch { }
                });
            }
            catch { }
        }

        /// <summary>
        /// RESIZE-CURSOR FIX (continued): forces the standard Arrow cursor on the flyout's
        /// popup content the moment it opens, and re-asserts it once after layout settles.
        /// WinUI popups inherit the system frame cursor at their resize edges; setting
        /// ProtectedCursor on the popup root pins the arrow even when the pointer hasn't
        /// moved since the menu appeared.
        /// </summary>
        private void ForceArrowCursorOnFlyout(MenuFlyout flyout)
        {
            try
            {
                flyout.Opened -= GroupFlyout_Opened_ForceArrow;
                flyout.Opened += GroupFlyout_Opened_ForceArrow;
            }
            catch { }
        }

        private void GroupFlyout_Opened_ForceArrow(object sender, object e)
        {
            try
            {
                // RESIZE-CURSOR FIX (WinUI 3): Popup.ProtectedCursor is a protected member,
                // so instead force the OS arrow cursor right after the menu opens — the
                // popup's edge grips advertise the composite resize cursor until the next
                // mouse-move; setting the cursor explicitly clears it immediately.
                Classes.Shell32.SetArrowCursor();
            }
            catch { }
        }

        /// <summary>
        /// Positions the group context menu at the pointer, opening UPWARDS when there is
        /// not enough room below the pointer inside the window (MENU SLICE FIX â€” the menu used
        /// to render against the bottom window edge and look like it was cut off by a line).
        /// </summary>
        private FlyoutShowOptions BuildGroupFlyoutShowOptions(Windows.Foundation.Point positionInPanel)
        {
            FlyoutShowOptions options = new FlyoutShowOptions { Position = positionInPanel };
            try
            {
                const double estimatedMenuHeight = 120; // ~2 entries
                if (App.MainWindow != null && App.MainWindow.Content is FrameworkElement root)
                {
                    Windows.Foundation.Point panelTopLeftInWindow =
                        GroupPanel.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point(0, 0));
                    double pointerYInWindow = panelTopLeftInWindow.Y + positionInPanel.Y + 10; // +10 undoes the nudge
                    double roomBelow = root.ActualHeight - pointerYInWindow;
                    options.Placement = roomBelow < estimatedMenuHeight
                        ? FlyoutPlacementMode.Top
                        : FlyoutPlacementMode.Bottom;
                }
            }
            catch
            {
                options.Placement = FlyoutPlacementMode.Bottom;
            }
            return options;
        }

        private void MenuRemoveOption_Click(object sender, RoutedEventArgs e)
        {
            RemoveFromGridView();
        }

        /// <summary>
        /// Public re-entry for the fallback batch menu (host-built flyouts cannot call the
        /// private Click handler directly).
        /// </summary>
        public void InvokeUngroupFromHost()
        {
            MenuUngroupOption_Click(this, new RoutedEventArgs());
        }

        /// <summary>
        /// UNGROUP (user request: right-click on a group card → "Ungroup"): moves every tile
        /// inside this group back to the MAIN grid (at this group's position) and deletes the
        /// group itself. Nothing is removed from LauncherX — the items are only taken out of
        /// the folder. Linked-folder tiles keep their links; undo captures the whole move.
        /// </summary>
        private async void MenuUngroupOption_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                GridView mainGrid = App.MainWindow?.ItemsGridView;
                if (mainGrid == null || Items.Count == 0)
                {
                    if (Items.Count == 0)
                    {
                        // An empty group ungroups to nothing — just remove the card.
                        RemoveFromGridView();
                    }
                    return;
                }

                // Allow undoing the un-grouping (undo/redo feature)
                await App.MainWindow.PushUndoSnapshotAsync();

                // Take a snapshot BEFORE mutating the grid.
                List<GridViewTile> tilesToMove = Items.ToList();
                int insertIndex = mainGrid.Items.IndexOf(this);
                if (insertIndex < 0)
                {
                    insertIndex = mainGrid.Items.Count;
                }

                // Detach every tile from this group and drop them from its Items list (the group
                // card is removed right below; holding the tiles kept them alive and made the
                // group look non-empty to any later preview/serialisation pass).
                foreach (GridViewTile tile in tilesToMove)
                {
                    tile.UnassociateGroup();
                }
                Items.Clear();

                // ANIMATION REDESIGN: snapshot the main grid's slots so the cards after the
                // group glide into the gap the ungrouping opens (new tiles have no captured
                // slot and simply appear in place).
                Dictionary<object, Windows.Foundation.Point> preUngroupSlots = ReorderAnimator.CaptureSlots(mainGrid);

                // Remove the group card first, then insert the tiles at its old spot so the
                // items land where the folder used to be.
                mainGrid.Items.Remove(this);
                foreach (GridViewTile tile in tilesToMove)
                {
                    int idx = Math.Min(insertIndex, mainGrid.Items.Count);
                    mainGrid.Items.Insert(idx, tile);
                    insertIndex = idx + 1;

                    // Ensure the tile renders at the group card's size on the main grid.
                    tile.SetHoverHaloRadius(UserSettingsClass.GroupCornerRadius);
                }

                // Persist, refresh counts, and re-run the layout pass so the returned tiles
                // get the correct standalone-tile size immediately.
                App.MainWindow?.SaveItems();
                App.MainWindow?.UpdateItemCounts();
                try { App.MainWindow?.LayoutGroupBoxes(UserSettingsClass.GroupColumns); } catch { }

                // ANIMATION REDESIGN: after the re-layout, cards that changed slot glide.
                ReorderAnimator.PlayReorder(mainGrid, preUngroupSlots);

                Classes.ToastClass.Show(
                    "Ungrouped " + tilesToMove.Count + (tilesToMove.Count == 1 ? " item" : " items") + " — the group was removed.",
                    "Undo", () => _ = App.MainWindow.UndoAsync());
            }
            catch { }
        }
    }
}
