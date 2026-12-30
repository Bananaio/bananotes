using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace BanaNotes;

/// <summary>
/// Pens on the toolbar, and the two bars people arrange themselves: their own tab and the bar in fullscreen.
/// A bar is a list of names: "pens" for all saved pens, "pen:ID" for one, "|" for a line, otherwise a tool from <see cref="Tools"/>.
/// </summary>
public partial class MainWindow
{
    private sealed record Entry(string Key, string Group, string Icon, string Name, string Tip, Action<UIElement> Run, Tool? Tool = null, bool Words = false);
    private Dictionary<string, Entry>? _entries;
    private Dictionary<string, Entry> Entries => _entries ??= new Entry[]
    {
        new("select", "Draw", "select", "Select", "Select and move (V)", b => UseTool(Tool.Select, b), Tool.Select),
        new("lasso", "Draw", "lasso", "Lasso", "Lasso: circle ink to select it (L)", b => UseTool(Tool.Lasso, b), Tool.Lasso),
        new("hand", "Draw", "hand", "Move the page", "Move around the page (H, or hold Space)", b => UseTool(Tool.Hand, b), Tool.Hand),
        new("text", "Draw", "text", "Text", "Type text (T). Click again for size and colour", b => UseTool(Tool.Text, b), Tool.Text),
        new("eraser", "Draw", "eraser", "Eraser", "Eraser (E). Click again for options", b => UseTool(Tool.Eraser, b), Tool.Eraser),
        new("shape", "Draw", "Line", "Lines and shapes", "Lines and shapes (S). Click again to choose", b => UseTool(Tool.Shape, b), Tool.Shape),
        new("area", "Draw", "area", "Copy area", "Drag a frame over part of a PDF or picture to copy just that (A)", b => UseTool(Tool.CopyArea, b), Tool.CopyArea, true),
        new("space", "Draw", "space", "Make room", "Drag down to make room, or up to close a gap (I)", b => UseTool(Tool.Space, b), Tool.Space, true),
        new("settings", "Draw", "settings", "Pen settings", "Pressure, pen button and mouse", PenSettings, null, true),
        new("undo", "Edit", "undo", "Undo", "Undo (Ctrl+Z)", _ => Undo_Click(null, null)),
        new("redo", "Edit", "redo", "Redo", "Redo (Ctrl+Y)", _ => Redo_Click(null, null)),
        new("paste", "Edit", "copy", "Paste", "Paste (Ctrl+V)", _ => Canvas.Paste(), null, true),
        new("pdf", "Insert", "pdf", "PDF", "Insert a PDF into this page", _ => InsertPdf_Click(this, new()), null, true),
        new("picture", "Insert", "picture", "Picture", "Insert a picture", _ => InsertPicture_Click(this, new()), null, true),
        new("newpage", "Insert", "plus", "New page", "New page (Ctrl+N)", _ => NewPage(), null, true),
        new("look", "View", "palette", "Appearance", "Colours, spacing and layout of the app", LookOptions, null, true),
        new("penlook", "View", "pen", "Pen style", "How pens and highlighters look in the toolbar", PenLookOptions, null, true),
        new("pointer", "View", "pointer", "Pointer", "The shape that follows your pen or mouse", PointerOptions, null, true),
        new("paper", "View", "paper", "Paper", "Lines, squares, sizes and colours for this page", PaperOptions, null, true),
        new("notebooks", "View", "sidebar", "Notebooks", "Show or hide notebooks (F9)", _ => ToggleSidebar(), null, true),
        new("full", "View", "full", "Fullscreen", "Fullscreen (F11)", _ => SetFull(!_full), null, true),
        new("zoomout", "View", "minus", "Zoom out", "Zoom out (Ctrl+-)", _ => Canvas.ZoomBy(1 / 1.2)),
        new("zoomin", "View", "plus", "Zoom in", "Zoom in (Ctrl++)", _ => Canvas.ZoomBy(1.2)),
        new("fit", "View", "fit", "Fit the width", "Fit the page to the window", _ => Canvas.GlideFit()),
        new("export", "File", "export", "Export", "Export as PDF or picture", _ => OpenFile("Export"), null, true),
        new("print", "File", "print", "Print", "Print (Ctrl+P)", _ => OpenFile("Print"), null, true),
        new("backup", "File", "box", "Backup", "Save all notes into one file", _ => OpenFile("Backup"), null, true),
    }.ToDictionary(e => e.Key);

