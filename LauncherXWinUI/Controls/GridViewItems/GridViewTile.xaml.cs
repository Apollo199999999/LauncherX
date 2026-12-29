using LauncherXWinUI.Classes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.UI;
using Windows.UI.Popups;
using WinUIEx;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

// Because the GridViewTile may be a child of a GridViewTileGroup, which has a ContentDialog, the GridViewTile cannot implement any ContentDialogs
namespace LauncherXWinUI.Controls.GridViewItems
{
    public sealed partial class GridViewTile : UserControl
    {
        public GridViewTile()
        {
            this.InitializeComponent();

            // For some reason, StackPanel needs a background for right tap to work
            TilePanel.Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        }

        // Declare properties that this control will have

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
            typeof(GridViewTile),
            new PropertyMetadata(default(double), new PropertyChangedCallback(OnSizeChanged)));

        /// <summary>
        /// Tile size category: 0 = Small, 1 = Medium, 2 = Large. Kept ONLY for serialisation
        /// compatibility with older item files — it no longer resizes anything. Tile size has a
        /// single source of truth: MainWindow.LayoutGroupBoxes (user request #9 was superseded by
        /// the per-row grid sizing; the changed-callback that wrote Size = 0.6/1.0/1.6 fought
        /// that layout pass on every load and was overwritten right after by Size = GridScale).
        /// </summary>
        public int TileSizeCategory
        {
            get => (int)GetValue(TileSizeCategoryProperty);
            set => SetValue(TileSizeCategoryProperty, value);
        }

        DependencyProperty TileSizeCategoryProperty = DependencyProperty.Register(
            nameof(TileSizeCategory),
            typeof(int),
            typeof(GridViewTile),
            new PropertyMetadata(1));

