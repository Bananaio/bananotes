using System.Collections.Concurrent;
using System.IO;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BanaNotes;

/// <summary>
/// A picture with a pattern that is used like a colour, repeated in all directions. Whatever has one also has a plain colour, the average
/// of the picture. That one decides what can be read on it, and it is used wherever a picture can't be, such as in OneNote.
/// </summary>
public sealed record Texture
{
    /// <summary>File name inside the library's assets folder.</summary>
    public string File { get; init; } = "";
    /// <summary>Width of the pattern before it repeats, in page units.</summary>
    public double Size { get; init; } = 200;
    /// <summary>Where on the page the pattern starts, so it moves along with what it is on.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double X { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double Y { get; init; }
    /// <summary>1 shows all of the picture, less lets the plain colour through. Only for pages.</summary>
    public double Strength { get; init; } = 1;

    public Texture? Mended() => File is null or "" || !double.IsFinite(X) || !double.IsFinite(Y) ? null
        : this with { Size = double.IsFinite(Size) && Size >= 1 ? Math.Min(Size, 20000) : 200, Strength = double.IsFinite(Strength) ? Math.Clamp(Strength, 0, 1) : 1 };
    public Texture Move(Vector v) => this with { X = Math.Round(X + v.X, 2), Y = Math.Round(Y + v.Y, 2) };
    public Texture Scale(Point a, double f) => this with { X = Math.Round(a.X + (X - a.X) * f, 2), Y = Math.Round(a.Y + (Y - a.Y) * f, 2), Size = Math.Max(1, Math.Round(Size * f, 2)) };
}

/// <summary>A texture in the list to choose from.</summary>
public sealed class SavedTexture
{
    public string File { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>The average colour.</summary>
    public string Color { get; set; } = "#808080";
}

public static class Textures
{
    /// <summary>A picture ready to be repeated. When its edges don't meet, its mirror images are added around it, so there is never a seam.</summary>
    public sealed class Tile
    {
        /// <summary>The picture in this size, and then smaller and smaller, since shrinking it in one big step would make it flicker.</summary>
        public required BitmapSource[] Sizes { get; init; }
        public required bool Mirrored { get; init; }
        /// <summary>Height compared with the width.</summary>
        public double Ratio => (double)Sizes[0].PixelHeight / Sizes[0].PixelWidth;
        /// <summary>The smallest one that is still sharp when the pattern is this many pixels wide.</summary>
        public BitmapSource For(double pixels) => Sizes.LastOrDefault(s => s.PixelWidth >= pixels * (Mirrored ? 2 : 1)) ?? Sizes[0];
        /// <summary>The area one picture covers.</summary>
        public Rect Place(Texture t) { double w = t.Size * (Mirrored ? 2 : 1); return new(t.X, t.Y, w, Math.Max(0.01, w * Ratio)); }
    }

    private const int Largest = 1024;
    private static readonly ConcurrentDictionary<string, Tile?> _tiles = new();
    private static readonly ConcurrentDictionary<(Texture, double), Brush> _brushes = new();
    /// <summary>Where the pictures are. Names stand for the content, so one list is enough for all notes.</summary>
    public static string Folder { get; set; } = "";

    /// <summary>Null when the picture is missing or damaged. Then the plain colour is used.</summary>
    public static Tile? Find(string file)
    {
        if (_tiles.TryGetValue(file, out var known)) return known;
        var path = Path.Combine(Folder, Path.GetFileName(file)); if (!System.IO.File.Exists(path)) return null;
        try { return _tiles[file] = Make(Pictures.Load(path, Largest)); }
        catch (Exception e) when (e is IOException or NotSupportedException or FileFormatException or UnauthorizedAccessException or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException) { return e is IOException ? null : _tiles[file] = null; }
    }

    /// <param name="scale">How many pixels a page unit gets where this is drawn.</param>
    public static Brush Brush(string color, Texture? t, double scale = 2)
    {
        if (t == null || Find(t.File) is not { } tile) return NoteCanvas.Frozen(color);
        var picture = tile.For(t.Size * scale); var key = (t, (double)picture.PixelWidth);
        if (_brushes.TryGetValue(key, out var known)) return known;
        var b = new ImageBrush(picture) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = tile.Place(t), Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(b, BitmapScalingMode.HighQuality); b.Freeze();
        if (_brushes.Count > 400) _brushes.Clear();
        return _brushes[key] = b;
    }

    /// <summary>The pattern small enough to recognise it on a button.</summary>
    public static Brush Chip(string color, Texture? t, double size = 44) => Brush(color, t == null ? null : new Texture { File = t.File, Size = size }, 2);

    /// <summary>The colour that stands for a brush.</summary>
    public static Color ColorOf(Brush? b, Color otherwise) => b is SolidColorBrush s ? s.Color : b is ImageBrush { ImageSource: BitmapSource p } ? _averages.GetValue(p, p => new(Average(p))).Color : otherwise;
    private sealed class Mean(Color c) { public Color Color = c; }
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BitmapSource, Mean> _averages = new();