    // ---- using tools and pens ----------------------------------------------------------------

    /// <summary>Chooses a tool. Choosing it again opens its options next to the button.</summary>
    private void UseTool(Tool t, UIElement near)
    {
        if (Canvas.Tool != t) Canvas.Tool = t;
        else if (t == Tool.Text) TextOptions(near); else if (t == Tool.Eraser) EraserOptions(near); else if (t == Tool.Shape) ShapeOptions(near);
        Canvas.ReturnFocus();
    }

    private PenPreset? CurrentPen => Canvas.Tool == Tool.Pen ? Settings.Pens.ElementAtOrDefault(Math.Clamp(Settings.Pen, 0, Settings.Pens.Count - 1)) : null;
    private List<PenPreset> DrawPens => Settings.Pens.Where(p => !p.OnlyMine).ToList();

    private void PickPen(PenPreset? p)
    {
        if (p == null || !Settings.Pens.Contains(p)) return;
        Settings.Pen = Settings.Pens.IndexOf(p); Canvas.Tool = Tool.Pen;
    }

    private IEnumerable<PenButtonControl> PenButtons => new Panel[] { Pens, MyTools, FullStrip }.SelectMany(b => b.Children.OfType<PenButtonControl>());
    private IEnumerable<(IconButton button, Entry entry)> OwnButtons => new Panel[] { MyTools, FullStrip }.SelectMany(b => b.Children.OfType<IconButton>())
        .Where(b => b.Tag is Entry).Select(b => (b, (Entry)b.Tag));

    private static string Named(PenPreset p) => $"{(p.Highlighter ? "Highlighter" : "Pen")}, {Presets.Name(p.Color).ToLowerInvariant()}, {p.Width / Units.Mm:0.##} mm";

    private PenButtonControl MakePen(PenPreset p)
    {
        var b = new PenButtonControl { Tag = p, InkBrush = NoteCanvas.Frozen(p.Color), Highlighter = p.Highlighter, ToolTip = "Click again for colour and thickness, right-click for more" };
        System.Windows.Automation.AutomationProperties.SetName(b, Named(p));
        b.Click += (_, _) => { bool again = CurrentPen == p; PickPen(p); if (again) PenOptions(p, b); };
        return b;
    }

    // ---- building the bars ---------------------------------------------------------------------

    /// <summary>Shows the pens and both own bars again after something was added, moved or removed.</summary>
    private void BuildBars()
    {
        Pens.Children.Clear();
        foreach (var p in DrawPens)
        {
            var b = MakePen(p); Pens.Children.Add(b);
            b.ContextMenuOpening += (_, e) => { e.Handled = true; DrawPenMenu(p); };
        }
        var add = new IconButton { Icon = "plus", ToolTip = "Add a pen or highlighter", VerticalAlignment = VerticalAlignment.Center };
        add.SetResourceReference(MinWidthProperty, "ControlSmall"); add.SetResourceReference(HeightProperty, "ControlSmall");
        add.Click += (_, _) => ShowMenu(NewPenItems());
        Pens.Children.Add(add);
        BuildBar(MyTools, Settings.MyBar); BuildBar(FullStrip, Settings.FullBar);
        FitToWidth(); ShowTool(); ShowUndo();
    }

    private void BuildBar(Panel panel, List<string> bar)
    {
        panel.Children.Clear();
        void Put(FrameworkElement b, string key) { b.ContextMenuOpening += (_, e) => { e.Handled = true; EntryMenu(bar, key, b); }; panel.Children.Add(b); }
        foreach (var key in bar)
        {
            if (key == "pens") foreach (var p in DrawPens) Put(MakePen(p), PenKey(p));
            else if (PenOf(key) is { } pen) Put(MakePen(pen), key);
            else if (key == "|")
            {
                var line = new Border { Width = 1 }; line.SetResourceReference(Border.BackgroundProperty, "Line"); line.SetResourceReference(HeightProperty, "Glyph");
                var around = new Border { Background = Brushes.Transparent, Child = line }; around.SetResourceReference(Border.PaddingProperty, "Divider"); Put(around, key);
            }
            else if (Entries.TryGetValue(key, out var entry))
            {
                var b = new IconButton { Icon = entry.Icon, ToolTip = entry.Tip, Tag = entry }; System.Windows.Automation.AutomationProperties.SetName(b, entry.Name);
                b.Click += (_, _) => entry.Run(b); Put(b, key);
            }
        }
        if (bar != Settings.MyBar) return;
        var add = new IconButton { Icon = "plus", Label = bar.Count == 0 ? "Add your first pen or tool" : "", ToolTip = "Add something to this toolbar. Right-click anything here to move or remove it" };
        add.Click += (_, _) => ShowMenu(AddItems(bar)); panel.Children.Add(add);
    }

