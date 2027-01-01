using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace BanaNotes;

/// <summary>Guesses where the pen is by the time the screen shows it, from how it moved in the last moments.</summary>
internal sealed class InkGuess
{
    private readonly List<(double T, Point P)> _last = [];

    public void Reset() => _last.Clear();
    /// <summary>The pen stands still: nothing before counts any more.</summary>
    public void Rest() { if (_last.Count > 1) _last.RemoveRange(0, _last.Count - 1); }
    public void Add(double ms, Point p)
    {
        if (_last.Count > 0 && ms - _last[^1].T > 60) _last.Clear();
        if (_last.Count > 0 && ms <= _last[^1].T) { _last[^1] = (_last[^1].T, p); return; }
        _last.Add((ms, p)); while (_last.Count > 2 && ms - _last[1].T > Span) _last.RemoveAt(0);
    }

    /// <summary>How much of the past counts. Shorter follows turns sooner, longer trembles less.</summary>
    internal const double Span = 24;

    /// <summary>The place some milliseconds after the last known one. Near it when the pen is slow, turning or stopping, where a guess would overshoot.</summary>
    public Point Ahead(double ms)
    {
        if (_last.Count == 0) return default;
        var (now, at) = _last[^1]; if (_last.Count < 3 || ms <= 0) return at;
        double all = now - _last[0].T; if (all < 6) return at;
        // The way in the newer and in the older half. Their difference tells whether the pen speeds up, slows down or turns.
        double mid = now - all / 2; int k = _last.FindLastIndex(x => x.T <= mid); if (k < 0 || k >= _last.Count - 1) return at;
        var (tk, pk) = _last[k]; var newer = (at - pk) / (now - tk); var older = tk > _last[0].T ? (pk - _last[0].P) / (tk - _last[0].T) : newer;
        double speed = newer.Length; if (speed < 0.02) return at;
        var bend = (newer - older) / (all / 2); var v = newer + bend * (now - tk) / 2;
        // Turning sharply, the old direction says little about the next one.
        double same = older.Length < 1e-6 ? 1 : Math.Clamp(newer * older / (speed * older.Length), 0, 1);
        var way = v * ms + bend * (ms * ms / 2);
        double most = Math.Min(speed, Math.Max(older.Length, speed * 0.7)) * ms * 1.1; if (way.Length > most) way *= most / way.Length;
        return at + way * (same * same) * Math.Clamp((speed - 0.02) / 0.08, 0, 1);
    }
}

/// <summary>The fast way to the screen for the stroke being written and the pointer of the pen. See <see cref="WetInk"/>.</summary>
public sealed partial class NoteCanvas
{
    /// <summary>How far ahead the ink is drawn, on top of the time since the pen's last message: about what the screen still needs.</summary>
    private const double Lead = 5;
    /// <summary>The same for what WPF draws, which takes longer: the highlighter, and everything on a PC without the fast layer.</summary>
    private const double SlowLead = 22;
    /// <summary>How long a finished stroke stays on the fast layer, in refreshes, until the page certainly shows it.</summary>
    private const int Overlap = 5;
    /// <summary>A see-through stroke would look darker while it shows twice, so it changes over in the moment the page has it.</summary>
    private const int MarkerOverlap = 3;

    private WetInk? _wet;
    private IntPtr _wetWindow;
    private int _wetTries, _wetLeft;
    private bool _wetInk, _wetDirty;
    private Matrix _toWindow;
    private double _wetDpi = 1;
    private readonly InkGuess _guess = new();
    /// <summary>What lies on top of the page in the window, such as the zoom buttons. The fast layer is above everything, so it leaves these out.</summary>
    internal Func<IEnumerable<FrameworkElement>>? OnTop { get; set; }
    /// <summary>True while strokes take the fast way.</summary>
    internal bool HasFastInk => _wet != null;
    internal IntPtr WetWindow { set => _wetWindow = value; }

    private static double Now => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    /// <summary>Gets the fast layer ready. The first time takes a moment, so this is also called before anything is written.</summary>
    internal bool OpenWet(PenPreset? pen = null)
    {
        if (!_library.Settings.FastInk) { CloseWet(); return false; }
        if (_wet == null)
        {
            if (_wetWindow == 0 || _wetTries >= 3 || PresentationSource.FromVisual(this) == null) return false;
            _wetTries++; _wet = WetInk.Create(_wetWindow); if (_wet == null) { _wetTries = 3; return false; }
        }
        return Wet(w =>
        {
            var source = PresentationSource.FromVisual(this); if (source?.CompositionTarget is not { } target || source.RootVisual is not { } root) return;
            var device = target.TransformToDevice; _wetDpi = device.M11;
            Rect In(FrameworkElement e) { var r = e.TransformToAncestor(root).TransformBounds(new Rect(e.RenderSize)); r.Transform(device); return r; }
            var m = ((Transform)TransformToAncestor(root)).Value; m.Append(device); _toWindow = m;
            w.Prepare(pen == null ? Colors.Black : Item.ParseColor(pen.Color), pen?.Highlighter == true, pen?.Texture, PageToWindow, In(this), OnTop?.Invoke().Where(e => e.IsVisible && e.ActualWidth > 0).Select(In).ToList() ?? []);
        });
    }

    internal void CloseWet() { _wetInk = false; _wetLeft = 0; _wet?.Dispose(); _wet = null; }

