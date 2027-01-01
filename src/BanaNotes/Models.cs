using System.Globalization;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace BanaNotes;

/// <summary>
/// Everything on a page is an Item. Items never change after creation: an edit swaps the old item
/// for a new one with the same Id. That makes undo, autosave and copying simple and safe.
/// Coordinates are in page units, 96 to the inch.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(StrokeItem), "stroke")]
[JsonDerivedType(typeof(ShapeItem), "shape")]
[JsonDerivedType(typeof(MediaItem), "media")]
[JsonDerivedType(typeof(TextItem), "text")]
public abstract record Item
{
    public Guid Id { get; init; } = Guid.NewGuid();
    /// <summary>Stacking order within a layer.</summary>
    public double Z { get; init; }

    [JsonIgnore] public abstract Rect Bounds { get; }
    public abstract Item Move(Vector by);
    /// <summary>Scales uniformly around a fixed point.</summary>
    public abstract Item Scale(Point anchor, double factor);

    protected static double S(double v, double anchor, double f) => anchor + (v - anchor) * f;
    /// <summary>Black if it isn't a colour, so one wrong word in a file can't keep a page from opening.</summary>
    public static Color ParseColor(string hex)
    {
        try { return ColorConverter.ConvertFromString(hex) is Color c ? c : Colors.Black; }
        catch (Exception e) when (e is FormatException or NotSupportedException) { return Colors.Black; }
    }

    /// <summary>Makes an item from a damaged or hand-made file usable, or returns null if there is nothing to show.</summary>
    public Item? Mended()
    {
        static double Good(double v, double otherwise) => double.IsFinite(v) && v > 0 ? v : otherwise;
        Item? i = this switch
        {
            StrokeItem s when s.Points is not { Length: >= 3 } || s.Points.Any(p => !float.IsFinite(p)) => null,
            StrokeItem s when s.Points.Length % 3 != 0 || !(s.Width > 0) => s with { Points = s.Points[..(s.Points.Length / 3 * 3)], Width = Good(s.Width, 2) },
            ShapeItem s when !(s.Width > 0) => s with { Width = 2 },
            MediaItem m when m.Asset is null or "" => null,
            MediaItem m when !(m.W > 0 && m.H > 0 && m.CropW > 0 && m.CropH > 0) => m with { W = Good(m.W, 100), H = Good(m.H, 100), CropX = 0, CropY = 0, CropW = 1, CropH = 1 },
            TextItem t when t.Text is null or "" => null,
            TextItem t when !(t.Size > 0) || !(t.W >= 0) => t with { Size = Good(t.Size, 16), W = Good(t.W, 0) },
            _ => this
        };
        if (i is TextItem { Size: > 30000 } big) i = big with { Size = 30000 };
        if (i is StrokeItem { Texture: { } st } ts) i = ts with { Texture = st.Mended() }; else if (i is ShapeItem { Texture: { } ht } hs) i = hs with { Texture = ht.Mended() };
        double[] at = i switch { ShapeItem s => [s.X1, s.Y1, s.X2, s.Y2, s.Width], MediaItem m => [m.X, m.Y, m.W, m.H, m.CropX, m.CropY, m.CropW, m.CropH], TextItem t => [t.X, t.Y, t.W, t.Size], _ => [] };
        return i == null || at.Any(v => !double.IsFinite(v)) || !double.IsFinite(i.Z) ? null : i;
    }
}

public sealed record StrokeItem : Item
{
    /// <summary>x, y, pressure repeated for each sample.</summary>
    public float[] Points { get; init; } = [];
    public string Color { get; init; } = "#1B1B1B";
    public double Width { get; init; } = 2;
    public bool Highlighter { get; init; }
    public bool Pressure { get; init; } = true;
    /// <summary>A picture in place of the colour.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Texture? Texture { get; init; }

    private Stroke? _stroke, _full;
    private Rect? _bounds;

    public StrokeItem() { }

    // Copies leave the cached shape behind, since the copy usually has different points.
    private StrokeItem(StrokeItem o) : base(o)
    {
        Points = o.Points; Color = o.Color; Width = o.Width; Highlighter = o.Highlighter; Pressure = o.Pressure; Texture = o.Texture;
    }

    [JsonIgnore]
    public Stroke Ink => _stroke ??= new Stroke(InkMath.Thin(InkMath.Smooth(Points), Width), InkMath.Attributes(Color, Width, Highlighter, Pressure));

