using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using BanaNotes;

internal static partial class UiTest
{
    /// <summary>
    /// Moves tools, pens and tabs with the real pointer and a simulated pen, scrolls in all directions, and photographs selections.
    /// Run with  --bars FOLDER --library EMPTY_FOLDER. Moves the real pointer.
    /// </summary>
    private static async Task Bars(MainWindow w, string outDir)
    {
        w.Topmost = true; w.Activate(); await Task.Delay(700);
        var c = w.Canvas; var s = w.LibrarySettings; var hwnd = new WindowInteropHelper(w).Handle; var mouse = WhereIsMouse(); var device = CreateSyntheticPointerDevice(3, 1, 1);
        T Get<T>(string name) where T : class => (T)w.FindName(name);
        var draw = Get<Panel>("DrawTools"); var tabs = Get<Panel>("Tabs"); var panel = Get<System.Windows.Controls.Primitives.Popup>("Options"); FrameworkElement Tool(string key) => w.ButtonOf(key)!;
        Point Mid(FrameworkElement e) => e.TranslatePoint(new Point(e.ActualWidth / 2, e.ActualHeight / 2), w);
        POINT Screen(Point p)
        {
            var q = w.PointToScreen(p); var r = new POINT { X = (int)Math.Round(q.X), Y = (int)Math.Round(q.Y) };
            if (GetAncestor(WindowFromPoint(r), 2) != hwnd) throw new InvalidOperationException($"The test window is covered at {r.X},{r.Y}; stopping."); return r;
        }
        async Task Go(Point p) { var q = Screen(p); SetCursorPos(q.X, q.Y); await Task.Delay(12); }
        async Task Drag(Point a, Point b, int hold, string? shot = null, bool escape = false)
        {
            await Go(a); mouse_event(2, 0, 0, 0, 0);
            try
            {
                await Task.Delay(Math.Max(25, hold)); for (int i = 1; i <= 24; i++) await Go(a + (b - a) * i / 24.0); await Task.Delay(180);
                if (shot != null) Save(w, System.IO.Path.Combine(outDir, shot));
                if (escape) { keybd_event(0x1B, 0, 0, 0); await Task.Delay(20); keybd_event(0x1B, 0, 2, 0); await Task.Delay(60); }
            }
            finally { mouse_event(4, 0, 0, 0, 0); }
            await Task.Delay(260); w.UpdateLayout();
        }
        async Task PenTo(Point a, Point b, int hold)
        {
            async Task Send(Point p, int flags, uint pressure)
            {
                var t = new TypeInfo { Type = 3, Pen = new Pen { Type = 3, Id = 0, Flags = flags, Pixel = Screen(p), PenMask = 1, Pressure = pressure } };
                if (!InjectSyntheticPointerInput(device, [t], 1)) throw new System.ComponentModel.Win32Exception(); await Task.Delay(12);
            }
            await Send(a, 0x20000 | 2, 0); await Send(a, 0x10000 | 2 | 4, 500); for (int t = 0; t < hold; t += 27) { await Send(a, 0x20000 | 2 | 4, 500); await Task.Delay(15); }
            if (a != b) for (int i = 1; i <= 24; i++) await Send(a + (b - a) * i / 24.0, 0x20000 | 2 | 4, 500);
            await Task.Delay(150); await Send(b, 0x40000 | 2, 0); await Send(b, 0x20000, 0); await Task.Delay(300); w.UpdateLayout();
        }
        string Order() => string.Join(" ", s.DrawBar); string start = Order();
        try
        {
            Check(start == "undo redo | select lasso hand text | pens eraser shape | area space settings", "Draw starts with undo and redo: " + start);
            Check(!Get<FrameworkElement>("UndoButton").IsVisible && !Tool("undo").IsEnabled && Tool("undo").IsVisible, "and the corner doesn't repeat them");

            // Holding, then dragging
            await Drag(Mid(Tool("lasso")), Mid(Tool("settings")) + new Vector(30, 0), 420, "bar-drag.png");
            Check(Order() == "undo redo | select hand text | pens eraser shape | area space settings lasso", "held and dragged to the end: " + Order()); Check(c.Tool != BanaNotes.Tool.Lasso, "without choosing the tool");
            Check(draw.Children.OfType<FrameworkElement>().All(x => x.Opacity == 1), "nothing stays lifted");
            await Drag(Mid(Tool("lasso")), Mid(Tool("select")) - new Vector(12, 0), 0); Check(Order().StartsWith("undo redo | lasso select"), "also without waiting: " + Order());
            // A click with an unsteady hand is still a click
            await Drag(Mid(Tool("lasso")), Mid(Tool("lasso")) + new Vector(6, 3), 0); Check(c.Tool == BanaNotes.Tool.Lasso, "a slow click still chooses the tool"); await Go(Mid(Tool("hand"))); mouse_event(2, 0, 0, 0, 0); await Task.Delay(40); mouse_event(4, 0, 0, 0, 0); await Task.Delay(100); Check(c.Tool == BanaNotes.Tool.Hand, "and so does a quick one"); c.Tool = BanaNotes.Tool.Lasso; string was = Order();
            await Drag(Mid(Tool("eraser")), Mid(Tool("undo")), 420, null, true); Check(Order() == was && c.Tool == BanaNotes.Tool.Lasso && w.ButtonOf("eraser")!.IsVisible, "Esc puts it back: " + Order());
            await Drag(Mid(Tool("undo")), Mid(Tool("redo")) + new Vector(14, 0), 420); Check(Order().StartsWith("redo undo |"), "a tool that can't be used now can still be moved: " + Order());

            // Pens
            var pens = s.Pens.ToList(); var chosen = pens[s.Pen]; await Drag(Mid(w.PensOnDraw[0]), Mid(w.PensOnDraw[2]) + new Vector(8, 0), 420);
            Check(s.Pens.SequenceEqual([pens[1], pens[2], pens[0], .. pens.Skip(3)]) && s.Pens[s.Pen] == chosen && Order().Contains("| pens eraser"), "a pen moves among the pens and the chosen one stays chosen: " + Order());
            await Drag(Mid(w.PensOnDraw[0]), Mid(Tool("redo")) - new Vector(12, 0), 420); Check(s.DrawBar[0].StartsWith("pen:") && s.Pens[0] == pens[1] && w.PensOnDraw.Count == pens.Count + 1, "or anywhere else on the bar: " + Order()[..40]);
            await Drag(Mid(w.PensOnDraw[0]), Mid(w.PensOnDraw[1]) - new Vector(8, 0), 420); Check(Order().Contains("| pens eraser"), "and back: " + Order());

            // Tabs, also without them opening
            w.ShowTab("Draw"); var view = tabs.Children.OfType<FrameworkElement>().First(t => t.Name == "ViewTab"); await Drag(Mid(view), Mid(Get<FrameworkElement>("DrawTab")) - new Vector(12, 0), 420);
            Check(s.Tabs.SequenceEqual(["FileTab", "ViewTab", "DrawTab", "InsertTab", "MyTab"]) && draw.IsVisible, "tabs move too: " + string.Join(" ", s.Tabs)); s.Tabs = [];

            // Locked
            s.MoveTools = false; was = Order(); await Drag(Mid(Tool("shape")), Mid(Tool("redo")), 420); Check(Order() == was, "locked, nothing moves"); s.MoveTools = true;

            // With the pen
            was = Order(); await PenTo(Mid(Tool("eraser")), Mid(Tool("eraser")), 0); Check(c.Tool == BanaNotes.Tool.Eraser && Order() == was, "pen: a tap chooses");
            await PenTo(Mid(Tool("shape")), Mid(Tool("redo")) - new Vector(14, 0), 480); Check(Order().StartsWith("shape redo undo"), "pen: held and dragged: " + Order()); Check(w.MenuForTest?.IsOpen != true, "pen: holding opens no menu");
            await PenTo(Mid(Tool("shape")), Mid(Tool("undo")) + new Vector(14, 0), 0); Check(Order().StartsWith("redo undo shape"), "pen: also without waiting: " + Order());

            // The own bar and the one in fullscreen
            s.MyBar.AddRange(["pdf", "|", "undo", "redo"]); w.ShowTab("Draw"); w.RebuildBarsForTest(); w.ShowTab("My"); await Task.Delay(150);
            await Drag(Mid(Tool("redo")), Mid(Tool("pdf")) - new Vector(12, 0), 420); Check(string.Join(" ", s.MyBar) == "redo pdf | undo", "the own bar: " + string.Join(" ", s.MyBar));
            w.SetFull(true); await Task.Delay(800); await Drag(Mid(Tool("eraser")), Mid(Tool("undo")) - new Vector(12, 0), 420, "bar-full.png"); Check(s.FullBar[0] == "eraser", "the bar in fullscreen: " + string.Join(" ", s.FullBar)); w.SetFull(false); await Task.Delay(800);

            // Undo and redo as tools
            w.ShowTab("Draw"); await Task.Delay(100); async Task Click(FrameworkElement e) { await Go(Mid(e)); mouse_event(2, 0, 0, 0, 0); await Task.Delay(30); mouse_event(4, 0, 0, 0, 0); await Task.Delay(250); }
            var ink = new List<Item>(); foreach (var (x, y, turns) in new[] { (120.0, 200.0, 6.0), (140, 260, 9), (120, 320, 5) })
            { var p = new List<float>(); for (int k = 0; k <= 120; k++) p.AddRange([(float)(x + k * 3.4), (float)(y + Math.Sin(k / 120.0 * Math.PI * turns) * 16), (float)(0.35 + 0.3 * Math.Sin(k / 9.0))]); ink.Add(new StrokeItem { Points = [.. p], Color = "#1F5FBF", Width = 3 }); }
            c.Page!.Change([], ink); await Task.Delay(120); Check(Tool("undo").IsEnabled && !Tool("redo").IsEnabled, "something can be undone"); int before = c.Page.Items.Count;
            await Click(Tool("undo")); Check(c.Page.Items.Count == before - 3 && Tool("redo").IsEnabled, "undo takes the last change back"); await Click(Tool("redo")); Check(c.Page.Items.Count == before, "redo brings it again");

            // Selections in every look
            foreach (var paper in new[] { "#FFFFFF", "#1B2A41" })
                foreach (var style in Enum.GetValues<AreaStyle>())
                {
                    c.SetPaper(new Paper { Color = paper }); s.Area = new() { Style = style }; c.Tool = BanaNotes.Tool.Select; c.ClearSelection(); await Task.Delay(520); var o = c.TranslatePoint(new(0, 0), w);
                    await Go(new(o.X + 80, o.Y + 160)); mouse_event(2, 0, 0, 0, 0); await Task.Delay(30); await Go(new(o.X + 300, o.Y + 250)); await Go(new(o.X + 580, o.Y + 290)); await Task.Delay(60); string on = paper == "#FFFFFF" ? "white" : "dark";
                    SaveCanvas(c, System.IO.Path.Combine(outDir, $"sel-{on}-{style}-1.png")); mouse_event(4, 0, 0, 0, 0); await Task.Delay(120); Check(c.Selected.Count >= 2, $"{style} selects ({c.Selected.Count})"); SaveCanvas(c, System.IO.Path.Combine(outDir, $"sel-{on}-{style}-2.png"));
                }
            c.SetPaper(new Paper()); s.Area = new(); c.ClearSelection();

            // Two fingers in any direction
            var middle = c.TranslatePoint(new(c.ActualWidth / 2, c.ActualHeight / 2), w); await Go(middle); var at = Screen(middle); nint Spot = (at.Y & 0xFFFF) << 16 | at.X & 0xFFFF;
            async Task<List<(Point p, double t)>> Swipe(int dx, int dy, int times)
            {
                c.ZoomTo(1); c.ScrollTo(300, 300); await Task.Delay(120); var track = new List<(Point, double)>(); void Watch(object? _, EventArgs e) => track.Add((c.ViewOrigin, ((RenderingEventArgs)e).RenderingTime.TotalSeconds)); CompositionTarget.Rendering += Watch;
                for (int i = 0; i < times; i++) { if (dy != 0) SendMessage(hwnd, 0x20A, (nint)((long)(short)-dy << 16), Spot); if (dx != 0) SendMessage(hwnd, 0x20E, (nint)((long)(short)dx << 16), Spot); await Task.Delay(8); }
                await Task.Delay(600); CompositionTarget.Rendering -= Watch; return track;
            }
            c.Page.Change([], [new TextItem { Text = ".", X = 3000, Y = 3000 }]);
            foreach (var (dx, dy) in new[] { (12, 12), (-9, 14), (15, 5), (6, 16), (-14, -6) })
            {
                var track = await Swipe(dx, dy, 24); var way = c.ViewOrigin - new Point(300, 300); double wanted = Math.Atan2(dy, dx) * 180 / Math.PI, got = Math.Atan2(way.Y, way.X) * 180 / Math.PI;
                Check(way.Length > 120 && Math.Abs(wanted - got) < 3, $"two fingers towards {wanted:0}° move the page towards {got:0.0}° ({way.Length:0})");
                // Smooth: along the way it never leaves the straight line, and no picture stands still between two that move
                var moving = track.Zip(track.Skip(1), (a, b) => b.p - a.p).ToList(); int first = moving.FindIndex(v => v.Length > 0.2), last = moving.FindLastIndex(v => v.Length > 0.2); var steps = moving.GetRange(first, last - first + 1); var line = way; line.Normalize();
                double off = track.Max(x => Math.Abs(Vector.CrossProduct(line, x.p - new Point(300, 300)))); double jump = steps.Zip(steps.Skip(1), (a, b) => Math.Abs(b.Length - a.Length)).Max(); Check(off < 4 && steps.Count(v => v.Length < 0.05) == 0, $"evenly ({steps.Count} steps, {off:0.0} off the line, largest change {jump:0.0})");
            }
            await Swipe(1, 24, 20); Check(Math.Abs(c.ViewOrigin.X - 300) < 0.5, $"fingers that go almost straight stay straight ({c.ViewOrigin.X - 300:0.0})");
            await Swipe(0, 24, 20); double x0 = c.ViewOrigin.X; for (int i = 0; i < 20; i++) { SendMessage(hwnd, 0x20A, (nint)((long)(short)-14 << 16), Spot); SendMessage(hwnd, 0x20E, (nint)((long)14 << 16), Spot); await Task.Delay(12); } await Task.Delay(500);
            Check(c.ViewOrigin.X - x0 > 150, $"and can turn sideways without stopping first ({c.ViewOrigin.X - x0:0})"); c.ScrollTo(0, 0);
        }
        finally { mouse_event(4, 0, 0, 0, 0); DestroySyntheticPointerDevice(device); SetCursorPos(mouse.X, mouse.Y); }
    }

    private static void SaveCanvas(NoteCanvas c, string path)
    {
        var b = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(620 * 1.5), (int)(360 * 1.5), 144, 144, PixelFormats.Pbgra32); b.Render(c); System.IO.File.WriteAllBytes(path, Pictures.ToPng(b));
    }
}
