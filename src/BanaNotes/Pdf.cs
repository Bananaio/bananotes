using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BanaNotes;

/// <summary>The PDFium functions the app uses.</summary>
internal static partial class Fpdf
{
    private const string Dll = "pdfium";
    [StructLayout(LayoutKind.Sequential)] public struct Matrix { public float A, B, C, D, E, F; }
    [StructLayout(LayoutKind.Sequential)] public struct SizeF { public float W, H; }
    [StructLayout(LayoutKind.Sequential)] public struct FileWrite { public int Version; public IntPtr WriteBlock; }
    [StructLayout(LayoutKind.Sequential)] public struct FileAccess { public uint Length; public IntPtr GetBlock; public IntPtr Param; }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int WriteBlock(IntPtr self, IntPtr data, uint size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int GetBlock(IntPtr param, uint pos, IntPtr buf, uint size);

    [LibraryImport(Dll)] public static partial void FPDF_InitLibrary();
    [LibraryImport(Dll)] public static partial IntPtr FPDF_LoadMemDocument64(IntPtr data, nuint size, IntPtr password);
    [LibraryImport(Dll)] public static partial uint FPDF_GetLastError();
    [LibraryImport(Dll)] public static partial void FPDF_CloseDocument(IntPtr doc);
    [LibraryImport(Dll)] public static partial int FPDF_GetPageCount(IntPtr doc);
    [LibraryImport(Dll)] public static partial int FPDF_GetPageSizeByIndexF(IntPtr doc, int index, out SizeF size);
    [LibraryImport(Dll)] public static partial IntPtr FPDF_LoadPage(IntPtr doc, int index);
    [LibraryImport(Dll)] public static partial void FPDF_ClosePage(IntPtr page);
    [LibraryImport(Dll)] public static partial IntPtr FPDFBitmap_CreateEx(int w, int h, int format, IntPtr scan0, int stride);
    [LibraryImport(Dll)] public static partial int FPDFBitmap_FillRect(IntPtr bmp, int l, int t, int w, int h, uint color);
    [LibraryImport(Dll)] public static partial void FPDFBitmap_Destroy(IntPtr bmp);
    [LibraryImport(Dll)] public static partial void FPDF_RenderPageBitmap(IntPtr bmp, IntPtr page, int x, int y, int w, int h, int rotate, int flags);
    [LibraryImport(Dll)] public static partial int FPDF_DeviceToPage(IntPtr page, int x, int y, int w, int h, int rotate, int dx, int dy, out double px, out double py);
    [LibraryImport(Dll)] public static partial int FPDF_PageToDevice(IntPtr page, int x, int y, int w, int h, int rotate, double px, double py, out int dx, out int dy);

    [LibraryImport(Dll)] public static partial IntPtr FPDFText_LoadPage(IntPtr page);
    [LibraryImport(Dll)] public static partial void FPDFText_ClosePage(IntPtr text);
    [LibraryImport(Dll)] public static partial int FPDFText_CountChars(IntPtr text);
    [LibraryImport(Dll)] public static unsafe partial int FPDFText_GetText(IntPtr text, int start, int count, char* buffer);
    [LibraryImport(Dll)] public static unsafe partial int FPDFText_GetBoundedText(IntPtr text, double l, double t, double r, double b, char* buffer, int length);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf16)] public static partial IntPtr FPDFText_FindStart(IntPtr text, string what, uint flags, int start);
    [LibraryImport(Dll)] public static partial int FPDFText_FindNext(IntPtr find);
    [LibraryImport(Dll)] public static partial int FPDFText_GetSchResultIndex(IntPtr find);
    [LibraryImport(Dll)] public static partial int FPDFText_GetSchCount(IntPtr find);
    [LibraryImport(Dll)] public static partial void FPDFText_FindClose(IntPtr find);
    [StructLayout(LayoutKind.Sequential)] public struct RectF { public float L, T, R, B; }
    [LibraryImport(Dll)] public static partial uint FPDFText_GetUnicode(IntPtr text, int index);
    [LibraryImport(Dll)] public static partial int FPDFText_GetLooseCharBox(IntPtr text, int index, out RectF box);
    [LibraryImport(Dll)] public static partial int FPDFText_CountRects(IntPtr text, int start, int count);
    [LibraryImport(Dll)] public static partial int FPDFText_GetRect(IntPtr text, int index, out double l, out double t, out double r, out double b);

    [LibraryImport(Dll)] public static partial IntPtr FPDF_CreateNewDocument();
    [LibraryImport(Dll)] public static partial IntPtr FPDFPage_New(IntPtr doc, int index, double w, double h);
    [LibraryImport(Dll)] public static partial void FPDFPage_InsertObject(IntPtr page, IntPtr obj);
    [LibraryImport(Dll)] public static partial int FPDFPage_GenerateContent(IntPtr page);
    [LibraryImport(Dll)] public static partial void FPDFPage_SetCropBox(IntPtr page, float l, float b, float r, float t);
    [LibraryImport(Dll)] public static partial IntPtr FPDF_CreateClipPath(float l, float b, float r, float t);
    [LibraryImport(Dll)] public static partial void FPDF_DestroyClipPath(IntPtr clip);
    [LibraryImport(Dll)] public static partial void FPDFPage_InsertClipPath(IntPtr page, IntPtr clip);
    [LibraryImport(Dll)] public static partial IntPtr FPDF_NewXObjectFromPage(IntPtr dest, IntPtr src, int index);
    [LibraryImport(Dll)] public static partial void FPDF_CloseXObject(IntPtr x);
    [LibraryImport(Dll)] public static partial IntPtr FPDF_NewFormObjectFromXObject(IntPtr x);
    [LibraryImport(Dll)] public static partial void FPDFPageObj_Transform(IntPtr obj, double a, double b, double c, double d, double e, double f);
    [LibraryImport(Dll)] public static partial IntPtr FPDFPageObj_CreateNewPath(float x, float y);
    [LibraryImport(Dll)] public static partial int FPDFPath_MoveTo(IntPtr path, float x, float y);
    [LibraryImport(Dll)] public static partial int FPDFPath_LineTo(IntPtr path, float x, float y);
    [LibraryImport(Dll)] public static partial int FPDFPath_Close(IntPtr path);
    [LibraryImport(Dll)] public static partial int FPDFPath_SetDrawMode(IntPtr path, int fill, int stroke);
    [LibraryImport(Dll)] public static partial int FPDFPageObj_SetFillColor(IntPtr obj, uint r, uint g, uint b, uint a);
    [LibraryImport(Dll)] public static partial int FPDFPageObj_SetStrokeColor(IntPtr obj, uint r, uint g, uint b, uint a);
    [LibraryImport(Dll)] public static partial int FPDFPageObj_SetStrokeWidth(IntPtr obj, float w);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] public static partial void FPDFPageObj_SetBlendMode(IntPtr obj, string mode);
    [LibraryImport(Dll)] public static partial IntPtr FPDFPageObj_NewImageObj(IntPtr doc);
    [LibraryImport(Dll)] public static partial int FPDFImageObj_SetBitmap(IntPtr pages, int count, IntPtr obj, IntPtr bitmap);
    [LibraryImport(Dll)] public static partial int FPDFImageObj_LoadJpegFileInline(IntPtr pages, int count, IntPtr obj, ref FileAccess file);
    [LibraryImport(Dll)] public static partial int FPDF_SaveAsCopy(IntPtr doc, ref FileWrite writer, uint flags);
}