    /// <summary>With every point of the curve, for cutting it up, for finding out how much of it lies somewhere, and for other programs.</summary>
    [JsonIgnore] public Stroke FullInk => _full ??= new(InkMath.Smooth(Points), InkMath.Attributes(Color, Width, Highlighter, Pressure));
    [JsonIgnore] public override Rect Bounds => _bounds ??= Ink.GetBounds();

    /// <summary>Draws it. The see-through look of a highlighter is up to whoever calls this.</summary>
    public void Draw(DrawingContext dc) => Paint(dc, Ink, Texture == null ? null : Textures.Brush(Color, Texture));
    internal static void Paint(DrawingContext dc, Stroke ink, Brush? texture) { if (texture is null or SolidColorBrush) ink.Draw(dc); else dc.DrawGeometry(texture, null, ink.GetGeometry()); }

    public override Item Move(Vector by) => Map((x, y) => (x + by.X, y + by.Y), 1, Texture?.Move(by));
    public override Item Scale(Point a, double f) => Map((x, y) => (S(x, a.X, f), S(y, a.Y, f)), f, Texture?.Scale(a, f));

    private StrokeItem Map(Func<double, double, (double, double)> f, double widthFactor, Texture? texture)
    {
        var p = (float[])Points.Clone();
        for (int i = 0; i < p.Length; i += 3)
        {
            var (x, y) = f(p[i], p[i + 1]);
            p[i] = (float)Math.Round(x, 2); p[i + 1] = (float)Math.Round(y, 2);
        }
        return this with { Points = p, Width = Width * widthFactor, Texture = texture };
    }

    /// <summary>Makes a stroke with this one's look from points left over after partial erasing.</summary>
    public StrokeItem Piece(StylusPointCollection pts)
    {
        var p = new float[pts.Count * 3];
        for (int i = 0; i < pts.Count; i++)
        {
            p[i * 3] = (float)Math.Round(pts[i].X, 2);
            p[i * 3 + 1] = (float)Math.Round(pts[i].Y, 2);
            p[i * 3 + 2] = (float)Math.Round(pts[i].PressureFactor, 3);
        }
        return this with { Id = Guid.NewGuid(), Points = p };
    }
}

public enum ShapeKind { Line, Arrow, Rectangle, Ellipse }

public sealed record ShapeItem : Item
{
    public ShapeKind Kind { get; init; }
    public double X1 { get; init; }
    public double Y1 { get; init; }
    public double X2 { get; init; }
    public double Y2 { get; init; }
    public string Color { get; init; } = "#1B1B1B";
    public double Width { get; init; } = 2;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Texture? Texture { get; init; }

    private Geometry? _outline;
    private Rect? _bounds;
    public ShapeItem() { }
    // Copies leave the cached shape behind, since the copy usually has a different place.
    private ShapeItem(ShapeItem o) : base(o) { Kind = o.Kind; X1 = o.X1; Y1 = o.Y1; X2 = o.X2; Y2 = o.Y2; Color = o.Color; Width = o.Width; Texture = o.Texture; }

    [JsonIgnore]
    public Geometry Outline
    {
        get
        {
            if (_outline != null) return _outline;
            Point a = new(X1, Y1), b = new(X2, Y2);
            Geometry g;
            switch (Kind)
            {
                case ShapeKind.Rectangle: g = new RectangleGeometry(new Rect(a, b)); break;
                case ShapeKind.Ellipse: g = new EllipseGeometry(new Rect(a, b)); break;
                default:
                    var sg = new StreamGeometry();
                    using (var c = sg.Open())
                    {
                        c.BeginFigure(a, false, false);
                        c.LineTo(b, true, true);
                        var d = b - a;
                        if (Kind == ShapeKind.Arrow && d.Length > 0.1)
                        {
                            double head = Math.Min(8 + Width * 3, d.Length * 0.6);
                            d.Normalize();
                            var n = new Vector(-d.Y, d.X);
                            c.BeginFigure(b - d * head + n * head * 0.45, false, false);
                            c.LineTo(b, true, true);
                            c.LineTo(b - d * head - n * head * 0.45, true, true);
                        }
                    }
                    g = sg; break;
            }
            g.Freeze();
            return _outline = g;
        }
    }

