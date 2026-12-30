using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BanaNotes;

/// <summary>The shape that follows the pen or mouse over the page. Windows is the arrow Windows itself draws. Pen was in one older version and is read as Rhombus.</summary>
public enum PointerShape { Dot, Ring, Cross, Target, Pen, Arrow, Windows, Rhombus }

/// <summary>One pointer as it was chosen: there is one for drawing and one for selecting.</summary>
public sealed class PointerLook
{
    public PointerShape Shape { get; set; }
    /// <summary>Empty means automatic: the colour of the ink when drawing, one that suits the page when selecting.</summary>
    public string Color { get; set; } = "";
    /// <summary>Null means none was chosen.</summary>
    public Rim? Rim { get; set; }
    /// <summary>For drawing: the size follows the thickness of the pen instead of being chosen for the shape.</summary>
    public bool InkSize { get; set; }
    /// <summary>For drawing: gone from the moment the pen presses down until it lifts, so only the ink is seen.</summary>
    public bool HideWhileWriting { get; set; } = true;
    /// <summary>Every shape keeps its own size.</summary>
    public Dictionary<string, double> Sizes { get; set; } = [];

    public double SizeOf(PointerShape s) => Math.Clamp(Sizes.GetValueOrDefault(s.ToString(), Pointers.UsualSize(s)), Pointers.Sizes[0], Pointers.Sizes[^1]);
    public PointerLook With(PointerShape s, Rim? rim = null) => new() { Shape = s, Color = Color, Rim = rim ?? Rim };
}

public static class Pointers
{
    public static readonly double[] Sizes = [3, 4, 5, 6, 7, 8, 9, 10, 12, 14, 16, 18, 20, 22, 24, 28, 32, 36, 40, 48, 56, 64];
    public static double UsualSize(PointerShape s) => s switch { PointerShape.Dot => 8, PointerShape.Ring => 14, PointerShape.Rhombus => 10, _ => 18 };

    private readonly record struct Key(PointerShape Shape, double Size, Color Color, Rim Rim, Color Paper, Color Ink, double InkWidth, bool Marker, bool Follows, bool Writing);
    private static readonly Dictionary<Key, Drawing> _made = [];
    /// <summary>
    /// The size that goes with a pen. A dot, a ring and the diamond of the rhombus are as thick as the ink,
    /// a cross reaches a little past it, and the ring of the target goes around it. Thin pens get a size that can still be seen.
    /// </summary>
    internal static double SizeFor(PointerShape s, double ink) => s switch
    { PointerShape.Rhombus => Math.Max(7, ink / 0.66), PointerShape.Cross => Math.Max(10, ink + 6), PointerShape.Target => ink + 14, _ => ink };

    /// <summary>The pointer for writing with a pen, with the point it points at in 0, 0.</summary>
    public static Drawing ForDrawing(PointerLook look, PenPreset pen, double zoom, Paper paper, bool writing = false)
    {
        var ink = Item.ParseColor(pen.Color);
        // Without an own colour, the ring of the target is neutral (its dot always shows the ink) and the rhombus is white, as Windows draws it.
        var color = look.Color != "" ? Item.ParseColor(look.Color) : look.Shape switch
        { PointerShape.Target => Item.ParseColor(paper.IsDark ? "#ECEDEA" : "#4A4E45"), PointerShape.Rhombus => Colors.White, _ => ink };
        double thick = Math.Max(3.2, pen.Width * zoom);
        return Get(new(look.Shape, look.InkSize ? SizeFor(look.Shape, thick) : look.SizeOf(look.Shape), color, look.Rim ?? Rim.None, Item.ParseColor(paper.Color), ink, thick, pen.Highlighter, look.InkSize, writing));
    }

    /// <summary>The pointer for selecting.</summary>
    public static Drawing ForSelecting(PointerLook look, Paper paper)
    {
        var color = Item.ParseColor(look.Color != "" ? look.Color : paper.Ink);
        return Get(new(look.Shape, look.SizeOf(look.Shape), color, look.Rim ?? Rim.None, Item.ParseColor(paper.Color), color, 0, false, false, false));
    }

    private static Drawing Get(Key k)
    {
        if (_made.TryGetValue(k, out var known)) return known;
        if (_made.Count > 60) _made.Clear();
        return _made[k] = Make(k);
    }