/// <summary>Reading PDFs. PDFium allows one caller at a time, so everything goes through one lock.</summary>
public static class Pdf
{
    /// <summary>Page units (96 per inch) per PDF point (72 per inch).</summary>
    public const double Unit = 96.0 / 72.0;
    internal static readonly object Gate = new();
    private const int Big = 20000;

    private sealed class Doc { public IntPtr Handle, Memory; public long Used; }
    private static readonly Dictionary<string, Doc> Open = new(StringComparer.OrdinalIgnoreCase);
    private static bool _ready;
    private static long _clock;

    internal static void Init()
    {
        if (_ready) return;
        Fpdf.FPDF_InitLibrary(); _ready = true;
    }

    /// <summary>Call while holding <see cref="Gate"/>.</summary>
    internal static IntPtr Load(string path)
    {
        Init();
        if (Open.TryGetValue(path, out var d)) { d.Used = ++_clock; return d.Handle; }
        if (Open.Count >= 8)
        {
            var oldest = Open.MinBy(o => o.Value.Used);
            Fpdf.FPDF_CloseDocument(oldest.Value.Handle); Marshal.FreeHGlobal(oldest.Value.Memory);
            Open.Remove(oldest.Key);
        }
        var bytes = File.ReadAllBytes(path);
        var mem = Marshal.AllocHGlobal(Math.Max(1, bytes.Length));
        Marshal.Copy(bytes, 0, mem, bytes.Length);
        var h = Fpdf.FPDF_LoadMemDocument64(mem, (nuint)bytes.Length, 0);
        if (h == 0)
        {
            Marshal.FreeHGlobal(mem);
            throw new InvalidDataException(Fpdf.FPDF_GetLastError() == 4
                ? "This PDF is locked with a password. Save an unlocked copy first, then insert that."
                : "This file is damaged or isn't a PDF.");
        }
        Open[path] = new Doc { Handle = h, Memory = mem, Used = ++_clock };
        return h;
    }

