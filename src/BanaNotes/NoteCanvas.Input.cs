using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace BanaNotes;

/// <summary>The tools: what pen and mouse movement does.</summary>
public sealed partial class NoteCanvas
{
    private enum Gesture { None, Ink, Erase, Lasso, Marquee, Move, Resize, TextWidth, Shape, Pan, Space, CopyArea, Crop, SelectText, EditText, Pick }

    private Tool _tool = Tool.Pen;
    private Gesture _gesture;
    private bool _penActive, _penNear, _spaceHeld;
    private Point _startView, _lastView, _startPage;
    /// <summary>Where a paste goes: the last place pointed at.</summary>
    private Point? _lastPointed;

    /// <summary>A pen or mouse button went down on the page; open menus should close.</summary>
    public event Action? InteractionStarted;
    public event Action? ToolChanged;
    /// <summary>Right-click on the page.</summary>
    public event Action? MenuRequested;
    /// <summary>A short message for the user.</summary>
    public event Action<string>? Notice;

    public Tool Tool
    {
        get => _tool;
        set
        {
            CommitText(); EndCrop(false);
            if (value is not (Tool.Select or Tool.Lasso)) ClearSelection();
            _tool = value;
            UpdateCursor(); ToolChanged?.Invoke();
        }
    }

    private PenPreset Preset => _library.Settings.Pens[Math.Clamp(_library.Settings.Pen, 0, _library.Settings.Pens.Count - 1)];

