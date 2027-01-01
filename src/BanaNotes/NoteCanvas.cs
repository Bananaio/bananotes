using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace BanaNotes;

public enum Tool { Select, Text, Pen, Eraser, Lasso, Shape, Space, CopyArea, Hand }

/// <summary>A drawing that never takes clicks; the canvas works out what was hit itself.</summary>
internal sealed class Layer : DrawingVisual
{
    protected override HitTestResult? HitTestCore(PointHitTestParameters p) => null;
    protected override GeometryHitTestResult? HitTestCore(GeometryHitTestParameters p) => null;
}

/// <summary>
/// The page: draws it, scrolls and zooms, and turns pen and mouse movement into edits.
/// "View" coordinates are relative to the visible area; "page" coordinates are where things are stored.
/// This file holds drawing and navigation; NoteCanvas.Input.cs the tools; NoteCanvas.Edit.cs selection, crop, text and clipboard.
/// </summary>
public sealed partial class NoteCanvas : FrameworkElement
{
    public const double TitleX = 36, TitleY = 24, TitleSize = 26, PaperTop = 112;
    public const double HighlighterOpacity = 0.4;
    public const double MinZoom = 0.2, MaxZoom = 6;

    private readonly Layer _paper = new(), _live = new(), _overlay = new(), _cursor = new();
    private readonly ContainerVisual _world = new(), _mediaLayer = new(), _glow = new(), _highlightLayer = new(), _inkLayer = new();
    private readonly Canvas _ui = new();
    private readonly MatrixTransform _camera = new();
    private readonly Visual[] _children;
    private readonly Dictionary<Guid, Layer> _visuals = [];
    private readonly Dictionary<Guid, double> _z = [];

    private Library _library = null!;
    private RenderQueue _render = null!;
    private PageDoc? _page;
    private double _x, _y, _zoom = 1;
    private Vector _shift;
    private Rect _extent = new(0, 0, 794, 1123);
    private bool _extentStale = true;

    /// <summary>Scroll position, zoom or page size changed.</summary>
    public event Action? ViewChanged;