    /// <summary>Frees a file that is about to be deleted or replaced.</summary>
    internal static void Forget(string path)
    {
        lock (Gate) if (Open.Remove(path, out var d)) { Fpdf.FPDF_CloseDocument(d.Handle); Marshal.FreeHGlobal(d.Memory); }
    }

    private static T WithPage<T>(string path, int page, Func<IntPtr, T> use)
    {
        lock (Gate)
        {
            var p = Fpdf.FPDF_LoadPage(Load(path), page);
            if (p == 0) throw new InvalidDataException("This PDF page can't be read.");
            try { return use(p); } finally { Fpdf.FPDF_ClosePage(p); }
        }
    }

    /// <summary>Sizes of all pages, in page units.</summary>
    public static List<Size> PageSizes(string path)
    {
        lock (Gate)
        {
            var doc = Load(path);
            var list = new List<Size>();
            for (int i = 0, n = Fpdf.FPDF_GetPageCount(doc); i < n; i++)
                list.Add(Fpdf.FPDF_GetPageSizeByIndexF(doc, i, out var s) != 0 && s.W > 0 && s.H > 0
                    ? new Size(s.W * Unit, s.H * Unit) : new Size(794, 1123));
            return list;
        }
    }

    /// <summary>Draws part of a page. <paramref name="part"/> is in fractions of the page; fullW and fullH are the pixel size of the whole page.</summary>
    public static BitmapSource Render(string path, int page, Rect part, double fullW, double fullH) => WithPage(path, page, p =>
    {
        int fw = Math.Max(1, (int)Math.Round(fullW)), fh = Math.Max(1, (int)Math.Round(fullH));
        int x = (int)Math.Round(part.X * fw), y = (int)Math.Round(part.Y * fh);
        int w = Math.Max(1, (int)Math.Round(part.Right * fw) - x), h = Math.Max(1, (int)Math.Round(part.Bottom * fh) - y);
        int stride = w * 4;
        var mem = Marshal.AllocHGlobal((nint)stride * h);
        try
        {
            var bmp = Fpdf.FPDFBitmap_CreateEx(w, h, 3, mem, stride);
            Fpdf.FPDFBitmap_FillRect(bmp, 0, 0, w, h, 0xFFFFFFFF);
            Fpdf.FPDF_RenderPageBitmap(bmp, p, -x, -y, fw, fh, 0, 1);
            Fpdf.FPDFBitmap_Destroy(bmp);
            var b = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, mem, stride * h, stride);
            b.Freeze();
            return b;
        }
        finally { Marshal.FreeHGlobal(mem); }
    });

    /// <summary>The text of a page, or of the given part of it.</summary>
    public static unsafe string Text(string path, int page, Rect? part) => WithPage(path, page, p =>
    {
        var t = Fpdf.FPDFText_LoadPage(p);
        if (t == 0) return "";
        try
        {
            if (part is { } r)
            {
                var (l, top, right, b) = ToPage(p, r);
                int n = Fpdf.FPDFText_GetBoundedText(t, l, top, right, b, null, 0);
                if (n <= 0) return "";
                var buf = new char[n + 1];
                fixed (char* c = buf) n = Fpdf.FPDFText_GetBoundedText(t, l, top, right, b, c, n);
                return Clean(new string(buf, 0, Math.Min(n, buf.Length)));
            }
            int count = Fpdf.FPDFText_CountChars(t);
            if (count <= 0) return "";
            var all = new char[count + 1];
            fixed (char* c = all) count = Fpdf.FPDFText_GetText(t, 0, count, c);
            return Clean(new string(all, 0, Math.Max(0, Math.Min(count, all.Length))));
        }
        finally { Fpdf.FPDFText_ClosePage(t); }
    });

    internal static string Clean(string s)
    {
        // U+0002 and U+FFFE mark a word split across two lines.
        var b = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c is '\u0002' or '\uFFFE')
            {
                while (i + 1 < s.Length && s[i + 1] is '\r' or '\n') i++;
                continue;
            }
            if (c != '\0') b.Append(c);
        }
        return b.ToString().Trim();
    }

    /// <summary>Every character of a page with its place, for selecting text with the mouse.</summary>
    public static PdfText Letters(string path, int page) => WithPage(path, page, p =>
    {
        var t = Fpdf.FPDFText_LoadPage(p);
        if (t == 0) return new PdfText([], []);
        int n = Math.Max(0, Fpdf.FPDFText_CountChars(t));
        var chars = new string[n]; var boxes = new Rect[n];
        for (int i = 0; i < n; i++)
        {
            uint u = Fpdf.FPDFText_GetUnicode(t, i);
            chars[i] = u is 0 or > 0x10FFFF or (>= 0xD800 and < 0xE000) ? "" : char.ConvertFromUtf32((int)u);
            boxes[i] = Rect.Empty;
            if (u is 13 or 10 || Fpdf.FPDFText_GetLooseCharBox(t, i, out var b) == 0) continue;
            Fpdf.FPDF_PageToDevice(p, 0, 0, Big, Big, 0, b.L, b.T, out int x1, out int y1);
            Fpdf.FPDF_PageToDevice(p, 0, 0, Big, Big, 0, b.R, b.B, out int x2, out int y2);
            if (x1 != x2 && y1 != y2) boxes[i] = new Rect(new Point((double)x1 / Big, (double)y1 / Big), new Point((double)x2 / Big, (double)y2 / Big));
        }
        Fpdf.FPDFText_ClosePage(t);
        return new PdfText(chars, boxes);
    });

    /// <summary>Where a word appears on a page, in fractions of the page.</summary>
    public static List<Rect> Find(string path, int page, string query) => WithPage(path, page, p =>
    {
        var found = new List<Rect>();
        var t = Fpdf.FPDFText_LoadPage(p);
        if (t == 0) return found;
        var f = Fpdf.FPDFText_FindStart(t, query, 0, 0);
        while (f != 0 && found.Count < 200 && Fpdf.FPDFText_FindNext(f) != 0)
        {
            int n = Fpdf.FPDFText_CountRects(t, Fpdf.FPDFText_GetSchResultIndex(f), Fpdf.FPDFText_GetSchCount(f));
            for (int i = 0; i < n; i++)
            {
                Fpdf.FPDFText_GetRect(t, i, out var l, out var top, out var r, out var b);
                Fpdf.FPDF_PageToDevice(p, 0, 0, Big, Big, 0, l, top, out int x1, out int y1);
                Fpdf.FPDF_PageToDevice(p, 0, 0, Big, Big, 0, r, b, out int x2, out int y2);
                found.Add(new Rect(new Point((double)x1 / Big, (double)y1 / Big), new Point((double)x2 / Big, (double)y2 / Big)));
            }
        }
        if (f != 0) Fpdf.FPDFText_FindClose(f);
        Fpdf.FPDFText_ClosePage(t);
        return found;
    });

    /// <summary>Converts a part of the page (fractions, from the top left) to PDF coordinates.</summary>
    internal static (double l, double t, double r, double b) ToPage(IntPtr p, Rect part)
    {
        Fpdf.FPDF_DeviceToPage(p, 0, 0, Big, Big, 0, (int)Math.Round(part.Left * Big), (int)Math.Round(part.Top * Big), out var x1, out var y1);
        Fpdf.FPDF_DeviceToPage(p, 0, 0, Big, Big, 0, (int)Math.Round(part.Right * Big), (int)Math.Round(part.Bottom * Big), out var x2, out var y2);
        return (Math.Min(x1, x2), Math.Max(y1, y2), Math.Max(x1, x2), Math.Min(y1, y2));
    }
}

