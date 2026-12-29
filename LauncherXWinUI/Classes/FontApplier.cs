using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace LauncherXWinUI.Classes
{
    /// <summary>
    /// LIVE FONT PREVIEW (user: changing the app font in Settings must update the UI
    /// immediately, without a restart): updating the app-level typography resources in
    /// ApplyAppFont only affects elements created AFTER the change — already-rendered
    /// elements resolved their {ThemeResource} font when they were built and never
    /// re-resolve it. This helper walks the visual tree and sets FontFamily as a LOCAL
    /// value on every text element (a local value beats style/resource setters), so the
    /// change is visible instantly in both windows.
    ///
    /// SAFETY: icon controls (FontIcon / SymbolIcon / AnimatedIcon) are skipped ENTIRELY
    /// — their glyphs render through an inner template TextBlock bound to the icon font
    /// (Segoe), and setting the app font on it turns icons into unknown-character boxes.
    /// Per-element try/catch keeps one disconnected/failing element from aborting the
    /// whole walk.
    /// </summary>
    public static class FontApplier
    {
        /// <summary>
        /// The FontFamily for the current AppFontFamily setting — MiSans resolves to the
        /// packaged TTF (ms-appx URI form so the shipped font is used), everything else
        /// to the installed font name. Shared by MainWindow.ApplyAppFont and the
        /// Settings window so both always agree on the same family.
        /// </summary>
        public static FontFamily ResolveAppFont()
        {
            string fontName = string.IsNullOrWhiteSpace(UserSettingsClass.AppFontFamily)
                ? "MiSans"
                : UserSettingsClass.AppFontFamily;
            return fontName == "MiSans"
                ? new FontFamily("ms-appx:///Resources/MiSans.ttf#MiSans")
                : new FontFamily(fontName);
        }

        /// <summary>
        /// Sets <paramref name="font"/> on every text element under <paramref name="root"/>
        /// (including the root itself). Recursion covers the entire visual tree — template
        /// generated TextBlocks (buttons, cards, combo items...) included.
        /// </summary>
        public static void ApplyToTree(DependencyObject root, FontFamily font)
        {
            if (root == null || font == null)
            {
                return;
            }

            // FONT-ICON GUARD (user: unknown characters in the search box after a font
            // change): FontIcon/SymbolIcon/AnimatedIcon render their glyph through a
            // template TextBlock ("GlyphElement") whose FontFamily is the icon's own
            // SymbolThemeFontFamily (Segoe MDL2/Fluent). Setting a LOCAL FontFamily on
            // that inner TextBlock overrides the template binding and re-renders the
            // icon glyph with the app font — which lacks those private-use codepoints —
            // producing unknown-character boxes. Never touch anything inside an icon
            // element; the comment below claiming FontIcon is "never touched" was wrong
            // because the walk reached INTO it via its template.
            // PathIcon is included for any font-independent icon the app hosts as a
            // PathIcon/IconElement — its content is geometry, not text, so the font
            // walk has no business touching it.
            if (root is Microsoft.UI.Xaml.Controls.FontIcon
                || root is Microsoft.UI.Xaml.Controls.SymbolIcon
                || root is Microsoft.UI.Xaml.Controls.AnimatedIcon
                || root is Microsoft.UI.Xaml.Controls.PathIcon)
            {
                return;
            }

            try { ApplyToElement(root, font); } catch { }

            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                try
                {
                    ApplyToTree(VisualTreeHelper.GetChild(root, i), font);
                }
                catch { }
            }
        }

        private static void ApplyToElement(DependencyObject element, FontFamily font)
        {
            // TextBlock is the workhorse of every WinUI template; RichTextBlock cascades
            // to its document runs via property inheritance. ContentPresenters with plain
            // string content render through generated TextBlocks, which the walk reaches.
            if (element is TextBlock textBlock)
            {
                // GLYPH-TEXT GUARD (user: unknown character in the search box): some
                // template TextBlocks render ICON GLYPHS through the icon font
                // (SymbolThemeFontFamily = "Segoe Fluent Icons, Segoe MDL2 Assets") — e.g.
                // the AutoSuggestBox delete button's "GlyphElement" (&#xE894;). Those
                // codepoints only exist in the icon font; setting the app font on them
                // produces unknown-character boxes. Never touch glyph text.
                string fontFamilySource = textBlock.FontFamily?.Source ?? "";
                if (fontFamilySource.Contains("Segoe Fluent Icons")
                    || fontFamilySource.Contains("Segoe MDL2"))
                {
                    return;
                }

                textBlock.FontFamily = font;
            }
            else if (element is RichTextBlock richTextBlock)
            {
                richTextBlock.FontFamily = font;
            }
        }
    }
}
