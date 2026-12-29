using LauncherXWinUI.Classes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using System;
using System.Windows.Forms;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace LauncherXWinUI.Controls
{
    public sealed partial class KeyPreview : Microsoft.UI.Xaml.Controls.UserControl
    {
        public KeyPreview()
        {
            InitializeComponent();
        }

        // Declare properties that this control will have

        /// <summary>
        /// Key that is assigned to this control
        /// </summary>
        public Keys Key
        {
            get => (Keys)GetValue(KeyProperty);
            set => SetValue(KeyProperty, value);
        }

        public static readonly DependencyProperty KeyProperty = DependencyProperty.Register(
            nameof(Key),
            typeof(Keys),
            typeof(KeyPreview),
            new PropertyMetadata(default(Keys), new PropertyChangedCallback(OnKeyChanged)));

        private static void OnKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            KeyPreview keyPreview = d as KeyPreview;
            Keys? newKey = e.NewValue as Keys?;
            if (newKey != null)
            {
                keyPreview.UpdateKeyVisual(KeyClass.KeycodeToChar(newKey.Value));
            }
        }

        /// <summary>
        /// Size of the control
        /// </summary>
        public double Size
        {
            get => (double)GetValue(SizeProperty);
            set => SetValue(SizeProperty, value);
        }

        public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
            nameof(Size),
            typeof(double),
            typeof(KeyPreview),
            new PropertyMetadata(1.0, new PropertyChangedCallback(OnSizeChanged)));

        private static void OnSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            KeyPreview keyPreview = d as KeyPreview;
            double? newScale = e.NewValue as double?;
            if (newScale != null)
            {
                double newSize = Math.Sqrt(newScale.Value);
                keyPreview.KeyContainer.MinWidth = newSize * 40;
                keyPreview.KeyContainer.Margin = new Thickness(newSize * 5);
                keyPreview.KeyContainer.Padding = new Thickness(newSize * 10);
                keyPreview.KeyTextFontSize = newSize * 14;
            }
        }

        /// <summary>
        /// Font size used for the text parts of the key label (the vector "+" glyph
        /// derives its own size from the available height, so it tracks the same scale).
        /// </summary>
        private double KeyTextFontSize
        {
            get => _keyTextFontSize;
            set
            {
                _keyTextFontSize = value;
                foreach (var child in KeyContentPanel.Children)
                {
                    if (child is TextBlock textPart)
                    {
                        textPart.FontSize = value;
                    }
                    else if (child is FrameworkElement plusGlyph)
                    {
                        // Keep the vector plus slightly smaller than the cap height of the
                        // neighbouring text so it optically matches (a full-height plus
                        // reads too large next to digits/letters).
                        plusGlyph.Height = value * 0.7;
                        plusGlyph.Width = value * 0.7;
                    }
                }
            }
        }
        private double _keyTextFontSize = 14;

        /// <summary>
        /// Builds the key label. FONT-INDEPENDENT PLUS (user request): the "+" character
        /// used to be rendered as text through the active app font; fonts that lack that
        /// character (user reported tofu) displayed an unknown-character box instead.
        /// Every "+" in the label is now drawn as a pure vector path (SVG-equivalent
        /// geometry, no font involved) and the remaining characters stay as text.
        /// Applies to both the Oemplus key ("+") and the numpad variants ("(Numpad) +").
        /// </summary>
        private void UpdateKeyVisual(string labelText)
        {
            KeyContentPanel.Children.Clear();

            // Foreground for the text runs is inherited from the UserControl (set in XAML)
            // so theme changes keep working exactly as before.
            string[] plusSeparatedParts = (labelText ?? "").Split('+');

            for (int i = 0; i < plusSeparatedParts.Length; i++)
            {
                if (i > 0)
                {
                    KeyContentPanel.Children.Add(CreateVectorPlusGlyph());
                }

                string part = plusSeparatedParts[i];
                if (part.Length > 0)
                {
                    KeyContentPanel.Children.Add(new TextBlock
                    {
                        Text = part,
                        FontSize = _keyTextFontSize,
                        FontWeight = Microsoft.UI.Text.FontWeights.Bold
                    });
                }
            }
        }

        /// <summary>
        /// Vector "+" glyph: pure geometry (never rendered through any font), filled with
        /// the on-accent foreground so it looks exactly like the old text did. Shape.Fill
        /// has no foreground inheritance (null renders as transparent per WinUI docs), so
        /// the brush is resolved explicitly.
        /// </summary>
        private Path CreateVectorPlusGlyph()
        {
            Path plusGlyph = VectorGlyphFactory.CreatePlusGlyph();
            plusGlyph.Fill = TryFindOnAccentBrush();
            plusGlyph.Height = _keyTextFontSize * 0.7;
            plusGlyph.Width = _keyTextFontSize * 0.7;
            plusGlyph.Margin = new Thickness(0);
            plusGlyph.VerticalAlignment = VerticalAlignment.Center;
            return plusGlyph;
        }

        /// <summary>
        /// Resolves the brush used for text on accent-coloured surfaces (the key capsule
        /// background) — the same brush the old TextBlock used via its XAML Foreground.
        /// </summary>
        private Brush TryFindOnAccentBrush()
        {
            try
            {
                if (Microsoft.UI.Xaml.Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"] is Brush brush)
                {
                    return brush;
                }
            }
            catch { }
            return new SolidColorBrush(Microsoft.UI.Colors.White);
        }
    }
}
