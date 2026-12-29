using System;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace LauncherXWinUI.Classes
{
    /// <summary>
    /// PIXEL-SNAPPED VECTOR "+" for INLINE icon slots (button content, StackPanels —
    /// anywhere a FrameworkElement is legal). The user reported the first vector attempt
    /// as blurry and asymmetric at FontSize=14: a fixed 16-unit grid scaled by 14/16 puts
    /// every edge on a half pixel, which anti-aliases into a fuzzy, lopsided mark.
    ///
    /// This control generates the geometry AT RUNTIME in DEVICE pixels:
    ///   box      = FontSize × RasterizationScale, rounded to an EVEN device count
    ///   bars     = max(2, round(box/8)) device px, forced even (~the E710 2/16 ratio)
    ///   margins  = (box − bars) / 2 device px — integer by construction, so the mark is
    ///              EXACTLY symmetric on the physical pixel grid at any size and DPI.
    /// The Path is laid out with Stretch=None in view units (device ÷ scale), i.e. the
    /// coordinates land 1:1 on device pixels — no second fit-scale, no design surface,
    /// nothing left to chance. Regenerated on Loaded and on monitor/DPI changes
    /// (XamlRoot.Changed), so dragging the window across monitors keeps it crisp.
    /// NOTE: user reviewed and APPROVED this look for "+" — do not swap it for
    /// VectorSnappedIcon; that engine is only for Cross/Search per user request.
    /// </summary>
    public class VectorPlusIcon : Grid
    {
        /// <summary>Identifies the <see cref="FontSize"/> dependency property.</summary>
        public static readonly DependencyProperty FontSizeProperty =
            DependencyProperty.Register(
                nameof(FontSize), typeof(double), typeof(VectorPlusIcon),
                new PropertyMetadata(16.0, OnFontSizeChanged));

        private readonly object _sync = new object();
        private double _scale = 1.0;
        private Microsoft.UI.Xaml.XamlRoot _xamlRoot;
        private Path _path;

        /// <summary>Rendered box size in view pixels — same semantics as
        /// FontIcon.FontSize (the glyph's em square). Default 16.</summary>
        public double FontSize
        {
            get => (double)GetValue(FontSizeProperty);
            set => SetValue(FontSizeProperty, value);
        }

        public VectorPlusIcon()
        {
            this.Loaded += OnLoaded;
            this.Unloaded += OnUnloaded;
            this.ActualThemeChanged += OnActualThemeChanged;
            Rebuild();
        }

        private static void OnFontSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((VectorPlusIcon)d).Rebuild();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            AttachXamlRoot();
            Rebuild();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            DetachXamlRoot();
        }

        private void OnActualThemeChanged(FrameworkElement sender, object args)
        {
            // Light/dark switch: the resolved foreground/fallback brush must be
            // re-resolved for the new theme.
            Rebuild();
        }

        private void AttachXamlRoot()
        {
            try
            {
                Microsoft.UI.Xaml.XamlRoot root = this.XamlRoot;
                if (!ReferenceEquals(root, _xamlRoot))
                {
                    DetachXamlRoot();
                    _xamlRoot = root;
                    if (_xamlRoot != null)
                    {
                        _xamlRoot.Changed += OnXamlRootChanged;
                    }
                }
                UpdateScaleFromRoot();
            }
            catch { }
        }

        private void DetachXamlRoot()
        {
            lock (_sync)
            {
                if (_xamlRoot != null)
                {
                    try { _xamlRoot.Changed -= OnXamlRootChanged; } catch { }
                    _xamlRoot = null;
                }
            }
        }

        private void UpdateScaleFromRoot()
        {
            lock (_sync)
            {
                try
                {
                    if (_xamlRoot != null && _xamlRoot.RasterizationScale > 0)
                    {
                        _scale = _xamlRoot.RasterizationScale;
                    }
                }
                catch { }
            }
        }

        private void OnXamlRootChanged(Microsoft.UI.Xaml.XamlRoot sender, Microsoft.UI.Xaml.XamlRootChangedEventArgs args)
        {
            UpdateScaleFromRoot();
            Rebuild();
        }

        private double ScaleSafe()
        {
            lock (_sync)
            {
                return _scale > 0 ? _scale : 1.0;
            }
        }

        /// <summary>Rebuilds the pixel-snapped geometry + box for the current size/DPI.</summary>
        private void Rebuild()
        {
            try
            {
                double dpi = ScaleSafe();
                double raw = FontSize * dpi;
                if (raw < 4)
                {
                    raw = 4;
                }

                // EVEN device box → integer margins → exact symmetry.
                int b = 2 * (int)Math.Round(raw / 2.0);
                // Even bar thickness, ≈ 2/16 of the box (the E710 proportion), never a hairline.
                int t = Math.Max(2, 2 * (int)Math.Round(b / 16.0));
                int m = (b - t) / 2;

                // View-unit coordinates (device / scale) — they land exactly on device pixels.
                double bv = b / dpi;
                double mv = m / dpi;
                double rv = (m + t) / dpi;

                // Single-outline plus, full-length arms (like E710): the four vertices
                // follow the same pattern M0,m Hm V0 Hr Vm HB Vr Hr VB Hm Vr H0 Z.
                string data = string.Format(
                    CultureInfo.InvariantCulture,
                    "M0,{0} H{0} V0 H{1} V{0} H{2} V{3} H{1} V{2} H{0} V{3} H0 Z",
                    Format(mv), Format(rv), Format(bv), Format(rv));

                // WinUI 3 note: the shape class lives in Microsoft.UI.Xaml.Shapes
                // (unlike WPF where it is in .Media).
                if (_path == null)
                {
                    _path = new Path
                    {
                        // Stretch=None: the coordinates ARE the final layout — stretching
                        // here would reintroduce the very sub-pixel scaling this control
                        // exists to avoid.
                        Stretch = Stretch.None,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    this.Children.Add(_path);
                }
                _path.Data = VectorGlyphFactory.ParseGeometry(data);

                // Shape.Fill does NOT inherit TextElement.Foreground (a null Fill renders
                // as NOTHING — the exact lesson KeyPreview's TryFindOnAccentBrush already
                // documented), so the brush is resolved explicitly on every rebuild.
                _path.Fill = ResolveForegroundBrush();

                this.Width = bv;
                this.Height = bv;
            }
            catch
            {
                // Never let a geometry hiccup crash layout; worst case the icon is blank.
            }
        }

        /// <summary>
        /// Resolves the colour the "+" should paint with: the nearest ancestor's
        /// Foreground (a Control or TextElement). Inside an AccentButton this picks up
        /// its on-accent (white) text brush automatically; inside a plain button the
        /// normal foreground; with no ancestor brush it falls back to the theme's
        /// primary text brush so the icon is always visible in light and dark.
        /// </summary>
        private Brush ResolveForegroundBrush()
        {
            DependencyObject walker = this;
            try
            {
                while ((walker = VisualTreeHelper.GetParent(walker)) != null)
                {
                    if (walker is Microsoft.UI.Xaml.Documents.TextElement textElement && textElement.Foreground != null)
                    {
                        return textElement.Foreground;
                    }
                    if (walker is Control control && control.Foreground != null)
                    {
                        return control.Foreground;
                    }
                }
            }
            catch { }

            try
            {
                if (Application.Current.Resources["TextFillColorPrimaryBrush"] is Brush themed)
                {
                    return themed;
                }
            }
            catch { }
            return new SolidColorBrush(Microsoft.UI.Colors.Gray);
        }

        private static string Format(double value)
        {
            // Round-trip invariant formatting: XamlReader must parse the exact same
            // numbers regardless of the OS regional settings.
            return value.ToString("R", CultureInfo.InvariantCulture);
        }
    }
}
