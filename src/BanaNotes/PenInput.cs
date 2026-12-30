using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace BanaNotes;

/// <summary>One reading from a pen or mouse, in canvas coordinates.</summary>
public readonly record struct PenSample(Point At, float Pressure)
{
    /// <summary>When it was made, in milliseconds. 0 when that isn't known.</summary>
    public double Time { get; init; }
}

/// <summary>
/// Reads pens through Windows Ink (WM_POINTER). This gives every reading the tablet made, pressure,
/// the eraser end and the side button, and works with any brand whose driver supports Windows Ink.
/// Input that isn't a pen over the canvas is left alone and reaches the app as normal mouse input.
/// </summary>
internal sealed class PenInput
{
    private const int WM_POINTERUPDATE = 0x245, WM_POINTERDOWN = 0x246, WM_POINTERUP = 0x247, WM_POINTERLEAVE = 0x24A, WM_POINTERCAPTURECHANGED = 0x24C, WM_MOUSEWHEEL = 0x20A, WM_MOUSEHWHEEL = 0x20E, WM_SETCURSOR = 0x20, WM_TABLET_QUERYSYSTEMGESTURESTATUS = 0x2CC;
    private const int PT_PEN = 3, INCONTACT = 4, CANCELED = 0x8000;
    private const int BARREL = 1, INVERTED = 2, ERASER = 4, HAS_PRESSURE = 1;

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PenInfo
    {
        public int Type; public uint Id, Frame; public int Flags; public IntPtr Device, Window;
        public POINT Pixel, Himetric, PixelRaw, HimetricRaw;
        public uint Time, HistoryCount; public int InputData; public uint KeyStates; public ulong Counter; public int ButtonChange;
        public int Padding; // Windows nests two structures here, and the first ends on an 8-byte boundary.
        public int PenFlags, PenMask; public uint Pressure, Rotation; public int TiltX, TiltY;
    }

