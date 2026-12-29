using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace LauncherXWinUI.Classes
{
    /// <summary>
    /// VECTOR GLYPHS (font-independent icons) — replaces text/glyph characters that used
    /// to be rendered THROUGH THE ACTIVE FONT and therefore turned into "unknown
    /// character" boxes whenever the user picks an app font that lacks them.
    ///
    /// Everything here is pure vector geometry (the XAML equivalent of SVG): the shape
    /// is filled by a Brush, not drawn from any font, so font changes can never break it.
    ///
    /// Two consumers:
    ///  - <see cref="VectorGlyph"/> (XAML control, a real IconElement) for icon slots —
    ///    replaces <c>&lt;FontIcon Glyph="&amp;#xE710;"/&gt;</c> ("+", Segoe MDL2 "Add") etc.
    ///  - The Create*Glyph() Path factories for glyphs built in code (KeyPreview captions).
    ///
    /// Coordinate convention: every geometry is authored in a 16x16 box, mirroring the
    /// Segoe MDL2 design grid, so sizes set on the returned shapes map 1:1 to the
    /// FontSize an equivalent FontIcon would use.
    /// </summary>
    public static class VectorGlyphFactory
    {
        /// <summary>
        /// GEOMETRY LIBRARY for <see cref="VectorGlyph"/>, addressed by name through
        /// <see cref="VectorGlyph.Family"/>. Every getter parses a FRESH Geometry instance
        /// (a Geometry cannot be shared between two rendered parents), so each element
        /// safely owns its own copy without explicit cloning.
        /// </summary>
        public static class IconFamily
        {
            /// <summary>Geometry of the Segoe MDL2 "Add" (E710) "+" sign, re-authored for
            /// CRISP rendering: the font's own glyph (segmdl2.ttf) fills the full 16x16 em
            /// square with 1-unit bars at 7.5..8.5 — those half-unit edges anti-alias into
            /// a blurry, asymmetric-looking mark when drawn as vector geometry at 14-16px.
            /// Here the bars are 2 units thick on INTEGER edges (7..9), still perfectly
            /// symmetric about the centre (8,8): clean pixel coverage at scale 1.0 and a
            /// solid, symmetric mark at every other scale. Drawn from geometry — no font.
            /// (Traced font reference: M0,7.5 H7.5 V0 H8.5 V7.5 H16 V8.5 H8.5 V16 H7.5
            /// V8.5 H0 Z — kept here so the original proportions stay documented.)</summary>
            public static Geometry Add =>
                (Geometry)XamlReaderLoad(
                    "M0,7 H7 V0 H9 V7 H16 V9 H9 V16 H7 V9 H0 Z");

            /// <summary>Geometry of a magnifier (search) icon on a 16x16 grid, closely
            /// matching the Segoe MDL2 "Find" (E721) look: circle + diagonal handle.</summary>
            public static Geometry Search =>
                (Geometry)XamlReaderLoad(
                    "M6.5,2 C8.985,2 11,4.015 11,6.5 C11,7.572 10.623,8.557 9.994,9.326 " +
                    "L14,13.336 L13.336,14 L9.326,9.994 C8.557,10.623 7.572,11 6.5,11 " +
                    "C4.015,11 2,8.985 2,6.5 C2,4.015 4.015,2 6.5,2 Z M6.5,3.5 " +
                    "C4.843,3.5 3.5,4.843 3.5,6.5 C3.5,8.157 4.843,9.5 6.5,9.5 " +
                    "C8.157,9.5 9.5,8.157 9.5,6.5 C9.5,4.843 8.157,3.5 6.5,3.5 Z");
        }

        /// <summary>
        /// Resolves a <see cref="VectorGlyph.Family"/> name to its geometry. Unknown names
        /// return null (an intentionally blank icon) so a typo in XAML is loud, not
        /// silently swapped for a different glyph.
        /// </summary>
        public static Geometry ResolveFamilyGeometry(string family)
        {
            switch ((family ?? string.Empty).Trim())
            {
                case "Search":
                    return IconFamily.Search;
                case "Add":
                    return IconFamily.Add;
                default:
                    return null;
            }
        }

        /// <summary>Geometry of a TEXT-STYLED "+" (plus) sign, authored on a 16x16 grid and
        /// perfectly symmetric about the centre (8,8) with 3-unit-thick bars. Used by the
        /// KeyPreview key captions where "+" plays the role of a TEXT character (Ctrl + C)
        /// — deliberately kept chunky/text-like; do NOT swap it for the E710 icon shape.
        /// A single path with two subpaths (one per bar) — no font involved.</summary>
        public static Geometry PlusGeometry =>
            (Geometry)XamlReaderLoad(
                "M4,6.5 H12 V9.5 H4 Z M6.5,4 H9.5 V12 H6.5 Z");

        /// <summary>Geometry of a magnifier (search) icon — kept for the existing
        /// code-built usages (MainWindow QueryIcon); fresh instance per access.</summary>
        public static Geometry SearchGeometry => IconFamily.Search;

        /// <summary>
        /// Builds a font-independent vector "+" as a stretched <see cref="Path"/>.
        /// The brush colour comes from the normal theming/foreground inheritance, exactly
        /// like text would — so the glyph follows light/dark and accent themes.
        /// </summary>
        public static Path CreatePlusGlyph()
        {
            return CreateGlyph(PlusGeometry);
        }

        /// <summary>
        /// Builds a font-independent vector magnifier as a stretched <see cref="Path"/>.
        /// </summary>
        public static Path CreateSearchGlyph()
        {
            return CreateGlyph(SearchGeometry);
        }

        private static Path CreateGlyph(Geometry geometry)
        {
            return new Path
            {
                Data = geometry,
                // Stretch=Uniform + explicit 16x16 basis: the shape scales like a FontIcon
                // would at the same FontSize, staying centered in whatever layout slot it gets.
                Stretch = Stretch.Uniform,
                Width = 16,
                Height = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                // Fill inherits the effective foreground (theme + parent's TextElement
                // Foreground) the same way a TextBlock's glyphs would.
                Fill = ResolveForegroundForNewPath()
            };
        }

        /// <summary>
        /// Resolves the theme's primary foreground brush WITHOUT relying on the control
        /// being in the visual tree yet (paths are often created before they are attached).
        /// Falls back to a system colour when the theme resource is unavailable.
        /// </summary>
        private static Brush ResolveForegroundForNewPath()
        {
            try
            {
                object brush = Application.Current.Resources["DefaultTextForegroundThemeBrush"];
                if (brush is Brush b)
                {
                    return b;
                }
            }
            catch { }
            try
            {
                object brush = Application.Current.Resources["TextFillColorPrimaryBrush"];
                if (brush is Brush b2)
                {
                    return b2;
                }
            }
            catch { }
            return null; // null Fill = inherits parent Foreground via TextElement.FillProperty
        }

        /// <summary>
        /// Parses an SVG-style path string into a Geometry. Uses XamlReader so the
        /// conversion matches exactly what the XAML compiler produces for inline
        /// &lt;Path Data="..."/&gt; elements (same abbreviated-geometry parser).
        /// </summary>
        private static object XamlReaderLoad(string pathData)
        {
            // There is no public "parse geometry from string" API in WinUI 3 outside XAML,
            // so route through the XAML parser. Local types are not referenced, so no
            // LocalAssembly is needed and this works fully offline.
            return Microsoft.UI.Xaml.Markup.XamlReader.Load(
                "<Geometry xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
                "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">" + pathData + "</Geometry>");
        }

        /// <summary>
        /// Public parse helper for runtime-generated path data (VectorPlusIcon builds
        /// pixel-snapped geometry strings at run time and needs the same parser).
        /// </summary>
        public static Geometry ParseGeometry(string pathData)
        {
            return (Geometry)XamlReaderLoad(pathData);
        }
    }
}