        private static void OnSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            GridViewTile gridViewTile = d as GridViewTile;
            double? newScale = e.NewValue as double?;
            if (newScale != null)
            {
                // Calculate new dimensions
                double newSize = Math.Sqrt(newScale.Value);
                double newWidth = 105 * newSize;
                double newHeight = 95 * newSize;

                // Update control dimensions
                gridViewTile.ControlBorder.Width = newWidth;
                gridViewTile.ControlBorder.Height = newHeight;
                // Constrain the GridViewItem itself so the wrap grid allocates the right column count.
                gridViewTile.Width = newWidth;
                gridViewTile.Height = newHeight;

                // Update image margin and dimensions
                gridViewTile.TileImage.Margin = new Thickness(0);
                gridViewTile.TileImage.Stretch = Stretch.Uniform;
                gridViewTile.TileImage.HorizontalAlignment = HorizontalAlignment.Center;
                gridViewTile.TileImage.VerticalAlignment = VerticalAlignment.Center;
                gridViewTile.LinkedFolderImage.Margin = new Thickness(newSize * 10, newSize * 5, newSize * 22.5, 0);
                gridViewTile.LinkedFolderImage.Stretch = Stretch.Uniform;

                // Update the font size of the textblock — scaled by the user's font-size ratio
                // (Settings → Font size ratio; 1.0 = automatic).
                // Same rule as the folder label (LabelFont in GridViewTileGroup): 12px per 105px of
                // card height times the user's ratio, capped so two lines fit the 2/7 label row.
                double wanted = newHeight / 105.0 * 12.0 * UserSettingsClass.FontScaleMultiplier;
                double fit = Math.Max(10.0, newHeight * (2.0 / 7.0) * 0.375);
                gridViewTile.TileText.FontSize = Math.Max(10.0, Math.Min(wanted, Math.Min(fit, newWidth * 0.24)));

                // Icon box last: it needs the label font size that was just decided.
                gridViewTile.ApplyIconScale(newSize);

                // DECODE SIZE (shared-image safety): DecodePixelWidth used to be written here and
                // in OnImageSourceChanged. The icon cache now hands out ONE BitmapImage instance
                // per path (that is what makes reloads instant), so mutating that property from
                // one tile also changed the size/sharpness of every other tile showing the same
                // icon — and of the same item inside a folder dialog. The icons are already
                // extracted at 256 px, which covers the largest card, so the Image control can
                // simply scale them.
            }
        }

        /// <summary>
        /// ICON SCALE — one model for the whole app (UserSettingsClass.IconScaleFactor):
        /// the card geometry already reflects the window size and the "Group boxes per row" count,
        /// the label strip takes the height its font needs (Auto row), and the icon is given the
        /// remaining FREE box times the slider factor (35%..100% of it across 0.25..6.0 — no early
        /// clamp, so every notch of the slider still changes the icon).
        /// </summary>
        /// <summary>
        /// TRUE while this tile is displayed inside its folder dialog. Inside a folder the
        /// card size comes from the FOLDER WINDOW (GridViewTileGroup.ApplyDialogItemLayout) and
        /// the icon fills the free box — the "Change icon scale" slider of the main grid does
        /// not apply there (user: items inside a folder must match the folder window size and
        /// stay independent of the scale setting).
        /// </summary>
        public bool UseDialogSizing { get; set; }

        /// <summary>
        /// TRUE when the layout already sized this tile's whole card by the icon-scale share
        /// (MainWindow.Layout.cs: card = layout box x IconScaleFactor, same box as the folder
        /// cards). The icon then fills that card instead of being multiplied by the share a
        /// second time.
        /// </summary>
        public bool IconScaleAppliedToCard { get; set; }

        private void ApplyIconScale(double newSize)
        {
            try
            {
                if (TilePanel == null || TilePanel.RowDefinitions.Count < 2 || TileImage == null) return;
                double w = 105 * newSize;
                double h = 95 * newSize;
                double fontPx = TileText.FontSize > 1.0 ? TileText.FontSize : 12.0;
                // Two text lines + a small gap, never more than 30% of the card.
                double labelStrip = Math.Min(h * 0.30, fontPx * 1.30 * 2.0 + 4.0);
                double free = Math.Max(1.0, h - labelStrip);
                double iconPx = Math.Min(w * 0.94, free) * ((UseDialogSizing || IconScaleAppliedToCard) ? 1.0 : UserSettingsClass.IconScaleFactor());
                TileImage.Width = iconPx;
                TileImage.Height = iconPx;
            }
            catch { }
        }

        /// <summary>
        /// Re-reads the icon-scale setting without waiting for Size to change — used when only the
        /// slider moved (LayoutGroupBoxes re-assigns the same Size, which fires no change callback).
        /// </summary>
        public void RefreshIconScale()
        {
            try
            {
                double s = Math.Sqrt(Math.Max(0.0, Size));
                if (s > 0.01) ApplyIconScale(s);
            }
            catch { }
        }

        /// <summary>
        /// Re-applies the label font from the CURRENT size and font-size ratio — used when only
        /// the ratio changes (Size itself is unchanged, so OnSizeChanged would not fire).
        /// </summary>
        public void RefreshFont()
        {
            try
            {
                double rfSize = Math.Sqrt(Math.Max(0.0, Size));
                double rfW = rfSize * 105.0, rfH = rfSize * 95.0;
                double rfWanted = rfH / 105.0 * 12.0 * UserSettingsClass.FontScaleMultiplier;
                double rfFit = Math.Max(10.0, rfH * (2.0 / 7.0) * 0.375);
                TileText.FontSize = Math.Max(10.0, Math.Min(rfWanted, Math.Min(rfFit, rfW * 0.24)));
            }
            catch { }
        }

        /// <summary>
        /// ImageSource object to be rendered in the control
        /// </summary>
        public BitmapImage ImageSource
        {
            get => (BitmapImage)GetValue(ImageSourceProperty);
            set => SetValue(ImageSourceProperty, value);
        }

        DependencyProperty ImageSourceProperty = DependencyProperty.Register(
            nameof(ImageSource),
            typeof(BitmapImage),
            typeof(GridViewTile),
            new PropertyMetadata(default(BitmapImage), new PropertyChangedCallback(OnImageSourceChanged)));

        private static void OnImageSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            GridViewTile gridViewTile = d as GridViewTile;
            BitmapImage newImageSource = e.NewValue as BitmapImage;

            if (newImageSource != null)
            {
                // NOTE: no DecodePixelWidth write here — see OnSizeChanged. The cached
                // BitmapImage is shared between every control that shows this path.
                gridViewTile.TileImage.Source = newImageSource;
                // NOTE (user request #3): the soft icon shadow was REMOVED — it read as a
                // stray dark rectangle behind some icons (especially inside group dialogs).
            }
        }

        // Properties that allow the GridViewTile to display custom images selected by the user
        /// <summary>
        /// Path to the custom image
        /// </summary>
        public string CustomImagePath
        {
            get => (string)GetValue(CustomImagePathProperty);
            set => SetValue(CustomImagePathProperty, value);
        }

        DependencyProperty CustomImagePathProperty = DependencyProperty.Register(
            nameof(CustomImagePath),
            typeof(string),
            typeof(GridViewTile),
            new PropertyMetadata(""));

        /// <summary>
        /// Text that is displayed below the image
        /// </summary>
        public string DisplayText
        {
            get => (string)GetValue(DisplayTextProperty);
            set => SetValue(DisplayTextProperty, value);
        }

        DependencyProperty DisplayTextProperty = DependencyProperty.Register(
            nameof(DisplayText),
            typeof(string),
            typeof(GridViewTile),
            new PropertyMetadata(default(string), new PropertyChangedCallback(OnDisplayTextChanged)));

        private static void OnDisplayTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            GridViewTile gridViewTile = d as GridViewTile;
            string newDisplayText = e.NewValue as string;

            if (newDisplayText != null)
            {
                // Update textblock
                gridViewTile.TileText.Text = newDisplayText;
                // TOOLTIP REMOVED (user request): the hover tooltip that showed name + location
                // is gone — the same details are available via the right-click "About" entry.
            }
        }


        /// <summary>
        /// The item that will be executed when the tile is clicked
        /// </summary>
        public string ExecutingPath
        {
            get => (string)GetValue(ExecutingPathProperty);
            set => SetValue(ExecutingPathProperty, value);
        }

        DependencyProperty ExecutingPathProperty = DependencyProperty.Register(
            nameof(ExecutingPath),
            typeof(string),
            typeof(GridViewTile),
            new PropertyMetadata(default(string), new PropertyChangedCallback(OnExecutingPathChanged)));

        private static void OnExecutingPathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            GridViewTile gridViewTile = d as GridViewTile;
            string newExecutingPath = e.NewValue as string;

            if (newExecutingPath != null)
            {
                // TOOLTIP REMOVED (user request): see OnDisplayTextChanged.
            }
        }

        /// <summary>
        /// Launch arguments, if necessary
        /// </summary>
        public string ExecutingArguments
        {
            get => (string)GetValue(ExecutingArgumentsProperty);
            set => SetValue(ExecutingArgumentsProperty, value);
        }

        DependencyProperty ExecutingArgumentsProperty = DependencyProperty.Register(
            nameof(ExecutingArguments),
            typeof(string),
            typeof(GridViewTile),
            new PropertyMetadata(default(string)));


        /// <summary>
        /// Parent GridViewTileGroup that this belongs to, if applicable
        /// </summary>
        public GridViewTileGroup GroupParent
        {
            get => (GridViewTileGroup)GetValue(GroupParentProperty);
            set => SetValue(GroupParentProperty, value);
        }

        DependencyProperty GroupParentProperty = DependencyProperty.Register(
            nameof(GroupParent),
            typeof(GridViewTileGroup),
            typeof(GridViewTile),
            new PropertyMetadata(null));

        /// <summary>
        /// Whether this item belongs to a "Linked Folder"
        /// </summary>
        public bool IsLinkedFolder
        {
            get => (bool)GetValue(IsLinkedFolderProperty);
            set => SetValue(IsLinkedFolderProperty, value);
        }

        DependencyProperty IsLinkedFolderProperty = DependencyProperty.Register(
            nameof(IsLinkedFolder),
            typeof(bool),
            typeof(GridViewTile),
            new PropertyMetadata(false, new PropertyChangedCallback(OnIsLinkedFolderChanged)));

        private static void OnIsLinkedFolderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            GridViewTile gridViewTile = d as GridViewTile;
            bool? newIsLinkedFolder = e.NewValue as bool?;

            if (newIsLinkedFolder == null)
            {
                return;
            }
            else if (newIsLinkedFolder == true)
            {
                gridViewTile.LinkedFolderImage.Visibility = Visibility.Visible;
                gridViewTile.MenuUnlinkOption.Visibility = Visibility.Visible;
                gridViewTile.MenuRemoveOption.Visibility = Visibility.Collapsed;
            }
            else if (newIsLinkedFolder == false)
            {
                gridViewTile.LinkedFolderImage.Visibility = Visibility.Collapsed;
                gridViewTile.MenuUnlinkOption.Visibility = Visibility.Collapsed;
                gridViewTile.MenuRemoveOption.Visibility = Visibility.Visible;
            }
        }

        /// <summary>
        /// NEW-STYLE LINKED FOLDER (user request): the tile represents ONE folder and clicking
        /// it opens the folder's contents INSIDE LauncherX (in-app browser with Back/Forward,
        /// copy/paste/rename/delete — edits apply to the real folder). Unlike the legacy
        /// IsLinkedFolder (which flattened the folder's contents into the grid), this keeps a
        /// single tile and shows the linked-folder badge.
        /// </summary>
        public bool IsAppFolderLink
        {
            get => (bool)GetValue(IsAppFolderLinkProperty);
            set => SetValue(IsAppFolderLinkProperty, value);
        }

        DependencyProperty IsAppFolderLinkProperty = DependencyProperty.Register(
            nameof(IsAppFolderLink),
            typeof(bool),
            typeof(GridViewTile),
            new PropertyMetadata(false, new PropertyChangedCallback(OnIsAppFolderLinkChanged)));

        private static void OnIsAppFolderLinkChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            GridViewTile gridViewTile = d as GridViewTile;
            bool linked = (bool)e.NewValue;
            // Show the same "link" badge the legacy linked items use.
            gridViewTile.LinkedFolderImage.Visibility = linked ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// Whether to minimise LauncherX after launching an item (destination — Taskbar or
        /// System tray — is resolved at launch time by MainWindow.MinimiseAfterItemLaunch)
        /// </summary>
        public bool MinimiseOnItemLaunch
        {
            get => (bool)GetValue(MinimiseOnItemLaunchProperty);
            set => SetValue(MinimiseOnItemLaunchProperty, value);
        }

        DependencyProperty MinimiseOnItemLaunchProperty = DependencyProperty.Register(
            nameof(MinimiseOnItemLaunch),
            typeof(bool),
            typeof(GridViewTile),
            new PropertyMetadata(default(bool)));

        // Methods

        /// <summary>
        /// Highlights the control by drawing a border around it.
        /// RING FIX (2026-08-30): the old brush looked up AccentFillColorDefaultBrush — a THEME
        /// RESOURCE that resolves to null under this app's custom look. A null BorderBrush
        /// kills the BorderBrush reference entirely, so the later UnhighlightControl could not
        /// restore the tile's own hairline stroke and every launched tile stayed BARE (its
        /// 1px outline vanished — read as a "yellow halo" around the clicked item). A tile's
        /// outline must therefore NEVER be removed at runtime: highlight = a visible neutral
        /// grey frame, unhighlight = back to the XAML hairline colour.
        /// </summary>
        public void HighlightControl()
        {
            // Keep the XAML-declared hairline brush instance alive (only restyle its colour) —
            // assigning any other brush (or null) makes the frame unrestorable after unhighlight.
            if (ControlBorder != null)
            {
                if (ControlBorder.BorderBrush is Microsoft.UI.Xaml.Media.SolidColorBrush restBrush)
                {
                    restBrush.Color = Windows.UI.Color.FromArgb(0xFF, 0x6E, 0x6E, 0x6E);
                }
                else
                {
                    ControlBorder.BorderBrush =
                        new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x6E, 0x6E, 0x6E));
                }
            }
        }

        /// <summary>
        /// Unhighlights the control by removing the border around it
        /// </summary>
        public void UnhighlightControl()
        {
            // Restore the XAML hairline colour on the SAME brush instance — the stroke must
            // always come back (user: a launched item must not end up without its outline).
            if (ControlBorder != null)
            {
                if (ControlBorder.BorderBrush is Microsoft.UI.Xaml.Media.SolidColorBrush restBrush)
                {
                    restBrush.Color = Windows.UI.Color.FromArgb(0x6E, 0x80, 0x80, 0x80);
                }
                else
                {
                    ControlBorder.BorderBrush =
                        new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0x6E, 0x80, 0x80, 0x80));
                }
            }
        }

        /// <summary>
        /// Show the "drop here to create a group" affordance and highlight the control.
        /// NOTE (group-creation fix): this used to OPEN a MenuFlyout as the indicator — a
        /// popup that sits on the top layer and STOLE the drop from the tile underneath
        /// (the drop landed on the popup, so GridViewTile_Drop never fired and no group was
        /// created). Now the affordance is the highlight alone — pure overlay, no popup.
        /// </summary>
        public void ShowCreateGroupIndicator()
        {
            HighlightControl();
        }

        /// <summary>
        /// Hide the "drop here to create a group" affordance and unhighlight the control.
        /// </summary>
        public void HideCreateGroupIndicator()
        {
            UnhighlightControl();
        }

        /// <summary>
        /// Method that prepares this control to be a child of a GridViewTileGroup
        /// </summary>
        public void AssociateGroup(GridViewTileGroup gridViewTileGroup)
        {
            this.GroupParent = gridViewTileGroup;
            MenuRemoveGroupOption.Visibility = Visibility.Visible;
        }

        /// <summary>
        /// Method that unassociates this control with the GridViewTileGroup
        /// </summary>
        public void UnassociateGroup()
        {
            this.GroupParent = null;
            MenuRemoveGroupOption.Visibility = Visibility.Collapsed;
            // Leaving a folder: drop the dialog-only sizing flags so a tile returned to the
            // main grid follows the main grid's card layout and icon-scale slider again
            // (UseDialogSizing made its icon ignore the scale setting permanently).
            UseDialogSizing = false;
            IconScaleAppliedToCard = false;
        }

        // Helper functions
        /// <summary>
        /// Determines if a given path belongs to that of a file or folder
        /// </summary>
        /// <param name="path">Path of file/folder</param>
        /// <returns>Returns true if path is a folder, false otherwise</returns>
        /// <exception cref="ArgumentNullException">Thrown when no path argument is input.</exception>
        private bool IsPathDirectory(string path)
        {
            if (path == null) throw new ArgumentNullException("path");
            path = path.Trim();

            if (Directory.Exists(path))
                return true;

            if (File.Exists(path))
                return false;

            // neither file nor directory exists. guess intention

            // if has trailing slash then it's a directory
            if (new[] { "\\", "/" }.Any(x => path.EndsWith(x)))
                return true; // ends with slash

            // if has extension then its a file; directory otherwise
            return string.IsNullOrWhiteSpace(Path.GetExtension(path));
        }

        /// <summary>
        /// Method to start the process associated with this GridViewTile
        /// </summary>
        public async Task StartAssociatedProcess(bool runAsAdmin = false)
        {
            // APP FOLDER LINK (user request): clicking a linked folder opens the folder's
            // contents INSIDE LauncherX (in-app browser) instead of launching anything —
            // so the launch pipeline (process start, minimise-on-launch) is skipped.
            if (this.IsAppFolderLink)
            {
                try { App.MainWindow?.OpenFolderInAppBrowser(ExecutingPath); } catch { }
                await Task.Delay(150);
                GridView linkedParentGrid = this.Parent as GridView ?? GetHostingGridView();
                if (linkedParentGrid != null && linkedParentGrid.SelectionMode == ListViewSelectionMode.Single)
                {
                    UnhighlightControl();
                    linkedParentGrid.SelectedItem = null;
                }
                return;
            }

            // Try to start the executing path
            try
            {
                ProcessStartInfo processStartInfo = new ProcessStartInfo { FileName = ExecutingPath, UseShellExecute = true, Arguments = ExecutingArguments };
                if (runAsAdmin == true)
                {
                    processStartInfo.Verb = "runas";
                }
                Process.Start(processStartInfo);

                // Track usage for recent/most-used item lists (persisted via UserSettingsClass)
                UserSettingsClass.RecordItemLaunch(ExecutingPath);

                // LAUNCH VISUAL RESET FIRST (Close-Group-Card switch): if the group-card dialog
                // is about to be closed by the launch-minimise, the dialog's grid is cleared and
                // this tile's Parent disappears — so the highlight/selection cleanup must run
                // BEFORE the minimise, not in the post-delay tail below.
                try
                {
                    GridView immediateParent = this.Parent as GridView;
                    UnhighlightControl();
                    if (immediateParent != null &&
                        immediateParent.SelectionMode == ListViewSelectionMode.Single)
                    {
                        immediateParent.SelectedItem = null;
                    }
                }
                catch { }

                // If successful, minimise LauncherX (Taskbar or System tray — Settings) if needed
                if (this.MinimiseOnItemLaunch)
                {
                    App.MainWindow.MinimiseAfterItemLaunch();
                }
            }
            catch
            {
                // Use a MessageDialog to show the error message
                // We use MessageeDialog because if this GridViewTile is in a group, we can't launch a second ContentDialog
                MessageDialog messageDialog = new MessageDialog("If you are attempting to run this item as an administrator, check that it is possible to do so in the first place. " +
                                  "Finally, check that the file/folder has not been moved or deleted.", "Error running item");
                WinRT.Interop.InitializeWithWindow.Initialize(messageDialog, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));

                await messageDialog.ShowAsync();
            }

            // Unselect this item, only if parent gridview is single select
            await Task.Delay(500);
            GridView parentGridView = this.Parent as GridView;

            if (parentGridView == null)
            {
                return;
            }

            if (parentGridView.SelectionMode == ListViewSelectionMode.Single)
            {
                UnhighlightControl();
                parentGridView.SelectedItem = null;
            }
        }

        /// <summary>
        /// Removes this item from the parent GridView
        /// </summary>
        public void RemoveFromGridView()
        {
            // Remove this group
            GridView parentGridView = this.Parent as GridView;
            if (parentGridView != null)
            {
                parentGridView.Items.Remove(this);
            }
        }

        // CUSTOM SELECTION VISUAL (multi-select): the GridViewItem container uses a bare
        // template (no built-in checkbox), so standalone tiles render their own checkbox
        // overlay — empty square when unselected, orange with a tick when selected — matching
        // the group card's CheckMarkBorder style.
        private Border _selectionBorder;
        private FontIcon _selectionIcon;
        // Corner radius of the multi-select checkbox overlay — synced with the item's own
        // corner radius (feature 6: the checkbox's TOP-RIGHT corner matches the card's).
        private double _selectionCornerRadius = 6;

        /// <summary>
        /// Lazily creates the checkbox overlay inside the tile.
        /// </summary>
        private void EnsureSelectionVisual()
        {
            if (_selectionBorder != null)
            {
                return;
            }

            _selectionBorder = new Border
            {
                Name = "SelectionCheckBox",
                Width = 26,
                Height = 26,
                Margin = new Thickness(0, 6, 6, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                // Only the TOP-RIGHT corner is rounded (feature 6): the checkbox sits flush
                // in the card's top-right corner, so its top-right radius matches the card.
                CornerRadius = new CornerRadius(0, Math.Clamp(_selectionCornerRadius, 0, 13), 0, 0),
                BorderBrush = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0x9E, 0x8A, 0x8A, 0x8A)),
                BorderThickness = new Thickness(2),
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xB3, 0x1C, 0x1C, 0x20)),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false // taps must reach the card (GridView selection)
            };
            _selectionIcon = new FontIcon
            {
                Glyph = "\uE73E",
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White),
                Visibility = Visibility.Collapsed
            };
            _selectionBorder.Child = _selectionIcon;
            TilePanel.Children.Add(_selectionBorder);
            // Make sure the checkbox draws ABOVE everything else in the tile (the hover halo
            // and any later-added overlays).
            Microsoft.UI.Xaml.Controls.Canvas.SetZIndex(_selectionBorder, 10);
        }

        /// <summary>
        /// Resolves the GridView that currently HOSTS this tile by walking up the visual tree:
        /// for tiles inside a group card that is the group dialog's ItemsGridView, for top-level
        /// tiles it is MainWindow.ItemsGridView. Selection visuals must follow the HOSTING grid,
        /// not the main window's grid, otherwise dialog multi-select overlays misbehave.
        /// </summary>
        private GridView GetHostingGridView()
        {
            try
            {
                Microsoft.UI.Xaml.DependencyObject walker = this;
                while (walker != null)
                {
                    walker = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(walker);
                    if (walker is GridView gv)
                    {
                        return gv;
                    }
                }
            }
            catch { }
            return App.MainWindow?.ItemsGridView;
        }

        /// <summary>
        /// Shows the empty checkbox square (multi-select on) or hides the overlay entirely
        /// (multi-select off). Mirrors GridViewTileGroup.SetMultiSelectMode.
        /// </summary>
        /// <summary>The border that paints the tile (the visible card).</summary>
        public FrameworkElement CardElement => ControlBorder;

        /// <summary>The tile CARD's visible rectangle in window-content coordinates.</summary>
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
                // NOTE: the hover halo is deliberately NOT hidden here anymore (user request:
                // mouse-hover must keep working while multi-select is on). The checkbox overlay
                // is added to TilePanel after HoverHalo, so it draws on top of the sheen.
                if (!enabled)
                {
                    if (_selectionBorder != null)
                    {
                        _selectionBorder.Visibility = Visibility.Collapsed;
                    }
                    return;
                }

                EnsureSelectionVisual();
                // NO-CHROME container: the built-in GridViewItem checkboxes no longer exist, so
                // read the selected state from the HOSTING grid (dialog grid for tiles inside a
                // group, main window grid otherwise).
                GridView hostGrid = GetHostingGridView();
                bool selected = hostGrid != null && hostGrid.SelectedItems.Contains(this);
                ApplySelectionVisual(selected);
            }
            catch { }
        }

        /// <summary>
        /// Refreshes the overlay to reflect the tile's selected state (orange + tick when
        /// selected, empty square otherwise). No-op outside multi-select mode.
        /// </summary>
        public void UpdateSelectionVisual(bool selected)
        {
            try
            {
                // HOSTING grid, not the MAIN window grid: for tiles inside a group dialog
                // the multi-select state lives on the dialog's own ItemsGridView, and the
                // main window grid may be in Single mode at that time (bug: overlay never
                // showed for group-dialog tiles).
                GridView hostGrid = GetHostingGridView();
                bool multi = hostGrid != null &&
                    hostGrid.SelectionMode == ListViewSelectionMode.Multiple;
                if (!multi)
                {
                    if (_selectionBorder != null)
                    {
                        _selectionBorder.Visibility = Visibility.Collapsed;
                    }
                    return;
                }

                EnsureSelectionVisual();
                ApplySelectionVisual(selected);
            }
            catch { }
        }

        private void ApplySelectionVisual(bool selected)
        {
            _selectionBorder.Background = selected
                ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE8, 0x7A, 0x1E))
                : new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xB3, 0x1C, 0x1C, 0x20));
            _selectionBorder.BorderBrush = selected
                ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE8, 0x7A, 0x1E))
                : new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0x9E, 0x8A, 0x8A, 0x8A));
            bool wasVisible = _selectionBorder.Visibility == Visibility.Visible;
            _selectionBorder.Visibility = Visibility.Visible;
            bool wasTick = _selectionIcon.Visibility == Visibility.Visible;
            _selectionIcon.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;

            // SPRING POP (beautification): when the box fills with the orange tick, scale the
            // checkbox 1.0 -> 1.15 -> 1.0 with a soft back-ease so the selection reads as a
            // playful pop instead of a flat colour swap. Only on the SELECT transition.
            if (selected && (!wasVisible || !wasTick))
            {
                try
                {
                    Microsoft.UI.Xaml.Media.Animation.Storyboard sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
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
                    Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(pop, _selectionBorder);
                    Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(
                        pop, "(UIElement.RenderTransform).(ScaleTransform.ScaleX)");
                    if (_selectionBorder.RenderTransform is not ScaleTransform)
                    {
                        _selectionBorder.RenderTransform = new ScaleTransform
                        {
                            CenterX = 13,
                            CenterY = 13
                        };
                    }
                    sb.Children.Add(pop);
                    sb.Children.Add(new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
                    {
                        From = 0.7,
                        To = 1.0,
                        Duration = new Duration(System.TimeSpan.FromMilliseconds(240)),
                        EasingFunction = new Microsoft.UI.Xaml.Media.Animation.BackEase
                        {
                            Amplitude = 0.9,
                            EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut
                        }
                    });
                    Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(sb.Children[1], _selectionBorder);
                    Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(
                        sb.Children[1], "(UIElement.RenderTransform).(ScaleTransform.ScaleY)");
                    sb.Begin();
                }
                catch { }
            }
        }

        /// <summary>
        /// Check if we should allow clicking interaction with this item, based on the selection mode of the parent GridView
        /// </summary>
        /// <returns>true if GridView is single select</returns>
        private bool IsInteractionEnabled()
        {
            // NULL-SAFE HOST LOOKUP (right-click fix): the old code used this.Parent directly —
            // during container recycling / drag-reorder the parent can transiently be null and
            // the NullReferenceException killed the whole RightTapped handler, so the context
            // menu silently did not appear (user had to click several times). Use the robust
            // visual-tree walk and treat "no host" as interactive.
            GridView parentGridView = GetHostingGridView();
            if (parentGridView == null)
            {
                return true;
            }
            if (parentGridView.SelectionMode == ListViewSelectionMode.Single)
            {
                return true;
            }
            return false;
        }

        // Event handlers
        // For event handlers relating to left/right clicking the GridViewTile,
        // we only enable them if the parent GridView has "Single" selection mode,
        // as if we are in multiselect, we want the users to be able to select multiple items
        private void GridViewTileControl_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            // NO press feedback on tiles at all (user request: the yellow/accent ring that
            // appeared around a clicked item WHILE it launched must not exist). The old
            // press-paint relied on the launch path clearing it ~500ms after StartAssociatedProcess,
            // so every single-click launch painted a yellow ring around the item for the whole
            // launch moment. Hover already shows the glass halo — nothing is lost visually.
            // (Released/CaptureLost below still run UnhighlightControl so any stray frame from
            // other HighlightControl callers is still cleared.)
        }

        // ================= GLASS HOVER HALO (user request: hovering any item must light a
        // glassy sheen that follows the pointer, with the GROUP CARD corner radius) =================
        // The halo Border lives in GridViewTile.xaml (x:Name="HoverHalo"). It is a pure
        // IsHitTestVisible=False overlay — the pointer events below belong to the tile itself,
        // so taps/drag/selection behaviour is untouched. The radial highlight is repositioned
        // in ApplyHoverHalo on EVERY pointer move (old rect de-highlighted first), so exactly
        // one tile glows at a time and the glow visibly slides across the grid. Radius follows
        // the "Group box corner radius" setting via SetHoverHaloRadius (MainWindow pushes the
        // value to every tile wherever it pushes it to the group cards).

        private RadialGradientBrush _haloBrush;
        private bool _needsHaloRefresh;

        /// <summary>
        /// Shows/moves/refreshes the glass halo on this tile. Builds the radial highlight brush
        /// lazily (device-independent 0..1 MappingMode so it stretches with the tile), then
        /// repositions the glow centre under the pointer on every move.
        /// </summary>
        private void ApplyHoverHalo(PointerRoutedEventArgs e)
        {
            try
            {
                // MULTI-SELECT: the halo stays ON (user request). It used to be suppressed here
                // on the theory that a glow implies "this will launch"; in practice the tile then
                // had no hover feedback at all while selecting, because the MainWindow-level
                // overlay only lights the middle of a tile (60px edge dead-zone). The checkbox
                // overlay is drawn AFTER HoverHalo in TilePanel, so it still reads clearly on top.

                // LAZY BUILD: the brush cannot be a static XAML resource — the gradient must be
                // positioned per-move in device-independent units. We rebuild the brush every
                // time the Border is re-templated (e.g. when the GridView re-uses a container
                // after a click — the HoverHalo Border is brand new, so any prior brush
                // assignment is lost; the lazy null check is the recovery path).
                if (HoverHalo.Background is not RadialGradientBrush)
                {
                    _haloBrush = new RadialGradientBrush
                    {
                        MappingMode = BrushMappingMode.RelativeToBoundingBox,
                        SpreadMethod = GradientSpreadMethod.Pad,
                        // Slightly off-centre origin so the sheen reads as a 3D light sweep.
                        GradientOrigin = new Windows.Foundation.Point(0.5, 0.45)
                    };
                    _haloBrush.GradientStops.Add(new GradientStop
                    {
                        Color = Windows.UI.Color.FromArgb(0x3E, 0xFF, 0xFF, 0xFF),
                        Offset = 0.0
                    });
                    _haloBrush.GradientStops.Add(new GradientStop
                    {
                        Color = Windows.UI.Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF),
                        Offset = 0.55
                    });
                    _haloBrush.GradientStops.Add(new GradientStop
                    {
                        Color = Windows.UI.Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF),
                        Offset = 1.0
                    });
                    HoverHalo.Background = _haloBrush;
                }

                if (e != null && HoverHalo.Background is RadialGradientBrush brush)
                {
                    // De-highlight the PREVIOUS tile's halo first so at most one tile glows at a
                    // time and the sheen visibly slides from card to card with the pointer.
                    App.MainWindow?.DehighlightHoverHalo();

                    Windows.Foundation.Point p = e.GetCurrentPoint(HoverHalo).Position;
                    brush.Center = new Windows.Foundation.Point(
                        Math.Clamp(p.X / Math.Max(1, HoverHalo.ActualWidth), 0, 1),
                        Math.Clamp(p.Y / Math.Max(1, HoverHalo.ActualHeight), 0, 1));
                    brush.RadiusX = 0.85;
                    brush.RadiusY = 0.85;
                }

                HoverHalo.Visibility = Visibility.Visible;
                HoverHalo.Opacity = 1;
                App.MainWindow?.HighlightHoverHalo(this);
            }
            catch { }
        }

        /// <summary>
        /// Hides this tile's halo (pointer left, capture lost, or multiselect turned on).
        /// </summary>
        public void HideHoverHalo()
        {
            try
            {
                if (HoverHalo != null)
                {
                    HoverHalo.Visibility = Visibility.Collapsed;
                }
            }
            catch { }
        }

        /// <summary>
        /// Called from MainWindow.ItemsGridView_PointerMoved. Tile-level PointerEntered does not
        /// fire on GridViewTile when it is hosted inside a GridViewItem container on the main
        /// grid, so the parent grid calls this directly. Re-uses the same hover-halo plumbing
        /// as the in-tile handler.
        /// </summary>
        public void ApplyHoverHaloFromGrid(Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                if (HoverHalo == null) return;
                if (HoverHalo.Background is not RadialGradientBrush)
                {
                    _haloBrush = new RadialGradientBrush
                    {
                        MappingMode = BrushMappingMode.RelativeToBoundingBox,
                        SpreadMethod = GradientSpreadMethod.Pad,
                        GradientOrigin = new Windows.Foundation.Point(0.5, 0.45)
                    };
                    _haloBrush.GradientStops.Add(new GradientStop
                    {
                        Color = Windows.UI.Color.FromArgb(0x3E, 0xFF, 0xFF, 0xFF),
                        Offset = 0.0
                    });
                    _haloBrush.GradientStops.Add(new GradientStop
                    {
                        Color = Windows.UI.Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF),
                        Offset = 0.55
                    });
                    _haloBrush.GradientStops.Add(new GradientStop
                    {
                        Color = Windows.UI.Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF),
                        Offset = 1.0
                    });
                    HoverHalo.Background = _haloBrush;
                }
                if (e != null && HoverHalo.Background is RadialGradientBrush brush)
                {
                    var p = e.GetCurrentPoint(HoverHalo).Position;
                    brush.Center = new Windows.Foundation.Point(
                        Math.Clamp(p.X / Math.Max(1, HoverHalo.ActualWidth), 0, 1),
                        Math.Clamp(p.Y / Math.Max(1, HoverHalo.ActualHeight), 0, 1));
                    brush.RadiusX = 0.85;
                    brush.RadiusY = 0.85;
                }
                if (HoverHalo.Visibility != Visibility.Visible)
                    HoverHalo.Visibility = Visibility.Visible;
                if (HoverHalo.Opacity < 1) HoverHalo.Opacity = 1;
                App.MainWindow?.HighlightHoverHalo(this);
                if (_needsHaloRefresh) _needsHaloRefresh = false;
            }
            catch { }
        }

        /// <summary>
        /// Updates only the brush CENTER (and the halo visibility) without touching the
        /// halo-keeper timer. Called from MainWindow.ItemsGridView_PointerMoved dozens of
        /// times per second — calling the full ApplyHoverHalo would hide + show the halo
        /// each tick and make it flicker.
        /// </summary>
        public void UpdateHaloPositionFromGrid(Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
        {
            try
            {
                if (HoverHalo == null) return;
                if (HoverHalo.Background is RadialGradientBrush brush && e != null)
                {
                    var p = e.GetCurrentPoint(HoverHalo).Position;
                    brush.Center = new Windows.Foundation.Point(
                        Math.Clamp(p.X / Math.Max(1, HoverHalo.ActualWidth), 0, 1),
                        Math.Clamp(p.Y / Math.Max(1, HoverHalo.ActualHeight), 0, 1));
                }
                if (HoverHalo.Visibility != Visibility.Visible)
                    HoverHalo.Visibility = Visibility.Visible;
                if (HoverHalo.Opacity < 1) HoverHalo.Opacity = 1;
            }
            catch { }
        }

        /// <summary>
        /// Keeps the halo's corner radius in sync with the "Group box corner radius" setting so
        /// the hover sheen always matches the group cards' rounding (user request).
        /// UNIFORM RADIUS (user: standalone tiles and group cards must share ONE radius):
        /// the tile's own card Border (ControlBorder) is rounded with the SAME value, not
        /// the small fixed ControlCornerRadius theme resource — so a standalone tile and a
        /// group card sit side by side with identical rounding.
        /// </summary>
        public void SetHoverHaloRadius(double radius)
        {
            try
            {
                // Feature 6: the multi-select checkbox inherits the same radius (clamped to
                // half the 26px box) so its top-right corner matches the card's rounding.
                _selectionCornerRadius = Math.Clamp(Math.Max(0, radius), 0, 13);
                if (_selectionBorder != null)
                {
                    _selectionBorder.CornerRadius = new CornerRadius(0, _selectionCornerRadius, 0, 0);
                }
                if (HoverHalo != null)
                {
                    HoverHalo.CornerRadius = new CornerRadius(Math.Max(0, radius));
                }
                // UNIFORM CARD RADIUS: round the tile's own body with the same setting value.
                if (ControlBorder != null)
                {
                    ControlBorder.CornerRadius = new CornerRadius(Math.Max(0, radius));
                }
            }
            catch { }
        }

        private void GridViewTileControl_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            // Root-control handler (events bubble from every child): move the glass sheen under
            // the pointer. Runs in EVERY selection mode — the halo is a pure hover affordance
            // (IsHitTestVisible=False overlay) and must keep following the pointer while the
            // user is multi-selecting (user request). Selection behaviour is untouched: clicks
            // are still routed by the GridView / the Tapped handlers, which stay gated.
            ApplyHoverHalo(e);
        }

        private void GridViewTileControl_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            // Pointer just entered the tile. Light the halo AND start the keeper timer
            // unconditionally — the timer keeps Opacity=1 even when the pointer is
            // parked (PointerMoved only fires on movement, so without the timer the halo
            // dims out within a few hundred ms as WinUI 3 repositions visual state).
            ApplyHoverHalo(e);
            if (_needsHaloRefresh) _needsHaloRefresh = false;
            StartHaloKeeper();
        }

        private void GridViewTileControl_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
        {
            UnhighlightControl();
            // DO NOT hide the hover halo on capture-lost — the chrome watchdog in the
            // group dialog re-paints layout every 500ms which steals capture even while
            // the pointer is still inside the tile, and we'd see the halo blink out.
            // PointerExitedRoot is the only signal that may legitimately hide the halo
            // (the pointer truly left the tile's bounding box).
        }

        private Microsoft.UI.Dispatching.DispatcherQueueTimer _haloKeeper;

        private void StartHaloKeeper()
        {
            try
            {
                if (_haloKeeper != null)
                {
                    _haloKeeper.Start();
                    return;
                }
                var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                if (dq == null) return;
                _haloKeeper = dq.CreateTimer();
                _haloKeeper.Interval = TimeSpan.FromMilliseconds(100);
                _haloKeeper.IsRepeating = true;
                int tickCount = 0;
                _haloKeeper.Tick += (s, e) =>
                {
                    try
                    {
                        tickCount++;
                        if (HoverHalo == null) return;
                        if (HoverHalo.Visibility != Visibility.Visible)
                            HoverHalo.Visibility = Visibility.Visible;
                        if (HoverHalo.Opacity < 1)
                            HoverHalo.Opacity = 1;
                    }
                    catch { }
                };
                _haloKeeper.Start();
            }
            catch { }
        }

        private void StopHaloKeeper()
        {
            try
            {
                if (_haloKeeper != null) _haloKeeper.Stop();
            }
            catch { }
        }

        private void GridViewTileControl_PointerExitedRoot(object sender, PointerRoutedEventArgs e)
        {
            // Pointer truly left this tile — turn the halo off. The keeper timer is
            // also stopped so it cannot resurrect the halo. A subsequent PointerEntered
            // (on this tile or another) will start the timer again as needed.
            try
            {
                StopHaloKeeper();
                HideHoverHalo();
            }
            catch { }
        }

        private void GridViewTileControl_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            // Unconditional clear (no IsInteractionEnabled gate): the gate reads this.Parent and
            // could fail at the exact moment the clear is needed, leaving the frame stuck.
            UnhighlightControl();
        }

        private async void GridViewTileControl_Tapped(object sender, TappedRoutedEventArgs e)
        {
            // Feature 1: Ctrl/Shift+click routes into multi-select (main grid or the open
            // group-dialog grid) instead of launching the item.
            bool ctrlDown = Microsoft.UI.Input.InputKeyboardSource
                .GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            bool shiftDown = Microsoft.UI.Input.InputKeyboardSource
                .GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

            if (ctrlDown || shiftDown)
            {
                try
                {
                    GridView hostGrid = GetHostingGridView();
                    if (hostGrid != null && hostGrid.Tag is Controls.GridViewItems.GridViewTileGroup)
                    {
                        // Tile inside the OPEN group dialog.
                        (hostGrid.Tag as Controls.GridViewItems.GridViewTileGroup)?.HandleDialogModifierClick(this, ctrlDown, shiftDown);
                    }
                    else
                    {
                        App.MainWindow?.HandleModifierClick(this, ctrlDown, shiftDown);
                    }
                }
                catch { }
                e.Handled = true;
                return;
            }

            // In multi-select mode a plain tap just refreshes the anchor — the NATIVE
            // GridView already toggled the tile's selection during pointer processing
            // (log-proven: SelectedItems already contains the tile when Tapped fires;
            // toggling again here would deselect it). Never launches.
            try
            {
                GridView host = GetHostingGridView();
                if (host != null && host.SelectionMode == ListViewSelectionMode.Multiple)
                {
                    if (host.Tag is Controls.GridViewItems.GridViewTileGroup dialogGroup)
                    {
                        dialogGroup.SetDialogMultiSelectAnchor(this);
                    }
                    else
                    {
                        App.MainWindow?.SetMultiSelectAnchor(this);
                    }
                    e.Handled = true;
                    return;
                }
            }
            catch { }

            // If the user prefers double-click to open (Issue #33/13), ignore single taps.
            if (IsInteractionEnabled() && !UserSettingsClass.OpenOnDoubleClick)
            {
                await StartAssociatedProcess();
                // After launch the GridView may recycle the container; the HoverHalo Border is
                // re-templated to a fresh instance with no Background. Re-apply the halo on the
                // NEXT pointer-move so it is built eagerly (the user's pointer is still inside
                // the tile after a tap, so PointerMoved will fire as soon as it moves a pixel).
                _needsHaloRefresh = true;
            }
        }

        private async void GridViewTileControl_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            // Only act when double-click-to-open is enabled (Issue #33/13).
            if (IsInteractionEnabled() && UserSettingsClass.OpenOnDoubleClick)
            {
                await StartAssociatedProcess();
            }
        }

        private void GridViewTileControl_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            try
            {
                ShowTileContextMenu(e.GetPosition(TilePanel));
                e.Handled = true;
            }
            catch
            {
                // NEVER let an exception here swallow the context menu (user: sometimes the
                // menu needed several right-clicks) — fall back to the plain show.
                try { ((MenuFlyout)FlyoutBase.GetAttachedFlyout(TilePanel)).ShowAt(TilePanel); } catch { }
            }
        }

        /// <summary>
        /// SECOND right-click trigger (user: the menu sometimes needed several clicks): WinUI 3
        /// occasionally suppresses RightTapped (pointer capture / container press state /
        /// virtualization). ContextRequested is the dedicated context-menu event and fires for
        /// the same physical right-click — ContextMenuDedup makes the double trigger harmless.
        /// </summary>
        private void GridViewTileControl_ContextRequested(object sender, ContextRequestedEventArgs e)
        {
            try
            {
                Windows.Foundation.Point pos = e.TryGetPosition(TilePanel, out Windows.Foundation.Point p)
                    ? p
                    : new Windows.Foundation.Point(TilePanel.ActualWidth / 2, TilePanel.ActualHeight / 2);
                ShowTileContextMenu(pos);
                e.Handled = true;
            }
            catch { }
        }

        private void ShowTileContextMenu(Windows.Foundation.Point positionInTile)
        {
            try
            {
                // MULTI-SELECT STAYS ON (user request: right-clicking while several items are
                // selected used to EXIT multi-select, so the selection was lost before any
                // batch action could run). While multi-select is active the per-tile menu now
                // offers the BATCH options instead: "Add to group" (creates a folder from the
                // selection) when eligible tiles are selected, and always the batch
                // remove/open entries. ESC (or the MultiSelect toggle) still exits the mode.
                GridView hostGrid = GetHostingGridView();
                if (hostGrid != null && hostGrid.SelectionMode == ListViewSelectionMode.Multiple)
                {
                    // Only the MAIN window's grid has the batch flow (inside the group dialog
                    // the dialog's own three-dot menu already provides batch actions).
                    if (hostGrid.Tag is Controls.GridViewItems.GridViewTileGroup)
                    {
                        // Multi-select inside the OPEN GROUP DIALOG: keep the mode, open the
                        // NORMAL per-item menu (the dialog's batch actions live in its ⋯ menu).
                        MenuOpenOption.Visibility = Visibility.Visible;
                        MenuRemoveOption.Visibility = Visibility.Visible;
                        MenuEditOption.Visibility = Visibility.Visible;
                        ShowRightClickMenu(positionInTile);
                        return;
                    }

                    // MAIN GRID multi-select: show a batch menu instead of exiting.
                    ShowMultiSelectContextMenu(positionInTile);
                    return;
                }

                // Single-select mode: restore the menu's default option visibility before showing
                // (a previous multi-select show may have hidden some of them).
                MenuOpenOption.Visibility = Visibility.Visible;
                MenuRemoveOption.Visibility = Visibility.Visible;
                MenuEditOption.Visibility = Visibility.Visible;

                if (IsInteractionEnabled() == false)
                {
                    return;
                }

                // Implement right click menu
                // Rename options based on the ExecutingPath
                if (ExecutingPath.StartsWith("http://") || ExecutingPath.StartsWith("https://"))
                {
                    // This item belongs to a website
                    MenuOpenOptionIcon.Glyph = "\uE774";
                    MenuOpenOption.Text = "Open website";
                    MenuOpenLocOption.Visibility = Visibility.Collapsed;
                    MenuAdminOption.Visibility = Visibility.Collapsed;
                    MenuRemoveGroupOption.Text = "Remove website from group";
                    MenuRemoveOption.Text = "Remove website from LauncherX";
                }
                else if (IsAppFolderLink)
                {
                    // App folder link: "Open" opens the in-app browser.
                    MenuOpenOptionIcon.Glyph = "\uE8DA";
                    MenuOpenOption.Text = "Open folder in LauncherX";
                    MenuOpenLocOption.Text = "Open folder location";
                    MenuRemoveGroupOption.Text = "Remove folder from group";
                    MenuRemoveOption.Text = "Remove folder from LauncherX";
                    MenuAdminOption.Visibility = Visibility.Collapsed;
                }
                else if (IsPathDirectory(ExecutingPath))
                {
                    MenuOpenOptionIcon.Glyph = "\uE8DA";
                    MenuOpenOption.Text = "Open folder";
                    MenuOpenLocOption.Text = "Open folder location";
                    MenuRemoveGroupOption.Text = "Remove folder from group";
                    MenuRemoveOption.Text = "Remove folder from LauncherX";
                    MenuAdminOption.Visibility = Visibility.Collapsed;
                }
                else
                {
                    MenuOpenOptionIcon.Glyph = "\uE8E5";
                    MenuOpenOption.Text = "Open file";
                    MenuOpenLocOption.Text = "Open file location";
                    MenuRemoveGroupOption.Text = "Remove file from group";
                    MenuRemoveOption.Text = "Remove file from LauncherX";
                    MenuAdminOption.Visibility = Visibility.Visible;
                }

                ShowRightClickMenu(positionInTile);
            }
            catch
            {
                // NEVER let an exception here swallow the context menu — fall back to a plain show.
                try { ((MenuFlyout)FlyoutBase.GetAttachedFlyout(TilePanel)).ShowAt(TilePanel); } catch { }
            }
        }

        // ================= RELIABLE CONTEXT MENU (user: the right-click menu sometimes did
        // not appear and needed several clicks) =================
        // Two fixes: (1) the flyout is shown on a deferred dispatcher tick — showing it
        // SYNCHRONOUSLY inside RightTapped raced with the GridView finishing its own
        // right-tap/selection pipeline and the popup could be dismissed before rendering;
        // (2) the placement flips to TOP when there is not enough room below the pointer, so
        // the menu is never squeezed against the bottom window edge.

        private void ShowRightClickMenu(Windows.Foundation.Point positionInTile)
        {
            // DEDUP: RightTapped AND ContextRequested both fire for one physical right-click —
            // only the first trigger within the dedup window shows the menu.
            if (!Classes.ContextMenuDedup.ShouldShow())
            {
                return;
            }
            Classes.ContextMenuDedup.MarkShown();
            try
            {
                MenuFlyout flyout = (MenuFlyout)FlyoutBase.GetAttachedFlyout(TilePanel);
                var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                if (dispatcher == null)
                {
                    flyout.ShowAt(TilePanel, positionInTile);
                    ForceArrowCursorOnFlyout(flyout);
                    return;
                }
                dispatcher.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
                {
                    try
                    {
                        flyout.ShowAt(TilePanel, BuildFlyoutShowOptions(positionInTile));
                        ForceArrowCursorOnFlyout(flyout);
                    }
                    catch { }
                });
            }
            catch { }
        }

        /// <summary>
        /// MULTI-SELECT BATCH MENU (user request: right-clicking a selected tile while
        /// multi-select is active must KEEP the selection and offer batch actions — the
        /// selection must not be thrown away). Builds a fresh MenuFlyout with:
        ///   - "Add N items to group" (only when at least one SELECTED tile is groupable:
        ///     not a group card, not a linked-folder item — the same eligibility rule as the
        ///     ⋯ menu's entry),
        ///   - "Open N items",
        ///   - "Remove N from LauncherX",
        /// plus a FALLBACK to the plain per-item menu when nothing is selected (RELIABILITY,
        /// user: after several batch-Opens the right-click sometimes went dead — the menu
        /// must never silently do nothing).
        /// </summary>
        private void ShowMultiSelectContextMenu(Windows.Foundation.Point positionInTile)
        {
            if (!Classes.ContextMenuDedup.ShouldShow())
            {
                return;
            }
            Classes.ContextMenuDedup.MarkShown();
            try
            {
                List<object> selected = App.MainWindow.ItemsGridView.SelectedItems.ToList();
                if (selected.Count == 0)
                {
                    // FALLBACK: nothing selected — show the normal per-item menu.
                    MenuOpenOption.Visibility = Visibility.Visible;
                    MenuRemoveOption.Visibility = Visibility.Visible;
                    MenuEditOption.Visibility = Visibility.Visible;
                    ShowRightClickMenu(positionInTile);
                    return;
                }

                int groupableCount = 0;
                foreach (object item in selected)
                {
                    if (item is GridViewTile t && !t.IsLinkedFolder)
                    {
                        groupableCount++;
                    }
                }

                MenuFlyout flyout = new MenuFlyout();

                if (groupableCount > 0)
                {
                    MenuFlyoutItem addGroup = new MenuFlyoutItem
                    {
                        Text = groupableCount == 1 ? "Add to group" : "Add " + groupableCount + " items to group",
                        Icon = new FontIcon { Glyph = "\uE8F4" }
                    };
                    addGroup.Click += (s, args) =>
                    {
                        try { App.MainWindow?.AddSelectedItemsToNewGroup(); } catch { }
                    };
                    flyout.Items.Add(addGroup);
                    flyout.Items.Add(new MenuFlyoutSeparator());
                }

                MenuFlyoutItem openAll = new MenuFlyoutItem
                {
                    Text = selected.Count == 1 ? "Open" : "Open " + selected.Count + " items",
                    Icon = new FontIcon { Glyph = "\uE8E5" }
                };
                openAll.Click += (s, args) =>
                {
                    try { App.MainWindow?.OpenSelectedItems(); } catch { }
                };
                flyout.Items.Add(openAll);

                MenuFlyoutItem removeAll = new MenuFlyoutItem
                {
                    Text = selected.Count == 1 ? "Remove from LauncherX" : "Remove " + selected.Count + " items from LauncherX",
                    Icon = new FontIcon { Glyph = "\uE74D" }
                };
                removeAll.Click += (s, args) =>
                {
                    try { App.MainWindow?.RemoveSelectedItems(); } catch { }
                };
                flyout.Items.Add(removeAll);

                flyout.ShowAt(TilePanel, BuildFlyoutShowOptions(positionInTile));
                ForceArrowCursorOnFlyout(flyout);
            }
            catch { }
        }

        /// <summary>
        /// RESIZE-CURSOR FIX (user: right after right-click the cursor showed the SIZE
        /// arrows until the pointer moved): the pointer sat on the popup's resize edge.
        /// Pin the Arrow cursor on the flyout's popup for its whole lifetime.
        /// </summary>
        private void ForceArrowCursorOnFlyout(MenuFlyout flyout)
        {
            try
            {
                flyout.Opened -= TileFlyout_Opened_ForceArrow;
                flyout.Opened += TileFlyout_Opened_ForceArrow;
            }
            catch { }
        }

        private void TileFlyout_Opened_ForceArrow(object sender, object e)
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
        /// Positions the context menu at the pointer, opening UPWARDS when there is not enough
        /// room below the pointer. The "room" is measured against the GROUP DIALOG CARD when
        /// the tile lives inside an open group dialog (user: the menu used to spill outside
        /// the dialog card), and against the window otherwise.
        /// </summary>
        private FlyoutShowOptions BuildFlyoutShowOptions(Windows.Foundation.Point positionInTile)
        {
            FlyoutShowOptions options = new FlyoutShowOptions { Position = positionInTile };
            try
            {
                const double estimatedMenuHeight = 340; // ~9 entries incl. separators
                FrameworkElement boundsOwner = App.MainWindow?.Content as FrameworkElement;
                try
                {
                    // Inside a group dialog → keep the menu within the dialog card.
                    GridView hostGrid = GetHostingGridView();
                    if (hostGrid?.Tag is GridViewTileGroup group && group.DialogCardContent != null)
                    {
                        boundsOwner = group.DialogCardContent;
                    }
                }
                catch { }

                double roomBelow = double.MaxValue;
                if (boundsOwner != null && App.MainWindow != null)
                {
                    Windows.Foundation.Point tileTopLeftInWindow =
                        TilePanel.TransformToVisual(App.MainWindow.Content).TransformPoint(new Windows.Foundation.Point(0, 0));
                    Windows.Foundation.Point ownerBottomInWindow = boundsOwner.TransformToVisual(App.MainWindow.Content)
                        .TransformPoint(new Windows.Foundation.Point(0, boundsOwner.ActualHeight));
                    roomBelow = ownerBottomInWindow.Y - (tileTopLeftInWindow.Y + positionInTile.Y);
                }
                options.Placement = roomBelow < estimatedMenuHeight
                    ? FlyoutPlacementMode.Top
                    : FlyoutPlacementMode.Bottom;
            }
            catch
            {
                options.Placement = FlyoutPlacementMode.Bottom;
            }
            return options;
        }

        // Event handlers for right click menu options
        private async void MenuOpenOption_Click(object sender, RoutedEventArgs e)
        {
            NotifyHostDialogOfMenuClick();
            // Start the process
            await StartAssociatedProcess();
        }

        private async void MenuAdminOption_Click(object sender, RoutedEventArgs e)
        {
            NotifyHostDialogOfMenuClick();
            // Start the process as admin
            await StartAssociatedProcess(true);
        }

        private async void MenuOpenLocOption_Click(object sender, RoutedEventArgs e)
        {
            NotifyHostDialogOfMenuClick();
            // Try to open file location
            try
            {
                Process.Start(new ProcessStartInfo { FileName = "explorer.exe", UseShellExecute = true, Arguments = "/select, " + ExecutingPath });
            }
            catch
            {
                // Show error message if unable to open file location
                // Use a MessageDialog to show the error message
                MessageDialog messageDialog = new MessageDialog("Unable to open location on disk. Check that the file/folder has not been moved or deleted, or try again later.",
                    "Error opening location");
                WinRT.Interop.InitializeWithWindow.Initialize(messageDialog, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));

                await messageDialog.ShowAsync();
            }
        }

        /// <summary>
        /// POPUP-CLICK GRACE (user: "About inside the group dialog" still closed the dialog):
        /// tells the hosting group dialog that a CONTEXT-MENU entry of this tile was just
        /// clicked — the click physically landed on a popup, so the dialog's outside-click
        /// dismissal must ignore it (the flyout closes at press-time, so popup-list-based
        /// exemption loses the race; this stamp is race-proof). No-op outside a group dialog.
        /// </summary>
        private void NotifyHostDialogOfMenuClick()
        {
            try
            {
                GridView hostGrid = GetHostingGridView();
                if (hostGrid?.Tag is Controls.GridViewItems.GridViewTileGroup dialogGroup)
                {
                    dialogGroup.NotifyDialogPopupInteraction();
                }
            }
            catch { }
        }

        private void MenuAboutOption_Click(object sender, RoutedEventArgs e)
        {
            // ABOUT (user request): replaces the hover tooltip — a details popup for the item.
            // POPUP, NOT CONTENTDIALOG (user: clicking About inside an open group card used to
            // CLOSE the group card — only one ContentDialog can be open per XamlRoot). A
            // light-dismiss Popup opened later renders ON TOP of the open group dialog, so the
            // group card stays open underneath. Clicking outside the popup dismisses it.
            NotifyHostDialogOfMenuClick();
            try
            {
                // Resolve the item type.
                bool isWebsite = (ExecutingPath ?? "").StartsWith("http://") || (ExecutingPath ?? "").StartsWith("https://");
                string type = isWebsite
                    ? "Website"
                    : IsAppFolderLink
                        ? "Linked folder (opens inside LauncherX)"
                        : IsPathDirectory(ExecutingPath)
                            ? "Folder"
                            : "File";

                // Usage statistics (recorded by RecordItemLaunch on every successful launch).
                int launchCount = 0;
                string lastLaunched = "never";
                try
                {
                    if (UserSettingsClass.ItemUsageMap.TryGetValue(ExecutingPath ?? "", out UserSettingsClass.ItemUsageRecord rec))
                    {
                        launchCount = rec.Count;
                        lastLaunched = rec.LastUsedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                    }
                }
                catch { }

                StackPanel BuildRow(string header, string value, bool selectable = false)
                {
                    TextBlock valueBlock = new TextBlock
                    {
                        Text = string.IsNullOrWhiteSpace(value) ? "-" : value,
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = selectable,
                        FontSize = 13
                    };
                    StackPanel row = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 0, 0, 10) };
                    row.Children.Add(new TextBlock
                    {
                        Text = header,
                        FontSize = 11,
                        Opacity = 0.6,
                        Margin = new Thickness(0, 0, 0, 1)
                    });
                    row.Children.Add(valueBlock);
                    return row;
                }

                StackPanel rows = new StackPanel { Orientation = Orientation.Vertical };
                rows.Children.Add(BuildRow("Name", DisplayText));
                rows.Children.Add(BuildRow("Type", type));
                rows.Children.Add(BuildRow("Location", ExecutingPath, selectable: true));
                if (!string.IsNullOrWhiteSpace(ExecutingArguments))
                {
                    rows.Children.Add(BuildRow("Arguments", ExecutingArguments, selectable: true));
                }
                rows.Children.Add(BuildRow("Times launched", launchCount.ToString()));
                rows.Children.Add(BuildRow("Last launched", lastLaunched));

                Button closeButton = new Button
                {
                    Content = "Close",
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Style = Microsoft.UI.Xaml.Application.Current.Resources["AccentButtonStyle"] as Style,
                    Margin = new Thickness(0, 6, 0, 0)
                };

                StackPanel cardContent = new StackPanel { Orientation = Orientation.Vertical };
                cardContent.Children.Add(new TextBlock
                {
                    Text = "About item",
                    FontSize = 18,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Margin = new Thickness(0, 0, 0, 14)
                });
                cardContent.Children.Add(rows);
                cardContent.Children.Add(closeButton);

                Border card = new Border
                {
                    Width = 420,
                    Padding = new Thickness(20),
                    CornerRadius = new CornerRadius(12),
                    Background = Microsoft.UI.Xaml.Application.Current.Resources["SolidBackgroundFillColorBaseBrush"] as Brush,
                    BorderBrush = Microsoft.UI.Xaml.Application.Current.Resources["ControlStrokeColorSecondaryBrush"] as Brush,
                    BorderThickness = new Thickness(1),
                    Child = cardContent
                };

                Popup popup = new Popup { IsLightDismissEnabled = true, Child = card };
                popup.XamlRoot = this.XamlRoot ?? App.MainWindow.Content.XamlRoot;
                closeButton.Click += (s, args) => { try { popup.IsOpen = false; } catch { } };

                // Centre the card over the window once its real size is known.
                card.Loaded += (s, args) =>
                {
                    try
                    {
                        double windowW = App.MainWindow?.Bounds.Width ?? 800;
                        double windowH = App.MainWindow?.Bounds.Height ?? 600;
                        popup.HorizontalOffset = Math.Max(0, (windowW - card.ActualWidth) / 2.0);
                        popup.VerticalOffset = Math.Max(0, (windowH - card.ActualHeight) / 2.0);
                    }
                    catch { }
                };
                popup.IsOpen = true;
            }
            catch { }
        }

        private void MenuRemoveOption_Click(object sender, RoutedEventArgs e)
        {
            NotifyHostDialogOfMenuClick();
            // MULTI-SELECT BATCH REMOVE (user: right-click on multi-selected items inside a
            // group must remove ALL selected items).
            GridView hostGrid = GetHostingGridView();
            if (hostGrid != null &&
                hostGrid.Tag is Controls.GridViewItems.GridViewTileGroup &&
                hostGrid.SelectionMode == ListViewSelectionMode.Multiple &&
                hostGrid.SelectedItems.Count > 0)
            {
                // Allow undoing the removal (undo/redo feature)
                _ = App.MainWindow?.PushUndoSnapshotAsync();

                List<object> selected = hostGrid.SelectedItems.Cast<object>().ToList();
                foreach (object item in selected)
                {
                    hostGrid.Items.Remove(item);
                }

                // Leave multi-select mode after the batch removal
                try
                {
                    hostGrid.SelectedItems.Clear();
                    hostGrid.SelectionMode = ListViewSelectionMode.Single;
                    if (hostGrid.Tag is Controls.GridViewItems.GridViewTileGroup dialogGroup)
                    {
                        dialogGroup.NotifyMultiSelectExited();
                    }
                }
                catch { }

                App.MainWindow?.UpdateItemCounts();
                App.MainWindow?.SaveItems();
                return;
            }

            // Allow undoing the removal (undo/redo feature)
            _ = App.MainWindow?.PushUndoSnapshotAsync();

            // Remove this item
            GridView parentGridView = this.Parent as GridView;
            if (parentGridView != null)
            {
                parentGridView.Items.Remove(this);
                // Persist so the removal survives (and can be undone after a restart)
                App.MainWindow?.SaveItems();
            }
        }

        private void MenuRemoveGroupOption_Click(object sender, RoutedEventArgs e)
        {
            NotifyHostDialogOfMenuClick();
            // MULTI-SELECT BATCH UNGROUP (user: right-click "Remove from group" on several
            // selected items inside a group moves them ALL back to the main grid).
            GridView hostGrid = GetHostingGridView();
            if (hostGrid != null &&
                hostGrid.Tag is Controls.GridViewItems.GridViewTileGroup &&
                hostGrid.SelectionMode == ListViewSelectionMode.Multiple &&
                hostGrid.SelectedItems.Count > 1)
            {
                // Allow undoing the un-grouping (undo/redo feature)
                _ = App.MainWindow?.PushUndoSnapshotAsync();

                List<object> selected = hostGrid.SelectedItems.Cast<object>().ToList();
                GridView mainWindowGridView = App.MainWindow.ItemsGridView;
                foreach (object item in selected)
                {
                    if (item is GridViewTile tile)
                    {
                        hostGrid.Items.Remove(tile);
                        tile.UnassociateGroup();
                        mainWindowGridView.Items.Add(tile);
                    }
                }

                // Leave multi-select mode after the batch move
                try
                {
                    hostGrid.SelectedItems.Clear();
                    hostGrid.SelectionMode = ListViewSelectionMode.Single;
                    if (hostGrid.Tag is Controls.GridViewItems.GridViewTileGroup dialogGroup)
                    {
                        dialogGroup.NotifyMultiSelectExited();
                    }
                }
                catch { }

                App.MainWindow?.UpdateItemCounts();
                App.MainWindow?.SaveItems();
                return;
            }

            // Allow undoing the un-grouping (undo/redo feature)
            _ = App.MainWindow?.PushUndoSnapshotAsync();

            // Remove this item from the group
            GridView tileGroupGridView = this.Parent as GridView;
            if (tileGroupGridView != null)
            {
                tileGroupGridView.Items.Remove(this);
            }

            // Add this item to the GridView in MainWindow
            GridView mainWindowGridViewSingle = App.MainWindow.ItemsGridView;
            UnassociateGroup();
            mainWindowGridViewSingle.Items.Add(this);

            // Persist so the move survives (and can be undone after a restart)
            App.MainWindow?.SaveItems();

        }
        private void MenuUnlinkOption_Click(object sender, RoutedEventArgs e)
        {
            NotifyHostDialogOfMenuClick();
            // Allow undoing the unlink (undo/redo feature)
            _ = App.MainWindow?.PushUndoSnapshotAsync();

            // Find all items in LauncherX that are part of linked folders
            List<UserControl> launcherXItems = new List<UserControl>();

            foreach (UserControl userControl in App.MainWindow.ItemsGridView.Items.Cast<UserControl>())
            {
                launcherXItems.Add(userControl);
            }

            List<GridViewTile> linkedFolderGridViewTiles = UserSettingsClass.FindAllLinkedFolderGridViewTiles(launcherXItems);

            // Get the linked folder associated with this GridViewTile
            string linkedFolder = Path.GetDirectoryName(ExecutingPath);
            App.MainWindow.multiFileSystemWatcher.WatchedPaths.Remove(linkedFolder);

            // Unlink all GridViewTiles with this linked folder
            foreach (GridViewTile linkedTile in linkedFolderGridViewTiles)
            {
                if (Path.GetDirectoryName(linkedTile.ExecutingPath) == linkedFolder)
                {
                    linkedTile.IsLinkedFolder = false;
                }
                
            }

            this.IsLinkedFolder = false;
        }

        // This section handles events for the EditItemWindow and its associated functions
        private string TempCustomImagePath = "";
        private EditItemWindow editItemWindow;
        private void MenuEditOption_Click(object sender, RoutedEventArgs e)
        {
            NotifyHostDialogOfMenuClick();
            // Show the EditItemWindow
            editItemWindow = new EditItemWindow();
            editItemWindow.EditDialogImage.Source = this.ImageSource;
            editItemWindow.EditDisplayTextTextBox.Text = this.DisplayText;
            TempCustomImagePath = this.CustomImagePath;

            // Show the launch args section only if this is a file
            if (!this.ExecutingPath.StartsWith("https://") && !this.ExecutingPath.StartsWith("http://") && IsPathDirectory(this.ExecutingPath) == false)
            {
                editItemWindow.EditLaunchArgsTextBox.Visibility = Visibility.Visible;
                editItemWindow.LaunchArgsTextBlock.Visibility = Visibility.Visible;
                editItemWindow.EditLaunchArgsTextBox.Text = this.ExecutingArguments;
            }

            // Hook up event handlers
            editItemWindow.EditIconBtn.Click += EditItemWindow_EditIconBtn_Click;
            editItemWindow.ResetIconBtn.Click += EditItemWindow_ResetIconBtn_Click;
            editItemWindow.SaveBtn.Click += SaveBtn_Click;
            editItemWindow.Closed += EditItemWindow_Closed;

            // Show the window
            UIFunctionsClass.CreateModalWindow(editItemWindow, App.MainWindow);
        }

        private void EditItemWindow_Closed(object sender, WindowEventArgs args)
        {
            editItemWindow = null;
        }

        private void SaveBtn_Click(object sender, RoutedEventArgs e)
        {
            // Allow undoing the edit (undo/redo feature). Fire-and-forget: the snapshot
            // captures the tile's PRE-edit props, then the edit is applied.
            _ = App.MainWindow?.PushUndoSnapshotAsync();

            // Update props of this GridViewTile
            this.DisplayText = editItemWindow.EditDisplayTextTextBox.Text;
            this.ImageSource = editItemWindow.EditDialogImage.Source as BitmapImage;
            this.CustomImagePath = TempCustomImagePath;

            // Update launch args only if file
            // Show the launch args section only if this is a file
            if (!this.ExecutingPath.StartsWith("https://") && !this.ExecutingPath.StartsWith("http://") && IsPathDirectory(this.ExecutingPath) == false)
            {
                this.ExecutingArguments = editItemWindow.EditLaunchArgsTextBox.Text;
            }

            // If this GridViewTile belongs to a GridViewTileGroup, update its preview
            if (this.GroupParent != null)
            {
                this.GroupParent.UpdatePreview();
            }

            // Persist so the edit survives (and can be undone after a restart)
            App.MainWindow?.SaveItems();

            // Close the editItemWindow
            editItemWindow.Close();
        }

        private void EditItemWindow_EditIconBtn_Click(object sender, RoutedEventArgs e)
        {
            // Let the user select an image file
            System.Windows.Forms.OpenFileDialog openFileDialog = new System.Windows.Forms.OpenFileDialog();
            openFileDialog.DereferenceLinks = false;
            openFileDialog.Multiselect = false;
            openFileDialog.Filter = "Image Files|*.jpg;*.jpeg;*.png;*.tif;*.tiff;*.bmp;*.ico";

            // When the user select the image
            if (openFileDialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                // Get the file's image
                string filePath = openFileDialog.FileName;

                // Set the image source of the EditDialogImage
                BitmapImage bitmapImage = new BitmapImage();
                bitmapImage.UriSource = new Uri(filePath, UriKind.Absolute);
                editItemWindow.EditDialogImage.Source = bitmapImage;
                TempCustomImagePath = filePath;
            }

        }

        private async void EditItemWindow_ResetIconBtn_Click(object sender, RoutedEventArgs e)
        {
            // Depending on the executable path, reset the icon in different ways
            if (this.ExecutingPath.StartsWith("http"))
            {
                // Website
                // Get the icon of the website
                BitmapImage websiteIcon = IconHelpers.GetWebsiteIcon(this.ExecutingPath);
                editItemWindow.EditDialogImage.Source = websiteIcon;
            }
            else if (IsPathDirectory(this.ExecutingPath))
            {
                // Folder
                BitmapImage folderIcon = await IconHelpers.GetFolderIcon(this.ExecutingPath);
                editItemWindow.EditDialogImage.Source = folderIcon;
            }
            else if (IsPathDirectory(this.ExecutingPath) == false)
            {
                // File
                editItemWindow.EditDialogImage.Source = await IconHelpers.GetFileIcon(this.ExecutingPath);
            }

            TempCustomImagePath = "";
        }
    }
}