    private static Drawing Make(Key k)
    {
        var all = new DrawingGroup(); using var dc = all.Open();
        double r = k.Size / 2, line = Math.Clamp(k.Size / 9, 1.4, 4);
        Geometry Nib()
        {
            double w = k.InkWidth / 2;
            return k.Marker ? new RectangleGeometry(new Rect(-Math.Max(1, w * 0.35), -w, Math.Max(2, w * 0.7), w * 2)) : new EllipseGeometry(new Point(), w, w);
        }
        static Geometry Outline(Geometry g, double width) => g.GetWidenedPathGeometry(new Pen(Brushes.Black, width), 0.02, ToleranceType.Absolute);
        void Paint(Geometry g, Color c) => Rims.Paint(dc, g, c, k.Rim, k.Paper, true);
        static Geometry Placed(Geometry g, double x, double y, double scale)
        {
            var m = Matrix.Identity; m.Translate(-x, -y); m.Scale(scale, scale);
            var c = g.Clone(); c.Transform = new MatrixTransform(m); return c;
        }
        switch (k.Shape)
        {
            case PointerShape.Dot: Paint(k.Follows ? Nib() : new EllipseGeometry(new Point(), r, r), k.Color); break;
            case PointerShape.Ring: Paint(Outline(k.Follows ? Nib() : new EllipseGeometry(new Point(), r - line / 2, r - line / 2), k.Follows ? 1.4 : line), k.Color); break;
            case PointerShape.Cross:
                Paint(Geometry.Combine(new RectangleGeometry(new Rect(-r, -line / 2, r * 2, line)), new RectangleGeometry(new Rect(-line / 2, -r, line, r * 2)), GeometryCombineMode.Union, null), k.Color);
                break;
            case PointerShape.Target:
                Rims.Paint(dc, Nib(), k.Ink, Rim.None, k.Paper, true);
                // While writing only the ink matters. On a tablet without a screen, the ring makes the hovering pen easy to find.
                if (!k.Writing && !k.Marker) { double around = Math.Max(r, k.InkWidth / 2 + 3); Paint(Outline(new EllipseGeometry(new Point(), around, around), 1.3), k.Color); }
                else if (k.Marker) Paint(Outline(Nib(), 1.2), k.Color);
                break;
            case PointerShape.Rhombus:
                // White inside and black outside can be seen on everything. Only a dark one needs the hair of light around it.
                double s = k.Size / 10; var black = Placed(RhombusEdge, 0, 0, s);
                if (k.Rim == Rim.None && Paper.Brightness(k.Color) > 0.45) dc.DrawGeometry(NoteCanvas.Frozen("#0A0A0A"), null, black); else Paint(black, Item.ParseColor("#0A0A0A"));
                // Bright in the middle and fading towards the points.
                var core = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute, Center = new(), GradientOrigin = new(), RadiusX = 2.7 * s, RadiusY = 2.7 * s };
                core.GradientStops.Add(new(k.Color, 0)); core.GradientStops.Add(new(k.Color, 0.45)); core.GradientStops.Add(new(Color.FromArgb(70, k.Color.R, k.Color.G, k.Color.B), 1));
                dc.DrawGeometry(core, null, Placed(RhombusCore, 0, 0, s));
                var faint = new SolidColorBrush(Color.FromArgb(90, k.Color.R, k.Color.G, k.Color.B));
                foreach (var v in new Vector[] { new(4, 0), new(-4, 0), new(0, 4), new(0, -4) }) dc.DrawEllipse(faint, null, new Point() + v * s, 0.5 * s, 0.5 * s);
                break;
            default: Paint(Placed(Slim, 0, 0, k.Size / 16), k.Color); break;
        }
        dc.Close(); all.Freeze(); return all;
    }
    /// <summary>The pointer Windows and OneNote show for a pen: a diamond, 10 wide, with a short point on every side.</summary>
    private static readonly Geometry RhombusEdge = Geometry.Parse("M-1,-5 H1 V-3.3 L3.3,-1 H5 V1 H3.3 L1,3.3 V5 H-1 V3.3 L-3.3,1 H-5 V-1 H-3.3 L-1,-3.3 Z"),
        RhombusCore = Geometry.Parse("M0,-2.7 Q0.8,-0.8 2.7,0 Q0.8,0.8 0,2.7 Q-0.8,0.8 -2.7,0 Q-0.8,-0.8 0,-2.7 Z");
    private static readonly Geometry Slim = Geometry.Parse("M0.3,1.5 Q-0.4,-0.4 1.5,0.3 L15,5.4 Q16.4,6 15,6.7 L9.6,8.8 Q9,9 8.8,9.6 L6.7,15 Q6,16.4 5.4,15 Z");

    // ---- for the mouse: a real Windows pointer, which moves without any delay ---------------------------------

    private static readonly Dictionary<(Drawing, double), Cursor> _cursors = [];
    /// <summary>The pointer as a Windows one. <paramref name="dpi"/> is 1 at 100%.</summary>
    public static Cursor ToCursor(Drawing d, double dpi)
    {
        if (_cursors.TryGetValue((d, dpi), out var known)) return known;
        if (_cursors.Count > 12) _cursors.Clear();
        Cursor made;
        try { made = new Cursor(new MemoryStream(CursorFile(d, dpi))); } catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { made = Cursors.Arrow; }
        return _cursors[(d, dpi)] = made;
    }

    /// <summary>A .cur file with one picture in it, with transparency.</summary>
    internal static byte[] CursorFile(Drawing d, double dpi)
    {
        var b = d.Bounds;
        int left = (int)Math.Ceiling(Math.Max(0, -b.Left) * dpi) + 1, top = (int)Math.Ceiling(Math.Max(0, -b.Top) * dpi) + 1;
        int w = Math.Min(255, left + (int)Math.Ceiling(Math.Max(1, b.Right) * dpi) + 1), h = Math.Min(255, top + (int)Math.Ceiling(Math.Max(1, b.Bottom) * dpi) + 1);
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen()) { dc.PushTransform(new TranslateTransform(left, top)); dc.PushTransform(new ScaleTransform(dpi, dpi)); dc.DrawDrawing(d); }
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32); bmp.Render(v);
        var px = new byte[w * h * 4]; new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0).CopyPixels(px, w * 4, 0);
        int mask = (w + 31) / 32 * 4;
        var file = new MemoryStream(); using var o = new BinaryWriter(file);
        o.Write((short)0); o.Write((short)2); o.Write((short)1);
        o.Write((byte)w); o.Write((byte)h); o.Write((short)0); o.Write((short)left); o.Write((short)top); o.Write(40 + px.Length + mask * h); o.Write(22);
        o.Write(40); o.Write(w); o.Write(h * 2); o.Write((short)1); o.Write((short)32); o.Write(0); o.Write(px.Length + mask * h); o.Write(0L); o.Write(0L);
        // Pictures in this format start with the lowest row.
        for (int y = h - 1; y >= 0; y--) o.Write(px, y * w * 4, w * 4);
        o.Write(new byte[mask * h]);
        o.Flush(); return file.ToArray();
    }
}

/// <summary>A pointer on a piece of the page, for the menus.</summary>
public sealed class PointerPicture(Func<Paper> paper, Func<Drawing> pointer, Action<DrawingContext, Size>? behind = null) : FrameworkElement
{
    /// <summary>Where the pointer is. Null puts its picture in the middle.</summary>
    public Point? At { get; init; }
    protected override void OnRender(DrawingContext dc)
    {
        var all = new Rect(RenderSize); if (all.Width < 2 || all.Height < 2) return;
        dc.PushClip(new RectangleGeometry(all, 6, 6));
        dc.DrawRectangle(NoteCanvas.Frozen(paper().Color), null, all); behind?.Invoke(dc, RenderSize);
        var d = pointer(); var b = d.Bounds;
        double k = At == null ? Math.Min(1, Math.Min((all.Width - 4) / b.Width, (all.Height - 4) / b.Height)) : 1;
        var to = At ?? new Point(all.Width / 2 - (b.X + b.Width / 2) * k, all.Height / 2 - (b.Y + b.Height / 2) * k);
        dc.PushTransform(new TranslateTransform(to.X, to.Y)); dc.PushTransform(new ScaleTransform(k, k)); dc.DrawDrawing(d);
    }
}