    private static string PenKey(PenPreset p) => "pen:" + p.Id.ToString("N");
    private PenPreset? PenOf(string key) => key.StartsWith("pen:") ? Settings.Pens.Find(p => PenKey(p) == key) : null;

    private void Bar_Menu(object sender, ContextMenuEventArgs e)
    {
        if (e.Handled) return;
        e.Handled = true; ShowMenu(AddItems(sender == MyTools ? Settings.MyBar : Settings.FullBar));
    }

    private void Changed() { BuildBars(); SaveList(); }

    // ---- menus -----------------------------------------------------------------------------------

    private static MenuItem Pick(string text, Action? run, object? icon = null, bool enabled = true, params IEnumerable<object> inside)
    {
        var i = new MenuItem { Header = text, Icon = icon, IsEnabled = enabled };
        if (run != null) i.Click += (_, _) => run();
        foreach (var x in inside) i.Items.Add(x);
        return i;
    }
    private static object Swatch(PenPreset p) => new Rectangle { Width = 14, Height = p.Highlighter ? 14 : 6, RadiusX = 3, RadiusY = 3, Fill = NoteCanvas.Frozen(p.Color), Stroke = Brushes.Gray, StrokeThickness = 0.6 };
    private static object Sign(string icon)
    {
        var path = new Path { Data = Icons.Get(icon), StrokeThickness = 1.8, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        path.SetResourceReference(Shape.StrokeProperty, "Ink");
        return new Viewbox { Width = 16, Height = 16, Child = new Canvas { Width = 24, Height = 24, Children = { path } } };
    }

    private void ShowMenu(IEnumerable<object> items)
    {
        Options.IsOpen = false;
        _menu = new PageMenu(Canvas.MenuClosed) { PlacementTarget = this, Placement = PlacementMode.MousePoint };
        foreach (var i in items) _menu.Items.Add(i);
        _menu.IsOpen = true;
    }

    private void DrawPenMenu(PenPreset p)
    {
        var all = DrawPens; int at = all.IndexOf(p);
        ShowMenu([
            Pick("Colour and thickness…", () => OpenPen(p, Pens), Sign("palette")),
            Pick("Move left", () => Swap(p, all[at - 1]), Sign("back"), at > 0), Pick("Move right", () => Swap(p, all[at + 1]), null, at < all.Count - 1),
            Pick("Duplicate", () => Duplicate(p, null), Sign("duplicate")), Pick("Remove from the toolbar", () => RemovePen(p), Sign("trash"), Settings.Pens.Count > 1),
            new Separator(), .. NewPenItems()]);
    }

    private IEnumerable<object> NewPenItems()
    {
        yield return Pick("New pen", () => NewPen(false, null), Sign("plus")); yield return Pick("New highlighter", () => NewPen(true, null), Sign("plus"));
        if (Settings.OldPens.Count > 0)
            yield return Pick("Bring back a removed pen", null, Sign("undo"), true, Settings.OldPens.Select(p => (object)Pick(Named(p), () => { Settings.OldPens.Remove(p); AddPen(p, null); }, Swatch(p))));
    }

