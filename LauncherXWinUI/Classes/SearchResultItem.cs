using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Collections.Generic;

namespace LauncherXWinUI.Classes
{
    /// <summary>
    /// Represents one entry in the search results (Issue #33 features 2, 3, 4).
    /// Carries everything the UI needs to render an icon + label and everything the
    /// activation logic needs to either run the item or navigate to its tab/group.
    /// </summary>
    public class SearchResultItem
    {
        /// <summary>Text shown in the dropdown (item name, plus group/tab context).</summary>
        public string Label { get; set; }

        /// <summary>The underlying display name of the item (without context suffix).</summary>
        public string DisplayText { get; set; }

        /// <summary>Path/URL that this item launches.</summary>
        public string ExecutingPath { get; set; }

        /// <summary>Launch arguments, if any.</summary>
        public string ExecutingArguments { get; set; }

        /// <summary>Icon to show before the label (null for groups / web links → glyph instead).</summary>
        public BitmapImage Icon { get; set; }

        /// <summary>Category used for sorting: "Folders", "Apps", or "Links".</summary>
        public string Category { get; set; }

        /// <summary>The tab index this item lives in.</summary>
        public int TabIndex { get; set; }

        /// <summary>Name of the containing group, or null/empty if top-level. For a GROUP entry
        /// this is the group's own name.</summary>
        public string GroupName { get; set; }

        /// <summary>Relevance score from the last search (higher = better match). Used as the
        /// sort key WITHIN each configured category so the best matches surface first.</summary>
        public int Score { get; set; }

        /// <summary>The last query (set by RunSearch) — used to bold the matched part of the
        /// label when the dropdown renders (SEARCH MATCH HIGHLIGHT, beautification pass).</summary>
        public string HighlightQuery { get; set; }

        /// <summary>
        /// SEARCH MATCH HIGHLIGHT: builds the label as rich Runs — the part that matches the
        /// query is bold/accent, the rest is normal. Returns null when there is no query or
        /// no match inside the label (caller falls back to plain text).
        /// </summary>
        public IList<Run> BuildHighlightedRuns()
        {
            string query = HighlightQuery;
            string label = Label;
            if (string.IsNullOrEmpty(query) || string.IsNullOrEmpty(label))
            {
                return null;
            }

            int idx = label.IndexOf(query, System.StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                // Try matching against just the display name portion (the label suffix like
                // "  (in Group • Home)" may not contain the query but the name does).
                idx = label.IndexOf(DisplayText ?? "", System.StringComparison.OrdinalIgnoreCase);
            }
            if (idx < 0)
            {
                return null;
            }

            var runs = new List<Run>();

            if (idx > 0)
            {
                runs.Add(new Run { Text = label.Substring(0, idx) });
            }
            runs.Add(new Run
            {
                Text = label.Substring(idx, System.Math.Min(query.Length, label.Length - idx)),
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                    Microsoft.UI.ColorHelper.FromArgb(0xFF, 0xE8, 0xA1, 0x5D))
            });
            int rest = idx + System.Math.Min(query.Length, label.Length - idx);
            if (rest < label.Length)
            {
                runs.Add(new Run { Text = label.Substring(rest) });
            }
            return runs;
        }

        // ---- Icon visibility helpers (user request: bigger search icons + group/web glyphs) ----

        private bool IsGroupEntry => string.IsNullOrEmpty(ExecutingPath) && !string.IsNullOrEmpty(GroupName);

        private bool IsWebLink =>
            !string.IsNullOrEmpty(ExecutingPath)
            && (ExecutingPath.StartsWith("http://") || ExecutingPath.StartsWith("https://"));

        /// <summary>Collapsed — group entries render a folder FontIcon.</summary>
        public Visibility ShowBitmapIcon => (Icon != null && !IsWebLink) ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>Visible only for a GROUP result (folder glyph).</summary>
        public Visibility ShowGroupGlyph => IsGroupEntry ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>Visible only for web-link results (globe glyph) that lack a bitmap icon.</summary>
        public Visibility ShowWebGlyph => (!IsGroupEntry && IsWebLink && Icon == null) ? Visibility.Visible : Visibility.Collapsed;

        public override string ToString()
        {
            return Label;
        }
    }
}
