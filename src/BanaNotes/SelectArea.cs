using System.Windows;
using System.Windows.Media;

namespace BanaNotes;

/// <summary>Ready-made looks. Each brings its own colour, texture, rim and corners, and all of them can be changed.</summary>
public enum AreaStyle { OneNote, Blue, Mint, Rose, Sunshine, Blueprint, Lilac, Graphite }
public enum AreaFill { Plain, Stripes, Dots, Grid, Hatch, Checks, Waves, None }
/// <summary>Classic is a fine line while drawing the area, and a dashed one around what is selected.</summary>
public enum AreaRim { Classic, Thin, Thick, Dashed, Dotted, Stitched, Double, None }
public enum AreaCorners { Square, Round, Cut, Brackets }
/// <summary>The points at the corners that change the size.</summary>
public enum AreaGrips { Round, Square, Diamond, Filled }
/// <summary>How much of a thing has to be inside the area to select it.</summary>
public enum Take { Touched, Half, Whole }

/// <summary>The area that is drawn to select things: how it looks and what it selects.</summary>
public sealed class AreaLook
{
    public AreaStyle Style { get; set; } = AreaStyle.OneNote;
    /// <summary>Empty means the usual colour of the style.</summary>
    public string Color { get; set; } = "";
    /// <summary>Percent. Null means as usual for the style.</summary>
    public double? Transparency { get; set; }
    public Take Frame { get; set; } = Take.Touched;
    public Take Lasso { get; set; } = Take.Half;

    /// <summary>Null means as usual for the style.</summary>
    public AreaFill? Fill { get; set; }
    public AreaRim? Rim { get; set; }
    public AreaCorners? Corners { get; set; }
    public AreaGrips? Grips { get; set; }
    /// <summary>A soft edge around every selected stroke.</summary>
    public bool? Glow { get; set; }

    internal sealed record Usual(string Name, string Tip, string Color, double Clear, AreaFill Fill, AreaRim Rim, AreaCorners Corners, AreaGrips Grips, bool Glow);
    /// <summary>In the order of AreaStyle. The first is measured in OneNote itself.</summary>
    internal static readonly Usual[] Styles =
    [
        new("OneNote", "A light grey veil with a grey line, and grey around selected ink, like OneNote", "#939393", 74, AreaFill.Plain, AreaRim.Classic, AreaCorners.Square, AreaGrips.Square, true),
        new("Blue", "One colour for the line and the area", "#2F6FDE", 90, AreaFill.Plain, AreaRim.Classic, AreaCorners.Square, AreaGrips.Round, false),
        new("Mint", "Green with round corners", "#2E9E6B", 84, AreaFill.Plain, AreaRim.Thin, AreaCorners.Round, AreaGrips.Round, true),
        new("Rose", "Pink dots with a dotted line", "#D6338A", 88, AreaFill.Dots, AreaRim.Dotted, AreaCorners.Round, AreaGrips.Round, true),
        new("Sunshine", "Orange stripes with a thick line", "#E8710A", 86, AreaFill.Stripes, AreaRim.Thick, AreaCorners.Round, AreaGrips.Filled, false),
        new("Blueprint", "Blue squares, with a line only at the corners", "#1F5FBF", 88, AreaFill.Grid, AreaRim.Thick, AreaCorners.Brackets, AreaGrips.Square, false),
        new("Lilac", "Purple waves with a double line", "#8E3FB0", 88, AreaFill.Waves, AreaRim.Double, AreaCorners.Round, AreaGrips.Diamond, true),
        new("Graphite", "Only a dashed line", "#6B7078", 90, AreaFill.None, AreaRim.Dashed, AreaCorners.Cut, AreaGrips.Filled, false)
    ];
    private Usual Normal => Styles[Math.Clamp((int)Style, 0, Styles.Length - 1)];

    public Color LineColor() => Item.ParseColor(Color != "" ? Color : Normal.Color);
    public double Clear() => Transparency ?? Normal.Clear;
    internal AreaFill FillNow => Fill ?? Normal.Fill;
    internal AreaRim RimNow => Rim ?? Normal.Rim;
    internal AreaCorners CornersNow => Corners ?? Normal.Corners;
    internal AreaGrips GripsNow => Grips ?? Normal.Grips;
    internal bool GlowNow => Glow ?? Normal.Glow;

