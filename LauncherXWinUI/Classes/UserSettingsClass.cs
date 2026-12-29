using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Diagnostics;
using System.Xml;
using System.Text.Json.Serialization;
using LauncherXWinUI.Controls.GridViewItems;
using Windows.Storage;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Controls;
using System.Runtime.CompilerServices;

namespace LauncherXWinUI.Classes
{
    /// <summary>
    /// Persisted per-item launch usage entry (how many times an item has been launched, and when
    /// it was last launched). Used to power recent/most-used item lists.
    /// </summary>
    public class ItemUsageJson
    {
        public int count { get; set; } = 0;
        // DateTime.UtcNow.Ticks at the last launch
        public long lastUsedUtcTicks { get; set; } = 0;
    }

    /// <summary>
    /// Class to store variables to read/write user settings to a json file
    /// </summary>
    public class UserSettingsJson
    {
        // Intialise this class with default values, in case some values dont exist in userSettings.json
        public string headerText { get; set; } = "My files, folders, and websites";
        public double gridScale { get; set; } = 1.0f;
        public bool useFullscreen { get; set; } = false;
        public bool useMinimalistMode { get; set; } = false;
        public string activationShortcut { get; set; } = "Ctrl L";
        public bool runOnStartup { get; set; } = false;
        public bool minimiseOnItemLaunch { get; set; } = false;
        // Minimise-on-launch switches (user request). minimiseOnItemLaunch = "Taskbar"
        // (kept for backward compatibility with old settings files where Yes meant taskbar).
        public bool minimiseToTrayOnItemLaunch { get; set; } = false;
        // Close the open group-card dialog before the launch-minimise happens.
        public bool closeGroupCardOnItemLaunch { get; set; } = false;

        // New in this build (Issue #33)
        // How LauncherX behaves when the window is closed: "Tray" keeps running in the
        // system tray, "Exit" quits the program completely.
        public string closeBehaviour { get; set; } = "Tray";
        // Automatic periodic backup of the whole settings/data directory.
        public bool autoBackupEnabled { get; set; } = false;
        // Interval between automatic backups, in hours (legacy; see autoBackupIntervalMinutes).
        public double autoBackupIntervalHours { get; set; } = 24;
        // Interval between automatic backups, in MINUTES (0 = derive from autoBackupIntervalHours).
        public double autoBackupIntervalMinutes { get; set; } = 0;
        // How many backups to keep before the oldest is deleted.
        public int autoBackupMaxCount { get; set; } = 5;
        // When adding files, whether to show the launch-arguments field by default.
        public bool addFilesWithArguments { get; set; } = false;
        // Whether item display names keep their file extension (e.g. "app.exe" vs "app"). Issue #33/9.
        public bool showFileExtensions { get; set; } = true;
        // Open shortcuts on double-click instead of single-click. Issue #33/13.
        public bool openOnDoubleClick { get; set; } = false;
        // Custom directory where automatic/manual backups are stored (empty = default BackupDir). Issue #33/7.
        public string backupLocation { get; set; } = "";
        // Timestamp (UTC, ISO 8601) of the last successful automatic/manual backup. Issue #33/8.
        public string lastBackupUtc { get; set; } = "";
        // Order in which search-result categories are shown. Values: "Folders","Apps","Links". Issue #33/4.
        public List<string> searchSortOrder { get; set; } = new List<string> { "Folders", "Apps", "Links" };
        // Tab pages (Issue #33 feature 3). Each name is a launcher page; items live in tab_<index>.
        public List<string> tabs { get; set; } = new List<string> { "Home" };
        // Index of the currently active tab page.
        public int currentTabIndex { get; set; } = 0;

        // Group box appearance (user request): corner radius of the translucent group box.
        public double groupCornerRadius { get; set; } = 12;
        // Application font family name (user request). Empty/default = "MiSans".
        public string appFontFamily { get; set; } = "MiSans";
        // Font size RATIO relative to the card size (user request): 1.0 = the automatic size,
        // 1.5 = 50% larger text on the same card, 0.5 = half. Applies to item tiles and group
        // cards alike.
        public double fontScaleMultiplier { get; set; } = 1.0;
        // Reveal hover effect toggle (user request).
        public bool revealEffectEnabled { get; set; } = false;

        // How many group boxes sit horizontally before wrapping to the next row (user request #9).
        // 0 means "as many as fit" (automatic). Typical values: 1, 2, 3, 4.
        public int groupColumns { get; set; } = 4;
        // User-chosen accent colour (hex string). Empty => system accent. (User request #8.)
        public string accentColor { get; set; } = "";
        // Per-item launch usage tracking, keyed by executing path.
        public Dictionary<string, ItemUsageJson> itemUsage { get; set; } = new Dictionary<string, ItemUsageJson>();
    }

    /// <summary>
    /// Class to store variables to read/write a GridViewTile to a json file
    /// </summary>
    public class GridViewTileJson
    {
        public string executingPath { get; set; } = "";
        public string executingArguments { get; set; } = "";
        public string displayText { get; set; } = "";
        public string customImagePath { get; set; } = "";
        public bool isLinkedFolder { get; set; } = false;
        // NEW-STYLE LINKED FOLDER (user request): one tile per folder; clicking opens the
        // folder's contents INSIDE LauncherX (in-app browser).
        public bool isAppFolderLink { get; set; } = false;
        // Tile size category: 0 = Small, 1 = Medium, 2 = Large (user request #9)
        public int tileSizeCategory { get; set; } = 1;
    }

    /// <summary>
    /// Class to store variables to read/write a GridViewTileGroup to a json file
    /// </summary>
    public class GridViewTileGroupJson
    {
        public string displayText { get; set; }
    }

    /// <summary>
    /// To be used for json source generation
    /// </summary>
    [JsonSourceGenerationOptions(WriteIndented = true)]
    [JsonSerializable(typeof(UserSettingsJson))]
    [JsonSerializable(typeof(GridViewTileJson))]
    [JsonSerializable(typeof(GridViewTileGroupJson))]
    internal partial class SourceGenerationContext : JsonSerializerContext
    {
    }
    

    /// <summary>
    /// Class that handles all methods and variables relating to storing and retrieving user settings
    /// </summary>
    public static class UserSettingsClass
    {
        // USER SETTINGS VARIABLES
        ///<summary>
        /// Variable which stores what is displayed on the text beside the "add" buttons in MainWindow.xaml
        ///</summary>
        public static string HeaderText = "My files, folders, and websites";

        ///<summary>
        /// Variable which stores how large the controls are rendered in the GridView in MainWindow.xaml
        ///</summary>
        public static double GridScale = 1.0f;

        /// <summary>
        /// Variable which stores whether LauncherX should be in fullscreen
        /// </summary>
        public static bool UseFullscreen = false;

        /// <summary>
        /// Variable which stores whether LauncherX is in minimalist mode
        /// </summary>
        public static bool UseMinimalistMode = false;

        /// <summary>
        /// Variable which stores the key combination that activates LauncherX
        /// Key combo should start with Win, Shift, Ctrl, Alt,
        /// and individual keys are space separated
        /// </summary>
        public static string ActivationShortcut = "Ctrl L";

        /// <summary>
        /// Variable which stores whether to run LauncherX on Windows startup
        /// </summary>
        public static bool RunOnStartup = false;

        /// <summary>
        /// Variable which stores whether to minimise LauncherX to the taskbar after an item is launched
        /// </summary>
        public static bool MinimiseOnItemLaunch = false;

        /// <summary>
        /// Variable which stores whether to minimise LauncherX to the SYSTEM TRAY (instead of
        /// the taskbar) after an item is launched. If both this and MinimiseOnItemLaunch are
        /// on, the taskbar destination wins.
        /// </summary>
        public static bool MinimiseToTrayOnItemLaunch = false;

        /// <summary>
        /// Whether to close the open group-card dialog BEFORE the launch-minimise happens.
        /// </summary>
        public static bool CloseGroupCardBeforeMinimise = false;

        /// <summary>
        /// How LauncherX behaves when the main window is closed.
        /// "Tray" = keep running in the system tray; "Exit" = quit the program completely.
        /// </summary>
        public static string CloseBehaviour = "Tray";

        /// <summary>
        /// Whether periodic automatic backups of the settings/data directory are enabled.
        /// </summary>
        public static bool AutoBackupEnabled = false;

        /// <summary>
        /// Interval, in hours, between automatic backups.
        /// </summary>
        public static double AutoBackupIntervalHours = 24;

        /// <summary>
        /// Interval, in MINUTES, between automatic backups. The Settings UI exposes friendly
        /// presets (every minute / hourly / daily / weekly / monthly); minutes is the smallest
        /// sane unit, so this is the storage format (user request). When > 0 it wins over
        /// AutoBackupIntervalHours, which is kept for old userSettings.json files.
        /// </summary>
        public static double AutoBackupIntervalMinutes = 0;

        /// <summary>
        /// Maximum number of automatic backups to keep. The oldest is deleted once this is exceeded.
        /// </summary>
        public static int AutoBackupMaxCount = 5;

        /// <summary>
        /// Whether the "Add a file" dialog shows the launch-arguments field by default.
        /// </summary>
        public static bool AddFilesWithArguments = false;

        /// <summary>
        /// Whether item display names keep their file extension (Issue #33/9). When false, a file
        /// like "app.exe" is shown as "app".
        /// </summary>
        public static bool ShowFileExtensions = true;

        /// <summary>
        /// Open shortcuts on double-click instead of single-click (Issue #33/13).
        /// </summary>
        public static bool OpenOnDoubleClick = false;

        /// <summary>
        /// Custom directory where backups are stored. Empty means use the default BackupDir (Issue #33/7).
        /// </summary>
        public static string BackupLocation = "";

        /// <summary>
        /// Timestamp (UTC) of the last successful backup, used to decide whether to back up on
        /// startup when an interval has elapsed while the app was closed (Issue #33/8).
        /// </summary>
        public static DateTime LastBackupUtc = DateTime.MinValue;

        /// <summary>
        /// Order in which search-result categories are displayed (Issue #33/4). Entries are among
        /// "Folders", "Apps", "Links".
        /// </summary>
        public static List<string> SearchSortOrder = new List<string> { "Folders", "Apps", "Links" };

        /// <summary>
        /// Tab pages (Issue #33 feature 3). Each entry is a launcher page name. Items for a tab
        /// are stored in a "tab_&lt;index&gt;" subdirectory of DataDir.
        /// </summary>
        public static List<string> Tabs = new List<string> { "Home" };

        /// <summary>
        /// Index of the currently active tab page.
        /// </summary>
        public static int CurrentTabIndex = 0;

        /// <summary>
        /// Corner radius (in px) of the translucent group box surrounding a GridViewTileGroup. User-tunable.
        /// </summary>
        public static double GroupCornerRadius = 12;

        /// <summary>
        /// User-chosen accent colour (hex string, e.g. "#4C8BF5"). Empty/null => use the system
        /// accent colour. Applied app-wide via Application.Current.Resources["SystemAccentColor"]
        /// and related keys. (User request #8.)
        /// </summary>
        public static string AccentColor = "";

        /// <summary>
        /// Application font family name. Defaults to "MiSans" (bundled). When set, applied to the app root.
        /// </summary>
        public static string AppFontFamily = "MiSans";

        /// <summary>
        /// Font size RATIO relative to the automatic card-based font size (user request).
        /// 1.0 = automatic; 1.5 = 50% larger text on the same card size; 0.5 = half.
        /// </summary>
        public static double FontScaleMultiplier = 1.0;

        /// <summary>
        /// Whether the Reveal hover light effect is enabled across the UI.
        /// </summary>
        public static bool RevealEffectEnabled = false;

