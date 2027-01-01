using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using BanaNotes;

/// <summary>
/// Measures how far ink trails behind a simulated pen: --lag --library EMPTY_FOLDER for the app, --lagat WINDOW_TITLE X Y WIDTH for a page that is open in another program.
/// The pen moves at a steady speed over an empty page while the screen is read, so the distance to the end of the ink gives the delay.
/// It holds what the programs and Windows add, not the tablet and the screen. Moves the real pointer.
/// </summary>
internal static class LagTest
{
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Pen
    {
        public int Type; public uint Id, Frame; public int Flags; public IntPtr Device, Window; public POINT Pixel, Himetric, PixelRaw, HimetricRaw;
        public uint Time, History; public int InputData; public uint Keys; public ulong Counter; public int Change, Padding, PenFlags, PenMask; public uint Pressure, Rotation; public int TiltX, TiltY;
    }
    [StructLayout(LayoutKind.Explicit, Size = 152)] private struct TypeInfo { [FieldOffset(0)] public int Type; [FieldOffset(8)] public Pen Pen; }
    [StructLayout(LayoutKind.Sequential)] private struct Header { public int Size, W, H; public short Planes, Bits; public int A, B, C, D, E, F; }
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr CreateSyntheticPointerDevice(int type, uint count, int feedback);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool InjectSyntheticPointerInput(IntPtr device, [In] TypeInfo[] info, uint count);
    [DllImport("user32.dll")] private static extern void DestroySyntheticPointerDevice(IntPtr device);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flag);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref Header h, int usage, out IntPtr bits, IntPtr section, int offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int x2, int y2, int op);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? kind, string title);
    [DllImport("winmm.dll")] private static extern int timeBeginPeriod(int ms);

    internal readonly record struct Result(double Median, double Low, double High, int Frames, double Capture)
    { public override string ToString() => $"delay {Median,5:0.0} ms (from {Low:0} to {High:0}), {Frames} pictures, {Capture:0.0} ms to read each"; }

    /// <summary>Draws a level line and compares where the pen was with where the ink ends. Runs away from the window's thread.</summary>
    internal static Result Measure(IntPtr window, int x, int y, int width, double speed = 1500, double wave = 0)
    {
        timeBeginPeriod(1);
        const int tall = 9; var device = CreateSyntheticPointerDevice(3, 1, 1); if (device == 0) throw new System.ComponentModel.Win32Exception();
        void Send(double at, int flags, uint pressure)
        {
            var p = new POINT { X = (int)Math.Round(at), Y = y };
            if (GetAncestor(WindowFromPoint(p), 2) != window) throw new InvalidOperationException($"Another window covers {p.X},{p.Y}; stopping.");
            var t = new TypeInfo { Type = 3, Pen = new Pen { Type = 3, Flags = flags, Pixel = p, PenMask = 1, Pressure = pressure } };
            if (!InjectSyntheticPointerInput(device, [t], 1)) throw new System.ComponentModel.Win32Exception();
        }
        var screen = GetDC(0); var mem = CreateCompatibleDC(screen);
        var head = new Header { Size = 40, W = width, H = -tall, Planes = 1, Bits = 32 }; var dib = CreateDIBSection(screen, ref head, 0, out var bits, 0, 0); var old = SelectObject(mem, dib);
        var seen = new List<(double t, int front, double took)>(); bool stop = false; var clock = Stopwatch.StartNew(); var px = new int[width * tall]; var empty = new int[width * tall];
        void Read(int[] into) { BitBlt(mem, 0, 0, width, tall, screen, x, y - tall / 2, 0x00CC0020); Marshal.Copy(bits, into, 0, into.Length); }
        try
        {
            Send(x, 0x20000 | 2, 0); Thread.Sleep(80); Read(empty);
            var film = new Thread(() =>
            {
                while (!Volatile.Read(ref stop))
                {
                    double before = clock.Elapsed.TotalMilliseconds; Read(px); double after = clock.Elapsed.TotalMilliseconds;
                    int front = -1;
                    for (int c = width - 1; c >= 0 && front < 0; c--)
                        for (int r = 0; r < tall; r++)
                        { int a = px[r * width + c], b = empty[r * width + c]; if (Math.Abs((a & 255) - (b & 255)) + Math.Abs((a >> 8 & 255) - (b >> 8 & 255)) + Math.Abs((a >> 16 & 255) - (b >> 16 & 255)) > 70) { front = c; break; } }
                    seen.Add((after, front, after - before)); Thread.Sleep(1);
                }
            }) { Priority = ThreadPriority.AboveNormal };
            Send(x, 0x10000 | 2 | 4, 600); double start = clock.Elapsed.TotalMilliseconds; film.Start();
            double length = width - 40, whole = length / speed * 1000;
            for (double next = start; ;)
            {
                double now = clock.Elapsed.TotalMilliseconds; if (now - start > whole) break;
                Send(x + (now - start) / 1000 * speed, 0x20000 | 2 | 4, 600);
                next += 5; double wait = next - clock.Elapsed.TotalMilliseconds; if (wait > 0) Thread.Sleep((int)Math.Ceiling(wait));
            }
            Volatile.Write(ref stop, true); film.Join();
            Send(x + length, 0x40000 | 2, 0); Send(x + length, 0x20000, 0);
            // The start is left out, where everything still has to get going.
            var lag = seen.Where(s => s.front > 0 && s.t - start > whole * 0.25 && s.t - start < whole).Select(s => s.t - start - s.front / speed * 1000).Order().ToList();
            if (lag.Count == 0) return new(double.NaN, 0, 0, 0, 0);
            return new(lag[lag.Count / 2], lag[lag.Count / 20], lag[lag.Count * 19 / 20], lag.Count, seen.Average(s => s.took));
        }
        finally { stop = true; SelectObject(mem, old); DeleteObject(dib); DeleteDC(mem); ReleaseDC(0, screen); DestroySyntheticPointerDevice(device); }
    }

    public static async Task App(MainWindow w, string? shots)
    {
        w.Topmost = true; w.Activate(); await Task.Delay(800);
        var c = w.Canvas; c.Tool = Tool.Pen; var hwnd = new WindowInteropHelper(w).Handle; c.Page!.SetPaper(new Paper { Kind = PaperKind.Blank }); c.SetPaper(c.Page.Paper); await Task.Delay(300);
        var from = c.PointToScreen(new Point(60, 200)); var to = c.PointToScreen(new Point(c.ActualWidth - 60, 200)); double dpi = c.PointToScreen(new Point(0, 100)).Y - c.PointToScreen(new Point(0, 0)).Y;
        var all = new List<double>(); double usual = w.LibrarySettings.Pens[0].Width;
        var spots = System.IO.Path.Combine(w.LibraryForTest.Root, "spots.png"); var dots = new byte[64 * 64 * 4]; for (int i = 0; i < 64 * 64; i++) { bool dot = (i % 64 / 16 + i / 64 / 16) % 2 == 0; dots[i * 4] = (byte)(dot ? 40 : 200); dots[i * 4 + 1] = (byte)(dot ? 60 : 30); dots[i * 4 + 2] = (byte)(dot ? 190 : 40); dots[i * 4 + 3] = 255; }
        System.IO.File.WriteAllBytes(spots, Pictures.ToPng(System.Windows.Media.Imaging.BitmapSource.Create(64, 64, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, dots, 256))); var pattern = w.SaveTexture(spots)!;
        foreach (var kind in new[] { "pen", "highlighter", "textured pen", "thick pen", "pen without the fast layer" })
        {
        w.LibrarySettings.FastInk = !kind.Contains("without"); w.LibrarySettings.Pen = w.LibrarySettings.Pens.FindIndex(p => p.Highlighter == (kind == "highlighter")); w.LibrarySettings.Pens[w.LibrarySettings.Pen].Texture = kind.StartsWith("textured") ? new Texture { File = pattern.File, Size = 40 } : null; w.LibrarySettings.Pens[w.LibrarySettings.Pen].Width = kind == "thick pen" ? 10 * Units.Mm : kind == "highlighter" ? w.LibrarySettings.Pens[w.LibrarySettings.Pen].Width : usual; c.Tool = Tool.Pen; all.Clear();
        for (int i = 0; i < 4; i++)
        {
            int y = (int)(from.Y + i * dpi * 0.3); var r = await Task.Run(() => Measure(hwnd, (int)from.X, y, (int)(to.X - from.X), 900 * dpi / 100)); all.Add(r.Median); await Task.Delay(200);
            c.Page.Change([.. c.Page.Items], []);
        }
        if (!kind.Contains("without"))
        {
            c.Page!.Change([.. c.Page.Items], []); await Task.Delay(200); int pw = (int)(dpi * 6), ph = (int)(dpi * 2.4);
            var r = await Task.Run(() => Compare(hwnd, (int)from.X, (int)from.Y, pw, ph, dpi, (px, name) =>
            {
                if (shots == null) return; using var f = System.IO.File.Create(System.IO.Path.Combine(shots, $"{kind}-{name}.png")); var e = new System.Windows.Media.Imaging.PngBitmapEncoder();
                e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(pw, ph, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, px, pw * 4))); e.Save(f);
            }));
            Console.WriteLine($"{(r.different <= r.resting / 200 ? "" : "FAILED: ")}{kind}: fast and finished ink differ in {r.different} of {r.resting} pixels, at most by {r.most} of 255");
            c.Page.Change([.. c.Page.Items], []); await Task.Delay(200);
        }
        if (!kind.Contains("without")) for (int again = 0; again < 3; again++)
        {
            // The spot may not flicker or change its colour when the finished stroke moves from the fast layer to the page.
            var spot = await Task.Run(() => Change(hwnd, (int)from.X, (int)(from.Y + dpi * (0.5 + again)), (int)dpi * 2)); var looks = spot.SkipWhile(v => v == 0).Skip(1).Distinct().ToList();
            Console.WriteLine(looks.Count == 1 ? $"{kind}: changes over without flicker" : $"FAILED: {kind} flickers: {string.Join(" ", spot)}");
        }
        Console.WriteLine($"{kind,-28} {string.Join("  ", all.Select(a => $"{a,5:0.0}"))} ms, fast layer {c.HasFastInk}");
        }
    }

    /// <summary>Compares a waving stroke with changing pressure on the fast layer, with the pen resting at its end, with the same stroke on the page.</summary>
    internal static (int most, int different, int resting) Compare(IntPtr window, int x, int y, int w, int h, double dpi, Action<int[], string> save)
    {
        var device = CreateSyntheticPointerDevice(3, 1, 1); var screen = GetDC(0); var mem = CreateCompatibleDC(screen); var head = new Header { Size = 40, W = w, H = -h, Planes = 1, Bits = 32 }; var dib = CreateDIBSection(screen, ref head, 0, out var bits, 0, 0); var old = SelectObject(mem, dib);
        int[] Read() { BitBlt(mem, 0, 0, w, h, screen, x, y, 0x00CC0020); var px = new int[w * h]; Marshal.Copy(bits, px, 0, px.Length); return px; }
        void Send(double t, int flags)
        {
            var p = new POINT { X = (int)(x + w * (0.08 + 0.8 * t)), Y = (int)(y + h * (0.5 + 0.35 * Math.Sin(t * 14))) }; if (GetAncestor(WindowFromPoint(p), 2) != window) throw new InvalidOperationException("Another window is in the way; stopping.");
            InjectSyntheticPointerInput(device, [new TypeInfo { Type = 3, Pen = new Pen { Type = 3, Flags = flags, Pixel = p, PenMask = 1, Pressure = (flags & 4) == 0 ? 0 : (uint)(520 + 420 * Math.Sin(t * 9)) } }], 1);
        }
        try
        {
            Send(0, 0x20000 | 2); Thread.Sleep(30); Send(0, 0x10000 | 2 | 4);
            for (int i = 1; i <= 90; i++) { Send(i / 90.0, 0x20000 | 2 | 4); Thread.Sleep(4); }
            Thread.Sleep(150); var fast = Read(); Send(1, 0x40000 | 2); Send(1, 0x20000); Thread.Sleep(300); var page = Read(); save(fast, "fast"); save(page, "page");
            int most = 0, different = 0, ink = 0; for (int i = 0; i < fast.Length; i++) { int d = 0; for (int k = 0; k < 24; k += 8) d = Math.Max(d, Math.Abs((fast[i] >> k & 255) - (page[i] >> k & 255))); most = Math.Max(most, d); if (d > 60) different++; if (page[i] != page[0]) ink++; }
            return (most, different, ink);
        }
        finally { SelectObject(mem, old); DeleteObject(dib); DeleteDC(mem); ReleaseDC(0, screen); DestroySyntheticPointerDevice(device); }
    }

    /// <summary>What a spot on the screen looked like around the end of a stroke, one number for each picture: how far its colour is from the page.</summary>
    internal static List<int> Change(IntPtr window, int x, int y, int length)
    {
        timeBeginPeriod(1); var device = CreateSyntheticPointerDevice(3, 1, 1); var seen = new List<int>(); bool stop = false;
        void Send(double at, int flags, uint pressure)
        {
            var p = new POINT { X = (int)at, Y = y }; if (GetAncestor(WindowFromPoint(p), 2) != window) throw new InvalidOperationException("Another window is in the way; stopping.");
            InjectSyntheticPointerInput(device, [new TypeInfo { Type = 3, Pen = new Pen { Type = 3, Flags = flags, Pixel = p, PenMask = 1, Pressure = pressure } }], 1);
        }
        var screen = GetDC(0); var mem = CreateCompatibleDC(screen); var head = new Header { Size = 40, W = 1, H = -1, Planes = 1, Bits = 32 }; var dib = CreateDIBSection(screen, ref head, 0, out var bits, 0, 0); var old = SelectObject(mem, dib);
        try
        {
            int Spot() { BitBlt(mem, 0, 0, 1, 1, screen, x + length / 2, y, 0x00CC0020); return Marshal.ReadInt32(bits); }
            Send(x, 0x20000 | 2, 0); Thread.Sleep(60); int empty = Spot();
            var film = new Thread(() => { while (!Volatile.Read(ref stop)) { int c = Spot(); seen.Add(Math.Abs((c & 255) - (empty & 255)) + Math.Abs((c >> 8 & 255) - (empty >> 8 & 255)) + Math.Abs((c >> 16 & 255) - (empty >> 16 & 255))); Thread.Sleep(2); } });
            Send(x, 0x10000 | 2 | 4, 600); film.Start();
            for (int i = 1; i <= 40; i++) { Send(x + length * i / 40.0, 0x20000 | 2 | 4, 600); Thread.Sleep(5); }
            Send(x + length, 0x40000 | 2, 0); Send(x + length, 0x20000, 0); Thread.Sleep(350);
            stop = true; film.Join(); return seen;
        }
        finally { stop = true; SelectObject(mem, old); DeleteObject(dib); DeleteDC(mem); ReleaseDC(0, screen); DestroySyntheticPointerDevice(device); }
    }

    /// <summary>How another program moves its page under two simulated fingers: --panat WINDOW_TITLE X Y WIDTH HEIGHT. Inside that part of the screen there have to be level black lines on white that end inside it on the right.</summary>
    public static int Pan(string title, int x, int y, int w, int h)
    {
        var window = FindWindow(null, title); if (window == 0) { Console.WriteLine("No window with this title."); return 1; }
        timeBeginPeriod(1); using var pad = new Touchpad(); if (!pad.Works) return 1; var screen = GetDC(0); var mem = CreateCompatibleDC(screen); int most = Math.Max(w, h);
        var tall = new Header { Size = 40, W = 1, H = -h, Planes = 1, Bits = 32 }; var wide = new Header { Size = 40, W = w, H = -1, Planes = 1, Bits = 32 }; var a = CreateDIBSection(screen, ref tall, 0, out var pa, 0, 0); var b = CreateDIBSection(screen, ref wide, 0, out var pb, 0, 0); var first = SelectObject(mem, a);
        var col = new int[h]; var row = new int[w]; bool Dark(int c) => (c & 255) < 110 && (c >> 8 & 255) < 110;
        (int x, int y) Look()
        {
            SelectObject(mem, a); BitBlt(mem, 0, 0, 1, h, screen, x + 40, y, 0x00CC0020); Marshal.Copy(pa, col, 0, h); int down = Array.FindLastIndex(col, Dark); if (down < 0) return (-1, -1);
            SelectObject(mem, b); BitBlt(mem, 0, 0, w, 1, screen, x, y + down - 5, 0x00CC0020); Marshal.Copy(pb, row, 0, w); return (Array.FindLastIndex(row, Dark), down);
        }
        SetCursorPos(x + w / 2, y + h / 2); Thread.Sleep(300); if (GetAncestor(WindowFromPoint(new POINT { X = x + w / 2, Y = y + h / 2 }), 2) != window) { Console.WriteLine("covered"); return 1; }
        foreach (var (name, dx, dy, ms, rest) in new[] { ("up", 0.0, -14.0, 260.0, 120.0), ("left", -20, 0, 260, 120), ("45", -12, -12, 260, 120), ("24", -18, -8, 260, 120), ("66", -6, -13, 260, 120), ("slow", -10, -8, 900, 120), ("thrown", -8, -5, 120, 0) })
        {
            pad.Swipe(20, 24, 200).Wait(); Thread.Sleep(900); pad.Swipe(20, 24, 200).Wait(); Thread.Sleep(1300); var from = Look(); var seen = new List<(double t, int x, int y)>(); bool stop = false; var clock = Stopwatch.StartNew(); double end = 0;
            var film = new Thread(() => { while (!Volatile.Read(ref stop)) { var p = Look(); if (seen.Count == 0 || seen[^1].x != p.x || seen[^1].y != p.y) seen.Add((clock.Elapsed.TotalMilliseconds, p.x, p.y)); Thread.Sleep(1); } }); film.Start();
            pad.Swipe(dx, dy, ms, rest).Wait(); end = clock.Elapsed.TotalMilliseconds; Thread.Sleep(1600); stop = true; film.Join(); var to = seen[^1];
            Console.WriteLine($"{name,-7} {to.x - from.x,5},{to.y - from.y,5} px, {seen.Count - 1} pictures, first after {(seen.Count > 1 ? seen[1].t : 0):0} ms, fingers lifted at {end:0}, still at {to.t:0}: {string.Join(" ", seen.Zip(seen.Skip(1), (p, q) => $"{p.x - q.x},{p.y - q.y}").Take(45))}");
        }
        SelectObject(mem, first); DeleteObject(a); DeleteObject(b); DeleteDC(mem); ReleaseDC(0, screen); return 0;
    }
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);

    public static int Other(string title, int x, int y, int width, double speed)
    {
        var h = FindWindow(null, title); if (h == 0) { Console.WriteLine("No window with this title."); return 1; }
        for (int i = 0; i < 6; i++) { Console.WriteLine($"line {i + 1}: {Measure(h, x, y + i * 60, width, speed)}"); Thread.Sleep(300); }
        return 0;
    }
}