/// <summary>The characters of one PDF page. Places are fractions of the page; line breaks have none.</summary>
public sealed class PdfText(string[] chars, Rect[] boxes)
{
    public int Count => chars.Length;

    /// <summary>The character at a point, or -1. The gaps between letters and just around a line count as well.</summary>
    public int At(Point p, double slackX, double slackY)
    {
        for (int i = 0; i < boxes.Length; i++)
        {
            var b = boxes[i]; if (b.IsEmpty) continue;
            if (p.X >= b.Left - slackX && p.X <= b.Right + slackX && p.Y >= b.Top - slackY && p.Y <= b.Bottom + slackY) return i;
        }
        return -1;
    }

    /// <summary>The gap between characters closest to a point: 0 is before the first one. Only looks inside <paramref name="within"/>.</summary>
    public int Gap(Point p, Rect within, double aspect)
    {
        int best = 0; double least = double.MaxValue;
        for (int i = 0; i < boxes.Length; i++)
        {
            var b = boxes[i]; if (b.IsEmpty || !within.IntersectsWith(b)) continue;
            double dx = Math.Max(0, Math.Max(b.Left - p.X, p.X - b.Right)), dy = Math.Max(0, Math.Max(b.Top - p.Y, p.Y - b.Bottom)) * aspect;
            // The right line matters more than the nearest letter.
            double d = dx * dx + 100 * dy * dy;
            if (d < least) { least = d; best = p.X > b.Left + b.Width / 2 ? i + 1 : i; }
        }
        return best;
    }