        /// <summary>
        /// How many group boxes sit horizontally before wrapping to the next row (user request #9).
        /// 0 = automatic (as many as fit).
        /// </summary>
        public static int GroupColumns = 4;

        /// <summary>
        /// A single item-usage record: the item's executing path, how many times it was launched,
        /// and when it was last launched (UTC).
        /// </summary>
        public sealed class ItemUsageRecord
        {
            public string Key { get; set; }
            public int Count { get; set; }
            public DateTime LastUsedUtc { get; set; }
        }

        /// <summary>
        /// In-memory map of launch usage per executing path. Persisted through
        /// WriteSettingsFile/TryReadSettingsFile so it survives restarts.
        /// </summary>
        public static Dictionary<string, ItemUsageRecord> ItemUsageMap = new Dictionary<string, ItemUsageRecord>();

        /// <summary>
        /// Records that the item at <paramref name="executingPath"/> was just launched.
        /// </summary>
        public static void RecordItemLaunch(string executingPath)
        {
            if (string.IsNullOrEmpty(executingPath))
            {
                return;
            }

            if (ItemUsageMap.TryGetValue(executingPath, out ItemUsageRecord record))
            {
                record.Count++;
                record.LastUsedUtc = DateTime.UtcNow;
            }
            else
            {
                ItemUsageMap[executingPath] = new ItemUsageRecord
                {
                    Key = executingPath,
                    Count = 1,
                    LastUsedUtc = DateTime.UtcNow
                };
            }
        }

        /// <summary>
        /// Returns usage records sorted by most-recently-launched first.
        /// </summary>
        public static List<ItemUsageRecord> GetRecentItems()
        {
            return ItemUsageMap.Values
                .OrderByDescending(r => r.LastUsedUtc)
                .ThenByDescending(r => r.Count)
                .ToList();
        }

        /// <summary>
        /// Returns usage records sorted by most-launched first.
        /// </summary>
        public static List<ItemUsageRecord> GetMostUsedItems()
        {
            return ItemUsageMap.Values
                .OrderByDescending(r => r.Count)
                .ThenByDescending(r => r.LastUsedUtc)
                .ToList();
        }

        // DIRECTORIES
        /// <summary>
        /// Root directory where user data for LauncherX is stored
        /// </summary>
        public static string SettingsDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) + "\\LauncherX\\";

