using System.Windows;
using System.Windows.Media;

namespace BanaNotes;

public enum AreaStyle { OneNote, Blue }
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

    public Color LineColor() => Item.ParseColor(Color != "" ? Color : Style == AreaStyle.OneNote ? "#939393" : "#2F6FDE");
    public double Clear() => Transparency ?? (Style == AreaStyle.OneNote ? 74 : 90);

    /// <summary>OneNote lays a veil over the page that is much lighter than its line, measured in OneNote itself. The other style uses one colour for both.</summary>
    public Brush Fill()
    {
        var c = LineColor();
        if (Style == AreaStyle.OneNote) { byte Light(byte v) => (byte)Math.Round(v + (255 - v) * 0.713); c = System.Windows.Media.Color.FromRgb(Light(c.R), Light(c.G), Light(c.B)); }
        return Solid(c, 1 - Math.Clamp(Clear(), 0, 100) / 100);
    }

    /// <summary>Marks a thing that will be selected.</summary>
    public Brush Mark() => Solid(LineColor(), 0.14);
    public Pen Line(bool dashed = false)
    {
        var p = new Pen(Solid(LineColor(), 1), dashed ? 1.4 : 1); if (dashed) p.DashStyle = new DashStyle([4, 3], 0);
        p.Freeze(); return p;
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
            StrokeItem s => s.Ink.HitTest(area, 1) || s.Points.Length <= 6,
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
            (Take.Whole, StrokeItem s) => Share(s, area.FillContains) >= 1 && s.Ink.HitTest(line, 99),
            (Take.Whole, ShapeItem s) => area.FillContains(Outline(s)),
            (Take.Whole, _) => false,
            (Take.Half, StrokeItem s) => s.Ink.HitTest(line, 60),
            (Take.Half, MediaItem) => Overlap(area, r) >= 0.5,
            (Take.Half, _) => area.FillContains(new Point(r.X + r.Width / 2, r.Y + r.Height / 2)),
            (_, StrokeItem s) => s.Ink.HitTest(line, 1) || Share(s, area.FillContains) > 0,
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
