using System.Windows;
using System.Windows.Media;

namespace BanaNotes;

/// <summary>How pens and highlighters look in the toolbar.</summary>
public enum PenStyle { Full, Outline, Dot, Classic }

/// <summary>The edge around pens and pointers.</summary>
public enum Rim { None, Thin, Bold, Shade, Double }

public static class Rims
{
    public static readonly (string name, Rim rim, string tip)[] All =
    [
        ("None", Rim.None, "No rim, unless it could not be seen without one"), ("Thin", Rim.Thin, "A fine line"), ("Bold", Rim.Bold, "A thick line"),
        ("Shade", Rim.Shade, "A darker shade of its own colour"), ("Double", Rim.Double, "White inside, dark outside. Easy to see on everything")
    ];

    /// <summary>True when a shape in one colour would be hard to see on the other.</summary>
    public static bool Blend(Color a, Color b)
    {
        var (x, y) = (Lab(a), Lab(b));
        return Math.Sqrt(Math.Pow(x.l - y.l, 2) + Math.Pow(x.a - y.a, 2) + Math.Pow(x.b - y.b, 2)) < 25;
    }

    // CIE Lab: distances in it are close to how different colours look.
    private static (double l, double a, double b) Lab(Color c)
    {
        static double Linear(byte v) { double s = v / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        static double F(double t) => t > 0.008856 ? Math.Cbrt(t) : 7.787 * t + 16 / 116.0;
        double r = Linear(c.R), g = Linear(c.G), b = Linear(c.B);
        double x = F((0.4124 * r + 0.3576 * g + 0.1805 * b) / 0.9505), y = F(0.2126 * r + 0.7152 * g + 0.0722 * b), z = F((0.0193 * r + 0.1192 * g + 0.9505 * b) / 1.089);
        return (116 * y - 16, 500 * (x - y), 200 * (y - z));
    }

    /// <summary>
    /// Fills a shape and draws the rim outside it. <paramref name="back"/> is what is behind it. A pointer also passes over
    /// PDFs and pictures of any colour, so without a rim it keeps a hair of the opposite brightness, which plain paper hides.
    /// </summary>
    public static void Paint(DrawingContext dc, Geometry shape, Color fill, Rim rim, Color back, bool pointer = false, Brush? texture = null)
    {
        bool light = Paper.Brightness(back) > 0.5;
        Color dark = Item.ParseColor("#1B1D18"), line = Item.ParseColor(light ? "#5B6054" : "#C4C8C2"), strong = light ? dark : Colors.White;
        void Edge(Color c, double width) => dc.DrawGeometry(null, new Pen(new SolidColorBrush(c), width * 2) { LineJoin = PenLineJoin.Round }, shape);
        switch (rim)
        {
            case Rim.None when pointer: Edge(Paper.Brightness(fill) > 0.65 ? Color.FromArgb(150, 27, 29, 24) : Color.FromArgb(230, 255, 255, 255), 0.9); break;
            case Rim.None: if (Blend(fill, back)) Edge(line, 0.9); break;
            case Rim.Thin: Edge(line, 1.1); break;
            case Rim.Bold: Edge(strong, 2.4); break;
            case Rim.Shade: Edge(Paper.Brightness(fill) < 0.22 ? Paper.Mix(fill, Colors.White, 0.5) : Paper.Mix(fill, Colors.Black, 0.42), 1.8); break;
            case Rim.Double: Edge(dark, 2.7); Edge(Colors.White, 1.5); break;
        }
        dc.DrawGeometry(texture ?? new SolidColorBrush(fill), null, shape);
    }
}

/// <summary>A pen or highlighter as it stands in the toolbar.</summary>
public sealed class PenPicture : FrameworkElement
{
    private static DependencyProperty Dp<T>(string name, T first) => DependencyProperty.Register(name, typeof(T), typeof(PenPicture), new FrameworkPropertyMetadata(first, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty InkProperty = Dp<Brush?>(nameof(Ink), Brushes.Black), BackProperty = Dp<Brush?>(nameof(Back), Brushes.White), HighlighterProperty = Dp(nameof(Highlighter), false),
        KindProperty = Dp(nameof(Kind), PenStyle.Full), RimProperty = Dp(nameof(Rim), Rim.None), TopProperty = Dp(nameof(Top), 14.0), ScaleProperty = Dp(nameof(Scale), 1.0);
    public Brush? Ink { get => (Brush?)GetValue(InkProperty); set => SetValue(InkProperty, value); }
    /// <summary>What is behind it, so it never disappears into it.</summary>
    public Brush? Back { get => (Brush?)GetValue(BackProperty); set => SetValue(BackProperty, value); }
    public bool Highlighter { get => (bool)GetValue(HighlighterProperty); set => SetValue(HighlighterProperty, value); }
    public PenStyle Kind { get => (PenStyle)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public Rim Rim { get => (Rim)GetValue(RimProperty); set => SetValue(RimProperty, value); }
    /// <summary>Distance of the tip from the top. The pen in use stands higher.</summary>
    public double Top { get => (double)GetValue(TopProperty); set => SetValue(TopProperty, value); }
    public double Scale { get => (double)GetValue(ScaleProperty); set => SetValue(ScaleProperty, value); }

    public PenPicture() { ClipToBounds = true; IsHitTestVisible = false; }

    /// <summary>The rim a style has until one is chosen.</summary>
    public static Rim Usual(PenStyle s) => s is PenStyle.Outline or PenStyle.Classic ? Rim.Thin : Rim.None;

    private static Geometry G(string s) { var g = Geometry.Parse(s); g.Freeze(); return g; }
    private const string PenTop = "M2,18.5 Q2,17 2.6,15.8 L7.6,3 Q9,0 10.4,3 L15.4,15.8 Q16,17 16,18.5 ", MarkerTop = "M1,20 Q1,18 2,16.6 L4.4,13 Q5,12 5,11 V6 Q5,4.8 6,4.3 L11.5,1.6 Q13,1 13,2.6 V11 Q13,12 13.6,13 L16,16.6 Q17,18 17,20 ";
    private static readonly Geometry PenBody = G(PenTop + "V90 H2 Z"), MarkerBody = G(MarkerTop + "V90 H1 Z"),
        PenNib = G("M5.15,9.3 L7.6,3 Q9,0 10.4,3 L12.85,9.3 Z"), MarkerNib = G("M5,11.4 V6 Q5,4.8 6,4.3 L11.5,1.6 Q13,1 13,2.6 V11.4 Z"),
        PenDot = G("M0.5,0 A8.5,8.5 0 1 1 17.5,0 A8.5,8.5 0 1 1 0.5,0 Z"), MarkerDot = G("M2,-8 Q2,-12 6,-12 H12 Q16,-12 16,-8 V8 Q16,12 12,12 H6 Q2,12 2,8 Z"),
        OldBody = G("M2,90 V17 L6.5,7 H11.5 L16,17 V90 Z"), OldNib = G("M6.2,7.6 L9,1 L11.8,7.6 Z"), OldMarkerBody = G("M1,90 V18 L5,10 H13 L17,18 V90 Z"), OldMarkerNib = G("M5.4,10 V4.5 L12.6,1.5 V10 Z"), OldBand = G("M2.6,20 H15.4 V27 H2.6 Z");

    protected override void OnRender(DrawingContext dc)
    {
        Color ink = Textures.ColorOf(Ink, Colors.Black), back = (Back as SolidColorBrush)?.Color ?? Colors.White;
        bool h = Highlighter; var fill = Ink ?? Brushes.Black;
        // Dots stay in the middle. Standing pens grow out of the lower edge.
        dc.PushTransform(new TranslateTransform((ActualWidth - 18 * Scale) / 2, Kind == PenStyle.Dot ? ActualHeight / 2 : Top));
        dc.PushTransform(new ScaleTransform(Scale, Scale));
        switch (Kind)
        {
            case PenStyle.Full: Rims.Paint(dc, h ? MarkerBody : PenBody, ink, Rim, back, false, fill); break;
            case PenStyle.Dot: Rims.Paint(dc, h ? MarkerDot : PenDot, ink, Rim, back, false, fill); break;
            case PenStyle.Outline:
                Rims.Paint(dc, h ? MarkerBody : PenBody, back, Rim, back);
                dc.DrawGeometry(fill, null, h ? MarkerNib : PenNib);
                break;
            default:
                Rims.Paint(dc, h ? OldMarkerNib : OldNib, ink, Rim, back, false, fill); Rims.Paint(dc, h ? OldMarkerBody : OldBody, Colors.White, Rim, back);
                dc.DrawGeometry(fill, null, OldBand);
                break;
        }
        dc.Pop(); dc.Pop();
    }
}
