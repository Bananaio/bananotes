using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BanaNotes;

/// <summary>Selecting, moving, resizing, cropping, typing, and the clipboard.</summary>
public sealed partial class NoteCanvas
{
    // ---- selection -----------------------------------------------------------------

    private readonly HashSet<Guid> _selection = [];
    private Transform? _preview;
    private bool _moved;
    private Vector _moveBy;
    private int _handle;
    private double _factor;
    private Point _anchor;

    /// <summary>The selection, or what can be done with it, changed.</summary>
    public event Action? SelectionChanged;

    public IReadOnlyList<Item> Selected => _page == null ? [] : _selection.Select(_page.Find).OfType<Item>().OrderBy(i => i.Z).ToList();
    public bool IsBusy => _gesture is not Gesture.None;

    private Rect SelectionBounds
    {
        get { var r = Rect.Empty; foreach (var i in Selected) r.Union(i.Bounds); return r; }
    }
    /// <summary>Where the selection (or crop, or open text box) is on screen; empty when there is none.</summary>
    public Rect SelectionOnScreen => _crop != null ? ToView(_crop.Area)
        : _textSel is { } t && _selection.Count == 0 && _editor == null ? ToView(TextRects(t).Aggregate(Rect.Empty, Rect.Union))
        : _editor != null ? ToView(new Rect(_editorAt, new Size(Math.Max(40, _editor.ActualWidth), Math.Max(20, _editor.ActualHeight)))) : ToView(SelectionBounds);

    public void ClearSelection() { if (_selection.Count == 0) return; _selection.Clear(); DrawOverlay(); SelectionChanged?.Invoke(); }
    private void SelectOnly(IEnumerable<Item> items) { _selection.Clear(); AddToSelection(items); }
    private void AddToSelection(IEnumerable<Item> items) { foreach (var i in items.ToList()) _selection.Add(i.Id); DrawOverlay(); SelectionChanged?.Invoke(); }
    private void Toggle(Item i) { if (!_selection.Remove(i.Id)) _selection.Add(i.Id); DrawOverlay(); SelectionChanged?.Invoke(); }
    internal void SelectForTest(IEnumerable<Item> items) => SelectOnly(items);
    public void SelectAll() { if (_page == null) return; Tool = Tool.Select; SelectOnly(_page.Items); }

    /// <summary>The topmost item at a point.</summary>
    private Item? HitItem(Point p)
    {
        if (_page == null) return null;
        double near = 6 / _zoom;
        // Asked for with every movement of the mouse, so nothing is sorted and only what is near and higher than the best so far is looked at closely.
        Item? best = null; int layer = -1;
        foreach (var i in _page.Items)
        {
            var r = i.Bounds; r.Inflate(near, near);
            if (!r.Contains(p)) continue;
            int l = PdfExport.Layer(i); if (best != null && (l < layer || l == layer && i.Z <= best.Z)) continue;
            if (i switch { StrokeItem s => s.Ink.HitTest(p, near * 2), ShapeItem s => s.Outline.StrokeContains(new Pen(Brushes.Black, s.Width + near * 2), p), _ => i.Bounds.Contains(p) }) (best, layer) = (i, l);
        }
        return best;
    }

    private Point[] Handles(Rect v)
    {
        List<Point> h = [v.TopLeft, v.TopRight, v.BottomRight, v.BottomLeft];
        if (Selected is [TextItem]) h.Add(new Point(v.Right, v.Y + v.Height / 2));
        return [.. h];
    }

    private int HandleAt(Point view)
    {
        if (_selection.Count == 0) return -1;
        var h = Handles(Padded(ToView(SelectionBounds)));
        return Array.FindIndex(h, p => (p - view).Length < (_penNear || _penActive ? 14 : 10));
    }
    private static Rect Padded(Rect r) { if (!r.IsEmpty) r.Inflate(5, 5); return r; }

    private Cursor? HandleCursor(Point view)
    {
        if (_crop != null)
            return CropEdges(view) switch { 3 or 12 => Cursors.SizeNWSE, 6 or 9 => Cursors.SizeNESW, 1 or 4 => Cursors.SizeWE, 2 or 8 => Cursors.SizeNS, 15 => Cursors.SizeAll, _ => Cursors.Arrow };
        return HandleAt(view) switch
        {
            0 or 2 => Cursors.SizeNWSE, 1 or 3 => Cursors.SizeNESW, 4 => Cursors.SizeWE,
            _ => _selection.Count > 0 && Padded(ToView(SelectionBounds)).Contains(view) ? Cursors.SizeAll : null
        };
    }