    [JsonIgnore]
    public Pen Pen
    {
        get
        {
            var p = new Pen(Textures.Brush(Color, Texture), Width)
            { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            p.Freeze();
            return p;
        }
    }

    [JsonIgnore] public override Rect Bounds => _bounds ??= Outline.GetRenderBounds(Pen);
    public override Item Move(Vector v) => this with { X1 = X1 + v.X, Y1 = Y1 + v.Y, X2 = X2 + v.X, Y2 = Y2 + v.Y, Texture = Texture?.Move(v) };
    public override Item Scale(Point a, double f) => this with
    { X1 = S(X1, a.X, f), Y1 = S(Y1, a.Y, f), X2 = S(X2, a.X, f), Y2 = S(Y2, a.Y, f), Width = Width * f, Texture = Texture?.Scale(a, f) };
}

/// <summary>A picture, or one page of a PDF. Cropping only changes which part is shown, so it can always be undone.</summary>
public sealed record MediaItem : Item
{
    /// <summary>File name inside the library's assets folder.</summary>
    public string Asset { get; init; } = "";
    /// <summary>Zero-based PDF page, or -1 for a picture.</summary>
    public int Page { get; init; } = -1;
    public double X { get; init; }
    public double Y { get; init; }
    public double W { get; init; }
    public double H { get; init; }
    // The visible part, as fractions of the whole picture or page.
    public double CropX { get; init; }
    public double CropY { get; init; }
    public double CropW { get; init; } = 1;
    public double CropH { get; init; } = 1;

    [JsonIgnore] public bool IsPdf => Page >= 0;
    [JsonIgnore] public override Rect Bounds => new(X, Y, W, H);
    [JsonIgnore] public Rect Crop => new(CropX, CropY, CropW, CropH);
    [JsonIgnore] public bool IsCropped => CropX > 0.0005 || CropY > 0.0005 || CropW < 0.999 || CropH < 0.999;
    /// <summary>Where the whole, uncropped page would sit.</summary>
    [JsonIgnore] public Rect FullRect => new(X - CropX * W / CropW, Y - CropY * H / CropH, W / CropW, H / CropH);

    /// <summary>The same page showing only the given area (in page units), without moving it.</summary>
    public MediaItem CropTo(Rect area)
    {
        var full = FullRect;
        area.Intersect(full);
        if (area.IsEmpty || area.Width < 1 || area.Height < 1) return this;
        return this with
        {
            X = area.X, Y = area.Y, W = area.Width, H = area.Height,
            CropX = (area.X - full.X) / full.Width, CropY = (area.Y - full.Y) / full.Height,
            CropW = area.Width / full.Width, CropH = area.Height / full.Height
        };
    }

    public override Item Move(Vector v) => this with { X = X + v.X, Y = Y + v.Y };
    public override Item Scale(Point a, double f) => this with { X = S(X, a.X, f), Y = S(Y, a.Y, f), W = W * f, H = H * f };
}

/// <summary>
/// A stretch of text that looks different from the rest of its box, such as a bold word. Null means "as the box".
/// </summary>
public sealed record TextRun(int Start, int Length)
{
    public bool? Bold { get; init; }
    public bool Italic { get; init; }
    public bool Underline { get; init; }
    public bool Strike { get; init; }
    public string? Color { get; init; }
    /// <summary>Marker colour behind the text.</summary>
    public string? Mark { get; init; }
    public string? Font { get; init; }
    /// <summary>Size compared with the box, so it follows when the box is made larger.</summary>
    public double Scale { get; init; } = 1;

    [JsonIgnore] public bool IsPlain => this with { Start = 0, Length = 0 } == new TextRun(0, 0);

    /// <summary>Keeps the looks on the right words after the text was edited in one place.</summary>
    public static TextRun[]? Follow(TextRun[]? runs, string old, string now)
    {
        if (runs == null || old == now) return runs;
        int most = Math.Min(old.Length, now.Length), head = 0, tail = 0;
        while (head < most && old[head] == now[head]) head++;
        while (tail < most - head && old[^(tail + 1)] == now[^(tail + 1)]) tail++;
        int oldEnd = old.Length - tail, newEnd = now.Length - tail;
        var left = new List<TextRun>();
        foreach (var r in runs)
        {
            int a = r.Start, b = r.Start + r.Length;
            // Text typed at the end of a run takes on its look, and text typed right before it does not.
            a = a >= oldEnd ? a + newEnd - oldEnd : a > head ? newEnd : a;
            b = b >= oldEnd ? b + newEnd - oldEnd : b > head ? head : b;
            if (b > a) left.Add(r with { Start = a, Length = b - a });
        }
        return left.Count > 0 ? [.. left] : null;
    }
}

public sealed record TextItem : Item
{
    public string Text { get; init; } = "";
    public double X { get; init; }
    public double Y { get; init; }
    /// <summary>Wrap width, or 0 to grow with the text.</summary>
    public double W { get; init; }
    public double Size { get; init; } = 16;
    public bool Bold { get; init; }
    public string Color { get; init; } = "#1B1B1B";

