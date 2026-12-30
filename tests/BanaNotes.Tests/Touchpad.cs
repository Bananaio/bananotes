using System.ComponentModel;
using System.Runtime.InteropServices;

/// <summary>A simulated precision touchpad: Windows treats these fingers like real ones, with its own gestures and inertia. Needs a recent Windows 11.</summary>
internal sealed class Touchpad : IDisposable
{
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Finger
    {
        public int Type; public uint Id, Frame; public int Flags; public IntPtr Device, Window;
        public POINT Pixel, Himetric, PixelRaw, HimetricRaw;
        public uint Time, History; public int InputData; public uint Keys; public ulong Counter; public int Change, Padding;
        public int TouchFlags, TouchMask; public RECT Contact, ContactRaw; public uint Orientation, Pressure;
    }
    [StructLayout(LayoutKind.Explicit, Size = 152)] private struct TypeInfo { [FieldOffset(0)] public int Type; [FieldOffset(8)] public Finger Finger; }
    [StructLayout(LayoutKind.Sequential)] private struct Make { public int Type; public uint Count; public int Feedback; public IntPtr Monitor; public uint Width, Height; public int Options; }
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr CreateSyntheticPointerDevice2(in Make make);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool InjectSyntheticPointerInput(IntPtr device, [In] TypeInfo[] info, uint count);
    [DllImport("user32.dll")] private static extern void DestroySyntheticPointerDevice(IntPtr device);

    // 11 x 7 cm, in hundredths of a millimetre. Only gestures: these fingers can't move the pointer or click.
    private readonly IntPtr _device = CreateSyntheticPointerDevice2(new Make { Type = 5, Count = 5, Feedback = 3, Width = 11000, Height = 7000, Options = 3 });
    public bool Works => _device != 0;

    private void Send((double x, double y)[] fingers, int flags)
    {
        var all = fingers.Select((f, i) => new TypeInfo { Type = 5, Finger = new Finger { Type = 5, Id = (uint)i, Flags = flags, Himetric = new POINT { X = (int)Math.Round(f.x * 100), Y = (int)Math.Round(f.y * 100) } } }).ToArray();
        if (!InjectSyntheticPointerInput(_device, all, (uint)all.Length)) throw new Win32Exception();
    }

    /// <summary>Moves fingers along a path, in millimetres on the touchpad, with a reading every 7 ms like a real one.</summary>
    /// <param name="way">Where every finger is after a part (0 to 1) of the time.</param>
    public async Task Move(double ms, Func<double, (double x, double y)[]> way, double rest = 0)
    {
        const int inRange = 2, inContact = 4, down = 0x10000, update = 0x20000, up = 0x40000, confidence = 0x4000;
        await Task.Run(() =>
        {
            var clock = System.Diagnostics.Stopwatch.StartNew(); void Until(double t) { while (clock.Elapsed.TotalMilliseconds < t) Thread.Sleep(clock.Elapsed.TotalMilliseconds < t - 2 ? 1 : 0); }
            Send(way(0), down | inRange | inContact | confidence); double t = 7;
            for (; t <= ms; t += 7) { Until(t); Send(way(t / ms), update | inRange | inContact | confidence); }
            for (; t <= ms + rest; t += 7) { Until(t); Send(way(1), update | inRange | inContact | confidence); }
            Until(t); Send(way(1), up | confidence);
        });
    }
    public Task Swipe(double dx, double dy, double ms, double rest = 0) => Move(ms, s => [(48 - dx / 2 + dx * s, 35 - dy / 2 + dy * s), (64 - dx / 2 + dx * s, 34 - dy / 2 + dy * s)], rest);
    public void Dispose() { if (_device != 0) DestroySyntheticPointerDevice(_device); }
}