    /// <summary>Another look with one thing changed, for the pictures in the menu.</summary>
    internal AreaLook With(Action<AreaLook> change) { var l = (AreaLook)MemberwiseClone(); change(l); return l; }

    private (Color, double, AreaStyle, AreaFill) _brushFor; private Brush? _brush;
    /// <summary>OneNote lays a veil over the page that is much lighter than its line, measured in OneNote itself. The other styles use one colour for both.</summary>
    public Brush Veil()
    {
        var line = LineColor(); var key = (line, Clear(), Style, FillNow); if (_brush != null && _brushFor == key) return _brush;
        var c = line; double strength = 1 - Math.Clamp(Clear(), 0, 100) / 100;
        if (Style == AreaStyle.OneNote) { byte Light(byte v) => (byte)Math.Round(v + (255 - v) * 0.713); c = System.Windows.Media.Color.FromRgb(Light(c.R), Light(c.G), Light(c.B)); }
        _brushFor = key;
        return _brush = FillNow switch { AreaFill.None => Brushes.Transparent, AreaFill.Plain => Solid(c, strength), var t => Texture(t, c, line, strength) };
    }

    private static Brush Texture(AreaFill kind, Color back, Color line, double strength)
    {
        // The pattern has to be seen on a faint area and on a full one, so it is stronger than what is behind it.
        var ink = Solid(line, Math.Min(1, strength * 2.4)); var pen = new Pen(ink, 1) { StartLineCap = PenLineCap.Square, EndLineCap = PenLineCap.Square }; pen.Freeze();
        double size = kind switch { AreaFill.Waves => 14, AreaFill.Checks => 12, AreaFill.Dots => 8, _ => 9 };
        var g = new DrawingGroup { ClipGeometry = new RectangleGeometry(new Rect(0, 0, size, size)) };
        using (var dc = g.Open())
        {
            dc.DrawRectangle(Solid(back, strength * 0.6), null, new Rect(0, 0, size, size));
            void Slant(double way) { for (int k = -1; k <= 1; k++) dc.DrawLine(pen, new(k * size + (way > 0 ? 0 : size), size), new(k * size + (way > 0 ? size : 0), 0)); }
            switch (kind)
            {
                case AreaFill.Stripes: Slant(1); break;
                case AreaFill.Hatch: Slant(1); Slant(-1); break;
                case AreaFill.Dots: dc.DrawEllipse(ink, null, new(size / 2, size / 2), 1.3, 1.3); break;
                case AreaFill.Grid: dc.DrawLine(pen, new(0, 0.5), new(size, 0.5)); dc.DrawLine(pen, new(0.5, 0), new(0.5, size)); break;
                case AreaFill.Checks: var soft = Solid(line, Math.Min(1, strength * 1.2)); dc.DrawRectangle(soft, null, new(0, 0, size / 2, size / 2)); dc.DrawRectangle(soft, null, new(size / 2, size / 2, size / 2, size / 2)); break;
                case AreaFill.Waves: dc.DrawGeometry(null, pen, Geometry.Parse("M-3.5,5 Q0,2 3.5,5 T10.5,5 T17.5,5")); break;
            }
        }
        var b = new DrawingBrush(g) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, size, size), ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, size, size), Stretch = Stretch.None };
        b.Freeze(); return b;
    }

    /// <summary>Marks a thing that will be selected.</summary>
    public Brush Mark() => Solid(LineColor(), 0.14);
    /// <summary>The fine line around a thing that will be selected.</summary>
    public Pen Line() { var p = new Pen(Solid(LineColor(), 1), 1); p.Freeze(); return p; }
    /// <summary>The colour around selected ink, as strong on a dark page as on a white one.</summary>
    public Color GlowOn(Color paper)
    {
        var c = LineColor(); byte Mix(byte p, byte l) => (byte)Math.Round(p + (l - p) * 0.53);
        return System.Windows.Media.Color.FromRgb(Mix(paper.R, c.R), Mix(paper.G, c.G), Mix(paper.B, c.B));
    }

    /// <summary>The area while it is drawn.</summary>
    public void Draw(DrawingContext dc, Rect r, Color paper) { dc.DrawGeometry(Veil(), null, Shape(r, CornersNow == AreaCorners.Brackets ? AreaCorners.Square : CornersNow)); Outline(dc, Shape(r, CornersNow), false, paper); }
    /// <summary>The same for the lasso.</summary>
    public void Draw(DrawingContext dc, Geometry line, Color paper) { dc.DrawGeometry(Veil(), null, line); Outline(dc, line, true, paper); }
    /// <summary>The frame around what is selected.</summary>
    public void DrawFrame(DrawingContext dc, Rect r, Color paper) { if (RimNow != AreaRim.None) Outline(dc, Shape(r, CornersNow, 5), true, paper); }

    private void Outline(DrawingContext dc, Geometry g, bool dashed, Color paper)
    {
        Pen P(double width, DashStyle? dash = null, PenLineCap cap = PenLineCap.Flat, Color? color = null)
        { var p = new Pen(Solid(color ?? LineColor(), 1), width) { DashStyle = dash ?? DashStyles.Solid, DashCap = cap, LineJoin = PenLineJoin.Round }; p.Freeze(); return p; }
        switch (RimNow)
        {
            // An area without texture and rim could not be seen at all.
            case AreaRim.None: if (FillNow == AreaFill.None || Clear() > 97) dc.DrawGeometry(null, P(1), g); break;
            case AreaRim.Classic: dc.DrawGeometry(null, !dashed ? P(1) : Style == AreaStyle.OneNote ? P(1, new DashStyle([3, 2], 0)) : P(1.4, new DashStyle([4, 3], 0)), g); break;
            case AreaRim.Thin: dc.DrawGeometry(null, P(1), g); break;
            case AreaRim.Thick: dc.DrawGeometry(null, P(2.6), g); break;
            case AreaRim.Dashed: dc.DrawGeometry(null, P(1.6, new DashStyle([5, 3], 0)), g); break;
            case AreaRim.Dotted: dc.DrawGeometry(null, P(2.4, new DashStyle([0, 2.2], 0), PenLineCap.Round), g); break;
            case AreaRim.Stitched: dc.DrawGeometry(null, P(1.8, new DashStyle([5, 2, 1, 2], 0)), g); break;
            case AreaRim.Double: dc.DrawGeometry(null, P(4), g); dc.DrawGeometry(null, P(1.6, null, PenLineCap.Flat, paper), g); break;
        }
    }

    private static Geometry Shape(Rect r, AreaCorners kind, double most = 9)
    {
        double least = Math.Min(r.Width, r.Height), round = Math.Min(most, least / 2);
        if (kind == AreaCorners.Square || least < 1) return new RectangleGeometry(r);
        if (kind == AreaCorners.Round) return new RectangleGeometry(r, round, round);
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            if (kind == AreaCorners.Cut)
            {
                c.BeginFigure(new(r.Left + round, r.Top), true, true);
                c.PolyLineTo([new(r.Right - round, r.Top), new(r.Right, r.Top + round), new(r.Right, r.Bottom - round), new(r.Right - round, r.Bottom), new(r.Left + round, r.Bottom), new(r.Left, r.Bottom - round), new(r.Left, r.Top + round)], true, true);
            }
            else
            {
                double x = Math.Min(18, r.Width * 0.3), y = Math.Min(18, r.Height * 0.3);
                foreach (var (p, sx, sy) in new[] { (r.TopLeft, 1, 1), (r.TopRight, -1, 1), (r.BottomRight, -1, -1), (r.BottomLeft, 1, -1) })
                { c.BeginFigure(new(p.X + sx * x, p.Y), false, false); c.PolyLineTo([p, new(p.X, p.Y + sy * y)], true, true); }
            }
        }
        g.Freeze(); return g;
    }

    public void DrawGrip(DrawingContext dc, Point p)
    {
        Pen Edge(double width, Color c) { var x = new Pen(Solid(c, 1), width); x.Freeze(); return x; }
        var color = LineColor();
        switch (GripsNow)
        {
            case AreaGrips.Square: dc.DrawRoundedRectangle(Brushes.White, Edge(1.2, color), new Rect(p.X - 4, p.Y - 4, 8, 8), 1.5, 1.5); break;
            case AreaGrips.Diamond: dc.PushTransform(new RotateTransform(45, p.X, p.Y)); dc.DrawRectangle(Brushes.White, Edge(1.4, color), new Rect(p.X - 4, p.Y - 4, 8, 8)); dc.Pop(); break;
            case AreaGrips.Filled: dc.DrawEllipse(Solid(color, 1), Edge(1.4, Colors.White), p, 5.2, 5.2); break;
            default: dc.DrawEllipse(Brushes.White, Edge(1.4, color), p, 5, 5); break;
        }
    }
    private static Brush Solid(Color c, double opacity) { var b = new SolidColorBrush(c) { Opacity = opacity }; b.Freeze(); return b; }

    // ---- what it selects -----------------------------------------------------------------

    /// <summary>PDF pages always have to be completely inside, whatever the rule, so ink on them can be selected.</summary>
    public static bool Takes(Take rule, Rect area, Item i)
    {
        if (area.Contains(i.Bounds)) return true;
        if (rule == Take.Whole || i is MediaItem { IsPdf: true } || !area.IntersectsWith(i.Bounds)) return false;
        if (rule == Take.Half)
        {
            var both = Rect.Intersect(area, i.Bounds);
            return i switch
            {
                StrokeItem s => Share(s, area.Contains) >= 0.5,
                ShapeItem s => Share(s, new RectangleGeometry(area)) >= 0.5,
                _ => both.Width * both.Height >= i.Bounds.Width * i.Bounds.Height * 0.5
            };
        }
        return i switch
        {
            StrokeItem s => s.FullInk.HitTest(area, 1) || s.Points.Length <= 6,
            ShapeItem s => Outline(s).FillContainsWithDetail(new RectangleGeometry(area)) != IntersectionDetail.Empty,
            _ => true
        };
    }

    /// <summary>The same for a line drawn around things.</summary>
    public static bool Takes(Take rule, Geometry area, IReadOnlyList<Point> line, Item i)
    {
        var r = i.Bounds;
        if (!area.Bounds.IntersectsWith(r)) return false;
        bool whole = area.FillContains(new RectangleGeometry(r));
        if (whole || i is MediaItem { IsPdf: true }) return whole;
        return (rule, i) switch
        {
            (Take.Whole, StrokeItem s) => Share(s, area.FillContains) >= 1 && s.FullInk.HitTest(line, 99),
            (Take.Whole, ShapeItem s) => area.FillContains(Outline(s)),
            (Take.Whole, _) => false,
            (Take.Half, StrokeItem s) => s.FullInk.HitTest(line, 60),
            (Take.Half, MediaItem) => Overlap(area, r) >= 0.5,
            (Take.Half, _) => area.FillContains(new Point(r.X + r.Width / 2, r.Y + r.Height / 2)),
            (_, StrokeItem s) => s.FullInk.HitTest(line, 1) || Share(s, area.FillContains) > 0,
            (_, ShapeItem s) => area.FillContainsWithDetail(Outline(s)) != IntersectionDetail.Empty,
            _ => area.FillContainsWithDetail(new RectangleGeometry(r)) != IntersectionDetail.Empty
        };
    }

    private static PathGeometry Outline(ShapeItem s) => s.Outline.GetWidenedPathGeometry(s.Pen);
    private static double Share(ShapeItem s, Geometry area) { var o = Outline(s); return Geometry.Combine(o, area, GeometryCombineMode.Intersect, null).GetArea() / Math.Max(o.GetArea(), 1e-6); }
    private static double Overlap(Geometry area, Rect r) => Geometry.Combine(area, new RectangleGeometry(r), GeometryCombineMode.Intersect, null).GetArea() / Math.Max(r.Width * r.Height, 1e-6);

    /// <summary>The part of a stroke's length that is inside.</summary>
    private static double Share(StrokeItem s, Func<Point, bool> inside)
    {
        var p = s.Points; double all = 0, held = 0;
        if (p.Length <= 3) return p.Length == 3 && inside(new(p[0], p[1])) ? 1 : 0;
        for (int i = 3; i + 1 < p.Length; i += 3)
        {
            Point a = new(p[i - 3], p[i - 2]), b = new(p[i], p[i + 1]); double length = (b - a).Length;
            if (length == 0) continue;
            int n = (int)Math.Min(200, Math.Ceiling(length / 4)); all += length;
            for (int k = 0; k < n; k++) if (inside(a + (b - a) * ((k + 0.5) / n))) held += length / n;
        }
        return all == 0 ? inside(new(p[0], p[1])) ? 1 : 0 : Math.Round(held / all, 6);
    }
}
