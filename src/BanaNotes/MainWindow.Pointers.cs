using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace BanaNotes;

/// <summary>The menus for how pens and pointers look.</summary>
public partial class MainWindow
{
    private static UniformGrid Tiles(IEnumerable<Tile> tiles)
    {
        var g = new UniformGrid { Rows = 1, Margin = new Thickness(-3, 0, 3, 0) };
        foreach (var t in tiles) g.Children.Add(t);
        return g;
    }
    private static Tile MakeTile(string name, string tip, bool on, UIElement picture, Action pick)
    {
        var t = new Tile { Label = name, ToolTip = tip, On = on, Content = picture, MinWidth = 20 };
        t.Click += (_, _) => pick(); return t;
    }

    // ---- pens in the toolbar ------------------------------------------------------------------

    private static readonly (string name, PenStyle style, string tip)[] PenStyles =
    [
        ("Full colour", PenStyle.Full, "The whole pen in its colour"), ("Outline", PenStyle.Outline, "Only a line, with a coloured tip"),
        ("Dots", PenStyle.Dot, "Only the colour: round for pens, long for highlighters"), ("Classic", PenStyle.Classic, "White pens with a coloured band")
    ];

    private void PenLook_Click(object sender, RoutedEventArgs e) => PenLookOptions((UIElement)sender);
    private void PenLookOptions(UIElement near)
    {
        void Set(Action change) => Relook(change, () => PenLookOptions(near));
        PenPicture One(PenPreset p, PenStyle style, Rim rim, bool on)
        {
            var x = new PenPicture { Ink = NoteCanvas.Frozen(p.Color), Highlighter = p.Highlighter, Kind = style, Rim = rim, Width = 25, Height = 40, Top = 5 };
            x.SetResourceReference(PenPicture.BackProperty, on ? "Accent" : "Bar"); return x;
        }
        var pen = DrawPens.Find(p => !p.Highlighter) ?? new PenPreset(); var marker = DrawPens.Find(p => p.Highlighter) ?? new PenPreset { Color = "#FFD400", Highlighter = true };
        UIElement Two(PenStyle style, Rim rim, bool on) => new StackPanel { Orientation = Orientation.Horizontal, Children = { One(pen, style, rim, on), One(marker, style, rim, on) } };

        // The pens are on another tab, so the own ones are shown here as they will look.
        var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var p in DrawPens.Take(12))
        {
            var b = new PenButtonControl { InkBrush = NoteCanvas.Frozen(p.Color), Highlighter = p.Highlighter, On = p == Settings.Pens.ElementAtOrDefault(Settings.Pen), IsHitTestVisible = false, Focusable = false };
            System.Windows.Automation.AutomationProperties.SetName(b, Named(p)); row.Children.Add(b);
        }
        var style = Settings.PenStyle; var rim = Settings.PenRim ?? PenPicture.Usual(style);
        ShowOptions(near, row,
            Head("Style"), Tiles(PenStyles.Select(s => MakeTile(s.name, s.tip, s.style == style, Two(s.style, Settings.PenRim ?? PenPicture.Usual(s.style), s.style == style), () => Set(() => Settings.PenStyle = s.style)))),
            Head("Rim"), Tiles(Rims.All.Select(r => MakeTile(r.name, r.tip, r.rim == rim, One(pen, style, r.rim, r.rim == rim), () => Set(() => Settings.PenRim = r.rim)))),
            Head("Size"), Choices([("Small", 0.85), ("Normal", 1.0), ("Large", 1.25)], Settings.PenSize, v => Set(() => Settings.PenSize = v)),
            Note("A pen that would disappear into the toolbar always keeps a fine line around it."));
    }

    // ---- pointers over the page ------------------------------------------------------------------

    private static readonly (string name, PointerShape shape, string tip)[]
        DrawShapes = [("Dot", PointerShape.Dot, "A simple dot"), ("Ring", PointerShape.Ring, "A ring you can look through"), ("Cross", PointerShape.Cross, "Thin lines that cross at the point"),
            ("Target", PointerShape.Target, "The ink in its real thickness, with a ring around it until you write"), ("Rhombus", PointerShape.Rhombus, "The small diamond that OneNote and Windows show for a pen")],
        SelectShapes = [("Windows", PointerShape.Windows, "The normal arrow of Windows"), ("Arrow", PointerShape.Arrow, "A simple arrow"), ("Dot", PointerShape.Dot, "A simple dot"),
            ("Ring", PointerShape.Ring, "A ring you can look through"), ("Cross", PointerShape.Cross, "Thin lines that cross at the point")];

    private enum PointerTab { Drawing, Selecting, Area }
    private PointerTab _pointerTab;
    private UIElement PointerTabs(UIElement near) => Choices([("When drawing", PointerTab.Drawing), ("When selecting", PointerTab.Selecting), ("Selection area", PointerTab.Area)], _pointerTab, v => { _pointerTab = v; PointerOptions(near); });
    private void Pointer_Click(object sender, RoutedEventArgs e) => PointerOptions((UIElement)sender);
    private void PointerOptions(UIElement near)
    {
        if (_pointerTab == PointerTab.Area) { AreaOptions(near); return; }
        bool drawing = _pointerTab == PointerTab.Drawing; var look = drawing ? Settings.DrawPointer : Settings.SelectPointer;
        Paper Paper() => Canvas.Page?.Paper ?? new Paper();
        var pen = CurrentPen ?? Settings.Pens[Math.Clamp(Settings.Pen, 0, Settings.Pens.Count - 1)];
        Drawing Draw(PointerLook l) => drawing ? Pointers.ForDrawing(l, pen, 1, Paper()) : l.Shape == PointerShape.Windows ? WindowsArrow : Pointers.ForSelecting(l, Paper());

        var pictures = new List<UIElement>();
        void Changed() { foreach (var p in pictures) p.InvalidateVisual(); Canvas.PointerChanged(); }
        void Set(Action change) { change(); SaveList(); Canvas.PointerChanged(); PointerOptions(near); }
        PointerPicture Small(Func<PointerLook> l) { var p = new PointerPicture(Paper, () => Draw(l())) { Width = 46, Height = 40 }; pictures.Add(p); return p; }

        const double tall = 72; double wide = Look.Size(330, 290, 256);
        void Behind(DrawingContext dc, Size size)
        {
            if (drawing)
            {
                var pts = new List<float>(); for (int k = 0; k <= 50; k++) pts.AddRange([(float)(24 + (wide * 0.62 - 24) * k / 50), (float)(tall / 2 + Math.Sin(k / 50.0 * Math.PI * 3) * 14), 0.5f]);
                var s = new StrokeItem { Points = [.. pts], Color = pen.Color, Width = pen.Width, Highlighter = pen.Highlighter, Pressure = pen.Pressure };
                dc.PushOpacity(pen.Highlighter ? NoteCanvas.HighlighterOpacity : 1); s.Ink.Draw(dc); dc.Pop();
            }
            else
            {
                dc.DrawRectangle(Settings.Area.Fill(), Settings.Area.Line(), new Rect(24, 12, wide * 0.62 - 24, tall - 40));
            }
        }
        var sample = new PointerPicture(Paper, () => Draw(look), Behind) { Height = tall, At = drawing ? new(wide * 0.62, tall / 2) : new(wide * 0.62, tall - 28) };
        pictures.Add(sample);
        var frame = new Border { Child = sample, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7) }; frame.SetResourceReference(Border.BorderBrushProperty, "Line");

        var parts = new List<UIElement>
        {
            PointerTabs(near), Spaced(frame), Head("Shape"),
            Tiles((drawing ? DrawShapes : SelectShapes).Select(s => MakeTile(s.name, s.tip, s.shape == look.Shape, Small(() => look.With(s.shape)), () => Set(() => look.Shape = s.shape))))
        };
        if (drawing)
        {
            parts.Add(Head("While you write with the pen"));
            parts.Add(Choices([("Hide it", true), ("Keep showing it", false)], look.HideWhileWriting, v => { look.HideWhileWriting = v; SaveList(); }));
        }
        if (look.Shape == PointerShape.Windows) parts.Add(Note("Windows draws this one. You can change its size and colour in the Windows settings, or choose another shape here."));
        else
        {
            parts.Add(Head("Rim"));
            parts.Add(Tiles(Rims.All.Select(r => MakeTile(r.name, r.tip, r.rim == (look.Rim ?? Rim.None), Small(() => look.With(look.Shape, r.rim)), () => Set(() => look.Rim = r.rim)))));
            parts.Add(Head("Size"));
            if (drawing) parts.Add(Choices([("Follows the pen", true), ("Own size", false)], look.InkSize, v => Set(() => look.InkSize = v)));
            if (!drawing || !look.InkSize)
            {
                var number = Number(Pointers.Sizes, 1, "px", "Pointer size", look.SizeOf(look.Shape), look.Shape is PointerShape.Dot or PointerShape.Rhombus ? [4, 6, 8, 10, 12, 16, 20] : [10, 14, 18, 24, 32, 40, 48],
                    v => { look.Sizes[look.Shape.ToString()] = v; Changed(); }, "pointer");
                parts.Add(drawing ? Spaced((FrameworkElement)number) : number);
            }
            parts.Add(Head(look.Shape == PointerShape.Target ? "Colour of the ring" : "Colour"));
            parts.Add(Palette([Presets.Main], look.Color, c => { look.Color = c; Changed(); }, Settings.LastPointerColors, () => { look.Color = ""; Changed(); }, drawing && look.Shape is not (PointerShape.Target or PointerShape.Rhombus) ? "Same as the ink" : "Automatic"));
        }
        if (!drawing) parts.Add(Note("Over text, edges and corners the pointer still changes, so you can see what a click will do."));
        ShowOptions(near, [.. parts]);
    }

    /// <summary>How the area for selecting looks, and what it selects.</summary>
    private void AreaOptions(UIElement near)
    {
        var look = Settings.Area; Paper Paper() => Canvas.Page?.Paper ?? new Paper();
        var pictures = new List<UIElement>();
        void Changed() { SaveList(); foreach (var p in pictures) p.InvalidateVisual(); }
        void Set(Action change) { change(); SaveList(); AreaOptions(near); }

        const double tall = 104; double wide = Look.Size(330, 290, 256);
        StrokeItem Wave(double x, double y, double length, double turns)
        {
            var pts = new List<float>(); for (int k = 0; k <= 60; k++) pts.AddRange([(float)(x + length * k / 60), (float)(y + Math.Sin(k / 60.0 * Math.PI * turns) * 8), 0.5f]);
            return new() { Points = [.. pts], Color = Paper().Ink, Width = 2 };
        }
        // Three things: one completely inside, one mostly and one that is only touched. So the picture also shows the rule.
        var area = new Rect(18, 14, wide * 0.60, tall - 28); var things = new[] { Wave(30, 32, wide * 0.32, 5), Wave(wide * 0.34, 54, wide * 0.42, 6), Wave(wide * 0.52, 76, wide * 0.36, 5) };
        void Example(DrawingContext dc, Size size)
        {
            foreach (var s in things) s.Ink.Draw(dc);
            dc.DrawRectangle(look.Fill(), look.Line(), area);
            foreach (var s in things) if (AreaLook.Takes(look.Frame, area, s)) dc.DrawRectangle(look.Mark(), look.Line(), Rect.Inflate(s.Bounds, 2, 2));
        }
        var sample = new PointerPicture(Paper, () => new DrawingGroup(), Example) { Height = tall }; pictures.Add(sample);
        var frame = new Border { Child = sample, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7) }; frame.SetResourceReference(Border.BorderBrushProperty, "Line");

        UIElement Small(AreaStyle style)
        {
            var l = new AreaLook { Style = style }; var ink = Wave(8, 22, 40, 4);
            return new PointerPicture(Paper, () => new DrawingGroup(), (dc, _) => { ink.Ink.Draw(dc); dc.DrawRectangle(l.Fill(), l.Line(), new Rect(16.5, 7.5, 44, 27)); }) { Width = 68, Height = 42 };
        }
        void Style(AreaStyle s) => Set(() => { look.Style = s; look.Color = ""; look.Transparency = null; });
        UIElement Rule(Take now, Action<Take> set) => Choices([("Touched", Take.Touched), ("Half inside", Take.Half), ("Fully inside", Take.Whole)], now, v => { set(v); Changed(); });
        ShowOptions(near, PointerTabs(near), Spaced(frame),
            Head("Look"), Tiles([MakeTile("OneNote", "A light grey veil with a grey line, like OneNote", look.Style == AreaStyle.OneNote, Small(AreaStyle.OneNote), () => Style(AreaStyle.OneNote)),
                MakeTile("Blue", "One colour for the line and the area", look.Style == AreaStyle.Blue, Small(AreaStyle.Blue), () => Style(AreaStyle.Blue))]),
            Head("Transparency"), Number(AreaSteps, 1, "%", "Transparency of the area", look.Clear(), [0, 25, 50, 75, 90, 100], v => { look.Transparency = v; Changed(); }, "area"),
            Head("The frame selects what is"), Rule(look.Frame, v => look.Frame = v),
            Head("The lasso selects what is"), Rule(look.Lasso, v => look.Lasso = v),
            Note("PDF pages always have to be completely inside, so you can select what you wrote on them."),
            Head("Colour"), Palette([Presets.Main], look.Color, c => { look.Color = c; Changed(); }, Settings.LastPointerColors, () => { look.Color = ""; Changed(); }, "Same as the look"));
    }
    private static readonly double[] AreaSteps = [.. Enumerable.Range(0, 21).Select(i => i * 5.0)];

    /// <summary>The arrow of Windows, for its picture in the menu.</summary>
    private static readonly Drawing WindowsArrow = MakeArrow();
    private static Drawing MakeArrow()
    {
        var d = new GeometryDrawing(Brushes.White, new Pen(Brushes.Black, 1) { LineJoin = PenLineJoin.Round }, Geometry.Parse("M0,0 V16.5 L4,12.8 L6.5,18.6 L9,17.5 L6.5,11.9 H12 Z")); d.Freeze(); return d;
    }
}