    /// <summary>Everything that can be added to an own bar.</summary>
    private IEnumerable<object> AddItems(List<string> bar, int after = -1)
    {
        void Add(string key) { bar.Insert(After(bar, after), key); Changed(); }
        bool all = bar.Contains("pens");
        yield return Pick("New pen", () => NewPen(false, bar, after), Sign("plus")); yield return Pick("New highlighter", () => NewPen(true, bar, after), Sign("plus"));
        var free = Settings.Pens.Where(p => !bar.Contains(PenKey(p)) && !(all && !p.OnlyMine)).ToList();
        yield return Pick("Saved pen", null, null, free.Count > 0 || !all, [
            .. all ? [] : new object[] { Pick("All pens from Draw", () => { bar.RemoveAll(k => PenOf(k) is { OnlyMine: false }); Add("pens"); }), new Separator() },
            .. free.Select(p => Pick(Named(p), () => Add(PenKey(p)), Swatch(p)))]);
        yield return new Separator();
        foreach (var g in Entries.Values.GroupBy(e => e.Group))
            yield return Pick(g.Key, null, null, true, g.Select(e => (object)Pick(e.Name, () => Add(e.Key), Sign(e.Icon), !bar.Contains(e.Key))));
        yield return Pick("Dividing line", () => Add("|"));
        yield return new Separator();
        if (bar == Settings.MyBar) yield return Pick("Rename this toolbar…", RenameMine);
        else yield return Pick("Back to pens and eraser", () => { bar.Clear(); bar.AddRange(new Settings().FullBar); DropUnused(); Changed(); });
        if (bar.Count > 0 && bar == Settings.MyBar) yield return Pick("Empty this toolbar", () => { bar.Clear(); DropUnused(); Changed(); Say("Toolbar emptied. Your saved pens on Draw are still there."); }, Sign("trash"));
    }

    private void EntryMenu(List<string> bar, string key, FrameworkElement near)
    {
        // The menu may have been opened on one pen of "all pens", which has no place of its own yet.
        var panel = bar == Settings.MyBar ? MyTools : FullStrip; int place = panel.Children.IndexOf(near), last = panel.Children.OfType<FrameworkElement>().Count(x => x is not IconButton { Tag: null }) - 1;
        void Move(int by) { ExpandAll(bar); if (place + by < 0 || place + by >= bar.Count) return; (bar[place], bar[place + by]) = (bar[place + by], bar[place]); Changed(); }
        void Remove() { ExpandAll(bar); bar.RemoveAt(place); DropUnused(); Changed(); }
        var items = new List<object>();
        if (PenOf(key) is { } p) { items.Add(Pick("Colour and thickness…", () => PenOptions(p, near), Sign("palette"))); items.Add(Pick("Duplicate", () => Duplicate(p, bar, place), Sign("duplicate"))); }
        items.Add(Pick("Move left", () => Move(-1), Sign("back"), place > 0)); items.Add(Pick("Move right", () => Move(1), null, place < last));
        items.Add(Pick("Remove from this toolbar", Remove, Sign("trash")));
        items.Add(new Separator()); items.Add(Pick("Add", null, Sign("plus"), true, AddItems(bar, place)));
        ShowMenu(items);
    }

    /// <summary>Replaces "all pens" by the single pens, so one of them can be moved or removed. Names without a tool go too, so places match the buttons.</summary>
    private void ExpandAll(List<string> bar)
    {
        var flat = bar.SelectMany(k => k == "pens" ? DrawPens.Select(PenKey) : [k]).Where(k => k == "|" || PenOf(k) != null || Entries.ContainsKey(k)).ToList();
        bar.Clear(); bar.AddRange(flat);
    }
    /// <summary>Where to insert something so it follows the given button. "All pens" stay together.</summary>
    private int After(List<string> bar, int place)
    {
        if (place < 0) return bar.Count;
        for (int i = 0, seen = 0; i < bar.Count; i++)
        {
            seen += bar[i] == "pens" ? DrawPens.Count : bar[i] == "|" || PenOf(bar[i]) != null || Entries.ContainsKey(bar[i]) ? 1 : 0;
            if (place < seen) return i + 1;
        }
        return bar.Count;
    }

    private void RenameMine() { if (Ask.For(this, "Name of your toolbar", Settings.MyName) is { } n && n.Trim() != "") { Settings.MyName = n.Trim(); MyTab.Label = Settings.MyName; SaveList(); } }
    private void MyTab_Menu(object sender, ContextMenuEventArgs e) { e.Handled = true; ShowTab("My"); ShowMenu(AddItems(Settings.MyBar)); }

    // ---- adding and removing pens ------------------------------------------------------------------

