using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BanaNotes;

/// <summary>The mouse as a pointer, like on the Windows desktop: it selects text and things while the pen writes. And the colour pipette.</summary>
public sealed partial class NoteCanvas
{
    private long _lastPen = -1000;
    /// <summary>A pen moves the mouse pointer along with it. Mouse messages this soon after the pen are only that.</summary>
    internal bool PenJustUsed => Environment.TickCount64 - _lastPen < 300;

    private void SawPen()
    {
        _lastPen = Environment.TickCount64;
        if (_library.Settings.PenSeen) return;
        _library.Settings.PenSeen = true; UpdateCursor();
    }

    private bool MouseOnlySelects => _tool is Tool.Pen or Tool.Eraser && _library is { Settings: { PenSeen: true, MouseDraws: false } };
    /// <summary>True when the mouse, not a pen, is over the page and should point rather than draw.</summary>
    private bool Pointing => !_penActive && !_penNear && _crop == null && !_spaceHeld && (_tool == Tool.Select || MouseOnlySelects);

    // ---- what is under the pointer -----------------------------------------------------

    private enum Over { Nothing, Handle, Selected, Letters, TextEdge, Text, Thing, PdfPage }

    private (Over what, Item? item, int letter) Under(Point view)
    {
        if (HandleAt(view) >= 0) return (Over.Handle, null, -1);
        var p = ToPage(view); var hit = HitItem(p);
        // Highlighted text can still be selected; ink on top of text is picked when pointed at exactly.
        if (hit is null or MediaItem or StrokeItem { Highlighter: true } && LetterAt(p) is ({ } page, >= 0) l) return (Over.Letters, page, l.Item2);
        if (_selection.Count > 0 && Padded(ToView(SelectionBounds)).Contains(view) && (hit == null || _selection.Contains(hit.Id))) return (Over.Selected, hit, -1);
        switch (hit)
        {
            case null: return (Over.Nothing, null, -1);
            case TextItem t:
                var inner = ToView(t.Bounds); double edge = Math.Min(5, Math.Min(inner.Width, inner.Height) / 4); inner.Inflate(-edge, -edge);
                return (inner.Contains(view) ? Over.Text : Over.TextEdge, t, -1);
            case MediaItem { IsPdf: true }: return (Over.PdfPage, hit, -1);
            default: return (Over.Thing, hit, -1);
        }
    }

    private Cursor PointerCursor(Point view) => Under(view) switch
    {
        (Over.Handle, _, _) => HandleCursor(view) ?? SelectCursor,
        (Over.Letters or Over.Text, _, _) => Cursors.IBeam,
        (Over.Selected or Over.TextEdge, _, _) => Cursors.SizeAll,
        _ => SelectCursor
    };

    // ---- pressing, dragging, letting go -------------------------------------------------

    private bool _double;
    private int _editFrom;
    private List<Item> _marquee = [];

    private void BeginPointer(Point view, int clicks)
    {
        var (over, item, letter) = Under(view);
        bool add = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
        bool hadText = _textSel != null;
        _textSel = null; _double = clicks >= 2; _moved = false; _moveBy = default; _marquee = [];
        if (hadText) SelectionChanged?.Invoke();
        if (over == Over.Handle) { BeginSelectionDrag(view, 1); return; }
        // Double-clicking and keeping the button down draws a selection frame anywhere, also on top of text and PDFs.
        if (_double) { if (!add) ClearSelection(); _gesture = Gesture.Marquee; return; }
        if (add && item != null && over is not (Over.Letters or Over.PdfPage)) { Toggle(item); return; }
        switch (over)
        {
            case Over.Letters:
                ClearSelection(); _gesture = Gesture.SelectText;
                var m = (MediaItem)item!; var map = Letters(m)!;
                int from = map.Gap(InPage(m, _startPage), m.Crop, Aspect(m));
                _textSel = new TextSelection(m.Id, map, from, from); break;
            case Over.Selected or Over.TextEdge:
                if (over == Over.TextEdge) SelectOnly([item!]);
                _gesture = Gesture.Move; break;
            case Over.Text:
                EditText((TextItem)item!, view); _editFrom = _editor!.CaretIndex; _gesture = Gesture.EditText; break;
            case Over.Thing: SelectOnly([item!]); _gesture = Gesture.Move; break;
            default:
                if (!add) ClearSelection();
                _gesture = Gesture.Marquee; break;
        }
    }

    private void DragPointer(Point view)
    {
        switch (_gesture)
        {
            case Gesture.Marquee:
                _marquee = (view - _startView).Length > 5 ? InFrame(new Rect(_startPage, ToPage(view))) : []; break;
            case Gesture.SelectText when _textSel is { } t && _page!.Find(t.Item) is MediaItem m:
                _textSel = t with { To = t.Map.Gap(InPage(m, ToPage(view)), m.Crop, Aspect(m)) }; break;
            case Gesture.EditText when _editor is { } box:
                int at = CaretAt(box, view); box.Select(Math.Min(at, _editFrom), Math.Abs(at - _editFrom)); break;
        }
    }

