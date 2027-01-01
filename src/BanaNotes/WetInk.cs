using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BanaNotes;

/// <summary>A place on the stroke in screen pixels, with half its thickness there.</summary>
internal readonly record struct WetPoint(float X, float Y, float R);

/// <summary>
/// Shows the stroke that is being written, and the pointer of the pen, without the wait of normal window drawing.
/// WPF needs two to three screen refreshes from the pen to the screen. This is a transparent picture on top of the window that is handed
/// to Windows' own composer (DirectComposition) the moment the pen moves, which saves about two of them. The finished stroke is drawn by WPF as ever.
/// Everything here is part of Windows. If a PC can't do it, <see cref="Create"/> gives null and WPF draws the stroke.
/// </summary>
internal sealed unsafe class WetInk : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] private struct SwapDesc { public uint W, H, Format; public int Stereo; public uint Samples, Quality, Usage, Buffers, Scaling, Effect, Alpha, Flags; }
    [StructLayout(LayoutKind.Sequential)] private struct TargetProps { public uint Type, Format, Alpha; public float DpiX, DpiY; public uint Usage, Level; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapProps { public uint Format, Alpha; public float DpiX, DpiY; }
    [StructLayout(LayoutKind.Sequential)] private struct P { public float X, Y; public P(double x, double y) { X = (float)x; Y = (float)y; } }
    [StructLayout(LayoutKind.Sequential)] private struct U2 { public uint W, H; }
    [StructLayout(LayoutKind.Sequential)] private struct Box { public float L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] private struct Rgba { public float R, G, B, A; }
    [StructLayout(LayoutKind.Sequential)] private struct Veil { public Box Bounds; public IntPtr Mask; public int Mode; public float M11, M12, M21, M22, X, Y, Opacity; public IntPtr Brush; public int Options; }
    [StructLayout(LayoutKind.Sequential)] private struct Repeat { public int X, Y, Smooth; }
    [StructLayout(LayoutKind.Sequential)] private struct Turn { public float M11, M12, M21, M22, X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }

    [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(void* adapter, int kind, IntPtr software, uint flags, void* levels, uint count, uint sdk, out void* device, out int level, out void* context);
    [DllImport("dcomp.dll")] private static extern int DCompositionCreateDevice(void* dxgi, in Guid id, out void* device);
    [DllImport("d2d1.dll")] private static extern int D2D1CreateFactory(int threads, in Guid id, void* options, out void* factory);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out RECT r);

    private static readonly Guid DxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c"), Factory2 = new("50c83a1c-e072-4c48-87b0-3630fa36a6d0"), Surface = new("cafcb56c-6ac3-4889-bf47-9e23bbd260ec"),
        CompDevice = new("C37EA93A-E7AA-450D-B16F-9746CB0407F3"), DrawFactory = new("06152247-6f50-465a-9245-118bfd3b6007");
    private const uint Bgra = 87, Premultiplied = 1;

    // Windows' objects, named by what they are for. Their functions are called by place in the table each object starts with.
    private void* _device, _context, _dxgi, _factory, _comp, _target, _visual, _swap, _draw, _screen, _done, _doneBitmap, _brush, _veil, _pointer;
    private readonly IntPtr _hwnd;
    private int _w, _h;
    private Color _color; private double _opacity = 1; private bool _marker;
    private Texture? _texture; private Matrix _tile;
    private Drawing? _pointerOf; private double _pointerDpi; private Size _pointerSize; private Vector _pointerSpot;
    private Point? _pointerNow;
    private Rect _area = Rect.Empty;
    private IReadOnlyList<Rect> _covered = [];
    private bool _anyDone;
    private readonly List<WetPoint> _tip = [];

    public bool ShowsInk => _anyDone || _tip.Count > 0;
    public bool ShowsPointer => _pointerNow != null;

    private WetInk(IntPtr hwnd) => _hwnd = hwnd;

    /// <summary>Null when this PC can't do it.</summary>
    public static WetInk? Create(IntPtr hwnd)
    {
        var w = new WetInk(hwnd);
        try { w.Open(); w.Fit(); return w; }
        catch (Exception e) when (e is COMException or DllNotFoundException or EntryPointNotFoundException or NotSupportedException or ArgumentException or InvalidCastException or OutOfMemoryException) { w.Dispose(); return null; }
    }

    private static void Ok(int hr) { if (hr < 0) throw new COMException("Drawing failed", hr); }
    private static void** Of(void* o) => *(void***)o;
    private static void* Ask(void* o, in Guid id) { fixed (Guid* g = &id) { void* r; Ok(((delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)Of(o)[0])(o, g, &r)); return r; } }
    private static void Free(ref void* o) { if (o != null) ((delegate* unmanaged[Stdcall]<void*, uint>)Of(o)[2])(o); o = null; }

    private void Open()
    {
        Ok(D3D11CreateDevice(null, 1, 0, 0x20, null, 0, 7, out _device, out _, out _context));
        _dxgi = Ask(_device, DxgiDevice);
        void* adapter; Ok(((delegate* unmanaged[Stdcall]<void*, void**, int>)Of(_dxgi)[7])(_dxgi, &adapter));
        try { fixed (Guid* g = &Factory2) { void* f; Ok(((delegate* unmanaged[Stdcall]<void*, Guid*, void**, int>)Of(adapter)[6])(adapter, g, &f)); _factory = f; } } finally { Free(ref adapter); }
        Ok(DCompositionCreateDevice(_dxgi, CompDevice, out _comp));
        void* t; Ok(((delegate* unmanaged[Stdcall]<void*, IntPtr, int, void**, int>)Of(_comp)[6])(_comp, _hwnd, 1, &t)); _target = t;
        void* v; Ok(((delegate* unmanaged[Stdcall]<void*, void**, int>)Of(_comp)[7])(_comp, &v)); _visual = v;
        Ok(((delegate* unmanaged[Stdcall]<void*, void*, int>)Of(_target)[3])(_target, _visual));
        Ok(D2D1CreateFactory(0, DrawFactory, null, out _draw));
    }

    /// <summary>Makes the picture as large as the window. Called before every stroke; does nothing when it already fits.</summary>
    public void Fit()
    {
        GetClientRect(_hwnd, out var r); int w = Math.Max(1, r.R), h = Math.Max(1, r.B);
        if (w == _w && h == _h) return;
        Free(ref _pointer); _pointerOf = null; Free(ref _brush); Free(ref _veil); Free(ref _doneBitmap); Free(ref _done); Free(ref _screen); Free(ref _swap); _w = _h = 0;
        var d = new SwapDesc { W = (uint)w, H = (uint)h, Format = Bgra, Samples = 1, Usage = 0x20, Buffers = 3, Effect = 3, Alpha = Premultiplied };
        void* swap; Ok(((delegate* unmanaged[Stdcall]<void*, void*, SwapDesc*, void*, void**, int>)Of(_factory)[24])(_factory, _device, &d, null, &swap)); _swap = swap;
        void* surface; fixed (Guid* g = &Surface) Ok(((delegate* unmanaged[Stdcall]<void*, uint, Guid*, void**, int>)Of(_swap)[9])(_swap, 0, g, &surface));
        try
        {
            var props = new TargetProps { Format = Bgra, Alpha = Premultiplied, DpiX = 96, DpiY = 96 };
            void* s; Ok(((delegate* unmanaged[Stdcall]<void*, void*, TargetProps*, void**, int>)Of(_draw)[15])(_draw, surface, &props, &s)); _screen = s;
        }
        finally { Free(ref surface); }
        void* done; Ok(((delegate* unmanaged[Stdcall]<void*, void*, void*, void*, uint, void**, int>)Of(_screen)[12])(_screen, null, null, null, 0, &done)); _done = done;
        void* bitmap; Ok(((delegate* unmanaged[Stdcall]<void*, void**, int>)Of(_done)[57])(_done, &bitmap)); _doneBitmap = bitmap;
        _w = w; _h = h; _anyDone = true; Clear(false);
        Ok(((delegate* unmanaged[Stdcall]<void*, void*, int>)Of(_visual)[15])(_visual, _swap));
        Ok(((delegate* unmanaged[Stdcall]<void*, int>)Of(_comp)[3])(_comp));
    }

    // ---- what is shown ------------------------------------------------------------------------------

    /// <summary>Sets the colour, the part of the window that is page, and what lies on top of it.</summary>
    /// <param name="texture">A picture in place of the colour.</param>
    /// <param name="place">From page units to pixels of the window.</param>
    public void Prepare(Color color, bool marker, Texture? texture, Matrix place, Rect page, IReadOnlyList<Rect> covered)
    {
        Fit(); _area = page; _covered = covered;
        if (marker != _marker) { Clear(false); _marker = marker; _opacity = marker ? NoteCanvas.HighlighterOpacity : 1; }
        // Zooming can need a sharper picture.
        var tile = texture == null ? null : Textures.Find(texture.File); var picture = tile?.For(texture!.Size * place.M11); if (tile == null) texture = null;
        if (_brush != null && _color == color && _texture == texture && ReferenceEquals(_picture, picture)) { Place(place); return; }
        Free(ref _brush); _color = color; _texture = texture; _picture = picture;
        if (picture != null) { _brush = Pattern(picture); var at = tile!.Place(texture!); _tile = new Matrix(at.Width / picture.PixelWidth, 0, 0, at.Height / picture.PixelHeight, at.X, at.Y); Place(place); return; }
        var c = new Rgba { R = color.R / 255f, G = color.G / 255f, B = color.B / 255f, A = color.A / 255f };
        void* b; Ok(((delegate* unmanaged[Stdcall]<void*, Rgba*, void*, void**, int>)Of(_screen)[8])(_screen, &c, null, &b)); _brush = b;
    }

    private BitmapSource? _picture;

    /// <summary>Keeps the texture where it is on the page.</summary>
    public void Place(Matrix page)
    {
        if (_brush == null || _texture == null) return;
        var m = _tile; m.Append(page); var t = new Turn { M11 = (float)m.M11, M12 = (float)m.M12, M21 = (float)m.M21, M22 = (float)m.M22, X = (float)m.OffsetX, Y = (float)m.OffsetY };
        ((delegate* unmanaged[Stdcall]<void*, Turn*, void>)Of(_brush)[5])(_brush, &t);
    }

    private void* Pattern(BitmapSource picture)
    {
        int w = picture.PixelWidth, h = picture.PixelHeight; var px = new byte[w * h * 4]; new FormatConvertedBitmap(picture, PixelFormats.Pbgra32, null, 0).CopyPixels(px, w * 4, 0);
        var props = new BitmapProps { Format = Bgra, Alpha = Premultiplied, DpiX = 96, DpiY = 96 }; void* bitmap, brush;
        fixed (byte* p = px) Ok(((delegate* unmanaged[Stdcall]<void*, U2, void*, uint, BitmapProps*, void**, int>)Of(_screen)[4])(_screen, new U2 { W = (uint)w, H = (uint)h }, p, (uint)w * 4, &props, &bitmap));
        try { var all = new Repeat { X = 1, Y = 1, Smooth = 1 }; Ok(((delegate* unmanaged[Stdcall]<void*, void*, Repeat*, void*, void**, int>)Of(_screen)[7])(_screen, bitmap, &all, null, &brush)); return brush; }
        finally { Free(ref bitmap); }
    }

    /// <summary>Adds a part of the stroke that will not change any more. It starts with the last point of the part before.</summary>
    public void Add(IReadOnlyList<WetPoint> part)
    {
        if (part.Count == 0) return;
        Begin(_done); Fill(_done, part); End(_done); _anyDone = true;
    }

    /// <summary>The newest piece of the stroke, which every movement replaces.</summary>
    public void Tip(IReadOnlyList<WetPoint> part) { _tip.Clear(); _tip.AddRange(part); }

    /// <summary>Keeps the newest piece as it is, because another stroke begins.</summary>
    public void Keep() { if (_tip.Count == 0) return; Add(_tip.ToArray()); _tip.Clear(); }

    /// <summary>Takes away all ink. The pointer stays.</summary>
    public void Clear(bool show = true)
    {
        _tip.Clear();
        if (_anyDone) { Begin(_done); Wipe(_done); End(_done); _anyDone = false; }
        if (show) Show();
    }

    /// <summary>Where the pointer is, in pixels of the window. Null for none.</summary>
    public void Pointer(Drawing? d, Point at, double dpi)
    {
        _pointerNow = d == null ? null : at;
        if (d == null || ReferenceEquals(d, _pointerOf) && dpi == _pointerDpi) return;
        Free(ref _pointer); _pointerOf = null;
        var b = d.Bounds; if (b.IsEmpty) { _pointerNow = null; return; }
        int w = (int)Math.Ceiling(b.Width * dpi) + 4, h = (int)Math.Ceiling(b.Height * dpi) + 4; var spot = new Vector(Math.Floor(b.X * dpi) - 1, Math.Floor(b.Y * dpi) - 1);
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen()) { dc.PushTransform(new TranslateTransform(-spot.X, -spot.Y)); dc.PushTransform(new ScaleTransform(dpi, dpi)); dc.DrawDrawing(d); }
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32); bmp.Render(v); var px = new byte[w * h * 4]; bmp.CopyPixels(px, w * 4, 0);
        var props = new BitmapProps { Format = Bgra, Alpha = Premultiplied, DpiX = 96, DpiY = 96 };
        fixed (byte* p = px) { void* r; Ok(((delegate* unmanaged[Stdcall]<void*, U2, void*, uint, BitmapProps*, void**, int>)Of(_screen)[4])(_screen, new U2 { W = (uint)w, H = (uint)h }, p, (uint)w * 4, &props, &r)); _pointer = r; }
        _pointerOf = d; _pointerDpi = dpi; _pointerSize = new(w, h); _pointerSpot = spot;
    }

    /// <summary>Puts everything on the screen now, in place of a picture that is still waiting to be shown.</summary>
    public void Show()
    {
        Begin(_screen); Wipe(_screen);
        if (!_area.IsEmpty)
        {
            var page = To(_area); ((delegate* unmanaged[Stdcall]<void*, Box*, int, void>)Of(_screen)[45])(_screen, &page, 1);
            if (ShowsInk && _opacity < 1)
            {
                // As one see-through piece, or it would be darker where its parts meet.
                if (_veil == null) { void* l; Ok(((delegate* unmanaged[Stdcall]<void*, void*, void**, int>)Of(_screen)[13])(_screen, null, &l)); _veil = l; }
                var veil = new Veil { Bounds = page, M11 = 1, M22 = 1, Opacity = (float)_opacity }; ((delegate* unmanaged[Stdcall]<void*, Veil*, void*, void>)Of(_screen)[40])(_screen, &veil, _veil);
            }
            if (_anyDone) ((delegate* unmanaged[Stdcall]<void*, void*, Box*, float, int, Box*, void>)Of(_screen)[26])(_screen, _doneBitmap, &page, 1, 0, &page);
            if (_tip.Count > 0) Fill(_screen, _tip);
            if (ShowsInk && _opacity < 1) ((delegate* unmanaged[Stdcall]<void*, void>)Of(_screen)[41])(_screen);
            if (_pointerNow is { } at && _pointer != null)
            {
                var o = new Point(at.X + _pointerSpot.X, at.Y + _pointerSpot.Y); var box = To(new Rect(o, _pointerSize));
                ((delegate* unmanaged[Stdcall]<void*, void*, Box*, float, int, Box*, void>)Of(_screen)[26])(_screen, _pointer, &box, 1, 1, null);
            }
            foreach (var c in _covered)
            { var b = To(c); ((delegate* unmanaged[Stdcall]<void*, Box*, int, void>)Of(_screen)[45])(_screen, &b, 1); Wipe(_screen); ((delegate* unmanaged[Stdcall]<void*, void>)Of(_screen)[46])(_screen); }
            ((delegate* unmanaged[Stdcall]<void*, void>)Of(_screen)[46])(_screen);
        }
        End(_screen);
        int hr = ((delegate* unmanaged[Stdcall]<void*, uint, uint, int>)Of(_swap)[8])(_swap, 0, 4); Ok(hr);
    }

    private static Box To(Rect r) => new() { L = (float)r.Left, T = (float)r.Top, R = (float)r.Right, B = (float)r.Bottom };
    private static void Begin(void* on) => ((delegate* unmanaged[Stdcall]<void*, void>)Of(on)[48])(on);
    private static void End(void* on) => Ok(((delegate* unmanaged[Stdcall]<void*, void*, void*, int>)Of(on)[49])(on, null, null));
    private static void Wipe(void* on) { var none = new Rgba(); ((delegate* unmanaged[Stdcall]<void*, Rgba*, void>)Of(on)[47])(on, &none); }

    /// <summary>Paints round spots joined by straight pieces, the same shape WPF gives a stroke.</summary>
    private void Fill(void* on, IReadOnlyList<WetPoint> pts)
    {
        // Spots that change nothing are left out. With a thick pen there are very many of them.
        if (pts.Count > 2)
        {
            var (x, y, r) = (new double[pts.Count], new double[pts.Count], new double[pts.Count]); for (int i = 0; i < pts.Count; i++) (x[i], y[i], r[i]) = (pts[i].X, pts[i].Y, pts[i].R);
            pts = InkMath.Needed(x, y, r, 0.08).ConvertAll(i => pts[i]);
        }
        void* path; Ok(((delegate* unmanaged[Stdcall]<void*, void**, int>)Of(_draw)[10])(_draw, &path));
        void* sink = null;
        try
        {
            void* s; Ok(((delegate* unmanaged[Stdcall]<void*, void**, int>)Of(path)[17])(path, &s)); sink = s;
            ((delegate* unmanaged[Stdcall]<void*, int, void>)Of(sink)[3])(sink, 1);
            var round = stackalloc P[64]; var side = stackalloc P[4];
            if (_marker) Edge(sink, pts, round); else
            for (int i = 0; i < pts.Count; i++)
            {
                var p = pts[i]; double r = Math.Max(0.35, p.R);
                int n = Math.Clamp((int)Math.Ceiling(Math.PI / Math.Acos(Math.Max(0, 1 - 0.06 / r))), 8, 64);
                for (int k = 0; k < n; k++) { double a = Math.Tau * k / n; round[k] = new(p.X + Math.Cos(a) * r, p.Y + Math.Sin(a) * r); }
                Figure(sink, round, n);
                if (i == 0) continue;
                var q = pts[i - 1]; double r0 = Math.Max(0.35, q.R), dx = p.X - q.X, dy = p.Y - q.Y, d = Math.Sqrt(dx * dx + dy * dy);
                if (d <= Math.Abs(r0 - r) + 1e-3) continue; // One spot lies inside the other.
                double way = Math.Atan2(dy, dx), open = Math.Acos((r0 - r) / d);
                // In the same turning direction as the spots, or they would cut holes into each other.
                side[0] = new(q.X + Math.Cos(way + open) * r0, q.Y + Math.Sin(way + open) * r0); side[1] = new(q.X + Math.Cos(way - open) * r0, q.Y + Math.Sin(way - open) * r0);
                side[2] = new(p.X + Math.Cos(way - open) * r, p.Y + Math.Sin(way - open) * r); side[3] = new(p.X + Math.Cos(way + open) * r, p.Y + Math.Sin(way + open) * r);
                Figure(sink, side, 4);
            }
            Ok(((delegate* unmanaged[Stdcall]<void*, int>)Of(sink)[9])(sink));
            ((delegate* unmanaged[Stdcall]<void*, void*, void*, void*, void>)Of(on)[23])(on, path, _brush, null);
        }
        finally { Free(ref sink); Free(ref path); }
    }

    /// <summary>The flat tip of a highlighter: an upright rectangle that is pulled from point to point.</summary>
    private static void Edge(void* sink, IReadOnlyList<WetPoint> pts, P* round)
    {
        for (int i = 0; i < pts.Count; i++)
        {
            var p = pts[i]; var q = i == 0 ? p : pts[i - 1]; if (i == 0 && pts.Count > 1) continue;
            float h = p.R, w = Math.Max(0.5f, h * 0.35f), sx = p.X >= q.X ? 1 : -1, sy = p.Y >= q.Y ? 1 : -1;
            // Around both rectangles: three corners at the back of the old one and three at the front of the new one.
            round[0] = new(q.X - sx * w, q.Y + sy * h); round[1] = new(q.X - sx * w, q.Y - sy * h); round[2] = new(q.X + sx * w, q.Y - sy * h);
            round[3] = new(p.X + sx * w, p.Y - sy * h); round[4] = new(p.X + sx * w, p.Y + sy * h); round[5] = new(p.X - sx * w, p.Y + sy * h);
            if (sx * sy < 0) for (int a = 0, b = 5; a < b; a++, b--) (round[a], round[b]) = (round[b], round[a]);
            Figure(sink, round, 6);
        }
    }

    private static void Figure(void* sink, P* pts, int n)
    {
        ((delegate* unmanaged[Stdcall]<void*, P, int, void>)Of(sink)[5])(sink, pts[0], 0);
        ((delegate* unmanaged[Stdcall]<void*, P*, uint, void>)Of(sink)[6])(sink, pts + 1, (uint)n - 1);
        ((delegate* unmanaged[Stdcall]<void*, int, void>)Of(sink)[8])(sink, 1);
    }

    public void Dispose()
    {
        Free(ref _pointer); Free(ref _brush); Free(ref _veil); Free(ref _doneBitmap); Free(ref _done); Free(ref _screen); Free(ref _swap); Free(ref _visual); Free(ref _target); Free(ref _comp);
        Free(ref _draw); Free(ref _factory); Free(ref _dxgi); Free(ref _context); Free(ref _device); _w = _h = 0;
    }
}
