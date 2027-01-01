using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BanaNotes;

/// <summary>
/// Drives the real window with a simulated Windows Ink pen: run with  --ui OUTPUT_FOLDER --library EMPTY_FOLDER.
/// Takes over the pointer for a few seconds and uses the clipboard.
/// </summary>
internal static partial class UiTest
{
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Pen
    {
        public int Type; public uint Id, Frame; public int Flags; public IntPtr Device, Window;
        public POINT Pixel, Himetric, PixelRaw, HimetricRaw;
        public uint Time, History; public int InputData; public uint Keys; public ulong Counter; public int Change, Padding;
        public int PenFlags, PenMask; public uint Pressure, Rotation; public int TiltX, TiltY;
    }
    [StructLayout(LayoutKind.Explicit, Size = 152)] private struct TypeInfo { [FieldOffset(0)] public int Type; [FieldOffset(8)] public Pen Pen; }
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr CreateSyntheticPointerDevice(int type, uint count, int feedback);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool InjectSyntheticPointerInput(IntPtr device, [In] TypeInfo[] info, uint count);
    [DllImport("user32.dll")] private static extern void DestroySyntheticPointerDevice(IntPtr device);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    private struct Spot2 { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Spot2 p);
    private static Spot2 WhereIsMouse() { GetCursorPos(out var p); return p; }
    [DllImport("user32.dll")] private static extern IntPtr GetCursor();
    /// <summary>The pointer the app last asked Windows for, 0 for none. What is on screen can't be read here: Windows hides it for a simulated pen, but not for every tablet.</summary>
    private static IntPtr WindowsPointer() => GetCursor();
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int x, int y, int data, UIntPtr extra);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flag);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int max);

    private static int _failed, _passed;
    private static void Check(bool ok, string what) { if (ok) _passed++; else { _failed++; Console.WriteLine("FAILED: " + what); } }

    public static int Run(string[] args, Func<string, int, byte[]> miniPdf)
    {
        bool lag = args.Contains("--lag"), thick = args.Contains("--thick"), perf = args.Contains("--perf") || lag || thick, looks = args.Contains("--looks") || args.Contains("--colors"), pages = args.Contains("--pages"), bars = args.Contains("--bars"), fingers = args.Contains("--fingers");
        var outDir = perf || fingers ? "" : args[Array.IndexOf(args, args.Contains("--colors") ? "--colors" : looks ? "--looks" : pages ? "--pages" : bars ? "--bars" : "--ui") + 1]; if (outDir != "") Directory.CreateDirectory(outDir);
        var app = new App(); app.InitializeComponent();
        app.DispatcherUnhandledException += (_, e) => { _failed++; Console.WriteLine("FAILED: error in the app: " + e.Exception); };
        app.Startup += (_, _) => app.Dispatcher.BeginInvoke(async () =>
        {
            var w = (MainWindow)app.MainWindow;
            try { if (lag) await LagTest.App(w, Environment.GetEnvironmentVariable("LAGSHOTS")); else if (thick) await Thick(w); else if (perf) await Perf(w); else if (looks) await Looks(w, outDir, miniPdf); else if (pages) await PageList(w, outDir); else if (bars) await Bars(w, outDir); else if (fingers) await Fingers(w); else await Script(w, outDir, miniPdf); }
            catch (Exception e) { _failed++; Console.WriteLine("FAILED: " + e); }
            // Closing in the middle of an export: the window has to finish with OneNote and then close by itself.
            if (args.Contains("--onenote")) _ = w.SaveOneNoteFile(MainWindow.Scope.Notebook, System.IO.Path.Combine(outDir, "stopped.onepkg"));
            w.Close();
        }, DispatcherPriority.ApplicationIdle);
        app.Run();
        Console.WriteLine($"UI: {_passed} checks passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private static async Task Script(MainWindow w, string outDir, Func<string, int, byte[]> miniPdf)
    {
        w.Topmost = true; w.Activate(); await Task.Delay(700);
        var c = w.Canvas; var hwnd = new WindowInteropHelper(w).Handle;
        var device = CreateSyntheticPointerDevice(3, 1, 1);
        Check(device != 0, "pen simulator starts");

        async Task Send(Point view, int flags, double pressure, int penFlags)
        {
            var s = c.PointToScreen(view); var p = new POINT { X = (int)Math.Round(s.X), Y = (int)Math.Round(s.Y) };
            // Never lets simulated input land in another program.
            var over = GetAncestor(WindowFromPoint(p), 2);
            if (over != hwnd)
            {
                var name = new System.Text.StringBuilder(200); GetClassName(over, name, 200);
                throw new InvalidOperationException($"The test window is covered at {p.X},{p.Y} by {name}; stopping.");
            }
            var t = new TypeInfo { Type = 3, Pen = new Pen { Type = 3, Id = 0, Flags = flags, Pixel = p, PenFlags = penFlags, PenMask = 1, Pressure = (uint)(pressure * 1024) } };
            if (!InjectSyntheticPointerInput(device, [t], 1)) throw new System.ComponentModel.Win32Exception();
            await Task.Delay(5);
        }
        async Task Stroke(IReadOnlyList<Point> pts, Func<double, double> pressure, int penFlags = 0, int hold = 0)
        {
            await Send(pts[0], 0x20000 | 2, 0, penFlags == 4 ? 2 : penFlags); // A real eraser end hovers as "inverted" and touches as "eraser".
            await Send(pts[0], 0x10000 | 2 | 4, pressure(0), penFlags);
            for (int i = 1; i < pts.Count; i++) await Send(pts[i], 0x20000 | 2 | 4, pressure((double)i / pts.Count), penFlags);
            for (int i = 0; i < hold; i += 40) { await Send(pts[^1], 0x20000 | 2 | 4, pressure(1), penFlags); await Task.Delay(35); }
            await Send(pts[^1], 0x40000 | 2, 0, penFlags == 4 ? 2 : penFlags); await Send(pts[^1], 0x20000, 0, 0); await Task.Delay(40);
        }
        async Task Point(Point view)
        {
            var s = c.PointToScreen(view); var p = new POINT { X = (int)Math.Round(s.X), Y = (int)Math.Round(s.Y) };
            if (GetAncestor(WindowFromPoint(p), 2) != hwnd) throw new InvalidOperationException($"The test window is covered at {p.X},{p.Y}; stopping.");
            SetCursorPos(p.X, p.Y); await Task.Delay(15);
        }
        // Real mouse input. Clicks more than one makes a double-click whose last press is held while dragging.
        async Task Mouse(IReadOnlyList<Point> pts, int clicks = 1)
        {
            await Task.Delay(700); // Longer than the double-click time, so separate clicks stay separate.
            await Point(pts[0]);
            for (int i = 1; i < clicks; i++) { mouse_event(2, 0, 0, 0, 0); await Task.Delay(20); mouse_event(4, 0, 0, 0, 0); await Task.Delay(40); }
            mouse_event(2, 0, 0, 0, 0); await Task.Delay(30);
            foreach (var p in pts.Skip(1)) await Point(p);
            mouse_event(4, 0, 0, 0, 0); await Task.Delay(120);
        }
        static T? Inside<T>(DependencyObject o) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { var k = VisualTreeHelper.GetChild(o, i); if ((k as T ?? Inside<T>(k)) is { } hit) return hit; }
            return null;
        }
        static IEnumerable<T> All<T>(DependencyObject o) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { var k = VisualTreeHelper.GetChild(o, i); if (k is T hit) yield return hit; foreach (var x in All<T>(k)) yield return x; }
        }
        static List<Point> Path(int n, Func<double, Point> f) => Enumerable.Range(0, n + 1).Select(i => f((double)i / n)).ToList();
        async Task Shot(string name) { await Task.Delay(500); Save(w, System.IO.Path.Combine(outDir, name)); }
        IReadOnlyCollection<Item> Items() => c.Page!.Items;

        try
        {
            // Pressure and position
            c.Tool = Tool.Pen;
            await Stroke(Path(80, t => new Point(80 + t * 500, 220 + Math.Sin(t * 12) * 40)), t => 0.1 + 0.85 * t);
            var s = Items().OfType<StrokeItem>().SingleOrDefault();
            Check(s != null, "a pen stroke makes one stroke");
            if (s != null)
            {
                Check(s.Points[2] < 0.25 && s.Points[^1] > 0.8, $"pressure is recorded ({s.Points[2]} to {s.Points[^1]})");
                var a = c.ToView(new Point(s.Points[0], s.Points[1])); var b = c.ToView(new Point(s.Points[^3], s.Points[^2]));
                Check((a - new Point(80, 220)).Length < 1.5 && (b - new Point(580, 220 + Math.Sin(12) * 40)).Length < 1.5, $"ink lands under the pen ({a}; {b})");
                Check(s.Points.Length / 3 > 50, "all readings are used");
            }
            // Fast handwriting-like loops, for looking at
            await Stroke(Path(90, t => new Point(90 + t * 420 + Math.Cos(t * 50) * 22, 330 + Math.Sin(t * 50) * 26)), t => 0.35 + 0.3 * Math.Sin(t * 50));
            // A quick full stop that slides while lifting, the way real pens do
            int dots = Items().Count;
            await Send(new(620, 420), 0x20000 | 2, 0, 0); await Send(new(620, 420), 0x10000 | 2 | 4, 0.75, 0); await Send(new(620.5, 420.6), 0x20000 | 2 | 4, 0.78, 0);
            await Send(new(619, 423), 0x20000 | 2 | 4, 0.08, 0); await Send(new(615, 429), 0x40000 | 2, 0, 0); await Send(new(615, 429), 0x20000, 0, 0); await Task.Delay(40);
            Check(Items().Count == dots + 1 && Items().OfType<StrokeItem>().MaxBy(i => i.Z) is { Points.Length: 3 } dot && dot.Bounds.Width < 4 && (c.ToView(new Point(dot.Points[0], dot.Points[1])) - new Point(620, 420)).Length < 2, "a quick tap makes a clean dot");
            c.Page!.Undo();
            // Hold for a straight line
            await Stroke(Path(40, t => new Point(80 + t * 400, 420 + Math.Sin(t * 9) * 5)), _ => 0.5, 0, 900);
            Check(Items().OfType<StrokeItem>().Any(x => x.Points.Length == 6), "holding still straightens a line");
            // Almost level and almost upright, held a little so they come out exactly right
            Point[] Line() { var p = Items().OfType<StrokeItem>().MaxBy(x => x.Z)!.Points; return [new(p[0], p[1]), new(p[^3], p[^2])]; }
            await Stroke(Path(40, t => new Point(80 + t * 400, 300 + t * 26)), _ => 0.5, 0, 900); var held = Line(); Check(held[0].Y == held[1].Y && held[1].X - held[0].X > 390, $"an almost level line becomes level: {held[0]} {held[1]}"); c.Page!.Undo();
            await Stroke(Path(40, t => new Point(500 + t * 14, 180 + t * 260)), _ => 0.5, 0, 900); held = Line(); Check(held[0].X == held[1].X && held[1].Y - held[0].Y > 250, $"an almost upright line becomes upright: {held[0]} {held[1]}"); c.Page!.Undo();
            await Stroke(Path(40, t => new Point(80 + t * 250, 180 + t * 235)), _ => 0.5, 0, 900); held = Line(); Check(Math.Abs((held[1].Y - held[0].Y) / (held[1].X - held[0].X) - 0.94) < 0.02, "a slanted line stays as it is"); c.Page!.Undo();
            w.LibrarySettings.HoldAngles = 45; await Stroke(Path(40, t => new Point(80 + t * 250, 180 + t * 235)), _ => 0.5, 0, 900); held = Line(); Check(Math.Abs((held[1].Y - held[0].Y) / (held[1].X - held[0].X) - 1) < 0.001, "unless 45 degrees are held too"); c.Page!.Undo();
            w.LibrarySettings.HoldAngles = 0; await Stroke(Path(40, t => new Point(80 + t * 400, 300 + t * 26)), _ => 0.5, 0, 900); held = Line(); Check(Math.Abs(held[1].Y - held[0].Y - 26 / c.Zoom) < 2, "and nothing is held when it is off"); c.Page!.Undo(); w.LibrarySettings.HoldAngles = 90;
            // Highlighter
            c.Tool = Tool.Pen; w.PreviewPen(4);
            await Stroke(Path(40, t => new Point(80 + t * 420, 332)), _ => 0.5);
            Check(Items().OfType<StrokeItem>().Count(x => x.Highlighter) == 1, "highlighter");
            w.PreviewPen(0);
            await Shot("1-ink.png");

            // Eraser end of the pen
            int before = Items().Count;
            await Stroke([new Point(300, 395), new Point(300, 445)], _ => 0.5, 4);
            Check(Items().Count == before - 1, "the eraser end erases"); Check(c.Tool == Tool.Pen, "and the pen stays selected");
            c.Page!.Undo(); Check(Items().Count == before, "erasing can be undone");

            // Closing a panel by tapping the page must not leave a dot, but writing straight away must work.
            var panel = (System.Windows.Controls.Primitives.Popup)w.FindName("Options");
            var button = (System.Windows.Controls.Primitives.ButtonBase)w.ButtonOf("settings")!;
            Check(button.IsVisible, "the pen settings are on the Draw tab");
            async Task OpenPanel() { button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Task.Delay(300); Check(panel.IsOpen, "the settings panel opens"); }
            await OpenPanel(); await Stroke([new Point(120, 480), new Point(121, 480)], _ => 0.5);
            Check(!panel.IsOpen && Items().Count == before, "a tap that closes a panel leaves no dot");
            await Stroke([new Point(120, 480), new Point(121, 480)], _ => 0.5);
            Check(Items().Count == before + 1, "a later tap makes a dot"); c.Page.Undo();
            await OpenPanel(); await Stroke(Path(20, t => new Point(120 + t * 60, 480)), _ => 0.5);
            Check(!panel.IsOpen && Items().Count == before + 1, "writing right after a panel keeps the stroke"); c.Page.Undo();

            // The pen draws its own pointer on the page. The one of Windows must not stay behind when the pen comes from a button or a menu.
            foreach (bool full in new[] { false, true })
            {
                w.SetFull(full); await Task.Delay(700); string where = full ? "fullscreen" : "window";
                var some = full ? ((System.Windows.Controls.Panel)w.FindName("FullStrip")).Children[4] : button; var top = some.PointToScreen(new Point(some.RenderSize.Width / 2, some.RenderSize.Height / 2));
                async Task Hover(Point from, int times = 4) { for (int i = 0; i < times; i++) await Send(new(from.X + i, from.Y), 0x20000 | 2, 0, 0); await Task.Delay(60); }
                await Hover(new(400, 300)); Check(WindowsPointer() == 0, $"{where}: only the drawn pointer over the page");
                await Hover(c.PointFromScreen(top)); Check(WindowsPointer() != 0, $"{where}: over a button the pointer of Windows is there"); Check(some.IsMouseOver, $"{where}: and the button notices the pen");
                await Hover(new(400, 300)); Check(WindowsPointer() == 0, $"{where}: back over the page it is gone"); Check(!some.IsMouseOver, $"{where}: and the button is no longer lit"); Check(c.ShowsPointer, $"{where}: the drawn one is there");
                await Hover(c.PointFromScreen(top)); await Stroke(Path(20, t => new Point(300 + t * 60, 480)), _ => 0.5); await Hover(new(400, 300)); Check(WindowsPointer() == 0, $"{where}: also after writing"); c.Page!.Undo();
                await Send(new(400, 300), 0x20000, 0, 0); await Task.Delay(400); await Point(new(420, 320)); await Point(new(424, 322)); await Task.Delay(60); Check(WindowsPointer() != 0, $"{where}: the mouse has its pointer");
                await Hover(new(400, 300)); Check(WindowsPointer() == 0, $"{where}: and the pen hides it again"); await Send(new(400, 300), 0x20000, 0, 0);
            }
            w.SetFull(false); await Task.Delay(700);

            // Side button: lasso
            await Stroke(Path(60, t => new Point(320 - Math.Cos(t * 6.28) * 290, 220 - Math.Sin(t * 6.28) * 75)), _ => 0.5, 1);
            Check(c.Selected.Count == 1 && ReferenceEquals(c.Selected[0], s), $"side button lassoes ({c.Selected.Count})");
            await Shot("2-lasso.png");
            c.ClearSelection();

            // Partial eraser
            c.Tool = Tool.Eraser; w.LibrarySettings.EraseWholeStrokes = false;
            await Stroke([new Point(200, 400), new Point(200, 440)], _ => 0.5);
            Check(Items().Count == before + 1, "partial eraser splits a stroke"); c.Page.Undo(); w.LibrarySettings.EraseWholeStrokes = true;

            // Shapes
            c.Tool = Tool.Shape; w.LibrarySettings.Shape = ShapeKind.Arrow;
            await Stroke([new Point(620, 240), new Point(700, 280), new Point(760, 330)], _ => 0.5);
            Check(Items().OfType<ShapeItem>().Count() == 1, "shape");

            // PDF, crop, copy an area, paste
            var pdf = System.IO.Path.Combine(outDir, "lecture.pdf");
            File.WriteAllBytes(pdf, miniPdf("Fourier transform basics", 0));
            await c.InsertPdf(pdf); await Task.Delay(700);
            var media = Items().OfType<MediaItem>().Single();
            Check(media.IsPdf && Math.Abs(media.W / media.H - 595.0 / 842) < 0.01, "PDF page keeps its proportions");
            c.Tool = Tool.Pen; await Stroke(Path(40, t => new Point(120 + t * 300, 300 + Math.Sin(t * 9) * 12)), _ => 0.6);
            await Shot("3-pdf.png");
            var line = c.ToView(new Point(media.X + 72 / 595.0 * media.W, media.Y + (842 - 500) / 842.0 * media.H));
            c.Reveal(new Rect(media.X, media.Y + 300, 400, 300)); await Task.Delay(300);
            line = c.ToView(new Point(media.X + 72 / 595.0 * media.W, media.Y + (842 - 500) / 842.0 * media.H));

            c.Tool = Tool.Select; await Stroke([new Point(line.X + 60, line.Y + 90)], _ => 0.5);
            Check(c.Selected is [MediaItem], "tapping picks the PDF page");
            c.StartCrop(); await Task.Delay(300);
            await Stroke(Path(20, t => new Point(line.X - 14 + t * 330, line.Y - 42 + t * 60)), _ => 0.5);
            await Shot("4-crop.png");
            c.CopyCrop(); await Task.Delay(200);
            Check(ReferenceEquals(c.Page.Find(media.Id), media), "copying an area leaves the page alone");
            c.Paste(); await Task.Delay(600);
            var part = Items().OfType<MediaItem>().SingleOrDefault(m => m.Id != media.Id);
            Check(part is { IsCropped: true } && Math.Abs(part.W - 330) < 12 && Math.Abs(part.H - 60) < 12, $"pasting adds only that area ({part?.W:0}x{part?.H:0})");
            Check(c.SelectedPdfText().Contains("Fourier transform"), "text can be copied from the pasted part: " + c.SelectedPdfText());
            await Shot("5-pasted.png");

            // Moving with the pen
            var r = c.SelectionOnScreen; var mid = new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
            await Stroke(Path(20, t => mid + new Vector(120 * t, 90 * t)), _ => 0.5);
            var moved = (MediaItem)c.Page.Find(part!.Id)!;
            Check(Math.Abs(moved.X - part.X - 120) < 2 && Math.Abs(moved.Y - part.Y - 90) < 2, "dragging moves it");
            // Permanent crop of the page itself, then undo
            c.Tool = Tool.Select; await Stroke([new Point(line.X + 5, line.Y + 200)], _ => 0.5);
            if (c.Selected is [MediaItem]) { c.StartCrop(); await Stroke(Path(10, t => new Point(line.X + t * 200, line.Y + 60 + t * 120)), _ => 0.5); c.EndCrop(true); }
            Check(((MediaItem)c.Page.Find(media.Id)!).IsCropped, "cropping in place"); c.Page.Undo(); Check(!((MediaItem)c.Page.Find(media.Id)!).IsCropped, "crop can be undone");

            // Copy-area tool
            c.Tool = Tool.CopyArea; await Stroke(Path(10, t => new Point(line.X - 10 + 200 * t, line.Y - 30 + 50 * t)), _ => 0.5);
            Check(Clipboard.ContainsImage() && Clipboard.ContainsData("BanaNotes.Items"), "copy area fills the clipboard, with a picture for other programs");

            // Text
            c.Tool = Tool.Text; await Stroke([new Point(line.X + 60, line.Y + 230)], _ => 0.5); await Task.Delay(200);
            Check(c.IsTyping, "tapping with the text tool starts typing");
            if (System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.TextBox box) box.Text = "Remember: Parseval's theorem\nEnergy is the same in both domains"; else Check(false, "text box has the keyboard");
            await Shot("6-text.png"); c.CommitText();
            Check(Items().OfType<TextItem>().Count() == 1, "typed text is kept");

            // The mouse points and selects while a pen is chosen
            c.Tool = Tool.Pen; w.PreviewPen(0); await Task.Delay(400); int count = Items().Count;
            await Point(new(line.X + 60, line.Y - 6)); await Task.Delay(500); await Point(new(line.X + 62, line.Y - 7)); await Task.Delay(100);
            Check(c.Cursor == System.Windows.Input.Cursors.IBeam, $"text pointer over PDF text ({c.Cursor})");
            await Point(new(line.X + 200, line.Y + 90)); await Task.Delay(60); Check(c.Cursor == System.Windows.Input.Cursors.Arrow, $"arrow elsewhere ({c.Cursor})");
            await Mouse(Path(12, t => new Point(line.X + 2 + 240 * t, line.Y - 6)));
            Check(c.HasTextSelection && c.SelectedText.StartsWith("Fourier") && Items().Count == count, $"dragging selects PDF text ('{c.SelectedText}')"); await Shot("9-text-selection.png");
            c.Copy(); await Task.Delay(100); Check(Clipboard.GetText() == c.SelectedText, "and copies it");
            await Mouse([new Point(line.X + 30, line.Y - 6)], 2); Check(c.SelectedText == "Fourier", $"double-click selects a word ('{c.SelectedText}')");

            var typed = Items().OfType<TextItem>().Single(); var box1 = c.ToView(typed.Bounds);
            var before1 = c.ToView(Items().OfType<StrokeItem>().MaxBy(i => i.Z)!.Bounds);
            await Mouse(Path(10, t => new Point(box1.Left - 30 + t * (box1.Width + 50), box1.Top - 30 + t * (box1.Height + 45))));
            Check(c.Selected is [TextItem] && !c.HasTextSelection && Items().Count == count && c.Tool == Tool.Pen, $"dragging on a page draws a selection frame ({c.Selected.Count})");
            await Mouse(Path(10, t => new Point(line.X + 40 + t * 60, line.Y - 6 + t * (box1.Bottom + 10 - line.Y))), 2);
            Check(c.Selected.OfType<TextItem>().Count() == 1 && !c.HasTextSelection, $"double-click and drag frames things even from on top of text ({c.Selected.Count}, '{c.SelectedText}')"); await Shot("10-frame.png");
            foreach (var (style, color) in new[] { (AreaStyle.OneNote, ""), (AreaStyle.Blue, ""), (AreaStyle.Blue, "#2E7D46") })
            {
                w.LibrarySettings.Area = new() { Style = style, Color = color }; c.ClearSelection(); await Task.Delay(700); await Point(new(30, c.ActualHeight - 40)); mouse_event(2, 0, 0, 0, 0); await Task.Delay(30); await Point(new(200, 300)); await Point(new(420, 90)); await Task.Delay(60);
                Save(w, System.IO.Path.Combine(outDir, $"area-{style}{color.Trim('#')}.png")); await Point(new(30, c.ActualHeight - 40)); mouse_event(4, 0, 0, 0, 0); await Task.Delay(120);
            }
            w.LibrarySettings.Area = new();
            c.ClearSelection();
            await Mouse([new Point(box1.Left + 40, box1.Top + 12)]);
            Check(c.IsTyping, "clicking typed text starts typing there"); await Shot("11-typing.png"); c.CommitText(); c.ClearSelection();

            // The pen still writes, and the pipette reads the page
            await Stroke(Path(10, t => new Point(line.X + 250 + t * 80, line.Y + 130)), _ => 0.9); Check(Items().Count == count + 1, "the pen still writes"); c.Page.Undo();
            string taken = ""; w.PreviewPen(4); await Stroke(Path(10, t => new Point(line.X + 250 + t * 80, line.Y + 130)), _ => 0.5); w.PreviewPen(0);
            c.StartPicking(x => taken = x); await Task.Delay(450); await Point(new(line.X + 290, line.Y + 130)); await Shot("12-pipette.png");
            await Mouse([new Point(line.X + 290, line.Y + 130)]);
            Check(!c.IsPicking && taken == "#FFEE99", $"the pipette takes the colour under it ({taken}, still picking: {c.IsPicking})"); c.Page.Undo();
            Check(Items().Count == count, "and leaves no mark");

            // The pointer while a pen writes, with what Windows sends for one
            c.Tool = Tool.Pen; w.PreviewPen(0); Point from = new(line.X + 40, line.Y + 200); bool Shown() => c.ShowsPointer;
            await Send(from, 0x20000 | 2, 0, 0); await Task.Delay(60); bool hovering = Shown(); await Send(from, 0x10000 | 2 | 4, 0.3, 0); await Task.Delay(60); bool pressed = Shown();
            bool ever = false; for (int i = 1; i <= 20; i++) { await Send(from + new Vector(i * 6, 0), 0x20000 | 2 | 4, 0.5, 0); await Task.Delay(8); ever |= Shown(); }
            await Shot("23-writing.png"); await Send(from + new Vector(120, 0), 0x40000 | 2, 0, 0); await Send(from + new Vector(122, 0), 0x20000 | 2, 0, 0); await Task.Delay(60); bool lifted = Shown(); await Send(from, 0x20000, 0, 0); await Task.Delay(40);
            Check(hovering && !pressed && !ever && lifted && Items().Count == count + 1, $"the pointer hides while the pen writes ({hovering}, {pressed}, {ever}, {lifted}, {Items().Count - count})"); c.Page.Undo();

            // The panels, as pictures. Pops one open by its button and draws only the panel.
            async Task PanelShot(System.Windows.Controls.Primitives.ButtonBase button, string file)
            {
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Task.Delay(400);
                var body = (FrameworkElement)panel.Child; Check(panel.IsOpen && body.ActualHeight > 100 && body.ActualHeight < w.ActualHeight, $"panel for {file} opens and fits ({body.ActualHeight:0})");
                var cells = All<System.Windows.Controls.Button>(body).Where(x => x.Tag is string t && t.StartsWith('#')).ToList();
                Check(cells.Count >= 30 && cells.All(x => x.ActualWidth > 20 && VisualTreeHelper.GetDescendantBounds(x).Width > 20), $"{file} shows its colours ({cells.Count}, {cells.FirstOrDefault()?.ActualWidth:0} wide)");
                var b = new RenderTargetBitmap((int)(body.ActualWidth * 1.5) + 30, (int)(body.ActualHeight * 1.5) + 30, 144, 144, PixelFormats.Pbgra32); b.Render(body);
                var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(b)); using (var f = System.IO.File.Create(System.IO.Path.Combine(outDir, file))) png.Save(f);
                panel.IsOpen = false; await Task.Delay(300);
            }
            await PanelShot((System.Windows.Controls.Primitives.ButtonBase)w.PensOnDraw[0], "20-pen-panel.png");
            w.ShowTab("View"); c.SetPaper(new Paper(PaperKind.Grid, 5 * Units.Mm)); await PanelShot((System.Windows.Controls.Primitives.ButtonBase)w.ButtonOf("paper")!, "21-paper-panel.png"); c.SetPaper(new Paper());
            w.ShowTab("Draw"); c.Tool = Tool.Text; await PanelShot((System.Windows.Controls.Primitives.ButtonBase)w.ButtonOf("text")!, "22-text-panel.png"); w.PreviewPen(0);

            // Numbers in the pen panel
            var penButton = (System.Windows.Controls.Primitives.ButtonBase)w.PensOnDraw[0];
            penButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); await Task.Delay(400);
            var number = Inside<NumberBox>(panel.Child); Check(number != null, "the pen panel has a number");
            if (number != null)
            {
                double was = w.LibrarySettings.Pens[0].Width; var field = Inside<System.Windows.Controls.TextBox>(number)!;
                field.Text = "1,3"; Check(Math.Abs(w.LibrarySettings.Pens[0].Width - 1.3 * Units.Mm) < 0.001, $"typing a size sets it ({w.LibrarySettings.Pens[0].Width / Units.Mm:0.00})");
                var plus = Inside<System.Windows.Controls.DockPanel>(number)!.Children.OfType<System.Windows.Controls.Primitives.RepeatButton>().Last();
                plus.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Check(Math.Abs(number.Value - 1.4) < 0.001, $"plus goes to the next size ({number.Value})");
                field.Text = "999"; Check(number.Value < 2, "impossible sizes are ignored"); w.LibrarySettings.Pens[0].Width = was;
            }
            panel.IsOpen = false; await Task.Delay(300);
            c.SetPaper(new Paper(PaperKind.Grid, 5 * Units.Mm) { Color = "#1B2A41" }); await Shot("13-dark-page.png"); c.SetPaper(new Paper());

            // High zoom stays sharp through the detail image
            c.ZoomTo(5, line); await Task.Delay(1200); await Shot("7-zoom.png"); c.ZoomTo(1); c.SetPaper(new Paper(PaperKind.Grid)); c.ScrollTo(0, 0); await Shot("8-grid.png");

            await Task.Delay(1500);
        }
        finally { DestroySyntheticPointerDevice(device); }
        int total = Items().Count; var id = c.Page!.Id;
        Check(w.LibraryForTest.OpenPage(id)!.Items.Count == total, "everything was saved without asking");
        Check(w.LibraryForTest.Search("Parseval").Count == 1, "typed text can be found");
        Check(w.LibraryForTest.Search("Fourier").Count == 2, $"PDF text can be found, in the page and the pasted part ({w.LibraryForTest.Search("Fourier").Count})");
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);

    /// <summary>The list of pages with the real mouse: --pages FOLDER --library EMPTY_FOLDER.</summary>
    private static async Task PageList(MainWindow w, string outDir)
    {
        w.Topmost = true; w.Activate(); await Task.Delay(600);
        var hwnd = new WindowInteropHelper(w).Handle; var lib = w.LibraryForTest; var nb = lib.Data.Notebooks[0]; var sec = nb.Sections[0]; nb.Name = "Winter semester"; sec.Name = "Analysis";
        var list = (System.Windows.Controls.ListBox)w.FindName("Pages"); var browse = (FrameworkElement)w.FindName("Browse"); var marks = (FrameworkElement)w.FindName("Marks");
        var other = lib.AddSection(nb, "Physics"); lib.AddPage(other).Title = "Waves";
        void Fill(string names)
        {
            sec.Pages.Clear();
            foreach (var x in names.Split(' ')) { var p = lib.AddPage(sec); p.Title = x.Trim('.', '+'); p.Level = x.Count(c => c == '.'); p.Folded = x.Contains('+'); lib.SavePage(new PageFile { Id = p.Id, Title = p.Title }); }
            w.OpenPageForTest(sec, sec.Pages[0]); w.UpdateLayout();
        }
        string Now() => string.Join(" ", sec.Pages.Select(p => new string('.', p.Level) + p.Title + (p.Folded ? "+" : "")));
        string Chosen() => string.Concat(sec.Pages.Where(list.SelectedItems.Contains).Select(p => p.Title));
        string Open() => sec.Pages.Concat(other.Pages).FirstOrDefault(p => p.Id == w.Canvas.Page?.Id)?.Title ?? "";
        FrameworkElement Row(string t) => (FrameworkElement)list.ItemContainerGenerator.ContainerFromItem(sec.Pages.First(p => p.Title == t));
        Point At(string t, double x = 0.5, double y = 0.5) { var r = Row(t); return r.TranslatePoint(new Point(r.ActualWidth * x, r.ActualHeight * y), browse); }
        async Task Go(Point p)
        {
            var s = browse.PointToScreen(p); var q = new POINT { X = (int)Math.Round(s.X), Y = (int)Math.Round(s.Y) };
            if (GetAncestor(WindowFromPoint(q), 2) != hwnd) throw new InvalidOperationException($"The test window is covered at {q.X},{q.Y}; stopping.");
            SetCursorPos(q.X, q.Y); await Task.Delay(12);
        }
        async Task Drag(Point a, Point b, string? shot = null, Func<Task>? before = null)
        {
            await Go(a); mouse_event(2, 0, 0, 0, 0); await Task.Delay(25);
            try { for (int i = 1; i <= 12; i++) await Go(a + (b - a) * i / 12.0); await Task.Delay(40); if (shot != null) Save(w, System.IO.Path.Combine(outDir, shot)); if (before != null) await before(); }
            finally { mouse_event(4, 0, 0, 0, 0); }
            await Task.Delay(90); w.UpdateLayout();
        }
        async Task Press(Point a) { await Go(a); mouse_event(2, 0, 0, 0, 0); await Task.Delay(25); mouse_event(4, 0, 0, 0, 0); await Task.Delay(90); w.UpdateLayout(); }
        void Mine() { if (GetForegroundWindow() != hwnd) throw new InvalidOperationException("Another window has the keyboard; stopping."); }
        async Task With(byte key, Func<Task> run) { Mine(); keybd_event(key, 0, 0, 0); await Task.Delay(20); try { await run(); } finally { keybd_event(key, 0, 2, 0); await Task.Delay(20); } }
        async Task Key(byte key) { Mine(); keybd_event(key, 0, 0, 0); await Task.Delay(20); keybd_event(key, 0, 2, 0); await Task.Delay(90); w.UpdateLayout(); }
        async Task RightClick(Point a) { await Go(a); mouse_event(8, 0, 0, 0, 0); await Task.Delay(30); mouse_event(16, 0, 0, 0, 0); await Task.Delay(250); }
        async Task Choose(string text)
        {
            var i = w.MenuForTest!.Items.OfType<System.Windows.Controls.MenuItem>().FirstOrDefault(x => x.Header as string == text);
            Check(w.MenuForTest.IsOpen && i != null, $"the menu has '{text}': " + string.Join(", ", w.MenuForTest.Items.OfType<System.Windows.Controls.MenuItem>().Select(x => x.Header)));
            i?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent)); w.MenuForTest.IsOpen = false; await Task.Delay(150); w.UpdateLayout();
        }
        string Titles() => string.Join(" ", sec.Pages.Select(p => new string('.', p.Level) + (p.Title == "" ? "new" : p.Title)));

        foreach (var side in new[] { SidebarStyle.TwoColumns, SidebarStyle.OneColumn })
        {
            w.LibrarySettings.Sidebar = side; w.ApplyLookForTest(); await Task.Delay(150); string n = side == SidebarStyle.OneColumn ? "one column: " : "";
            // In and out
            Fill("a b c d"); await Press(At("b")); Check(Open() == "b" && Chosen() == "b", n + "a click opens a page");
            await Drag(At("c"), At("c") + new Vector(26, 3), $"indent{(int)side}.png"); Check(Now() == "a b .c d", $"{n}dragging right puts a page inside the one above: {Now()}"); Check(Open() == "b", n + "dragging doesn't open the page");
            await Drag(At("d"), At("d") + new Vector(50, 0)); Check(Now() == "a b .c ..d", $"{n}dragging further reaches the third position: {Now()}");
            await Drag(At("c"), At("c") + new Vector(-30, 0)); Check(Now() == "a b c .d", $"{n}dragging left brings it back with what is inside: {Now()}");
            // Into another page, between pages, and nowhere
            Fill("a b c d"); await Drag(At("d"), At("a"), $"into{(int)side}.png"); Check(Now() == "a .d b c", $"{n}dropping on a page puts it inside: {Now()}");
            await Drag(At("c"), At("a", .5, .9)); Check(Now() == "a .c .d b", $"{n}dropping between pages inside keeps to their level: {Now()}");
            await Drag(At("a"), At("b", .5, .95), $"between{(int)side}.png"); Check(Now() == "b a .c .d", $"{n}a page moves with what is inside: {Now()}");
            await Drag(At("b"), At("d"), null, () => Key(0x1B)); Check(Now() == "b a .c .d" && marks.Visibility != Visibility.Visible, $"{n}Esc cancels: {Now()}");
            // Closing and opening
            var arrow = All(Row("a")).OfType<System.Windows.Controls.Button>().Single(); await Press(arrow.TranslatePoint(new Point(arrow.ActualWidth / 2, arrow.ActualHeight / 2), browse));
            Check(Now() == "b a+ .c .d" && list.Items.Count == 2, $"{n}the arrow hides the pages inside: {Now()}"); await Drag(At("b"), At("a")); Check(Now() == "a .c .d .b" && list.Items.Count == 4, $"{n}dropping on a closed page opens it: {Now()}");
            // Several
            Fill("a b c d e"); await Press(At("a")); await With(0x11, async () => { await Press(At("c")); await Press(At("e")); await Press(At("a")); }); Check(Chosen() == "ce" && Open() == "a", $"{n}Ctrl chooses several: {Chosen()}");
            await Drag(At("c"), At("a"), $"several{(int)side}.png"); Check(Now() == "a .c .e b d" && Chosen() == "ce", $"{n}all chosen pages move: {Now()}");
            await Press(At("b")); await With(0x10, () => Press(At("d"))); Check(Chosen() == "bd", $"{n}Shift chooses a range: {Chosen()}"); await Drag(At("d"), At("d") + new Vector(28, 2)); Check(Now() == "a .c .e .b .d", $"{n}several move in together: {Now()}");
            // The frame
            Fill("a b c d .e"); var from = side == SidebarStyle.TwoColumns ? At("e") + new Vector(20, 70) : At("e", 0) + new Vector(-8, 0);
            if (side == SidebarStyle.TwoColumns) { await Drag(from, At("d", .3, .3), $"frame{(int)side}.png"); Check(Chosen() == "de" && Open() == "a", $"{n}a frame chooses what it touches: {Chosen()}"); await With(0x11, () => Drag(from, At("d", .3, .3))); Check(Chosen() == "", $"{n}with Ctrl it turns the choice around: '{Chosen()}'"); }
            else { await Drag(from, At("c", .4, .5), $"frame{(int)side}.png"); Check(Chosen() == "cde", $"{n}a frame can start left of a page further in: {Chosen()}"); }
            await Press(from); Check(Chosen() == "a", $"{n}a click on empty space goes back to the open page: {Chosen()}");
            // Another section
            var button = All(browse).OfType<System.Windows.Controls.Button>().First(b => b.Tag == other); await With(0x11, () => Press(At("d"))); int were = other.Pages.Count;
            await Drag(At("d"), button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), browse), $"section{(int)side}.png");
            Check(other.Pages.Count == were + 3 && Now() == "b c", $"{n}chosen pages move to another section: {Now()} / {other.Pages.Count}"); Check(Open() == "a" && other.Pages.Skip(were).Select(p => p.Level).SequenceEqual([0, 0, 1]), n + "in order, with levels");
            // Menu
            Fill("a .b c"); await RightClick(At("a")); await Choose("New page"); Check(Titles() == "a .b new c", $"{n}a new page comes below: {Titles()}");
            await RightClick(At("a")); Save(w, System.IO.Path.Combine(outDir, $"menu{(int)side}.png")); await Choose("New page inside this one"); Check(Titles() == "a .b .new new c", $"{n}or inside: {Titles()}");
            if (side == SidebarStyle.TwoColumns) { await RightClick(At("c") + new Vector(0, 90)); await Choose("New page"); Check(Titles() == "a .b .new new c new", $"{n}on empty space it goes to the end: {Titles()}"); }
            Fill("a .b c d"); await Press(At("a")); await With(0x11, () => Press(At("c"))); await RightClick(At("c")); await Choose("Delete 3 pages"); Check(Now() == "d" && Open() == "d" && lib.Data.Bin.Count >= 2, $"{n}several are deleted: {Now()}");
            // Sections and notebooks are moved by holding them too
            {
                string Books() => string.Join(" | ", lib.Data.Notebooks.Select(b => b.Name + ": " + string.Join(" ", b.Sections.Select(x => x.Name)))); nb.Name = "One"; sec.Name = "A"; other.Name = "B"; nb.Sections.RemoveAll(x => x != sec && x != other); nb.Sections.Sort((x, y) => x.Name.CompareTo(y.Name)); lib.Data.Notebooks.RemoveAll(b => b != nb);
                var third = lib.AddSection(nb, "C"); var two = lib.AddNotebook("Two"); two.Sections.Clear(); var far = lib.AddSection(two, "D"); Fill("a b"); var start = Books(); Check(start == "One: A B C | Two: D", "a list to start with: " + start);
                Point Mid(object what, double y = .5) { var r = w.BookRow(what)!; return r.TranslatePoint(new Point(r.ActualWidth * .45, r.ActualHeight * y), browse); }
                await Press(Mid(other)); Check(Open() != "a" && w.BookRow(other)!.IsVisible, n + "a click still opens a section"); w.OpenPageForTest(sec, sec.Pages[0]); w.UpdateLayout();
                await Drag(Mid(third), Mid(other, .1), $"book-section{(int)side}.png"); Check(Books() == "One: A C B | Two: D" && Open() == "a", $"{n}a section moves up and the open page stays: {Books()}");
                await Drag(Mid(third), Mid(far, .95)); Check(Books() == "One: A B | Two: D C", $"{n}and into another notebook: {Books()}"); await Drag(Mid(third), Mid(far, .1)); Check(Books() == "One: A B | Two: C D", $"{n}first there: {Books()}");
                await Drag(Mid(sec), Mid(third, .95)); Check(Books() == "One: B | Two: C A D" && Open() == "a", $"{n}the open section moves with its page: {Books()}"); await Drag(Mid(sec), Mid(nb, .9)); Check(Books() == "One: A B | Two: C D", $"{n}and back below the name of a notebook: {Books()}");
                await Drag(Mid(other), Mid(third), null, () => Key(0x1B)); Check(Books() == "One: A B | Two: C D" && marks.Visibility != Visibility.Visible && w.BookRow(other)!.Opacity == 1, $"{n}Esc cancels: {Books()}"); await Drag(Mid(other), Mid(other) + new Vector(0, 6)); Check(Books() == "One: A B | Two: C D", $"{n}a small way changes nothing: {Books()}");
                await Drag(Mid(two), Mid(nb, .1), $"book{(int)side}.png"); Check(Books() == "Two: C D | One: A B", $"{n}a notebook moves: {Books()}"); await Drag(Mid(two), Mid(other, 1)); Check(Books() == "One: A B | Two: C D", $"{n}and back to the end: {Books()}");
                await RightClick(Mid(other)); await Task.Delay(100); Save(w, System.IO.Path.Combine(outDir, $"book-menu{(int)side}.png")); var theirs = w.BookRow(other)!.ContextMenu; Check(theirs.IsOpen && theirs.Items.OfType<System.Windows.Controls.MenuItem>().First().Header as string == "New section…", n + "a right-click on a section offers a new one"); theirs.IsOpen = false; await Task.Delay(120);
                if (side == SidebarStyle.TwoColumns)
                {
                    await RightClick(Mid(w.BookRow(far) == null ? third : far) + new Vector(0, 120)); var offers = w.MenuForTest!.Items.OfType<System.Windows.Controls.MenuItem>().Select(x => x.Header as string).ToList(); Check(w.MenuForTest.IsOpen && offers.SequenceEqual(["New section in One…", "New notebook…"]), "so does empty space: " + string.Join(", ", offers)); w.MenuForTest.IsOpen = false; await Task.Delay(120);
                }
                lib.Data.Notebooks.Remove(two); nb.Name = "Winter semester"; sec.Name = "Analysis"; other.Name = "Physics"; Fill("a");
            }
            // Keyboard
            Fill("a .b c"); await Press(At("a")); await Key(0x25); Check(Now() == "a+ .b c", $"{n}Left closes: {Now()}"); await Key(0x28); Check(Open() == "c", $"{n}Down skips what is hidden: {Open()}"); await Key(0x26); await Key(0x27); Check(Now() == "a .b c" && Open() == "a", $"{n}Right opens: {Now()}");
            w.OpenPageForTest(sec, sec.Pages[1]); sec.Pages[0].Folded = true; w.OpenPageForTest(sec, sec.Pages[1]); Check(!sec.Pages[0].Folded, n + "opening a hidden page shows it");
        }
        w.LibrarySettings.Sidebar = SidebarStyle.TwoColumns; w.ApplyLookForTest();
        // The same with a pen
        await Task.Delay(200); var device = CreateSyntheticPointerDevice(3, 1, 1);
        async Task Pen(Point a, Point b, string? shot = null)
        {
            async Task Send(Point p, int flags, uint pressure)
            {
                var s = browse.PointToScreen(p); var q = new POINT { X = (int)Math.Round(s.X), Y = (int)Math.Round(s.Y) };
                if (GetAncestor(WindowFromPoint(q), 2) != hwnd) throw new InvalidOperationException("The test window is covered; stopping.");
                var t = new TypeInfo { Type = 3, Pen = new Pen { Type = 3, Id = 0, Flags = flags, Pixel = q, PenMask = 1, Pressure = pressure } };
                if (!InjectSyntheticPointerInput(device, [t], 1)) throw new System.ComponentModel.Win32Exception();
                await Task.Delay(12);
            }
            await Send(a, 0x20000 | 2, 0); await Send(a, 0x10000 | 2 | 4, 500);
            if (a != b) for (int i = 1; i <= 25; i++) await Send(a + (b - a) * i / 25.0, 0x20000 | 2 | 4, 500);
            await Task.Delay(40); if (shot != null) Save(w, System.IO.Path.Combine(outDir, shot));
            await Send(b, 0x40000 | 2, 0); await Send(b, 0x20000, 0); await Task.Delay(200); w.UpdateLayout();
        }
        try
        {
            Fill("a b c d"); await Pen(At("b"), At("b")); Check(Open() == "b" && Chosen() == "b", $"pen: a tap opens a page ({Open()})");
            await Pen(At("c"), At("c") + new Vector(28, 2), "pen-indent.png"); Check(Now() == "a b .c d", $"pen: dragging right: {Now()}");
            await Pen(At("d"), At("a")); Check(Now() == "a .d b .c", $"pen: dropping on a page: {Now()}");
            await Pen(At("c") + new Vector(20, 90), At("b", .3, .3), "pen-frame.png"); Check(Chosen() == "bc", $"pen: a frame: {Chosen()}");
            await Pen(At("b"), At("d")); Check(Now() == "a .d ..b ..c", $"pen: several at once, with three levels at most: {Now()}");
            var arrow = All(Row("a")).OfType<System.Windows.Controls.Button>().Single(); var spot = arrow.TranslatePoint(new Point(arrow.ActualWidth / 2, arrow.ActualHeight / 2), browse); await Pen(spot, spot); Check(Now() == "a+ .d ..b ..c", $"pen: the arrow closes: {Now()}");
        }
        finally { DestroySyntheticPointerDevice(device); }
        // A long list scrolls along
        Fill(string.Join(" ", Enumerable.Range(0, 40).Select(i => "p" + i))); await Drag(At("p0"), new Point(At("p0").X, browse.ActualHeight - 22), null, () => Task.Delay(1500));
        int to = sec.Pages.FindIndex(p => p.Title == "p0"); Check(to > 20, $"the list scrolls while dragging ({to})");
        w.ApplyLookForTest(); Check(lib.Data.Notebooks[0].Sections[0].Pages.Count == 40, "nothing is lost");

        static IEnumerable<DependencyObject> All(DependencyObject o)
        {
            yield return o;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) foreach (var x in All(VisualTreeHelper.GetChild(o, i))) yield return x;
        }
    }

    /// <summary>Every colour, spacing and layout, fullscreen, and the File page, as pictures. Run with  --looks FOLDER --library EMPTY_FOLDER. Does not touch the pointer.</summary>
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendMessage(nint window, int msg, nint w, nint l);
    private static async Task Looks(MainWindow w, string outDir, Func<string, int, byte[]> miniPdf)
    {
        w.Activate(); await Task.Delay(500);
        var c = w.Canvas; var s = w.LibrarySettings; var lib = w.LibraryForTest;
        T Get<T>(string name) where T : class => (T)w.FindName(name);
        void Click(string name) => (Get<System.Windows.Controls.Primitives.ButtonBase>(name) ?? w.ButtonOf(name)!).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        var panel = Get<System.Windows.Controls.Primitives.Popup>("Options");
        void Press(DependencyObject root, string label)
        {
            var b = Every(root).OfType<IconButton>().FirstOrDefault(x => x.Label == label); Check(b != null, $"there is a button {label}");
            b?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }
        static IEnumerable<DependencyObject> Every(DependencyObject o)
        {
            yield return o;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) foreach (var x in Every(VisualTreeHelper.GetChild(o, i))) yield return x;
        }
        async Task Shot(string name) { await Task.Delay(250); Save(w, System.IO.Path.Combine(outDir, name)); }
        void Picture(FrameworkElement body, string name)
        {
            var b = new RenderTargetBitmap((int)(body.ActualWidth * 1.5) + 30, (int)(body.ActualHeight * 1.5) + 30, 144, 144, PixelFormats.Pbgra32); b.Render(body);
            File.WriteAllBytes(System.IO.Path.Combine(outDir, name), Pictures.ToPng(b));
        }

        async Task PenAndPointerLooks()
        {
            var was = (s.Theme, s.Spacing);
            void Tick(string label) => Every(panel.Child).OfType<Tile>().First(x => x.Label == label).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(s.PenStyle == PenStyle.Full && s.DrawPointer.Shape == PointerShape.Dot && s.SelectPointer.Shape == PointerShape.Windows, "starts with full colour pens, a dot, and the arrow of Windows");
            foreach (var theme in Enum.GetValues<Theme>())
            {
                w.ShowTab("View"); Click("look"); await Task.Delay(70); Press(panel.Child, theme.ToString()); Press(panel.Child, "Medium"); await Task.Delay(90); panel.IsOpen = false; await Task.Delay(50);
                foreach (var (name, kind) in new[] { ("Outline", PenStyle.Outline), ("Dots", PenStyle.Dot), ("Classic", PenStyle.Classic), ("Full colour", PenStyle.Full) })
                {
                    w.ShowTab("View"); Click("penlook"); await Task.Delay(70); Tick(name); await Task.Delay(70); Check(s.PenStyle == kind && panel.IsOpen, $"pens: {name}");
                    if (kind == PenStyle.Full) foreach (var rim in Enum.GetValues<Rim>().Reverse())
                    {
                        Tick(rim.ToString()); await Task.Delay(50); Check(s.PenRim == rim, $"pen rim {rim}");
                        Picture(Get<FrameworkElement>("OptionsBody"), $"pens-{theme}-rim-{rim}.png");
                    }
                    else Picture((FrameworkElement)panel.Child, $"pens-{theme}-{kind}-panel.png");
                    panel.IsOpen = false; w.ShowTab("Draw"); await Shot($"pens-{theme}-{kind}.png");
                    s.PenRim = null;
                }
            }
            // Straight lines held at some angles
            Click("settings"); await Task.Delay(120); Picture((FrameworkElement)panel.Child, "hold-90.png"); Check(s.HoldAngles == 90, "level and upright lines are held");
            foreach (var (name, angle) in new[] { ("45°", 45.0), ("30°", 30), ("15°", 15), ("Off", 0), ("90°", 90) }) { Press(panel.Child, name); await Task.Delay(90); Check(s.HoldAngles == angle && panel.IsOpen, $"hold lines: {name}"); if (angle is 15 or 0) Picture((FrameworkElement)panel.Child, $"hold-{angle}.png"); }
            Check(s.HoldStrength == 5, "looking at the angles leaves the strength alone"); Press(panel.Child, "10"); await Task.Delay(60); Check(s.HoldStrength == 10, $"the strength can be chosen ({s.HoldStrength})"); s.HoldStrength = 5; panel.IsOpen = false;
            w.ShowTab("View"); Click("penlook"); await Task.Delay(90); w.ShowTab("Draw"); await Task.Delay(50); double normal = w.PensOnDraw[0].RenderSize.Width;
            Press(panel.Child, "Large"); await Task.Delay(90); Check(w.PensOnDraw[0].RenderSize.Width > normal + 5, "large pens are larger"); panel.IsOpen = false; await Shot("pens-large.png");
            w.ShowTab("View"); Click("penlook"); await Task.Delay(90); Press(panel.Child, "Normal"); panel.IsOpen = false;

            w.ShowTab("View"); Click("look"); await Task.Delay(70); Press(panel.Child, "Light"); await Task.Delay(90); panel.IsOpen = false; await Task.Delay(50);
            foreach (var paper in new[] { "#FFFFFF", "#1B2A41" })
            {
                c.SetPaper(new Paper { Color = paper }); var on = paper == "#FFFFFF" ? "white" : "dark";
                foreach (var part in new[] { "When drawing", "When selecting" })
                {
                    bool drawing = part == "When drawing"; var look = drawing ? s.DrawPointer : s.SelectPointer;
                    Click("pointer"); await Task.Delay(70); Press(panel.Child, part); await Task.Delay(50);
                    foreach (var shape in drawing ? new[] { "Ring", "Cross", "Target", "Rhombus", "Dot" } : ["Ring", "Cross", "Arrow", "Dot", "Windows"])
                    {
                        Tick(shape); await Task.Delay(50); Check(look.Shape.ToString() == shape && panel.IsOpen, $"{part}: {shape}"); Check(((FrameworkElement)panel.Child).ActualHeight < w.ActualHeight, $"{part}, {shape}: the panel fits");
                        Picture((FrameworkElement)panel.Child, $"pointer-{on}-{(drawing ? "draw" : "select")}-{shape}.png");
                    }
                    if (!drawing || on == "dark") { panel.IsOpen = false; await Task.Delay(50); continue; }
                    // Size, colour and rim of the dot
                    var box = Every(panel.Child).OfType<NumberBox>().First(); Every(box).OfType<System.Windows.Controls.TextBox>().First().Text = "13"; Check(look.SizeOf(PointerShape.Dot) == 13 && look.SizeOf(PointerShape.Ring) == 14, "a size belongs to one shape");
                    Every(panel.Child).OfType<System.Windows.Controls.Button>().Last(b => (b.Tag as string) == "#D0342C").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Check(look.Color == "#D0342C" && s.LastPointerColors[0] == "#D0342C" && !s.LastColors.Contains("#D0342C"), "a pointer takes a colour, apart from the ink colours");
                    foreach (var rim in Enum.GetValues<Rim>()) { Tick(rim.ToString()); await Task.Delay(60); Check(look.Rim == rim, $"pointer rim {rim}"); }
                    Picture((FrameworkElement)panel.Child, "pointer-own.png");
                    Press(panel.Child, "Same as the ink"); Check(look.Color == "", "and back to the colour of the ink");
                    foreach (var shape in new[] { "Rhombus", "Cross", "Target", "Ring", "Dot" }) { Tick(shape); await Task.Delay(50); Press(panel.Child, "Follows the pen"); await Task.Delay(50); Check(look.InkSize && !Every(panel.Child).OfType<NumberBox>().Any(), $"{shape}: following the pen needs no size"); if (shape == "Rhombus") Picture((FrameworkElement)panel.Child, "pointer-follows.png"); Press(panel.Child, "Own size"); Check(!look.InkSize, "and back"); }
                    look.Sizes.Clear(); look.Rim = null; panel.IsOpen = false; await Task.Delay(50);
                }
            }
            // The area for selecting
            foreach (var paper in new[] { "#FFFFFF", "#1B2A41" })
            {
                c.SetPaper(new Paper { Color = paper }); var on = paper == "#FFFFFF" ? "white" : "dark"; Click("pointer"); await Task.Delay(70); Press(panel.Child, "Selection area"); await Task.Delay(70);
                foreach (var style in new[] { "Blue", "Mint", "Rose", "Sunshine", "Blueprint", "Lilac", "Graphite", "OneNote" }) { Tick(style); await Task.Delay(70); Check(s.Area.Style.ToString() == style, $"area: {style}"); Picture((FrameworkElement)panel.Child, $"area-{on}-{style}.png"); }
                if (on == "white")
                {
                    Check(((FrameworkElement)panel.Child).ActualHeight < w.ActualHeight, "area: the panel fits");
                    Every(Every(panel.Child).OfType<NumberBox>().First()).OfType<System.Windows.Controls.TextBox>().First().Text = "50"; Check(s.Area.Clear() == 50, $"area: transparency ({s.Area.Clear()})");
                    Every(panel.Child).OfType<System.Windows.Controls.Button>().Last(b => (b.Tag as string) == "#D0342C").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Check(s.Area.Color == "#D0342C", "area: colour");
                    foreach (var name in new[] { "Hatch", "Stitched", "Cut", "Diamonds" }) { Tick(name); await Task.Delay(40); } Press(panel.Child, "Hide"); await Task.Delay(40);
                    Check(s.Area is { Fill: AreaFill.Hatch, Rim: AreaRim.Stitched, Corners: AreaCorners.Cut, Grips: AreaGrips.Diamond, Glow: false, Color: "#D0342C" }, "area: every part can be chosen by itself");
                    var rules = Every(panel.Child).OfType<IconButton>().Where(b => b.Label == "Fully inside").ToList(); Check(rules.Count == 2, "a rule for the frame and one for the lasso");
                    rules[0].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Check(s.Area.Frame == Take.Whole && s.Area.Lasso == Take.Half, "area: the frame has its own rule"); await Task.Delay(70); Picture((FrameworkElement)panel.Child, "area-own.png");
                    Tick("OneNote"); await Task.Delay(50); Check(s.Area is { Color: "", Transparency: null, Fill: null, Rim: null, Corners: null, Grips: null, Glow: null, Frame: Take.Whole }, "area: a look brings its own colours, the rule stays"); s.Area = new();
                }
                Press(panel.Child, "When drawing"); panel.IsOpen = false; await Task.Delay(50);
            }
            c.SetPaper(new Paper());

            // Every pointer can be seen on every background, and becomes a real Windows pointer
            var pen = new PenPreset(); var marker = new PenPreset { Color = "#FFD400", Width = 18, Highlighter = true };
            foreach (var shape in Enum.GetValues<PointerShape>()) foreach (var rim in Enum.GetValues<Rim>())
            {
                if (shape is PointerShape.Windows or PointerShape.Pen) continue;
                foreach (var ink in new[] { "#1B1B1B", "#FFFFFF", "#1F5FBF", "#FFD400" }) foreach (var page in new[] { "#FFFFFF", "#000000" })
                {
                    var d = Pointers.ForDrawing(new PointerLook { Shape = shape, Rim = rim, Color = ink }, pen, 1, new Paper { Color = page }); double seen = Contrast(d, page);
                    Check(seen > 60, $"{shape}, {rim}, {ink} can be seen on {page} ({seen:0})");
                    if (rim == Rim.None) { var other = page == "#FFFFFF" ? "#000000" : "#FFFFFF"; seen = Contrast(d, other); Check(seen > 60, $"{shape}, {ink} without a rim can be seen on {other} on a page in {page} ({seen:0})"); }
                }
                Check(!Pointers.ForDrawing(new PointerLook { Shape = shape, Rim = rim, InkSize = true }, marker, 1, new Paper()).Bounds.IsEmpty, $"{shape} for a highlighter");
                foreach (var dpi in new[] { 1.0, 1.5, 2.5 })
                {
                    var arrow = Pointers.ForSelecting(new PointerLook { Shape = shape, Rim = rim, Sizes = { [shape.ToString()] = 64 } }, new Paper());
                    Check(Pointers.ToCursor(arrow, dpi) != System.Windows.Input.Cursors.Arrow, $"{shape}, {rim} works as a pointer at {dpi:P0}");
                }
            }
            var dot = Pointers.ForDrawing(new PointerLook { Shape = PointerShape.Dot }, pen, 1, new Paper()).Bounds; Check(Math.Abs(dot.X + dot.Width / 2) < 0.01 && Math.Abs(dot.Y + dot.Height / 2) < 0.01 && dot.Width is > 8 and < 11, $"the dot is centred on the point ({dot})");
            var bytes = Pointers.CursorFile(Pointers.ForSelecting(new PointerLook { Shape = PointerShape.Dot, Sizes = { ["Dot"] = 20 } }, new Paper()), 2);
            foreach (var shape in new[] { PointerShape.Arrow, PointerShape.Ring, PointerShape.Dot }) File.WriteAllBytes(System.IO.Path.Combine(outDir, shape + ".cur"), Pointers.CursorFile(Pointers.ForSelecting(new PointerLook { Shape = shape, Rim = Rim.Double }, new Paper()), 2));
            int cw = bytes[6], ch = bytes[7], hx = bytes[10], hy = bytes[12]; Check(Math.Abs(hx - cw / 2.0) <= 1.5 && Math.Abs(hy - ch / 2.0) <= 1.5 && cw is >= 42 and <= 48, $"a Windows pointer points with its middle ({cw} x {ch}, {hx}, {hy})");
            int px = 22 + 40 + ((ch - 1 - hy) * cw + hx) * 4; Check(bytes[px + 3] == 255 && bytes[px] == 0x1B, $"and has the right colour there ({bytes[px + 3]}, {bytes[px]})"); Check(bytes[22 + 40 + 3] == 0, "and clear corners");

            // Following the pen: a thicker pen or a larger zoom gives a larger pointer, whatever its shape
            foreach (var shape in new[] { PointerShape.Dot, PointerShape.Ring, PointerShape.Cross, PointerShape.Target, PointerShape.Rhombus })
            {
                double Wide(double ink, double zoom) => Pointers.ForDrawing(new PointerLook { Shape = shape, InkSize = true }, new PenPreset { Width = ink }, zoom, new Paper()).Bounds.Width;
                Check(Wide(12, 1) > Wide(2.2, 1) + 3 && Wide(12, 2) > Wide(12, 1) + 8 && Wide(0.5, 0.2) >= 3.2, $"{shape} follows the pen ({Wide(2.2, 1):0.0}, {Wide(12, 1):0.0}, {Wide(12, 2):0.0})");
            }

            // The rhombus of OneNote: black, white, and black again from the middle to the tip, at the size Windows gives it
            var rhombus = Pointers.ForDrawing(new PointerLook { Shape = PointerShape.Rhombus }, pen, 1, new Paper()); Check(Math.Abs(rhombus.Bounds.Width - 10) < 0.1 && Math.Abs(rhombus.Bounds.X + 5) < 0.1, $"the rhombus is 10 wide and centred ({rhombus.Bounds})");
            File.WriteAllBytes(System.IO.Path.Combine(outDir, "Rhombus.cur"), Pointers.CursorFile(rhombus, 2)); File.WriteAllBytes(System.IO.Path.Combine(outDir, "RhombusBig.cur"), Pointers.CursorFile(rhombus, 20));

            // Writing with a pen hides the pointer until it lifts; other things don't
            async Task<(bool hover, bool down, bool mid, bool after)> Write(bool erase = false)
            {
                c.PenHover(new(300, 420), erase); bool hover = c.ShowsPointer; c.PenDown(new(new(300, 420), 0.4f), erase, false); bool down = c.ShowsPointer;
                c.PenMove([new(new(330, 425), 0.5f), new(new(360, 420), 0.6f)]); await Task.Delay(30); bool mid = c.ShowsPointer;
                c.PenUp(new(new(380, 420), 0)); c.PenHover(new(382, 420), erase); bool after = c.ShowsPointer; c.PenLeave(); return (hover, down, mid, after);
            }
            c.Tool = Tool.Pen; int items = c.Page!.Items.Count; Check(s.DrawPointer.HideWhileWriting, "hiding while writing is on at first");
            Check(await Write() == (true, false, false, true) && c.Page.Items.Count == items + 1, "the pointer is gone while the pen writes and back when it lifts"); c.Page.Undo();
            Check(await Write(true) == (true, true, true, true), "the eraser keeps showing its size");
            s.Pen = 4; Check(await Write() == (true, false, false, true), "it hides for a highlighter too"); c.Page.Undo(); s.Pen = 0;
            Click("pointer"); await Task.Delay(70); Press(panel.Child, "When drawing"); await Task.Delay(50); Press(panel.Child, "Keep showing it"); panel.IsOpen = false; await Task.Delay(50);
            Check(!s.DrawPointer.HideWhileWriting && await Write() == (true, true, true, true), "or it stays, if chosen"); c.Page.Undo(); s.DrawPointer.HideWhileWriting = true; Check(c.Page.Items.Count == items, "and the page is as before");

            // Hovering with a pen, and speed
            c.Tool = Tool.Pen; await Task.Delay(50); c.PenHover(new(300, 300), false); await Shot("pointer-hover.png"); c.PenLeave();
            var clock = System.Diagnostics.Stopwatch.StartNew(); for (int i = 0; i < 1000; i++) c.PenHover(new(300 + i % 50, 300), false); double each = clock.Elapsed.TotalMilliseconds / 1000; c.PenLeave(); Check(each < 0.5, $"following the pen costs little ({each:0.000} ms)");
            c.Tool = Tool.Select; s.SelectPointer.Shape = PointerShape.Dot; c.PointerChanged(); Check(c.Cursor != System.Windows.Input.Cursors.Arrow && c.Cursor != System.Windows.Input.Cursors.None, "selecting uses the chosen pointer");
            c.Tool = Tool.Lasso; Check(c.Cursor != System.Windows.Input.Cursors.Cross, "and so does the lasso"); s.SelectPointer.Shape = PointerShape.Windows; c.PointerChanged(); Check(c.Cursor == System.Windows.Input.Cursors.Cross, "unless Windows draws it"); c.Tool = Tool.Pen;

            w.ShowTab("View"); Click("look"); await Task.Delay(70); Press(panel.Child, was.Theme.ToString()); Press(panel.Child, was.Spacing.ToString()); await Task.Delay(90); panel.IsOpen = false;

            // The strongest difference between a pointer and what is behind it
            static double Contrast(Drawing d, string page)
            {
                var back = Item.ParseColor(page); var v = new DrawingVisual();
                using (var dc = v.RenderOpen()) { dc.DrawRectangle(NoteCanvas.Frozen(page), null, new Rect(0, 0, 90, 90)); dc.PushTransform(new TranslateTransform(45, 45)); dc.DrawDrawing(d); }
                var b = new RenderTargetBitmap(90, 90, 96, 96, PixelFormats.Pbgra32); b.Render(v); var px = new byte[90 * 90 * 4]; b.CopyPixels(px, 90 * 4, 0);
                return Enumerable.Range(0, 90 * 90).Max(i => new[] { Math.Abs(px[i * 4] - back.B), Math.Abs(px[i * 4 + 1] - back.G), Math.Abs(px[i * 4 + 2] - back.R) }.Max());
            }
        }

        // A small notebook to look at
        var nb = lib.Data.Notebooks[0]; nb.Name = "Winter semester"; var sec = nb.Sections[0]; sec.Name = "Analysis";
        lib.AddSection(nb, "Physics"); lib.AddSection(nb, "Statistics"); c.Page!.SetTitle("Fourier series"); c.ShowTitle(); sec.Pages[0].Title = "Fourier series";
        c.Page.Change([], [new TextItem { Text = "Every periodic function is a sum of waves.", X = 60, Y = 150, Z = 1 },
            new StrokeItem { Points = Enumerable.Range(0, 60).SelectMany(k => new[] { 60f + k * 7, 260f + (float)Math.Sin(k / 5.0) * 34, .3f + k / 120f }).ToArray(), Color = "#1F5FBF", Width = 3, Z = 2 }]);
        foreach (var t in new[] { "Taylor polynomials", "Integration by parts" })
        { var p = lib.AddPage(sec); p.Title = t; lib.SavePage(new PageFile { Id = p.Id, Title = t, Items = [new TextItem { Text = "Notes on " + t, X = 60, Y = 160 }] }); }

        sec.Pages[1].Level = 1; sec.Pages[2].Level = 2;
        // A part of its own, so both can run at the same time
        if (Environment.GetCommandLineArgs().Contains("--colors")) { await ColorsAndMany(); return; }

        double room = 0;
        foreach (var (theme, spacing, side) in new[] { (Theme.Light, Spacing.Large, SidebarStyle.TwoColumns), (Theme.Light, Spacing.Medium, SidebarStyle.TwoColumns), (Theme.Dark, Spacing.Medium, SidebarStyle.OneColumn),
            (Theme.Black, Spacing.Small, SidebarStyle.TwoColumns), (Theme.Light, Spacing.Small, SidebarStyle.OneColumn) })
        {
            w.ShowTab("View"); Click("look"); await Task.Delay(250); Check(panel.IsOpen, "the appearance panel opens");
            Press(panel.Child, theme.ToString()); Press(panel.Child, spacing.ToString()); Press(panel.Child, side == SidebarStyle.OneColumn ? "One column" : "Two columns"); await Task.Delay(400);
            Check(s.Theme == theme && s.Spacing == spacing && s.Sidebar == side && panel.IsOpen, $"choosing {theme}, {spacing}, {side} is applied and keeps the panel open");
            var body = (FrameworkElement)panel.Child; Check(body.ActualHeight < w.ActualHeight, "the panel fits"); Picture(body, $"look-{theme}-{spacing}-{side}-panel.png");
            panel.IsOpen = false; w.ShowTab("Draw"); await Shot($"look-{theme}-{spacing}-{side}.png");
            var list = Get<System.Windows.Controls.ListBox>("Pages"); Check(list.IsVisible && list.Items.Count == 3 && list.ActualHeight > 50, $"pages are listed ({side})");
            if (side == SidebarStyle.TwoColumns) { double area = c.ActualWidth * c.ActualHeight; Check(area > room, $"smaller spacing gives the page more room ({spacing}: {c.ActualWidth:0} x {c.ActualHeight:0})"); room = area; }
            // Picking another page still works in every layout
            list.SelectedIndex = 1; await Task.Delay(120); Check(c.Page!.Title == "Taylor polynomials", "a page opens from the list"); list.SelectedIndex = 0; await Task.Delay(120);
        }

        await PenAndPointerLooks();

        // Hidden: opens on top of the page and closes after a choice
        s.Sidebar = SidebarStyle.Hidden; w.ShowTab("View"); Click("look"); await Task.Delay(200); Press(panel.Child, "Hidden"); panel.IsOpen = false; await Task.Delay(200);
        var sideBar = Get<FrameworkElement>("Side"); double full = c.ActualWidth; Check(!sideBar.IsVisible, "hidden notebooks are hidden"); Check(Get<FrameworkElement>("SideQuick").IsVisible, "and a button brings them back");
        Click("notebooks"); await Task.Delay(150); Check(sideBar.IsVisible && c.ActualWidth == full, "and open on top of the page"); await Shot("look-hidden-open.png");
        Get<System.Windows.Controls.ListBox>("Pages").SelectedIndex = 2; await Task.Delay(150); Check(!sideBar.IsVisible && c.Page!.Title == "Integration by parts", "choosing a page closes them");

        // Narrow windows: nothing runs into the buttons on the right
        var normal = w.WindowState; w.WindowState = WindowState.Normal; double wide = w.Width;
        foreach (var width in new[] { 1000.0, 800, 620 }) foreach (var size in Enum.GetValues<Spacing>())
        {
            s.Spacing = size; w.Width = width;
            foreach (var tab in new[] { "Draw", "Insert", "View", "My" })
            {
                w.ShowTab("View"); Click("look"); Press(panel.Child, size.ToString()); panel.IsOpen = false; w.ShowTab(tab); await Task.Delay(60); w.UpdateLayout();
                double undo = Get<FrameworkElement>("Corner").TranslatePoint(new(0, 0), w).X, top = Get<FrameworkElement>("Corner").TranslatePoint(new(0, 0), w).Y;
                var bad = Every(Get<FrameworkElement>("Toolbar")).OfType<IconButton>().Where(b => b.IsVisible && b.ActualWidth > 0 && b.Name is not ("UndoButton" or "RedoButton" or "FullButton"))
                    .Where(b => { var p = b.TranslatePoint(new(b.ActualWidth, 0), w); return p.X > w.ActualWidth || (p.X > undo + 1 && Math.Abs(p.Y - top) < 20); }).Select(b => b.Name + b.Label).ToList();
                Check(bad.Count == 0, $"{tab} fits at {width}, {size}: {string.Join(", ", bad)}");
            }
            if (width == 620) await Shot($"narrow-{size}.png");
        }
        w.Width = wide; w.WindowState = normal;

        // Colours of notebooks and sections, textures, several pages at once, and things that move straight
        async Task ColorsAndMany()
        {
            var side = s.Sidebar; s.Sidebar = SidebarStyle.TwoColumns; s.Spacing = Spacing.Medium; w.ApplyLookForTest(); w.ShowTab("Draw"); await Task.Delay(150);
            void From(FrameworkElement on, string text) { var i = on.ContextMenu!.Items.OfType<System.Windows.Controls.MenuItem>().FirstOrDefault(x => x.Header as string == text); Check(i != null, $"a right-click offers '{text}'"); i?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent)); }
            void Hue(string c) => Every(panel.Child).OfType<System.Windows.Controls.Button>().Last(b => (b.Tag as string) == c).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            System.Windows.Controls.Button? Pattern(SavedTexture t) => Every(panel.Child).OfType<System.Windows.Controls.Button>().FirstOrDefault(b => b.Tag is SavedTexture x && x.File == t.File);
            void Hit2(System.Windows.Controls.Button? b) { Check(b != null, "the texture is offered"); b?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
            void Type(int box, string text) => Every(Every(panel.Child).OfType<NumberBox>().ElementAt(box)).OfType<System.Windows.Controls.TextBox>().First().Text = text;
            // Two patterns made here: checks, and something like wood
            string Draw(string name, int wide2, int high, Func<int, int, (double r, double g, double b)> f)
            {
                var px = new byte[wide2 * high * 4]; for (int y = 0; y < high; y++) for (int x = 0; x < wide2; x++) { var q = f(x, y); int i = (y * wide2 + x) * 4; px[i] = (byte)q.b; px[i + 1] = (byte)q.g; px[i + 2] = (byte)q.r; px[i + 3] = 255; }
                var file2 = System.IO.Path.Combine(outDir, name + ".png"); File.WriteAllBytes(file2, Pictures.ToPng(BitmapSource.Create(wide2, high, 96, 96, PixelFormats.Bgra32, null, px, wide2 * 4))); return file2;
            }
            var checks = w.SaveTexture(Draw("Checks", 120, 120, (x, y) => { bool a = x / 60 % 2 == 0, b = y / 60 % 2 == 0; return a && b ? (178, 52, 52) : a || b ? (214, 140, 130) : (246, 236, 222); }))!;
            var wood = w.SaveTexture(Draw("Wood", 256, 256, (x, y) => { double v = Math.Sin(y / 9.0 + Math.Sin(x / 40.0) * 2) * 14 + Math.Sin(y * 1.7 + x / 60.0) * 7; return (176 + v, 128 + v, 82 + v); }))!;
            Check(s.Textures.Count == 2 && s.Textures[0].File == wood.File, "textures are in the list, newest first");

            // Notebook
            var nbRow = w.BookRow(nb)!; From(nbRow, "Colour…"); await Task.Delay(250); Check(panel.IsOpen, "the colours of a notebook open"); Hue("#1F5FBF"); await Task.Delay(100); Check(nb.Color == "#1F5FBF" && nb.Texture == null && panel.IsOpen && w.BookRow(nb) == nbRow, "a notebook gets a colour while the menu stays");
            Picture((FrameworkElement)panel.Child, "color-book-panel.png"); await Shot("color-book.png"); var at2 = ((FrameworkElement)panel.Child).PointToScreen(new Point(0, 0)); var rowAt = nbRow.PointToScreen(new Point(nbRow.ActualWidth, 0)); Check(at2.X >= rowAt.X - 12, $"and is beside it, not on it ({at2.X:0}, {rowAt.X:0})");
            Press(panel.Child, "A small book"); await Task.Delay(100); Check(s.BookStyle == BookStyle.Cover, "it can be a small book"); await Shot("color-book-cover.png"); Press(panel.Child, "The whole row");
            Hit2(Pattern(wood)); await Task.Delay(100); Check(nb.Texture?.File == wood.File && nb.Color == wood.Color && Every(panel.Child).OfType<NumberBox>().Count() == 0, "or a texture, with its average colour beside it"); await Shot("color-book-texture.png");
            Press(panel.Child, "No colour"); Check(nb.Color == null && nb.Texture == null, "and back to none"); Hit2(Pattern(checks)); panel.IsOpen = false; await Task.Delay(150);
            // Section
            var second = nb.Sections[1]; From(w.BookRow(second)!, "Colour…"); await Task.Delay(200); Hue("#D0342C"); Check(second.Color == "#D0342C", "a section gets a colour"); Hit2(Pattern(wood)); Check(second.Texture?.File == wood.File, "or a texture"); await Task.Delay(80); await Shot("color-section.png"); panel.IsOpen = false; await Task.Delay(120);
            Check(new Library(lib.Root + "-none") != null && File.ReadAllText(System.IO.Path.Combine(lib.Root, "library.json")).Contains(wood.File), "colours are saved"); Directory.Delete(lib.Root + "-none", true);
            var names2 = new[] { "New section…", "Rename…", "Colour…", "Move up", "Move down", "Delete section" }; Check(w.BookRow(second)!.ContextMenu.Items.OfType<System.Windows.Controls.MenuItem>().Select(x => x.Header as string).SequenceEqual(names2), "the menu of a section has everything");

            // Paper with a texture, and its size and strength
            w.OpenPageForTest(sec, sec.Pages[0]); await Task.Delay(100); var paperWas = c.Page!.Paper; w.ShowTab("View"); Click("paper"); await Task.Delay(200);
            Hit2(Pattern(wood)); await Task.Delay(150); Check(c.Page.Paper.Texture?.File == wood.File && c.Page.Paper.Color == wood.Color, "a page gets a texture"); await Shot("texture-page.png"); Picture((FrameworkElement)panel.Child, "texture-page-panel.png");
            Press(panel.Child, "Soft"); Check(c.Page.Paper is { Texture.Strength: 0.25, Color: "#FFFFFF" }, "it can be softer, and then fades into white"); Type(Every(panel.Child).OfType<NumberBox>().Count() - 1, "30"); Check(Math.Abs(c.Page.Paper.Texture!.Size - 30 * Units.Mm) < 0.1 && c.Page.Paper.Texture.Strength == 0.25, $"and smaller ({c.Page.Paper.Texture.Size:0.0})"); await Task.Delay(120); await Shot("texture-page-soft.png");
            Hue("#FFFFFF"); Check(c.Page.Paper.Texture == null && c.Page.Paper.Color == "#FFFFFF", "a plain colour takes it away"); panel.IsOpen = false; c.SetPaper(paperWas); await Task.Delay(120);

            // A pen with a texture, and its ink
            w.ShowTab("Draw"); c.Tool = Tool.Pen; s.Pen = 0; var (colorWas, widthWas) = (s.Pens[0].Color, s.Pens[0].Width); Hit3(w.PensOnDraw[0]); if (!panel.IsOpen) Hit3(w.PensOnDraw[0]); await Task.Delay(200); Hit2(Pattern(checks)); await Task.Delay(120);
            Check(s.Pens[0].Texture?.File == checks.File && s.Pens[0].Color == checks.Color, "a pen gets a texture"); Picture((FrameworkElement)panel.Child, "texture-pen-panel.png"); Type(1, "8"); Check(Math.Abs(s.Pens[0].Texture!.Size - 8 * Units.Mm) < 0.1, $"with its own size ({s.Pens[0].Texture!.Size:0.0})"); Type(0, "5"); panel.IsOpen = false; await Task.Delay(100);
            int n2 = c.Page.Items.Count; c.PenHover(new(200, 480), false); c.PenDown(new(new(200, 480), 0.5f), false, false); c.PenMove([.. Enumerable.Range(1, 40).Select(i => new PenSample(new(200 + i * 9, 480 + Math.Sin(i / 4.0) * 40), 0.6f))]); await Task.Delay(80); c.PenUp(new(new(560, 480), 0)); c.PenLeave(); await Task.Delay(100);
            var drawn = c.Page.Items.OfType<StrokeItem>().MaxBy(i => i.Z)!; Check(c.Page.Items.Count == n2 + 1 && drawn.Texture?.File == checks.File, "its ink has the texture"); await Shot("texture-ink.png");
            c.SelectForTest([drawn]); Check(c.SelectedTexture?.File == checks.File, "the selection knows it"); c.Recolor("#1F5FBF"); Check(c.Page.Find(drawn.Id) is StrokeItem { Texture: null, Color: "#1F5FBF" }, "other ink can take a plain colour"); c.Page.Undo(); c.Page.Undo(); c.ClearSelection(); Check(c.Page.Items.Count == n2, "and all of it can be undone");
            (s.Pens[0].Color, s.Pens[0].Width, s.Pens[0].Texture) = (colorWas, widthWas, null);

            // Paper of several pages at once, of which only one is open
            var three = sec.Pages.ToList(); var papers = three.Select(p => lib.OpenPage(p.Id)!.Paper).ToList(); var listBox = Get<System.Windows.Controls.ListBox>("Pages"); listBox.SelectedItems.Clear(); foreach (var p in three) listBox.SelectedItems.Add(p); await Task.Delay(80);
            var open2 = c.Page.Id; await Right((UIElement)listBox.ItemContainerGenerator.ContainerFromItem(three[1])); Picture(menu(), "many-menu.png"); Choose("Paper and colour of 3 pages…"); await Task.Delay(250); Check(panel.IsOpen, "the paper of several pages opens");
            Press(panel.Child, "Grid"); await Task.Delay(100); Hue("#FBF6E6"); await Task.Delay(100); Picture((FrameworkElement)panel.Child, "many-panel.png"); await Shot("many.png"); Check(c.Page.Id == open2 && c.Page.Paper is { Kind: PaperKind.Grid, Color: "#FBF6E6" }, "the open page changes at once"); await Task.Delay(1300);
            Check(three.Where(p => p.Id != open2).All(p => lib.OpenPage(p.Id) is { Paper: { Kind: PaperKind.Grid, Color: "#FBF6E6" } } d && d.Items.Count > 0), "and the closed ones too, with their notes");
            Press(panel.Child, "Back to how it was"); await Task.Delay(1300); Check(three.Select((p, i) => p.Id == open2 ? c.Page.Paper == papers[i] : lib.OpenPage(p.Id)!.Paper == papers[i]).All(x => x), "back to how they were"); panel.IsOpen = false;
            // Duplicate, move, export
            await Right((UIElement)listBox.ItemContainerGenerator.ContainerFromItem(three[1])); Choose("Duplicate 3 pages"); await Task.Delay(150); Check(sec.Pages.Count == 6 && listBox.SelectedItems.Count == 3 && sec.Pages.Skip(3).All(p => p.Title.EndsWith(" (copy)")) && sec.Pages.Skip(3).Select(p => p.Level).SequenceEqual([0, 1, 2]), "several pages are duplicated: " + string.Join(", ", sec.Pages.Select(p => p.Title)));
            await Right((UIElement)listBox.ItemContainerGenerator.ContainerFromItem(sec.Pages[3])); var into = nb.Sections[2]; int were = into.Pages.Count; Choose("Move to", into.Name); await Task.Delay(150); Check(sec.Pages.Count == 3 && into.Pages.Count == were + 3, $"and moved with the menu ({sec.Pages.Count}, {into.Pages.Count})");
            foreach (var p in into.Pages.Skip(were).ToList()) { lib.DeletePage(into, p); } lib.DeleteForever(lib.Data.Bin); w.OpenPageForTest(sec, sec.Pages[0]); await Task.Delay(100);
            listBox.SelectedItems.Clear(); listBox.SelectedItems.Add(sec.Pages[1]); listBox.SelectedItems.Add(sec.Pages[2]); await Right((UIElement)listBox.ItemContainerGenerator.ContainerFromItem(sec.Pages[2])); Choose("Export 2 pages…"); await Task.Delay(600);
            var sheets = Get<FrameworkElement>("FilePage"); Check(sheets.IsVisible && Every(sheets).OfType<IconButton>().Any(x => x is { Label: "2 chosen pages", On: true }), "the chosen pages can be exported"); await Shot("many-export.png"); w.CloseFile(); await Task.Delay(100); w.OpenPageForTest(sec, sec.Pages[0]);

            // Moving a picture almost level keeps it level
            var asset = lib.AddAsset(File.ReadAllBytes(System.IO.Path.Combine(outDir, "Checks.png")), ".png"); var pic = new MediaItem { Asset = asset, X = 250, Y = 300, W = 200, H = 150, Z = c.Page.NextZ() }; c.Page.Change([], [pic]); c.ZoomTo(1); c.ScrollTo(0, 0); c.Tool = Tool.Select; await Task.Delay(100);
            async Task<MediaItem> Carry(Vector by, string? shot = null) { c.SelectForTest([c.Page!.Find(pic.Id)!]); var o = c.ViewOrigin; var a = new Point(350 - o.X, 375 - o.Y); c.PenDown(new(a, 0.5f), false, false); for (int i = 1; i <= 20; i++) c.PenMove([new(a + by * i / 20, 0.5f)]); await Task.Delay(50); if (shot != null) await Shot(shot); c.PenUp(new(a + by, 0)); c.PenLeave(); var m = (MediaItem)c.Page.Find(pic.Id)!; c.Page.Undo(); return m; }
            var level = await Carry(new(180, 8), "straight.png"); Check(Math.Abs(level.X - 430) < 0.01 && level.Y == 300, $"a picture stays exactly level ({level.X:0.00}, {level.Y:0.00})"); var upright = await Carry(new(-7, 160)); Check(upright.X == 250 && Math.Abs(upright.Y - 460) < 0.01, $"or upright ({upright.X:0.00}, {upright.Y:0.00})");
            var free = await Carry(new(180, 60)); Check(Math.Abs(free.X - 430) < 0.01 && Math.Abs(free.Y - 360) < 0.01, "anything else is free"); s.HoldMoves = HoldMoves.Off; free = await Carry(new(180, 8)); Check(Math.Abs(free.Y - 308) < 0.01, $"and it can be off ({free.Y:0.00})"); s.HoldMoves = HoldMoves.Pictures;
            s.HoldMoveStrength = 4; free = await Carry(new(180, 9)); Check(Math.Abs(free.Y - 309) < 0.01, $"less strength holds less ({free.Y:0.00})"); s.HoldMoveStrength = 12; c.Page.Undo(); c.ClearSelection(); c.Tool = Tool.Pen;
            nb.Color = null; nb.Texture = null; second.Texture = null; s.Textures.Clear(); s.LastColors.Clear(); s.LastSizes.Clear(); s.Sidebar = side; w.ApplyLookForTest(); Check(sec.Pages.Count == 3, "nothing is left over");
        }
        void Hit3(UIElement b) => b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

        // Pens on Draw: add, change, move, remove, bring back
        System.Windows.Controls.ContextMenu menu() => w.MenuForTest!;
        void Choose(params string[] path)
        {
            System.Windows.Controls.ItemsControl at = menu(); System.Windows.Controls.MenuItem? hit = null;
            foreach (var p in path) { hit = at.Items.OfType<System.Windows.Controls.MenuItem>().FirstOrDefault(x => (string)x.Header == p); Check(hit is { IsEnabled: true }, $"the menu offers {p}"); if (hit == null) return; at = hit; }
            hit!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent)); menu().IsOpen = false;
        }
        async Task Right(UIElement on)
        {
            var e = (System.Windows.Controls.ContextMenuEventArgs)Activator.CreateInstance(typeof(System.Windows.Controls.ContextMenuEventArgs), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, [on, true], null)!;
            on.RaiseEvent(e); await Task.Delay(150);
        }
        w.ShowTab("Draw"); int had = s.Pens.Count; await Task.Delay(100);
        void Plus(System.Windows.Controls.Panel p) => p.Children[^1].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        void PlusPen() => w.PensOnDraw[^1].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        PlusPen(); Choose("New pen"); await Task.Delay(300);
        Check(s.Pens.Count == had + 1 && s.Pen == had && w.PensOnDraw.Count == had + 2 && panel.IsOpen, "plus adds a pen, chooses it and opens its options");
        void Color(string c) => Every(panel.Child).OfType<System.Windows.Controls.Button>().Last(b => (b.Tag as string) == c).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        var many = Presets.Main.Skip(12).Take(12).ToList(); foreach (var x in many) Color(x);
        Check(s.LastColors.Count == 10 && s.LastColors.SequenceEqual(many.AsEnumerable().Reverse().Take(10)), "the last ten colours are kept, newest first"); Check(s.Pens[had].Color == many[^1], "and the pen has the last one");
        await Task.Delay(100); Picture((FrameworkElement)panel.Child, "pen-panel.png");
        var row = Every(panel.Child).OfType<System.Windows.Controls.Button>().First(b => (b.Tag as string) == many[5]); row.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Check(s.Pens[had].Color == many[5] && s.LastColors[0] == many[5], "one click takes a last used colour");
        var sizeBox = Every(panel.Child).OfType<NumberBox>().First(); var typed = Every(sizeBox).OfType<System.Windows.Controls.TextBox>().First(); typed.Text = "0,85"; panel.IsOpen = false; await Task.Delay(100);
        Check(s.LastSizes["pen"].SequenceEqual(new[] { 0.85 }), $"an unusual size is remembered ({string.Join(" ", s.LastSizes["pen"])})");
        await Right(w.PensOnDraw[had]); Choose("Move left"); Check(s.Pens[had - 1].Color == many[5] && s.Pen == had - 1, "a pen moves and stays chosen");
        await Right(w.PensOnDraw[had - 1]); Choose("Duplicate"); await Task.Delay(300); Check(s.Pens.Count == had + 2 && panel.IsOpen, "a pen can be duplicated"); await Task.Delay(100); Picture((FrameworkElement)panel.Child, "pen-panel-size.png");
        Press(panel.Child, "Remove"); Check(s.Pens.Count == had + 1 && !panel.IsOpen, "and removed from its options"); await Right(w.PensOnDraw[had - 1]); Choose("Remove from this toolbar");
        Check(s.Pens.Count == had && s.OldPens.Count == 2, "or from the menu"); PlusPen(); var old = (System.Windows.Controls.MenuItem)menu().Items[2]!; ((System.Windows.Controls.MenuItem)old.Items[0]!).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent)); menu().IsOpen = false; await Task.Delay(300);
        Check(s.Pens.Count == had + 1 && s.OldPens.Count == 1, "a removed pen can come back"); panel.IsOpen = false; await Right(w.PensOnDraw[had]); Choose("Remove from this toolbar");

        // The own toolbar
        w.ShowTab("My"); var mine = Get<System.Windows.Controls.Panel>("MyTools"); await Task.Delay(100); await Shot("my-empty.png"); Check(mine.IsVisible && mine.Children.Count == 1, "the own toolbar starts empty");
        Plus(mine); Picture(menu(), "my-menu.png"); Choose("New highlighter"); await Task.Delay(300); Check(s.Pens.Count == had + 1 && s.Pens[had].OnlyMine && w.PensOnDraw.Count == had + 1 && s.MyBar.Count == 1 && panel.IsOpen, "a new pen here does not appear on Draw"); panel.IsOpen = false;
        foreach (var path in new[] { new[] { "Saved pen", "All pens from Draw" }, ["Dividing line"], ["Draw", "Eraser"], ["Draw", "Lines and shapes"], ["Insert", "PDF"], ["View", "Paper"], ["View", "Appearance"], ["File", "Print"], ["Edit", "Undo"] }) { Plus(mine); Choose(path); }
        await Task.Delay(150); await Shot("my-full.png"); Check(mine.Children.Count == 1 + had + 8 + 1, $"everything added is there ({mine.Children.Count})");
        IconButton Mine(string key) => mine.Children.OfType<IconButton>().First(b => b.ToolTip is string t && t.StartsWith(key));
        void Hit(IconButton b) => b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Hit(Mine("Eraser")); Check(c.Tool == Tool.Eraser && Mine("Eraser").On && !panel.IsOpen, "a tool works from here"); Hit(Mine("Eraser")); Check(panel.IsOpen && panel.PlacementTarget == Mine("Eraser"), "again for its options, next to it");
        Hit(Mine("Colours")); await Task.Delay(200); Press(panel.Child, "Dark"); await Task.Delay(400); Check(panel.IsOpen && ((FrameworkElement)panel.PlacementTarget).IsVisible, "appearance works from here"); await Shot("my-dark.png"); Plus(mine); await Task.Delay(200); Picture(menu(), "my-menu-dark.png"); ((System.Windows.Controls.MenuItem)menu().Items[4]!).IsSubmenuOpen = true; await Task.Delay(300); Picture((FrameworkElement)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(VisualTreeHelper.GetParent((DependencyObject)((System.Windows.Controls.MenuItem)menu().Items[4]!).Items[^1]!))), "my-submenu-dark.png"); menu().IsOpen = false; Hit(Mine("Colours")); await Task.Delay(200); Press(panel.Child, "Light"); await Task.Delay(300); panel.IsOpen = false;
        await Right(mine.Children[0]); Choose("Remove from this toolbar"); Check(s.Pens.Count == had && s.OldPens.Count == 3, "removing its own pen leaves nothing behind");
        await Right(mine.Children[1]); Choose("Move left"); Check(s.MyBar[0] == "pen:" + s.Pens[1].Id.ToString("N") && s.Pens.Count == had && w.PensOnDraw.Count == had + 1, "pens from Draw can be arranged differently here");
        // Settings of the toolbar, from a right-click on any bar
        w.ShowTab("Insert"); await Task.Delay(80); await Right(Get<System.Windows.Controls.Panel>("InsertTools").Children[0]); Picture(menu(), "bar-menu.png"); Choose("Toolbar settings…"); await Task.Delay(150); Check(panel.IsOpen, "the settings of the toolbar open"); Picture((FrameworkElement)panel.Child, "bar-settings.png");
        Press(panel.Child, "Locked"); Check(!s.MoveTools, "tools can be locked"); Press(panel.Child, "Hold and drag"); Check(s.MoveTools, "and moved again");
        Press(panel.Child, "Hide"); await Task.Delay(120); Check(!s.Labels, "words can be hidden here"); Press(panel.Child, "Show"); await Task.Delay(120); panel.IsOpen = false;
        await Right(Get<System.Windows.Controls.Panel>("InsertTools").Children[0]); Choose("Remove from this toolbar"); await Right(Get<System.Windows.Controls.Panel>("InsertTools").Children[0]); Choose("Add", "Draw", "Lasso"); Check(string.Join(" ", s.InsertBar) == "picture lasso | newpage", "Insert can be arranged too: " + string.Join(" ", s.InsertBar)); await Shot("bar-insert.png");
        await Right(Get<System.Windows.Controls.Panel>("InsertTools").Children[0]); Choose("Add", "Back to the usual tools"); Check(string.Join(" ", s.InsertBar) == "pdf picture | newpage", "and put back"); w.ShowTab("My"); await Task.Delay(80);
        await Right(mine); Choose("Empty this toolbar"); Check(mine.Children.Count == 1 && s.Pens.Count == had, "it can be emptied without losing pens"); w.ShowTab("Draw");

        // Touchpad: real messages, as Windows sends them. They only count while the pointer is over the page, so it is put there and back.
        w.Topmost = true; await Task.Delay(100); var mouse = WhereIsMouse();
        var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle; var middle = c.PointToScreen(new Point(c.ActualWidth / 2, c.ActualHeight / 2));
        SetCursorPos((int)middle.X, (int)middle.Y); await Task.Delay(100);
        nint Spot = (nint)(((int)middle.Y & 0xFFFF) << 16 | (int)middle.X & 0xFFFF);
        async Task Swipe(int msg, int delta, int times, int keys = 0) { for (int i = 0; i < times; i++) { SendMessage(hwnd, msg, (nint)((long)(short)delta << 16 | (uint)keys), Spot); await Task.Delay(8); } await Task.Delay(700); }
        c.ZoomTo(1); c.ScrollTo(0, 0); await Swipe(0x20E, 24, 20); Check(c.ViewOrigin.X > 200 && c.ViewOrigin.Y == 0, $"two fingers sideways move the page sideways ({c.ViewOrigin.X:0})");
        await Swipe(0x20E, -24, 40); Check(c.ViewOrigin.X == 0, "and back, not past the edge");
        await Swipe(0x20A, -24, 20); double down = c.ViewOrigin.Y; Check(down > 200, $"up and down works too ({down:0})");
        for (int i = 0; i < 20; i++) { SendMessage(hwnd, 0x20A, (nint)((long)-24 << 16), Spot); SendMessage(hwnd, 0x20E, (nint)((long)1 << 16), Spot); await Task.Delay(8); }
        await Task.Delay(500); Check(c.ViewOrigin.X == 0 && c.ViewOrigin.Y > down + 200, $"a slightly slanted swipe goes straight down ({c.ViewOrigin.X:0})");
        await Swipe(0x20A, 30, 10, 8); Check(c.Zoom > 1.2 && !c.IsMoving, $"pinching zooms ({c.Zoom:0.00})"); c.ZoomTo(1); c.ScrollTo(0, 0);

        SetCursorPos(mouse.X, mouse.Y); w.Topmost = false;

        // Smooth: no step is much larger than the one before, and it ends exactly where it should
        var track = new List<(double y, double t)>(); EventHandler watch = (_, e) => track.Add((c.ViewOrigin.Y, ((RenderingEventArgs)e).RenderingTime.TotalSeconds)); CompositionTarget.Rendering += watch;
        c.GlideBy(new(0, 90)); await Task.Delay(600); CompositionTarget.Rendering -= watch; var steps = track.Zip(track.Skip(1), (a, b) => (b.y - a.y) / Math.Max(b.t - a.t, 0.001)).Where(x => x != 0).ToList();
        Check(c.ViewOrigin.Y == 90 && steps.Count >= 8 && steps.Max() < 800 && steps.All(x => x >= 0), $"one click of the wheel becomes a glide ({steps.Count} steps, fastest {steps.DefaultIfEmpty().Max():0} per second)");
        var spot = new Point(200, 300); var held = c.ToPage(spot); double worst = 0; watch = (_, _) => worst = Math.Max(worst, (c.ToView(held) - spot).Length); CompositionTarget.Rendering += watch;
        c.ZoomBy(1.5, spot); await Task.Delay(700); CompositionTarget.Rendering -= watch; Check(Math.Abs(c.Zoom - 1.5) < 1e-9 && worst < 0.01, $"zooming keeps the point under the pointer in place ({worst:0.000})");
        c.GlideFit(); await Task.Delay(700); Check(c.ViewOrigin.X == 0 && !c.IsMoving, "fitting the width ends at the left edge"); c.ZoomTo(1); c.ScrollTo(0, 0);

        // Fullscreen and back
        s.Theme = Theme.Light; w.ShowTab("View"); Click("look"); await Task.Delay(200); Press(panel.Child, "Medium"); Press(panel.Child, "Two columns"); panel.IsOpen = false; await Task.Delay(200);
        var was = (w.WindowState, w.WindowStyle, w.Left, w.Top, w.Width, w.Height); double before = c.ActualHeight;
        Click("FullButton"); await Task.Delay(700);
        Check(w.IsFull && c.ActualHeight + Get<FrameworkElement>("FullTopBar").ActualHeight >= SystemParameters.PrimaryScreenHeight - 30 && c.ActualWidth >= SystemParameters.PrimaryScreenWidth - 30, $"fullscreen shows only the page ({c.ActualWidth:0} x {c.ActualHeight:0} of {SystemParameters.PrimaryScreenWidth:0} x {SystemParameters.PrimaryScreenHeight:0})");
        await Shot("full.png");
        var strip = Get<System.Windows.Controls.Panel>("FullStrip"); Check(strip.IsVisible && strip.Children.Count == s.Pens.Count + 4 && !Get<FrameworkElement>("Toolbar").IsVisible, "with undo, redo, the pens and the eraser at the top");
        void Top(string text) { Click(s.FullTop == FullTop.Pens ? "FullMore" : s.FullTop == FullTop.All ? "MoreButton" : "FullTools"); Choose(text); }
        Top("All tools"); await Task.Delay(200); Check(Get<FrameworkElement>("Toolbar").IsVisible && !strip.IsVisible, "all tools can be shown in fullscreen"); await Shot("full-tools.png");
        Top("Nothing"); await Task.Delay(200); Check(!Get<FrameworkElement>("Toolbar").IsVisible && !strip.IsVisible && Get<FrameworkElement>("FullBar").IsVisible, "or nothing");
        Top("Pens and chosen tools"); await Task.Delay(200);
        // Taking one pen off this bar leaves the others, and Draw keeps them all
        int pens = s.Pens.Count; await Right(strip.Children[4]); Choose("Remove from this toolbar"); await Task.Delay(100);
        Check(strip.Children.Count == pens + 3 && s.Pens.Count == pens && w.PensOnDraw.Count == pens + 1, $"a pen can be hidden here only ({strip.Children.Count}, {s.Pens.Count})");
        await Right(strip.Children[^1]); await Shot("full-menu.png"); Picture(menu(), "full-menu-open.png"); Choose("Add", "Draw", "Lasso"); await Task.Delay(100);
        await Right(strip.Children[^1]); Choose("Move left"); await Task.Delay(100);
        Check(s.FullBar[^2] == "lasso" && s.FullBar[^1] == "eraser", $"tools can be added and moved ({string.Join(" ", s.FullBar.TakeLast(2))})"); await Shot("full-own.png");
        Click("FullMore"); Choose("Add to this bar", "Back to the usual tools"); Check(s.FullBar.SequenceEqual(new[] { "undo", "redo", "|", "pens", "eraser" }), "and put back");
        w.SetFull(false); await Task.Delay(600);
        Check(was == (w.WindowState, w.WindowStyle, w.Left, w.Top, w.Width, w.Height) && sideBar.IsVisible && Math.Abs(c.ActualHeight - before) < 1, "leaving fullscreen puts everything back");

        // File page
        Get<System.Windows.Controls.ListBox>("Pages").SelectedIndex = 0; await Task.Delay(150);
        await AgentTest.Open(w, Shot, Check);
        {
            // Text is saved while it is typed
            var typedOn = c.Page!; string OnDisk() { try { return File.ReadAllText(System.IO.Path.Combine(lib.Root, "pages", typedOn.Id.ToString("N") + ".json")); } catch (IOException) { return ""; } } int itemsBefore = typedOn.Items.Count;
            c.StartTextForTest(new Point(300, 700)); await Task.Delay(100); c.TypeForTest("Half a sent"); for (int i = 0; i < 80 && !OnDisk().Contains("Half a sent"); i++) await Task.Delay(100);
            Check(c.IsTyping && OnDisk().Contains("Half a sent") && typedOn.Items.Count == itemsBefore, "text is saved while it is typed"); c.TypeForTest(""); c.CommitText(); await w.SavedForTest();
            Check(OnDisk() is { Length: > 0 } after && !after.Contains("Half a sent") && typedOn.Items.Count == itemsBefore, "and gone again if it is taken back");
        }
        // BanaNotes itself may be open with a preview of its own, which stays.
        var shared = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "BanaNotes"); var others = Directory.Exists(shared) ? Directory.GetFiles(shared) : [];
        var file = Get<FrameworkElement>("FilePage"); Click("FileTab"); await Task.Delay(150); Check(file.IsVisible, "File opens"); await Shot("file-new.png");
        Press(file, "Export"); await Task.Delay(1500); await Shot("file-export.png");
        string Sheets() => Every(file).OfType<System.Windows.Controls.TextBlock>().Select(x => x.Text).FirstOrDefault(x => x.Contains("sheet", StringComparison.OrdinalIgnoreCase) && !x.Contains("A4")) ?? "";
        Check(Sheets() == "1 sheet", $"one page is one sheet ({Sheets()})");
        System.Windows.Controls.Image Preview() => Every(file).OfType<System.Windows.Controls.Image>().First(x => x.Source != null);
        Check(Preview().Source.Height > Preview().Source.Width, "portrait at first"); Press(file, "Landscape"); await Task.Delay(900); await Shot("file-export-landscape.png"); Check(s.SheetTurn == SheetTurn.Landscape && Preview().Source.Width > Preview().Source.Height, "landscape shows in the preview");
        bool Offers(string label) => Every(file).OfType<IconButton>().Any(x => x.Label == label); Press(file, "PDF, one long page"); await Task.Delay(500); Check(!Offers("Landscape"), "a long page has no direction"); Press(file, "PDF, A4 sheets"); await Task.Delay(500); Check(Offers("Landscape"), "A4 has");
        Press(file, "Print"); await Task.Delay(700); await Shot("file-print-landscape.png"); Check(Offers("Landscape") && Preview().Source.Width > Preview().Source.Height, "print remembers it"); Press(file, "Automatic"); await Task.Delay(700); await Shot("file-print-automatic.png"); Check(Preview().Source.Height > Preview().Source.Width, "automatic leaves this page upright");
        Press(file, "Export"); await Task.Delay(700); Press(file, "Portrait"); await Task.Delay(700);
        Press(file, "All of Analysis"); await Task.Delay(1200); Check(Sheets() == "Sheet 1 of 3", $"a section exports all its pages ({Sheets()})");
        Press(file, "Print"); await Task.Delay(1500); await Shot("file-print.png"); Check(Sheets() == "1 sheet", "print shows a preview");
        // Automatic backups: a folder that plays the cloud, and a real folder that plays one that a cloud app uploads
        const string Go = "Let's Go Cloud", One = "OneDrive"; var cloudDir = System.IO.Path.Combine(outDir, "cloud"); var driveDir = System.IO.Path.Combine(outDir, "OneDrive"); var stick = System.IO.Path.Combine(outDir, "stick");
        foreach (var d in new[] { cloudDir, driveDir, stick }) if (Directory.Exists(d)) Directory.Delete(d, true); Directory.CreateDirectory(driveDir); var cloud = new PretendCloud(cloudDir);
        MainWindow.FindPlaces = () => [new(Go, Go, null), new(One, One, driveDir, "no-such-program")]; MainWindow.OpenPlace = p => p.Id == Go ? cloud : p.Open();
        async Task Until(Func<bool> ok) { for (int i = 0; i < 100 && !ok(); i++) await Task.Delay(50); }
        string Words() => string.Join("\n", Every(file).OfType<System.Windows.Controls.TextBlock>().Where(x => x.IsVisible).Select(x => x.Text)); int zips(string d) => Directory.Exists(d) ? Directory.GetFiles(d, "*.zip", SearchOption.AllDirectories).Length : 0;
        System.Windows.Controls.CheckBox Place(string name) => Every(file).OfType<System.Windows.Controls.CheckBox>().First(x => x.Content as string == name);
        void Turn(string name) { var b = Place(name); b.IsChecked = b.IsChecked != true; b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
        void Ago(double days) { foreach (var id in s.BackupTo) w.BackupOf(id).Last = DateTime.Now.AddDays(-days); }
        Press(file, "Backup"); await Until(() => Words().Contains("OneDrive")); await Task.Delay(100); await Shot("file-backup.png"); Check(s.BackupTo.Count == 0 && cloud.Sent.Count == 0 && Place(Go).IsChecked == false, "backups are off until a place is chosen");
        Turn(Go); await Until(() => w.BackupOf(Go).Last != null); await Task.Delay(100); Check(s.BackupTo.SequenceEqual([Go]) && zips(cloudDir) == 1 && zips(driveDir) == 0 && Words().Contains("Last backup: today"), "choosing one makes the first backup there");
        cloud.Sent.Clear(); Turn(One); await Until(() => w.BackupOf(One).Last != null); await Task.Delay(100); Check(zips(System.IO.Path.Combine(driveDir, "Backups", "BanaNotes")) == 1 && cloud.Sent.Count == 0, "a second place gets its own, and the first is left alone"); Check(Words().Contains("isn't running"), "says when nothing uploads the folder");
        Check(!await w.BackupNow(false) && cloud.Sent.Count == 0, "not again within half an hour"); Ago(.05); Check(!await w.BackupNow(false) && cloud.Sent.Count == 0, "and not when nothing changed");
        var changed = lib.AddPage(sec); Check(await w.BackupNow(false) && cloud.Sent.Count == 1, "a new page is backed up"); lib.DeletePage(sec, changed); lib.DeleteForever([lib.Data.Bin[0]]);
        cloud.Offline = true; Ago(5); var before5 = w.BackupOf(One).Last; Check(await w.BackupNow(false) && w.BackupOf(One).Last > before5 && w.BackupOf(Go).Problem != "", "one place that fails doesn't stop the others"); Check(Words().Contains("didn't work") && Words().Contains("online"), "a problem is shown"); await Shot("file-backup-problem.png");
        Check(Get<System.Windows.Controls.TextBlock>("ToastText").Text.Contains("no backup to Let's Go Cloud for days"), "and after days it says so by itself"); cloud.Offline = false; Press(file, "Back up now"); await Until(() => w.BackupOf(Go).Problem == ""); Check(w.BackupOf(Go).Problem == "", "by hand it works again"); await Until(() => Words().Contains("Backed up"));
        s.BackupTo.Add("Folder: " + stick); Ago(1); Check(await w.BackupNow(true) && w.BackupOf("Folder: " + stick).Problem.Contains("Is it connected") && !Directory.Exists(stick), "a stick that isn't there is not made up"); Directory.CreateDirectory(stick); w.OpenFile("Backup"); await Until(() => Words().Contains("stick")); await Shot("file-backup-stick.png");
        Check(await w.BackupNow(true) && zips(stick) == 1 && Words().Contains("same disk"), "and is used once it is"); Turn(stick); await Task.Delay(150); Check(!s.BackupTo.Contains("Folder: " + stick) && !Words().Contains("same disk"), "a folder can be taken off");
        int booksHere = lib.Data.Notebooks.Count, pagesHere = lib.Data.Notebooks.Sum(n => n.Sections.Sum(x => x.Pages.Count)); Press(file, "From OneDrive"); await Until(() => Words().Contains("Choose a day")); await Task.Delay(100); await Shot("file-backup-list.png"); var day = Every(file).OfType<IconButton>().First(x => x.Label == $"{DateTime.Today:ddd, d MMM yyyy}"); Check(day.TranslatePoint(new(0, day.ActualHeight), file).Y <= file.ActualHeight, "the days are in view");
        Press(file, $"{DateTime.Today:ddd, d MMM yyyy}"); await Until(() => lib.Data.Notebooks.Count == booksHere * 2); Check(lib.Data.Notebooks.Count == booksHere * 2 && lib.Data.Notebooks.Sum(n => n.Sections.Sum(x => x.Pages.Count)) == pagesHere * 2, "a day comes back next to what is here");
        Check(lib.Data.Notebooks[booksHere].Name.EndsWith($"({DateTime.Today:d MMM yyyy})"), "with the day in its name: " + lib.Data.Notebooks[booksHere].Name); await Shot("file-backup-back.png"); lib.Data.Notebooks.RemoveRange(booksHere, booksHere); lib.Save(); Turn(Go); Turn(One); Check(s.BackupTo.Count == 0, "and off again");
        await Until(() => !Directory.Exists(shared) || Directory.GetDirectories(shared, "backup-*").Length == 0);
        var temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "BanaNotes"); int left = Directory.GetFiles(temp).Except(others).Count(); Check(left == 0, $"no notes are left in the temporary folder ({left})");
        // OneNote: the panels with made-up content, and with --onenote the real thing
        var fileBody = Get<System.Windows.Controls.ContentControl>("FileBody"); int books = lib.Data.Notebooks.Count;
        Press(file, "Import"); await Shot("file-import.png");
        var offered = OneNoteImport.Parse("<one:Notebooks xmlns:one=\"http://schemas.microsoft.com/office/onenote/2013/onenote\"><one:Notebook name=\"University\" ID=\"1\"><one:Section name=\"Analysis\" ID=\"2\"><one:Page ID=\"3\" name=\"Limits\" pageLevel=\"1\"/><one:Page ID=\"4\" name=\"Exercises on limits\" pageLevel=\"2\"/><one:Page ID=\"5\" name=\"Derivatives\" pageLevel=\"1\"/></one:Section><one:Section name=\"Physics\" ID=\"6\"><one:Page ID=\"7\" name=\"Waves\" pageLevel=\"1\"/></one:Section><one:Section name=\"Diary\" ID=\"8\" locked=\"true\"/></one:Notebook></one:Notebooks>");
        fileBody.Content = w.ChoicePanel(offered, null); await Task.Delay(150);
        System.Windows.Controls.CheckBox Box(string name) => Every(fileBody).OfType<System.Windows.Controls.CheckBox>().First(x => System.Windows.Automation.AutomationProperties.GetName(x) == name);
        void Tick(string name) { var b = Box(name); ((System.Windows.Automation.Provider.IToggleProvider)new System.Windows.Automation.Peers.CheckBoxAutomationPeer(b).GetPattern(System.Windows.Automation.Peers.PatternInterface.Toggle)).Toggle(); b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
        void Unfold(string name) => Every(fileBody).OfType<IconButton>().First(x => x.ToolTip as string == "Show or hide " + name).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Check(Every(fileBody).OfType<IconButton>().Any(x => x is { Label: "Import", IsEnabled: false }), "nothing chosen, nothing to import"); Check(!Box("Diary").IsEnabled, "a locked section can't be chosen");
        Unfold("Analysis"); await Task.Delay(100); Tick("Derivatives"); Check(Box("Analysis").IsChecked == null && Box("University").IsChecked == null, "part of a section is marked as part");
        Tick("Physics"); Check(Every(fileBody).OfType<IconButton>().Any(x => x is { Label: "Import 2 pages", IsEnabled: true }), "chosen pages are counted"); await Shot("file-import-choose.png");
        Tick("Limits"); Tick("Exercises on limits"); Check(Box("Analysis").IsChecked == true && Box("University").IsChecked == true, "all pages chosen marks the section and notebook");
        Tick("University"); Check(offered[0].Children.All(x => x.Children.All(p => !p.Chosen)) && Box("Limits").IsChecked == false, "the notebook clears all its pages");
        var newBook = new Notebook { Name = "University (OneNote)", Sections = [new Section { Name = "Analysis", Pages = [sec.Pages[1]] }] };
        var made = new OneNoteImport.Result([newBook], 12, [("Limits", "Tables came over as text and lines."), ("Waves", "Tables came over as text and lines."), ("Waves", "slides.pdf was attached as a file; its pages are at the bottom of the page.")]); w.AddImported(made); fileBody.Content = w.ImportedPanel(made); await Shot("file-import-done.png");
        Check(lib.Data.Notebooks.Contains(newBook), "the new notebook is in the list"); lib.Data.Notebooks.Remove(newBook); lib.Save();
        MainWindow.BusyLook = TimeSpan.FromMilliseconds(40); w.StuckForTest(true); bool Hint() => Every(file).OfType<System.Windows.Controls.TextBlock>().Any(x => x.IsVisible && x.Text.Contains("question in its own window")); Check(!Hint(), "no hint at first");
        for (int i = 0; i < 40 && !Hint(); i++) await Task.Delay(50); Check(Hint(), "says when OneNote may be waiting for an answer"); await Shot("file-import-stuck.png");
        Check(w.WaitToCloseForTest() && !w.WaitToCloseForTest(), "closing waits for OneNote once, the second time it closes"); w.StuckForTest(false); w.OpenFile("Import");
        if (Environment.GetCommandLineArgs().Contains("--onenote"))
        {
            async Task Idle() { for (int i = 0; i < 200 && w.IsBusyWithOneNote; i++) await Task.Delay(100); }
            var one = System.IO.Path.Combine(outDir, "book.onepkg"); await w.SaveOneNoteFile(MainWindow.Scope.Notebook, one); Check(File.Exists(one), "a notebook is saved for OneNote");
            await w.ReadOneNote("C:\\not\0a name.one"); Check(!w.IsBusyWithOneNote, "an unexpected problem doesn't leave OneNote busy forever"); w.OpenFile("Import");
            var reading = w.ReadOneNote(one); w.CloseFile(); Check(!file.IsVisible, "notes can be used while OneNote works"); w.OpenFile("Import"); w.UpdateLayout(); Check(Every(file).OfType<IconButton>().Any(x => x.Label == "Stop") || !w.IsBusyWithOneNote, "Import shows the running work again"); await reading; await Task.Delay(150); await Shot("file-import-choice.png");
            Tick("book"); await Shot("file-import-real.png"); int want = nb.Sections.Sum(x => x.Pages.Count); Press(fileBody, $"Import {want} pages"); await Idle(); await Shot("file-import-real-done.png");
            Check(lib.Data.Notebooks.Count == books + 1, "it comes back as one new notebook"); var got = lib.Data.Notebooks[^1];
            Check(got.Sections[0].Pages.Select(x => x.Title).SequenceEqual(nb.Sections[0].Pages.Select(x => x.Title)), "with the same pages: " + string.Join(", ", got.Sections[0].Pages.Select(x => x.Title)));
            Check(got.Sections[0].Pages.Select(x => x.Level).SequenceEqual([0, 1, 2]), "and the same levels: " + string.Join(" ", got.Sections[0].Pages.Select(x => x.Level)));
            Press(fileBody, "Look at them"); await Shot("imported-page.png"); Check(!file.IsVisible && c.Page!.Items.Count == 2, "the imported page opens");
            lib.Data.Notebooks.Remove(got); w.OpenFile("New"); w.OpenPageForTest(sec, sec.Pages[0]);
            Check(!Directory.EnumerateDirectories(temp, "onenote-*").Any(), "no OneNote files are left in the temporary folder");
        }
        w.CloseFile(); Check(!file.IsVisible, "File closes");

        // Backup: opens as a working library
        var zip = System.IO.Path.Combine(outDir, "backup.zip"); await w.BackupTo(zip); var back = System.IO.Path.Combine(outDir, "restored"); System.IO.Compression.ZipFile.ExtractToDirectory(zip, back);
        var restored = new Library(back); Check(restored.Data.Notebooks[0].Sections[0].Pages.Count == 3 && restored.OpenPage(sec.Pages[0].Id)!.Items.Count == 2, "a backup contains the notes");

        // Printing, into a file instead of a printer
        var pdf = System.IO.Path.Combine(outDir, "print.pdf"); PdfExport.Save([c.Page!.Snapshot(), lib.OpenPage(sec.Pages[1].Id)!.Snapshot()], lib.AssetPath, pdf, true);
        var xps = System.IO.Path.Combine(outDir, "print.xps");
        using (var d = new System.Windows.Xps.Packaging.XpsDocument(xps, FileAccess.ReadWrite))
        {
            System.Windows.Xps.Packaging.XpsDocument.CreateXpsDocumentWriter(d).Write(new SheetPrinter(pdf, 0, 2, new Size(793.7, 1122.5)));
            var pages = d.GetFixedDocumentSequence().DocumentPaginator; Check(pages.PageCount == 2, $"prints both sheets ({pages.PageCount})");
            var v = new RenderTargetBitmap(794, 1123, 96, 96, PixelFormats.Pbgra32); v.Render(pages.GetPage(0).Visual); File.WriteAllBytes(System.IO.Path.Combine(outDir, "printed.png"), Pictures.ToPng(v));
        }
        var lying = System.IO.Path.Combine(outDir, "lying.pdf"); PdfExport.Save([c.Page!.Snapshot()], lib.AssetPath, lying, true, SheetTurn.Landscape);
        foreach (var (name, size) in new[] { ("upright", new Size(793.7, 1122.5)), ("lying", new Size(1122.5, 793.7)) })
        {
            var sheet = new SheetPrinter(lying, 0, 1, size).GetPage(0); var b = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32); b.Render(sheet.Visual); File.WriteAllBytes(System.IO.Path.Combine(outDir, $"printed-landscape-{name}.png"), Pictures.ToPng(b));
            var drawn = VisualTreeHelper.GetContentBounds(sheet.Visual); if (drawn.IsEmpty) drawn = VisualTreeHelper.GetDescendantBounds(sheet.Visual); Check(Math.Abs(drawn.Width - size.Width) < 3 && Math.Abs(drawn.Height - size.Height) < 3, $"a lying sheet fills {name} paper ({drawn})");
        }
        MainWindow.SavePictures(pdf, 2, System.IO.Path.Combine(outDir, "page.png")); Check(File.Exists(System.IO.Path.Combine(outDir, "page 2.png")), "pictures are saved");
    }

    /// <summary>Painting fast with thick pens: --thick --library EMPTY_FOLDER. Sends 200 pen messages a second and looks how far behind the window gets. Does not touch the pointer.</summary>
    private static async Task Thick(MainWindow w)
    {
        w.Topmost = true; w.Activate(); var c = w.Canvas; var s = w.LibrarySettings; await Task.Delay(500); c.SetPaper(new Paper(PaperKind.Lined, 28)); c.ZoomTo(1); c.ScrollTo(0, 0);
        var noise = new byte[200 * 200 * 4]; new Random(2).NextBytes(noise); for (int k = 3; k < noise.Length; k += 4) noise[k] = 255; var file = Environment.GetEnvironmentVariable("TEXTURE") ?? ""; if (file == "") File.WriteAllBytes(file = System.IO.Path.Combine(w.LibraryForTest.Root, "noise.png"), Pictures.ToPng(BitmapSource.Create(200, 200, 96, 96, PixelFormats.Bgra32, null, noise, 800))); var saved = w.SaveTexture(file)!;
        double wide = c.ActualWidth - 120, high = c.ActualHeight - 120;
        foreach (var fast in new[] { true, false }) foreach (var (name, mm, pen, tex) in new[] { ("thin pen", 0.6, 0, false), ("3 mm", 3.0, 0, false), ("10 mm", 10.0, 0, false), ("10 mm texture", 10.0, 0, true), ("10 mm marker", 10.0, 4, false) })
        {
            s.FastInk = fast; s.Pen = pen; var p = s.Pens[pen]; var was = (p.Width, p.Texture); p.Width = mm * Units.Mm; p.Texture = tex ? new Texture { File = saved.File, Size = 80 } : null; c.Tool = Tool.Pen; c.OpenWet(p); await Task.Delay(300);
            var behind = new List<double>(); var work = new List<double>(); var gaps = new List<double>(); var ends = new List<double>(); var last = TimeSpan.Zero;
            EventHandler each = (_, e) => { var now = ((RenderingEventArgs)e).RenderingTime; if (now == last) return; if (last != default) gaps.Add((now - last).TotalMilliseconds); last = now; }; CompositionTarget.Rendering += each;
            const int strokes = 6, messages = 160; var clock = Stopwatch.StartNew();
            for (int k = 0; k < strokes; k++)
            {
                // Back and forth over most of the page, five times a second, a little further down each time
                Point At(int i) => new(60 + wide * (0.5 - 0.5 * Math.Cos(i / 200.0 * 5 * Math.Tau)), 60 + high * ((i / (double)messages + k * 0.13) % 1));
                double start = clock.Elapsed.TotalMilliseconds; var done = new TaskCompletionSource(); var waiting = new List<(PenSample At, double Due)>();
                _ = Task.Run(() =>
                {
                    for (int i = 0; i <= messages; i++)
                    {
                        while (clock.Elapsed.TotalMilliseconds < start + i * 5) Thread.Sleep(1); int at = i; lock (waiting) waiting.Add((new PenSample(At(at), 0.6f), clock.Elapsed.TotalMilliseconds));
                        _ = w.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
                        {
                            // Like Windows, which hands over everything that came in meanwhile at once.
                            double a = clock.Elapsed.TotalMilliseconds; List<(PenSample At, double Due)> all; lock (waiting) { all = [.. waiting]; if (at != messages) waiting.Clear(); } if (at == messages && all.Count == 0) all.Add((new PenSample(At(at), 0.6f), a)); if (all.Count == 0) return; double due = all[0].Due;
                            if (at == 0) { c.PenDown(all[0].At, false, false); all.RemoveAt(0); } if (at == messages) c.PenUp(all[^1].At); else if (all.Count > 0) c.PenMove([.. all.Select(x => x.At)]);
                            double b = clock.Elapsed.TotalMilliseconds; (at == messages ? ends : work).Add(b - a); behind.Add(b - due); if (at == messages) done.SetResult();
                        });
                    }
                });
                await done.Task; await Task.Delay(60);
            }
            await Task.Delay(300); CompositionTarget.Rendering -= each; gaps.Sort(); work.Sort(); behind.Sort(); double P(List<double> l, double f) => l[(int)((l.Count - 1) * f)];
            Console.WriteLine($"{(fast ? "fast" : "WPF "),-5}{name,-14} behind {P(behind, .5),6:0.0} / 95% {P(behind, .95),6:0.0} / most {behind[^1],6:0} ms, each message {P(work, .5),5:0.0} ms, {1000 / gaps.Average(),3:0} pictures a second, slowest {gaps[^1],5:0} ms, lifting {ends.Max(),4:0} ms");
            if (fast) Check(P(behind, .95) < 12 && gaps.Average() < 22, $"painting fast with {name} keeps up");
            (p.Width, p.Texture) = was; c.Page!.Change([.. c.Page.Items], []); await Task.Delay(200);
        }
        s.FastInk = true;
        // A page that is already painted full
        foreach (var (name, tex) in new[] { ("plain", (Texture?)null), ("with a texture", new Texture { File = saved.File, Size = 80 }) })
        {
            double z = 1; var full = Enumerable.Range(0, 40).Select(k => (Item)new StrokeItem { Width = 10 * Units.Mm, Texture = tex, Color = Presets.Main[k % 30], Z = z++, Points = [.. Enumerable.Range(0, 160).SelectMany(i => new[] { (float)(60 + wide * (0.5 - 0.5 * Math.Cos(i / 200.0 * 5 * Math.Tau))), (float)(60 + k * 30 + i * 2.5), 0.3f + 0.4f * (float)Math.Abs(Math.Sin(i / 20.0)) })] }).ToList();
            var add = Stopwatch.StartNew(); c.Page!.Change([], full); double added = add.Elapsed.TotalMilliseconds; await Task.Delay(1000);
            foreach (var (what, act) in new (string, Action<int>)[] { ("scrolling", i => c.GlideBy(new(i < 45 ? 4 : -4, i < 45 ? 12 : -12), true)), ("zooming", i => { if (i % 8 == 0) c.ZoomBy(i < 45 ? 1.12 : 1 / 1.12, new(400, 300)); }), ("with all selected", i => { if (i == 0) c.SelectAll(); c.GlideBy(new(0, i < 45 ? 12 : -12), true); }) })
            {
                c.ZoomTo(1); c.ScrollTo(0, 0); await Task.Delay(300); var gaps = new List<double>(); var last = TimeSpan.Zero; int n = 0;
                EventHandler each = (_, e) => { var now = ((RenderingEventArgs)e).RenderingTime; if (now == last) return; if (last != default) gaps.Add((now - last).TotalMilliseconds); last = now; act(n++); };
                CompositionTarget.Rendering += each; await Task.Delay(1600); CompositionTarget.Rendering -= each; gaps.Sort();
                Console.WriteLine($"40 long thick strokes, {name}, {what}: {1000 / gaps.Average():0} pictures a second, slowest {gaps[^1]:0} ms (added in {added:0} ms)"); Check(1000 / gaps.Average() > 30, $"a page painted full is fluid: {name}, {what}");
            }
            c.ClearSelection(); c.Page.Change([.. c.Page.Items], []); await Task.Delay(200);
        }
    }

    /// <summary>Speed only: run with  --perf --library EMPTY_FOLDER. Does not touch the pointer.</summary>
    private static async Task Perf(MainWindow w)
    {
        var c = w.Canvas; await Task.Delay(500);
        var rnd = new Random(1); double z = c.Page!.NextZ();
        // A page as it is in real life: 400 strokes, on squares
        c.SetPaper(new Paper(PaperKind.Grid, 5 * Units.Mm)); var few = Enumerable.Range(0, 400).Select(i => (Item)new StrokeItem { Z = z++, Width = 2.2, Points = Enumerable.Range(0, 30).SelectMany(k => new[] { (float)(40 + i % 20 * 40 + k * 1.1), (float)(140 + i / 20 * 60 + Math.Sin(k / 3.0) * 9), .5f }).ToArray() }).ToList(); c.Page.Change([], few); await Task.Delay(500);
        foreach (var (name, by) in new[] { ("down", new Vector(0, 9)), ("diagonal", new Vector(7, 9)), ("diagonal with a texture", new Vector(7, 9)) })
        {
            if (name.Contains("texture"))
            {
                var px = new byte[500 * 500 * 4]; rnd.NextBytes(px); for (int k = 3; k < px.Length; k += 4) px[k] = 255; var f = System.IO.Path.Combine(w.LibraryForTest.Root, "noise.png"); File.WriteAllBytes(f, Pictures.ToPng(BitmapSource.Create(500, 500, 96, 96, PixelFormats.Bgra32, null, px, 2000)));
                var t2 = w.SaveTexture(f)!; c.SetPaper(new Paper(PaperKind.Grid, 5 * Units.Mm) { Color = "#FFFFFF", Texture = new Texture { File = t2.File, Size = 300, Strength = 0.5 } });
            }
            c.ScrollTo(0, 0); await Task.Delay(300); var gaps = new List<double>(); var last = TimeSpan.Zero; int i = 0;
            EventHandler each = (_, e) => { var now = ((RenderingEventArgs)e).RenderingTime; if (now == last) return; if (last != default) gaps.Add((now - last).TotalMilliseconds); last = now; c.GlideBy(i++ < 50 ? by : -by, true); };
            CompositionTarget.Rendering += each; await Task.Delay(1700); CompositionTarget.Rendering -= each; gaps.Sort(); int late = gaps.Count(g => g > 25);
            Console.WriteLine($"usual page, {name}: {1000 / gaps.Average():0.0} fps, {late} of {gaps.Count} pictures late, slowest {gaps[^1]:0} ms"); Check(1000 / gaps.Average() > 50, $"a usual page moves smoothly {name}");
        }
        c.Page.Change(few, []); c.SetPaper(new Paper());
        // A very full page: 4000 strokes
        var many = Enumerable.Range(0, 4000).Select(i => (Item)new StrokeItem
        { Z = z++, Width = 2.2, Points = Enumerable.Range(0, 30).SelectMany(k => new[] { (float)(40 + i % 40 * 22 + k * .5 + rnd.NextDouble()), (float)(1300 + i / 40 * 26 + Math.Sin(k / 3.0) * 7), .5f }).ToArray() }).ToList();
        var add = Stopwatch.StartNew(); c.Page.Change([], many); add.Stop();
        // What is under the mouse, asked for with every movement
        c.Page.Change([], Enumerable.Range(0, 400).Select(i => (Item)new ShapeItem { X1 = 40 + i % 20 * 40, Y1 = 4000 + i / 20 * 40, X2 = 70 + i % 20 * 40, Y2 = 4030 + i / 20 * 40, Z = z++ }).ToList());
        var spots = Enumerable.Range(0, 300).Select(i => new Point(40 + i * 7 % 850, 1300 + i * 13 % 2600)).ToList(); foreach (var p in spots) c.HitForTest(p);
        var hover = Stopwatch.StartNew(); foreach (var p in spots) c.HitForTest(p); double each1 = hover.Elapsed.TotalMilliseconds / spots.Count;
        Console.WriteLine($"finding what is under the mouse {each1:0.00} ms"); Check(each1 < 2, "moving the mouse over a full page costs little");
        c.ScrollTo(0, 1300); await Task.Delay(1500);
        int frames = 0; EventHandler tick = (_, _) => { frames++; c.ScrollTo(0, 1300 + frames * 12 % 1500); };
        var sw = Stopwatch.StartNew(); CompositionTarget.Rendering += tick; await Task.Delay(2000); CompositionTarget.Rendering -= tick;
        double fps = frames / sw.Elapsed.TotalSeconds; Console.WriteLine($"adding 4000 strokes {add.ElapsedMilliseconds} ms; scrolling them {fps:0} frames per second");
        Check(fps > 30, "scrolling a full page is smooth");
        // Every kind of movement: the time between frames, and how evenly the page moves
        c.ZoomTo(1); c.ScrollTo(0, 1300);
        foreach (var kind in new[] { PaperKind.Blank, PaperKind.Lined, PaperKind.Grid, PaperKind.Dots })
        {
            c.SetPaper(new Paper(kind, 5 * Units.Mm));
            foreach (var (name, act) in new (string, Action<int>)[] {
                ("wheel", i => { if (i % 8 == 0) c.GlideBy(new(0, i < 60 ? 90 : -90)); }), ("touchpad", i => c.GlideBy(new(i < 60 ? 5 : -5, i < 60 ? 14 : -14), true)),
                ("zoom", i => { if (i % 8 == 0) c.ZoomBy(i < 60 ? 1.12 : 1 / 1.12, new(400, 300)); }) })
            {
                c.ZoomTo(1); c.ScrollTo(0, 1300); await Task.Delay(300);
                var gaps = new List<double>(); var last = TimeSpan.Zero; int i = 0; double biggest = 0, was = c.ViewOrigin.Y;
                EventHandler each = (_, e) =>
                {
                    var now = ((RenderingEventArgs)e).RenderingTime; if (now == last) return;
                    if (last != default) gaps.Add((now - last).TotalMilliseconds); last = now; act(i++);
                    biggest = Math.Max(biggest, Math.Abs(c.ViewOrigin.Y - was)); was = c.ViewOrigin.Y;
                };
                CompositionTarget.Rendering += each; await Task.Delay(1600); CompositionTarget.Rendering -= each; gaps.Sort();
                Console.WriteLine($"{kind,-6} {name,-9} {1000 / gaps.Average():0} fps, 95% of frames within {gaps[(int)(gaps.Count * .95)]:0} ms, slowest {gaps[^1]:0} ms, biggest step {biggest:0.0}");
                Check(1000 / gaps.Average() > 30, $"{kind} {name} is fluid");
            }
        }
        // Selected ink with a glow around it, diagonally, and everything selected
        foreach (int count in new[] { 500, 4400 })
        {
            c.ZoomTo(1); c.ScrollTo(0, 1300); var pick = Stopwatch.StartNew(); if (count == 500) c.SelectForTest(many.Take(500)); else c.SelectAll(); double chosen = pick.Elapsed.TotalMilliseconds; await Task.Delay(400); var gaps = new List<double>(); var last = TimeSpan.Zero; int i = 0;
            EventHandler each = (_, e) => { var now = ((RenderingEventArgs)e).RenderingTime; if (now == last) return; if (last != default) gaps.Add((now - last).TotalMilliseconds); last = now; c.GlideBy(new(i < 40 ? 8 : -8, i++ < 40 ? 11 : -11), true); };
            CompositionTarget.Rendering += each; await Task.Delay(1400); CompositionTarget.Rendering -= each; gaps.Sort();
            Console.WriteLine($"{count} selected in {chosen:0} ms, then diagonally {1000 / gaps.Average():0} fps, 95% of frames within {gaps[(int)(gaps.Count * .95)]:0} ms"); Check(1000 / gaps.Average() > 30, $"scrolling with {count} selected is fluid");
        }
        c.ClearSelection();
        var one = (StrokeItem)many[0]; var g = one.Ink.GetGeometry();
        static int Count(Geometry x) => PathGeometry.CreateFromGeometry(x).Figures.Sum(f => f.Segments.Sum(q => q switch { PolyLineSegment p => p.Points.Count, PolyBezierSegment p => p.Points.Count, _ => 1 }));
        var t = Stopwatch.StartNew(); Geometry o = g; for (int i = 0; i < 200; i++) o = ((StrokeItem)many[i]).Ink.GetGeometry().GetOutlinedPathGeometry(0.03, ToleranceType.Absolute);
        Console.WriteLine($"stroke outline: {Count(g)} points in {PathGeometry.CreateFromGeometry(g).Figures.Count} figures; simplified {Count(o)}, {t.ElapsedMilliseconds / 200.0:0.00} ms each");
    }

    private static void Save(Window w, string file)
    {
        var root = (FrameworkElement)w.Content; double k = 1.5;
        var b = new RenderTargetBitmap((int)(root.ActualWidth * k), (int)(root.ActualHeight * k), 96 * k, 96 * k, PixelFormats.Pbgra32);
        b.Render(root); File.WriteAllBytes(file, Pictures.ToPng(b));
    }
}
