using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using BanaNotes;

internal static partial class UiTest
{
    /// <summary>Two fingers on a simulated touchpad: directions, smoothness, glide and pinch. Run with  --fingers --library EMPTY_FOLDER. Moves the real pointer.</summary>
    private static async Task Fingers(MainWindow w)
    {
        w.Topmost = true; w.Activate(); await Task.Delay(700); var c = w.Canvas; var hwnd = new WindowInteropHelper(w).Handle; var mouse = WhereIsMouse(); using var pad = new Touchpad(); Check(pad.Works, "touchpad simulator starts"); if (!pad.Works) return;
        c.Page!.Change([], [new TextItem { Text = ".", X = 6000, Y = 6000 }]); var at = c.PointToScreen(new(c.ActualWidth / 2, c.ActualHeight / 2)); if (GetAncestor(WindowFromPoint(new POINT { X = (int)at.X, Y = (int)at.Y }), 2) != hwnd) throw new InvalidOperationException("The test window is covered; stopping."); SetCursorPos((int)at.X, (int)at.Y); await Task.Delay(100);
        bool shown = Environment.GetEnvironmentVariable("TRACE") != null; var log = new List<string>(); HwndSource.FromHwnd(hwnd)!.AddHook((IntPtr h, int m, IntPtr a, IntPtr b, ref bool d) => { if (m is 0x20A or 0x20E) log.Add($"{(m == 0x20A ? "V" : "H")}{(short)(a.ToInt64() >> 16)}"); else if (m == 0x250) log.Add("HIT"); return 0; });
        async Task<(Vector way, List<(double t, Vector v)> steps)> Do(Func<Task> act, int after = 1500)
        {
            c.ZoomTo(1); c.ScrollTo(2500, 2500); await Task.Delay(200); log.Clear(); var from = c.ViewOrigin; var track = new List<(double t, Point p)>(); void Watch(object? _, EventArgs e) => track.Add((((RenderingEventArgs)e).RenderingTime.TotalMilliseconds, c.ViewOrigin)); CompositionTarget.Rendering += Watch;
            await act(); await Task.Delay(after); CompositionTarget.Rendering -= Watch; return (c.ViewOrigin - from, [.. track.Zip(track.Skip(1), (a, b) => (b.t - a.t, b.p - a.p))]);
        }
        double Angle(Vector v) => Math.Atan2(v.Y, v.X) * 180 / Math.PI; double Apart(double a, double b) => Math.Abs(((a - b) % 360 + 540) % 360 - 180);
        try
        {
            Check(c.HasFingers, "BanaNotes reads the touchpad itself");
            // Windows itself pulls a slanted movement a little towards up and down or sideways, for every program. OneNote gets the same.
            foreach (var (dx, dy, near) in new[] { (0.0, -20.0, 0.5), (-20, 0, 0.5), (-14, -14, 1.5), (14, -14, 1.5), (-9, -18, 9), (-18, -9, 9), (12, 16, 6), (-1, -20, 3) })
            {
                var (way, steps) = await Do(() => pad.Swipe(dx, dy, 220, 60), 900); double wanted = Math.Atan2(-dy, -dx) * 180 / Math.PI, got = Angle(way); var on = steps.Where(x => x.v.Length > 1).ToList();
                var mid = on.Skip(4).SkipLast(3).Select(x => x.v.Length / x.t).ToList(); double avg = mid.Average(), uneven = Math.Sqrt(mid.Average(m => (m / avg - 1) * (m / avg - 1)));
                Console.WriteLine($"fingers {wanted,4:0}°, page {got,6:0.0}°, {way.Length,4:0} px, uneven {uneven,4:P0}{(shown ? "  " + string.Join(" ", steps.Where(x => x.v.Length > 0.05).Select(x => $"{x.v.X:0.0};{x.v.Y:0.0}")) : "")}");
                Check(Apart(wanted, got) <= near && way.Length > 100, $"fingers at {wanted:0}° move the page at {got:0.0}°"); Check(log.All(l => l == "HIT"), "without wheel messages: " + string.Join(" ", log.Take(4)));
                Check(on.Take(6).All(x => Apart(Angle(x.v), got) < 14), "in that direction from the first moment: " + string.Join(" ", on.Take(6).Select(x => $"{Angle(x.v):0}°"))); Check(steps.All(x => x.v * way >= -0.35 * way.Length), "and never back");
                Check(uneven < 0.22, $"evenly ({uneven:P0} off)");
            }
            // A curve: right, down, left, up again
            { var (way, steps) = await Do(() => pad.Move(900, t => { double a = t * 2 * Math.PI; (double, double) At(double x, double y) => (x + 9 * Math.Cos(a), y + 9 * Math.Sin(a)); return [At(45, 35), At(60, 34)]; }, 150), 700); var quarter = steps.Where(x => x.v.Length > 1).Select(x => (int)Math.Floor((Angle(x.v) + 180) / 45) % 8).Distinct().Count(); Check(quarter == 8, $"a circle goes through all directions ({quarter} of 8)"); Check(way.Length < 40, $"and comes back ({way.Length:0} px away)"); }
            // Thrown: it glides on, slower and slower. New fingers catch it.
            {
                var (way, steps) = await Do(() => pad.Swipe(-9, -14, 90), 2000); var glide = steps.Where(x => x.v.Length > 0.6).ToList(); Console.WriteLine($"thrown: {way.Length:0} px at {Angle(way):0}° in {glide.Sum(x => x.t):0} ms");
                Check(way.Length > 250 && glide.Sum(x => x.t) is > 300 and < 1700, $"a throw glides on ({way.Length:0} px)"); Check(glide.TakeLast(5).Average(x => x.v.Length / x.t) < glide.Max(x => x.v.Length / x.t) / 6, "and ends softly"); Check(!c.IsMoving, "until it rests");
                Point caught = default; (_, steps) = await Do(async () => { await pad.Swipe(-9, -14, 90); await Task.Delay(120); Check(c.IsMoving, "still gliding"); await pad.Swipe(0, -2, 420); caught = c.ViewOrigin; }, 700); Check((c.ViewOrigin - caught).Length < 6 && !c.IsMoving, $"new fingers catch it ({(c.ViewOrigin - caught).Length:0.0} px)");
                var (one, _) = await Do(() => pad.Swipe(-6, -10, 80), 1300); var (three, _) = await Do(async () => { for (int i = 0; i < 3; i++) { await pad.Swipe(-6, -10, 80); await Task.Delay(90); } }, 1500); Check(three.Length > one.Length * 1.8 && Apart(Angle(three), Angle(one)) < 6, $"several throws add up ({one.Length:0}, {three.Length:0} px)");
            }
            // Pinching keeps the place under the pointer
            {
                var spot = c.PointFromScreen(new(at.X, at.Y)); Point under = default; double worst = 0; void Under(object? _, EventArgs e) { if (c.Zoom != 1) worst = Math.Max(worst, (c.ToView(under) - spot).Length); }
                foreach (var (from, to, name) in new[] { (12.0, 34.0, "apart"), (34, 12, "together") })
                {
                    worst = 0; await Do(async () => { under = c.ToPage(spot); CompositionTarget.Rendering += Under; await pad.Move(320, t => { double r = (from + (to - from) * t) / 2; return [(55 - r, 35 + r * 0.3), (55 + r, 35 - r * 0.3)]; }, 40); }, 700); CompositionTarget.Rendering -= Under;
                    Check(name == "apart" ? c.Zoom > 1.6 : c.Zoom < 0.62, $"fingers {name}: zoom {c.Zoom:0.00}"); Check(worst < 8 && log.All(l => l == "HIT"), $"the place under the pointer stays ({worst:0.0} px, the mouse was moved by {WhereIsMouse().X - (int)at.X},{WhereIsMouse().Y - (int)at.Y})");
                }
                await Do(async () => { for (int i = 0; i < 4; i++) { await pad.Move(160, t => [(48 - 22 * t, 35), (62 + 22 * t, 35)]); await Task.Delay(60); } }, 500); Check(c.Zoom is > 5.8 and <= NoteCanvas.MaxZoom, $"zooming ends at the largest size ({c.Zoom:0.0})");
                var (way, _) = await Do(() => pad.Swipe(-10, -10, 200, 60), 700); Check(Math.Abs(c.Zoom - 1) < 1e-9 && way.X > 50 && way.Y > 50, "moving works again after zooming, at the same size");
            }
            { double small = 0; keybd_event(0x11, 0, 0, 0); try { c.ZoomTo(1); await pad.Swipe(0, 12, 200); await Task.Delay(400); small = c.Zoom; } finally { keybd_event(0x11, 0, 2, 0); } Check(small != 1, $"with Ctrl, fingers zoom like a wheel ({small:0.00})"); await Task.Delay(100); }
            // None gets lost, also right after a pinch, which leaves tiny remainders of rounding behind
            {
                int moved = 0, zoomed = 0;
                for (int i = 0; i < 12; i++)
                {
                    double end = i % 2 == 0 ? 34 : 12, begin = 46 - end; c.ZoomTo(1); await pad.Move(120, t => { double r = (begin + (end - begin) * t) / 2; return [(55 - r, 35), (55 + r, 35)]; }); await Task.Delay(90); if (Math.Abs(c.Zoom - 1) > 0.15) zoomed++;
                    c.ZoomTo(1); c.ScrollTo(2500, 2500); await pad.Swipe(-7, i % 3 * 5 - 5, 90, 60); await Task.Delay(60); if (c.ViewOrigin.X > 2520) moved++; await Task.Delay(i * 9);
                }
                Check(zoomed == 12 && moved == 12, $"every one of many quick gestures counts ({zoomed} and {moved} of 12)");
            }
            // Edges, other pages, and the list beside the page
            { c.ZoomTo(1); c.ScrollTo(0, 0); await pad.Swipe(14, 14, 150); await Task.Delay(900); Check(c.ViewOrigin.X <= 0 && c.ViewOrigin.X >= c.Extent.Left && c.ViewOrigin.Y >= c.Extent.Top, "stops at the edge of the page"); }
            {
                await pad.Swipe(-9, -14, 90); await Task.Delay(40); c.Page.Change([], [new TextItem { Text = "x", X = 100, Y = 100 }]); c.ScrollTo(300, 300); var rest = c.ViewOrigin; await Task.Delay(500); Check(c.ViewOrigin == rest, "jumping somewhere ends the glide");
                await pad.Swipe(-9, -14, 90); await Task.Delay(40); c.GlideTo(900, 700); await Task.Delay(1500); Check((c.ViewOrigin - new Point(900, 700)).Length < 1, "and so does gliding there");
                var bar = w.PointToScreen(new(60, 300)); SetCursorPos((int)bar.X, (int)bar.Y); await Task.Delay(100); var still = c.ViewOrigin; log.Clear(); await pad.Swipe(0, -14, 200); await Task.Delay(300); Check(c.ViewOrigin == still && log.Any(l => l[0] == 'V'), "over the list of pages, the page stays and the list gets the wheel");
            }
        }
        finally { SetCursorPos(mouse.X, mouse.Y); }
    }
}
