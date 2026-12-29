using LauncherXWinUI.Classes;
using LauncherXWinUI.Controls.GridViewItems;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using WinUIEx;

namespace LauncherXWinUI
{
    /// <summary>
    /// Partial of MainWindow holding search / fuzzy-matching logic (user request #1).
    /// Split out of MainWindow.xaml.cs to keep that file manageable (user request #11).
    /// </summary>
    public sealed partial class MainWindow : WindowEx
    {
        /// <summary>
        /// SEARCH MATCH HIGHLIGHT (beautification): when a result row renders, replace the
        /// plain label with rich Runs — the matched part becomes bold + accent-coloured.
        /// </summary>
        public void SearchResultLabel_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                if (sender is not TextBlock tb) return;
                if (tb.DataContext is not SearchResultItem item) return;

                IList<Run> runs = item.BuildHighlightedRuns();
                if (runs == null) return; // no match in this label — keep plain text

                tb.Inlines.Clear();
                foreach (Run run in runs)
                {
                    tb.Inlines.Add(run);
                }
            }
            catch { }
        }

        // Timestamp of the last index build. A search typed more than 1.5 s after the last build
        // (e.g. the user added items to a folder and searched right away) refreshes the index
        // first, so newly added folder contents are always searchable.
        private System.DateTime _searchIndexStampUtc = System.DateTime.MinValue;

        /// <summary>
        /// Rebuilds GlobalSearchIndex synchronously: waits for pending tab saves so the disk
        /// mirror is current, indexes everything (top-level + folder contents), then merges the
        /// live items of the current tab.
        /// </summary>
        private async System.Threading.Tasks.Task RefreshSearchIndexNowAsync()
        {
            try
            {
                UserSettingsClass.FlushPendingTabSaves(3000);
                List<SearchResultItem> index = UserSettingsClass.BuildGlobalSearchIndexFromDisk();
                MergeLiveItemsIntoSearchIndex(index);
                // The disk-built index carries NO icons (Icon = null for every entry) — that is
                // why search results showed the name only, without the file/website icon (user:
                // "in search the icon of the found file doesn't appear, only its name"). Take
                // them from the live tiles first (instant, current tab), then let the icon
                // cache fill in whatever is not loaded in memory (other tabs).
                HydrateIconsFromLiveTiles(index);
                GlobalSearchIndex = index;
                _searchIndexStampUtc = System.DateTime.UtcNow;
                await HydrateMissingSearchIconsAsync(index);
            }
            catch { }
        }

        /// <summary>
        /// Copies the already-loaded tile icons (current tab, top level AND folder contents)
        /// onto the matching index entries by path. Without this every search result rendered
        /// icon-less because the disk-built index leaves Icon null.
        /// </summary>
        private void HydrateIconsFromLiveTiles(List<SearchResultItem> index)
        {
            try
            {
                var iconByPath = new Dictionary<string, Microsoft.UI.Xaml.Media.Imaging.BitmapImage>();
                foreach (object item in ItemsGridView.Items)
                {
                    if (item is GridViewTile t && !string.IsNullOrEmpty(t.ExecutingPath))
                    {
                        iconByPath[t.ExecutingPath] = t.ImageSource;
                    }
                    else if (item is GridViewTileGroup g)
                    {
                        foreach (GridViewTile inner in g.Items)
                        {
                            if (!string.IsNullOrEmpty(inner.ExecutingPath))
                            {
                                iconByPath[inner.ExecutingPath] = inner.ImageSource;
                            }
                        }
                    }
                }
                foreach (SearchResultItem r in index)
                {
                    if (r.Icon == null && !string.IsNullOrEmpty(r.ExecutingPath)
                        && iconByPath.TryGetValue(r.ExecutingPath, out Microsoft.UI.Xaml.Media.Imaging.BitmapImage img))
                    {
                        r.Icon = img;
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// Fills the icons the live tiles could not provide (items of OTHER tabs, or of folders
        /// that are not open right now) through the shared icon cache. Runs on the UI thread
        /// (BitmapImage), one entry at a time; cached icons return immediately.
        /// </summary>
        private async System.Threading.Tasks.Task HydrateMissingSearchIconsAsync(List<SearchResultItem> index)
        {
            try
            {
                foreach (SearchResultItem r in index)
                {
                    if (r.Icon != null || string.IsNullOrEmpty(r.ExecutingPath)) continue;
                    string path = r.ExecutingPath;
                    Microsoft.UI.Xaml.Media.Imaging.BitmapImage icon = null;
                    try
                    {
                        if (path.StartsWith("http://") || path.StartsWith("https://"))
                        {
                            icon = IconHelpers.GetWebsiteIcon(path);
                        }
                        else if (System.IO.Directory.Exists(path))
                        {
                            icon = await IconHelpers.GetFolderIcon(path);
                        }
                        else
                        {
                            icon = await IconHelpers.GetFileIcon(path);
                        }
                    }
                    catch { }
                    if (icon != null) r.Icon = icon;
                }
            }
            catch { }
        }

        /// <summary>
        /// Adds the live tiles / folder tiles of the current tab that are missing from the
        /// disk-built index (a pending save or a freshly added item inside a folder).
        /// </summary>
        private void MergeLiveItemsIntoSearchIndex(List<SearchResultItem> index)
        {
            try
            {
                var byKey = new Dictionary<string, SearchResultItem>();
                foreach (SearchResultItem r in index)
                {
                    byKey[(r.DisplayText ?? "") + "\u0001" + (r.ExecutingPath ?? "") + "\u0001" + (r.GroupName ?? "")] = r;
                }

                // One lookup, null-safe: an out-of-range CurrentTabIndex (tab removed while a
                // background index build was running) threw on the FIRST tile and the outer
                // catch silently dropped every remaining live tile/group from the index.
                string liveTabName = "";
                try { liveTabName = UserSettingsClass.Tabs[UserSettingsClass.CurrentTabIndex] ?? ""; } catch { }

                void AddLive(GridViewTile tile, string groupName)
                {
                    if (tile == null) return;
                    string text = tile.DisplayText ?? "";
                    string path = tile.ExecutingPath ?? "";
                    string key = text + "\u0001" + path + "\u0001" + (groupName ?? "");
                    if (byKey.TryGetValue(key, out SearchResultItem existing))
                    {
                        // The disk entry already exists but has no icon yet: the live tile owns
                        // the loaded bitmap, so hand it over instead of dropping the live copy.
                        if (existing.Icon == null && tile.ImageSource != null) existing.Icon = tile.ImageSource;
                        return;
                    }
                    var item = new SearchResultItem
                    {
                        DisplayText = text,
                        Label = text + UserSettingsClass.SearchContextSuffix(path, groupName, liveTabName),
                        ExecutingPath = path,
                        ExecutingArguments = tile.ExecutingArguments ?? "",
                        Icon = tile.ImageSource,
                        Category = UserSettingsClass.ClassifyCategory(path),
                        TabIndex = UserSettingsClass.CurrentTabIndex,
                        GroupName = groupName
                    };
                    byKey[key] = item;
                    index.Add(item);
                }

                foreach (object item in ItemsGridView.Items)
                {
                    if (item is GridViewTile t)
                    {
                        AddLive(t, null);
                    }
                    else if (item is GridViewTileGroup g)
                    {
                        string groupName = g.DisplayText ?? "";
                        string key = groupName + "\u0001\u0001" + groupName;
                        if (!byKey.ContainsKey(key))
                        {
                            var gItem = new SearchResultItem
                            {
                                DisplayText = groupName,
                                Label = groupName + UserSettingsClass.SearchContextSuffix("", groupName, liveTabName),
                                ExecutingPath = "",
                                ExecutingArguments = "",
                                Category = "Folders",
                                TabIndex = UserSettingsClass.CurrentTabIndex,
                                GroupName = groupName
                            };
                            byKey[key] = gItem;
                            index.Add(gItem);
                        }
                        foreach (GridViewTile inner in g.Items)
                        {
                            AddLive(inner, groupName);
                        }
                    }
                }
            }
            catch { }
        }

        // Deferred, coalesced index refresh. RefreshSearchIndexNow used to run inside the
        // TextChanged handler (which calls RunSearch), blocking the UI thread for the whole
        // disk flush + index build before the first character appeared. Now the keystroke
        // searches the current index immediately and the rebuild runs at Low priority, then
        // re-runs the same query if the text did not change.
        private bool _searchIndexRefreshQueued;

        private void ScheduleSearchIndexRefresh()
        {
            try
            {
                if ((System.DateTime.UtcNow - _searchIndexStampUtc).TotalMilliseconds <= 1500) return;
                if (_searchIndexRefreshQueued) return;
                _searchIndexRefreshQueued = true;
                bool queued = this.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
                {
                    _searchIndexRefreshQueued = false;
                    string query = LastSearchQuery;
                    await RefreshSearchIndexNowAsync();
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(query) && query == LastSearchQuery) RunSearch(query);
                    }
                    catch { }
                });
                if (!queued) _searchIndexRefreshQueued = false;
            }
            catch { _searchIndexRefreshQueued = false; }
        }

        private void RunSearch(string query)
        {
            LastSearchQuery = query;
            string q = (query ?? "").ToLower().Trim();

            if (!string.IsNullOrWhiteSpace(q))
            {
                ScheduleSearchIndexRefresh();
            }

            if (string.IsNullOrWhiteSpace(q))
            {
                CurrentSearchResults = new List<SearchResultItem>();
                SearchBox.ItemsSource = CurrentSearchResults;
                // PLACEHOLDER WHILE FOCUSED (user report: after typing and then deleting the
                // whole text, the "Search through everything in LauncherX" placeholder
                // REAPPEARED even though the caret was still active in the box): the
                // placeholder must stay HIDDEN the whole time the box has focus — it is
                // restored ONLY on LostFocus (SearchBox_LostFocus). FocusState is unreliable
                // inside TextChanged (the inner TextBox reports Unfocused mid-change), so
                // the focus is tracked via the GotFocus/LostFocus handlers instead.
                try
                {
                    bool hasFocus = _searchBoxHasFocus ||
                        SearchBox.FocusState == FocusState.Keyboard ||
                        SearchBox.FocusState == FocusState.Programmatic;
                    SearchBox.PlaceholderText = hasFocus
                        ? ""
                        : "Search through everything in LauncherX";
                }
                catch { }
                return;
            }

            // STRICT SUBSTRING SEARCH (user request: typing "as" must show ONLY items whose
            // name (or group name) contains "as" — the old subsequence/Levenshtein fallbacks
            // also matched anything with an "a" in it, which the user rejected). Ranking:
            // a hit in the item's own name outranks a hit in the group name; earlier
            // positions in the name outrank later ones.
            var scored = new List<(SearchResultItem item, int score)>();
            foreach (var r in GlobalSearchIndex)
            {
                string text = (r.DisplayText ?? "").ToLower();
                string group = (r.GroupName ?? "").ToLower();
                int score = -1;

                if (text.Contains(q)) score = System.Math.Max(1, 100 - text.IndexOf(q));
                // strictly below any NAME hit: 100 - index can fall to 1, so a flat 90 outranks a
                // long name whose match sits late, contradicting the rule stated above.
                else if (group.Contains(q)) score = 50;

                if (score >= 0)
                {
                    scored.Add((r, score));
                }
            }

            // Carry each result's relevance score on the item itself so the sort (category
            // order first, then best match) can use it.
            foreach (var (item, s) in scored)
            {
                item.Score = s;
            }

            var matches = scored
                .OrderByDescending(s => s.score)
                .Select(s => s.item)
                .ToList();

            CurrentSearchResults = UserSettingsClass.SortSearchResults(matches);
            // SEARCH MATCH HIGHLIGHT (beautification): carry the query so the dropdown can
            // bold the matched part of each label.
            foreach (SearchResultItem r in CurrentSearchResults)
            {
                r.HighlightQuery = q;
            }
            SearchBox.ItemsSource = CurrentSearchResults;

            // SEARCH DIAGNOSTICS (troubleshooting "items inside folders are not shown"):
            // one line per query: how big the index is, how many results came back and how
            // many of them live inside a folder.
            try
            {
                int inFolders = 0;
                foreach (SearchResultItem r in CurrentSearchResults)
                {
                    if (!string.IsNullOrEmpty(r.GroupName) && !string.IsNullOrEmpty(r.ExecutingPath)) inFolders++;
                }
                Classes.DiagnosticsLog.Write("search q='" + q + "' index=" + GlobalSearchIndex.Count
                    + " matches=" + CurrentSearchResults.Count + " inFolders=" + inFolders);
                foreach (SearchResultItem r in CurrentSearchResults)
                {
                    Classes.DiagnosticsLog.Write("search result: '" + r.Label + "' cat=" + r.Category
                        + " score=" + r.Score + " group='" + (r.GroupName ?? "") + "'");
                }
            }
            catch { }

            // RESULT COUNT (beautification): while the box HAS focus the placeholder stays
            // hidden (user request #5). The count is only written into the placeholder when
            // the box is unfocused — it greets the user when they click away.
            try
            {
                if (SearchBox.FocusState == FocusState.Unfocused)
                {
                    int count = CurrentSearchResults.Count;
                    SearchBox.PlaceholderText = count == 0
                        ? "No results for \u201C" + query.Trim() + "\u201D"
                        : count + (count == 1 ? " result for \u201C" : " results for \u201C")
                            + query.Trim() + "\u201D";
                }
            }
            catch { }
        }

        // STRICT SEARCH (user request): the old fuzzy helpers (IsSubsequence / Levenshtein)
        // were removed together with their fallback scoring — matches are substring-only.
    }
}