        /// <summary>
        /// Directory where the items added to LauncherX are stored
        /// </summary>
        public static string DataDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) + "\\LauncherX\\Files";

        /// <summary>
        /// Directory where automatic backups (zip files) are stored
        /// </summary>
        public static string BackupDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) + "\\LauncherX\\Backups";

        /// <summary>
        /// Returns the directory that backups should actually be written to: the user-chosen
        /// BackupLocation if set and valid, otherwise the default BackupDir (Issue #33/7).
        /// </summary>
        public static string GetEffectiveBackupDir()
        {
            if (!string.IsNullOrWhiteSpace(BackupLocation) && !IsBackupLocationInsideAppData(BackupLocation))
            {
                return BackupLocation;
            }
            return BackupDir;
        }

        /// <summary>
        /// TRUE when the path is the LauncherX settings/data directory itself or lies inside
        /// it. Backups written there would archive their own in-progress zip (WriteDataZip
        /// walks DataDir) and restoring them can overwrite live data, so such a location is
        /// never used.
        /// </summary>
        public static bool IsBackupLocationInsideAppData(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return false;
                string full = Path.GetFullPath(path).TrimEnd('\\', '/') + "\\";
                string settings = Path.GetFullPath(SettingsDir).TrimEnd('\\', '/') + "\\";
                string data = Path.GetFullPath(DataDir).TrimEnd('\\', '/') + "\\";
                return full.StartsWith(settings, StringComparison.OrdinalIgnoreCase) ||
                       full.StartsWith(data, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>
        /// Variable which stores items that could not be added to LauncherX as their file paths no longer exist
        /// </summary>
        public static List<string> ErrorPaths = new List<string>();


        // HELPER METHODS
        /// <summary>
        /// Determines if a given path belongs to that of a file or folder
        /// </summary>
        /// <param name="path">Path of file/folder</param>
        /// <returns>Returns true if path is a folder, false otherwise</returns>
        /// <exception cref="ArgumentNullException">Thrown when no path argument is input.</exception>
        private static bool IsPathDirectory(string path)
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

        // Public methods
        /// <summary>
        /// Computes the display name for a file path, honouring the ShowFileExtensions setting
        /// (Issue #33/9). When extensions are hidden, "app.exe" becomes "app". Folders and URLs are
        /// returned unchanged.
        /// </summary>
        public static string GetDisplayName(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
            {
                return fileName;
            }
            if (ShowFileExtensions)
            {
                return fileName;
            }
            // Only strip a real extension; leave dot-less names alone
            string ext = Path.GetExtension(fileName);
            if (string.IsNullOrEmpty(ext))
            {
                return fileName;
            }
            return Path.GetFileNameWithoutExtension(fileName);
        }

        /// <summary>
        /// Method to create all of the directories that LauncherX will store user data in
        /// </summary>
        public static void CreateSettingsDirectories()
        {
            // ROBUSTNESS: one directory that cannot be created (read-only/redirected %APPDATA%,
            // a sandboxed token, a locked backup folder) used to throw out of here — which took
            // down LoadEverythingAsync entirely, BEFORE any item was read. The launcher then
            // showed a perfectly normal but completely empty grid with no explanation.
            foreach (string directory in new[] { SettingsDir, DataDir, BackupDir })
            {
                try
                {
                    Directory.CreateDirectory(directory);
                }
                catch (Exception ex)
                {
                    DiagnosticsLog.Write("CreateSettingsDirectories: '" + directory + "' failed: " + ex.GetType().Name + " " + ex.Message);
                }
            }
        }

        // TABS (Issue #33 feature 3)

        /// <summary>
        /// Returns the directory that stores items for a given tab index (Issue #33 feature 3).
        /// </summary>
        public static string GetTabDataDir(int tabIndex)
        {
            return Path.Combine(DataDir, "tab_" + tabIndex);
        }

        /// <summary>
        /// Ensures the tab data directories exist and migrates legacy data. Older versions stored
        /// all items as loose files directly in DataDir; if we find such files and no tab_0 folder
        /// yet, we move them into tab_0 so existing users keep their items on the first tab.
        /// </summary>
        public static void EnsureTabDirectories()
        {
            // Same robustness rule as CreateSettingsDirectories: a denied/redirected data folder
            // must degrade to "no items yet", never abort the whole startup load.
            try
            {
                Directory.CreateDirectory(DataDir);
            }
            catch (Exception ex)
            {
                DiagnosticsLog.Write("EnsureTabDirectories: DataDir failed: " + ex.Message);
                return;
            }

            string tab0 = GetTabDataDir(0);

            // Migrate legacy loose items into tab_0 the first time tabs are used
            bool hasLegacyItems = false;
            try
            {
                hasLegacyItems = Directory.GetFiles(DataDir, "*.json").Length > 0
                    || Directory.GetDirectories(DataDir).Any(d =>
                    {
                        string name = Path.GetFileName(d);
                        return !name.StartsWith("tab_");
                    });
            }
            catch (Exception ex)
            {
                DiagnosticsLog.Write("EnsureTabDirectories: scan failed: " + ex.Message);
                return;
            }

            if (!Directory.Exists(tab0) && hasLegacyItems)
            {
                Directory.CreateDirectory(tab0);

                // Move loose json files (overwrite: a previously half-completed migration used
                // to throw IOException here and crash startup)
                foreach (string file in Directory.GetFiles(DataDir, "*.json"))
                {
                    File.Move(file, Path.Combine(tab0, Path.GetFileName(file)), true);
                }
                // Move legacy group directories (any dir not prefixed with tab_)
                foreach (string dir in Directory.GetDirectories(DataDir))
                {
                    string name = Path.GetFileName(dir);
                    if (!name.StartsWith("tab_"))
                    {
                        Directory.Move(dir, Path.Combine(tab0, name));
                    }
                }
            }

            // Ensure a directory exists for every configured tab
            for (int i = 0; i < Tabs.Count; i++)
            {
                try
                {
                    Directory.CreateDirectory(GetTabDataDir(i));
                }
                catch (Exception ex)
                {
                    DiagnosticsLog.Write("EnsureTabDirectories: tab_" + i + " failed: " + ex.Message);
                }
            }
        }

        /// <summary>
        /// Method that deletes the directories where file/folder/website icons are stored, that were used for older versions of LauncherX
        /// </summary>
        public static void ClearOldTempDirectories()
        {
            string oldTempDir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) + "\\LauncherX\\Temp\\";
            if (Directory.Exists(oldTempDir))
            {
                Directory.Delete(oldTempDir, true);
            }

            // Delete the old placement.config used to save window positions for older versions of LauncherX, if it exists
            string oldPlacementConfigFile = Path.Combine(SettingsDir, "placement.config");
            if (File.Exists(oldPlacementConfigFile))
            {
                File.Delete(oldPlacementConfigFile);
            }
        }

        /// <summary>
        /// Method that checks if we need to retrieve settings from an older version of LauncherX less than 2.0.1
        /// </summary>
        /// <returns>A boolean indicating whether it is necessary to upgrade user settings</returns>
        public static bool UpgradeRequired()
        {
            // To check whether we need to upgrade settings, we need 2 conditions: The old settings file exists, and the new settings file (json) doesn't exist
            bool oldSettingsFileExists = false;
            bool newSettingsFileExists = false;

            // First, navigate to the directory where old user settings were stored
            string oldSettingsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClickPhase");

            if (!Directory.Exists(oldSettingsDir))
            {
                return false;
            }

            List<string> oldSettingsUserConfigFiles = new List<string>();

            foreach (string settingsDir in Directory.GetDirectories(oldSettingsDir))
            {
                if (settingsDir.Contains("LauncherX.exe"))
                {
                    // Old settings exist
                    oldSettingsFileExists = true;
                }
            }


            // Next, we check if the new settings file exists
            if (Directory.Exists(SettingsDir) && File.Exists(Path.Combine(SettingsDir, "userSettings.json")))
            {
                newSettingsFileExists = true;
            }

            return oldSettingsFileExists == true && newSettingsFileExists == false;
        }

        /// <summary>
        /// Method to retrieve user settings from LauncherX versions less than 2.0.1 
        /// Note that for LauncherX versions less than 2.0.1, they only have 2 upgradable settings: GridScale and HeaderText
        /// The other settings (e.g. fullscreen) were introduced in later versions and do not need to be upgraded
        /// </summary>
        public static void UpgradeUserSettings()
        {
            // First, navigate to the directory where old user settings were stored
            string oldSettingsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClickPhase");
            List<string> oldSettingsUserConfigFiles = new List<string>();

            foreach (string settingsDir in Directory.GetDirectories(oldSettingsDir))
            {
                if (settingsDir.Contains("LauncherX.exe"))
                {
                    oldSettingsUserConfigFiles.AddRange(Directory.GetFiles(settingsDir, "*.config", SearchOption.AllDirectories).ToList());
                }
            }

            // Iterate through all the user.config files and find the latest one, which we will take as the one to use in upgrading
            DateTime minTime = DateTime.MinValue;
            string newestOldSettingsFile = null;

            foreach (string settingsFile in oldSettingsUserConfigFiles)
            {
                DateTime fileLastWriteTime = File.GetLastWriteTimeUtc(settingsFile);
                if (fileLastWriteTime > minTime && Path.GetFileName(settingsFile) == "user.config")
                {
                    minTime = fileLastWriteTime;
                    newestOldSettingsFile = settingsFile;
                }
            }

            // Now that we have the user.config file, open it using ConfigurationManager
            // Declare variables that we need to extract from the file
            string oldHeaderText = null;
            string oldScale = null;

            // No user.config was found — nothing to upgrade. (Previously we called
            // settingsXml.Load(null) here, which threw and aborted startup.)
            if (newestOldSettingsFile == null)
            {
                return;
            }

            // Parse the user.config file as an xml file
            XmlDocument settingsXml = new XmlDocument();
            settingsXml.Load(newestOldSettingsFile);
            // Get all settings tags
            var settingsTags = settingsXml.GetElementsByTagName("setting");
            foreach (XmlNode settingsTag in settingsTags)
            {
                string oldSettingVariable = settingsTag.Attributes["name"].Value;

                if (oldSettingVariable == "scale")
                {
                    oldScale = settingsTag.FirstChild.InnerText;
                }
                else if (oldSettingVariable == "headerText")
                {
                    oldHeaderText = settingsTag.FirstChild.InnerText;
                }
            }

            // Assign the old settings variables just retrieved to the new variables in this class
            if (oldHeaderText != null)
            {
                HeaderText = oldHeaderText;
            }
            if (oldScale != null)
            {
                // Parse invariantly — Convert.ToDouble used the current culture, so machines
                // with comma-decimal locales parsed "1.5" as 15 (or threw FormatException).
                if (double.TryParse(oldScale, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double parsedScale)
                    && parsedScale > 0)
                {
                    GridScale = parsedScale;
                }
            }

        }

        /// <summary>
        /// Method to write the settings to a json file to store user settings
        /// </summary>
        /// <summary>
        /// ONE icon-scale model shared by everything that draws an icon (standalone tiles and the
        /// 2x2 group previews): maps the "Change icon scale" slider value (GridScale, 0.25 .. 6.0)
        /// onto the share of the card's FREE box (card height minus the two-line label strip) the
        /// icon may take. 0.35 at the slider minimum, 1.0 at the maximum — monotonic, log-spaced
        /// and shaped with t^0.75 so 1.0 lands near the old look while the slider still has real
        /// headroom all the way to 6.0. Because the share is applied to the free box that the
        /// LAYOUT gives the card (column count from "Group boxes per row", window size), changing
        /// the row count or resizing the window resizes the icons with the available space
        /// automatically — the slider only moves them within that space.
        /// </summary>
        public static double IconScaleFactor()
        {
            double gs = GridScale;
            if (double.IsNaN(gs) || gs <= 0.01) gs = 1.0;
            const double lo = 0.25, hi = 6.0;
            gs = Math.Clamp(gs, lo, hi);
            double t = Math.Log(gs / lo) / Math.Log(hi / lo);
            return 0.35 + 0.65 * Math.Pow(t, 0.75);
        }

        public static void WriteSettingsFile()
        {
            // Use the UserSettingsJson class to write a json file
            var userSettingsJson = new UserSettingsJson
            {
                headerText = HeaderText,
                gridScale = GridScale,
                useFullscreen = UseFullscreen,
                useMinimalistMode = UseMinimalistMode,
                activationShortcut = ActivationShortcut,
                runOnStartup = RunOnStartup,
                minimiseOnItemLaunch = MinimiseOnItemLaunch,
                minimiseToTrayOnItemLaunch = MinimiseToTrayOnItemLaunch,
                closeGroupCardOnItemLaunch = CloseGroupCardBeforeMinimise,
                closeBehaviour = CloseBehaviour,
                autoBackupEnabled = AutoBackupEnabled,
                autoBackupIntervalHours = AutoBackupIntervalHours,
                autoBackupMaxCount = AutoBackupMaxCount,
                addFilesWithArguments = AddFilesWithArguments,
                showFileExtensions = ShowFileExtensions,
                openOnDoubleClick = OpenOnDoubleClick,
                backupLocation = BackupLocation,
                autoBackupIntervalMinutes = AutoBackupIntervalMinutes,
                lastBackupUtc = LastBackupUtc == DateTime.MinValue ? "" : LastBackupUtc.ToUniversalTime().ToString("o"),
                searchSortOrder = SearchSortOrder,
                tabs = Tabs,
                currentTabIndex = CurrentTabIndex,
                groupCornerRadius = GroupCornerRadius,
                appFontFamily = AppFontFamily,
                fontScaleMultiplier = FontScaleMultiplier,
                revealEffectEnabled = RevealEffectEnabled,
                groupColumns = GroupColumns,
                accentColor = AccentColor,
                itemUsage = new Dictionary<string, ItemUsageJson>()
            };

            // Persist item usage alongside the other settings
            foreach (KeyValuePair<string, ItemUsageRecord> usage in ItemUsageMap)
            {
                userSettingsJson.itemUsage[usage.Key] = new ItemUsageJson
                {
                    count = usage.Value.Count,
                    lastUsedUtcTicks = usage.Value.LastUsedUtc.Ticks
                };
            }

            string settingsFilePath = Path.Combine(SettingsDir, "userSettings.json");
            string jsonString = JsonSerializer.Serialize(userSettingsJson!, SourceGenerationContext.Default.UserSettingsJson);

            // Write atomically (temp file + move) so a crash or concurrent writer mid-save can
            // never leave a half-written userSettings.json behind, which used to crash startup.
            try
            {
                Directory.CreateDirectory(SettingsDir);
                string tempFilePath = settingsFilePath + ".tmp";
                File.WriteAllText(tempFilePath, jsonString);
                File.Move(tempFilePath, settingsFilePath, true);
            }
            catch
            {
                // Fall back to a direct write if the atomic swap isn't possible (e.g. locked file)
                try { File.WriteAllText(settingsFilePath, jsonString); } catch { }
            }
        }

        /// <summary>
        /// Method to try read user settings from a json file if it exists
        /// </summary>
        public static void TryReadSettingsFile()
        {
            string settingsFilePath = Path.Combine(SettingsDir, "userSettings.json");
            DiagnosticsLog.Write("TryReadSettingsFile path='" + settingsFilePath + "' exists=" + File.Exists(settingsFilePath));

            if (!File.Exists(settingsFilePath))
            {
                return;
            }

            try
            {
                string jsonString = File.ReadAllText(settingsFilePath);
                UserSettingsJson userSettingsJson = JsonSerializer.Deserialize<UserSettingsJson>(jsonString, SourceGenerationContext.Default.UserSettingsJson);

                // A corrupt/half-written file used to throw out of here and crash startup; keep
                // whatever defaults are already initialised instead.
                if (userSettingsJson == null)
                {
                    return;
                }

                // Assign variables
                HeaderText = userSettingsJson.headerText;
                // Coerce a zero/negative scale to 1 — a stored 0 used to render every tile at
                // size 0 (invisible).
                GridScale = userSettingsJson.gridScale > 0 ? userSettingsJson.gridScale : 1.0;
                UseFullscreen = userSettingsJson.useFullscreen;
                UseMinimalistMode = userSettingsJson.useMinimalistMode;
                ActivationShortcut = userSettingsJson.activationShortcut;
                RunOnStartup = userSettingsJson.runOnStartup;
                MinimiseOnItemLaunch = userSettingsJson.minimiseOnItemLaunch;
                MinimiseToTrayOnItemLaunch = userSettingsJson.minimiseToTrayOnItemLaunch;
                // EXCLUSIVITY INVARIANT (user: Taskbar and System-tray switches must never
                // both be on — e.g. a file written by an older build): taskbar wins.
                if (MinimiseOnItemLaunch && MinimiseToTrayOnItemLaunch)
                {
                    MinimiseToTrayOnItemLaunch = false;
                }
                CloseGroupCardBeforeMinimise = userSettingsJson.closeGroupCardOnItemLaunch;
                CloseBehaviour = userSettingsJson.closeBehaviour;
                AutoBackupEnabled = userSettingsJson.autoBackupEnabled;
                AutoBackupIntervalHours = userSettingsJson.autoBackupIntervalHours;
                AutoBackupMaxCount = userSettingsJson.autoBackupMaxCount;
                AddFilesWithArguments = userSettingsJson.addFilesWithArguments;
                ShowFileExtensions = userSettingsJson.showFileExtensions;
                OpenOnDoubleClick = userSettingsJson.openOnDoubleClick;
                BackupLocation = userSettingsJson.backupLocation ?? "";
                AutoBackupIntervalMinutes = userSettingsJson.autoBackupIntervalMinutes;
                if (!string.IsNullOrWhiteSpace(userSettingsJson.lastBackupUtc)
                    && DateTime.TryParse(userSettingsJson.lastBackupUtc, null,
                        System.Globalization.DateTimeStyles.RoundtripKind, out DateTime parsedBackup))
                {
                    LastBackupUtc = parsedBackup.ToUniversalTime();
                }
                else
                {
                    LastBackupUtc = DateTime.MinValue;
                }
                SearchSortOrder = (userSettingsJson.searchSortOrder != null && userSettingsJson.searchSortOrder.Count > 0)
                    ? userSettingsJson.searchSortOrder
                    : new List<string> { "Folders", "Apps", "Links" };
                Tabs = (userSettingsJson.tabs != null && userSettingsJson.tabs.Count > 0)
                    ? userSettingsJson.tabs
                    : new List<string> { "Home" };
                CurrentTabIndex = userSettingsJson.currentTabIndex;
                if (CurrentTabIndex < 0 || CurrentTabIndex >= Tabs.Count)
                {
                    CurrentTabIndex = 0;
                }
                GroupCornerRadius = userSettingsJson.groupCornerRadius > 0 ? userSettingsJson.groupCornerRadius : 12;
                AppFontFamily = string.IsNullOrWhiteSpace(userSettingsJson.appFontFamily) ? "MiSans" : userSettingsJson.appFontFamily;
                FontScaleMultiplier = userSettingsJson.fontScaleMultiplier > 0 ? userSettingsJson.fontScaleMultiplier : 1.0;
                RevealEffectEnabled = userSettingsJson.revealEffectEnabled;
                // 0 is a real choice (Auto = fill the row) — the old "> 0" test turned a saved
                // Auto into 4 columns on every restart.
                GroupColumns = userSettingsJson.groupColumns >= 0 ? userSettingsJson.groupColumns : 4;
                AccentColor = userSettingsJson.accentColor ?? "";

                // Restore item usage tracking
                ItemUsageMap.Clear();
                if (userSettingsJson.itemUsage != null)
                {
                    foreach (KeyValuePair<string, ItemUsageJson> usage in userSettingsJson.itemUsage)
                    {
                        if (usage.Value == null || string.IsNullOrEmpty(usage.Key))
                        {
                            continue;
                        }
                        ItemUsageMap[usage.Key] = new ItemUsageRecord
                        {
                            Key = usage.Key,
                            Count = usage.Value.count,
                            LastUsedUtc = usage.Value.lastUsedUtcTicks > 0
                                ? new DateTime(usage.Value.lastUsedUtcTicks, DateTimeKind.Utc)
                                : DateTime.MinValue
                        };
                    }
                }
            }
            catch
            {
                // Corrupt/unreadable settings file: keep current (default) values rather than crash.
            }
        }

        /// <summary>
        /// Method to add items from versions of LauncherX less than 2.1.0 to versions of LauncherX greater than 2.1.0
        /// Dictionary<string, object> is in the format of {"ExecutingPath": string, "ExecutingArguments": string, "DisplayText": string, "ImageSource": BitmapImage or SoftwareBitmapSource}
        /// </summary>
        /// <returns>List of dictionaries that stores all the necessary properties to create the GridViewTiles in MainWindow.xaml.cs</returns>
        public async static Task<List<Dictionary<string, object>>> UpgradeOldLauncherXItems()
        {
            // List of Dictionaries that will be returned
            List<Dictionary<string, object>> gridViewTilesProps = new List<Dictionary<string, object>>();

            if (Directory.GetFiles(DataDir).Length == 0)
            {
                return gridViewTilesProps;
            }

            // Create a new list and sort the files
            var list = Directory.GetFiles(DataDir);
            Array.Sort(list, new AlphanumComparatorFast());

            // Loop through the files, and create GridViewTiles as we go
            foreach (string file in list)
            {
                if (Path.GetExtension(file) != ".txt")
                {
                    continue;
                }

                // Open the file to read from.
                // (using: the StreamReader used to leak when any branch threw or continued)
                using (StreamReader sr = File.OpenText(file))
                {
                    string executingPath = "";

                    // Read the first line of the text document, which will give us the ExecutingPath for a GridViewTile
                    executingPath = sr.ReadLine();

                    // An empty/blank legacy file has no path to migrate; skip it rather than
                    // dereference null below.
                    if (string.IsNullOrWhiteSpace(executingPath))
                    {
                        continue;
                    }

                    // Create a new dictionary to store props
                    Dictionary<string, object> tileProps = new Dictionary<string, object>();
                    tileProps.Add("ExecutingPath", executingPath);
                    tileProps.Add("ExecutingArguments", "");

                    // Next, depending on if the executingPath is a file, folder, or website, we need to add props differently
                    if (executingPath.StartsWith("https://") || executingPath.StartsWith("http://"))
                    {
                        // Website
                        tileProps.Add("DisplayText", executingPath);
                        tileProps.Add("ImageSource", IconHelpers.GetWebsiteIcon(executingPath));
                        gridViewTilesProps.Add(tileProps);
                    }
                    else if (IsPathDirectory(executingPath) && Path.Exists(executingPath))
                    {
                        // Folder
                        BitmapImage folderIcon = await IconHelpers.GetFolderIcon(executingPath);
                        tileProps.Add("DisplayText", new DirectoryInfo(executingPath).Name);
                        tileProps.Add("ImageSource", folderIcon);
                        gridViewTilesProps.Add(tileProps);
                    }
                    else if (!IsPathDirectory(executingPath) && Path.Exists(executingPath))
                    {
                        // File
                        tileProps.Add("DisplayText", Path.GetFileName(executingPath));
                        tileProps.Add("ImageSource", await IconHelpers.GetFileIcon(executingPath));
                        gridViewTilesProps.Add(tileProps);
                    }
                    else if (!Path.Exists(executingPath))
                    {
                        // Not a website, and path doesn't exist
                        ErrorPaths.Add(executingPath);
                    }
                }
            }

            return gridViewTilesProps;
        }

        /// <summary>
        /// Method that checks whether there were any errors adding items to LauncherX
        /// </summary>
        /// <returns></returns>
        public static bool ErrorAddingItems()
        {
            return ErrorPaths.Count > 0;
        }

        // Helper methods for saving items
        /// <summary>
        /// Method that serialises a GridViewTile object to a Json file
        /// </summary>
        /// <param name="gridViewTile">GridViewTile to save</param>
        /// <param name="jsonFilePath">Path to save Json file at</param>
        private static void SerialiseGridViewTileToJson(GridViewTile gridViewTile, string jsonFilePath)
        {
            // Use the GridViewTileJson class to write a json file
            var gridViewTileJson = new GridViewTileJson
            {
                executingPath = gridViewTile.ExecutingPath,
                executingArguments = gridViewTile.ExecutingArguments,
                displayText = gridViewTile.DisplayText,
                customImagePath = gridViewTile.CustomImagePath,
                isLinkedFolder = gridViewTile.IsLinkedFolder,
                isAppFolderLink = gridViewTile.IsAppFolderLink,
                tileSizeCategory = gridViewTile.TileSizeCategory
            };

            string itemFilePath = Path.Combine(DataDir, jsonFilePath);
            string jsonString = JsonSerializer.Serialize(gridViewTileJson!, SourceGenerationContext.Default.GridViewTileJson);
            File.WriteAllText(itemFilePath, jsonString);
        }

        /// <summary>
        /// Method that serialises a GridViewTileGroup object to a Json file
        /// </summary>
        /// <param name="gridViewTileGroup">GridViewTileGroup to save</param>
        /// <param name="gridViewTileGroupDir">Path to the directory where files relating to the GridViewTileGroup will be stored</param>
        private static void SerialiseGridViewTileGroupToJson(GridViewTileGroup gridViewTileGroup, string gridViewTileGroupDir)
        {
            // Use the GridViewTileGroupJson class to write a json file
            // Save details about the GridViewTileGroup in a props.json file
            var gridViewTileGroupJson = new GridViewTileGroupJson
            {
                displayText = gridViewTileGroup.DisplayText,

            };

            string grpJsonFilePath = Path.Combine(gridViewTileGroupDir, "props.json");
            string grpJsonString = JsonSerializer.Serialize(gridViewTileGroupJson!, SourceGenerationContext.Default.GridViewTileGroupJson);
            // Write props.json FIRST and flush. A half-written group dir without props.json is what
            // previously caused the unrecoverable "stuck on Loading" crash on next launch, so we
            // make sure the marker file exists before we start writing child item files.
            File.WriteAllText(grpJsonFilePath, grpJsonString);

            // Next, iterate through the items in the GridViewTileGroup, and save the GridViewItems inside to json files
            int localFilename = 0;
            foreach (GridViewTile gridViewTile in gridViewTileGroup.Items)
            {
                SerialiseGridViewTileToJson(gridViewTile, Path.Combine(gridViewTileGroupDir, localFilename.ToString() + ".json"));
                localFilename += 1;
            }
        }

        /// <summary>
        /// Method to write the items in LauncherX to disk
        /// </summary>
        /// <param name="gridViewItems">GridView.Items property</param>
        public static Task SaveLauncherXItems(ItemCollection gridViewItems)
        {
            // Save into the currently active tab's directory (Issue #33 feature 3)
            return SaveLauncherXItems(gridViewItems, CurrentTabIndex);
        }

        /// <summary>
        /// Writes a plain list of controls (NOT bound to a live ItemCollection) to a tab's
        /// directory — used by undo/redo snapshot restore.
        /// </summary>
        public static void SaveLauncherXItems(List<UserControl> items, int tabIndex)
        {
            // Reuse the ItemCollection overload via a temporary collection-like pass: the
            // serializer only iterates, so we duplicate its loop for List<T>.
            string tabDir = GetTabDataDir(tabIndex);
            Directory.CreateDirectory(tabDir);
            System.IO.DirectoryInfo di = new DirectoryInfo(tabDir);
            foreach (FileInfo file in di.GetFiles()) file.Delete();
            foreach (DirectoryInfo dir in di.GetDirectories()) dir.Delete(true);

            int globalFilename = 0;
            foreach (UserControl userControl in items)
            {
                if (userControl is GridViewTile gridViewTile)
                {
                    SerialiseGridViewTileToJson(gridViewTile, Path.Combine(tabDir, globalFilename.ToString() + ".json"));
                }
                else if (userControl is GridViewTileGroup gridViewTileGroup)
                {
                    string tileGroupDir = Path.Combine(tabDir, globalFilename.ToString());
                    Directory.CreateDirectory(tileGroupDir);
                    SerialiseGridViewTileGroupToJson(gridViewTileGroup, tileGroupDir);
                }
                globalFilename++;
            }
        }

        // ================= UNDO/REDO DATA HELPERS =================
        // Snapshots are (relative path, json text) pairs captured either from the LIVE
        // controls (SerialiseItemsToUndoEntries) or copied RAW from disk
        // (ReadTabEntriesForUndoAsync). Restoring writes the pairs back and reloads the
        // tab — so an old snapshot can never be mutated by later edits of live controls.

        /// <summary>
        /// One serialised item for the undo snapshot: its relative path within the tab
        /// directory (e.g. "0.json" or "1/props.json") plus the json text.
        /// </summary>
        public class UndoTabEntry
        {
            public string RelativePath { get; set; } = "";
            public string Json { get; set; } = "";
        }

        /// <summary>
        /// Serialises a list of live tile/group controls into (relative path, json) pairs
        /// using EXACTLY the same layout SaveLauncherXItems writes, so restoring is a
        /// plain file write + reload.
        /// </summary>
        public static List<UndoTabEntry> SerialiseItemsToUndoEntries(List<UserControl> items)
        {
            List<UndoTabEntry> entries = new List<UndoTabEntry>();
            try
            {
                int globalFilename = 0;
                foreach (UserControl userControl in items)
                {
                    if (userControl is GridViewTile gridViewTile)
                    {
                        entries.Add(new UndoTabEntry
                        {
                            RelativePath = globalFilename + ".json",
                            Json = JsonSerializer.Serialize(ToTileJson(gridViewTile), SourceGenerationContext.Default.GridViewTileJson)
                        });
                    }
                    else if (userControl is GridViewTileGroup gridViewTileGroup)
                    {
                        string dirPrefix = globalFilename.ToString();
                        entries.Add(new UndoTabEntry
                        {
                            RelativePath = dirPrefix + "/props.json",
                            Json = JsonSerializer.Serialize(new GridViewTileGroupJson { displayText = gridViewTileGroup.DisplayText },
                                SourceGenerationContext.Default.GridViewTileGroupJson)
                        });
                        int localFilename = 0;
                        foreach (GridViewTile inner in gridViewTileGroup.Items)
                        {
                            entries.Add(new UndoTabEntry
                            {
                                RelativePath = dirPrefix + "/" + localFilename + ".json",
                                Json = JsonSerializer.Serialize(ToTileJson(inner), SourceGenerationContext.Default.GridViewTileJson)
                            });
                            localFilename++;
                        }
                    }
                    globalFilename++;
                }
            }
            catch { }
            return entries;
        }

        /// <summary>
        /// Copies every json file of a tab's data directory into (relative path, json)
        /// pairs WITHOUT deserialising — used to snapshot non-active tabs cheaply.
        /// </summary>
        public static async Task<List<UndoTabEntry>> ReadTabEntriesForUndoAsync(int tabIndex)
        {
            List<UndoTabEntry> entries = new List<UndoTabEntry>();

            // PERF: wait for any pending background save first so we never snapshot
            // half-written data.
            if (_pendingTabSaves.TryRemove(tabIndex, out Task pendingSave))
            {
                try { await pendingSave; } catch { }
            }

            try
            {
                string tabDir = GetTabDataDir(tabIndex);
                if (!Directory.Exists(tabDir))
                {
                    return entries;
                }

                foreach (string file in Directory.GetFiles(tabDir, "*", SearchOption.AllDirectories))
                {
                    // Only json data files matter; skip anything else defensively.
                    if (Path.GetExtension(file) != ".json") continue;
                    try
                    {
                        entries.Add(new UndoTabEntry
                        {
                            RelativePath = Path.GetRelativePath(tabDir, file).Replace('\\', '/'),
                            Json = File.ReadAllText(file)
                        });
                    }
                    catch { }
                }
            }
            catch { }
            return entries;
        }

        /// <summary>
        /// Writes a snapshot's (relative path, json) pairs back to a tab's directory,
        /// replacing whatever is currently there. Schedules through the same background
        /// save pipeline as SaveLauncherXItems so later loads always see complete data.
        /// </summary>
        public static Task RestoreTabEntriesFromUndoAsync(int tabIndex, List<UndoTabEntry> entries)
        {
            string tabDir = GetTabDataDir(tabIndex);
            Directory.CreateDirectory(tabDir);

            List<UndoTabEntry> safeEntries = entries ?? new List<UndoTabEntry>();
            Task prev = _pendingTabSaves.TryGetValue(tabIndex, out Task t) ? t : Task.CompletedTask;
            Task write = Task.Run(async () =>
            {
                try { await prev; } catch { }
                try
                {
                    DirectoryInfo di = new DirectoryInfo(tabDir);
                    foreach (FileInfo file in di.GetFiles())
                    {
                        file.Delete();
                    }
                    foreach (DirectoryInfo dir in di.GetDirectories())
                    {
                        dir.Delete(true);
                    }
                    foreach (UndoTabEntry entry in safeEntries)
                    {
                        string full = Path.Combine(tabDir, entry.RelativePath);
                        Directory.CreateDirectory(Path.GetDirectoryName(full));
                        File.WriteAllText(full, entry.Json);
                    }
                }
                catch { }
            });
            _pendingTabSaves[tabIndex] = write;
            return write;
        }

        /// <summary>
        /// Method to write the items in LauncherX to a specific tab's directory on disk.
        /// PERFORMANCE (user: tab switching was slow): serialisation happens on the UI thread
        /// (reads live controls) but the file WRITES happen on a background thread — the caller
        /// gets a Task and LoadLauncherXItems awaits it for the target tab before reading, so
        /// rapid tab switches can never read half-written data.
        /// </summary>
        public static Task SaveLauncherXItems(ItemCollection gridViewItems, int tabIndex)
        {
            string tabDir = GetTabDataDir(tabIndex);
            Directory.CreateDirectory(tabDir);

            // UI thread: serialise every item to (relative path, json) pairs
            var entries = new List<KeyValuePair<string, string>>();
            int globalFilename = 0;
            foreach (UserControl userControl in gridViewItems)
            {
                if (userControl is GridViewTile gridViewTile)
                {
                    entries.Add(new KeyValuePair<string, string>(
                        globalFilename + ".json",
                        JsonSerializer.Serialize(ToTileJson(gridViewTile), SourceGenerationContext.Default.GridViewTileJson)));
                }
                else if (userControl is GridViewTileGroup gridViewTileGroup)
                {
                    string dirPrefix = globalFilename.ToString();
                    entries.Add(new KeyValuePair<string, string>(
                        dirPrefix + "/props.json",
                        JsonSerializer.Serialize(new GridViewTileGroupJson { displayText = gridViewTileGroup.DisplayText },
                            SourceGenerationContext.Default.GridViewTileGroupJson)));
                    int localFilename = 0;
                    foreach (GridViewTile inner in gridViewTileGroup.Items)
                    {
                        entries.Add(new KeyValuePair<string, string>(
                            dirPrefix + "/" + localFilename + ".json",
                            JsonSerializer.Serialize(ToTileJson(inner), SourceGenerationContext.Default.GridViewTileJson)));
                        localFilename++;
                    }
                }
                globalFilename++;
            }

            // Background: clear the tab directory and write everything
            Task prev = _pendingTabSaves.TryGetValue(tabIndex, out Task t) ? t : Task.CompletedTask;
            Task write = Task.Run(async () =>
            {
                try { await prev; } catch { }
                try
                {
                    DirectoryInfo di = new DirectoryInfo(tabDir);
                    foreach (FileInfo file in di.GetFiles())
                    {
                        file.Delete();
                    }
                    foreach (DirectoryInfo dir in di.GetDirectories())
                    {
                        dir.Delete(true);
                    }
                    foreach (KeyValuePair<string, string> entry in entries)
                    {
                        string full = Path.Combine(tabDir, entry.Key);
                        Directory.CreateDirectory(Path.GetDirectoryName(full));
                        File.WriteAllText(full, entry.Value);
                    }
                }
                catch { }
            });
            _pendingTabSaves[tabIndex] = write;
            return write;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, Task> _pendingTabSaves
            = new System.Collections.Concurrent.ConcurrentDictionary<int, Task>();

        /// <summary>
        /// Serialises ALL data-related archive operations (backup, export, restore/import).
        /// The background tab-save tasks delete and rewrite files under Files\ while a backup
        /// enumerates the very same tree — without this lock those two raced and the zip could
        /// miss items or fail outright (root cause of "backup doesn't work").
        /// </summary>
        private static readonly object _dataArchiveLock = new object();

        /// <summary>
        /// Waits (with a timeout) for every pending background tab save to finish writing.
        /// Call BEFORE creating a backup/export zip or restoring data, so the archive captures
        /// the latest state and a stale pending write can't race the restore.
        /// </summary>
        public static void FlushPendingTabSaves(int timeoutMs = 10000)
        {
            try
            {
                List<Task> tasks = new List<Task>();
                foreach (KeyValuePair<int, Task> kv in _pendingTabSaves)
                {
                    if (kv.Value != null && !kv.Value.IsCompleted)
                    {
                        tasks.Add(kv.Value);
                    }
                }
                if (tasks.Count > 0)
                {
                    try { Task.WaitAll(tasks.ToArray(), timeoutMs); } catch { }
                }
            }
            catch { }
        }

        /// <summary>
        /// Waits (with a timeout) for the pending background save of ONE tab to finish.
        /// </summary>
        public static void FlushPendingTabSave(int tabIndex, int timeoutMs = 10000)
        {
            try
            {
                if (_pendingTabSaves.TryGetValue(tabIndex, out Task t) && t != null && !t.IsCompleted)
                {
                    try { t.Wait(timeoutMs); } catch { }
                }
            }
            catch { }
        }

        /// <summary>
        /// Extracts the serialisable state of a tile (shared by all save paths).
        /// </summary>
        private static GridViewTileJson ToTileJson(GridViewTile gridViewTile)
        {
            return new GridViewTileJson
            {
                executingPath = gridViewTile.ExecutingPath,
                executingArguments = gridViewTile.ExecutingArguments,
                displayText = gridViewTile.DisplayText,
                customImagePath = gridViewTile.CustomImagePath,
                isLinkedFolder = gridViewTile.IsLinkedFolder,
                isAppFolderLink = gridViewTile.IsAppFolderLink,
                tileSizeCategory = gridViewTile.TileSizeCategory
            };
        }

        // Helper methods for loading items

        /// <summary>
        /// Create a GridViewTile object from a Json file
        /// </summary>
        /// <param name="jsonFile">Path to Json file</param>
        /// <returns>GridViewTile</returns>
        private async static Task<GridViewTile> DeserialiseJsonToGridViewTile(string jsonFile)
        {
            // Guard against partially-written / missing files (Issue #33 follow-up: corrupt data
            // shouldn't crash startup).
            if (!File.Exists(jsonFile))
            {
                return null;
            }

            // Deserialise the json
            string jsonString;
            GridViewTileJson gridViewTileJson;
            try
            {
                jsonString = File.ReadAllText(jsonFile);
                gridViewTileJson = JsonSerializer.Deserialize<GridViewTileJson>(jsonString, SourceGenerationContext.Default.GridViewTileJson);
            }
            catch
            {
                return null;
            }

            if (gridViewTileJson == null)
            {
                return null;
            }

            // Normalise null JSON fields ("executingPath": null in a hand-edited/partial file
            // used to NRE below and abort the whole tab load).
            gridViewTileJson.executingPath ??= "";
            gridViewTileJson.executingArguments ??= "";
            gridViewTileJson.displayText ??= "";
            gridViewTileJson.customImagePath ??= "";

            // Create a new GridViewTile
            GridViewTile gridViewTile = new GridViewTile();
            gridViewTile.ExecutingPath = gridViewTileJson.executingPath;
            gridViewTile.ExecutingArguments = gridViewTileJson.executingArguments;
            gridViewTile.DisplayText = gridViewTileJson.displayText;
            // Honour the CURRENT ShowFileExtensions setting for auto-derived file names — the
            // stored display text may predate a settings toggle (user: "show file extensions
            // doesn't work" — toggling used to have no effect on existing/loaded items).
            LauncherXWinUI.MainWindow.UpdateTileDisplayTextForExtensionSetting(gridViewTile);
            gridViewTile.IsLinkedFolder = gridViewTileJson.isLinkedFolder;
            gridViewTile.IsAppFolderLink = gridViewTileJson.isAppFolderLink;
            // Tile size category is round-tripped for file-format compatibility only; it never
            // sizes the tile any more (LayoutGroupBoxes owns every size).
            if (gridViewTileJson.tileSizeCategory >= 0 && gridViewTileJson.tileSizeCategory <= 2)
            {
                gridViewTile.TileSizeCategory = gridViewTileJson.tileSizeCategory;
            }
            // Explicit pre-layout size: a tile with Size == 0 stretches to its container and
            // renders its icon at MAXIMUM size until the first LayoutGroupBoxes pass. This value
            // is overwritten by that pass and only bridges the gap before it runs.
            gridViewTile.Size = GridScale;

            // Depending on if a custom icon is used, we need to retrieve the icon in different ways
            if (gridViewTileJson.customImagePath != "" && File.Exists(gridViewTileJson.customImagePath))
            {
                // Load the custom image in GridViewTile
                BitmapImage image = new BitmapImage();
                image.UriSource = new Uri(gridViewTileJson.customImagePath, UriKind.Absolute);
                gridViewTile.CustomImagePath = gridViewTileJson.customImagePath;
                gridViewTile.ImageSource = image;
            }
            // Manually retrieve the icon depending on if its a website, folder, or file
            else if (gridViewTileJson.executingPath.StartsWith("https://") || gridViewTileJson.executingPath.StartsWith("http://"))
            {
                // Website
                gridViewTile.ImageSource = IconHelpers.GetWebsiteIcon(gridViewTileJson.executingPath);
            }
            else if (IsPathDirectory(gridViewTileJson.executingPath) && Path.Exists(gridViewTileJson.executingPath))
            {
                // Folder
                BitmapImage folderIcon = await IconHelpers.GetFolderIcon(gridViewTileJson.executingPath);
                gridViewTile.ImageSource = folderIcon;
            }
            else if (!IsPathDirectory(gridViewTileJson.executingPath) && Path.Exists(gridViewTileJson.executingPath))
            {
                // File
                gridViewTile.ImageSource = await IconHelpers.GetFileIcon(gridViewTileJson.executingPath);

            }
            else if (!Path.Exists(gridViewTileJson.executingPath) && gridViewTileJson.isLinkedFolder == false)
            {
                // Not a website, not part of a linked folder, and path doesn't exist
                ErrorPaths.Add(gridViewTileJson.executingPath);
                return null;
            }

            return gridViewTile;
        }

        /// <summary>
        /// Create a GridViewTileGroup object from a json file
        /// </summary>
        /// <param name="tileGroupDir">Directory where the group is serialised</param>
        /// <returns>GridViewTileGroup</returns>
        private async static Task<GridViewTileGroup> DeserialiseDirectoryToGridViewTileGroup(string tileGroupDir)
        {
            // Find the props.json file and deserialise it

            // Create a new GridViewTileGroup
            GridViewTileGroup gridViewTileGroup = new GridViewTileGroup();
            gridViewTileGroup.Size = GridScale;

            // GUARD: a group folder with no valid props.json is corrupt (e.g. a half-written
            // save, or a manually deleted file). Loading it used to throw DirectoryNotFoundException
            // and leave LauncherX stuck on the "Loading your items..." dialog forever. Skip it
            // gracefully instead so startup always completes.
            string propsPath = Path.Combine(tileGroupDir, "props.json");
            if (!File.Exists(propsPath))
            {
                return null;
            }

            string jsonString = File.ReadAllText(propsPath);
            GridViewTileGroupJson gridViewTileGroupJson;
            try
            {
                gridViewTileGroupJson = JsonSerializer.Deserialize<GridViewTileGroupJson>(jsonString, SourceGenerationContext.Default.GridViewTileGroupJson);
            }
            catch
            {
                // Corrupt props.json: skip the group rather than crashing the whole load.
                return null;
            }

            if (gridViewTileGroupJson == null)
            {
                return null;
            }

            // Assign props to GridViewTileGroup
            gridViewTileGroup.DisplayText = gridViewTileGroupJson.displayText;

            // Next, get all the Json files in the directory where the Group was serialised to
            string[] jsonFiles = Directory.GetFiles(tileGroupDir);
            Array.Sort(jsonFiles, new AlphanumComparatorFast());
            foreach (string jsonFile in jsonFiles)
            {
                if (Path.GetExtension(jsonFile) == ".json" && Path.GetFileNameWithoutExtension(jsonFile) != "props")
                {
                    // Deserialise it to a GridViewTile
                    GridViewTile gridViewTile = await DeserialiseJsonToGridViewTile(jsonFile);
                    if (gridViewTile != null)
                    {
                        gridViewTile.AssociateGroup(gridViewTileGroup);
                        gridViewTileGroup.Items.Add(gridViewTile);
                    }
                }
            }

            return gridViewTileGroup;
        }

        /// <summary>
        /// Method that finds all the GridViewTiles in LauncherX that belong to a linked folder
        /// </summary>
        /// <param name="launcherXItems">List of UserControls in LauncherX</param>
        /// <returns>List of GridViewTiles that belong to a linked folder</returns>
        public static List<GridViewTile> FindAllLinkedFolderGridViewTiles(List<UserControl> launcherXItems)
        {
            List<GridViewTile> LinkedFolderItems = new List<GridViewTile>();
            foreach (UserControl gridViewItem in launcherXItems)
            {
                if (gridViewItem is GridViewTile)
                {
                    GridViewTile gridViewTile = gridViewItem as GridViewTile;

                    if (gridViewTile.IsLinkedFolder == true)
                    {
                        LinkedFolderItems.Add(gridViewTile);
                    }
                }
                else if (gridViewItem is GridViewTileGroup)
                {
                    GridViewTileGroup gridViewTileGroup = gridViewItem as GridViewTileGroup;
                    foreach (GridViewTile tile in gridViewTileGroup.Items)
                    {
                        if (tile.IsLinkedFolder == true)
                        {
                            LinkedFolderItems.Add(tile);
                        }
                    }
                }
            }

            return LinkedFolderItems;
        }

        /// <summary>
        /// Method that retrieves a list of linked folders to LauncherX, based on the list of items that are marked as belonging to a linked folder in LauncherX
        /// </summary>
        /// <param name="linkedFolderItems">List of items that are marked as belonging to a linked folder in LauncherX</param>
        /// <returns>List containing all the paths of linked folders</returns>
        /// <summary>
        /// Scans EVERY tab's item files on disk for entries with isLinkedFolder=true and returns
        /// the distinct folders they live in. The FileSystemWatchers used to be fed only from the
        /// live grid of the CURRENT tab, so a linked folder on any other tab (or one added at
        /// runtime to a non-active tab) never auto-refreshed its contents until a restart.
        /// </summary>
        public static List<string> FindAllLinkedFolderPathsOnDisk()
        {
            List<string> paths = new List<string>();
            try
            {
                int tabCount = Tabs != null ? Tabs.Count : 0;
                for (int tab = 0; tab < tabCount; tab++)
                {
                    string dir = GetTabDataDir(tab);
                    if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                    IEnumerable<string> files;
                    try { files = Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories); }
                    catch { continue; }
                    foreach (string file in files)
                    {
                        try
                        {
                            if (string.Equals(Path.GetFileName(file), "props.json", StringComparison.OrdinalIgnoreCase)) continue;
                            using (System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file)))
                            {
                                System.Text.Json.JsonElement root = doc.RootElement;
                                bool linked = false;
                                if (root.TryGetProperty("isLinkedFolder", out System.Text.Json.JsonElement lf))
                                {
                                    linked = lf.ValueKind == System.Text.Json.JsonValueKind.True;
                                }
                                if (!linked) continue;
                                string exec = "";
                                if (root.TryGetProperty("executingPath", out System.Text.Json.JsonElement ep) && ep.ValueKind == System.Text.Json.JsonValueKind.String)
                                {
                                    exec = ep.GetString() ?? "";
                                }
                                string parent = string.IsNullOrEmpty(exec) ? null : Path.GetDirectoryName(exec);
                                if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent) && !paths.Contains(parent))
                                {
                                    paths.Add(parent);
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return paths;
        }

        public static List<string> FindLinkedFolderPaths(List<GridViewTile> linkedFolderItems)
        {
            List<string> LinkedFolderPaths = new List<string>();
            foreach (GridViewTile viewTile in linkedFolderItems)
            {
                // Path.GetDirectoryName returns null for root paths (e.g. "C:\"); guard so we
                // don't record a bogus " (linked folder)" error entry.
                string parentDir = Path.GetDirectoryName(viewTile.ExecutingPath);

                if (string.IsNullOrEmpty(parentDir) || !Directory.Exists(parentDir))
                {
                    if (!string.IsNullOrEmpty(parentDir) && !ErrorPaths.Contains(parentDir + " (linked folder)"))
                    {
                        ErrorPaths.Add(parentDir + " (linked folder)");
                    }
                    continue;
                }

                if (LinkedFolderPaths.Contains(parentDir) == true)
                {
                    continue;
                }

                LinkedFolderPaths.Add(parentDir);
            }

            return LinkedFolderPaths;
        }

        /// <summary>
        /// Method that removes a specific GridViewTile from a list of UserControls that store a record of the items in LauncherX
        /// </summary>
        /// <param name="launcherXItems">List of UserControls in LauncherX</param>
        /// <param name="itemToRemove">GridViewTile to remove</param>
        private static void RemoveGridViewTileFromLauncherXItemsList(List<UserControl> launcherXItems, GridViewTile itemToRemove)
        {
            // Iterate backwards because we are removing items
            for (int i = launcherXItems.Count - 1; i >= 0; i--)
            {
                if (launcherXItems[i] is GridViewTile)
                {
                    GridViewTile gridViewTile = launcherXItems[i] as GridViewTile;

                    if (gridViewTile == itemToRemove)
                    {
                        launcherXItems.RemoveAt(i);
                        break;
                    }
                }
                else if (launcherXItems[i] is GridViewTileGroup) 
                {
                    GridViewTileGroup gridViewTileGroup = launcherXItems[i] as GridViewTileGroup;
                    if (gridViewTileGroup.Items.Contains(itemToRemove))
                    {
                        gridViewTileGroup.Items.Remove(itemToRemove);
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// Method that updates the items in LauncherX from the linked folders
        /// </summary>
        /// <returns>A list of GridViewTiles/GridViewTileGroups, that can be used in MainWindow to load the items in the GridView</returns>
        public async static Task UpdateItemsFromLinkedFolders(List<UserControl> loadedItems)
        {
            // First, we find all the items in LauncherX that belong to linked folders
            List<GridViewTile> LinkedFolderGridViewTiles = FindAllLinkedFolderGridViewTiles(loadedItems);

            if (LinkedFolderGridViewTiles.Count <= 0)
            {
                // No linked folders at all, do not proceed
                return;
            }

            // The user updates a linked folder by creating new files or deleting files from the folder
            // Account for both types of updates
            // Update type 1: file is deleted from linked folder, remove the corresponding item in LauncherX
            foreach (GridViewTile linkedTile in LinkedFolderGridViewTiles)
            {
                if (!Path.Exists(linkedTile.ExecutingPath))
                {
                    RemoveGridViewTileFromLauncherXItemsList(loadedItems, linkedTile);
                }
            }

            // Update type 2: New files/folders are added to the linked folder
            // Retrieve the list of linked folders added to LauncherX
            List<string> LinkedFolderPaths = FindLinkedFolderPaths(LinkedFolderGridViewTiles);
            if (LinkedFolderPaths.Count <= 0)
            {
                // No linked folders at all, do not proceed
                return;
            }

            // Retrieve the list of all the executingPaths of all items marked as belonging to a linked folder in LauncherX
            List<string> LinkedFolderGridViewTilesExecutingPaths = LinkedFolderGridViewTiles.Select(x => x.ExecutingPath).ToList();

            foreach (string linkedFolder in LinkedFolderPaths)
            {
                // Get all files in the linkedFolder
                // Exclude system files
                List<string> linkedFolderContents = Directory.GetFiles(linkedFolder).Where(x => (new FileInfo(x).Attributes & System.IO.FileAttributes.System) == 0).ToList();
                List<string> linkedFolderFolders = Directory.GetDirectories(linkedFolder).ToList();
                linkedFolderContents.AddRange(linkedFolderFolders);

                foreach (string linkedFolderContent in linkedFolderContents)
                {
                    if (LinkedFolderGridViewTilesExecutingPaths.Contains(linkedFolderContent) == true)
                    {
                        continue;
                    }

                    // Create a new GridViewTile
                    GridViewTile gridViewTile = new GridViewTile();
                    gridViewTile.ExecutingPath = linkedFolderContent;
                    gridViewTile.ExecutingArguments = "";
                    gridViewTile.IsLinkedFolder = true;
                    gridViewTile.Size = GridScale;

                    if (IsPathDirectory(linkedFolderContent))
                    {
                        // Folder
                        gridViewTile.DisplayText = new DirectoryInfo(linkedFolderContent).Name;
                        gridViewTile.ImageSource = await IconHelpers.GetFolderIcon(linkedFolderContent);
                    }
                    else
                    {
                        // File
                        gridViewTile.DisplayText = Path.GetFileName(linkedFolderContent);
                        gridViewTile.ImageSource = await IconHelpers.GetFileIcon(linkedFolderContent);
                    }

                    loadedItems.Add(gridViewTile);
                }
            }
        }

        /// <summary>
        /// Method that loads GridViewTiles/GridViewTileGroups from Json files
        /// </summary>
        /// <returns>A list of GridViewTiles/GridViewTileGroups, that can be used in MainWindow to load the items in the GridView</returns>
        public async static Task<List<UserControl>> LoadLauncherXItems()
        {
            // Load the currently active tab (Issue #33 feature 3)
            return await LoadLauncherXItems(CurrentTabIndex);
        }

        /// <summary>
        /// Loads the items for a specific tab index from disk.
        /// </summary>
        public async static Task<List<UserControl>> LoadLauncherXItems(int tabIndex)
        {
            // List to return
            List<UserControl> loadedItems = new List<UserControl>();

            // PERF: if a background save for THIS tab is still writing, wait for it — a rapid
            // tab switch must never read half-written data.
            if (_pendingTabSaves.TryRemove(tabIndex, out Task pendingSave))
            {
                try { await pendingSave; } catch { }
            }

            string tabDir = GetTabDataDir(tabIndex);
            DiagnosticsLog.Write("LoadLauncherXItems tab=" + tabIndex + " dir='" + tabDir + "' exists=" + Directory.Exists(tabDir));
            if (!Directory.Exists(tabDir))
            {
                try { Directory.CreateDirectory(tabDir); } catch { }
                return loadedItems;
            }

            // Get a list of all paths in the tab dir, and sort them numerically
            List<string> files;
            List<string> folders;
            try
            {
                files = Directory.GetFiles(tabDir).ToList();
                folders = Directory.GetDirectories(tabDir).ToList();
            }
            catch (Exception ex)
            {
                DiagnosticsLog.Write("LoadLauncherXItems: cannot enumerate '" + tabDir + "': " + ex.Message);
                return loadedItems;
            }
            files.AddRange(folders);

            // allPaths stores the serialised items from LauncherX, in order
            string[] allPaths = files.ToArray();
            Array.Sort(allPaths, new AlphanumComparatorFast());

            foreach (string path in allPaths)
            {
                if (Path.GetExtension(path) == ".json")
                {
                    GridViewTile gridViewTile = await DeserialiseJsonToGridViewTile(path);
                    if (gridViewTile == null)
                    {
                        // Only the failures are logged: a skipped item is a bug, a loaded one is
                        // the normal case and would just flood the report.
                        DiagnosticsLog.Write("  item SKIPPED: " + Path.GetFileName(path));
                    }
                    if (gridViewTile != null)
                    {
                        loadedItems.Add(gridViewTile);
                    }
                }
                else if (IsPathDirectory(path))
                {
                    // Create a new GridViewTileGroup. Skip corrupt groups (null) so a single bad
                    // group folder can never abort the whole load and strand the loading dialog.
                    GridViewTileGroup gridViewTileGroup = await DeserialiseDirectoryToGridViewTileGroup(path);
                    DiagnosticsLog.Write("  group '" + Path.GetFileName(path) + "' -> " + (gridViewTileGroup == null ? "SKIPPED" : "ok (" + gridViewTileGroup.Items.Count + " items)"));
                    if (gridViewTileGroup != null)
                    {
                        loadedItems.Add(gridViewTileGroup);
                    }
                }
            }

            // Now, we need to deal with linked folders
            await UpdateItemsFromLinkedFolders(loadedItems);

            DiagnosticsLog.Write("LoadLauncherXItems tab=" + tabIndex + " -> " + loadedItems.Count + " item(s)");
            return loadedItems;
        }

        // GLOBAL SEARCH ACROSS ALL TABS (Issue #33 features 2, 3, 4)

        /// <summary>
        /// Classifies an executing path into one of the search categories used for sorting:
        /// "Links" (http/https), "Folders" (directory), or "Apps" (everything else, incl. files).
        /// </summary>
        public static string ClassifyCategory(string executingPath)
        {
            if (string.IsNullOrEmpty(executingPath))
            {
                return "Apps";
            }
            if (executingPath.StartsWith("http://") || executingPath.StartsWith("https://"))
            {
                return "Links";
            }
            if (IsPathDirectory(executingPath) && Directory.Exists(executingPath))
            {
                return "Folders";
            }
            return "Apps";
        }

        /// <summary>
        /// Builds a flat, searchable index of every item across every tab (Issue #33/2). Each entry
        /// records the item's display name, path, icon, category, tab index and containing group so
        /// the UI can render icons (feature 3) and the activation logic can navigate correctly.
        /// Group names are included as their own searchable entries too.
        /// </summary>
        public async static Task<List<SearchResultItem>> BuildGlobalSearchIndex()
        {
            List<SearchResultItem> results = new List<SearchResultItem>();

            for (int tabIndex = 0; tabIndex < Tabs.Count; tabIndex++)
            {
                string tabDir = GetTabDataDir(tabIndex);
                if (!Directory.Exists(tabDir))
                {
                    continue;
                }

                List<UserControl> items = await LoadLauncherXItems(tabIndex);
                foreach (UserControl control in items)
                {
                    if (control is GridViewTile tile)
                    {
                        results.Add(TileToSearchResult(tile, tabIndex, null));
                    }
                    else if (control is GridViewTileGroup group)
                    {
                        // Add the group itself as a searchable "Folders"-category entry so that
                        // searching a group name surfaces it; clicking it opens that tab + group.
                        results.Add(new SearchResultItem
                        {
                            DisplayText = group.DisplayText,
                            Label = group.DisplayText + SearchContextSuffix("", group.DisplayText, Tabs[tabIndex]),
                            ExecutingPath = "",
                            ExecutingArguments = "",
                            Icon = null,
                            Category = "Folders",
                            TabIndex = tabIndex,
                            GroupName = group.DisplayText
                        });

                        // Add each tile inside the group
                        foreach (GridViewTile groupTile in group.Items)
                        {
                            results.Add(TileToSearchResult(groupTile, tabIndex, group.DisplayText));
                        }
                    }
                }
            }

            return results;
        }

        /// <summary>
        /// SEARCH RESULT LOCATION (user: "the search results don't show which folder the file is
        /// in — they just say Home, which is wrong"): the suffix used to carry only the TAB name
        /// ("Home"), which tells nothing about where the item actually lives. Now it names the
        /// real place:
        ///   * inside a LauncherX folder  -> "(in Notes)"
        ///   * a folder entry itself      -> "(folder)"
        ///   * a web link                 -> "(github.com)"
        ///   * a file / shortcut / dir    -> its PHYSICAL parent folder, shortened to the part
        ///                                   below the user profile ("Desktop", "Desktop\\Games")
        ///   * nothing to show            -> "(Home)" (tab name as the last resort)
        /// When more than one tab exists the tab is appended ("(in Notes • Work)") so results
        /// from different tabs can be told apart; with a single tab it stays out of the way.
        /// </summary>
        public static string SearchContextSuffix(string executingPath, string groupName, string tabName)
        {
            string path = executingPath ?? "";
            string loc;
            if (path.Length == 0 && !string.IsNullOrEmpty(groupName))
            {
                loc = "folder";                       // the group's own entry
            }
            else if (!string.IsNullOrEmpty(groupName))
            {
                loc = "in " + groupName;
            }
            else if (path.StartsWith("http://") || path.StartsWith("https://"))
            {
                try { loc = new Uri(path).Host; } catch { loc = "web"; }
            }
            else if (path.Length > 0)
            {
                try
                {
                    string dir = Path.GetDirectoryName(path.TrimEnd('\\', '/'));
                    if (string.IsNullOrEmpty(dir)) dir = Path.GetPathRoot(path) ?? "";
                    string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    if (!string.IsNullOrEmpty(home) && dir.Length > home.Length &&
                        dir.StartsWith(home, StringComparison.OrdinalIgnoreCase))
                    {
                        dir = dir.Substring(home.Length).TrimStart('\\', '/');
                    }
                    else if (!string.IsNullOrEmpty(home) && dir.Equals(home, StringComparison.OrdinalIgnoreCase))
                    {
                        dir = Path.GetFileName(home);
                    }
                    loc = string.IsNullOrEmpty(dir) ? "root" : dir;
                }
                catch { loc = tabName ?? ""; }
            }
            else
            {
                loc = tabName ?? "";
            }

            if (loc.Length == 0) loc = tabName ?? "";
            try
            {
                if (Tabs != null && Tabs.Count > 1 && !string.IsNullOrEmpty(tabName)) loc += " • " + tabName;
            }
            catch { }
            return "  (" + loc + ")";
        }

        private static SearchResultItem TileToSearchResult(GridViewTile tile, int tabIndex, string groupName)
        {
            string category = ClassifyCategory(tile.ExecutingPath);
            string context = SearchContextSuffix(tile.ExecutingPath, groupName, Tabs[tabIndex]);

            return new SearchResultItem
            {
                DisplayText = tile.DisplayText,
                Label = tile.DisplayText + context,
                ExecutingPath = tile.ExecutingPath,
                ExecutingArguments = tile.ExecutingArguments,
                Icon = tile.ImageSource,
                Category = category,
                TabIndex = tabIndex,
                GroupName = groupName
            };
        }

        /// <summary>
        /// Builds the global search index purely from the SERIALIZED data on disk — no UI
        /// objects touched, so it can run on a BACKGROUND thread (user: clicking the search box
        /// froze the UI while the old index built on the UI thread). Icons are left null; the
        /// caller hydrates them from in-memory tiles afterwards.
        /// </summary>
        public static List<SearchResultItem> BuildGlobalSearchIndexFromDisk()
        {
            List<SearchResultItem> results = new List<SearchResultItem>();

            for (int tabIndex = 0; tabIndex < Tabs.Count; tabIndex++)
            {
                string tabDir = GetTabDataDir(tabIndex);
                if (!Directory.Exists(tabDir))
                {
                    continue;
                }

                // Top-level tiles
                foreach (string path in Directory.GetFiles(tabDir, "*.json"))
                {
                    GridViewTileJson tile = TryParseTileJson(path);
                    if (tile != null)
                    {
                        results.Add(TileJsonToSearchResult(tile, tabIndex, null));
                    }
                }

                // Groups: props.json + child tiles
                foreach (string dir in Directory.GetDirectories(tabDir))
                {
                    string propsPath = Path.Combine(dir, "props.json");
                    if (!File.Exists(propsPath))
                    {
                        continue;
                    }
                    try
                    {
                        GridViewTileGroupJson grp = JsonSerializer.Deserialize<GridViewTileGroupJson>(
                            File.ReadAllText(propsPath), SourceGenerationContext.Default.GridViewTileGroupJson);
                        if (grp == null)
                        {
                            continue;
                        }
                        string groupName = grp.displayText ?? "";
                        results.Add(new SearchResultItem
                        {
                            DisplayText = groupName,
                            Label = groupName + SearchContextSuffix("", groupName, Tabs[tabIndex]),
                            ExecutingPath = "",
                            ExecutingArguments = "",
                            Icon = null,
                            Category = "Folders",
                            TabIndex = tabIndex,
                            GroupName = groupName
                        });

                        foreach (string child in Directory.GetFiles(dir, "*.json"))
                        {
                            if (Path.GetFileNameWithoutExtension(child) == "props")
                            {
                                continue;
                            }
                            GridViewTileJson childTile = TryParseTileJson(child);
                            if (childTile != null)
                            {
                                results.Add(TileJsonToSearchResult(childTile, tabIndex, groupName));
                            }
                        }
                    }
                    catch { }
                }
            }

            return results;
        }

        private static GridViewTileJson TryParseTileJson(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }
                GridViewTileJson json = JsonSerializer.Deserialize<GridViewTileJson>(
                    File.ReadAllText(path), SourceGenerationContext.Default.GridViewTileJson);
                if (json == null)
                {
                    return null;
                }
                json.executingPath ??= "";
                json.displayText ??= "";
                return json;
            }
            catch
            {
                return null;
            }
        }

        private static SearchResultItem TileJsonToSearchResult(GridViewTileJson tile, int tabIndex, string groupName)
        {
            string category = ClassifyCategory(tile.executingPath);
            string context = SearchContextSuffix(tile.executingPath, groupName, Tabs[tabIndex]);
            return new SearchResultItem
            {
                DisplayText = tile.displayText,
                Label = tile.displayText + context,
                ExecutingPath = tile.executingPath,
                ExecutingArguments = tile.executingArguments,
                Icon = null,
                Category = category,
                TabIndex = tabIndex,
                GroupName = groupName
            };
        }

        /// <summary>
        /// Sorts search results STRICTLY by the user's configured category order (Issue #33/4),
        /// then alphabetically within each category (user: mixed-looking results were reported
        /// as "the order setting is not respected" — relevance interleaving is removed so the
        /// configured grouping is always obvious).
        /// </summary>
        public static List<SearchResultItem> SortSearchResults(List<SearchResultItem> results)
        {
            Dictionary<string, int> rank = new Dictionary<string, int>();
            for (int i = 0; i < SearchSortOrder.Count; i++)
            {
                rank[SearchSortOrder[i]] = i;
            }

            return results
                .OrderBy(r => rank.ContainsKey(r.Category) ? rank[r.Category] : int.MaxValue)
                .ThenBy(r => r.DisplayText, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// THE single LauncherX data-archive format, shared by backup AND "Export data":
        ///   userSettings.json      — all settings
        ///   windowPlace.json       — window placement (if present)
        ///   Files/**               — every item of every tab
        /// The Backups folder, logs and staging directories are deliberately excluded so an
        /// export can never nest backup zips inside itself. Callers must FlushPendingTabSaves()
        /// and WriteSettingsFile() first so the archive captures the latest state.
        /// </summary>
        private static void WriteDataZip(string zipPath)
        {
            if (File.Exists(zipPath))
            {
                File.Delete(zipPath);
            }

            using (ZipArchive zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                // Settings file
                string settingsFile = Path.Combine(SettingsDir, "userSettings.json");
                if (File.Exists(settingsFile))
                {
                    zip.CreateEntryFromFile(settingsFile, "userSettings.json");
                }

                // Window placement (written by WinUIEx on close; optional)
                string windowPlaceFile = Path.Combine(SettingsDir, "windowPlace.json");
                if (File.Exists(windowPlaceFile))
                {
                    zip.CreateEntryFromFile(windowPlaceFile, "windowPlace.json");
                }

                // Every file under the Files directory, preserving relative paths.
                // Skip anything inside the backup directory itself: if a user pointed the
                // backup location into Files, the archive used to pick up its own
                // in-progress zip (and every older backup), so it never completed.
                string backupDirPrefix = null;
                try
                {
                    string bd = GetEffectiveBackupDir();
                    if (!string.IsNullOrWhiteSpace(bd)) backupDirPrefix = Path.GetFullPath(bd).TrimEnd('\\', '/') + "\\";
                }
                catch { }
                if (Directory.Exists(DataDir))
                {
                    foreach (string file in Directory.GetFiles(DataDir, "*", SearchOption.AllDirectories))
                    {
                        if (backupDirPrefix != null)
                        {
                            string fullFile;
                            try { fullFile = Path.GetFullPath(file); } catch { fullFile = file; }
                            if (fullFile.StartsWith(backupDirPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                        }
                        string relativePath = "Files/" + Path.GetRelativePath(DataDir, file).Replace('\\', '/');
                        zip.CreateEntryFromFile(file, relativePath);
                    }
                }
            }
        }

        /// <summary>
        /// Creates a zip backup of the LauncherX data in the Backups directory, using the
        /// unified archive format (userSettings.json + optional windowPlace.json + Files/).
        /// Old backups beyond AutoBackupMaxCount are pruned (oldest first).
        /// </summary>
        /// <returns>The full path of the created backup zip, or null on failure.</returns>
        public static string CreateBackup()
        {
            lock (_dataArchiveLock)
            {
                try
                {
                    string backupDir = GetEffectiveBackupDir();
                    Directory.CreateDirectory(backupDir);

                    string timestamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
                    string backupPath = Path.Combine(backupDir, "backup_" + timestamp + ".zip");

                    // If a backup with this name somehow exists, remove it first
                    if (File.Exists(backupPath))
                    {
                        File.Delete(backupPath);
                    }

                    // ATOMIC WRITE (bugfix: backups silently stopped being created). Write to a fixed
                    // temp name first, then rename. Previously a failed/interrupted zip left the
                    // settings file half-updated and every subsequent backup attempt could fail on a
                    // corrupt archive; with the temp file, a crash can never corrupt a real backup.
                    string tempPath = Path.Combine(backupDir, Classes.AutoBackupClass.CreateBackupTempFileName);
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }

                    WriteDataZip(tempPath);

                    File.Move(tempPath, backupPath);

                    // Record the time of this backup so startup logic can decide whether to back up
                    LastBackupUtc = DateTime.UtcNow;
                    WriteSettingsFile();

                    // Prune old backups
                    PruneOldBackups();

                    return backupPath;
                }
                catch
                {
                    return null;
                }
            }
        }

        /// <summary>
        /// Deletes the oldest backups so that at most AutoBackupMaxCount remain.
        /// </summary>
        public static void PruneOldBackups()
        {
            try
            {
                string backupDir = GetEffectiveBackupDir();
                if (!Directory.Exists(backupDir))
                {
                    return;
                }

                List<string> backups = Directory.GetFiles(backupDir, "backup_*.zip").ToList();
                // Sort by creation time, oldest first
                backups.Sort((a, b) => File.GetCreationTimeUtc(a).CompareTo(File.GetCreationTimeUtc(b)));

                int maxCount = AutoBackupMaxCount < 1 ? 1 : AutoBackupMaxCount;
                while (backups.Count > maxCount)
                {
                    File.Delete(backups[0]);
                    backups.RemoveAt(0);
                }
            }
            catch
            {
                // Ignore pruning failures
            }
        }

        /// <summary>
        /// Returns the list of available backup zip files, newest first.
        /// </summary>
        public static List<string> GetBackups()
        {
            List<string> backups = new List<string>();
            string backupDir = GetEffectiveBackupDir();
            if (Directory.Exists(backupDir))
            {
                backups = Directory.GetFiles(backupDir, "backup_*.zip").ToList();
                backups.Sort((a, b) => File.GetCreationTimeUtc(b).CompareTo(File.GetCreationTimeUtc(a)));
            }
            return backups;
        }

        /// <summary>
        /// Restores user data from a LauncherX archive (a backup zip OR an exported data zip —
        /// both share the same unified format): userSettings.json, optional windowPlace.json and
        /// the Files/ tree with every tab's items. Only those data entries are extracted, so
        /// archives that happen to contain extra content (old exports with nested Backups/ or
        /// logs) are imported cleanly without dragging that baggage back in.
        ///
        /// The archive is fully validated and staged FIRST; current data is only swapped once
        /// the staged content is proven readable, and a safety copy of the current data is kept
        /// until the very end so a mid-restore failure can roll everything back.
        /// </summary>
        /// <param name="archiveZipPath">Path to the backup/export zip to restore.</param>
        /// <returns>true on success.</returns>
        public static bool RestoreBackup(string archiveZipPath)
        {
            lock (_dataArchiveLock)
            {
                string stagingDir = null;
                string safetyDir = null;
                try
                {
                    if (!File.Exists(archiveZipPath))
                    {
                        return false;
                    }

                    // ---- 1. Validate: the zip must contain userSettings.json. Files/ is
                    // optional, so a settings-only archive is a valid (if empty) restore.
                    bool foundSettings = false;
                    using (ZipArchive zip = ZipFile.OpenRead(archiveZipPath))
                    {
                        foreach (ZipArchiveEntry entry in zip.Entries)
                        {
                            if (entry.FullName == "userSettings.json")
                            {
                                foundSettings = true;
                                break;
                            }
                        }
                    }
                    if (!foundSettings)
                    {
                        return false;
                    }

                    // ---- 2. Extract ONLY the data entries into a staging directory. Never
                    // extract blindly: an old full-folder export zip contains Backups/ (with
                    // nested zips), logs and staging leftovers that must not be restored.
                    stagingDir = Path.Combine(SettingsDir, "restore_staging");
                    if (Directory.Exists(stagingDir))
                    {
                        try { Directory.Delete(stagingDir, true); } catch { }
                    }
                    Directory.CreateDirectory(stagingDir);

                    using (ZipArchive zip = ZipFile.OpenRead(archiveZipPath))
                    {
                        foreach (ZipArchiveEntry entry in zip.Entries)
                        {
                            string name = entry.FullName;
                            bool isData = name == "userSettings.json"
                                || name == "windowPlace.json"
                                || name.StartsWith("Files/", StringComparison.OrdinalIgnoreCase);
                            if (!isData)
                            {
                                continue;
                            }

                            string dest = Path.Combine(stagingDir, name.Replace('/', '\\'));
                            if (string.IsNullOrEmpty(entry.Name))
                            {
                                // Directory entry
                                Directory.CreateDirectory(dest);
                                continue;
                            }
                            Directory.CreateDirectory(Path.GetDirectoryName(dest));
                            entry.ExtractToFile(dest, true);
                        }
                    }

                    // ---- 3. Safety copy of the CURRENT data (settings + Files tree). If any
                    // later step fails, everything is rolled back from here.
                    safetyDir = Path.Combine(SettingsDir, "restore_safety");
                    if (Directory.Exists(safetyDir))
                    {
                        try { Directory.Delete(safetyDir, true); } catch { }
                    }
                    Directory.CreateDirectory(safetyDir);
                    string safetyFilesDir = Path.Combine(safetyDir, "Files");
                    if (Directory.Exists(DataDir))
                    {
                        Directory.Move(DataDir, safetyFilesDir);
                    }
                    else
                    {
                        Directory.CreateDirectory(safetyFilesDir);
                    }
                    string currentSettings = Path.Combine(SettingsDir, "userSettings.json");
                    if (File.Exists(currentSettings))
                    {
                        File.Copy(currentSettings, Path.Combine(safetyDir, "userSettings.json"), true);
                    }
                    string currentWindowPlace = Path.Combine(SettingsDir, "windowPlace.json");
                    if (File.Exists(currentWindowPlace))
                    {
                        File.Copy(currentWindowPlace, Path.Combine(safetyDir, "windowPlace.json"), true);
                    }

                    // ---- 4. Swap in the staged content. Any failure below triggers rollback.
                    try
                    {
                        Directory.CreateDirectory(DataDir);

                        // Settings
                        string stagedSettings = Path.Combine(stagingDir, "userSettings.json");
                        if (File.Exists(stagedSettings))
                        {
                            File.Copy(stagedSettings, currentSettings, true);
                        }

                        // Window placement (optional)
                        string stagedWindowPlace = Path.Combine(stagingDir, "windowPlace.json");
                        if (File.Exists(stagedWindowPlace))
                        {
                            File.Copy(stagedWindowPlace, currentWindowPlace, true);
                        }
                        else if (File.Exists(currentWindowPlace))
                        {
                            // The archive carries no placement info: drop the stale one so the
                            // restored window placement doesn't leak across data sets.
                            try { File.Delete(currentWindowPlace); } catch { }
                        }

                        // Items: move the staged Files tree in
                        string stagedFiles = Path.Combine(stagingDir, "Files");
                        if (Directory.Exists(stagedFiles))
                        {
                            foreach (string dir in Directory.GetDirectories(stagedFiles))
                            {
                                Directory.Move(dir, Path.Combine(DataDir, Path.GetFileName(dir)));
                            }
                            foreach (string file in Directory.GetFiles(stagedFiles))
                            {
                                File.Move(file, Path.Combine(DataDir, Path.GetFileName(file)));
                            }
                        }

                        // Any pending background tab save from the pre-restore session must NOT
                        // overwrite the freshly restored files: it was queued against old data
                        // and is now obsolete. Flush it out (it wrote into the moved-away safety
                        // tree or already finished); then drop the tracker entries.
                        foreach (KeyValuePair<int, Task> kv in _pendingTabSaves)
                        {
                            try { kv.Value?.Wait(5000); } catch { }
                            _pendingTabSaves.TryRemove(kv.Key, out _);
                        }
                    }
                    catch
                    {
                        // ---- Rollback: restore the safety copy over the half-swapped state.
                        try
                        {
                            if (Directory.Exists(DataDir))
                            {
                                try { Directory.Delete(DataDir, true); } catch { }
                            }
                            Directory.CreateDirectory(DataDir);
                            string savedFiles = Path.Combine(safetyDir, "Files");
                            if (Directory.Exists(savedFiles))
                            {
                                foreach (string dir in Directory.GetDirectories(savedFiles))
                                {
                                    Directory.Move(dir, Path.Combine(DataDir, Path.GetFileName(dir)));
                                }
                                foreach (string file in Directory.GetFiles(savedFiles))
                                {
                                    File.Move(file, Path.Combine(DataDir, Path.GetFileName(file)));
                                }
                            }
                            string savedSettings = Path.Combine(safetyDir, "userSettings.json");
                            if (File.Exists(savedSettings))
                            {
                                File.Copy(savedSettings, currentSettings, true);
                            }
                            string savedWindowPlace = Path.Combine(safetyDir, "windowPlace.json");
                            if (File.Exists(savedWindowPlace))
                            {
                                File.Copy(savedWindowPlace, currentWindowPlace, true);
                            }
                        }
                        catch { }
                        return false;
                    }

                    // ---- 5. Success: reload settings into memory, then clean up.
                    TryReadSettingsFile();

                    try { Directory.Delete(safetyDir, true); } catch { }
                    try { Directory.Delete(stagingDir, true); } catch { }
                    return true;
                }
                catch
                {
                    try { if (stagingDir != null) { Directory.Delete(stagingDir, true); } } catch { }
                    return false;
                }
            }
        }

    }
}