    /// <summary>Does something with the fast layer. When Windows refuses, for example after the graphics driver was updated, WPF takes over.</summary>
    private bool Wet(Action<WetInk> run)
    {
        if (_wet == null) return false;
        try { run(_wet); return true; }
        catch (COMException)
        {
            bool inked = _wetInk; CloseWet();
            if (inked) { _curve = []; _rawDone = _baked = 0; _live.Children.Clear(); _liveDirty = true; }
            return false;
        }
    }

    private void FlushWet() { if (!_wetDirty) return; _wetDirty = false; Wet(w => w.Show()); }

    private void StartWet()
    {
        Wet(w => w.Keep()); // A stroke that was just finished may still be on its way to the page.
        _wetInk = OpenWet(Preset); _wetLeft = 0;
    }

    /// <summary>From page units to pixels of the window.</summary>
    private Matrix PageToWindow { get { var m = _camera.Matrix; m.Append(_toWindow); return m; } }

    private WetPoint ToWet(double x, double y, float pressure)
    {
        var p = _toWindow.Transform(_camera.Matrix.Transform(new Point(x, y)));
        // The same thickness WPF gives a stroke for this pressure.
        double r = _nib.Height / 2 * (_nib.IgnorePressure ? 1 : 1.5 * Math.Clamp(pressure, 0, 1) + 0.25) * _zoom * _wetDpi;
        return new((float)p.X, (float)p.Y, (float)r);
    }

    /// <summary>Draws the stroke as far as it is known, and when it isn't finished, the little piece the pen has probably moved on by now.</summary>
    private void DrawWet(bool finished = false)
    {
        if (!_wetInk || _raw.Count == 0) return;
        Wet(w =>
        {
            int n = _raw.Count / 3;
            List<WetPoint> Points(StylusPointCollection c, int from) { var l = new List<WetPoint>(c.Count - from); for (int i = from; i < c.Count; i++) l.Add(ToWet(c[i].X, c[i].Y, c[i].PressureFactor)); return l; }
            if (_straight || n == 1) { if (_straight) w.Clear(false); w.Tip(Points(InkMath.Smooth(_raw), 0)); _wetDirty = true; return; }
            for (; _rawDone < n - 1; _rawDone++) InkMath.AddSegment(_raw, _rawDone, n, _curve);
            if (_curve.Count - 1 > _baked || _baked == 0 && _curve.Count > 0) { w.Add(Points(_curve, _baked)); _baked = Math.Max(0, _curve.Count - 1); }
            w.Tip(Points(NewestPiece(finished ? null : Lead), 0)); _wetDirty = true;
        });
    }

    /// <summary>
    /// The end of the stroke, whose curve still depends on what comes next: from the last settled sample to the newest one.
    /// While writing it goes on to where the pen really is, without the steadying, and to where it probably is when the screen shows it.
    /// </summary>
    private StylusPointCollection NewestPiece(double? lead)
    {
        int n = _raw.Count / 3, first = Math.Max(0, n - 3), last = n - 1 - first; var near = _raw.GetRange(first * 3, (n - first) * 3);
        if (lead is { } ms && !_straight)
        {
            void Then(Point view) { var p = ToPage(view); if ((ToView(new Point(near[^3], near[^2])) - view).Length > 0.3) near.AddRange([(float)p.X, (float)p.Y, near[^1]]); }
            Then(_lastInk.At); if (_penActive) Then(Guess(ms));
        }
        var tip = new StylusPointCollection(near.Count); int all = near.Count / 3;
        if (last > 0) tip.Add(new StylusPoint(near[(last - 1) * 3], near[(last - 1) * 3 + 1], Math.Clamp(near[(last - 1) * 3 + 2], 0, 1)));
        for (int i = last; i < all; i++) InkMath.AddSegment(near, i, all, tip);
        return tip;
    }

    private Point Guess(double lead) { _ahead = true; return _guess.Ahead(Math.Clamp(Now - _guessAt, 0, 12) + lead); }
    private double _guessAt;
    private void Learn(IEnumerable<PenSample> samples) { foreach (var s in samples) { _guessAt = s.Time > 0 ? s.Time : Now; _guess.Add(_guessAt, s.At); } }

    /// <summary>The stroke belongs to the page now. The fast layer keeps it for a moment, until the page has it on the screen.</summary>
    private void EndWet()
    {
        if (!_wetInk) return;
        if (_raw.Count == 3) Wet(w => w.Clear(false));
        DrawWet(true); FlushWet(); _wetInk = false; _wetLeft = _nib.StylusTip == System.Windows.Ink.StylusTip.Rectangle ? MarkerOverlap : Overlap;
    }

    private void DropWet() { _wetInk = false; _wetLeft = 0; Wet(w => { if (w.ShowsInk) w.Clear(); }); }

    /// <summary>After the page moved under the stroke, all of it is somewhere else.</summary>
    private void WetMoved()
    {
        if (_wet == null) return;
        if (_wetInk) { Wet(w => { w.Place(PageToWindow); w.Clear(false); }); _baked = 0; DrawWet(); FlushWet(); }
        else if (_wetLeft > 0) DropWet();
    }

    private void WetFrame()
    {
        if (_wetLeft > 0 && !_wetInk && --_wetLeft == 0) DropWet();
        // A pen that stopped may send nothing more. Then the guess was wrong, and the ink and the pointer go back to where it is.
        if (!_ahead || Now - _guessAt < 28) return;
        _ahead = false; _guess.Rest(); _liveDirty = true;
        if (_wetInk) DrawWet();
        if (_penAt is { } at) DrawCursor(at, _penErases);
        FlushWet();
    }
    /// <summary>Something is drawn ahead of the pen.</summary>
    private bool _ahead;
    private Point? _penAt; private bool _penErases;
}