    /// <summary>Null for the usual typeface.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Font { get; init; }
    /// <summary>Parts with their own look, or null when all of it looks the same.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public TextRun[]? Runs { get; init; }

    private FormattedText? _layout;
    public TextItem() { }
    private TextItem(TextItem o) : base(o)
    { Text = o.Text; X = o.X; Y = o.Y; W = o.W; Size = o.Size; Bold = o.Bold; Color = o.Color; Font = o.Font; Runs = o.Runs; }

    public static readonly FontFamily Usual = new("Segoe UI");
    [JsonIgnore] public FontFamily Family => FamilyOf(Font);
    private static FontFamily FamilyOf(string? name) => string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['/', '\\', '#', ':']) >= 0 ? Usual : new FontFamily(name + ", Segoe UI");

    [JsonIgnore]
    public FormattedText Layout
    {
        get
        {
            if (_layout != null) return _layout;
            var brush = new SolidColorBrush(ParseColor(Color)); brush.Freeze();
            var ft = new FormattedText(Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(Family, FontStyles.Normal, Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
                Size, brush, 1.0);
            if (W > 0) ft.MaxTextWidth = W;
            foreach (var r in Runs ?? [])
            {
                int a = Math.Clamp(r.Start, 0, Text.Length), n = Math.Min(r.Length, Text.Length - a);
                if (n <= 0) continue;
                if (r.Font != null) ft.SetFontFamily(FamilyOf(r.Font), a, n);
                if (r.Bold is { } bold) ft.SetFontWeight(bold ? FontWeights.Bold : FontWeights.Normal, a, n);
                if (r.Italic) ft.SetFontStyle(FontStyles.Italic, a, n);
                if (r.Scale != 1) ft.SetFontSize(Math.Max(1, Size * r.Scale), a, n);
                if (r.Color != null) { var c = new SolidColorBrush(ParseColor(r.Color)); c.Freeze(); ft.SetForegroundBrush(c, a, n); }
                if (r.Underline || r.Strike)
                {
                    var d = new TextDecorationCollection();
                    if (r.Underline) d.Add(TextDecorations.Underline); if (r.Strike) d.Add(TextDecorations.Strikethrough);
                    ft.SetTextDecorations(d, a, n);
                }
            }
            return _layout = ft;
        }
    }

    public void Draw(DrawingContext dc)
    {
        var at = new Point(X, Y);
        foreach (var r in Runs ?? [])
        {
            if (r.Mark == null || r.Start >= Text.Length) continue;
            var b = new SolidColorBrush(ParseColor(r.Mark)); b.Freeze();
            dc.DrawGeometry(b, null, Layout.BuildHighlightGeometry(at, r.Start, Math.Min(r.Length, Text.Length - r.Start)));
        }
        dc.DrawText(Layout, at);
    }

    /// <summary>Makes the whole box bold or not, in place of what single words had.</summary>
    public TextItem WithBold(bool on) => this with { Bold = on, Runs = Without(r => r with { Bold = null }) };
    public TextItem WithColor(string c) => this with { Color = c, Runs = Without(r => r with { Color = null }) };
    private TextRun[]? Without(Func<TextRun, TextRun> f)
    {
        var left = Runs?.Select(f).Where(r => !r.IsPlain).ToArray();
        return left is { Length: > 0 } ? left : null;
    }

    [JsonIgnore]
    public override Rect Bounds => new(X, Y, Math.Max(W > 0 ? W : Layout.WidthIncludingTrailingWhitespace, 8), Math.Max(Layout.Height, Size));
    public override Item Move(Vector v) => this with { X = X + v.X, Y = Y + v.Y };
    public override Item Scale(Point a, double f) => this with { X = S(X, a.X, f), Y = S(Y, a.Y, f), W = W * f, Size = Size * f };
}

public enum PaperKind { Blank, Lined, Grid, Dots }

public sealed record Paper(PaperKind Kind = PaperKind.Blank, double Spacing = 28)
{
    public string Color { get; init; } = "#FFFFFF";
    /// <summary>Colour of the lines, squares or dots. Null picks one that is easy to see but stays in the background.</summary>
    public string? Line { get; init; }
    /// <summary>A picture in place of the colour, which then is the average of the picture.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Texture? Texture { get; init; }

