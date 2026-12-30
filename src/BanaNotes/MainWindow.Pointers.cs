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
                Settings.Area.Draw(dc, new Rect(24, 12, wide * 0.62 - 24, tall - 40), Item.ParseColor(Paper().Color));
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
        var look = Settings.Area; Paper Paper() => Canvas.Page?.Paper ?? new Paper(); Color Back() => Item.ParseColor(Paper().Color);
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
            look.Draw(dc, area, Back());
            foreach (var s in things) if (AreaLook.Takes(look.Frame, area, s)) dc.DrawRectangle(look.Mark(), look.Line(), Rect.Inflate(s.Bounds, 2, 2));
        }
        // What it looks like once something is selected.
        void Done(DrawingContext dc, Size size)
        {
            var s = Wave(34, 26, wide - 76, 7);
            if (look.GlowNow) { var a = s.Ink.DrawingAttributes.Clone(); a.Color = look.GlowOn(Back()); a.Width += 6; a.Height += 6; s.Ink.Draw(dc, a); }
            s.Ink.Draw(dc); var r = Rect.Inflate(s.Bounds, 6, 6); look.DrawFrame(dc, r, Back()); foreach (var p in new[] { r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft }) look.DrawGrip(dc, p);
        }
        Border Framed(Action<DrawingContext, Size> draw, double height)
        {
            var sample = new PointerPicture(Paper, () => new DrawingGroup(), draw) { Height = height }; pictures.Add(sample);
            var frame = new Border { Child = sample, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7) }; frame.SetResourceReference(Border.BorderBrushProperty, "Line"); return frame;
        }

        PointerPicture Small(AreaLook l, bool grips = false) => new(Paper, () => new DrawingGroup(), (dc, _) =>
        {
            var r = new Rect(8.5, 7.5, 45, 25);
            if (grips) { l.DrawFrame(dc, r, Back()); foreach (var p in new[] { r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft }) l.DrawGrip(dc, p); } else l.Draw(dc, r, Back());
        }) { Width = 62, Height = 40 };
        void Style(AreaStyle s) => Set(() => { look.Style = s; look.Color = ""; look.Transparency = null; look.Fill = null; look.Rim = null; look.Corners = null; look.Grips = null; look.Glow = null; });
        UIElement Four(IEnumerable<Tile> tiles) { var g = Tiles(tiles); g.Rows = 0; g.Columns = 4; return g; }
        UIElement Rule(Take now, Action<Take> set) => Choices([("Touched", Take.Touched), ("Half inside", Take.Half), ("Fully inside", Take.Whole)], now, v => { set(v); Changed(); });
        ShowOptions(near, PointerTabs(near), Spaced(Framed(Example, tall)), Spaced(Framed(Done, 52)),
            Head("Look"), Four(Enum.GetValues<AreaStyle>().Select(k => (k, u: AreaLook.Styles[(int)k])).Select(x => MakeTile(x.u.Name, x.u.Tip, look.Style == x.k, Small(new AreaLook { Style = x.k }), () => Style(x.k)))),
            Head("Texture"), Four(AreaFills.Select(x => MakeTile(x.name, x.tip, look.FillNow == x.fill, Small(look.With(l => { l.Fill = x.fill; l.Transparency = Math.Min(look.Clear(), 85); })), () => Set(() => look.Fill = x.fill)))),
            Head("Transparency"), Number(AreaSteps, 1, "%", "Transparency of the area", look.Clear(), [0, 25, 50, 75, 90, 100], v => { look.Transparency = v; Changed(); }, "area"),
            Head("Rim"), Four(AreaRims.Select(x => MakeTile(x.name, x.tip, look.RimNow == x.rim, Small(look.With(l => l.Rim = x.rim)), () => Set(() => look.Rim = x.rim)))),
            Head("Corners"), Four(AreaCornerKinds.Select(x => MakeTile(x.name, x.tip, look.CornersNow == x.corners, Small(look.With(l => l.Corners = x.corners)), () => Set(() => look.Corners = x.corners)))),
            Head("Points for changing the size"), Four(AreaGripKinds.Select(x => MakeTile(x.name, x.tip, look.GripsNow == x.grips, Small(look.With(l => l.Grips = x.grips), true), () => Set(() => look.Grips = x.grips)))),
            Head("Glow around selected ink"), Choices([("Show", true), ("Hide", false)], look.GlowNow, v => Set(() => look.Glow = v)),
            Head("Colour"), Palette([Presets.Main, Presets.Bright], look.Color, c => { look.Color = c; Changed(); }, Settings.LastPointerColors, () => { look.Color = ""; Changed(); }, "Same as the look"),
            Head("The frame selects what is"), Rule(look.Frame, v => look.Frame = v),
            Head("The lasso selects what is"), Rule(look.Lasso, v => look.Lasso = v),
            Note("PDF pages always have to be completely inside, so you can select what you wrote on them."));
    }
    private static readonly (string name, AreaFill fill, string tip)[] AreaFills =
    [
        ("Plain", AreaFill.Plain, "One even colour"), ("Stripes", AreaFill.Stripes, "Slanted lines"), ("Dots", AreaFill.Dots, "Small dots"), ("Grid", AreaFill.Grid, "Small squares"),
        ("Hatch", AreaFill.Hatch, "Slanted lines that cross"), ("Checks", AreaFill.Checks, "Like a chessboard"), ("Waves", AreaFill.Waves, "Wavy lines"), ("None", AreaFill.None, "Only the rim")
    ];
    private static readonly (string name, AreaRim rim, string tip)[] AreaRims =
    [
        ("Classic", AreaRim.Classic, "A fine line while you draw it, dashes once something is selected"), ("Thin", AreaRim.Thin, "A fine line"), ("Thick", AreaRim.Thick, "A thick line"), ("Dashed", AreaRim.Dashed, "Dashes"),
        ("Dotted", AreaRim.Dotted, "Round dots"), ("Stitched", AreaRim.Stitched, "Long and short dashes"), ("Double", AreaRim.Double, "Two lines with white between them"), ("None", AreaRim.None, "No line")
    ];
    private static readonly (string name, AreaCorners corners, string tip)[] AreaCornerKinds =
        [("Square", AreaCorners.Square, "Straight corners"), ("Round", AreaCorners.Round, "Round corners"), ("Cut", AreaCorners.Cut, "Corners cut off"), ("Open", AreaCorners.Brackets, "A line only at the corners")];
    private static readonly (string name, AreaGrips grips, string tip)[] AreaGripKinds =
        [("Circles", AreaGrips.Round, "White circles"), ("Squares", AreaGrips.Square, "White squares, like OneNote"), ("Diamonds", AreaGrips.Diamond, "White diamonds"), ("Filled", AreaGrips.Filled, "In the colour of the rim")];
    private static readonly double[] AreaSteps = [.. Enumerable.Range(0, 21).Select(i => i * 5.0)];

    /// <summary>The arrow of Windows, for its picture in the menu.</summary>
    private static readonly Drawing WindowsArrow = MakeArrow();
    private static Drawing MakeArrow()
    {
        var d = new GeometryDrawing(Brushes.White, new Pen(Brushes.Black, 1) { LineJoin = PenLineJoin.Round }, Geometry.Parse("M0,0 V16.5 L4,12.8 L6.5,18.6 L9,17.5 L6.5,11.9 H12 Z")); d.Freeze(); return d;
    }
}
