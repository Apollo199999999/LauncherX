using LauncherXWinUI.Classes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WinUIEx;

namespace LauncherXWinUI
{
    /// <summary>
    /// Partial of MainWindow holding TAB MANAGEMENT (Issue #33 feature 3): the tab strip
    /// (rebuild + active-pill styling), tab switching (save current, load target), and the
    /// add/rename/remove tab dialogs including the data-directory renumbering that keeps
    /// tab indices contiguous after a removal.
    /// </summary>
    public sealed partial class MainWindow : WinUIEx.WindowEx
    {
        // TABS (Issue #33 feature 3)

        // Guard so programmatic changes to the tab strip selection don't trigger a tab switch.
        private bool _suppressTabSelectionChanged = false;

        /// <summary>
        /// Rebuilds the tab strip ListView from UserSettingsClass.Tabs and selects the current tab.
        /// </summary>
        private void RebuildTabStrip()
        {
            _suppressTabSelectionChanged = true;

            TabListView.Items.Clear();
            _tabPills.Clear();
            for (int i = 0; i < UserSettingsClass.Tabs.Count; i++)
            {
                TabListView.Items.Add(BuildTabItem(UserSettingsClass.Tabs[i], i));
            }

            int index = UserSettingsClass.CurrentTabIndex;
            if (index < 0 || index >= TabListView.Items.Count)
            {
                index = 0;
            }
            TabListView.SelectedIndex = index;

            // PILL TABS (beautification): style the active capsule.
            StyleTabPills();

            _suppressTabSelectionChanged = false;
        }

        /// <summary>
        /// Builds a single tab strip item: the tab name plus a small close (Ã—) button. The close
        /// button is hidden when only one tab remains so the user can't delete the last tab.
        /// BEAUTIFICATION: modern pill styling â€” the active tab gets a soft accent-tinted
        /// capsule (radius 14) while inactive tabs are ghost/quiet.
        /// </summary>
        private FrameworkElement BuildTabItem(string tabName, int index)
        {
            // Pill container: the accent capsule is applied when the tab is the selected one.
            // LARGER TABS (user request #4): taller pill, bigger text, roomier padding.
            Border pill = new Border
            {
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(16, 7, 12, 7),
                VerticalAlignment = VerticalAlignment.Center
            };

            StackPanel panel = new StackPanel { Orientation = Orientation.Horizontal };

            TextBlock label = new TextBlock
            {
                Text = tabName,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 15
            };
            panel.Children.Add(label);

            // Close button (hidden if this is the only tab)
            Button closeBtn = new Button
            {
                Margin = new Thickness(10, 0, 0, 0),
                Padding = new Thickness(2),
                Width = 26,
                Height = 26,
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)),
                BorderThickness = new Thickness(0),
                Content = new LauncherXWinUI.Classes.VectorSnappedIcon { Family = "CrossRound", FontSize = 14 },
                Visibility = UserSettingsClass.Tabs.Count > 1 ? Visibility.Visible : Visibility.Collapsed
            };
            closeBtn.Click += (s, e) => RemoveTab(index);
            panel.Children.Add(closeBtn);

            // Double-tap the label to rename the tab
            label.DoubleTapped += async (s, e) => await RenameTab(index);

            // Feature 4: right-click the tab ? context menu with Rename.
            MenuFlyout renameFlyout = new MenuFlyout();
            MenuFlyoutItem renameItem = new MenuFlyoutItem
            {
                Text = "Rename",
                Icon = new FontIcon { Glyph = "\uE8AC" }
            };
            renameItem.Click += (s, e) => _ = RenameTab(index);
            renameFlyout.Items.Add(renameItem);
            panel.ContextFlyout = renameFlyout;

            pill.Child = panel;

            // Tag the pill so RebuildTabStrip can restyle the active one after selecting.
            pill.Tag = index;
            _tabPills.Add(pill);