    /// <summary>Makes any picture a texture: at most 1024 pixels wide, without see-through parts, and stored with the notes.</summary>
    public static SavedTexture Add(Library library, string path)
    {
        var b = Pictures.Load(path, Largest); int w = b.PixelWidth, h = b.PixelHeight; var px = Pixels(b); bool clear = false;
        // See-through parts become white, like paper.
        for (int i = 0; i < px.Length; i += 4)
        {
            int rest = 255 - px[i + 3]; if (rest == 0) continue;
            clear = true; for (int k = 0; k < 3; k++) px[i + k] = (byte)Math.Min(255, px[i + k] + rest); px[i + 3] = 255;
        }
        var ext = Path.GetExtension(path).ToLowerInvariant(); bool photo = ext is ".jpg" or ".jpeg"; byte[] data;
        var flat = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, px, w * 4); flat.Freeze();
        if (photo && !clear)
        {
            var enc = new JpegBitmapEncoder { QualityLevel = 92 }; enc.Frames.Add(BitmapFrame.Create(flat)); using var ms = new MemoryStream(); enc.Save(ms); data = ms.ToArray();
        }
        else data = Pictures.ToPng(flat);
        var file = library.AddAsset(data, photo && !clear ? ".jpg" : ".png"); _tiles.TryRemove(file, out _);
        var c = Average(flat);
        return new SavedTexture { File = file, Name = Path.GetFileNameWithoutExtension(path), Color = $"#{c.R:X2}{c.G:X2}{c.B:X2}" };
    }

    private static byte[] Pixels(BitmapSource b)
    {
        if (b.Format != PixelFormats.Pbgra32) b = new FormatConvertedBitmap(b, PixelFormats.Pbgra32, null, 0);
        var px = new byte[b.PixelWidth * 4 * b.PixelHeight]; b.CopyPixels(px, b.PixelWidth * 4, 0); return px;
    }

    private static Color Average(BitmapSource b)
    {
        var px = Pixels(b); long r = 0, g = 0, bl = 0; int n = px.Length / 4;
        for (int i = 0; i < px.Length; i += 4) { bl += px[i]; g += px[i + 1]; r += px[i + 2]; }
        return Color.FromRgb((byte)(r / n), (byte)(g / n), (byte)(bl / n));
    }

    private static Tile Make(BitmapSource b)
    {
        bool mirror = !Seamless(Pixels(b), b.PixelWidth, b.PixelHeight); if (mirror) b = Mirror(b);
        var sizes = new List<BitmapSource> { b };
        while (sizes[^1].PixelWidth >= 32 && sizes[^1].PixelHeight >= 32) sizes.Add(Half(sizes[^1]));
        return new Tile { Sizes = [.. sizes], Mirrored = mirror };
    }

    /// <summary>True when the left edge continues the right one and the top the bottom, compared with how much neighbours inside the picture differ.</summary>
    internal static bool Seamless(byte[] px, int w, int h)
    {
        if (w < 4 || h < 4) return true;
        double Columns(int a, int b) { long d = 0; for (int y = 0; y < h; y++) for (int k = 0; k < 3; k++) d += Math.Abs(px[(y * w + a) * 4 + k] - px[(y * w + b) * 4 + k]); return d / (h * 3.0); }
        double Rows(int a, int b) { long d = 0; for (int x = 0; x < w; x++) for (int k = 0; k < 3; k++) d += Math.Abs(px[(a * w + x) * 4 + k] - px[(b * w + x) * 4 + k]); return d / (w * 3.0); }
        // The largest step inside counts, because patterns often have hard edges that meet at the border as well.
        double across = Enumerable.Range(0, w - 1).Max(x => Columns(x, x + 1)), down = Enumerable.Range(0, h - 1).Max(y => Rows(y, y + 1));
        return Columns(w - 1, 0) <= across * 1.15 + 2 && Rows(h - 1, 0) <= down * 1.15 + 2;
    }

    private static BitmapSource Mirror(BitmapSource b)
    {
        int w = b.PixelWidth, h = b.PixelHeight; var px = Pixels(b); var to = new byte[w * h * 16];
        for (int y = 0; y < h * 2; y++)
            for (int x = 0; x < w * 2; x++) { int from = ((y < h ? y : 2 * h - 1 - y) * w + (x < w ? x : 2 * w - 1 - x)) * 4, at = (y * w * 2 + x) * 4; for (int k = 0; k < 4; k++) to[at + k] = px[from + k]; }
        var m = BitmapSource.Create(w * 2, h * 2, 96, 96, PixelFormats.Pbgra32, null, to, w * 8); m.Freeze(); return m;
    }

    private static BitmapSource Half(BitmapSource b)
    {
        int w = b.PixelWidth, h = b.PixelHeight, nw = w / 2, nh = h / 2; var px = Pixels(b); var to = new byte[nw * nh * 4];
        for (int y = 0; y < nh; y++)
            for (int x = 0; x < nw; x++)
                for (int k = 0; k < 4; k++) { int at = (y * 2 * w + x * 2) * 4 + k; to[(y * nw + x) * 4 + k] = (byte)((px[at] + px[at + 4] + px[at + w * 4] + px[at + w * 4 + 4] + 2) / 4); }
        var s = BitmapSource.Create(nw, nh, 96, 96, PixelFormats.Pbgra32, null, to, nw * 4); s.Freeze(); return s;
    }
}