    // ---- mouse ---------------------------------------------------------------

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (!ReferenceEquals(e.OriginalSource, this)) return;
        var at = e.GetPosition(this);
        if (_penActive || _penNear && PenJustUsed) { e.Handled = true; return; }
        _penNear = false; StopMotion();
        if (e.ChangedButton == MouseButton.Right)
        {
            if (_pick != null) { StopPicking(null); e.Handled = true; return; }
            InteractionStarted?.Invoke(); Focus(); CommitText();
            if (HasTextSelection) { MenuRequested?.Invoke(); e.Handled = true; return; }
            if (_gesture != Gesture.None || _crop != null) return;
            _lastPointed = ToPage(at);
            var hit = HitItem(ToPage(at));
            if (hit != null && !_selection.Contains(hit.Id)) SelectOnly([hit]);
            else if (hit == null) ClearSelection();
            MenuRequested?.Invoke();
            e.Handled = true;
            return;
        }
        if (_gesture != Gesture.None) return;
        CaptureMouse();
        if (e.ChangedButton == MouseButton.Middle) { InteractionStarted?.Invoke(); StartPan(at); }
        else if (e.ChangedButton == MouseButton.Left) Begin(new(at, 0.5f), false, false, e.ClickCount);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_penActive || _penNear && PenJustUsed) return;
        var at = e.GetPosition(this);
        // The app sometimes repeats the last position by itself. After the pen, only a mouse that really moves shows its pointer.
        if (_penLeft is { } left && (at - left).Length < 1) return;
        _penLeft = null; _penNear = false;
        if (_gesture != Gesture.None && IsMouseCaptured) Continue([new(at, 0.5f)]);
        else if (ReferenceEquals(e.OriginalSource, this)) HoverAt(at);
        DrawCursor(ReferenceEquals(e.OriginalSource, this) || IsMouseCaptured ? at : null, false);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (_penActive || !IsMouseCaptured) return;
        if (e.ChangedButton is MouseButton.Left or MouseButton.Middle)
        {
            Finish(new(e.GetPosition(this), 0.5f));
            ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (!_penActive && _gesture != Gesture.None) CancelGesture();
    }

    protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); if (!_penNear) DrawCursor(null, false); }

    /// <summary>Space held down turns any tool into the hand.</summary>
    public void HoldSpace(bool held)
    {
        if (_spaceHeld == held) return;
        _spaceHeld = held; UpdateCursor();
    }

    // ---- pen (called by PenInput) --------------------------------------------

    internal void PenDown(PenSample s, bool eraser, bool button)
    {
        StopMotion();
        if (_gesture != Gesture.None) CancelGesture();
        _penActive = _penNear = true; SawPen(); LastPenPressure = s.Pressure; _guess.Reset(); Learn([s]);
        if (Window.GetWindow(this) is { IsActive: false } w) w.Activate();
        Begin(s, eraser, button, 1);
        DrawCursor(s.At, eraser); FlushWet();
    }

    internal void PenMove(List<PenSample> s)
    {
        if (!_penActive || s.Count == 0) return;
        _lastPen = Environment.TickCount64;
        LastPenPressure = s[^1].Pressure; Learn(s);
        Continue(s); DrawCursor(s[^1].At, _gesture == Gesture.Erase); FlushWet();
    }

    internal void PenUp(PenSample s) { if (!_penActive) return; _lastPen = Environment.TickCount64; try { Finish(s); } finally { _penActive = false; } }
    internal void PenCancel() { _penActive = false; CancelGesture(); }
    internal void PenHover(Point at, bool eraser, double time = 0) { _penNear = true; SawPen(); Learn([new(at, 0) { Time = time }]); HoverAt(at); if (_gesture == Gesture.None) OpenWet(Preset); DrawCursor(at, eraser); FlushWet(); }
    internal void PenLeave() { _penNear = false; _guess.Reset(); _penLeft = Mouse.GetPosition(this); DrawCursor(null, false); FlushWet(); }
    /// <summary>Where the mouse pointer was when the pen was lifted away, until the mouse moves.</summary>
    private Point? _penLeft;

    /// <summary>The newest pressure reading, or null until a pen has touched the page.</summary>
    public float? LastPenPressure { get; private set; }

    private long _lastTap; private Point _lastTapAt;

    // ---- gestures --------------------------------------------------------------

    private long _menuClosed = -1000;
    private bool _closedMenu, _wentFar;

    /// <summary>Called when a menu or option panel closes. If a tap on the page closed it, that tap shouldn't also leave a dot.</summary>
    public void MenuClosed() => _menuClosed = Environment.TickCount64;

    private void Begin(PenSample s, bool eraserEnd, bool penButton, int clicks)
    {
        InteractionStarted?.Invoke();
        _closedMenu = Environment.TickCount64 - _menuClosed < 200;
        _menuClosed = -1000; // Only the tap that closed it.
        if (_pick != null) { _gesture = Gesture.Pick; _startView = _lastView = s.At; return; }
        if (_penActive) ClearTextSelection();
        Focus();
        _found = null;
        bool wasEditing = _editing != null || _editor != null;
        CommitText();
        if (_page == null) return;
        if (_penActive)
        {
            // Pens have no click count, so double taps are recognised here.
            long now = Environment.TickCount64;
            clicks = now - _lastTap < 450 && (s.At - _lastTapAt).Length < 12 ? 2 : 1;
            _lastTap = now; _lastTapAt = s.At;
        }
        _wentFar = false; _startView = _lastView = s.At; _startPage = ToPage(s.At); _lastPointed = _startPage;

        if (_crop != null) { BeginCropDrag(s.At); return; }
        if (Pointing) { BeginPointer(s.At, clicks); DrawOverlay(); return; }
        ClearTextSelection();
        var tool = _tool;
        if (_spaceHeld) tool = Tool.Hand;
        else if (eraserEnd) tool = Tool.Eraser;
        else if (penButton) tool = _library.Settings.PenButton switch { PenButton.Eraser => Tool.Eraser, PenButton.Pan => Tool.Hand, _ => Tool.Lasso };

        if (_selection.Count > 0 && tool is Tool.Select or Tool.Lasso && BeginSelectionDrag(s.At, clicks)) return;

        switch (tool)
        {
            case Tool.Hand: StartPan(s.At); break;
            case Tool.Pen: ClearSelection(); StartInk(s); break;
            case Tool.Eraser: ClearSelection(); StartErase(s.At); break;
            case Tool.Lasso:
                ClearSelection(); _gesture = Gesture.Lasso; _lassoPoints.Clear(); _lassoPoints.Add(s.At); break;
            case Tool.Shape: ClearSelection(); _gesture = Gesture.Shape; _shape = null; break;
            case Tool.Space: _gesture = Gesture.Space; StartSpace(); break;
            case Tool.CopyArea: _gesture = Gesture.CopyArea; break;
            case Tool.Text:
                if (HitItem(_startPage) is TextItem t) EditText(t, s.At);
                else if (!wasEditing && !_closedMenu) StartText(_startPage);
                break;
            case Tool.Select:
                var hit = HitItem(_startPage);
                bool toggle = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
                if (clicks >= 2)
                {
                    if (hit is TextItem text) { EditText(text); break; }
                    if (hit == null) { StartText(_startPage); break; }
                }
                if (hit == null) { if (!toggle) ClearSelection(); _gesture = Gesture.Marquee; }
                else
                {
                    if (toggle) Toggle(hit); else SelectOnly([hit]);
                    if (_selection.Count > 0) _gesture = Gesture.Move;
                }
                break;
        }
        DrawOverlay();
    }

    private void Continue(List<PenSample> samples)
    {
        var at = samples[^1].At;
        var delta = ToPage(at) - _startPage;
        _lastPointed = ToPage(at);
        if ((at - _startView).Length > 5) _wentFar = true;
        switch (_gesture)
        {
            case Gesture.Ink: AddInk(samples); break;
            case Gesture.Erase: foreach (var s in samples) EraseTo(s.At); break;
            case Gesture.Pan: PanBy(at - _lastView); break;
            case Gesture.Lasso:
                foreach (var s in samples) if ((s.At - _lassoPoints[^1]).Length > 2) _lassoPoints.Add(s.At);
                break;
            case Gesture.Move:
                if (_moved || (at - _startView).Length > 4) { _moved = true; _moveBy = LimitMove(StraightMove(delta)); PreviewTransform(new TranslateTransform(_moveBy.X, _moveBy.Y)); }
                break;
            case Gesture.Resize: PreviewResize(ToPage(at)); break;
            case Gesture.TextWidth: PreviewTextWidth(ToPage(at)); break;
            case Gesture.Shape: _shape = MakeShape(_startPage, ToPage(at)); DrawShapePreview(); break;
            case Gesture.Space: PreviewSpace(delta.Y); break;
            case Gesture.Crop: DragCrop(at); break;
            default: DragPointer(at); break;
        }
        _lastView = at;
        if (_gesture is not (Gesture.Ink or Gesture.Erase or Gesture.Pan)) DrawOverlay();
    }

    private void Finish(PenSample s)
    {
        var g = _gesture;
        if (g == Gesture.None) return;
        if (_closedMenu && !_wentFar && (g is Gesture.Ink or Gesture.Erase)) { CancelGesture(); return; }
        if (g != Gesture.Ink) Continue([s]);
        _gesture = Gesture.None;
        var area = new Rect(_startPage, ToPage(s.At));
        bool dragged = (s.At - _startView).Length > 5;
        switch (g)
        {
            case Gesture.Ink: EndInk(s); break;
            case Gesture.Erase: EndErase(); break;
            case Gesture.Lasso: EndLasso(); break;
            case Gesture.Marquee:
                EndMarquee(area, dragged); break;
            case Gesture.SelectText: EndSelectText(); break;
            case Gesture.Pick: StopPicking(s.At); return;
            case Gesture.Move:
                bool still = !_moved; EndMove();
                // Clicking text that is already selected starts typing in it.
                if (still && Pointing && Selected is [TextItem only] && only.Bounds.Contains(_startPage)) EditText(only, s.At);
                break;
            case Gesture.Resize: EndResize(); break;
            case Gesture.TextWidth: EndTextWidth(); break;
            case Gesture.Shape:
                _live.RenderOpen().Close();
                if (_shape != null && dragged) _page!.Change([], [_shape with { Z = _page.NextZ() }]);
                _shape = null; break;
            case Gesture.Space: EndSpace(); break;
            case Gesture.CopyArea: if (dragged) CopyArea(area); break;
        }
        UpdateCursor(); DrawOverlay();
    }

    public void CancelGesture()
    {
        var g = _gesture; _gesture = Gesture.None;
        _holdTimer.Stop();
        ClearLive(); DropWet();
        if (g is Gesture.Move or Gesture.Resize or Gesture.TextWidth or Gesture.Space) ResetPreview();
        if (g == Gesture.Erase) UndoErasePreview();
        _shape = null; _moved = false; _marquee = [];
        if (IsMouseCaptured) ReleaseMouseCapture();
        DrawOverlay();
    }

    private void StartPan(Point at) { _gesture = Gesture.Pan; _lastView = _startView = at; UpdateCursor(); }

    private static Point Center(Rect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    // ---- ink -----------------------------------------------------------------

    private readonly List<float> _raw = [];
    private StylusPointCollection _curve = [];
    private int _rawDone, _baked;
    private Point _filtered;
    private bool _liveDirty, _straight;
    private DrawingAttributes _nib = new();
    private Brush? _nibTexture;
    private readonly DispatcherTimer _holdTimer;
    private Point _holdAt;
    private PenSample _lastInk;

    private void StartInk(PenSample s)
    {
        _gesture = Gesture.Ink;
        _raw.Clear(); _curve = []; _rawDone = _baked = 0; _straight = false;
        var p = Preset;
        _nib = InkMath.Attributes(p.Color, p.Width, p.Highlighter, p.Pressure); _nibTexture = p.Texture == null ? null : Textures.Brush(p.Color, p.Texture);
        _live.Opacity = p.Highlighter ? HighlighterOpacity : 1;
        _filtered = s.At; _lastInk = s;
        AddRaw(s.At, s.Pressure);
        _holdAt = s.At; _holdTimer.Stop(); _holdTimer.Start();
        StartWet(); DrawWet(); if (!_penActive) FlushWet();
        _liveDirty = true;
    }

    private void AddRaw(Point view, float pressure)
    {
        var p = ToPage(view);
        pressure = Felt(pressure);
        _raw.Add((float)Math.Round(p.X, 2)); _raw.Add((float)Math.Round(p.Y, 2)); _raw.Add((float)Math.Round(pressure, 3));
    }

    /// <summary>The pressure after the setting for a light or firm hand.</summary>
    private float Felt(float pressure) => _library.Settings.PressureCurve is var c && c == 1 ? pressure : (float)Math.Pow(pressure, c);

    private void AddInk(List<PenSample> samples)
    {
        _lastInk = samples[^1];
        foreach (var s in samples)
        {
            if ((s.At - _holdAt).Length > 4) { _holdAt = s.At; _holdTimer.Stop(); _holdTimer.Start(); }
            if (_straight || (Keyboard.Modifiers & ModifierKeys.Shift) != 0) { SetStraight(ToPage(s.At)); continue; }
            // Steadies slow movement, where jitter shows, and follows fast movement exactly.
            var d = s.At - _filtered;
            double follow = Math.Clamp(0.4 + d.Length * 0.1, 0.4, 1);
            _filtered += d * follow;
            int n = _raw.Count;
            var last = ToView(new Point(_raw[n - 3], _raw[n - 2]));
            if ((_filtered - last).Length < 0.4)
            {
                // The pen is resting: only its pressure can grow, which thickens dots.
                if (n == 3) _raw[2] = Math.Max(_raw[2], Felt(s.Pressure));
                continue;
            }
            AddRaw(_filtered, s.Pressure);
        }
        DrawWet(); if (!_penActive) FlushWet();
        _liveDirty = true;
    }

    private void SetStraight(Point to)
    {
        var a = new Point(_raw[0], _raw[1]);
        float pr = 0; for (int i = 2; i < _raw.Count; i += 3) pr = Math.Max(pr, _raw[i]);
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) to = SnapAngle(a, to); else to = HoldAngle(a, to, _library.Settings.HoldAngles, _library.Settings.HoldStrength);
        _raw.Clear(); _raw.AddRange([(float)a.X, (float)a.Y, pr, (float)Math.Round(to.X, 2), (float)Math.Round(to.Y, 2), pr]);
        _straight = true;
        _curve = []; _rawDone = _baked = 0; _live.Children.Clear();
        _liveDirty = true;
    }

    /// <summary>Holding the pen still at the end of a nearly straight stroke makes it a straight line.</summary>
    private void StraightenHeldStroke()
    {
        _holdTimer.Stop();
        if (_gesture != Gesture.Ink || _straight || _raw.Count < 9) return;
        Point a = new(_raw[0], _raw[1]), b = new(_raw[^3], _raw[^2]);
        var d = b - a;
        if (d.Length * _zoom < 50) return;
        for (int i = 3; i < _raw.Count; i += 3)
            if (Math.Abs(Vector.CrossProduct(d, new Point(_raw[i], _raw[i + 1]) - a)) / d.Length > d.Length * 0.06) return;
        SetStraight(b); DrawWet(); FlushWet();
    }

    private static Point SnapAngle(Point a, Point b)
    {
        var d = b - a;
        double step = Math.PI / 12, angle = Math.Round(Math.Atan2(d.Y, d.X) / step) * step;
        return a + new Vector(Math.Cos(angle), Math.Sin(angle)) * d.Length;
    }

    /// <summary>
    /// Holds a line at every whole multiple of an angle. Up to the strength, in degrees, it lies there exactly. Between that and twice as much it
    /// catches up with the pen, so it never jumps, and beyond it goes wherever the pen goes.
    /// </summary>
    internal static Point HoldAngle(Point a, Point b, double every, double strength)
    {
        var d = b - a; if (!(every >= 1) || !(strength > 0) || d.Length == 0) return b;
        // Some room is left between two angles that are held.
        strength = Math.Min(strength, every / 4);
        double angle = Math.Atan2(d.Y, d.X) * 180 / Math.PI, held = Math.Round(angle / every) * every, off = angle - held, far = Math.Abs(off);
        if (far >= strength * 2) return b;
        // A multiple of 90 has no rounding left in it this way, so a level line is exactly level.
        double at = held + (far <= strength ? 0 : Math.Sign(off) * 2 * (far - strength));
        var way = at % 180 == 0 ? new Vector(Math.Abs(at) % 360 == 0 ? 1 : -1, 0) : Math.Abs(at) == 90 ? new Vector(0, Math.Sign(at)) : new Vector(Math.Cos(at * Math.PI / 180), Math.Sin(at * Math.PI / 180));
        return a + way * d.Length;
    }

    /// <summary>Runs once per screen refresh, so ink is drawn as late, and as fresh, as possible.</summary>
    private void OnFrame(object? sender, EventArgs e)
    {
        MoveFrame(((RenderingEventArgs)e!).RenderingTime);
        WetFrame();
        if (!_liveDirty || _wetInk || _gesture != Gesture.Ink) return;
        _liveDirty = false;
        int n = _raw.Count / 3;
        // Every sample but the newest has its final curve. Finished parts are drawn once and kept.
        for (; _rawDone < n - 1; _rawDone++) InkMath.AddSegment(_raw, _rawDone, n, _curve);
        if (_curve.Count - _baked > 250)
        {
            var done = new Layer();
            using (var dc = done.RenderOpen()) StrokeItem.Paint(dc, Part(_baked, false), _nibTexture);
            _live.Children.Add(done);
            _baked = _curve.Count - 1;
        }
        using (var dc = _live.RenderOpen()) StrokeItem.Paint(dc, Part(_baked, true), _nibTexture);

        Stroke Part(int from, bool tip)
        {
            // Built point by point: WPF refuses to make a collection from an empty list, which this is when a stroke starts.
            var pts = new StylusPointCollection(_curve.Count - from + 32);
            for (int i = from; i < _curve.Count; i++) pts.Add(_curve[i]);
            if (tip) foreach (var p in NewestPiece(SlowLead)) pts.Add(p);
            return new Stroke(pts, _nib);
        }
    }

    private void EndInk(PenSample s)
    {
        _holdTimer.Stop();
        var p = Preset;
        // A pen reports where it is after leaving the tablet, which is not part of the stroke. The last touch is.
        var end = _penActive ? _lastInk : s;
        if (!_straight && !p.Highlighter && InkMath.IsDot(_raw, _zoom))
        {
            float firm = 0; int at = 0;
            for (int i = 2; i < _raw.Count; i += 3) if (_raw[i] > firm) { firm = _raw[i]; at = i - 2; }
            float x = _raw[at], y = _raw[at + 1];
            _raw.Clear(); _raw.AddRange([x, y, Math.Max(firm, 0.5f)]);
        }
        else if (!_straight && (end.At - _filtered).Length > 0.5) AddRaw(end.At, _penActive ? end.Pressure : _raw[^1]);
        var item = new StrokeItem
        { Points = [.. _raw], Color = p.Color, Width = p.Width, Highlighter = p.Highlighter, Pressure = p.Pressure, Texture = p.Texture, Z = _page!.NextZ() };
        EndWet(); _page.Change([], [item]);
        ClearLive();
    }

    private void ClearLive() { _live.Children.Clear(); _live.RenderOpen().Close(); _live.Opacity = 1; _liveDirty = false; }

    // ---- shapes ----------------------------------------------------------------

    private ShapeItem? _shape;

    private ShapeItem MakeShape(Point a, Point b)
    {
        var kind = _library.Settings.Shape;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            if (kind is ShapeKind.Line or ShapeKind.Arrow) b = SnapAngle(a, b);
            else
            {
                double side = Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
                b = new Point(a.X + side * (b.X < a.X ? -1 : 1), a.Y + side * (b.Y < a.Y ? -1 : 1));
            }
        }
        var pen = Preset.Highlighter ? _library.Settings.Pens.Find(p => !p.Highlighter) ?? new PenPreset() : Preset;
        static double R(double v) => Math.Round(v, 2);
        return new ShapeItem { Kind = kind, X1 = R(a.X), Y1 = R(a.Y), X2 = R(b.X), Y2 = R(b.Y), Color = pen.Color, Width = pen.Width, Texture = pen.Texture };
    }

    private void DrawShapePreview()
    {
        using var dc = _live.RenderOpen();
        if (_shape != null) dc.DrawGeometry(null, _shape.Pen, _shape.Outline);
    }

    // ---- eraser ------------------------------------------------------------------

    private readonly Dictionary<Guid, Item> _erased = [], _pieces = [];
    private Point _eraseLast;

    private void StartErase(Point at)
    {
        _gesture = Gesture.Erase; _erased.Clear(); _pieces.Clear(); _eraseLast = ToPage(at);
        EraseTo(at);
    }

    private void EraseTo(Point view)
    {
        var to = ToPage(view);
        double size = Math.Max(1, _library.Settings.EraserSize / _zoom);
        Point[] path = to == _eraseLast ? [to] : [_eraseLast, to];
        var area = new Rect(_eraseLast, to); area.Inflate(size, size);
        _eraseLast = to;
        var nib = new EllipseStylusShape(size, size);
        List<Item> gone = [], born = [];
        foreach (var i in _page!.Items)
        {
            if (!i.Bounds.IntersectsWith(area)) continue;
            if (i is StrokeItem s && s.Ink.HitTest(path, nib))
            {
                gone.Add(s);
                if (!_library.Settings.EraseWholeStrokes)
                    foreach (var rest in s.FullInk.GetEraseResult(path, nib))
                        if (rest.StylusPoints.Count > 1) born.Add(s.Piece(rest.StylusPoints));
            }
            else if (i is ShapeItem sh && Touches(sh, path, size)) gone.Add(sh);
        }
        if (gone.Count == 0) return;
        foreach (var g in gone) if (!_pieces.Remove(g.Id)) _erased[g.Id] = g;
        foreach (var b in born) _pieces[b.Id] = b;
        _page.Preview(gone, born);
    }

    private static bool Touches(ShapeItem s, Point[] path, double size)
    {
        var pen = new Pen(Brushes.Black, s.Width + size);
        var g = s.Outline;
        var a = path[0]; var d = path[^1] - a;
        int n = (int)Math.Ceiling(d.Length / (size / 2)) + 1;
        for (int i = 0; i <= n; i++) if (g.StrokeContains(pen, a + d * ((double)i / n))) return true;
        return false;
    }

    private void EndErase() { _page!.Commit(_erased.Values, _pieces.Values); _erased.Clear(); _pieces.Clear(); }

    private void UndoErasePreview()
    {
        if (_erased.Count > 0) _page?.Preview([.. _pieces.Values], [.. _erased.Values]);
        _erased.Clear(); _pieces.Clear();
    }

    // ---- insert space ----------------------------------------------------------------

    private List<Item> _below = [];
    private double _spaceBy, _spaceMin;

    private void StartSpace()
    {
        ClearSelection();
        double y = _startPage.Y;
        _below = _page!.Items.Where(i => i is MediaItem ? i.Bounds.Top >= y : Center(i.Bounds).Y >= y).ToList();
        // Pulling up closes a gap but never pushes things over what is above.
        double top = _below.Count == 0 ? y : _below.Min(i => i.Bounds.Top);
        double above = _page.Items.Except<Item>(_below, ReferenceEqualityComparer.Instance).Select(i => i.Bounds.Bottom).Where(b => b <= top).DefaultIfEmpty(0).Max();
        _spaceMin = Math.Min(0, above - top); _spaceBy = 0;
    }

    private void PreviewSpace(double dy)
    {
        _spaceBy = Math.Max(_spaceMin, dy);
        var t = new TranslateTransform(0, _spaceBy);
        foreach (var i in _below) if (_visuals.TryGetValue(i.Id, out var v)) v.Transform = t;
    }

    private void EndSpace()
    {
        ResetPreview();
        if (Math.Abs(_spaceBy) > 0.5) _page!.Change(_below, _below.Select(i => i.Move(new Vector(0, _spaceBy))).ToList());
        _below = [];
    }

    private void ResetPreview() { foreach (var v in _visuals.Values) if (v.Transform != null) v.Transform = null; }

    // ---- lasso -------------------------------------------------------------------------

    private readonly List<Point> _lassoPoints = [];

    private void EndLasso()
    {
        var pts = _lassoPoints.Select(ToPage).ToList();
        var b = new Rect(0, 0, 0, 0);
        if (_lassoPoints.Count > 0) { b = new Rect(_lassoPoints[0], _lassoPoints[0]); foreach (var p in _lassoPoints) b.Union(p); }
        if (b.Width < 8 && b.Height < 8)
        {
            if (HitItem(_startPage) is { } hit) SelectOnly([hit]);
            return;
        }
        if (pts.Count < 3) return;
        var g = new StreamGeometry();
        using (var c = g.Open()) { c.BeginFigure(pts[0], true, true); c.PolyLineTo(pts.Skip(1).ToList(), false, false); }
        AddToSelection(_page!.Items.Where(i => AreaLook.Takes(_library.Settings.Area.Lasso, g, pts, i)));
    }

    // ---- cursor ----------------------------------------------------------------------------

    /// <summary>True when a pen over the page title should write on it rather than put a text cursor there.</summary>
    internal bool PenWritesOverText => _pick != null || _editor == null && _tool is not (Tool.Select or Tool.Text);

    private Tool EffectiveTool => _crop != null ? Tool.Select : _spaceHeld || _gesture == Gesture.Pan ? Tool.Hand : !_penNear && !_penActive && MouseOnlySelects ? Tool.Select : _tool;

    private void UpdateCursor()
    {
        // Drawing tools show their real size and colour, drawn by DrawCursor instead of Windows.
        if (_pick != null) { Cursor = Cursors.None; return; }
        Cursor = _penNear ? Cursors.None : EffectiveTool switch
        {
            Tool.Pen or Tool.Eraser => Cursors.None,
            Tool.Text => Cursors.IBeam,
            Tool.Hand => _gesture == Gesture.Pan ? Cursors.ScrollAll : Cursors.Hand,
            Tool.Space => Cursors.SizeNS,
            Tool.Select => SelectCursor,
            Tool.Lasso => LassoCursor,
            _ => Cursors.Cross
        };
        if (EffectiveTool is not (Tool.Pen or Tool.Eraser) && !_penNear) DrawCursor(null, false);
    }

    private void HoverAt(Point view)
    {
        if (_pick != null) { Cursor = Cursors.None; return; }
        if (Pointing) { if (_gesture == Gesture.None) Cursor = PointerCursor(view); return; }
        if (_penNear) { if (Cursor != Cursors.None) Cursor = Cursors.None; return; }
        if (EffectiveTool is Tool.Select or Tool.Lasso && _gesture == Gesture.None)
            Cursor = HandleCursor(view) ?? (_crop == null && _tool == Tool.Lasso ? LassoCursor : SelectCursor);
        else if (Cursor == Cursors.None != (EffectiveTool is Tool.Pen or Tool.Eraser)) UpdateCursor();
    }

    private PointerLook DrawLook => _library.Settings.DrawPointer;
    private PointerLook SelectLook => _library.Settings.SelectPointer;
    private Paper PaperNow => _page?.Paper ?? new Paper();
    /// <summary>The chosen pointer for selecting. The first pointer is asked for before there is a library.</summary>
    private Cursor SelectCursor => _library == null || SelectLook.Shape == PointerShape.Windows ? Cursors.Arrow : Pointers.ToCursor(Pointers.ForSelecting(SelectLook, PaperNow), VisualTreeHelper.GetDpi(this).DpiScaleX);
    private Cursor LassoCursor => _library == null || SelectLook.Shape == PointerShape.Windows ? Cursors.Cross : SelectCursor;
    /// <summary>After the look of the pointer was changed.</summary>
    public void PointerChanged() => UpdateCursor();

    private static readonly Brush HaloBrush = Frozen("#FFFFFF"), RingBrush = Frozen("#4A4E45");

    /// <summary>False while there is no pointer drawn on the page.</summary>
    internal bool ShowsPointer => _slowCursor || _wet?.ShowsPointer == true;

    private readonly Dictionary<double, Drawing> _rings = [];
    private Drawing? _crosshair;
    private static Drawing TwoLined(Action<DrawingContext, Pen> draw)
    {
        // A dark line on a light one can be seen on every page.
        var d = new DrawingGroup();
        using (var dc = d.Open()) foreach (var pen in new[] { FrozenPen(HaloBrush, 3), FrozenPen(RingBrush, 1.2) }) draw(dc, pen);
        d.Freeze(); return d;
    }

    /// <summary>What shows where the pen or mouse is, with its point in 0, 0. Null when Windows draws it, or nothing should show.</summary>
    private Drawing? CursorPicture(bool eraser)
    {
        switch (eraser ? Tool.Eraser : EffectiveTool)
        {
            case Tool.Eraser:
                double r = Math.Max(3, _library.Settings.EraserSize / 2);
                if (!_rings.TryGetValue(r, out var ring)) _rings[r] = ring = TwoLined((dc, pen) => dc.DrawEllipse(null, pen, new(), r, r));
                return ring;
            case Tool.Pen:
                if (_penActive && _gesture == Gesture.Ink && LastPenPressure > 0 && DrawLook.HideWhileWriting) return null;
                return Pointers.ForDrawing(DrawLook, Preset, _zoom, PaperNow, _gesture == Gesture.Ink);
            case Tool.Select or Tool.Lasso when _crop == null && _penNear && SelectLook.Shape != PointerShape.Windows: return Pointers.ForSelecting(SelectLook, PaperNow);
            default:
                return !_penNear ? null : _crosshair ??= TwoLined((dc, pen) => { dc.DrawLine(pen, new(-9, 0), new(9, 0)); dc.DrawLine(pen, new(0, -9), new(0, 9)); });
        }
    }

    private bool _slowCursor;
    private void DrawCursor(Point? at, bool eraser)
    {
        _penAt = _penNear || _penActive ? at : null; _penErases = eraser;
        var picture = at == null || _pick != null ? null : CursorPicture(eraser);
        // The pen's pointer takes the fast way and is drawn where the pen is by now. A mouse has a Windows pointer for most tools.
        bool fast = picture != null && (_penNear || _penActive) && _wet != null
            && Wet(w => w.Pointer(picture, _toWindow.Transform(Guess(Lead)), _wetDpi));
        if (fast) _wetDirty = true;
        else if (_wet?.ShowsPointer == true) { Wet(w => w.Pointer(null, default, 1)); _wetDirty = true; }
        bool slow = at != null && !fast && (_pick != null || picture != null);
        if (!slow && !_slowCursor) return;
        _slowCursor = slow;
        using var dc = _cursor.RenderOpen();
        if (!slow) return;
        if (_pick != null) DrawLoupe(dc, at!.Value);
        else { dc.PushTransform(new TranslateTransform(at!.Value.X, at.Value.Y)); dc.DrawDrawing(picture); }
    }
}