    /// <summary>What a frame selects.</summary>
    private List<Item> InFrame(Rect area) => _page!.Items.Where(i => AreaLook.Takes(_library.Settings.Area.Frame, area, i)).ToList();

    private void EndMarquee(Rect area, bool dragged)
    {
        _marquee = [];
        if (dragged) { AddToSelection(InFrame(area)); return; }
        if (!Pointing) return;
        // A click without dragging.
        if (_double)
        {
            if (_closedMenu) return;
            if (LetterAt(_startPage) is ({ } m, >= 0) l)
            {
                var map = Letters(m)!; var (a, b) = map.Word(l.Item2);
                _textSel = new TextSelection(m.Id, map, a, b); SelectionChanged?.Invoke(); return;
            }
            switch (HitItem(_startPage)) { case TextItem t: EditText(t, _startView); break; case null or MediaItem { IsPdf: true }: StartText(_startPage); break; }
        }
        else if (HitItem(_startPage) is MediaItem { IsPdf: true } page) SelectOnly([page]);
    }

    private void EndSelectText()
    {
        if (_textSel is not { } t) return;
        if (t.From != t.To) { SelectionChanged?.Invoke(); return; }
        _textSel = null;
        // Just a click: picks the page, as anywhere else on it.
        if (_page!.Find(t.Item) is { } page) SelectOnly([page]);
    }

    private static int CaretAt(TextBox box, Point canvasPoint)
    {
        var canvas = (UIElement)VisualTreeHelper.GetParent(box); var host = (UIElement)VisualTreeHelper.GetParent(canvas);
        var p = host.TranslatePoint(canvasPoint, box);
        int i = box.GetCharacterIndexFromPoint(p, true);
        if (i < 0) return box.Text.Length;
        var r = box.GetRectFromCharacterIndex(i); var end = box.GetRectFromCharacterIndex(i, true);
        bool lineBreak = i < box.Text.Length && box.Text[i] is '\r' or '\n';
        return !lineBreak && i < box.Text.Length && p.X > (r.X + end.X) / 2 ? i + 1 : i;
    }

    // ---- selecting text in PDFs -----------------------------------------------------------

    /// <summary>Selected letters, as gaps between them. To may be before From.</summary>
    private sealed record TextSelection(Guid Item, PdfText Map, int From, int To)
    {
        public int A => Math.Min(From, To);
        public int B => Math.Max(From, To);
    }
    private TextSelection? _textSel;
    private readonly Dictionary<(string, int), PdfText?> _letters = [];

    public bool HasTextSelection => _textSel is { } t && t.From != t.To && _gesture != Gesture.SelectText;
    public string SelectedText => _textSel is { } t ? t.Map.Text(t.A, t.B) : "";
    public void ClearTextSelection() { if (_textSel == null) return; _textSel = null; DrawOverlay(); SelectionChanged?.Invoke(); }
    public void CopySelectedText() { if (SelectedText is { Length: > 0 } s && CopyText(s)) Notice?.Invoke("Text copied."); }

    /// <summary>The letters of a PDF page. The first time they are read in the background, and null until then.</summary>
    private PdfText? Letters(MediaItem m)
    {
        var key = (m.Asset, m.Page);
        if (_letters.TryGetValue(key, out var known)) return known;
        if (_letters.Count > 60) _letters.Clear();
        _letters[key] = null;
        var path = _library.AssetPath(m.Asset);
        Task.Run(() =>
        {
            try { return Pdf.Letters(path, m.Page); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return new PdfText([], []); }
        }).ContinueWith(t => { if (_letters.ContainsKey(key)) _letters[key] = t.Result; }, TaskScheduler.FromCurrentSynchronizationContext());
        return null;
    }

    private static Point InPage(MediaItem m, Point p) { var f = m.FullRect; return new((p.X - f.X) / f.Width, (p.Y - f.Y) / f.Height); }
    private static double Aspect(MediaItem m) { var f = m.FullRect; return f.Height / f.Width; }

    private (MediaItem? page, int letter) LetterAt(Point p)
    {
        var top = _page?.Items.OfType<MediaItem>().Where(i => i.Bounds.Contains(p)).MaxBy(i => i.Z);
        if (top is not { IsPdf: true } || Letters(top) is not { } map) return (null, -1);
        var f = top.FullRect;
        return (top, map.At(InPage(top, p), 5 / _zoom / f.Width, 1 / _zoom / f.Height));
    }

    private IEnumerable<Rect> TextRects(TextSelection t)
    {
        if (_page?.Find(t.Item) is not MediaItem m) yield break;
        var f = m.FullRect;
        foreach (var r in t.Map.Lines(t.A, t.B))
        {
            var p = new Rect(f.X + r.X * f.Width, f.Y + r.Y * f.Height, r.Width * f.Width, r.Height * f.Height); p.Intersect(m.Bounds);
            if (!p.IsEmpty) yield return p;
        }
    }