    public (int from, int to) Word(int i)
    {
        bool In(int k) => k >= 0 && k < chars.Length && chars[k].Length > 0 && (char.IsLetterOrDigit(chars[k], 0) || chars[k] is "'" or "\u2019" or "_");
        if (!In(i)) return (i, Math.Min(i + 1, Count));
        int a = i, b = i; while (In(a - 1)) a--; while (In(b + 1)) b++;
        return (a, b + 1);
    }

    public string Text(int from, int to) => Pdf.Clean(string.Concat(chars[from..to]));

    /// <summary>One box per line of the range.</summary>
    public List<Rect> Lines(int from, int to)
    {
        var lines = new List<Rect>();
        for (int i = from; i < to; i++)
        {
            var b = boxes[i]; if (b.IsEmpty) continue;
            if (lines.Count > 0 && lines[^1] is var l && b.Top < l.Bottom - b.Height * 0.5 && b.Bottom > l.Top + b.Height * 0.5 && b.Left > l.Left - 0.01) lines[^1] = Rect.Union(l, b);
            else lines.Add(b);
        }
        return lines;
    }
}

/// <summary>Renders PDF pages and decodes pictures in the background, newest request first.</summary>
public sealed class RenderQueue
{
    private sealed record Job(Func<bool> Wanted, Func<BitmapSource?> Work, Action<BitmapSource?> Done);
    private readonly List<Job> _jobs = [];
    private readonly System.Windows.Threading.Dispatcher _ui;

