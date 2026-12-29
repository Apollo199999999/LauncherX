using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace LauncherXWinUI.Classes
{
    /// <summary>
    /// PIXEL-SNAPPED VECTOR ICONS (font-independent) for inline icon slots — button
    /// content, tab headers, the search QueryIcon. Families:
    ///   "Plus"/"Add"    — the "+" (E710-like, full-length arms)
    ///   "Cross"/"Close" — the "✕" (E711-like, 45° diagonals)
    ///   "CrossRound"    — the "✕" with round pen caps (GetCrossRoundGeometry)
    ///   "Search"        — magnifier (E721-like: ring + 45° handle, diagonal-symmetric)
    ///
    /// WHY RUNTIME GEOMETRY (user feedback history): a fixed 16-unit grid scaled to a
    /// 14px box puts every edge on a half pixel — blurry; and Shape.Fill does NOT
    /// inherit Foreground (a null Fill renders NOTHING). This control therefore:
    ///   1. computes the box in DEVICE pixels (even count) from FontSize ×
    ///      XamlRoot.RasterizationScale,
    ///   2. builds the outline with INTEGER device-pixel coordinates (exact symmetry
    ///      on the physical pixel grid — every construction point mirrors across the
    ///      icon's symmetry axes),
    ///   3. lays the Path out with Stretch=None so coordinates land 1:1 on device
    ///      pixels (no second fit-scale),
    ///   4. resolves the paint brush explicitly (nearest ancestor Control/TextElement
    ///      Foreground → accent-aware, theme fallback otherwise).
    /// Geometry strings are cached per (family, device-box); each element parses its
    /// own Geometry instance (a Geometry must not be shared by two rendered parents).
    /// Rebuilds on Loaded, XamlRoot.Changed (DPI/monitor change) and theme change.
    /// Font metrics reference (segmdl2.ttf): E710 fills the full 16x16 em with 1-unit
    /// bars; E711 ink box 12.2/16 em centred with ~1-unit strokes; E721 ring Ø 10/16,
    /// stroke 1.16/16, handle reaching the corner (0.7071·0.353·em half-width).
    /// </summary>
    public class VectorSnappedIcon : Grid
    {
        /// <summary>Identifies the <see cref="FontSize"/> dependency property.</summary>
        public static readonly DependencyProperty FontSizeProperty =
            DependencyProperty.Register(
                nameof(FontSize), typeof(double), typeof(VectorSnappedIcon),
                new PropertyMetadata(16.0, OnFontSizeChanged));

        /// <summary>Identifies the <see cref="Family"/> dependency property.</summary>
        public static readonly DependencyProperty FamilyProperty =
            DependencyProperty.Register(
                nameof(Family), typeof(string), typeof(VectorSnappedIcon),
                new PropertyMetadata("Plus", OnFamilyChanged));

        private const double InvSqrt2 = 0.7071067811865476; // cos 45°

        private static readonly Dictionary<string, string> GeometryCache =
            new Dictionary<string, string>();

        private readonly object _sync = new object();
        private double _scale = 1.0;
        private Microsoft.UI.Xaml.XamlRoot _xamlRoot;
        private Path _path;

        /// <summary>Which shape to draw: "Plus" (alias "Add"), "Cross" (alias "Close"),
        /// or "Search". Default "Plus".</summary>
        public string Family
        {
            get => (string)GetValue(FamilyProperty);
            set => SetValue(FamilyProperty, value);
        }

        /// <summary>Rendered box size in view pixels — same semantics as
        /// FontIcon.FontSize (the glyph's em square). Default 16.</summary>
        public double FontSize
        {
            get => (double)GetValue(FontSizeProperty);
            set => SetValue(FontSizeProperty, value);
        }

        public VectorSnappedIcon()
        {
            this.Loaded += OnLoaded;
            this.Unloaded += OnUnloaded;
            this.ActualThemeChanged += OnActualThemeChanged;
            Rebuild();
        }

        private static void OnFontSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((VectorSnappedIcon)d).Rebuild();
        }

        private static void OnFamilyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((VectorSnappedIcon)d).Rebuild();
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
            // Light/dark switch: the resolved brush may need re-resolving.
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
            // Window moved to another monitor / DPI changed → re-snap the geometry.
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
                string family = NormalizeFamilyPublic(Family);

                double dpi = ScaleSafe();
                double raw = Math.Max(4, FontSize * dpi);
                int b = 2 * (int)Math.Round(raw / 2.0); // EVEN device box → integer margins

                string data;
                if (family == "Search")
                {
                    data = GetSearchData(b);
                }
                else
                {
                    data = GetStraightData(family, b);
                }

                // One Path per element, reused across rebuilds.
                if (_path == null)
                {
                    _path = new Path
                    {
                        // Stretch=None: the coordinates ARE the final layout — stretching
                        // would reintroduce the sub-pixel scaling this control avoids.
                        Stretch = Stretch.None,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    this.Children.Add(_path);
                }

                if (family == "Premium")
                {
                    // Round-pen "+" design (two round-cap bars united with Nonzero
                    // fill — see VectorSnappedIcon.GetPremiumPlusGeometry).
                    _path.Data = GetPremiumPlusGeometry(b);
                }
                else if (family == "CrossRound")
                {
                    // Round-pen "✕" design (two round-cap diagonal bars united with
                    // Nonzero fill — see VectorSnappedIcon.GetCrossRoundGeometry).
                    _path.Data = GetCrossRoundGeometry(b);
                }
                else
                {
                    _path.Data = VectorGlyphFactory.ParseGeometry(data);
                }

                // Shape.Fill does NOT inherit TextElement.Foreground (null Fill renders
                // as NOTHING), so the brush is resolved explicitly on every rebuild.
                _path.Fill = ResolveForegroundBrush();

                double boxView = b / dpi;
                this.Width = boxView;
                this.Height = boxView;
            }
            catch
            {
                // Never let a geometry hiccup crash layout; worst case the icon is blank.
            }
        }

        internal static string NormalizeFamilyPublic(string value)
        {
            string f = (value ?? "Plus").Trim();
            if (f.Length == 0)
            {
                f = "Plus";
            }
            if (f.Equals("Add", StringComparison.OrdinalIgnoreCase))
            {
                f = "Plus";
            }
            else if (f.Equals("Close", StringComparison.OrdinalIgnoreCase))
            {
                f = "Cross";
            }
            return f;
        }

        /// <summary>
        /// Straight-line families ("Plus", "Cross") in an even b×b device-pixel box with
        /// even bar thickness t: one 12-vertex outline, mirror-symmetric about both
        /// centre axes AND both diagonals.
        /// Plus:  "M0,m Hm V0 Hr Vm Hb Vr Hr Vb Hm Vr H0 Z"   (full-length arms)
        /// Cross: "M0,m Hm V0 Hr Vm Hb Vr Hr Vb Hm Vr H0 Z"   (same template, r = b−m)
        /// </summary>
        internal static string GetStraightData(string family, int b)
        {
            string key = family + "|" + b;
            lock (((ICollection<KeyValuePair<string, string>>)GeometryCache))
            {
                if (GeometryCache.TryGetValue(key, out string cached))
                {
                    return cached;
                }
            }

            // Bar thickness ≈ 2/16 of the box (E710 proportion), even, never a hairline.
            int t = Math.Max(2, 2 * (int)Math.Round(b / 16.0));
            if (t > b / 2)
            {
                t = Math.Max(2, (b / 4) & ~1); // tiny boxes: keep it sane
            }

            int m; // inner margin
            if (family == "Plus")
            {
                m = (b - t) / 2;                 // arms reach the box edges
            }
            else // Cross — E711 ink spans only 12.2/16 em, centred
            {
                int ink = Math.Max(2, (int)Math.Round(b * 12.2 / 16.0) & ~1);
                m = (b - ink) / 2 + t / 2;       // (b − t − 2·outer)/2 via ink centring
                if (m < 1)
                {
                    m = 1;
                }
            }
            int r = (family == "Plus") ? m + t : b - m;
            if (r <= m)
            {
                r = m + Math.Max(1, t);
            }

            string data = string.Format(
                CultureInfo.InvariantCulture,
                "M0,{0} H{0} V0 H{1} V{0} H{2} V{3} H{1} V{2} H{0} V{3} H0 Z",
                F(m), F(r), F(b), F(r));

            lock (((ICollection<KeyValuePair<string, string>>)GeometryCache))
            {
                GeometryCache[key] = data;
            }
            return data;
        }

        /// <summary>
        /// Magnifier ("Search") in an even b×b device-pixel box — E721 metrics: ring
        /// (outer radius ≈ 5/16·b, stroke ≈ 1.16/16·b) centred at (6.5, 6.5)/16, 45°
        /// handle reaching the corner. CONSTRUCTION (v2 — the first attempt drew the
        /// arcs with wrong sweep flags and cut lines through the ring, which the user
        /// saw as a broken/low-quality icon): the handle is a 45° band of width w whose
        /// two edges start at the tip corners and are clipped where they first hit the
        /// OUTER circle (computed numerically — no tangent approximation); figure 1 =
        /// tip edge + both handle edges + the OUTER arc the LONG way around (sweep=1,
        /// large-arc=1); figure 2 = the full inner circle which EvenOdd fill subtracts
        /// as the ring hole. The two attach points are exact mirrors across the main
        /// diagonal, so the icon is exactly diagonal-symmetric at every size.
        /// </summary>
        internal static string GetSearchData(int b)
        {
            string key = "Search|" + b;
            lock (((ICollection<KeyValuePair<string, string>>)GeometryCache))
            {
                if (GeometryCache.TryGetValue(key, out string cached))
                {
                    return cached;
                }
            }

            double c = Math.Floor(b * 6.5 / 16.0 + 0.5);                 // ring centre
            double R = Math.Floor(b * 5.0 / 16.0 + 0.5);                 // outer radius
            double w = Math.Max(2, Math.Floor(b * 1.16 / 16.0 + 0.5));   // stroke (device px)
            double ri = R - w;                                           // inner radius
            if (ri < 1)
            {
                ri = 1; // degenerate tiny sizes: near-solid dot, still valid geometry
            }
            double h = w / 2.0;                                          // half stroke
            double t = b - 1 - Math.Floor(InvSqrt2 * h + 0.5);           // tip centre coord

            double tx1 = t + InvSqrt2 * h, ty1 = t - InvSqrt2 * h;       // right tip corner
            double tx2 = t - InvSqrt2 * h, ty2 = t + InvSqrt2 * h;       // bottom tip corner

            // Upper handle edge: from T1 toward the centre along (-k,-k); find the FIRST
            // hit on the outer circle by solving |T1 + s·dir − C| = R for s.
            double fx = tx1 - c, fy = ty1 - c;
            double m = (fx + fy) * InvSqrt2;                             // = −(f·dir) > 0
            double q = fx * fx + fy * fy - R * R;                        // |f|² − R²
            double disc = m * m - q;
            double ux1, uy1;
            if (disc >= 0 && m > 0)
            {
                double s = m - Math.Sqrt(disc);                          // nearest intersection
                if (s < 0)
                {
                    s = 0;
                }
                ux1 = tx1 - InvSqrt2 * s;
                uy1 = ty1 - InvSqrt2 * s;
            }
            else
            {
                // Degenerate box: attach at the 45° point of the outer circle.
                ux1 = c + R * InvSqrt2;
                uy1 = c + R * InvSqrt2;
            }

            // Exact diagonal mirror for the lower attach point (guarantees symmetry).
            double ux2 = uy1, uy2 = ux1;

            // Fig 1: tip corner → upper edge → outer arc (LONG way, sweep=0: the arc must
            // sweep COUNTER-clockwise so it solves to a circle centred ON the ring centre
            // (c,c); sweep=1 flips the centre to the far bottom-right corner and slings
            // the ink out to (t+√2·R, t+√2·R) — outside the box, which the user saw as an
            // unrecognisable blob in the search box) → lower edge → bottom tip corner →
            // tip edge (Z).  Fig 2: the full inner circle which EvenOdd fill subtracts
            // as the ring hole. The two attach points are exact mirrors across the main
            // diagonal, so the icon is exactly diagonal-symmetric at every size.
            string data = string.Format(
                CultureInfo.InvariantCulture,
                "M{0},{1} L{2},{3} A{4},{4} 0 1 0 {5},{6} L{7},{8} Z " +
                "M{9},{10} A{11},{11} 0 1 1 {12},{10} A{11},{11} 0 1 1 {9},{10} Z",
                F(tx1), F(ty1), F(ux1), F(uy1), F(R), F(ux2), F(uy2), F(tx2), F(ty2),
                F(c + ri), F(c), F(ri), F(c - ri));

            lock (((ICollection<KeyValuePair<string, string>>)GeometryCache))
            {
                GeometryCache[key] = data;
            }
            return data;
        }

        private static string F(double value)
        {
            // Round-trip invariant formatting: XamlReader must parse the exact same
            // numbers regardless of the OS regional settings.
            return value.ToString("R", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// PREMIUM "+" (user-supplied SVG design) in an even b×b device-pixel box,
        /// proportions scaled from the 24-grid SVG: arms 16/24 of the box, bar
        /// thickness 3/24 (forced even ≥ 2), fully-rounded (capsule) bar ends
        /// (r = thickness/2), centred cross. The two capsule subpaths are combined in a
        /// GeometryGroup with FillRule=Nonzero so the overlap area stays solid
        /// (EvenOdd would punch a hole where the bars cross) — a GeometryGroup is used
        /// because XamlReader parses abbreviated data into an immutable StreamGeometry
        /// whose FillRule cannot be changed afterwards. Child geometries are parsed
        /// FRESH per call (a Geometry must not be shared between rendered parents);
        /// only the path STRING is cached. Sizing note: the SVG ink (16/24 ≈ 0.667 of
        /// the box) is intentionally smaller than E710's full-em coverage — the mark
        /// reads slightly lighter, matching the reference SVG.
        /// </summary>
        internal static Geometry GetPremiumPlusGeometry(int b)
        {
            // Key namespace MUST differ from GetStraightData's "family|b" scheme:
            // Rebuild() calls GetStraightData(family, b) for every non-Search family,
            // which would otherwise poison "Premium|b" with the straight-line template
            // and make this method return garbage (→ IndexOf('M',1) == -1 → Substring
            // throws → the icon silently renders blank).
            string key = "PremiumGeo|" + b;
            string data;
            lock (((ICollection<KeyValuePair<string, string>>)GeometryCache))
            {
                if (!GeometryCache.TryGetValue(key, out string cached))
                {
                    // Clean "round pen" plus: two bars with true round caps, as if the
                    // sign was stroked with a round-tipped pen. b, arm and th are even,
                    // so every silhouette extreme (bar ends and cap tips: start-r,
                    // end+r, start-r on the cross axis, ...) lands on an integer
                    // device pixel and stays crisp at any DPI.
                    double arm = Math.Max(2, 2 * Math.Round(b * 16.0 / 48.0));   // 16/24 of the box, even
                    double th = Math.Max(2, 2 * Math.Round(b * 3.0 / 48.0));     // 3/24 stroke, even
                    double r = th / 2.0;

                    // H+V bars centred: e.g. b=24 → bars span [4,20].
                    double start = (b - arm) / 2.0;               // centre of the left/top cap
                    double end = start + arm;                     // centre of the right/bottom cap
                    double ct = (b - th) / 2.0;                   // top/left edge of the bar
                    double cb = ct + th;                          // bottom/right edge of the bar

                    // Horizontal bar: top edge → right cap (sweep=1 bulges right) →
                    // bottom edge → left cap. Vertical bar: same winding ON PURPOSE —
                    // under FillRule=Nonzero two same-wound subpaths unite at the
                    // centre overlap (opposite windings would punch a hole there).
                    data = string.Format(
                        CultureInfo.InvariantCulture,
                        "M{0},{3} H{1} A{2},{2} 0 0 1 {1},{4} H{0} A{2},{2} 0 0 1 {0},{3} Z " +
                        "M{3},{1} V{0} A{2},{2} 0 0 1 {4},{0} V{1} A{2},{2} 0 0 1 {3},{1} Z",
                        F(start), F(end), F(r), F(ct), F(cb));

                    GeometryCache[key] = data;
                }
                else
                {
                    data = cached;
                }
            }

            GeometryGroup group = new GeometryGroup { FillRule = FillRule.Nonzero };
            // Split the two capsules so each child is a single simple subpath.
            int split = data.IndexOf('M', 1);
            group.Children.Add(VectorGlyphFactory.ParseGeometry(data.Substring(0, split)));
            group.Children.Add(VectorGlyphFactory.ParseGeometry(data.Substring(split)));
            return group;
        }

        /// <summary>
        /// Rounded "✕" ("CrossRound") in an even b×b device-pixel box: the same round-pen
        /// language as the Premium plus — two 45° bars with true round caps, drawn as two
        /// SAME-WOUND subpaths united by FillRule=Nonzero (opposite windings would punch
        /// a hole in the centre overlap, where the two bands cross). Stroke width follows
        /// the E711 proportion of GetStraightData (2/16 em); the ink bounding square keeps
        /// the E711 12.2/16 span so the rounded ✕ occupies the same footprint as the sharp
        /// one. Cap centres sit at integer coordinates and r = t/2 is an integer, so every
        /// silhouette extreme (the cap tips) lands on an integer device pixel; the 45°
        /// edges sit at ±r√2 vertically (irrational, like any rounded diagonal) and
        /// anti-alias uniformly. Tangency is exact: each straight edge meets each cap
        /// arc at the foot of the perpendicular, so the outline is smooth (no kinks).
        /// CENTERING (user report: the tab-close ✕ sat off-centre inside its square
        /// hover halo): the returned group is TRANSLATED so the ink's top-left lands on
        /// (0,0). VectorSnappedIcon lays its Path out with Stretch=None, which measures
        /// only the ink bbox SIZE but renders the authored coordinates 1:1 — ink that
        /// starts inset by (b − ink)/2 therefore painted shifted down-right of the slot
        /// centre. SnappedIconElement (Stretch=Uniform fit) is unaffected either way.
        /// </summary>
        internal static Geometry GetCrossRoundGeometry(int b)
        {
            // Key namespace MUST differ from GetStraightData's "family|b" scheme (see
            // GetPremiumPlusGeometry comment): "CrossRound|b" gets poisoned by Rebuild's
            // GetStraightData pre-cache, which made the tab-close icons render BLANK.
            string key = "CrossRoundGeo|" + b;
            string data;
            lock (((ICollection<KeyValuePair<string, string>>)GeometryCache))
            {
                if (!GeometryCache.TryGetValue(key, out string cached))
                {
                    // Stroke: E711-derived thickness (2/16 em), except whenever the cap
                    // radius would drop below 2px (small boxes and/or low DPI — e.g. the
                    // tab-close glyph): a 1px cap reads as a sharp corner and the rounding
                    // is invisible. Boosting the stroke to 4px keeps r=2 so the round
                    // caps actually show at tab-header size on any DPI scale.
                    int t = Math.Max(2, 2 * (int)Math.Round(b / 16.0));
                    if (t / 2 < 2)
                    {
                        t = Math.Max(t, 4);
                    }
                    if (t > b / 2)
                    {
                        t = Math.Max(2, (b / 4) & ~1); // tiny boxes: keep it sane
                    }
                    double r = t / 2.0;                // cap radius (integer: t is even)
                    double k = r / Math.Sqrt(2.0);     // axis offset of each tangent point
                    double g = r * Math.Sqrt(2.0);     // vertical offset of the 45° edges

                    // Ink span: E711 bounding square, even, centred → integer cap centres.
                    int ink = Math.Max(2, (int)Math.Round(b * 12.2 / 16.0) & ~1);
                    double c = (b - ink) / 2.0 + r;    // cap-centre coordinate

                    // Band A (top-left → bottom-right), clockwise on screen. T1/T2 lie on
                    // the upper-right edge (y = x − g), T3/T4 on the lower-left (y = x + g);
                    // each arc sweeps 180° through the free-end side of its cap.
                    string bandA = string.Format(
                        CultureInfo.InvariantCulture,
                        "M{0},{1} L{2},{3} A{4},{4} 0 0 1 {5},{6} L{7},{8} A{4},{4} 0 0 1 {0},{1} Z",
                        F(c + k), F(c - k),                        // T1
                        F(b - c + k), F(b - c - k),                // T2
                        F(r),
                        F(b - c - k), F(b - c + k),                // T3
                        F(c - k), F(c + k));                       // T4

                    // Band B (top-right → bottom-left): band A mirrored across the vertical
                    // centre axis with the point order REVERSED, which keeps the winding
                    // clockwise (mirror alone would flip it → Nonzero hole at the centre).
                    string bandB = string.Format(
                        CultureInfo.InvariantCulture,
                        "M{0},{1} A{4},{4} 0 0 1 {2},{3} L{5},{6} A{4},{4} 0 0 1 {7},{8} L{0},{1} Z",
                        F(b - c - k), F(c - k),                    // Q1
                        F(b - c + k), F(c + k),                    // Q4
                        F(r),
                        F(c + k), F(b - c + k),                    // Q3
                        F(c - k), F(b - c - k));                   // Q2

                    data = bandA + " " + bandB;
                    GeometryCache[key] = data;
                }
                else
                {
                    data = cached;
                }
            }

            GeometryGroup group = new GeometryGroup { FillRule = FillRule.Nonzero };
            // Split the two bands so each child is a single simple subpath.
            int split = data.IndexOf('M', 1);
            group.Children.Add(VectorGlyphFactory.ParseGeometry(data.Substring(0, split)));
            group.Children.Add(VectorGlyphFactory.ParseGeometry(data.Substring(split)));

            // CENTERING FIX: the bands are authored in the full b×b box (cap centres at
            // (b − ink)/2 + r), so the ink's top-left starts inset from (0,0). With
            // Stretch=None layout that inset paints the glyph down-right of the hover
            // halo's centre. Translate the group so the ink's top-left corner sits on
            // (0,0): the GeometryGroup's bounds then equal the ink size, and the
            // centering alignment of the Path puts the ✕ exactly in the middle of its
            // square hover highlight. SnappedIconElement (Stretch=Uniform) is unaffected:
            // its fit is bounds-based, so it drew this glyph centred all along.
            // ink span recomputed with the same formula as inside the cache-miss branch
            // (deterministic from b, so cached and fresh paths get the same inset).
            int inkSpan = Math.Max(2, (int)Math.Round(b * 12.2 / 16.0) & ~1);
            double inset = (b - inkSpan) / 2.0;
            group.Transform = new TranslateTransform { X = -inset, Y = -inset };
            return group;
        }

        /// <summary>
        /// Resolves the colour to paint with: the nearest ancestor's Foreground (Control
        /// or TextElement). Inside an AccentButton this picks up its on-accent (white)
        /// text brush; inside a plain button the normal foreground; with no ancestor
        /// brush it falls back to the theme's primary text brush (light AND dark aware).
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
    }
}