    /// <summary>Lines without a distance between them could never be drawn.</summary>
    public Paper Mended() => Texture is { } t && t.Mended() is var good && good != t ? (this with { Texture = good }).Mended() : double.IsFinite(Spacing) && Spacing >= 1 && Color != null ? this : this with { Spacing = double.IsFinite(Spacing) && Spacing >= 1 ? Spacing : 28, Color = Color ?? "#FFFFFF" };

    [JsonIgnore] public bool IsDark => Brightness(Item.ParseColor(Color)) < 0.5;
    /// <summary>A text colour that can be read on this paper.</summary>
    [JsonIgnore] public string Ink => IsDark ? "#F4F4F0" : "#1B1B1B";
    [JsonIgnore] public Color LineColor => Line != null ? Item.ParseColor(Line)
        : Color == "#FFFFFF" && Texture == null ? Item.ParseColor(Kind == PaperKind.Dots ? "#B4C3CF" : "#CFE0EC")
        : Mix(Item.ParseColor(Color), IsDark ? Colors.White : Item.ParseColor("#4F7391"), (Kind == PaperKind.Dots ? 0.42 : 0.24) + (Texture == null ? 0 : 0.2));

    public static double Brightness(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255;
    public static Color Mix(Color a, Color b, double t)
    {
        byte M(byte x, byte y) => (byte)Math.Round(x + (y - x) * t);
        return System.Windows.Media.Color.FromRgb(M(a.R, b.R), M(a.G, b.G), M(a.B, b.B));
    }
}

/// <summary>Sizes are shown in millimetres and points, as on paper, and stored in page units.</summary>
public static class Units
{
    public const double Mm = 96 / 25.4, Pt = 96 / 72.0;
}

/// <summary>What is stored in a page file.</summary>
public sealed class PageFile
{
    public int Format { get; set; } = 1;
    public Guid Id { get; set; }
    public string Title { get; set; } = "";
    public DateTime Created { get; set; }
    public Paper Paper { get; set; } = new();
    public Item[] Items { get; set; } = [];
}

public static class InkMath
{
    public static DrawingAttributes Attributes(string color, double width, bool highlighter, bool pressure) => new()
    {
        Color = Item.ParseColor(color),
        Width = highlighter ? Math.Max(1, width * 0.35) : width,
        Height = width,
        StylusTip = highlighter ? StylusTip.Rectangle : StylusTip.Ellipse,
        IgnorePressure = highlighter || !pressure,
        FitToCurve = false
    };

    /// <summary>
    /// True for a quick tap. A pen moves a little while it lands and lifts, which would smear a full stop into a dash.
    /// Only the firm part of the touch counts, in screen units, so small marks made while zoomed in are left alone.
    /// </summary>
    public static bool IsDot(IReadOnlyList<float> p, double zoom)
    {
        int n = p.Count / 3;
        if (n is 0 or > 60) return false;
        float peak = 0; for (int i = 0; i < n; i++) peak = Math.Max(peak, p[i * 3 + 2]);
        var all = Rect.Empty; var firm = Rect.Empty; Point? last = null; double path = 0;
        for (int i = 0; i < n; i++)
        {
            var q = new Point(p[i * 3] * zoom, p[i * 3 + 1] * zoom);
            all.Union(q);
            if (p[i * 3 + 2] < peak * 0.6) continue;
            firm.Union(q); if (last is { } l) path += (q - l).Length; last = q;
        }
        return Math.Max(firm.Width, firm.Height) <= 3 && path <= 6 && Math.Max(all.Width, all.Height) <= 9;
    }

    private const double Step = 2.0;

    /// <summary>
    /// Joins samples with a curve instead of straight lines, so fast strokes from tablets that report
    /// few points still look round. Points that are already close together are left as they are.
    /// </summary>
    public static StylusPointCollection Smooth(IReadOnlyList<float> p)
    {
        int n = p.Count / 3;
        var result = new StylusPointCollection(Math.Max(n, 1) * 2);
        for (int i = 0; i < n; i++) AddSegment(p, i, n, result);
        if (result.Count == 0) result.Add(new StylusPoint(0, 0));
        return result;
    }