    private void NewPen(bool highlighter, List<string>? bar, int after = -1)
    {
        var like = Settings.Pens.FindLast(p => p.Highlighter == highlighter);
        // A colour that isn't on the bar yet, so the new pen can be told apart.
        var color = (highlighter ? Presets.Bright : Presets.Main.Skip(Presets.Columns).Take(Presets.Columns)).FirstOrDefault(c => !Settings.Pens.Any(p => p.Color == c)) ?? "#1B1B1B";
        AddPen(new PenPreset { Color = color, Width = like?.Width ?? (highlighter ? 18 : 2.2), Highlighter = highlighter, Pressure = !highlighter && (like?.Pressure ?? true) }, bar, after);
    }

    private void Duplicate(PenPreset p, List<string>? bar, int after = -1) => AddPen(new PenPreset { Color = p.Color, Width = p.Width, Highlighter = p.Highlighter, Pressure = p.Pressure }, bar, after, p);

    /// <summary>Adds a pen to Draw, or only to an own bar, chooses it and shows its options.</summary>
    private void AddPen(PenPreset p, List<string>? bar, int after = -1, PenPreset? next = null)
    {
        p.OnlyMine = bar != null;
        int at = next == null ? -1 : Settings.Pens.IndexOf(next); Keep(() => Settings.Pens.Insert(at < 0 ? Settings.Pens.Count : at + 1, p));
        bar?.Insert(After(bar, after), PenKey(p));
        Changed(); PickPen(p);
        OpenPen(p, bar == null ? Pens : bar == Settings.MyBar ? MyTools : FullStrip);
    }

    private void OpenPen(PenPreset p, Panel on) => Dispatcher.BeginInvoke(() =>
    { if (on.Children.OfType<PenButtonControl>().FirstOrDefault(b => b.Tag == p) is { IsVisible: true } b) PenOptions(p, b); }, DispatcherPriority.Loaded);

    private void Swap(PenPreset a, PenPreset b) { Keep(() => { int i = Settings.Pens.IndexOf(a), k = Settings.Pens.IndexOf(b); (Settings.Pens[i], Settings.Pens[k]) = (b, a); }); Changed(); }

    /// <summary>Takes a pen off Draw. It stays if an own bar still shows it.</summary>
    private void RemovePen(PenPreset p)
    {
        if (Settings.Pens.Count < 2) { Say("One pen has to stay."); return; }
        Options.IsOpen = false; p.OnlyMine = true; DropUnused(); Changed();
        Say("Pen removed. The plus next to the pens can bring it back.");
    }

    /// <summary>Pens that no bar shows any more move to the removed ones.</summary>
    private void DropUnused()
    {
        foreach (var p in Settings.Pens.Where(p => p.OnlyMine && !Settings.MyBar.Contains(PenKey(p)) && !Settings.FullBar.Contains(PenKey(p))).ToList())
        {
            // There is always at least one pen, so the last one goes back to Draw.
            if (Settings.Pens.Count == 1) { p.OnlyMine = false; break; }
            Keep(() => Settings.Pens.Remove(p)); p.OnlyMine = false;
            Settings.OldPens.Insert(0, p); if (Settings.OldPens.Count > 10) Settings.OldPens.RemoveAt(10);
        }
    }

    /// <summary>Changes the list of pens while the chosen one stays chosen.</summary>
    private void Keep(Action change)
    {
        var now = Settings.Pens.ElementAtOrDefault(Settings.Pen); int was = Settings.Pen; change();
        int at = now == null ? -1 : Settings.Pens.IndexOf(now);
        Settings.Pen = at >= 0 ? at : Math.Clamp(was, 0, Settings.Pens.Count - 1);
        if (at < 0 && Canvas.Tool == Tool.Pen) Canvas.Tool = Tool.Pen; // Shows the pen that took its place.
    }

    // ---- last used colours and sizes ------------------------------------------------------------------

    internal const int Remembered = 10;
    private static void Remember<T>(List<T> list, T value, Func<T, T, bool> same, int most = Remembered)
    {
        list.RemoveAll(x => same(x, value)); list.Insert(0, value);
        if (list.Count > most) list.RemoveRange(most, list.Count - most);
    }
    private static bool SameColor(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    // For the panel that is open, and for the one being put together.
    private Action? _sizeChosen, _sizeNext;
    /// <summary>Stepping through sizes passes many on the way, so only the one that is left when the panel closes counts.</summary>
    private void KeepSizes() { var run = _sizeChosen; _sizeChosen = null; run?.Invoke(); }
}
