using LauncherXWinUI.Classes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace LauncherXWinUI.Controls.Dialogs
{
    /// <summary>
    /// One row in the FolderExeSelectionDialog: a folder plus the currently-chosen executable
    /// inside it (Issue #33/15). The user can change the selected exe via Browse.
    /// </summary>
    public class FolderExeEntry
    {
        public string FolderPath { get; set; }
        public string FolderName { get; set; }
        /// <summary>Chosen executable path, or empty if none.</summary>
        public string ExePath { get; set; }
    }

    /// <summary>
    /// Dialog shown when the user drops one or more folders onto LauncherX (Issue #33/15). For each
    /// folder it auto-selects an executable (preferring one whose name matches the folder, then the
    /// largest exe) and lists them. The user can Browse to change any selection, then clicking OK
    /// adds a shortcut for each chosen executable. Cancel adds nothing.
    /// </summary>
    public sealed partial class FolderExeSelectionDialog : ContentDialog
    {
        private readonly List<FolderExeEntry> _entries = new List<FolderExeEntry>();

        /// <summary>The confirmed entries (only populated after the user clicks OK).</summary>
        public List<FolderExeEntry> ConfirmedEntries { get; private set; } = new List<FolderExeEntry>();

        /// <summary>Whether the user chose to place the dropped executables into a new group (user request #7).</summary>
        public bool CreateGroup => GroupToggle?.IsOn ?? false;

        /// <summary>Group name entered by the user, or empty to auto-generate "Group N" (user request #7).</summary>
        public string GroupName => GroupNameTextBox?.Text?.Trim() ?? string.Empty;

        public FolderExeSelectionDialog(IEnumerable<string> folderPaths)
        {
            this.InitializeComponent();

            foreach (string folder in folderPaths)
            {
                FolderExeEntry entry = new FolderExeEntry
                {
                    FolderPath = folder,
                    FolderName = new DirectoryInfo(folder).Name,
                    ExePath = AutoPickExecutable(folder)
                };
                _entries.Add(entry);
            }

            _ = BuildRowsAsync();
        }

        /// <summary>
        /// Auto-selects an executable inside a folder: prefer an exe whose file name matches the
        /// folder name, otherwise the largest .exe. Searches the folder and its immediate
        /// subdirectories. Returns empty string if none found.
        /// </summary>
        public static string AutoPickExecutable(string folderPath)
        {
            try
            {
                // Look in the folder and one level of subfolders (portable apps often nest a "bin" etc.)
                List<string> exeFiles = new List<string>();
                exeFiles.AddRange(Directory.GetFiles(folderPath, "*.exe", SearchOption.TopDirectoryOnly));
                foreach (string sub in Directory.GetDirectories(folderPath))
                {
                    try
                    {
                        exeFiles.AddRange(Directory.GetFiles(sub, "*.exe", SearchOption.TopDirectoryOnly));
                    }
                    catch { }
                }

                if (exeFiles.Count == 0)
                {
                    return "";
                }

                string folderName = new DirectoryInfo(folderPath).Name.ToLowerInvariant();

                // 1) exe whose name matches the folder name
                string match = exeFiles.FirstOrDefault(f =>
                    Path.GetFileNameWithoutExtension(f).ToLowerInvariant() == folderName);
                if (match != null)
                {
                    return match;
                }

                // 2) exe whose name contains the folder name (or vice versa)
                match = exeFiles.FirstOrDefault(f =>
                {
                    string n = Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
                    return n.Contains(folderName) || folderName.Contains(n);
                });
                if (match != null)
                {
                    return match;
                }

                // 3) fall back to the largest exe (usually the main app, not an installer stub)
                return exeFiles.OrderByDescending(f => new FileInfo(f).Length).First();
            }
            catch
            {
                return "";
            }
        }

        private async Task BuildRowsAsync()
        {
            FolderExeListView.Items.Clear();
            for (int i = 0; i < _entries.Count; i++)
            {
                FolderExeListView.Items.Add(await BuildRowAsync(_entries[i], i));
            }
        }

        private async Task<FrameworkElement> BuildRowAsync(FolderExeEntry entry, int index)
        {
            Grid grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // icon
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // text
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // browse
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); // remove

            StackPanel textPanel = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
            TextBlock folderText = new TextBlock
            {
                Text = entry.FolderName,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            TextBlock exeText = new TextBlock
            {
                Text = string.IsNullOrEmpty(entry.ExePath) ? "(no executable found — click Browse)" : Path.GetFileName(entry.ExePath),
                Opacity = 0.75,
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            textPanel.Children.Add(folderText);
            textPanel.Children.Add(exeText);
            Grid.SetColumn(textPanel, 1);
            grid.Children.Add(textPanel);

            // Show the chosen executable's icon (user request #7). When no exe is selected yet, leave blank.
            Image exeIcon = new Image
            {
                Width = 24,
                Height = 24,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            if (!string.IsNullOrEmpty(entry.ExePath))
            {
                try
                {
                    exeIcon.Source = await IconHelpers.GetFileIcon(entry.ExePath);
                }
                catch { }
            }
            Grid.SetColumn(exeIcon, 0);
            grid.Children.Add(exeIcon);

            Button browseBtn = new Button
            {
                Content = "Browse",
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            browseBtn.Click += (s, e) => BrowseForExe(entry, exeText);
            Grid.SetColumn(browseBtn, 2);
            grid.Children.Add(browseBtn);

            // REMOVE BUTTON (user request: each listed item must have a delete button so the
            // user can drop that folder from the pending batch before confirming). Removing is
            // immediate: the row disappears from the list and the entry is dropped from
            // _entries, so OK no longer adds it.
            Button removeBtn = new Button
            {
                Content = new FontIcon { Glyph = "\uE74D", FontSize = 14 },
                Margin = new Thickness(6, 0, 0, 0),
                Padding = new Thickness(8, 4, 8, 4),
                MinWidth = 32,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(removeBtn, "Remove this folder from the list");
            removeBtn.Click += (s, e) =>
            {
                try
                {
                    _entries.Remove(entry);
                    FolderExeListView.Items.Remove(grid);
                }
                catch { }
            };
            Grid.SetColumn(removeBtn, 3);
            grid.Children.Add(removeBtn);

            return grid;
        }

        private void BrowseForExe(FolderExeEntry entry, TextBlock exeText)
        {
            System.Windows.Forms.OpenFileDialog dialog = new System.Windows.Forms.OpenFileDialog();
            dialog.Filter = "Executable files (*.exe)|*.exe|All files (*.*)|*.*";
            // Open the explorer at the folder's path
            if (Directory.Exists(entry.FolderPath))
            {
                dialog.InitialDirectory = entry.FolderPath;
            }

            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                entry.ExePath = dialog.FileName;
                exeText.Text = Path.GetFileName(entry.ExePath);
                exeText.Opacity = 0.75;
            }
        }

        private void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
        {
            // Only include entries that have a chosen executable
            ConfirmedEntries = _entries.Where(en => !string.IsNullOrEmpty(en.ExePath)).ToList();
        }

        private void GroupToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (GroupNamePanel != null)
            {
                GroupNamePanel.Visibility = (GroupToggle?.IsOn ?? false) ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }
}