    public RenderQueue(System.Windows.Threading.Dispatcher ui)
    {
        _ui = ui;
        new Thread(Run) { IsBackground = true, Name = "Page renderer", Priority = ThreadPriority.BelowNormal }.Start();
    }

    /// <summary><paramref name="wanted"/> is checked just before the work starts, so requests scrolled past are skipped.</summary>
    public void Add(Func<bool> wanted, Func<BitmapSource?> work, Action<BitmapSource?> done)
    {
        lock (_jobs) { _jobs.Add(new Job(wanted, work, done)); Monitor.Pulse(_jobs); }
    }

    private void Run()
    {
        while (true)
        {
            Job j;
            lock (_jobs)
            {
                while (_jobs.Count == 0) Monitor.Wait(_jobs);
                j = _jobs[^1]; _jobs.RemoveAt(_jobs.Count - 1);
            }
            if (!j.Wanted()) continue;
            BitmapSource? r = null;
            try { r = j.Work(); }
            // Damaged pictures fail in many ways. On this thread any of them would close the app, instead of showing one picture as unreadable.
            catch (Exception) { }
            _ui.BeginInvoke(() => j.Done(r));
        }
    }
}

public static class Pictures
{
    /// <summary>Loads a picture, turned upright, at most <paramref name="maxPixels"/> on its long side.</summary>
    public static BitmapSource Load(string path, int maxPixels = 4096)
    {
        using var s = File.OpenRead(path);
        var frame = BitmapFrame.Create(s, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        BitmapSource b = frame;
        double scale = Math.Min(1, (double)maxPixels / Math.Max(b.PixelWidth, b.PixelHeight));
        var t = new TransformGroup();
        if (scale < 1) t.Children.Add(new ScaleTransform(scale, scale));
        switch (Orientation(frame))
        {
            case 3: t.Children.Add(new RotateTransform(180)); break;
            case 6: t.Children.Add(new RotateTransform(90)); break;
            case 8: t.Children.Add(new RotateTransform(270)); break;
        }
        if (t.Children.Count > 0) b = new TransformedBitmap(b, t);
        b = new FormatConvertedBitmap(b, PixelFormats.Pbgra32, null, 0);
        b = new CachedBitmap(b, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        b.Freeze();
        return b;
    }

    public static bool IsUpright(string path)
    {
        using var s = File.OpenRead(path);
        return Orientation(BitmapFrame.Create(s, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None)) == 1;
    }

    private static int Orientation(BitmapFrame f)
    {
        try { return (f.Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation") is ushort o ? o : 1; }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException or IOException) { return 1; }
    }

    /// <summary>The given part (fractions) of a bitmap.</summary>
    public static BitmapSource Part(BitmapSource b, Rect part)
    {
        int x = Math.Clamp((int)Math.Round(part.X * b.PixelWidth), 0, b.PixelWidth - 1), y = Math.Clamp((int)Math.Round(part.Y * b.PixelHeight), 0, b.PixelHeight - 1);
        int w = Math.Clamp((int)Math.Round(part.Width * b.PixelWidth), 1, b.PixelWidth - x), h = Math.Clamp((int)Math.Round(part.Height * b.PixelHeight), 1, b.PixelHeight - y);
        if (w == b.PixelWidth && h == b.PixelHeight) return b;
        var c = new CroppedBitmap(b, new Int32Rect(x, y, w, h)); c.Freeze();
        return c;
    }

    public static byte[] ToPng(BitmapSource b)
    {
        var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b));
        using var m = new MemoryStream(); e.Save(m);
        return m.ToArray();
    }
}