    /// <summary>Adds sample i, preceded by the curve from sample i-1 to it.</summary>
    public static void AddSegment(IReadOnlyList<float> p, int i, int n, StylusPointCollection into)
    {
        double x = p[i * 3], y = p[i * 3 + 1]; float pr = Math.Clamp(p[i * 3 + 2], 0f, 1f);
        if (i > 0)
        {
            int a = i - 1, z = Math.Max(0, i - 2), b = Math.Min(n - 1, i + 1);
            double x0 = p[z * 3], y0 = p[z * 3 + 1], x1 = p[a * 3], y1 = p[a * 3 + 1], x3 = p[b * 3], y3 = p[b * 3 + 1];
            float p1 = Math.Clamp(p[a * 3 + 2], 0f, 1f);
            double len = Math.Sqrt((x - x1) * (x - x1) + (y - y1) * (y - y1));
            int parts = (int)Math.Min(64, Math.Ceiling(len / Step));
            // Tangents limited to the segment length, so uneven sampling cannot make the curve loop.
            double m1x = (x - x0) / 2, m1y = (y - y0) / 2, m2x = (x3 - x1) / 2, m2y = (y3 - y1) / 2;
            Limit(ref m1x, ref m1y, len); Limit(ref m2x, ref m2y, len);
            for (int k = 1; k < parts; k++)
            {
                double t = (double)k / parts, t2 = t * t, t3 = t2 * t;
                double h1 = 2 * t3 - 3 * t2 + 1, h2 = t3 - 2 * t2 + t, h3 = -2 * t3 + 3 * t2, h4 = t3 - t2;
                into.Add(new StylusPoint(h1 * x1 + h2 * m1x + h3 * x + h4 * m2x,
                    h1 * y1 + h2 * m1y + h3 * y + h4 * m2y, (float)(p1 + (pr - p1) * t)));
            }
        }
        into.Add(new StylusPoint(x, y, pr));
    }

    /// <summary>
    /// Leaves out points the stroke looks the same without. Every point is a round spot as wide as the pen, so with a thick pen they lie on top
    /// of each other many times, which takes very long to draw. What is left is never further from the curve, or thicker or thinner, than a hair.
    /// </summary>
    public static StylusPointCollection Thin(StylusPointCollection p, double width, double? within = null)
    {
        if (p.Count < 3) return p;
        double hair = within ?? Math.Clamp(width * 0.002, 0.015, 0.05); var x = new double[p.Count]; var y = new double[p.Count]; var r = new double[p.Count];
        for (int i = 0; i < p.Count; i++) { var q = p[i]; (x[i], y[i], r[i]) = (q.X, q.Y, q.PressureFactor * width * 0.75); }
        var left = new StylusPointCollection(p.Count / 2 + 2); foreach (int i in Needed(x, y, r, hair)) left.Add(p[i]);
        return left;
    }

    /// <summary>The points that are needed to stay within a distance of all of them, always with the first and the last.</summary>
    internal static List<int> Needed(double[] x, double[] y, double[] r, double off)
    {
        const int longest = 48; int n = x.Length; var keep = new List<int>(n / 3 + 2); if (n == 0) return keep;
        keep.Add(0);
        for (int a = 0; a < n - 1;)
        {
            int b = a + 1; while (b + 1 < n && b - a < longest && Fits(a, b + 1)) b++;
            keep.Add(b); a = b;
        }
        return keep;

        bool Fits(int a, int b)
        {
            double dx = x[b] - x[a], dy = y[b] - y[a], all = dx * dx + dy * dy, most = off * off, before = 0;
            if (all < 1e-9) return false;
            for (int i = a + 1; i < b; i++)
            {
                // Going back a little counts as a turn, so the end of a loop or a hook is never cut off.
                double t = ((x[i] - x[a]) * dx + (y[i] - y[a]) * dy) / all; if (t < before || t > 1) return false; before = t;
                double ex = x[a] + dx * t - x[i], ey = y[a] + dy * t - y[i]; if (ex * ex + ey * ey > most || Math.Abs(r[a] + (r[b] - r[a]) * t - r[i]) > off) return false;
            }
            return true;
        }
    }

    private static void Limit(ref double x, ref double y, double max)
    {
        double l = Math.Sqrt(x * x + y * y);
        if (l > max && l > 0) { x *= max / l; y *= max / l; }
    }
}
