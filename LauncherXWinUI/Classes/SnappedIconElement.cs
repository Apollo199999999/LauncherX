using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LauncherXWinUI.Classes
{
    /// <summary>
    /// PIXEL-SNAPPED IconElement (PathIcon subclass) for ICON SLOTS that demand an
    /// IconElement — e.g. AutoSuggestBox.QueryIcon — where a plain FrameworkElement
    /// cannot be used. Draws the same runtime-generated device-pixel geometry as
    /// <see cref="VectorSnappedIcon"/> (shared builders), so the magnifier is crisp and
    /// diagonal-symmetric at any size/DPI, and it never touches a font.
    ///
    /// Colour: PathIcon paints with the IconElement foreground machinery (ambient,
    /// theme-aware) exactly like FontIcon — no local Fill is set here.
    ///
    /// Sizing: Data is authored in DEVICE pixels (even count from
    /// FontSize × RasterizationScale); Width/Height are set to that device box in VIEW
    /// units, so PathIcon's internal uniform fit multiplies by exactly the DPI and every
    /// edge lands back on a whole device pixel.
    /// </summary>
    public class SnappedIconElement : PathIcon
    {
        /// <summary>Identifies the <see cref="Family"/> dependency property.</summary>
        public static readonly DependencyProperty FamilyProperty =
            DependencyProperty.Register(
                nameof(Family), typeof(string), typeof(SnappedIconElement),
                new PropertyMetadata("Search", OnChanged));

        /// <summary>Identifies the <see cref="FontSize"/> dependency property (PathIcon
        /// has no FontSize of its own). Same semantics as FontIcon.FontSize.</summary>
        public static readonly DependencyProperty FontSizeProperty =
            DependencyProperty.Register(
                nameof(FontSize), typeof(double), typeof(SnappedIconElement),
                new PropertyMetadata(16.0, OnChanged));

        private readonly object _sync = new object();
        private double _scale = 1.0;
        private Microsoft.UI.Xaml.XamlRoot _xamlRoot;

        /// <summary>Which shape to draw: "Search", "Plus" (alias "Add") or "Cross"
        /// (alias "Close"). Default "Search" (this class exists mainly for the search
        /// box icon).</summary>
        public string Family
        {
            get => (string)GetValue(FamilyProperty);
            set => SetValue(FamilyProperty, value);
        }

        /// <summary>Rendered box size in view pixels — the glyph's em square.</summary>
        public double FontSize
        {
            get => (double)GetValue(FontSizeProperty);
            set => SetValue(FontSizeProperty, value);
        }

        public SnappedIconElement()
        {
            this.Loaded += OnLoaded;
            this.Unloaded += OnUnloaded;
            Refresh();
        }

        private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((SnappedIconElement)d).Refresh();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            AttachXamlRoot();
            Refresh();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            DetachXamlRoot();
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
            Refresh();
        }

        /// <summary>Rebuilds the snapped geometry + box for the current size/DPI.</summary>
        private void Refresh()
        {
            try
            {
                string family = VectorSnappedIcon.NormalizeFamilyPublic(Family);

                double dpi;
                lock (_sync)
                {
                    dpi = _scale > 0 ? _scale : 1.0;
                }

                double raw = FontSize * dpi;
                if (raw < 4)
                {
                    raw = 4;
                }
                int b = 2 * (int)Math.Round(raw / 2.0); // EVEN device box

                if (family == "Search")
                {
                    Data = VectorGlyphFactory.ParseGeometry(VectorSnappedIcon.GetSearchData(b));
                }
                else if (family == "Premium")
                {
                    // Round-pen "+" design (two round-cap bars united with Nonzero
                    // fill — see VectorSnappedIcon.GetPremiumPlusGeometry).
                    Data = VectorSnappedIcon.GetPremiumPlusGeometry(b);
                }
                else if (family == "CrossRound")
                {
                    // Round-pen "✕" design (two round-cap diagonal bars united with
                    // Nonzero fill — see VectorSnappedIcon.GetCrossRoundGeometry).
                    Data = VectorSnappedIcon.GetCrossRoundGeometry(b);
                }
                else
                {
                    Data = VectorGlyphFactory.ParseGeometry(VectorSnappedIcon.GetStraightData(family, b));
                }

                // Device box expressed in view units: PathIcon's internal uniform fit
                // then scales the device-pixel data by exactly the DPI → integer edges.
                double boxView = b / dpi;
                Width = boxView;
                Height = boxView;
            }
            catch
            {
                // Never let a geometry hiccup crash layout; worst case the icon is blank.
            }
        }
    }
}
