using System.Runtime.InteropServices;
using System.Windows;

namespace BanaNotes;

/// <summary>
/// Two fingers on a touchpad, through Direct Manipulation. The wheel messages that Windows sends otherwise are made for old programs: they hold
/// to up and down or to sideways, and bring the rest late or never. This gives the movement as it is, with the pinch and the glide after letting go.
/// </summary>
internal sealed class Fingers : IDisposable
{
    public const int DM_POINTERHITTEST = 0x250;
    private const int PT_TOUCHPAD = 5, Interaction = 0x1, MoveX = 0x2, MoveY = 0x4, Scaling = 0x10, Inertia = 0x20, ManualUpdate = 0x2, NoSnapping = 0x10;
    // Any size will do, since nothing is drawn by it. Big enough that it can be zoomed far in and out.
    private const int Size = 1000;
    private enum Status { Building, Enabled, Disabled, Running, Inertia, Ready, Suspended }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] private static extern bool GetPointerType(uint id, out int type);

    // Only what is used has its real parameters. The others keep their place in the list.
    [ComImport, Guid("fbf5d3b4-70c7-4163-9322-5a6f660d6fbc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IManager
    {
        void Activate(IntPtr window); void Deactivate(IntPtr window); void RegisterHitTestTarget(); void ProcessInput();
        [return: MarshalAs(UnmanagedType.IUnknown)] object GetUpdateManager(in Guid iid);
        [return: MarshalAs(UnmanagedType.IUnknown)] object CreateViewport(IntPtr frames, IntPtr window, in Guid iid);
    }
    [ComImport, Guid("b0ae62fd-be34-46e7-9caa-d361facbb9cc"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUpdater { void RegisterWaitHandleCallback(); void UnregisterWaitHandleCallback(); void Update(IntPtr frames); }
    [ComImport, Guid("28b85a3d-60a0-48bd-9ba1-5ce8d9ea3a6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IViewport
    {
        void Enable(); void Disable(); void SetContact(uint id); void ReleaseContact(uint id); void ReleaseAllContacts(); Status GetStatus();
        void GetTag(); void SetTag(); void GetViewportRect(); void SetViewportRect(in RECT r); void ZoomToRect(float l, float t, float r, float b, bool animate);
        void SetViewportTransform(); void SyncDisplayTransform(); void GetPrimaryContent(in Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object content);
        void AddContent(); void RemoveContent(); void SetViewportOptions(int options); void AddConfiguration(); void RemoveConfiguration(); void ActivateConfiguration(int configuration);
        void SetManualGesture(); void SetChaining(); void AddEventHandler(); void RemoveEventHandler(); void SetInputMode(); void SetUpdateMode(); void Stop(); void Abandon();
    }
    [ComImport, Guid("b89962cb-3d89-442b-bb58-5098fa0f9f16"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContent
    {
        void GetContentRect(); void SetContentRect(); void GetViewport(); void GetTag(); void SetTag(); void GetOutputTransform();
        void GetContentTransform([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] float[] matrix, int count);
    }

    private readonly IManager _manager; private readonly IUpdater _updater; private readonly IViewport _view; private readonly IContent _content; private readonly IntPtr _window;
    private readonly float[] _matrix = new float[6];
    private double _scale = 1, _x, _y; private bool _on, _ran; private int _still, _slow;

    private Fingers(IntPtr window)
    {
        _window = window; _manager = (IManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new("54e211b6-3650-4f75-8334-fa359598e1c5"))!)!;
        _updater = (IUpdater)_manager.GetUpdateManager(typeof(IUpdater).GUID); _view = (IViewport)_manager.CreateViewport(0, window, typeof(IViewport).GUID);
        _view.ActivateConfiguration(Interaction | MoveX | MoveY | Scaling | Inertia); _view.SetViewportOptions(ManualUpdate | NoSnapping);
        _view.SetViewportRect(new RECT { R = Size, B = Size }); _view.GetPrimaryContent(typeof(IContent).GUID, out var c); _content = (IContent)c;
        _manager.Activate(window); _view.Enable(); _updater.Update(0);
    }
    /// <summary>Null where this isn't there. Then the wheel messages still work.</summary>
    public static Fingers? For(IntPtr window) { try { return new(window); } catch (Exception e) when (e is COMException or InvalidCastException or TypeLoadException) { return null; } }

    /// <summary>Whether fingers move the page now, or it still glides after them.</summary>
    public bool Moving => _on;
    /// <summary>The fingers have been lifted.</summary>
    public bool Gliding { get; private set; }

    /// <summary>Two fingers came down. True when they were taken, and no wheel messages follow.</summary>
    public bool Take(uint pointer)
    {
        if (!GetPointerType(pointer, out int type) || type != PT_TOUCHPAD) return false;
        try { if (!_on) Home(); _view.SetContact(pointer); _on = true; _ran = Gliding = false; _still = _slow = 0; return true; } catch (COMException) { return false; }
    }

    /// <summary>What happened since the last picture, in pixels of the screen. Null when nothing moves.</summary>
    public (Vector by, double scale)? Next()
    {
        if (!_on) return null;
        try
        {
            _updater.Update(0); var now = _view.GetStatus(); Gliding = now == Status.Inertia; _content.GetContentTransform(_matrix, 6);
            double scale = _matrix[0]; var by = new Vector(_matrix[4] - _x, _matrix[5] - _y); double more = scale > 0 ? scale / _scale : 1;
            if (scale > 0) (_scale, _x, _y) = (scale, _matrix[4], _matrix[5]);
            // Between fingers coming down and the first movement it isn't running yet.
            if (now is Status.Running or Status.Inertia) { _still = 0; _ran = true; } else if (++_still > (_ran ? 1 : 12)) { _on = Gliding = false; Home(); }
            // The last part of a glide is too slow to be seen, but would keep the page drawing for another second.
            _slow = Gliding && by.LengthSquared < 0.09 ? _slow + 1 : 0; if (_slow > 10) Stop();
            return (by, more);
        }
        catch (COMException) { _on = Gliding = false; return null; }
    }

    /// <summary>Stops the glide, because something else moves the page or a stroke begins.</summary>
    public void Stop() { if (!_on) return; _on = Gliding = false; try { _view.Stop(); Home(); } catch (COMException) { } }

    /// <summary>Every movement starts from the middle, so there is always the same room in every direction.</summary>
    private void Home()
    {
        if (_scale == 1 && _x == 0 && _y == 0) return;
        _view.ZoomToRect(0, 0, Size, Size, false); _updater.Update(0); _content.GetContentTransform(_matrix, 6); (_scale, _x, _y) = (_matrix[0] > 0 ? _matrix[0] : 1, _matrix[4], _matrix[5]);
    }

    public void Dispose() { try { _view.Stop(); _view.Abandon(); _manager.Deactivate(_window); } catch (COMException) { } }
}
