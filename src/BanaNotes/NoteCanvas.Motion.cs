using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace BanaNotes;

/// <summary>
/// Fluid scrolling and zooming. Wheel, touchpad, keys and buttons only set a goal, and the page glides there
/// frame by frame like a damped spring, so it starts and stops softly and never jumps.
/// </summary>
public partial class NoteCanvas
{
    private enum Motion { None, Glide, Zoom }
    // How quickly the page follows. A touchpad already moves evenly, so it is followed more closely than a wheel with clicks.
    private const double WheelPull = 20, TouchPull = 42;

    private Motion _motion;
    private Point _goal;
    private double _goalZoom, _pull, _zoomSpeed;
    private Vector _speed;
    private Point _zoomPage, _zoomView;
    private TimeSpan _frameTime;

    /// <summary>Ctrl and Shift as sent along with the wheel. A pinch on a touchpad arrives as a wheel with Ctrl, without the key being down.</summary>
    internal ModifierKeys WheelKeys { get; set; }
    internal bool IsMoving => _motion != Motion.None;

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        e.Handled = true;
        var keys = Keyboard.Modifiers | WheelKeys;
        double notches = e.Delta / 120.0; bool touch = e.Delta % 120 != 0;
        if ((keys & ModifierKeys.Control) != 0) ZoomBy(Math.Pow(1.12, notches), e.GetPosition(this), touch);
        else if ((keys & ModifierKeys.Shift) != 0) Wheel(new Vector(-notches * 90, 0), touch);
        else Wheel(new Vector(0, -notches * 90), touch);
    }

    /// <summary>Two fingers sideways on a touchpad, or a wheel that tilts. Positive is to the right.</summary>
    internal void SideWheel(int delta) => Wheel(new Vector(delta / 120.0 * 90, 0), delta % 120 != 0);

    private double _wentX, _wentY;
    private int _wheelTime;
    private void Wheel(Vector by, bool touch)
    {
        // Fingers never move perfectly straight. Within one movement, the lesser direction only counts once it is clearly meant.
        int now = Environment.TickCount;
        if (now - _wheelTime > 220) _wentX = _wentY = 0;
        _wheelTime = now; _wentX += Math.Abs(by.X); _wentY += Math.Abs(by.Y);
        if (by.X != 0 && _wentX < _wentY * 0.6 || by.Y != 0 && _wentY < _wentX * 0.6) return;
        GlideBy(by, touch);
    }

    /// <summary>Moves the view by a distance on screen.</summary>
    public void GlideBy(Vector view, bool touch = false)
    {
        var from = _motion == Motion.Glide ? _goal : new Point(_x, _y);
        var e = Extent;
        // Sideways there is at most one empty screen, so a quick swipe can't lose the notes. Moving with the hand goes further.
        double right = Math.Max(from.X, _extent.Right);
        Glide(new(Math.Clamp(from.X + view.X / _zoom, e.Left, Math.Max(e.Left, right)), Math.Max(e.Top, from.Y + view.Y / _zoom)), touch);
    }

    /// <summary>Glides to a place, within the scrollable area.</summary>
    public void GlideTo(double x, double y)
    {
        var e = Extent; var v = ViewSize;
        Glide(new(Math.Clamp(x, e.Left, Math.Max(e.Right - v.Width, _x)), Math.Clamp(y, e.Top, Math.Max(e.Bottom - v.Height, _y))), false);
    }

    /// <summary>One screen up or down, counted from where the page is already heading.</summary>
    public void GlideScreens(double x, double y)
    {
        var from = _motion == Motion.Glide ? _goal : new Point(_x, _y);
        GlideTo(from.X + x * ViewSize.Width, from.Y + y * ViewSize.Height);
    }

    private void Glide(Point goal, bool touch)
    {
        if (_motion != Motion.Glide) { StopMotion(); _speed = default; Start(Motion.Glide); }
        _goal = goal; _pull = touch ? TouchPull : WheelPull;
    }

    public void ZoomBy(double factor, Point? around = null, bool touch = false) => GlideZoom((_motion == Motion.Zoom ? _goalZoom : _zoom) * factor, around, touch);

    /// <summary>Zooms softly, keeping the given point of the page where it is on screen.</summary>
    public void GlideZoom(double zoom, Point? around = null, bool touch = false)
    {
        var c = around ?? new Point(ActualWidth / 2, ActualHeight / 2);
        if (_motion != Motion.Zoom || (c - _zoomView).Length > 2)
        {
            double speed = _motion == Motion.Zoom ? _zoomSpeed : 0;
            if (_motion != Motion.Zoom) { StopMotion(); Start(Motion.Zoom); }
            _zoomSpeed = speed; _zoomView = c; _zoomPage = ToPage(c);
        }
        _goalZoom = Math.Clamp(zoom, MinZoom, MaxZoom); _pull = touch ? TouchPull : WheelPull;
    }

    /// <summary>Glides until everything on the page fits the width of the window.</summary>
    public void GlideFit()
    {
        var (zoom, left) = Fitted();
        if (Math.Abs(1 / _zoom - 1 / zoom) < 1e-4) { Glide(new(left, _y), false); return; }
        // Zooming around this point ends exactly at the left edge, with the top of the view unchanged.
        StopMotion();
        GlideZoom(zoom, new((left - _x) / (1 / _zoom - 1 / zoom), 0));
    }

    private void Start(Motion m) { _motion = m; _frameTime = TimeSpan.Zero; }

    /// <summary>Stops where the page is now, for example because a stroke begins.</summary>
    private void StopMotion()
    {
        if (_motion == Motion.None) return;
        bool zoomed = _motion == Motion.Zoom;
        _motion = Motion.None; _speed = default; _zoomSpeed = 0;
        ViewMoved();
        if (zoomed) UpdateCursor();
    }

    private void MoveFrame(TimeSpan time)
    {
        if (_motion == Motion.None || time == _frameTime) return;
        double dt = _frameTime == TimeSpan.Zero ? 1 / 60.0 : Math.Clamp((time - _frameTime).TotalSeconds, 0.001, 0.05);
        _frameTime = time;
        if (_motion == Motion.Glide)
        {
            double sx = _speed.X, sy = _speed.Y;
            _x = Spring(_x, _goal.X, ref sx, dt); _y = Spring(_y, _goal.Y, ref sy, dt); _speed = new(sx, sy);
            if ((new Point(_x, _y) - _goal).Length * _zoom < 0.4 && _speed.Length * _zoom < 12) { _x = _goal.X; _y = _goal.Y; StopMotion(); return; }
        }
        else
        {
            // Equal steps look equal when zooming goes by ratio.
            double z = Math.Exp(Spring(Math.Log(_zoom), Math.Log(_goalZoom), ref _zoomSpeed, dt));
            bool there = Math.Abs(Math.Log(z / _goalZoom)) < 0.0008 && Math.Abs(_zoomSpeed) < 0.03;
            _zoom = there ? _goalZoom : z;
            var e = Extent;
            _x = Math.Max(e.Left, _zoomPage.X - _zoomView.X / _zoom); _y = Math.Max(e.Top, _zoomPage.Y - _zoomView.Y / _zoom);
            if (there) { StopMotion(); return; }
        }
        ViewMoved();
    }

    /// <summary>One step of a spring that comes to rest without swinging past its goal. Exact for any frame time.</summary>
    private double Spring(double at, double goal, ref double speed, double dt)
    {
        double d = at - goal, t = (speed + _pull * d) * dt, k = Math.Exp(-_pull * dt);
        speed = (speed - _pull * t) * k;
        return goal + (d + t) * k;
    }
}
