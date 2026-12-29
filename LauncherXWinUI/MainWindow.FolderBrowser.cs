using LauncherXWinUI.Classes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace LauncherXWinUI
{
    /// <summary>
    /// One entry inside the in-app folder browser: a real file or subfolder of the folder
    /// currently being browsed. Icon is loaded asynchronously (INPC so the template updates).
    /// </summary>
    public class FolderBrowserEntry : INotifyPropertyChanged
    {
        public string Name { get; set; }
        public string FullPath { get; set; }
        public bool IsDirectory { get; set; }

        private BitmapImage _icon;
        public BitmapImage Icon
        {
            get => _icon;
            set { _icon = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon))); }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    /// <summary>
    /// Partial of MainWindow holding the IN-APP FOLDER BROWSER (user request: Linked folders).
    /// Clicking an "app folder link" tile shows the REAL folder's contents here; every
    /// operation (open / rename / copy / cut / paste / delete / new folder) applies directly
    /// to the real folder on disk. Back walks the visit history — going back past the linked
    /// root returns to the launcher grid; Forward re-visits; Up moves to the parent folder.
    /// </summary>
    public sealed partial class MainWindow : WinUIEx.WindowEx
    {
        private string _browserRoot = "";
        private string _browserCurrent = "";
        private readonly Stack<string> _browserBackStack = new Stack<string>();
        private readonly Stack<string> _browserForwardStack = new Stack<string>();

        // In-browser clipboard: real paths + whether the pending operation is a move (cut).
        private List<string> _browserClipboardPaths = new List<string>();
        private bool _browserClipboardMove;

        public ObservableCollection<FolderBrowserEntry> FolderBrowserEntries { get; } =
            new ObservableCollection<FolderBrowserEntry>();

        /// <summary>
        /// Opens the in-app browser rooted at <paramref name="folderPath"/> and shows the
        /// folder's real contents. Called from GridViewTile when an app-folder-link is clicked.
        /// RETURN-TO-GROUP-DIALOG (user: clicking a linked folder INSIDE an open group dialog
        /// opened the browser ABOVE the dialog, and Back then closed the browser leaving the
        /// main grid instead of returning to the still-open group dialog): remember whether a
        /// group dialog was open at browser-open time; Back/X at the linked root then
        /// RE-RAISES that dialog instead of only collapsing the browser host.
        /// </summary>
        public void OpenFolderInAppBrowser(string folderPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
                {
                    Classes.ToastClass.Show("The linked folder no longer exists on disk.", null, null, isError: true);
                    return;
                }
                _browserRoot = folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                _browserBackStack.Clear();
                _browserForwardStack.Clear();

                // REMEMBER + HIDE THE GROUP DIALOG (user: clicking a linked folder INSIDE an
                // open group dialog must show the folder contents ABOVE the dialog, and Back
                // must return to the dialog). The dialog is a ContentDialog whose popup layer
                // renders above ALL page content, so the browser host cannot cover it —
                // instead the dialog is hidden for the browsing session and reopened on Back/X.
                _browserReturnDialog = Controls.GridViewItems.GridViewTileGroup.CurrentlyOpenDialog;
                if (_browserReturnDialog != null)
                {
                    try { _browserReturnDialog.HideGroupDialogForBrowser(); } catch { }
                }
                FolderBrowserHost.Visibility = Visibility.Visible;
                BrowserNavigate(_browserRoot);
            }
            catch { }
        }

        // The group dialog that was open when the folder browser was launched (null when the
        // browser was opened from the MAIN grid) — Back at the linked root returns to it.
        private Controls.GridViewItems.GridViewTileGroup _browserReturnDialog;

        /// <summary>
        /// Closes the browser and returns to the launcher grid (user: leaving the folder
        /// returns the user to the main window).
        /// STALE-SESSION FIX (user: after browsing linked folder 1, closing, then opening
        /// linked folder 2, Back went to folder 1 instead of the main window): the whole
        /// session state must reset here — _browserCurrent used to survive the close, so
        /// the NEXT OpenFolderInAppBrowser pushed it (a folder from the OLD session) onto
        /// the fresh back stack, and Back then navigated to it.
        /// </summary>
        public void CloseFolderBrowser()
        {
            try
            {
                FolderBrowserHost.Visibility = Visibility.Collapsed;
                FolderBrowserEntries.Clear();
                _browserRoot = "";
                _browserCurrent = "";
                _browserBackStack.Clear();
                _browserForwardStack.Clear();
                // Drop the return-to-dialog reference — the next browser session will
                // re-capture whatever dialog is open at THAT time.
                _browserReturnDialog = null;
            }
            catch { }
        }

        /// <summary>
        /// Collapses the browser host and, when the browser was launched from inside an open
        /// group dialog, REOPENS that dialog (user: Back must return the user to the group
        /// dialog they came from, exactly as it was).
        /// Z-ORDER NOTE: the group "dialog" is a ContentDialog whose popup layer always sits
        /// ABOVE page content, so the FolderBrowserHost (plain grid content) could not cover
        /// it. OpenFolderInAppBrowser therefore Hide()s the dialog while the browser is open;
        /// this method re-shows it afterwards through its public OpenGroupDialog re-entry.
        /// </summary>
        private void CloseFolderBrowserAndReturnToDialog()
        {
            Controls.GridViewItems.GridViewTileGroup returnDialog = _browserReturnDialog;
            try
            {
                FolderBrowserHost.Visibility = Visibility.Collapsed;
                FolderBrowserEntries.Clear();
                _browserRoot = "";
                _browserCurrent = "";
                _browserBackStack.Clear();
                _browserForwardStack.Clear();
                _browserReturnDialog = null;
            }
            catch { }
            if (returnDialog != null)
            {
                try
                {
                    returnDialog.ReopenGroupDialogAfterBrowser();
                }
                catch { }
            }
        }

        private void BrowserNavigate(string path)
        {
            try
            {
                path = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (_browserCurrent == path && FolderBrowserEntries.Count > 0) return;
                if (!string.IsNullOrEmpty(_browserCurrent) && _browserCurrent != path)
                {
                    _browserBackStack.Push(_browserCurrent);
                    _browserForwardStack.Clear();
                }
                _browserCurrent = path;
                BrowserRefresh();
            }
            catch { }
        }

        private void BrowserRefresh()
        {
            try
            {
                FolderBrowserEntries.Clear();
                BrowserPathTextBlock.Text = _browserCurrent;
                BrowserEmptyNotice.Visibility = Visibility.Collapsed;

                if (!Directory.Exists(_browserCurrent))
                {
                    Classes.ToastClass.Show("The folder no longer exists. Returning to LauncherX.", null, null, isError: true);
                    // If the browser was opened from a group dialog, close through the dedicated
                    // path so the dialog comes back (CloseFolderBrowser dropped the reference and
                    // left the user on the main grid with the dialog gone).
                    if (_browserReturnDialog != null) CloseFolderBrowserAndReturnToDialog();
                    else CloseFolderBrowser();
                    return;
                }

                // Directories first, then files — both alphabetically (case-insensitive).
                List<string> dirs = Directory.GetDirectories(_browserCurrent)
                    .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase).ToList();
                List<string> files = Directory.GetFiles(_browserCurrent)
                    .Where(f => (new FileInfo(f).Attributes & FileAttributes.System) == 0)
                    .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).ToList();

                foreach (string dir in dirs)
                {
                    FolderBrowserEntries.Add(new FolderBrowserEntry
                    {
                        Name = Path.GetFileName(dir),
                        FullPath = dir,
                        IsDirectory = true
                    });
                }
                foreach (string file in files)
                {
                    FolderBrowserEntries.Add(new FolderBrowserEntry
                    {
                        Name = Path.GetFileName(file),
                        FullPath = file,
                        IsDirectory = false
                    });
                }

                BrowserEmptyNotice.Visibility = FolderBrowserEntries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                BrowserUpdateNavButtons();
                _ = BrowserLoadIconsAsync();
            }
            catch (Exception ex)
            {
                try { Classes.ToastClass.Show("Could not read the folder: " + ex.Message, null, null, isError: true); } catch { }
            }
        }

        /// <summary>
        /// Loads the real file/folder icons in the background (sequential, so the list names
        /// appear instantly and the icons stream in).
        /// </summary>
        private async Task BrowserLoadIconsAsync()
        {
            try
            {
                List<FolderBrowserEntry> snapshot = FolderBrowserEntries.ToList();
                foreach (FolderBrowserEntry entry in snapshot)
                {
                    if (entry.Icon != null) continue;
                    BitmapImage icon = entry.IsDirectory
                        ? await IconHelpers.GetFolderIcon(entry.FullPath)
                        : await IconHelpers.GetFileIcon(entry.FullPath);
                    if (icon != null && FolderBrowserEntries.Contains(entry))
                    {
                        entry.Icon = icon;
                    }
                }
            }
            catch { }
        }

        private void BrowserUpdateNavButtons()
        {
            try
            {
                // BACK IS ALWAYS ENABLED (user request): at the linked root, Back returns to
                // the main launcher window (see BrowserBackButton_Click) — same as the X button.
                BrowserBackButton.IsEnabled = true;
                BrowserForwardButton.IsEnabled = _browserForwardStack.Count > 0;
                bool hasParent = false;
                try
                {
                    string parent = Directory.GetParent(_browserCurrent)?.FullName;
                    hasParent = !string.IsNullOrEmpty(parent) &&
                        parent.TrimEnd(Path.DirectorySeparatorChar).Length >= _browserRoot.Length &&
                        _browserCurrent.Length > _browserRoot.Length;
                }
                catch { }
                BrowserUpButton.IsEnabled = hasParent;
            }
            catch { }
        }

        // ================= Toolbar handlers =================

        private void BrowserBackButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // BACK PAST THE LINKED ROOT RETURNS TO WHERE THE USER CAME FROM (user: from
                // a linked folder inside a GROUP DIALOG, Back must return to that dialog;
                // from the main grid, Back returns to the launcher grid).
                if (_browserBackStack.Count == 0)
                {
                    if (_browserReturnDialog != null)
                    {
                        CloseFolderBrowserAndReturnToDialog();
                    }
                    else
                    {
                        CloseFolderBrowser();
                    }
                    return;
                }
                _browserForwardStack.Push(_browserCurrent);
                _browserCurrent = _browserBackStack.Pop();
                BrowserRefresh();
            }
            catch { }
        }

        private void BrowserForwardButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_browserForwardStack.Count == 0) return;
                _browserBackStack.Push(_browserCurrent);
                _browserCurrent = _browserForwardStack.Pop();
                BrowserRefresh();
            }
            catch { }
        }

        private void BrowserUpButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string parent = Directory.GetParent(_browserCurrent)?.FullName;
                if (string.IsNullOrEmpty(parent)) return;
                parent = parent.TrimEnd(Path.DirectorySeparatorChar);
                if (parent.Length < _browserRoot.Length) return; // never navigate above the linked root
                BrowserNavigate(parent);
            }
            catch { }
        }

        private void BrowserCloseButton_Click(object sender, RoutedEventArgs e)
        {
            // RETURN-TO-GROUP-DIALOG (user: closing the browser opened from inside a group
            // dialog must return to that dialog, not drop the user on the main grid).
            if (_browserReturnDialog != null)
            {
                CloseFolderBrowserAndReturnToDialog();
            }
            else
            {
                CloseFolderBrowser();
            }
        }

        private void BrowserOpenExplorerButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "\"" + _browserCurrent + "\"",
                    UseShellExecute = true
                });
            }
            catch { }
        }

        // ================= Item interactions =================

        private void FolderBrowserList_DoubleTapped(object sender, Microsoft.UI.Xaml.Input.DoubleTappedRoutedEventArgs e)
        {
            try
            {
                if (FolderBrowserGridView.SelectedItem is FolderBrowserEntry entry)
                {
                    BrowserOpenEntry(entry);
                }
            }
            catch { }
        }

        private void BrowserOpenEntry(FolderBrowserEntry entry)
        {
            try
            {
                if (entry.IsDirectory)
                {
                    BrowserNavigate(entry.FullPath);
                }
                else
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = entry.FullPath,
                        UseShellExecute = true
                    });
                }
            }
            catch (Exception ex)
            {
                try { Classes.ToastClass.Show("Could not open the item: " + ex.Message, null, null, isError: true); } catch { }
            }
        }

        private void FolderBrowserList_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
        {
            try
            {
                FolderBrowserEntry entry = null;
                if (e.OriginalSource is FrameworkElement fe)
                {
                    entry = fe.DataContext as FolderBrowserEntry ?? FolderBrowserGridView.ItemFromContainer(fe) as FolderBrowserEntry;
                }
                if (entry == null) return;
                FolderBrowserGridView.SelectedItem = entry;
                ShowFolderBrowserContextMenu(entry, e.GetPosition(FolderBrowserGridView));
                e.Handled = true;
            }
            catch { }
        }

        /// <summary>
        /// SECOND right-click trigger (user: the menu sometimes needed several clicks):
        /// ContextRequested fires for the same physical right-click — the dedup helper in
        /// ShowFolderBrowserContextMenu makes the double trigger harmless.
        /// </summary>
        private void FolderBrowserList_ContextRequested(Microsoft.UI.Xaml.UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs e)
        {
            try
            {
                FolderBrowserEntry entry = null;
                if (e.OriginalSource is FrameworkElement fe)
                {
                    entry = fe.DataContext as FolderBrowserEntry ?? FolderBrowserGridView.ItemFromContainer(fe) as FolderBrowserEntry;
                }
                if (entry == null) return;
                FolderBrowserGridView.SelectedItem = entry;
                Windows.Foundation.Point pos = e.TryGetPosition(FolderBrowserGridView, out Windows.Foundation.Point p)
                    ? p
                    : new Windows.Foundation.Point(FolderBrowserGridView.ActualWidth / 2, FolderBrowserGridView.ActualHeight / 2);
                ShowFolderBrowserContextMenu(entry, pos);
                e.Handled = true;
            }
            catch { }
        }

        /// <summary>
        /// Context menu for a browsed entry: Open / Cut / Copy / Rename / Delete — all applied
        /// to the REAL file/folder on disk (user request).
        /// </summary>
        private void ShowFolderBrowserContextMenu(FolderBrowserEntry entry, Windows.Foundation.Point position)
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
                MenuFlyout menu = new MenuFlyout();

                MenuFlyoutItem open = new MenuFlyoutItem
                {
                    Text = entry.IsDirectory ? "Open folder" : "Open file",
                    Icon = new FontIcon { Glyph = entry.IsDirectory ? "\uE8DA" : "\uE8E5" }
                };
                open.Click += (s, e) => BrowserOpenEntry(entry);
                menu.Items.Add(open);

                MenuFlyoutItem cut = new MenuFlyoutItem { Text = "Cut", Icon = new FontIcon { Glyph = "\uE8C6" } };
                cut.Click += (s, e) => { _browserClipboardPaths = new List<string> { entry.FullPath }; _browserClipboardMove = true; };
                menu.Items.Add(cut);

                MenuFlyoutItem copy = new MenuFlyoutItem { Text = "Copy", Icon = new FontIcon { Glyph = "\uE8C8" } };
                copy.Click += (s, e) => { _browserClipboardPaths = new List<string> { entry.FullPath }; _browserClipboardMove = false; };
                menu.Items.Add(copy);

                MenuFlyoutItem rename = new MenuFlyoutItem { Text = "Rename", Icon = new FontIcon { Glyph = "\uE8AC" } };
                rename.Click += (s, e) => _ = BrowserRenameEntryAsync(entry);
                menu.Items.Add(rename);

                menu.Items.Add(new MenuFlyoutSeparator());

                MenuFlyoutItem delete = new MenuFlyoutItem { Text = "Delete", Icon = new FontIcon { Glyph = "\uE74D" } };
                delete.Click += (s, e) => _ = BrowserDeleteEntriesAsync(new List<string> { entry.FullPath });
                menu.Items.Add(delete);

                // Flip the menu upwards when there is not enough room below the pointer, and
                // show on a deferred dispatcher tick (the synchronous show raced with the
                // ListView's own right-tap pipeline and the popup could be dismissed before
                // it rendered — user: the menu sometimes needed several clicks).
                FlyoutShowOptions BuildOptions()
                {
                    FlyoutShowOptions options = new FlyoutShowOptions { Position = position };
                    try
                    {
                        const double estimatedMenuHeight = 240;
                        double pointerY = position.Y;
                        double listTop = FolderBrowserGridView.TransformToVisual(this.Content).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
                        double roomBelow = this.Bounds.Height - (listTop + pointerY);
                        options.Placement = roomBelow < estimatedMenuHeight ? FlyoutPlacementMode.Top : FlyoutPlacementMode.Bottom;
                    }
                    catch { }
                    return options;
                }

                var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                if (dispatcher == null)
                {
                    menu.ShowAt(FolderBrowserGridView, BuildOptions());
                    return;
                }
                dispatcher.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, () =>
                {
                    try { menu.ShowAt(FolderBrowserGridView, BuildOptions()); } catch { }
                });
            }
            catch { }
        }

        // ================= Mutations (all applied to the REAL folder) =================

        private async Task BrowserRenameEntryAsync(FolderBrowserEntry entry)
        {
            try
            {
                TextBox nameBox = new TextBox { Text = entry.Name, Header = "New name" };
                ContentDialog dialog = new ContentDialog
                {
                    XamlRoot = Container.XamlRoot,
                    Style = Microsoft.UI.Xaml.Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                    Title = "Rename",
                    Content = nameBox,
                    PrimaryButtonText = "Rename",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary
                };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

                string newName = nameBox.Text?.Trim();
                if (string.IsNullOrWhiteSpace(newName) || newName == entry.Name) return;
                string target = Path.Combine(Path.GetDirectoryName(entry.FullPath), newName);
                if (Directory.Exists(target) || File.Exists(target))
                {
                    Classes.ToastClass.Show("An item with that name already exists.", null, null, isError: true);
                    return;
                }
                if (entry.IsDirectory) Directory.Move(entry.FullPath, target);
                else File.Move(entry.FullPath, target);
                BrowserRefresh();
            }
            catch (Exception ex)
            {
                try { Classes.ToastClass.Show("Rename failed: " + ex.Message, null, null, isError: true); } catch { }
            }
        }

        private async Task BrowserDeleteEntriesAsync(List<string> paths)
        {
            try
            {
                ContentDialog dialog = new ContentDialog
                {
                    XamlRoot = Container.XamlRoot,
                    Style = Microsoft.UI.Xaml.Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                    Title = "Delete",
                    Content = new TextBlock
                    {
                        Text = "Permanently delete the selected item(s) from disk?",
                        TextWrapping = TextWrapping.Wrap
                    },
                    PrimaryButtonText = "Delete",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close
                };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

                foreach (string path in paths)
                {
                    if (Directory.Exists(path)) Directory.Delete(path, true);
                    else if (File.Exists(path)) File.Delete(path);
                }
                BrowserRefresh();
            }
            catch (Exception ex)
            {
                try { Classes.ToastClass.Show("Delete failed: " + ex.Message, null, null, isError: true); } catch { }
            }
        }

        private void BrowserNewFolderButton_Click(object sender, RoutedEventArgs e)
        {
            _ = BrowserNewFolderAsync();
        }

        private async Task BrowserNewFolderAsync()
        {
            try
            {
                TextBox nameBox = new TextBox { PlaceholderText = "New folder" };
                ContentDialog dialog = new ContentDialog
                {
                    XamlRoot = Container.XamlRoot,
                    Style = Microsoft.UI.Xaml.Application.Current.Resources["DefaultContentDialogStyle"] as Style,
                    Title = "New folder",
                    Content = nameBox,
                    PrimaryButtonText = "Create",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary
                };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
                string name = nameBox.Text?.Trim();
                if (string.IsNullOrWhiteSpace(name)) return;
                string target = BrowserUniquePath(Path.Combine(_browserCurrent, name), true);
                Directory.CreateDirectory(target);
                BrowserRefresh();
            }
            catch (Exception ex)
            {
                try { Classes.ToastClass.Show("Could not create the folder: " + ex.Message, null, null, isError: true); } catch { }
            }
        }

        private void BrowserPasteButton_Click(object sender, RoutedEventArgs e)
        {
            _ = BrowserPasteAsync();
        }

        /// <summary>
        /// Pastes the in-browser clipboard (cut/copy) into the current folder. When the in-app
        /// clipboard is empty, files/folders on the SYSTEM clipboard are pasted instead.
        /// </summary>
        private async Task BrowserPasteAsync()
        {
            try
            {
                List<string> sources = _browserClipboardPaths.Where(p => Directory.Exists(p) || File.Exists(p)).ToList();

                if (sources.Count == 0)
                {
                    // Fall back to the system clipboard (files/folders copied in Explorer).
                    try
                    {
                        Windows.ApplicationModel.DataTransfer.DataPackageView view =
                            Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
                        if (view.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
                        {
                            var items = await view.GetStorageItemsAsync();
                            sources = items.Select(i => i.Path).ToList();
                            _browserClipboardMove = false; // system copy behaves like paste-copy
                        }
                    }
                    catch { }
                }
                if (sources.Count == 0) return;

                int pasted = 0;
                bool wasMove = _browserClipboardMove;
                foreach (string source in sources)
                {
                    bool isDir = Directory.Exists(source);
                    string target = BrowserUniquePath(
                        Path.Combine(_browserCurrent, Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar))), isDir);
                    if (string.Equals(source.TrimEnd(Path.DirectorySeparatorChar), target, StringComparison.OrdinalIgnoreCase))
                    {
                        continue; // pasting onto itself
                    }
                    if (isDir)
                    {
                        // A directory cannot be copied/moved INTO its own subtree: creating
                        // target under source put the new folder in source's own listing and
                        // the recursive copy walked into it forever.
                        string srcFull = Path.GetFullPath(source);
                        string dstFull = Path.GetFullPath(target);
                        if (dstFull.StartsWith(srcFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        BrowserCopyOrMoveDirectory(source, target);
                    }
                    else if (wasMove) File.Move(source, target);
                    else File.Copy(source, target, overwrite: false);
                    pasted++;
                }

                if (wasMove) _browserClipboardPaths.Clear(); // a cut is consumed by one paste
                if (pasted > 0)
                {
                    Classes.ToastClass.Show((wasMove ? "Moved " : "Pasted ") + pasted +
                        (pasted == 1 ? " item." : " items."), null, null);
                }
                BrowserRefresh();
            }
            catch (Exception ex)
            {
                try { Classes.ToastClass.Show("Paste failed: " + ex.Message, null, null, isError: true); } catch { }
            }
        }

        /// <summary>Recursive directory copy/move used by paste (move deletes the source after).</summary>
        private void BrowserCopyOrMoveDirectory(string source, string target)
        {
            // Snapshot the child lists BEFORE creating target, so a target that lands inside
            // source can never be enumerated and recursed into.
            string[] sourceFiles = Directory.GetFiles(source);
            string[] sourceDirs = Directory.GetDirectories(source);
            Directory.CreateDirectory(target);
            foreach (string file in sourceFiles)
            {
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: false);
            }
            foreach (string dir in sourceDirs)
            {
                string childTarget = Path.Combine(target, Path.GetFileName(dir));
                if (string.Equals(Path.GetFullPath(dir), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) continue;
                if (Path.GetFullPath(target).StartsWith(Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    BrowserCopyOrMoveDirectory(dir, childTarget);
                }
                else
                {
                    BrowserCopyOrMoveDirectory(dir, childTarget);
                }
            }
            if (_browserClipboardMove)
            {
                Directory.Delete(source, true);
            }
        }

        /// <summary>Returns a non-colliding target path: "name", "name (2)", "name (3)", ...</summary>
        private string BrowserUniquePath(string path, bool isDirectory)
        {
            try
            {
                if (!Directory.Exists(path) && !File.Exists(path)) return path;
                string dir = Path.GetDirectoryName(path);
                string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
                string stem = isDirectory ? name : Path.GetFileNameWithoutExtension(name);
                string ext = isDirectory ? "" : Path.GetExtension(name);
                for (int i = 2; i < 1000; i++)
                {
                    string candidate = Path.Combine(dir, stem + " (" + i + ")" + ext);
                    if (!Directory.Exists(candidate) && !File.Exists(candidate)) return candidate;
                }
            }
            catch { }
            return path;
        }
    }
}