    // ---- pipette ------------------------------------------------------------------------------

    private Action<string>? _pick;
    private BitmapSource? _pickShot;
    private double _pickScale;

    public bool IsPicking => _pick != null;

    /// <summary>The next click or tap on the page passes the colour under it to <paramref name="picked"/>.</summary>
    public void StartPicking(Action<string> picked)
    {
        CancelGesture(); EndCrop(false);
        _pick = picked; _pickShot = null; _ui.IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(_cursor, BitmapScalingMode.NearestNeighbor);
        UpdateCursor();
        Notice?.Invoke("Click or tap a colour on the page. Esc cancels.");
    }

    public void StopPicking(Point? at)
    {
        if (_pick is not { } done) return;
        var color = at is { } p ? ColorAt(p) : null;
        _pick = null; _pickShot = null; _ui.IsHitTestVisible = true;
        RenderOptions.SetBitmapScalingMode(_cursor, BitmapScalingMode.Unspecified);
        DrawCursor(null, false); UpdateCursor();
        if (color is { } c) done($"#{c.R:X2}{c.G:X2}{c.B:X2}");
    }

    /// <summary>The page as it looks on screen, without frames and cursors.</summary>
    private BitmapSource PickShot()
    {
        if (_pickShot != null) return _pickShot;
        _pickScale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double overlay = _overlay.Opacity, cursor = _cursor.Opacity;
        _overlay.Opacity = _cursor.Opacity = 0;
        var off = VisualTreeHelper.GetOffset(this);
        var b = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling((ActualWidth + off.X) * _pickScale)), Math.Max(1, (int)Math.Ceiling((ActualHeight + off.Y) * _pickScale)),
            96 * _pickScale, 96 * _pickScale, PixelFormats.Pbgra32);
        b.Render(this); b.Freeze();
        _overlay.Opacity = overlay; _cursor.Opacity = cursor;
        return _pickShot = b;
    }

    private (int x, int y) PickPixel(Point view, BitmapSource b)
    {
        var off = VisualTreeHelper.GetOffset(this);
        return (Math.Clamp((int)((view.X + off.X) * _pickScale), 0, b.PixelWidth - 1), Math.Clamp((int)((view.Y + off.Y) * _pickScale), 0, b.PixelHeight - 1));
    }

    private Color? ColorAt(Point view)
    {
        if (view.X < 0 || view.Y < 0 || view.X >= ActualWidth || view.Y >= ActualHeight) return null;
        var b = PickShot(); var (x, y) = PickPixel(view, b);
        var px = new byte[4]; b.CopyPixels(new Int32Rect(x, y, 1, 1), px, 4, 0);
        return Color.FromRgb(px[2], px[1], px[0]);
    }

    /// <summary>A magnifier next to the pointer, with a thick ring in the colour that a click would take.</summary>
    private void DrawLoupe(DrawingContext dc, Point at)
    {
        if (ColorAt(at) is not { } color) return;
        var b = PickShot(); var (x, y) = PickPixel(at, b);
        const int half = 6; const double r = 46;
        var c = new Point(at.X + (at.X > ActualWidth - 140 ? -70 : 70), at.Y + (at.Y < 140 ? 70 : -70));
        double cell = 2 * r / (2 * half + 1);
        int l = Math.Max(0, x - half), t = Math.Max(0, y - half), rr = Math.Min(b.PixelWidth, x + half + 1), bb = Math.Min(b.PixelHeight, y + half + 1);
        dc.DrawEllipse(Brushes.White, null, c, r, r);
        dc.PushClip(new EllipseGeometry(c, r, r));
        dc.DrawImage(new CroppedBitmap(b, new Int32Rect(l, t, rr - l, bb - t)), new Rect(c.X - r + (l - x + half) * cell, c.Y - r + (t - y + half) * cell, (rr - l) * cell, (bb - t) * cell));
        dc.Pop();
        dc.DrawRectangle(null, FrozenPen(Brushes.White, 3), new Rect(c.X - cell / 2 - 1, c.Y - cell / 2 - 1, cell + 2, cell + 2));
        dc.DrawRectangle(null, FrozenPen(Brushes.Black, 1), new Rect(c.X - cell / 2 - 1, c.Y - cell / 2 - 1, cell + 2, cell + 2));
        var fill = new SolidColorBrush(color); fill.Freeze();
        dc.DrawEllipse(null, FrozenPen(fill, 11), c, r + 5, r + 5);
        dc.DrawEllipse(null, FrozenPen(RingBrush, 1), c, r + 11, r + 11); dc.DrawEllipse(null, FrozenPen(Brushes.White, 1), c, r - 0.5, r - 0.5);
        foreach (var pen in new[] { FrozenPen(Brushes.White, 3), FrozenPen(RingBrush, 1.2) })
        { dc.DrawLine(pen, new(at.X - 7, at.Y), new(at.X + 7, at.Y)); dc.DrawLine(pen, new(at.X, at.Y - 7), new(at.X, at.Y + 7)); }
    }
}