    [DllImport("user32.dll")] private static extern bool GetPointerType(uint id, out int type);
    [DllImport("user32.dll")] private static extern bool GetPointerPenInfo(uint id, out PenInfo info);
    [DllImport("user32.dll")] private static extern bool GetPointerPenInfoHistory(uint id, ref uint count, [Out] PenInfo[]? infos);
    [DllImport("user32.dll")] private static extern bool GetPointerDeviceRects(IntPtr device, out RECT deviceRect, out RECT display);
    [DllImport("user32.dll")] private static extern IntPtr SetCursor(IntPtr cursor);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hwnd, ref POINT p);

    private readonly NoteCanvas _canvas;
    private readonly HwndSource _source;
    private uint? _down;
    /// <summary>Asks whether a long press at a place on the screen is meant for moving something, not as a right-click.</summary>
    public Func<Point, bool>? HoldMeansMove { get; init; }
    private bool _hovering;

    public PenInput(NoteCanvas canvas, HwndSource source)
    {
        _canvas = canvas; _source = source; canvas.WetWindow = source.Handle; canvas.OpenFingers(source.Handle);
        source.AddHook(Hook);
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Fingers.DM_POINTERHITTEST)
        {
            long spot = lParam.ToInt64();
            if (Over(hwnd, new POINT { X = (short)(spot & 0xFFFF), Y = (short)(spot >> 16 & 0xFFFF) }, true)) _canvas.TakeFingers((uint)(wParam.ToInt64() & 0xFFFF));
            return 0;
        }
        if (msg == WM_MOUSEWHEEL)
        {
            // WPF handles this one itself, but doesn't pass on that a pinch counts as Ctrl.
            long keys = wParam.ToInt64();
            _canvas.WheelKeys = ((keys & 8) != 0 ? ModifierKeys.Control : 0) | ((keys & 4) != 0 ? ModifierKeys.Shift : 0);
            return 0;
        }
        if (msg == WM_MOUSEHWHEEL)
        {
            // WPF ignores sideways scrolling.
            long at2 = lParam.ToInt64();
            if (!Over(hwnd, new POINT { X = (short)(at2 & 0xFFFF), Y = (short)(at2 >> 16 & 0xFFFF) }, true)) return 0;
            _canvas.SideWheel((short)(wParam.ToInt64() >> 16 & 0xFFFF)); handled = true;
            return 0;
        }
        if (msg == WM_TABLET_QUERYSYSTEMGESTURESTATUS)
        {
            long where = lParam.ToInt64();
            if (HoldMeansMove?.Invoke(new Point((short)(where & 0xFFFF), (short)(where >> 16 & 0xFFFF))) != true) return 0;
            handled = true; return 0x10001; // No long press and no flicks.
        }
        if (msg == WM_SETCURSOR)
        {
            if (!(_hovering || _down != null) || !_canvas.PenJustUsed) return 0;
            SetCursor(0); handled = true;
            return 1;
        }
        if (msg is not (WM_POINTERUPDATE or WM_POINTERDOWN or WM_POINTERUP or WM_POINTERLEAVE or WM_POINTERCAPTURECHANGED)) return 0;
        uint id = (uint)(wParam.ToInt64() & 0xFFFF);
        if (msg is WM_POINTERLEAVE or WM_POINTERCAPTURECHANGED)
        {
            if (_down == id && msg == WM_POINTERCAPTURECHANGED) { _down = null; _canvas.PenCancel(); handled = true; }
            if (_hovering && msg == WM_POINTERLEAVE) { _hovering = false; _canvas.PenLeave(); }
            return 0;
        }
        if (!GetPointerType(id, out int type) || type != PT_PEN || !GetPointerPenInfo(id, out var now)) return 0;

        var toCanvas = ToCanvas();
        if (toCanvas == null) return 0;
        var at = Position(now, toCanvas.Value, hwnd);

        if (_down is { } active)
        {
            if (active != id) { handled = true; return 0; }
            if (msg == WM_POINTERUP || (now.Flags & INCONTACT) == 0)
            {
                _down = null;
                if ((now.Flags & CANCELED) != 0) _canvas.PenCancel(); else _canvas.PenUp(new(at, 0));
            }
            else _canvas.PenMove(History(id, now, toCanvas.Value, hwnd));
            HidePointer(now);
            handled = true;
            return 0;
        }

        if (!OverCanvas(hwnd, now))
        {
            if (_hovering) { _hovering = false; _canvas.PenLeave(); }
            return 0;
        }
        bool eraser = (now.PenFlags & (INVERTED | ERASER)) != 0, button = (now.PenFlags & BARREL) != 0;
        _hovering = true;
        if (msg == WM_POINTERDOWN)
        {
            _down = id;
            _canvas.PenDown(Sample(now, toCanvas.Value, hwnd), eraser, button);
        }
        else if (msg == WM_POINTERUPDATE) _canvas.PenHover(at, eraser, Time(now));
        HidePointer(now);
        handled = true;
        return 0;
    }

    /// <summary>
    /// The page draws its own pointer for a pen. The rest of the app isn't told about a pen over the page, so without this
    /// a button the pen came from would stay lit, and its pointer would stay on the screen.
    /// </summary>
    private void HidePointer(in PenInfo pen)
    {
        if (!_canvas.IsMouseOver && Mouse.Captured == null) SetCursorPos(pen.Pixel.X, pen.Pixel.Y);
        SetCursor(0);
    }

    private static float Pressure(in PenInfo i) => (i.PenMask & HAS_PRESSURE) != 0 ? Math.Clamp(i.Pressure / 1024f, 0, 1) : 0.5f;

    private static double Time(in PenInfo i) => i.Counter * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    private static PenSample Sample(in PenInfo i, Matrix toCanvas, IntPtr hwnd) => new(Position(i, toCanvas, hwnd), Pressure(i)) { Time = Time(i) };

    /// <summary>Windows bundles readings that arrive between two messages. All of them are used, oldest first.</summary>
    private List<PenSample> History(uint id, PenInfo now, Matrix toCanvas, IntPtr hwnd)
    {
        var list = new List<PenSample>();
        uint n = now.HistoryCount;
        if (n > 1)
        {
            var all = new PenInfo[n];
            if (GetPointerPenInfoHistory(id, ref n, all))
            {
                for (int i = (int)Math.Min(n, all.Length) - 1; i >= 0; i--) list.Add(Sample(all[i], toCanvas, hwnd));
                return list;
            }
        }
        list.Add(Sample(now, toCanvas, hwnd));
        return list;
    }

    /// <summary>Uses the tablet's own resolution, which is much finer than screen pixels, when it agrees with the pixel position.</summary>
    private static Point Position(in PenInfo i, Matrix toCanvas, IntPtr hwnd)
    {
        double x = i.PixelRaw.X, y = i.PixelRaw.Y;
        if (i.Device != 0 && GetPointerDeviceRects(i.Device, out var d, out var s) && d.R > d.L && d.B > d.T)
        {
            double fx = s.L + (double)(i.HimetricRaw.X - d.L) * (s.R - s.L) / (d.R - d.L);
            double fy = s.T + (double)(i.HimetricRaw.Y - d.T) * (s.B - s.T) / (d.B - d.T);
            if (Math.Abs(fx - x) <= 1.5 && Math.Abs(fy - y) <= 1.5) { x = fx; y = fy; }
        }
        var o = new POINT(); ScreenToClient(hwnd, ref o);
        return toCanvas.Transform(new Point(x + o.X, y + o.Y));
    }

    private Matrix? ToCanvas()
    {
        if (_source.CompositionTarget is not { } target || !_canvas.IsVisible || PresentationSource.FromVisual(_canvas) != _source) return null;
        if (_source.RootVisual.TransformToDescendant(_canvas) is not Transform t) return null;
        var m = target.TransformFromDevice; m.Append(t.Value);
        return m;
    }

    private bool OverCanvas(IntPtr hwnd, in PenInfo i) => Over(hwnd, i.Pixel, _canvas.PenWritesOverText);
    private bool Over(IntPtr hwnd, POINT p, bool overText)
    {
        ScreenToClient(hwnd, ref p);
        var dip = _source.CompositionTarget!.TransformFromDevice.Transform(new Point(p.X, p.Y));
        return (_source.RootVisual as UIElement)?.InputHitTest(dip) is DependencyObject hit && _canvas.IsEnabled
            && (ReferenceEquals(hit, _canvas) || overText && _canvas.IsAncestorOf(hit));
    }
}