            return pill;
        }

        // Pill borders of the tab strip (for active-tab restyling).
        private readonly List<Border> _tabPills = new List<Border>();

        /// <summary>
        /// Applies the modern pill look (user request #12): the ACTIVE tab is a clean rounded
        /// capsule with NO ghost rectangle around it; INACTIVE tabs carry a soft shadow-ish
        /// pill even without hover. The old GridViewItem "ghost rectangle" comes from the
        /// ListView's default item container chrome â€” restyled away below via RebuildTabStrip's
        /// container style (see BuildTabItem host).
        /// </summary>
        private void StyleTabPills()
        {
            try
            {
                // CLEAN EDGES (user request #9): very low-alpha fills rendered ragged
                // (per-pixel dithering on the antialiased rounded corners). Higher-alpha
                // SOLID fills keep the pill shape crisp while still reading as quiet.
                bool dark = Content is FrameworkElement root && root.ActualTheme == ElementTheme.Dark;
                Windows.UI.Color activeFill = dark
                    ? Windows.UI.Color.FromArgb(0xFF, 0x4A, 0x4A, 0x52)
                    : Windows.UI.Color.FromArgb(0xFF, 0xE2, 0xE2, 0xE6);
                Windows.UI.Color inactiveFill = dark
                    ? Windows.UI.Color.FromArgb(0xFF, 0x36, 0x36, 0x3C)
                    : Windows.UI.Color.FromArgb(0xFF, 0xEC, 0xEC, 0xF0);

                foreach (Border pill in _tabPills)
                {
                    bool active = TabListView.Items.IndexOf(TabListView.SelectedItem) is int selIdx &&
                         pill.Tag is int tagIdx && tagIdx == selIdx;
                    if (active)
                    {
                        // ACTIVE: clean solid capsule â€” no border, no outer rectangle.
                        pill.Background = new SolidColorBrush(activeFill);
                        pill.BorderThickness = new Thickness(0);
                        pill.Opacity = 1.0;
                    }
                    else
                    {
                        // INACTIVE: solid quiet pill always visible (user request).
                        pill.Background = new SolidColorBrush(inactiveFill);
                        pill.BorderThickness = new Thickness(0);
                        pill.Opacity = 1.0;
                    }
                    if (pill.Child is StackPanel sp && sp.Children.Count > 0 && sp.Children[0] is TextBlock tb)
                    {
                        tb.FontWeight = active
                            ? Microsoft.UI.Text.FontWeights.SemiBold
                            : Microsoft.UI.Text.FontWeights.Normal;
                        tb.Opacity = 1.0;
                    }
                }
            }
            catch { }
        }

        private async void TabListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // PILL TABS: restyle the capsules whenever the selection moves.
            StyleTabPills();

            // FOLDER BROWSER: the browser is a per-tab session view â€” close it when the tab
            // changes so the new tab always shows the launcher grid.
            try { if (FolderBrowserHost.Visibility == Visibility.Visible) CloseFolderBrowser(); } catch { }

            if (_suppressTabSelectionChanged)
            {
                return;
            }

            int newIndex = TabListView.SelectedIndex;
            if (newIndex < 0 || newIndex == UserSettingsClass.CurrentTabIndex)
            {
                return;
            }

            await SwitchToTab(newIndex);
        }

        /// <summary>
        /// Saves the current tab's items, switches the active tab, and loads the new tab's items.
        /// </summary>
        private async Task SwitchToTab(int newIndex)
        {
            // Persist the current tab first
            await UserSettingsClass.SaveLauncherXItems(ItemsGridView.Items, UserSettingsClass.CurrentTabIndex);

            // Switch active tab and persist the choice
            UserSettingsClass.CurrentTabIndex = newIndex;
            UserSettingsClass.WriteSettingsFile();

            // Reload items for the new tab (no artificial delays ï¿½ with many items the load
            // itself is the cost; the loading overlay already communicates progress).
            LoadingDialog.Visibility = Visibility.Visible;

            List<UserControl> controls = await UserSettingsClass.LoadLauncherXItems(newIndex);
            DeserialiseListToGridViewItems(controls);
            UpdateItemCounts();

            // Linked-folder watches cover every tab, not only the one that was active at startup.
            SyncLinkedFolderWatchers();

            // STAGGERED ENTRANCE (beautification): the new tab's cards glide in.
            this.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, AnimateCardsIn);

            LoadingDialog.Visibility = Visibility.Collapsed; StopLoadingShimmer();
        }

        private async void AddTabButton_Click(object sender, RoutedEventArgs e)
        {
            // Ask for a name for the new tab
            TextBox nameBox = new TextBox { PlaceholderText = "Tab name", Text = "New tab" };
            ContentDialog dialog = new ContentDialog
            {
                XamlRoot = Container.XamlRoot,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                Title = "Add a new tab",
                PrimaryButtonText = "Add",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                Content = nameBox
            };

            ContentDialogResult result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            // Allow undoing the tab addition (undo/redo feature)
            await PushUndoSnapshotAsync();

            string name = string.IsNullOrWhiteSpace(nameBox.Text) ? "New tab" : nameBox.Text.Trim();

            // Save the current tab, then create and switch to the new one
            await UserSettingsClass.SaveLauncherXItems(ItemsGridView.Items, UserSettingsClass.CurrentTabIndex);
            UserSettingsClass.Tabs.Add(name);
            int newIndex = UserSettingsClass.Tabs.Count - 1;
            UserSettingsClass.EnsureTabDirectories();
            UserSettingsClass.WriteSettingsFile();

            RebuildTabStrip();
            await SwitchToTab(newIndex);
            RebuildTabStrip();
        }

        /// <summary>
        /// Renames the tab at the given index via a small dialog.
        /// </summary>
        private async Task RenameTab(int index)
        {
            if (index < 0 || index >= UserSettingsClass.Tabs.Count)
            {
                return;
            }

            TextBox nameBox = new TextBox { Text = UserSettingsClass.Tabs[index] };
            ContentDialog dialog = new ContentDialog
            {
                XamlRoot = Container.XamlRoot,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                Title = "Rename tab",
                PrimaryButtonText = "Rename",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                Content = nameBox
            };

            ContentDialogResult result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(nameBox.Text))
            {
                return;
            }

            // Allow undoing the rename (undo/redo feature)
            await PushUndoSnapshotAsync();

            UserSettingsClass.Tabs[index] = nameBox.Text.Trim();
            UserSettingsClass.WriteSettingsFile();
            RebuildTabStrip();
        }

        /// <summary>
        /// Removes the tab at the given index (and its stored items). The last remaining tab
        /// cannot be removed. Tab data directories are renumbered so they stay contiguous.
        /// </summary>
        private async void RemoveTab(int index)
        {
            if (UserSettingsClass.Tabs.Count <= 1 || index < 0 || index >= UserSettingsClass.Tabs.Count)
            {
                return;
            }

            // Confirm
            ContentDialog confirm = new ContentDialog
            {
                XamlRoot = Container.XamlRoot,
                Style = Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                Title = "Remove tab",
                PrimaryButtonText = "Remove",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Close,
                Content = "Remove the tab \"" + UserSettingsClass.Tabs[index] + "\" and all of its items? This cannot be undone."
            };

            ContentDialogResult result = await confirm.ShowAsync();
            if (result != ContentDialogResult.Primary)
            {
                return;
            }

            // Allow undoing the tab removal (undo/redo feature): the snapshot taken here
            // captures the tab list AND the raw files of every tab (the current tab from
            // the live grid; every other tab ï¿½ including the one being deleted ï¿½ from disk).
            await PushUndoSnapshotAsync();

            // Save the current tab (in case it's not the one being removed) before we shuffle data
            await UserSettingsClass.SaveLauncherXItems(ItemsGridView.Items, UserSettingsClass.CurrentTabIndex);

            // Delete the removed tab's data directory
            try
            {
                string removedDir = UserSettingsClass.GetTabDataDir(index);
                if (System.IO.Directory.Exists(removedDir))
                {
                    System.IO.Directory.Delete(removedDir, true);
                }
            }
            catch { }

            // Shift the data directories of tabs after the removed one down by one, so indices stay contiguous
            for (int i = index; i < UserSettingsClass.Tabs.Count - 1; i++)
            {
                string from = UserSettingsClass.GetTabDataDir(i + 1);
                string to = UserSettingsClass.GetTabDataDir(i);
                try
                {
                    if (System.IO.Directory.Exists(to))
                    {
                        System.IO.Directory.Delete(to, true);
                    }
                    if (System.IO.Directory.Exists(from))
                    {
                        System.IO.Directory.Move(from, to);
                    }
                }
                catch { }
            }

            // Remove from the list and fix up the current index
            UserSettingsClass.Tabs.RemoveAt(index);
            // The data directories were renumbered down by one above, so when the removed
            // tab sat BEFORE the active one the active tab now lives at index - 1. Without
            // this the reload below read the NEXT tab's directory (wrong items, and the
            // next save overwrote it).
            if (index < UserSettingsClass.CurrentTabIndex)
            {
                UserSettingsClass.CurrentTabIndex--;
            }
            if (UserSettingsClass.CurrentTabIndex >= UserSettingsClass.Tabs.Count)
            {
                UserSettingsClass.CurrentTabIndex = UserSettingsClass.Tabs.Count - 1;
            }
            UserSettingsClass.WriteSettingsFile();

            RebuildTabStrip();

            // Reload the (possibly changed) current tab
            List<UserControl> controls = await UserSettingsClass.LoadLauncherXItems(UserSettingsClass.CurrentTabIndex);
            DeserialiseListToGridViewItems(controls);
            UpdateItemCounts();
            SyncLinkedFolderWatchers();

            // STAGGERED ENTRANCE (beautification): cards glide in after a tab removal.
            this.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, AnimateCardsIn);
        }
    }
}