    private bool BeginSelectionDrag(Point view, int clicks)
    {
        _moved = false; _moveBy = default;
        int h = HandleAt(view);
        var b = SelectionBounds;
        if (h == 4) { _gesture = Gesture.TextWidth; _factor = 0; return true; }
        if (h >= 0)
        {
            _gesture = Gesture.Resize; _handle = h; _factor = 1;
            _anchor = h switch { 0 => b.BottomRight, 1 => b.BottomLeft, 2 => b.TopLeft, _ => b.TopRight };
            return true;
        }
        if (clicks >= 2 || !Padded(ToView(b)).Contains(view)) return false;
        if (_tool == Tool.Select)
        {
            if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) return false;
            // Something else on top of the selection, such as ink on a selected PDF page, can still be picked.
            if (HitItem(ToPage(view)) is { } hit && !_selection.Contains(hit.Id)) return false;
        }
        _gesture = Gesture.Move;
        return true;
    }

    /// <summary>
    /// Helps to move things exactly up, down or sideways. Up to the strength, in pixels on the screen, they stay on the line they started from. Between that
    /// and twice as much they catch up, so nothing jumps. A short way holds less, or nothing could be moved a little to the side.
    /// </summary>
    internal static Vector HoldStraight(Vector by, double strength)
    {
        if (!(strength > 0)) return by;
        bool level = Math.Abs(by.X) >= Math.Abs(by.Y); double along = Math.Abs(level ? by.X : by.Y), off = level ? by.Y : by.X, far = Math.Abs(off), hold = Math.Min(strength, along * 0.3);
        double left = far <= hold ? 0 : far < hold * 2 ? Math.Sign(off) * 2 * (far - hold) : off;
        return level ? new Vector(by.X, left) : new Vector(left, by.Y);
    }

    /// <summary>The way things are moved: Shift keeps them on a straight line, otherwise the setting helps with it.</summary>
    private Vector StraightMove(Vector v)
    {
        var s = _library.Settings; bool help = s.HoldMoves == HoldMoves.All || s.HoldMoves == HoldMoves.Pictures && Selected.Any(i => i is MediaItem);
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) v = Math.Abs(v.X) >= Math.Abs(v.Y) ? new Vector(v.X, 0) : new Vector(0, v.Y);
        else if (help) v = HoldStraight(v * _zoom, s.HoldMoveStrength) / _zoom;
        else { _onLine = false; return v; }
        _onLine = (v.X == 0) != (v.Y == 0); return v;
    }
    /// <summary>What is moved is exactly level with or above where it was, which a thin line shows.</summary>
    private bool _onLine;

    /// <summary>Keeps things from being dragged off the top or left edge, where they could not be reached.</summary>
    private Vector LimitMove(Vector v)
    {
        var b = SelectionBounds;
        return new Vector(Math.Max(v.X, Math.Min(0, -b.Left)), Math.Max(v.Y, Math.Min(0, -b.Top)));
    }

    private void PreviewTransform(Transform t)
    {
        t.Freeze(); _preview = t;
        foreach (var id in _selection) if (_visuals.TryGetValue(id, out var v)) v.Transform = t;
    }

    private void EndMove()
    {
        EndPreview();
        if (_moved && _moveBy.Length > 0.01) Replace(i => i.Move(_moveBy));
        _moved = false;
    }

    private void PreviewResize(Point p)
    {
        var b = SelectionBounds;
        var corner = _handle switch { 0 => b.TopLeft, 1 => b.TopRight, 2 => b.BottomRight, _ => b.BottomLeft };
        var d = corner - _anchor;
        if (d.LengthSquared < 0.01) return;
        // A drawing smaller than 8 units would be lost, so shrinking stops there.
        _factor = Math.Clamp((p - _anchor) * d / d.LengthSquared, Math.Min(1, 8 / d.Length), 40);
        PreviewTransform(new ScaleTransform(_factor, _factor, _anchor.X, _anchor.Y));
    }

    private void EndResize()
    {
        EndPreview();
        double f = _factor; var a = _anchor;
        if (Math.Abs(f - 1) > 0.002) Replace(i => i.Scale(a, f));
    }

    private void PreviewTextWidth(Point p)
    {
        if (Selected is not [TextItem t]) return;
        _factor = Math.Max(40, p.X - t.X);
        if (_visuals.TryGetValue(t.Id, out var v)) DrawItem(t with { W = _factor }, v);
    }

    private void EndTextWidth()
    {
        if (Selected is not [TextItem t]) return;
        if (_factor >= 40) Replace(i => ((TextItem)i) with { W = _factor }); else Redraw(t.Id);
    }

    private void EndPreview() { _preview = null; ResetPreview(); }

    private void Replace(Func<Item, Item> f)
    {
        var old = Selected; var now = old.Select(f).ToList();
        _page!.Change(old, now);
        SelectionChanged?.Invoke();
    }

    public void DeleteSelection()
    {
        var s = Selected;
        if (s.Count == 0) return;
        _selection.Clear();
        _page!.Change(s, []);
        DrawOverlay(); SelectionChanged?.Invoke();
    }

    public void BringToFront() { double z = _page!.NextZ(); Replace(i => i with { Z = z++ }); }
    public void SendToBack() { double z = _page!.LowestZ() - Selected.Count; Replace(i => i with { Z = z++ }); }

    public void Recolor(string color) => Recolor(color, null);
    /// <summary>Text only takes the colour, which for a texture is its average.</summary>
    public void Recolor(string color, Texture? texture)
    {
        if (_editor != null) { _editorLook = _editorLook.WithColor(color); _lookChanged = true; ShowEditorLook(); return; }
        Replace(i => i switch
        {
            StrokeItem s => s with { Color = color, Texture = texture }, ShapeItem s => s with { Color = color, Texture = texture }, TextItem t => t.WithColor(color), _ => i
        });
    }

    /// <summary>Changes the look of the text being typed, or of the selected text.</summary>
    public void Restyle(Func<TextItem, TextItem> f)
    {
        if (_editor != null) { _editorLook = f(_editorLook); ShowEditorLook(); }
        else Replace(i => i is TextItem t ? f(t) : i);
    }

    /// <summary>Text inside the selected PDF pages, limited to what the crop shows.</summary>
    public string SelectedPdfText()
    {
        try
        {
            return string.Join("\n\n", Selected.OfType<MediaItem>().Where(m => m.IsPdf)
                .Select(m => Pdf.Text(_library.AssetPath(m.Asset), m.Page, m.IsCropped ? m.Crop : null))).Trim();
        }
        catch (Exception e) when (e is IOException or InvalidDataException) { return ""; }
    }

    // ---- overlay --------------------------------------------------------------------

    private static readonly Brush Accent = Frozen("#2F6FDE"), AccentSoft = Frozen("#1A2F6FDE"), Dim = Frozen("#80262A22"), FoundBrush = Frozen("#80FFC400");
    private static readonly Pen Solid = FrozenPen(Accent, 1.4);
    private static readonly Pen StraightLine = FrozenPen(Accent, 1);
    private static readonly Brush TextBrush = Frozen("#592F6FDE");
    private static Pen FrozenPen(Brush b, double w) { var p = new Pen(b, w); p.Freeze(); return p; }

    private void DrawOverlay()
    {
        using var dc = _overlay.RenderOpen();
        if (_textSel is { } ts) foreach (var r in TextRects(ts)) dc.DrawRectangle(TextBrush, null, ToView(r));
        if (_found != null) foreach (var r in _found) dc.DrawRoundedRectangle(FoundBrush, null, ToView(r), 2, 2);
        if (_crop != null) { DrawCrop(dc); return; }

        var area = _library.Settings.Area; var back = Item.ParseColor(_page?.Paper.Color ?? "#FFFFFF");
        if (_gesture == Gesture.Lasso && _lassoPoints.Count > 1)
        {
            var g = new StreamGeometry();
            using (var c = g.Open()) { c.BeginFigure(_lassoPoints[0], true, true); c.PolyLineTo(_lassoPoints.Skip(1).ToList(), true, true); }
            area.Draw(dc, g, back);
        }
        if (_gesture == Gesture.CopyArea && (_lastView - _startView).Length > 5) area.Draw(dc, new Rect(_startView, _lastView), back);
        if (_gesture == Gesture.Marquee && (_lastView - _startView).Length > 5)
        {
            area.Draw(dc, new Rect(_startView, _lastView), back);
            double round = area.CornersNow == AreaCorners.Round ? 4 : 0;
            foreach (var i in _marquee) dc.DrawRoundedRectangle(area.Mark(), area.Line(), ToView(i.Bounds), round, round);
        }
        if (_gesture == Gesture.Space)
        {
            double y0 = ToView(_startPage).Y, y1 = y0 + _spaceBy * _zoom;
            dc.DrawRectangle(AccentSoft, null, new Rect(new Point(0, y0), new Point(ActualWidth, y1)));
            dc.DrawLine(Solid, new Point(0, y1), new Point(ActualWidth, y1));
        }
        DrawGlow(area, back);
        if (_selection.Count == 0) return;
        var b = SelectionBounds;
        if (_gesture == Gesture.TextWidth && Selected is [TextItem t] && _factor >= 40) b = (t with { W = _factor }).Bounds;
        if (_preview != null) b = _preview.TransformBounds(b);
        var v = Padded(ToView(b));
        if (_gesture == Gesture.Move && _moved && _onLine)
        {
            var from = Center(ToView(SelectionBounds)); var to = from + _moveBy * _zoom;
            dc.DrawLine(StraightLine, from, to); dc.DrawEllipse(Accent, null, from, 2.5, 2.5);
        }
        area.DrawFrame(dc, v, back);
        if (_gesture is Gesture.Move or Gesture.TextWidth) return;
        foreach (var h in Handles(v)) area.DrawGrip(dc, h);
    }

    private List<Item> _glowing = [];
    private Color _glowColor;
    /// <summary>With more than this selected, the frame has to do: every edge costs time while scrolling.</summary>
    private const int MostGlowing = 1500;
    /// <summary>Lies behind the ink and moves along with it, so it is only drawn again when something else is selected.</summary>
    private void DrawGlow(AreaLook look, Color paper)
    {
        var now = look.GlowNow && _selection.Count is > 0 and <= MostGlowing ? Selected.Where(i => i is StrokeItem or ShapeItem).ToList() : [];
        _glow.Transform = _preview;
        var color = look.GlowOn(paper);
        if (now.Count == _glowing.Count && (now.Count == 0 || color == _glowColor && now.Zip(_glowing).All(x => ReferenceEquals(x.First, x.Second)))) return;
        (_glowing, _glowColor) = (now, color); const double more = 6;
        var brush = new SolidColorBrush(color); brush.Freeze(); _glow.Children.Clear(); foreach (var key in _bands.Keys.Where(k => k.Item1 == _glow).ToList()) _bands.Remove(key);
        foreach (var i in now)
        {
            var v = new Layer(); BandFor(_glow, i).Children.Add(v); using var dc = v.RenderOpen();
            if (i is StrokeItem s)
            {
                var a = s.Ink.DrawingAttributes.Clone(); a.Color = color; a.Width += more; a.Height += more;
                // Pressure would make the edge thin where the ink is thin.
                if (!a.IgnorePressure) { double most = 0; for (int k = 2; k < s.Points.Length; k += 3) most = Math.Max(most, s.Points[k]); a.IgnorePressure = true; a.Width = a.Height = s.Width * (0.25 + 1.5 * most) + more; }
                // Only its rim shows, which is soft enough to need far fewer points than the ink.
                new System.Windows.Ink.Stroke(InkMath.Thin(s.Ink.StylusPoints, a.IgnorePressure ? 0 : s.Width, Math.Clamp(a.Width * 0.012, 0.05, 0.5)), a).Draw(dc);
            }
            else if (i is ShapeItem h) { var p = h.Pen.Clone(); p.Brush = brush; p.Thickness += more; p.Freeze(); dc.DrawGeometry(null, p, h.Outline); }
        }
        if (now.Count > 0) UpdateBands();
    }

    // ---- crop ------------------------------------------------------------------------

    private sealed class CropState(MediaItem item) { public MediaItem Item = item; public Rect Area = item.Bounds; public Rect Full = item.FullRect; }
    private CropState? _crop;
    private int _cropEdges;
    private Rect _cropStart;

    public bool IsCropping => _crop != null;

    /// <summary>Starts cropping the selected picture or PDF page. The whole page shows, including what an earlier crop hid.</summary>
    public void StartCrop()
    {
        if (Selected is not [MediaItem m]) return;
        _crop = new CropState(m);
        Redraw(m.Id); UpdateMedia(); UpdateCursor(); DrawOverlay(); SelectionChanged?.Invoke();
    }

    public void EndCrop(bool apply)
    {
        if (_crop is not { } c) return;
        _crop = null;
        var cropped = c.Item.CropTo(c.Area);
        if (apply && cropped != c.Item) _page!.Change([c.Item], [cropped]);
        else Redraw(c.Item.Id);
        _mediaTimer.Start(); UpdateCursor(); DrawOverlay(); SelectionChanged?.Invoke();
    }

    /// <summary>Copies the framed area and leaves the page as it was.</summary>
    public void CopyCrop()
    {
        if (_crop is not { } c) return;
        var part = c.Item.CropTo(c.Area);
        EndCrop(false);
        if (CopyItems([part])) Notice?.Invoke("Area copied. Press Ctrl+V to paste it.");
    }

    // Edges being dragged, as bits: left 1, top 2, right 4, bottom 8. All four means the whole frame.
    private int CropEdges(Point view)
    {
        var r = ToView(_crop!.Area);
        const double near = 14;
        if (view.X < r.Left - near || view.X > r.Right + near || view.Y < r.Top - near || view.Y > r.Bottom + near) return 0;
        int e = 0;
        if (Math.Abs(view.X - r.Left) < near) e |= 1; else if (Math.Abs(view.X - r.Right) < near) e |= 4;
        if (Math.Abs(view.Y - r.Top) < near) e |= 2; else if (Math.Abs(view.Y - r.Bottom) < near) e |= 8;
        return e == 0 ? 15 : e;
    }

    private void BeginCropDrag(Point view)
    {
        _cropEdges = CropEdges(view); _cropStart = _crop!.Area;
        // Dragging on the dimmed part, or across an uncropped page, draws a new frame.
        if (_cropEdges == 0 || _cropEdges == 15 && _cropStart == _crop.Full) _cropEdges = 16;
        _gesture = Gesture.Crop;
    }

    private void DragCrop(Point view)
    {
        var c = _crop; if (c == null) return;
        var d = ToPage(view) - _startPage; var r = _cropStart; var f = c.Full;
        const double min = 8;
        if (_cropEdges == 16)
        {
            if ((view - _startView).Length < 6) return;
            r = new Rect(_startPage, ToPage(view)); r.Intersect(f);
            if (!r.IsEmpty && r.Width >= min && r.Height >= min) c.Area = r;
            return;
        }
        if (_cropEdges == 15)
        {
            c.Area = new Rect(Math.Clamp(r.X + d.X, f.Left, f.Right - r.Width), Math.Clamp(r.Y + d.Y, f.Top, f.Bottom - r.Height), r.Width, r.Height);
            return;
        }
        double l = r.Left, t = r.Top, right = r.Right, b = r.Bottom;
        if ((_cropEdges & 1) != 0) l = Math.Clamp(l + d.X, f.Left, right - min);
        if ((_cropEdges & 4) != 0) right = Math.Clamp(right + d.X, l + min, f.Right);
        if ((_cropEdges & 2) != 0) t = Math.Clamp(t + d.Y, f.Top, b - min);
        if ((_cropEdges & 8) != 0) b = Math.Clamp(b + d.Y, t + min, f.Bottom);
        c.Area = new Rect(l, t, right - l, b - t);
    }

    private void DrawCrop(DrawingContext dc)
    {
        Rect f = ToView(_crop!.Full), r = ToView(_crop.Area);
        var g = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(f), new RectangleGeometry(r));
        dc.DrawGeometry(Dim, null, g);
        dc.DrawRectangle(null, FrozenPen(Brushes.White, 3), r); dc.DrawRectangle(null, Solid, r);
        double cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
        foreach (var p in new[] { r.TopLeft, r.TopRight, r.BottomLeft, r.BottomRight, new(cx, r.Top), new(cx, r.Bottom), new(r.Left, cy), new(r.Right, cy) })
            dc.DrawRectangle(Brushes.White, Solid, new Rect(p.X - 5, p.Y - 5, 10, 10));
    }

    // ---- clipboard ---------------------------------------------------------------------

    private const string Format = "BanaNotes.Items";

    public void Copy() { if (_crop != null) CopyCrop(); else if (_textSel != null) CopySelectedText(); else CopyItems(Selected); }
    public void Cut() { if (_crop == null && CopyItems(Selected)) DeleteSelection(); }

    /// <summary>The "Copy area" tool: takes whatever is inside the frame, with PDF pages and pictures cut to it.</summary>
    private void CopyArea(Rect area)
    {
        var parts = new List<Item>();
        foreach (var i in _page!.Items.OrderBy(i => i.Z))
        {
            if (!i.Bounds.IntersectsWith(area)) continue;
            if (i is MediaItem m)
            {
                var c = m.CropTo(area);
                if (c.Bounds.Width >= 2 && c.Bounds.Height >= 2 && area.IntersectsWith(c.Bounds)) parts.Add(c);
            }
            else if (area.Contains(Center(i.Bounds))) parts.Add(i);
        }
        if (parts.Count == 0) { Notice?.Invoke("Nothing in that area to copy."); return; }
        if (CopyItems(parts)) Notice?.Invoke("Area copied. Press Ctrl+V to paste it.");
    }

    private bool CopyItems(IReadOnlyList<Item> items)
    {
        if (items.Count == 0) return false;
        var data = new DataObject();
        data.SetData(Format, JsonSerializer.Serialize(items.ToArray(), Library.Json));
        if (items.All(i => i is TextItem)) data.SetText(string.Join("\n", items.Cast<TextItem>().Select(t => t.Text)));
        else if (Picture(items) is { } bmp) data.SetImage(bmp);
        // Asks Windows not to send copied notes to the online clipboard, if that is turned on.
        data.SetData("CanUploadToCloudClipboard", new MemoryStream(BitConverter.GetBytes(0)));
        return SetClipboard(data);
    }

    public bool CopyText(string text)
    {
        var data = new DataObject(); data.SetText(text);
        data.SetData("CanUploadToCloudClipboard", new MemoryStream(BitConverter.GetBytes(0)));
        return SetClipboard(data);
    }

    private bool SetClipboard(DataObject data)
    {
        try { Clipboard.SetDataObject(data, true); return true; }
        catch (COMException) { Notice?.Invoke("Another program is using the clipboard. Try again."); return false; }
    }

    /// <summary>A picture of the items, for pasting into other programs.</summary>
    internal BitmapSource? Picture(IReadOnlyList<Item> items)
    {
        var b = Rect.Empty; foreach (var i in items) b.Union(i.Bounds);
        if (b.IsEmpty || b.Width < 1 || b.Height < 1) return null;
        double k = Math.Min(2.5, Math.Sqrt(12e6 / (b.Width * b.Height)));
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen())
        {
            dc.PushTransform(new MatrixTransform(k, 0, 0, k, -b.X * k, -b.Y * k));
            FillPaper(dc, PaperNow, b, k);
            foreach (var i in items.OrderBy(PdfExport.Layer).ThenBy(i => i.Z))
                switch (i)
                {
                    case MediaItem m:
                        try
                        {
                            var path = _library.AssetPath(m.Asset); var f = m.FullRect;
                            dc.DrawImage(m.IsPdf ? Pdf.Render(path, m.Page, m.Crop, f.Width * k, f.Height * k) : Pictures.Part(Pictures.Load(path), m.Crop), m.Bounds);
                        }
                        catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or FileFormatException) { }
                        break;
                    case StrokeItem s:
                        dc.PushOpacity(s.Highlighter ? HighlighterOpacity : 1); s.Draw(dc); dc.Pop(); break;
                    case ShapeItem s: dc.DrawGeometry(null, s.Pen, s.Outline); break;
                    case TextItem t: t.Draw(dc); break;
                }
        }
        var r = new RenderTargetBitmap(Math.Max(1, (int)(b.Width * k)), Math.Max(1, (int)(b.Height * k)), 96, 96, PixelFormats.Pbgra32);
        r.Render(v); r.Freeze();
        return r;
    }

    public void Paste()
    {
        if (_page == null) return;
        EndCrop(false);
        try
        {
            if (Clipboard.GetData(Format) is string json) { PasteItems(JsonSerializer.Deserialize<Item[]>(json, Library.Json) ?? []); return; }
            if (Clipboard.ContainsFileDropList()) { InsertFiles(Clipboard.GetFileDropList().Cast<string>(), PastePoint()); return; }
            if (Clipboard.GetData("PNG") is MemoryStream png) { InsertPicture(png.ToArray(), ".png", PastePoint()); return; }
            if (Clipboard.GetImage() is { } img)
            {
                // Some programs leave the transparency channel empty, which would make the picture invisible.
                InsertPicture(Pictures.ToPng(new FormatConvertedBitmap(img, PixelFormats.Bgr32, null, 0)), ".png", PastePoint()); return;
            }
            if (Clipboard.ContainsText())
            {
                var p = PastePoint();
                var t = new TextItem { Text = Clipboard.GetText().Replace("\r\n", "\n").TrimEnd(), X = p.X, Y = p.Y, Size = _library.Settings.TextSize, Color = TextColorHere };
                if (t.Text.Length == 0) return;
                if (t.Bounds.Width > DefaultTextWidth) t = t with { W = DefaultTextWidth };
                PasteItems([t], p);
            }
        }
        catch (Exception e) when (e is COMException or JsonException or IOException or NotSupportedException or FileFormatException)
        { Notice?.Invoke("That couldn't be pasted."); }
    }

    private Point PastePoint()
    {
        var v = VisibleArea;
        return _lastPointed is { } p && v.Contains(p) ? p : new Point(v.X + v.Width * 0.3, v.Y + v.Height * 0.3);
    }

    private void PasteItems(IReadOnlyList<Item> items, Point? at = null)
    {
        if (items.Count == 0) return;
        var b = Rect.Empty; foreach (var i in items) b.Union(i.Bounds);
        var to = at ?? PastePoint();
        // Repeated pastes step down and right instead of hiding each other exactly.
        while (_page!.Items.Any(i => Math.Abs(i.Bounds.X - to.X) < 2 && Math.Abs(i.Bounds.Y - to.Y) < 2)) to += new Vector(18, 18);
        double z = _page.NextZ();
        var fresh = items.OrderBy(i => i.Z).Select(i => i.Move(to - b.TopLeft) with { Id = Guid.NewGuid(), Z = z++ }).ToList();
        Tool = Tool.Select;
        _page.Change([], fresh);
        SelectOnly(fresh);
    }

    public void Duplicate()
    {
        var s = Selected;
        if (s.Count > 0) PasteItems(s, SelectionBounds.TopLeft + new Vector(18, 18));
    }

    // ---- inserting files -------------------------------------------------------------------

    private static readonly string[] PictureTypes = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".heic"];

    public async void InsertFiles(IEnumerable<string> files, Point? at = null) => await InsertFilesAsync(files, at);
    public async Task InsertFilesAsync(IEnumerable<string> files, Point? at = null)
    {
        foreach (var f in files.ToList())
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            try
            {
                if (ext == ".pdf") await InsertPdf(f);
                else if (PictureTypes.Contains(ext)) { InsertPicture(await File.ReadAllBytesAsync(f), ext, at ?? PastePoint()); if (at != null) at = at.Value + new Vector(24, 24); }
                else Notice?.Invoke($"{Path.GetFileName(f)} isn't a PDF or picture. In Word or PowerPoint, save it as a PDF first.");
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or FileFormatException or COMException)
            {
                Notice?.Invoke(e is InvalidDataException ? $"{Path.GetFileName(f)}: {e.Message}" : $"{Path.GetFileName(f)} can't be opened.");
            }
        }
    }

    /// <summary>Adds every page of a PDF below what is already on the page.</summary>
    public async Task InsertPdf(string file)
    {
        var page = _page; if (page == null) return;
        var (asset, sizes) = await Task.Run(() =>
        {
            Pdf.PageSizes(file); // Checks that it can be read before anything is stored.
            var name = _library.AddAsset(File.ReadAllBytes(file), ".pdf");
            Pdf.Forget(file); // From here on only the copy is used.
            return (name, Pdf.PageSizes(_library.AssetPath(name)));
        });
        double y = page.Items.Select(i => i.Bounds.Bottom + 32).DefaultIfEmpty(0).Max(); y = Math.Max(y, PaperTop);
        // PDF pages stay beneath any ink, in reading order.
        double z = page.NextZ(), top = y;
        var items = new List<Item>();
        for (int i = 0; i < sizes.Count; i++)
        {
            // Slides and posters larger than A4 are fitted to the same width, so pages line up.
            double k = Math.Min(1, 794 / sizes[i].Width);
            items.Add(new MediaItem { Asset = asset, Page = i, X = TitleX, Y = y, W = sizes[i].Width * k, H = sizes[i].Height * k, Z = z++ });
            y += sizes[i].Height * k + 16;
        }
        page.Change([], items);
        // Large files take a moment. They go to the page they were meant for, also if another one is open by now.
        if (_page == page) ScrollTo(_x, top - 40);
        Notice?.Invoke(sizes.Count == 1 ? "1 page added." : $"{sizes.Count} pages added.");
    }

    private void InsertPicture(byte[] data, string ext, Point at)
    {
        // Formats Windows may not always be able to open are stored as PNG.
        if (ext is not (".png" or ".jpg" or ".jpeg"))
        {
            var tmp = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ext);
            File.WriteAllBytes(tmp, data);
            try { data = Pictures.ToPng(Pictures.Load(tmp)); ext = ".png"; } finally { File.Delete(tmp); }
        }
        var name = _library.AddAsset(data, ext);
        var b = Pictures.Load(_library.AssetPath(name));
        double w = b.PixelWidth / VisualTreeHelper.GetDpi(this).DpiScaleX, h = b.PixelHeight / VisualTreeHelper.GetDpi(this).DpiScaleX;
        double k = Math.Min(1, Math.Min(640 / w, 900 / h));
        PasteItems([new MediaItem { Asset = name, X = at.X, Y = at.Y, W = w * k, H = h * k }], at);
    }

    protected override void OnDragOver(DragEventArgs e)
    { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && _page != null ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; }
    protected override void OnDrop(DragEventArgs e)
    { if (e.Data.GetData(DataFormats.FileDrop) is string[] f) InsertFiles(f, ToPage(e.GetPosition(this))); e.Handled = true; }

    // ---- typed text --------------------------------------------------------------------------

    private const double DefaultTextWidth = 640;
    private TextBox? _editor;
    private TextItem? _editing;
    private TextItem _editorLook = new();
    private Point _editorAt;
    private bool _lookChanged;

    public bool IsTyping => _editor != null;
    /// <summary>Puts the keyboard back where it belongs after a panel or number box had it.</summary>
    public void ReturnFocus() => Dispatcher.BeginInvoke(() => { if (_editor != null) _editor.Focus(); else Focus(); }, System.Windows.Threading.DispatcherPriority.Input);
    public string SelectedColor => _editor != null ? _editorLook.Color : Selected.Select(i => i switch { StrokeItem s => s.Color, ShapeItem s => s.Color, TextItem t => t.Color, _ => null }).FirstOrDefault(c => c != null) ?? "#1B1B1B";
    public Texture? SelectedTexture => _editor != null ? null : Selected.Select(i => (i as StrokeItem)?.Texture ?? (i as ShapeItem)?.Texture).FirstOrDefault(t => t != null);
    public TextItem TextLook => _editor != null ? _editorLook : Selected.OfType<TextItem>().FirstOrDefault() ?? _editorLook;

    private void StartText(Point at) => OpenEditor(null, new TextItem
    { X = Math.Max(0, at.X), Y = Math.Max(0, at.Y - _library.Settings.TextSize * 0.7), Size = _library.Settings.TextSize, Color = TextColorHere });

    /// <summary>The chosen text colour, unless it would vanish against this page.</summary>
    private string TextColorHere
    {
        get
        {
            var c = _library.Settings.TextColor; var p = _page!.Paper;
            return Math.Abs(Paper.Brightness(Item.ParseColor(c)) - Paper.Brightness(Item.ParseColor(p.Color))) < 0.18 ? p.Ink : c;
        }
    }

    internal Item? HitForTest(Point page) => HitItem(page);
    internal void StartTextForTest(Point at) => StartText(at);
    internal void TypeForTest(string text) => _editor!.Text = text;

    private void EditText(TextItem t, Point? caret = null) => OpenEditor(t, t, caret);

    private void OpenEditor(TextItem? existing, TextItem look, Point? caret = null)
    {
        ClearSelection();
        _editing = existing; _editorLook = look; _editorAt = new Point(look.X, look.Y);
        var box = new TextBox { Text = look.Text, AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.Wrap, MinWidth = 40, UndoLimit = 500 };
        box.SetResourceReference(StyleProperty, "CanvasTextBox");
        box.FontFamily = look.Family; box.CaretBrush = Frozen(_page!.Paper.Ink);
        // The text box insets its text by two units.
        Canvas.SetLeft(box, look.X - 2); Canvas.SetTop(box, look.Y);
        box.SizeChanged += (_, _) => SelectionChanged?.Invoke();
        box.TextChanged += (_, _) => Typed?.Invoke();
        box.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { CommitText(); Focus(); e.Handled = true; } };
        _editor = box; _ui.Children.Add(box);
        ShowEditorLook();
        if (existing != null && _visuals.TryGetValue(existing.Id, out var v)) v.Opacity = 0;
        if (caret is { } c) { UpdateLayout(); box.Focus(); box.CaretIndex = CaretAt(box, c); }
        else Dispatcher.BeginInvoke(() => { box.Focus(); box.CaretIndex = box.Text.Length; }, System.Windows.Threading.DispatcherPriority.Input);
        SelectionChanged?.Invoke();
    }

    private void ShowEditorLook()
    {
        if (_editor == null) return;
        _editor.FontSize = _editorLook.Size; _editor.FontWeight = _editorLook.Bold ? FontWeights.Bold : FontWeights.Normal;
        _editor.Foreground = _editor.CaretBrush = Frozen(_editorLook.Color);
        if (_editorLook.W > 0) { _editor.Width = _editorLook.W + 4; _editor.MaxWidth = double.PositiveInfinity; }
        else _editor.MaxWidth = DefaultTextWidth + 4;
        SelectionChanged?.Invoke();
    }

    /// <summary>Something was typed, or typing ended. Until then the text isn't on the page, but it can be saved with it.</summary>
    public event Action? Typed;
    /// <summary>The text being typed as it would be on the page, and the item it stands for.</summary>
    internal (Guid Of, TextItem? Now)? Typing => _editor is not { } box || _page == null ? null : (_editorLook.Id, Written(box) is { Text.Length: > 0 } t ? _editing != null ? t : t with { Z = _page.NextZ() } : null);
    private TextItem Written(TextBox box)
    {
        var text = box.Text.Replace("\r\n", "\n").TrimEnd();
        return _editorLook with { Text = text, Runs = TextRun.Follow(_editorLook.Runs, _editorLook.Text, text) };
    }

    /// <summary>Puts what was typed onto the page. Empty text removes the box.</summary>
    public void CommitText()
    {
        if (_editor is not { } box) return;
        Typed?.Invoke();
        var old = _editing; _editor = null; _editing = null;
        _ui.Children.Remove(box);
        if (old != null && _visuals.TryGetValue(old.Id, out var v)) v.Opacity = 1;
        var t = Written(box);
        if (t.W == 0 && t.Bounds.Width > DefaultTextWidth) t = t with { W = DefaultTextWidth };
        // What was just used is the start for the next text. Colours forced by the page are not.
        if (old == null) { _library.Settings.TextSize = t.Size; if (_lookChanged) _library.Settings.TextColor = t.Color; }
        _lookChanged = false;
        if (t.Text.Length == 0) { if (old != null) _page?.Change([old], []); }
        else if (old == null) _page?.Change([], [t with { Id = Guid.NewGuid(), Z = _page.NextZ() }]);
        else if (t != old) _page?.Change([old], [t]);
        SelectionChanged?.Invoke();
    }

    // ---- title ---------------------------------------------------------------------------------

    private readonly TextBox _title = new() { FontSize = TitleSize, MinWidth = 420, MaxLength = 200 };
    private readonly TextBlock _titleHint = new() { Text = "Page title", FontSize = TitleSize, Foreground = Frozen("#A3A89E"), IsHitTestVisible = false };
    private readonly TextBlock _date = new() { FontSize = 12.5, Foreground = Frozen("#6B7066"), IsHitTestVisible = false };
    private bool _showingTitle;

    public event Action? TitleEdited;

    private void BuildTitle()
    {
        _title.SetResourceReference(StyleProperty, "CanvasTextBox");
        _title.FontFamily = _titleHint.FontFamily = _date.FontFamily = TextItem.Usual;
        System.Windows.Automation.AutomationProperties.SetName(_title, "Page title");
        Canvas.SetLeft(_title, TitleX - 2); Canvas.SetTop(_title, TitleY);
        Canvas.SetLeft(_titleHint, TitleX); Canvas.SetTop(_titleHint, TitleY);
        Canvas.SetLeft(_date, TitleX); Canvas.SetTop(_date, TitleY + 44);
        _ui.Children.Add(_titleHint); _ui.Children.Add(_title); _ui.Children.Add(_date);
        _title.TextChanged += (_, _) =>
        {
            _titleHint.Visibility = _title.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_showingTitle || _page == null) return;
            _page.SetTitle(_title.Text); TitleEdited?.Invoke();
        };
        _title.PreviewKeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Escape) { Focus(); e.Handled = true; } };
        _title.GotKeyboardFocus += (_, _) => { CommitText(); ClearSelection(); };
    }

    public void ShowTitle()
    {
        _showingTitle = true;
        _title.Text = _page?.Title ?? "";
        _date.Text = _page?.Created.ToString("dddd d MMMM yyyy, HH:mm") ?? "";
        _ui.Visibility = _page == null ? Visibility.Collapsed : Visibility.Visible;
        ShowTitleColors();
        _showingTitle = false;
    }

    private void ShowTitleColors()
    {
        if (_page?.Paper is not { } p) return;
        _title.Foreground = _title.CaretBrush = Frozen(p.Ink);
        var soft = new SolidColorBrush(Paper.Mix(Item.ParseColor(p.Color), Item.ParseColor(p.Ink), 0.62)); soft.Freeze();
        _date.Foreground = soft; _titleHint.Foreground = soft; _titleHint.Opacity = 0.7;
    }

    public void FocusTitle() { _title.Focus(); _title.SelectAll(); }

    // ---- search results --------------------------------------------------------------------------

    private List<Rect>? _found;

    /// <summary>Scrolls to a search result and marks the words.</summary>
    public void ShowFound(Guid id, string query)
    {
        if (_page?.Find(id) is not { } item) return;
        var marks = new List<Rect>();
        if (item is MediaItem { IsPdf: true } m)
        {
            var f = m.FullRect;
            try
            {
                foreach (var r in Pdf.Find(_library.AssetPath(m.Asset), m.Page, query))
                {
                    var p = new Rect(f.X + r.X * f.Width, f.Y + r.Y * f.Height, r.Width * f.Width, r.Height * f.Height);
                    if (p.IntersectsWith(m.Bounds)) marks.Add(p);
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException) { }
        }
        if (marks.Count == 0) marks.Add(item is TextItem ? item.Bounds : new Rect(item.Bounds.TopLeft, new Size(item.Bounds.Width, Math.Min(40, item.Bounds.Height))));
        _found = marks;
        Reveal(marks[0]);
        DrawOverlay();
    }
}