    public NoteCanvas()
    {
        Focusable = true; FocusVisualStyle = null; ClipToBounds = true; AllowDrop = true;
        _ui.RenderTransform = _camera; _world.Transform = _camera;
        foreach (var l in new Visual[] { _mediaLayer, _glow, _highlightLayer, _inkLayer }) _world.Children.Add(l);
        _world.Children.Add(_live);
        _children = [_paper, _world, _ui, _overlay, _cursor];
        foreach (var c in _children) AddVisualChild(c);
        AddLogicalChild(_ui);
        BuildTitle();
        _mediaTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(70) };
        _mediaTimer.Tick += (_, _) => { _mediaTimer.Stop(); UpdateMedia(); };
        _holdTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
        _holdTimer.Tick += (_, _) => StraightenHeldStroke();
        SizeChanged += (_, _) => ViewMoved();
        Unloaded += (_, _) => CompositionTarget.Rendering -= OnFrame;
        Loaded += (_, _) => { CompositionTarget.Rendering -= OnFrame; CompositionTarget.Rendering += OnFrame; };
        UpdateCursor();
    }

    public void Attach(Library library)
    {
        _library = library; Textures.Folder = System.IO.Path.Combine(library.Root, "assets"); _render = new RenderQueue(Dispatcher);
    }

    protected override int VisualChildrenCount => _children.Length;
    protected override Visual GetVisualChild(int i) => _children[i];
    protected override Size MeasureOverride(Size s)
    {
        _ui.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return new Size(double.IsInfinity(s.Width) ? 0 : s.Width, double.IsInfinity(s.Height) ? 0 : s.Height);
    }
    protected override Size ArrangeOverride(Size s) { _ui.Arrange(new Rect(0, 0, 1, 1)); return s; }
    protected override HitTestResult HitTestCore(PointHitTestParameters p) => new PointHitTestResult(this, p.HitPoint);

    // ---- page --------------------------------------------------------------

    public PageDoc? Page => _page;

    public void Show(PageDoc? page)
    {
        StopMotion(); CommitText(); CancelGesture(); EndCrop(false); ClearSelection();
        if (_page != null) _page.ItemsChanged -= OnItemsChanged;
        _page = page;
        foreach (var l in new[] { _mediaLayer, _highlightLayer, _inkLayer }) l.Children.Clear();
        _bands.Clear();
        _visuals.Clear(); _z.Clear(); _media.Clear(); _found = null;
        if (page != null)
        {
            page.ItemsChanged += OnItemsChanged;
            foreach (var i in page.Items.OrderBy(i => i.Z)) AddVisual(i);
        }
        _extentStale = true;
        _x = _y = 0; _textSel = null; StopPicking(null);
        ShowTitle();
        ViewMoved();
    }

    private void OnItemsChanged(IReadOnlyList<Item> removed, IReadOnlyList<Item> added)
    {
        var kept = added.Select(a => a.Id).ToHashSet();
        foreach (var r in removed)
        {
            RemoveVisual(r);
            if (!kept.Contains(r.Id)) { _media.Remove(r.Id); _selection.Remove(r.Id); }
            if (_textSel?.Item == r.Id) _textSel = null;
        }
        foreach (var a in added) AddVisual(a);
        _extentStale = true;
        _mediaTimer.Start();
        DrawOverlay();
        ViewChanged?.Invoke();
        if (removed.Any(r => !kept.Contains(r.Id))) SelectionChanged?.Invoke();
    }

    /// <summary>
    /// Ink is grouped into horizontal bands. Bands near the visible area are cached as images, so scrolling a page
    /// with thousands of strokes only moves a few pictures instead of drawing every stroke again.
    /// </summary>
    private sealed class Band : ContainerVisual { public required int Row; }
    private const double BandHeight = 400;
    private readonly Dictionary<(ContainerVisual, int), Band> _bands = [];

    private ContainerVisual ParentFor(Item i)
    {
        int layer = PdfExport.Layer(i);
        if (layer == 0) return _mediaLayer;
        return BandFor(layer == 1 ? _highlightLayer : _inkLayer, i);
    }

    private Band BandFor(ContainerVisual parent, Item i)
    {
        int row = (int)Math.Floor(Center(i.Bounds).Y / BandHeight);
        if (_bands.TryGetValue((parent, row), out var band)) return band;
        band = new Band { Row = row };
        int at = parent.Children.Count;
        while (at > 0 && ((Band)parent.Children[at - 1]).Row > row) at--;
        parent.Children.Insert(at, band);
        return _bands[(parent, row)] = band;
    }

    private void UpdateBands()
    {
        double scale = _zoom * VisualTreeHelper.GetDpi(this).DpiScaleX;
        var near = VisibleArea; near.Inflate(0, near.Height * 0.4);
        foreach (var b in _bands.Values)
        {
            var r = b.DescendantBounds;
            // Sparse bands draw quickly anyway, and very large images would cost more memory than they save time.
            bool cache = b.Children.Count > 25 && !r.IsEmpty && r.IntersectsWith(near) && r.Height * scale < 2600 && r.Width * scale < 4096;
            // While zooming, pictures that exist are stretched. Drawing them again for every step would make it stutter.
            if (Zooming && b.CacheMode != null) continue;
            if (!cache) { if (b.CacheMode != null) b.CacheMode = null; }
            else if (b.CacheMode is not BitmapCache c || c.RenderAtScale != scale) b.CacheMode = new BitmapCache(scale) { SnapsToDevicePixels = true };
        }
    }

    private void AddVisual(Item i)
    {
        var v = new Layer();
        _visuals[i.Id] = v; _z[i.Id] = i.Z;
        v.SetValue(IdProperty, i.Id);
        var children = ParentFor(i).Children;
        // Insert by stacking order. New items nearly always go on top, so the search starts there.
        int at = children.Count;
        while (at > 0 && _z.GetValueOrDefault((Guid)children[at - 1].GetValue(IdProperty)) > i.Z) at--;
        children.Insert(at, v);
        DrawItem(i, v);
        if (_editing?.Id == i.Id) v.Opacity = 0;
    }
    private static readonly DependencyProperty IdProperty = DependencyProperty.RegisterAttached("Id", typeof(Guid), typeof(NoteCanvas));

    private void RemoveVisual(Item i)
    {
        if (_visuals.Remove(i.Id, out var v) && VisualTreeHelper.GetParent(v) is ContainerVisual parent)
        {
            parent.Children.Remove(v);
            if (parent is Band { Children.Count: 0 } b && VisualTreeHelper.GetParent(b) is ContainerVisual layer)
            { layer.Children.Remove(b); _bands.Remove((layer, b.Row)); }
        }
        _z.Remove(i.Id);
    }

    private void DrawItem(Item i, Layer v)
    {
        if (i is StrokeItem { Highlighter: true }) v.Opacity = HighlighterOpacity;
        using var dc = v.RenderOpen();
        switch (i)
        {
            case StrokeItem s: s.Draw(dc); break;
            case ShapeItem s: dc.DrawGeometry(null, s.Pen, s.Outline); break;
            case TextItem t: t.Draw(dc); break;
            case MediaItem m: DrawMedia(m, dc); break;
        }
    }

    // ---- view --------------------------------------------------------------

    public double Zoom => _zoom;
    public Point ViewOrigin => new(_x, _y);
    public Size ViewSize => new(ActualWidth / _zoom, ActualHeight / _zoom);
    public Point ToPage(Point view) => new(view.X / _zoom + _x, view.Y / _zoom + _y);
    public Point ToView(Point page) => new((page.X - _x) * _zoom, (page.Y - _y) * _zoom);
    public Rect ToView(Rect r) => r.IsEmpty ? r : new(ToView(r.TopLeft), ToView(r.BottomRight));
    private Rect VisibleArea => new(new Point(_x, _y), ViewSize);

    /// <summary>The scrollable area: all content, plus a screen of room to keep writing.</summary>
    public Rect Extent
    {
        get
        {
            if (_extentStale)
            {
                var r = new Rect(0, 0, 794, 600);
                if (_page != null) foreach (var i in _page.Items) r.Union(i.Bounds);
                _extent = r; _extentStale = false;
            }
            var v = ViewSize;
            var e = _extent;
            double left = e.Left < 0 ? e.Left - 24 : 0, top = e.Top < 0 ? e.Top - 24 : 0;
            return new Rect(left, top, Math.Max(e.Right + v.Width * 0.5, v.Width) - left, Math.Max(e.Bottom + v.Height * 0.8, v.Height) - top);
        }
    }

    public void ScrollTo(double x, double y)
    {
        StopMotion();
        var e = Extent; var v = ViewSize;
        // Panning may go past the end, so the page grows as far as you want to write.
        _x = Math.Clamp(x, e.Left, Math.Max(e.Right - v.Width, _x)); _y = Math.Clamp(y, e.Top, Math.Max(e.Bottom - v.Height, _y));
        ViewMoved();
    }

    private void PanBy(Vector view)
    {
        StopMotion();
        var e = Extent;
        _x = Math.Max(e.Left, _x - view.X / _zoom); _y = Math.Max(e.Top, _y - view.Y / _zoom);
        ViewMoved();
    }

    public void ZoomTo(double zoom, Point? around = null)
    {
        StopMotion();
        zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        var c = around ?? new Point(ActualWidth / 2, ActualHeight / 2);
        var p = ToPage(c);
        _zoom = zoom;
        var e = Extent;
        _x = Math.Max(e.Left, p.X - c.X / zoom); _y = Math.Max(e.Top, p.Y - c.Y / zoom);
        ViewMoved();
        UpdateCursor();
    }

    /// <summary>The zoom and left edge at which everything on the page fits the width of the window.</summary>
    private (double zoom, double left) Fitted()
    {
        _ = Extent;
        double right = Math.Max(_extent.Right, 794), left = Math.Min(0, _extent.Left);
        return (Math.Clamp(ActualWidth / (right - left + 32), MinZoom, 2), left);
    }

    public void Reveal(Rect r)
    {
        StopMotion();
        var v = VisibleArea;
        if (v.Contains(r)) return;
        var e = Extent;
        double x = r.Left >= v.Left && r.Right <= v.Right ? _x : Math.Max(e.Left, r.Left - Math.Max(24, (v.Width - r.Width) / 2));
        _x = x; _y = Math.Max(e.Top, r.Top - Math.Max(40, (v.Height - r.Height) / 3));
        ViewMoved();
    }

    private void ViewMoved()
    {
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        // Whole device pixels keep PDF text crisp while scrolling.
        // While zooming that would make the page tremble, so it waits until the zoom has settled.
        double Snap(double v) => Zooming ? v : Math.Round(v * dpi) / dpi;
        _shift = new(Snap(-_x * _zoom), Snap(-_y * _zoom));
        _camera.Matrix = new Matrix(_zoom, 0, 0, _zoom, _shift.X, _shift.Y);
        _pickShot = null;
        WetMoved(); DrawPaper(); DrawOverlay();
        if (!_mediaTimer.IsEnabled) _mediaTimer.Start();
        ViewChanged?.Invoke();
    }

    protected override void OnDpiChanged(DpiScale o, DpiScale n) { base.OnDpiChanged(o, n); ViewMoved(); }

    internal static Brush Frozen(string hex) { var b = new SolidColorBrush(Item.ParseColor(hex)); b.Freeze(); return b; }

    private void DrawPaper()
    {
        using var dc = _paper.RenderOpen();
        if (_page?.Paper is { } paper) DrawPaper(dc, paper, RenderSize, _x, _y, _zoom, _shift, VisualTreeHelper.GetDpi(this).DpiScaleX, !Zooming);
        else dc.DrawRectangle(Brushes.White, null, new Rect(RenderSize));
    }

    /// <summary>The colour or texture of a page, in page units.</summary>
    internal static void FillPaper(DrawingContext dc, Paper paper, Rect area, double scale)
    {
        dc.DrawRectangle(Frozen(paper.Color), null, area);
        if (paper.Texture is not { } t || Textures.Brush(paper.Color, t, scale) is not ImageBrush b) return;
        if (t.Strength < 1) dc.PushOpacity(t.Strength);
        dc.DrawRectangle(b, null, area);
        if (t.Strength < 1) dc.Pop();
    }

    /// <summary>Paper with its lines. x and y are the corner of the page that shows, and shift is the same in pixels that fit the screen.</summary>
    internal static void DrawPaper(DrawingContext dc, Paper paper, Size size, double _x, double _y, double _zoom, Vector _shift, double dpi, bool sharp)
    {
        double ActualWidth = size.Width, ActualHeight = size.Height;
        if (paper.Texture == null) dc.DrawRectangle(Frozen(paper.Color), null, new Rect(size));
        else
        {
            dc.PushTransform(new MatrixTransform(_zoom, 0, 0, _zoom, _shift.X, _shift.Y));
            FillPaper(dc, paper, new Rect(-_shift.X / _zoom, -_shift.Y / _zoom, size.Width / _zoom, size.Height / _zoom), _zoom * dpi); dc.Pop();
        }
        if (paper.Kind == PaperKind.Blank) return;
        var rule = new SolidColorBrush(paper.LineColor); rule.Freeze();
        double step = paper.Spacing;
        while (step * _zoom < 7) step *= 2;
        double Px(double v, double shift) => !sharp ? v + shift : (Math.Round(v * dpi) + 0.5) / dpi + shift;
        double firstY = PaperTop + Math.Max(0, Math.Ceiling((_y - PaperTop) / step)) * step, firstX = Math.Ceiling(_x / step) * step;
        double bottom = _y + ActualHeight / _zoom, right = _x + ActualWidth / _zoom;
        var pen = new Pen(rule, 1 / dpi * (dpi >= 1.5 ? 2 : 1)); pen.Freeze();
        if (paper.Kind == PaperKind.Dots)
        {
            var g = new StreamGeometry();
            using (var c = g.Open())
                for (double y = firstY; y <= bottom; y += step)
                    for (double x = firstX; x <= right; x += step)
                    {
                        var p = new Point(x * _zoom, y * _zoom) + _shift; double r = Math.Clamp(_zoom, .7, 2);
                        c.BeginFigure(new(p.X - r, p.Y - r), true, true); c.LineTo(new(p.X + r, p.Y - r), false, false);
                        c.LineTo(new(p.X + r, p.Y + r), false, false); c.LineTo(new(p.X - r, p.Y + r), false, false);
                    }
            g.Freeze(); dc.DrawGeometry(rule, null, g);
            return;
        }
        for (double y = firstY; y <= bottom; y += step)
        { double v = Px(y * _zoom, _shift.Y); dc.DrawLine(pen, new(0, v), new(ActualWidth, v)); }
        if (paper.Kind == PaperKind.Grid)
        {
            double top = Math.Max(0, (PaperTop - _y) * _zoom);
            for (double x = firstX; x <= right; x += step)
            { double v = Px(x * _zoom, _shift.X); dc.DrawLine(pen, new(v, top), new(v, ActualHeight)); }
        }
    }

    public void SetPaper(Paper p) { _page?.SetPaper(p); _pickShot = null; DrawPaper(); ShowTitleColors(); }

    // ---- PDF pages and pictures ----------------------------------------------

    /// <summary>What is loaded for one PDF page or picture. Only things near the visible area keep their images.</summary>
    private sealed class MediaView
    {
        public BitmapSource? Base, Detail;
        public double BaseScale, WantedScale;
        public Rect Crop, WantedCrop;
        /// <summary>The part covered by Detail, in fractions of the whole page.</summary>
        public Rect DetailPart, WantedPart;
        public double DetailScale;
        public bool Failed;
    }

    private const double MaxBasePixels = 5e6;
    private readonly Dictionary<Guid, MediaView> _media = [];
    private readonly DispatcherTimer _mediaTimer;

    private void DrawMedia(MediaItem m, DrawingContext dc)
    {
        // While cropping, the whole page shows and the overlay dims what will be cut.
        if (_crop?.Item.Id == m.Id) m = m.CropTo(m.FullRect);
        var r = m.Bounds;
        _media.TryGetValue(m.Id, out var v);
        var f = m.FullRect;
        if (v?.Base == null || !Holds(v.Crop, m.Crop)) dc.DrawRectangle(Placeholder, null, r);
        // Images may cover more or less than what shows now, for example just after cropping, so only the shared part is used.
        void DrawPart(BitmapSource image, Rect covers)
        {
            var part = covers; part.Intersect(m.Crop);
            if (part.IsEmpty || part.Width <= 0 || part.Height <= 0) return;
            dc.DrawImage(Pictures.Part(image, Inside(covers, part)),
                new Rect(f.X + part.X * f.Width, f.Y + part.Y * f.Height, part.Width * f.Width, part.Height * f.Height));
        }
        if (v?.Base != null) DrawPart(v.Base, v.Crop);
        if (v?.Detail != null) DrawPart(v.Detail, v.DetailPart);
        if (v?.Failed == true)
            dc.DrawText(new FormattedText("This file is missing or can't be read", System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 14, Brushes.DimGray, 1) { MaxTextWidth = Math.Max(20, r.Width - 16) }, new Point(r.X + 8, r.Y + 8));
        if (m.IsPdf)
        {
            var edge = new Pen(PageEdge, 1); edge.Freeze();
            dc.DrawRectangle(null, edge, r);
        }
    }
    private static readonly Brush Placeholder = Frozen("#F3F5F2"), PageEdge = Frozen("#D5D9D1");

    private static bool Holds(Rect outer, Rect inner)
    { outer.Inflate(1e-6, 1e-6); return outer.Contains(inner); }
    /// <summary>Expresses a part of the page relative to another part that contains it.</summary>
    private static Rect Inside(Rect outer, Rect r) => new((r.X - outer.X) / outer.Width, (r.Y - outer.Y) / outer.Height, r.Width / outer.Width, r.Height / outer.Height);

    private void Redraw(Guid id)
    {
        _pickShot = null;
        if (_page?.Find(id) is { } i && _visuals.TryGetValue(id, out var v)) DrawItem(i, v);
    }

    private void UpdateMedia()
    {
        if (_page == null || ActualWidth < 1) return;
        UpdateBands();
        var near = VisibleArea; near.Inflate(near.Width * 0.5, near.Height);
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX, need = _zoom * dpi;
        foreach (var item in _page.Items)
        {
            if (item is not MediaItem m) continue;
            if (_crop?.Item.Id == m.Id) m = m.CropTo(m.FullRect);
            if (!near.IntersectsWith(m.Bounds)) { if (_media.Remove(m.Id)) Redraw(m.Id); continue; }
            if (!_media.TryGetValue(m.Id, out var v)) _media[m.Id] = v = new MediaView();
            RequestBase(m, v, need);
            if (m.IsPdf && !Zooming) RequestDetail(m, v, need);
        }
    }

    private void RequestBase(MediaItem m, MediaView v, double need)
    {
        // Sizes go up in steps, so small zoom changes reuse the image that is already there.
        double cap = Math.Sqrt(MaxBasePixels / Math.Max(1, m.W * m.H));
        double scale = m.IsPdf ? Math.Min(cap, Math.Pow(2, Math.Ceiling(Math.Log2(need) * 2) / 2)) : 1;
        var crop = m.IsPdf ? m.Crop : new Rect(0, 0, 1, 1);
        if (v.WantedScale == scale && v.WantedCrop == crop) return;
        if (v.Base != null && v.Crop == crop && v.BaseScale >= scale && v.BaseScale < scale * 3) return;
        v.WantedScale = scale; v.WantedCrop = crop;
        var path = _library.AssetPath(m.Asset); var full = m.FullRect; var id = m.Id;
        bool Wanted() => _media.TryGetValue(id, out var x) && ReferenceEquals(x, v) && v.WantedScale == scale && v.WantedCrop == crop;
        _render.Add(() => v.WantedScale == scale && v.WantedCrop == crop,
            () => m.IsPdf ? Pdf.Render(path, m.Page, crop, full.Width * scale, full.Height * scale) : Pictures.Load(path),
            b =>
            {
                if (!Wanted()) return;
                v.Failed = b == null; v.Base = b; v.BaseScale = scale; v.Crop = crop;
                Redraw(id);
            });
    }

    /// <summary>At high zoom a full page would need a huge image, so only the part on screen is drawn at full sharpness.</summary>
    private void RequestDetail(MediaItem m, MediaView v, double need)
    {
        double cap = Math.Sqrt(MaxBasePixels / Math.Max(1, m.W * m.H));
        var see = VisibleArea; see.Intersect(m.Bounds);
        if (need <= cap * 1.05 || see.IsEmpty)
        {
            v.WantedPart = Rect.Empty;
            if (v.Detail != null) { v.Detail = null; Redraw(m.Id); }
            return;
        }
        var f = m.FullRect;
        Rect Part(Rect r) => new((r.X - f.X) / f.Width, (r.Y - f.Y) / f.Height, r.Width / f.Width, r.Height / f.Height);
        if (v.Detail != null && Math.Abs(v.DetailScale - need) < 0.001 && Holds(v.DetailPart, Part(see))) return;
        see.Inflate(see.Width * 0.12, see.Height * 0.12); see.Intersect(m.Bounds);
        var part = Part(see); v.WantedPart = part;
        var path = _library.AssetPath(m.Asset); var id = m.Id;
        _render.Add(() => v.WantedPart == part,
            () => Pdf.Render(path, m.Page, part, f.Width * need, f.Height * need),
            b =>
            {
                if (b == null || v.WantedPart != part || !_media.TryGetValue(id, out var x) || !ReferenceEquals(x, v)) return;
                v.Detail = b; v.DetailPart = part; v.DetailScale = need;
                Redraw(id);
            });
    }
}
