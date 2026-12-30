using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace BanaNotes;

public partial class MainWindow : Window
{
    private readonly Library _library;
    private readonly Dictionary<Guid, PageDoc> _open = [];
    private readonly Dictionary<Guid, (Point origin, double zoom)> _views = [];
    private readonly HashSet<PageDoc> _unsaved = [];
    private readonly DispatcherTimer _saveTimer, _typeTimer, _toastTimer, _searchTimer;
    private Task _saving = Task.CompletedTask;
    private Section? _section;
    private PageRef? _current;
    private bool _filling;

    private Settings Settings => _library.Settings;

    // For the UI test.
    internal Library LibraryForTest => _library;
    internal Settings LibrarySettings => _library.Settings;
    internal ContextMenu? MenuForTest => _menu;
    internal void ApplyLookForTest() => ApplyLook();
    internal void OpenPageForTest(Section s, PageRef p) => OpenPage(s, p);
    internal async Task SavedForTest() { SaveNow(); await _saving; }
    internal void PreviewPen(int i) => PickPen(Settings.Pens[i]);

    public MainWindow(Library library)
    {
        _library = library; _sideOpen = Settings.Sidebar != SidebarStyle.Hidden;
        Look.Apply(Settings);
        InitializeComponent();
        Canvas.Attach(library); Canvas.OnTop = () => SideFloats ? [Side, SelectionBar, ZoomCard, Toast, FullBar] : [SelectionBar, ZoomCard, Toast, FullBar];
        PlaceWindow();
        SizeChanged += (_, _) => FitToWidth();
        _saveTimer = Timer(1000, () => SaveNow());
        // Text is saved while it is typed, not only when the text box is left.
        _typeTimer = Timer(3000, () => SaveNow());
        _toastTimer = Timer(3500, () => Toast.Visibility = Visibility.Collapsed);
        _searchTimer = Timer(200, RunSearch);

        Canvas.ViewChanged += ShowView;
        Canvas.ToolChanged += ShowTool;
        Canvas.SelectionChanged += ShowSelectionBar;
        Canvas.Notice += Say;
        Canvas.TitleEdited += RefreshPageNames;
        Canvas.Typed += () => { if (Canvas.Page is { } d) { _unsaved.Add(d); if (!_typeTimer.IsEnabled) _typeTimer.Start(); } };
        Canvas.MenuRequested += OpenPageMenu;
        Canvas.InteractionStarted += () => { Options.IsOpen = false; if (_menu != null) _menu.IsOpen = false; SideDone(); };
        // Closed itself is only raised after the fade, too late to know which click closed the panel.
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(Popup.IsOpenProperty, typeof(Popup)).AddValueChanged(Options, (_, _) =>
        {
            if (Options.IsOpen) return;
            Canvas.MenuClosed(); KeepSizes();
            if (OptionsBody.IsKeyboardFocusWithin) Canvas.ReturnFocus();
            SaveList();
        });
        PreviewKeyDown += OnKeys;
        PreviewKeyUp += (_, e) => { if (e.Key == Key.Space) Canvas.HoldSpace(false); };
        Deactivated += (_, _) => { Canvas.HoldSpace(false); SaveNow(); };
        Closing += OnClosing;
        SourceInitialized += (_, _) => { _ = new PenInput(Canvas, (HwndSource)PresentationSource.FromVisual(this)) { HoldMeansMove = HoldMeansMove }; Look.TitleBar(this, Settings.Theme); };

        MyTab.Label = Settings.MyName; MakeMovable(); BuildBars(); ShowTab("Draw");
        OpenFirstPage(); ApplyLook(); ClearOldSheets(); StartBackups(); ListenToAgents();
        Task.Run(() => { try { _library.IndexMissingPages(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } });
        Loaded += (_, _) => { Canvas.Focus(); if (Settings.PenSeen) Dispatcher.BeginInvoke(() => Canvas.OpenWet(), DispatcherPriority.ApplicationIdle); };
        Closed += (_, _) => { Canvas.CloseWet(); Canvas.CloseFingers(); };
    }

    private void PlaceWindow()
    {
        var area = SystemParameters.WorkArea;
        Width = Math.Min(1360, area.Width); Height = Math.Min(860, area.Height);
        Left = area.Left + (area.Width - Width) / 2; Top = area.Top + (area.Height - Height) / 2;
        if (Settings.Window is [var l, var t, var w, var h] && w >= MinWidth && h >= MinHeight)
        {
            // Only goes back to the old place if the title bar is still on a connected screen.
            var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (screens.Contains(new Point(l + 60, t + 12)) && screens.Contains(new Point(l + w - 60, t + 12))) { Left = l; Top = t; Width = w; Height = Math.Min(h, screens.Height); }
        }
        // Small or strongly scaled screens have no room to spare.
        if (Settings.Window == null ? area.Width < 1400 || area.Height < 800 : Settings.Maximized) WindowState = WindowState.Maximized;
    }

    /// <summary>Narrow windows get a slimmer sidebar and toolbar buttons without words.</summary>
    private void FitToWidth()
    {
        bool words = Settings.Labels && ActualWidth >= Look.Size(1180, 1020, 1160);
        foreach (var bar in AllBars)
        {
            void Words(bool on) { foreach (var b in bar.Panel.Children.OfType<IconButton>()) if (b.Tag is Entry { Words: true } e) b.Label = on ? e.Name : ""; }
            Words(words && bar.Words);
            // Words only where they don't push tools into a second row.
            if (words && bar.Words && ActualWidth > 0 && Room() is var room && Wide(bar.Panel) > room) Words(false);
        }
        LaySidebar();
    }

    private double Room()
    {
        static double W(FrameworkElement e) { e.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); return e.DesiredSize.Width; }
        return ActualWidth - 34 - (Settings.Spacing == Spacing.Small ? W(Tabs) + W(Corner) : 0);
    }
    private static double Wide(Panel p) { double all = 0; foreach (UIElement c in p.Children) { c.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); all += c.DesiredSize.Width; } return all; }

    private static DispatcherTimer Timer(int ms, Action tick)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { t.Stop(); tick(); };
        return t;
    }

    private void Say(string text)
    {
        ToastText.Text = text; Toast.Visibility = Visibility.Visible;
        _toastTimer.Stop(); _toastTimer.Start();
    }

    // ---- opening and saving -------------------------------------------------------

    private void OpenFirstPage()
    {
        if (_library.Locate(_library.Data.LastPage) is { } last) OpenPage(last.Item2, last.Item3);
        else OpenSection(_library.Data.Notebooks.SelectMany(n => n.Sections).FirstOrDefault());
    }

    private void OpenSection(Section? s)
    {
        if (s?.Pages.FirstOrDefault() is { } p) OpenPage(s, p);
        else { LeavePage(); _section = s; _current = null; Canvas.Show(null); ShowSidebar(); ShowUndo(); }
    }

    private void LeavePage()
    {
        Canvas.CommitText();
        if (_current != null) _views[_current.Id] = (Canvas.ViewOrigin, Canvas.Zoom);
        SaveNow();
    }

    /// <summary>Reads a page once everything is written, since it may have been changed a moment ago.</summary>
    private PageDoc? ReadPage(Guid id) { _saving.Wait(); return _library.OpenPage(id); }

    /// <summary>The page in memory, read first if needed. Null if it can't be read.</summary>
    private PageDoc? DocOf(PageRef p)
    {
        if (_open.TryGetValue(p.Id, out var known)) return known;
        if (ReadPage(p.Id) is not { } d) return null;
        // Recently used pages stay in memory, so undo still works after switching back.
        if (_open.Count > 12) foreach (var id in _open.Where(o => !_unsaved.Contains(o.Value) && o.Value != Canvas.Page).Select(o => o.Key).Take(4).ToList()) _open.Remove(id);
        d.Dirty += () => { _unsaved.Add(d); _saveTimer.Stop(); _saveTimer.Start(); ShowUndo(); };
        return _open[p.Id] = d;
    }

    private void OpenPage(Section s, PageRef p)
    {
        PageTree.Above(s.Pages, p).ForEach(x => x.Folded = false);
        if (_current?.Id == p.Id && Canvas.Page != null) { _section = s; ShowSidebar(); return; }
        LeavePage();
        if (DocOf(p) is not { } doc) { Say("This page can't be opened. Its file is missing or damaged."); ShowSidebar(); return; }
        _section = s; _current = p; _library.Data.LastPage = p.Id;
        Canvas.Show(doc);
        if (_views.TryGetValue(p.Id, out var v)) { Canvas.ZoomTo(v.zoom); Canvas.ScrollTo(v.origin.X, v.origin.Y); }
        ShowSidebar(); ShowUndo();
    }

    /// <summary>Saves changed pages in the background. Pages are written one after another, in order.</summary>
    private void SaveNow()
    {
        if (Canvas.IsBusy) { _saveTimer.Start(); return; }
        _saveTimer.Stop();
        foreach (var d in _unsaved.ToList())
        {
            _unsaved.Remove(d);
            var file = d.Snapshot(d == Canvas.Page ? Canvas.Typing : null);
            if (_library.Locate(d.Id) is { } l) l.Item3.Title = file.Title;
            _saving = _saving.ContinueWith(_ =>
            {
                try { _library.SavePage(file); }
                // Whatever the reason, changes that aren't on the disk must not be forgotten without a word.
                catch (Exception e)
                {
                    Dispatcher.BeginInvoke(() => { if (_library.Locate(d.Id) != null) _open.TryAdd(d.Id, d); _unsaved.Add(d); _saveTimer.Start(); Say("Saving failed; trying again. " + e.Message); });
                }
            }, TaskScheduler.Default);
        }
    }

    private void SaveList()
    {
        try { _library.Save(); _library.SaveSettings(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say("Saving failed. " + e.Message); }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // From here on nothing may be added that would no longer be saved.
        _agents?.Cancel(); _agents = null;
        // First of all, because Windows doesn't wait when it shuts down.
        Canvas.CancelGesture(); Canvas.EndCrop(false); LeavePage();
        _saving.Wait();
        if (WaitToClose()) { SaveList(); e.Cancel = true; ListenToAgents(); return; }
        Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
        var r = RestoreBounds;
        if (!r.IsEmpty) Settings.Window = [r.Left, r.Top, r.Width, r.Height];
        Settings.Maximized = (_full ? _stateBefore : WindowState) == WindowState.Maximized;
        DropSheets();
        SaveList();
        if (_unsaved.Count > 0 && MessageBox.Show(this, "Some changes could not be saved. Close anyway and lose them?", "BanaNotes",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) { e.Cancel = true; ListenToAgents(); }
    }

    internal void AfterError()
    {
        try { Canvas.CancelGesture(); SaveNow(); } catch (InvalidOperationException) { }
        Say("Something went wrong, and the last action may not have worked. Details are in error.log in the notes folder.");
    }

    // ---- sidebar --------------------------------------------------------------------

    /// <param name="stay">Keeps the list where it is scrolled to instead of showing the open page.</param>
    private void ShowSidebar(bool stay = false)
    {
        bool listFocused = Pages.IsKeyboardFocusWithin; UIElement? open = null;
        Notebooks.Children.Clear();
        foreach (var n in _library.Data.Notebooks)
        {
            var row = new DockPanel { Margin = new Thickness(0, Look.Size(10, 6, 2), 0, Look.Size(3, 2, 0)) };
            var add = new IconButton { Icon = "plus", ToolTip = $"New section in {n.Name}", Height = Look.Size(34, 28, 24), MinWidth = Look.Size(34, 28, 24), Focusable = true };
            add.Click += (_, _) => NewSection(n);
            DockPanel.SetDock(add, Dock.Right); row.Children.Add(add);
            row.Children.Add(new TextBlock { Text = n.Name, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 0, 0, 0), ToolTip = n.Name });
            row.Background = Brushes.Transparent;
            row.ContextMenu = Menu(("Rename…", () => { if (Ask.For(this, "Rename notebook", n.Name) is { } t) { n.Name = t; SaveList(); ShowSidebar(); } }),
                ("New section…", () => NewSection(n)), ("Move up", () => Shift(_library.Data.Notebooks, n, -1)), ("Move down", () => Shift(_library.Data.Notebooks, n, 1)),
                ("Delete notebook", () => { Forget(n.Sections.SelectMany(s => s.Pages)); _library.DeleteNotebook(n); AfterDelete(n.Sections.Contains(_section!), "Notebook"); }));
            Notebooks.Children.Add(row);
            foreach (var s in n.Sections) { var b = SectionButton(n, s); Notebooks.Children.Add(b); if (s == _section) open = b; }
        }
        PlacePages(open);
        _filling = true;
        Pages.ItemsSource = null; Pages.ItemsSource = RowsToShow();
        Pages.SelectedItem = _current;
        if (_current != null && !stay) Pages.ScrollIntoView(_current);
        _filling = false;
        // Rebuilding the list drops the keyboard focus that the arrow keys need.
        if (listFocused && _current != null) { UpdateLayout(); (Pages.ItemContainerGenerator.ContainerFromItem(_current) as UIElement)?.Focus(); }
        NewPageButton.IsEnabled = _section != null; ShowUndo();
        NoPage.Visibility = _current == null ? Visibility.Visible : Visibility.Collapsed;
        Title = _current == null ? "BanaNotes" : $"{(_current.Title == "" ? "Untitled page" : _current.Title)} – BanaNotes";
    }

    private Button SectionButton(Notebook n, Section s)
    {
        var b = new IconButton { Label = s.Name, On = s == _section && Settings.Sidebar != SidebarStyle.OneColumn, FontWeight = s == _section && Settings.Sidebar == SidebarStyle.OneColumn ? FontWeights.SemiBold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Stretch, Height = Look.Size(42, 34, 26), Tag = s, ToolTip = s.Name };
        // A coloured tab, like the dividers in a ring binder.
        var row = new Grid(); row.Children.Add(new Border { Width = 5, Height = Look.Size(24, 20, 16), CornerRadius = new CornerRadius(2.5), Background = NoteCanvas.Frozen(s.Color), HorizontalAlignment = HorizontalAlignment.Left });
        row.Children.Add(new TextBlock { Text = s.Name, Margin = new Thickness(14, 0, 0, 1), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        b.Template = (ControlTemplate)FindResource("SectionTemplate"); b.Content = row;
        b.Click += (_, _) => { if (_section != s) OpenSection(s); };
        b.ContextMenu = Menu(("Rename…", () => { if (Ask.For(this, "Rename section", s.Name) is { } t) { s.Name = t; SaveList(); ShowSidebar(); } }),
            ("Move up", () => Shift(n.Sections, s, -1)), ("Move down", () => Shift(n.Sections, s, 1)),
            ("Delete section", () => { Forget(s.Pages); _library.DeleteSection(n, s); AfterDelete(s == _section, "Section"); }));
        return b;
    }

    private void Shift<T>(List<T> list, T item, int by)
    {
        int i = list.IndexOf(item), to = i + by;
        if (to < 0 || to >= list.Count) return;
        list.RemoveAt(i); list.Insert(to, item); SaveList(); ShowSidebar();
    }

    /// <summary>Saves and forgets pages that are about to go to the bin.</summary>
    private void Forget(IEnumerable<PageRef> pages)
    {
        Canvas.CommitText(); SaveNow();
        foreach (var p in pages) _open.Remove(p.Id);
    }

    private void AfterDelete(bool wasOpen, string what)
    {
        if (wasOpen) { _current = null; Canvas.Show(null); OpenFirstPage(); }
        ShowSidebar(); Say($"{what} moved to the bin. You can restore it under File.");
    }

    private void NewNotebook_Click(object sender, RoutedEventArgs e)
    {
        if (Ask.For(this, "New notebook", "", "Name, for example a course or semester") is not { } name) return;
        var n = _library.AddNotebook(name); _library.AddPage(n.Sections[0]); OpenSection(n.Sections[0]);
    }

    private void NewSection(Notebook n)
    {
        if (Ask.For(this, $"New section in {n.Name}", "", "Name, for example a topic") is not { } name) return;
        var s = _library.AddSection(n, name); _library.AddPage(s); OpenSection(s);
    }

    private void NewPage_Click(object sender, RoutedEventArgs e) => NewPage();
    private void NewPage()
    {
        if (_section == null) return;
        OpenPage(_section, AddPageBelow(_current));
        Canvas.FocusTitle(); SideDone();
    }

    private void RefreshPageNames()
    {
        if (_current == null || Canvas.Page == null) return;
        _current.Title = Canvas.Page.Title;
        _filling = true; Pages.Items.Refresh(); Pages.SelectedItem = _current; _filling = false;
        Title = $"{(_current.Title == "" ? "Untitled page" : _current.Title)} – BanaNotes";
    }

    private void RenamePage(PageRef p)
    {
        if (Ask.For(this, "Rename page", p.Title) is not { } t) return;
        if (p == _current) { Canvas.Page!.SetTitle(t); Canvas.ShowTitle(); RefreshPageNames(); return; }
        if ((_open.GetValueOrDefault(p.Id) ?? ReadPage(p.Id)) is not { } doc) return;
        doc.SetTitle(t); p.Title = t; _unsaved.Add(doc); SaveNow(); SaveList(); ShowSidebar();
    }

    // ---- menus ------------------------------------------------------------------------

    private ContextMenu? _menu;
    private sealed class PageMenu : ContextMenu
    {
        private readonly Action _closing;
        public PageMenu(Action closing) { _closing = closing; SetResourceReference(StyleProperty, "Menu"); }
        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property == IsOpenProperty && e.NewValue is false) _closing();
        }
    }

    private ContextMenu Menu(params (string text, Action run)[] items)
    {
        var m = new PageMenu(Canvas.MenuClosed);
        foreach (var (text, run) in items) { var i = new MenuItem { Header = text }; i.Click += (_, _) => run(); m.Items.Add(i); }
        return m;
    }
    private void OpenMenu(params (string, Action)[] items) { _menu = Menu(items); _menu.PlacementTarget = this; _menu.Placement = PlacementMode.MousePoint; _menu.IsOpen = true; }

    private void OpenPageMenu()
    {
        var s = Canvas.Selected;
        var items = new List<(string, Action)>();
        if (Canvas.HasTextSelection) items.Add(("Copy text", Canvas.CopySelectedText));
        else if (s.Count > 0)
        {
            if (s is [MediaItem]) items.Add(("Crop", Canvas.StartCrop));
            items.Add(("Copy", Canvas.Copy)); items.Add(("Cut", Canvas.Cut)); items.Add(("Duplicate", Canvas.Duplicate));
            if (s.OfType<MediaItem>().Any(m => m.IsPdf)) items.Add(("Copy text from PDF", CopyPdfText));
            items.Add(("Bring to front", Canvas.BringToFront)); items.Add(("Send to back", Canvas.SendToBack));
            items.Add(("Delete", Canvas.DeleteSelection));
        }
        else { items.Add(("Paste", Canvas.Paste)); items.Add(("Select everything", Canvas.SelectAll)); }
        OpenMenu([.. items]);
    }

    private void CopyPdfText()
    {
        var t = Canvas.SelectedPdfText();
        if (t.Length == 0) Say("There is no text here. It may be a scanned page.");
        else if (Canvas.CopyText(t)) Say("Text copied.");
    }

    // ---- toolbar ----------------------------------------------------------------------

    private void ShowTool()
    {
        var pen = CurrentPen; foreach (var b in PenButtons) b.On = b.Tag == pen;
        foreach (var (b, e) in ToolButtons) { if (e.Tool != null) b.On = Canvas.Tool == e.Tool; if (e.Tool == Tool.Shape) b.Icon = Settings.Shape.ToString(); }
    }

    private void ShowUndo()
    {
        UndoButton.IsEnabled = Canvas.Page?.CanUndo == true; RedoButton.IsEnabled = Canvas.Page?.CanRedo == true;
        foreach (var (b, e) in ToolButtons) b.IsEnabled = e.Key switch { "undo" => UndoButton.IsEnabled, "redo" => RedoButton.IsEnabled, "pdf" or "picture" or "paper" or "paste" => Canvas.Page != null, "newpage" => _section != null, _ => true };
    }

    private void Undo_Click(object? s, RoutedEventArgs? e) { Canvas.CancelGesture(); Canvas.CommitText(); Canvas.EndCrop(false); Canvas.Page?.Undo(); ShowUndo(); }
    private void Redo_Click(object? s, RoutedEventArgs? e) { Canvas.CancelGesture(); Canvas.EndCrop(false); Canvas.Page?.Redo(); ShowUndo(); }

    private void InsertPdf_Click(object sender, RoutedEventArgs e) => Insert("PDF files|*.pdf");
    private void InsertPicture_Click(object sender, RoutedEventArgs e) => Insert("Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp;*.heic");
    private void Insert(string filter)
    {
        var d = new OpenFileDialog { Filter = filter, Multiselect = true };
        if (d.ShowDialog(this) == true) Canvas.InsertFiles(d.FileNames);
    }

    // ---- option panels ------------------------------------------------------------------

    private void ShowOptions(UIElement near, params UIElement[] content)
    {
        KeepSizes(); (_sizeChosen, _sizeNext) = (_sizeNext, null);
        OptionsBody.Children.Clear();
        foreach (var c in content) OptionsBody.Children.Add(c);
        OptionsBody.Width = Look.Size(330, 290, 256);
        OptionsScroll.MaxHeight = Math.Max(240, ActualHeight - 130);
        Options.PlacementTarget = near; Options.IsOpen = true;
    }

    private static TextBlock Head(string t, bool first = false) => new() { Text = t, Style = (Style)Application.Current.FindResource("Head"), Margin = new Thickness(0, first ? 0 : Look.Size(19, 14, 8), 0, Look.Size(8, 6, 3)) };

    private static UIElement Choices<T>(IEnumerable<(string label, T value)> options, T current, Action<T> pick)
    {
        var p = new WrapPanel();
        foreach (var (label, value) in options)
        {
            var b = new IconButton { Label = label, On = EqualityComparer<T>.Default.Equals(value, current), Height = Look.Size(39, 32, 27) };
            b.Click += (_, _) => { foreach (IconButton x in p.Children) x.On = x == b; pick(value); };
            p.Children.Add(b);
        }
        return p;
    }

    /// <summary>
    /// The last colours used, ready-made colours, and the pipette. <paramref name="last"/> is the list of last colours this belongs to.
    /// </summary>
    private UIElement Palette(IEnumerable<string[]> groups, string current, Action<string> choose, List<string> last, Action? automatic = null, string automaticName = "Automatic")
    {
        var all = new List<Button>(); var body = new StackPanel();
        void Mark(string? c) { foreach (var x in all) x.BorderThickness = new Thickness(string.Equals((string)x.Tag, c, StringComparison.OrdinalIgnoreCase) ? 2.5 : 0); }
        void Fill(Panel p, IEnumerable<string> colors, bool again)
        {
            foreach (var x in p.Children.OfType<Button>()) all.Remove(x);
            p.Children.Clear();
            foreach (var c in colors)
            {
                var b = Cell(Presets.Name(c), c);
                b.Click += (_, _) =>
                {
                    choose(c); Remember(last, c, SameColor);
                    // Colours in the row of last ones keep their place while it is open, so a second click hits the same colour.
                    if (!again) ShowLast();
                    Mark(c);
                };
                all.Add(b); p.Children.Add(b);
            }
        }
        UniformGrid Grid(double top) => new() { Columns = Presets.Columns, Margin = new Thickness(-3, top, -3, 0) };
        var lastRow = Grid(-4); var lastPart = new StackPanel { Children = { Head("Last used", true), lastRow }, Margin = new Thickness(0, 0, 0, Look.Size(12, 9, 6)) };
        void ShowLast() { Fill(lastRow, last.Take(Remembered), true); lastPart.Visibility = last.Count > 0 ? Visibility.Visible : Visibility.Collapsed; }
        ShowLast(); body.Children.Add(lastPart);
        double gap = 0;
        foreach (var g in groups) { var p = Grid(gap); Fill(p, g, false); body.Children.Add(p); gap = 6; }
        // A colour from an older note or version, so there is always one with a ring.
        if (current != "" && !all.Any(b => SameColor((string)b.Tag, current))) { var p = Grid(gap); Fill(p, [current], false); body.Children.Add(p); }
        Mark(automatic != null && current == "" ? null : current);

        var tools = new WrapPanel { Margin = new Thickness(-8, 6, 0, 0) };
        var pipette = new IconButton { Icon = "pipette", Label = "Pick from the page", ToolTip = "Take a colour from the page, a PDF or a picture", Height = Look.Size(40, 34, 28), Focusable = false };
        pipette.Click += (_, _) =>
        {
            Options.IsOpen = false;
            Canvas.StartPicking(c =>
            {
                choose(c); Remember(last, c, SameColor);
                SaveList(); Say("Colour taken. You can find it again under Last used.");
            });
        };
        tools.Children.Add(pipette);
        if (automatic != null)
        {
            var auto = new IconButton { Label = automaticName, ToolTip = "A colour that suits the page", Height = Look.Size(40, 34, 28), Focusable = false };
            auto.Click += (_, _) => { Mark(null); automatic(); };
            tools.Children.Add(auto);
        }
        body.Children.Add(tools);
        return body;
    }

    /// <summary>A number with minus and plus, and common sizes below it. Values are in units of <paramref name="unit"/>.</summary>
    private UIElement Number(double[] steps, double unit, string unitName, string name, double value, double[] common, Action<double> set, string kind)
    {
        var box = new NumberBox(steps, steps[0], steps[^1], unitName, name); box.Show(Math.Round(value / unit, 2));
        var chips = new UniformGrid { Rows = 1, Margin = new Thickness(-2, 5, -2, 0) };
        var body = new StackPanel { Children = { box, chips } };
        void Mark() { foreach (var p in body.Children.OfType<UniformGrid>()) foreach (var x in p.Children.OfType<IconButton>()) x.On = Math.Abs((double)x.Tag - box.Value) < 0.026; }
        void Chip(Panel to, double c)
        {
            var b = new IconButton { Label = c.ToString("0.##"), Tag = c, Height = Look.Size(36, 30, 25), MinWidth = 20, Focusable = false, ToolTip = $"{c:0.##} {unitName}" };
            b.Click += (_, _) => { box.Show(c); set(c * unit); Mark(); };
            to.Children.Add(b);
        }
        foreach (var c in common) Chip(chips, c);
        // Common sizes are always there, so only others are worth remembering.
        bool Same(double a, double b) => Math.Abs(a - b) < 0.026;
        if (!Settings.LastSizes.TryGetValue(kind, out var last)) Settings.LastSizes[kind] = last = [];
        if (last.Count > 0)
        {
            var row = new UniformGrid { Rows = 1, Columns = common.Length, Margin = new Thickness(-2, 0, -2, 0) };
            foreach (var c in last) Chip(row, c);
            body.Children.Add(new TextBlock { Text = "Last used", Style = (Style)FindResource("Head"), Margin = new Thickness(0, 6, 0, 2) }); body.Children.Add(row);
        }
        double start = box.Value;
        _sizeNext += () => { if (!Same(box.Value, start) && !common.Any(c => Same(c, box.Value))) Remember(last, box.Value, Same, common.Length); };
        box.Changed += v => { set(v * unit); Mark(); };
        Mark();
        return body;
    }

    private void PenOptions(PenPreset p, UIElement near)
    {
        var sample = new Border { Height = 54, Background = NoteCanvas.Frozen(Canvas.Page?.Paper.Color ?? "#FFFFFF"), CornerRadius = new CornerRadius(7), BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 12), ClipToBounds = true };
        var image = new Image { Stretch = Stretch.None }; sample.Child = image;
        void Draw()
        {
            // A wave that gets heavier, to show thickness and pressure together.
            var pts = new List<float>();
            for (int k = 0; k <= 60; k++) pts.AddRange([k * 3.2f, (float)(20 + Math.Sin(k / 7.0) * 9), 0.08f + 0.9f * k / 60]);
            var s = new StrokeItem { Points = [.. pts], Color = p.Color, Width = p.Width, Highlighter = p.Highlighter, Pressure = p.Pressure };
            var g = new DrawingGroup { Opacity = p.Highlighter ? NoteCanvas.HighlighterOpacity : 1 };
            using (var dc = g.Open()) s.Ink.Draw(dc);
            image.Source = new DrawingImage(g);
            foreach (var b in PenButtons) if (b.Tag == p) { b.InkBrush = NoteCanvas.Frozen(p.Color); System.Windows.Automation.AutomationProperties.SetName(b, Named(p)); }
        }
        Draw();
        var parts = new List<UIElement> { sample, Head("Thickness", true), p.Highlighter
                ? Number(Presets.BroadMm, Units.Mm, "mm", "Thickness", p.Width, [2, 3, 4, 5, 6, 8, 10], v => { p.Width = v; Draw(); }, "highlighter")
                : Number(Presets.PenMm, Units.Mm, "mm", "Thickness", p.Width, [0.2, 0.3, 0.5, 0.7, 1, 1.4, 2], v => { p.Width = v; Draw(); }, "pen"),
            Head("Colour"), Palette(p.Highlighter ? [Presets.Bright, Presets.Main] : [Presets.Main], p.Color, c => { p.Color = c; Draw(); }, Settings.LastColors) };
        if (!p.Highlighter)
        {
            var check = new CheckBox { Content = "Thicker when pressed harder", IsChecked = p.Pressure, Margin = new Thickness(0, 14, 0, 0) };
            check.Click += (_, _) => { p.Pressure = check.IsChecked == true; Draw(); };
            parts.Add(check);
        }
        if (!p.OnlyMine)
        {
            var row = new WrapPanel { Margin = new Thickness(-8, 8, 0, 0) };
            IconButton Do(string icon, string label, string tip, Action run) { var x = new IconButton { Icon = icon, Label = label, ToolTip = tip, Height = Look.Size(40, 34, 28) }; x.Click += (_, _) => run(); row.Children.Add(x); return x; }
            Do("duplicate", "Duplicate", "Another pen like this one", () => { Options.IsOpen = false; Duplicate(p, null); });
            Do("trash", "Remove", "Take this pen off the toolbar", () => RemovePen(p)).IsEnabled = Settings.Pens.Count > 1;
            parts.Add(row);
        }
        ShowOptions(near, [.. parts]);
    }

    private void EraserOptions(UIElement near) => ShowOptions(near, Head("Eraser removes", true),
        Choices([("Whole strokes", true), ("Only what it touches", false)], Settings.EraseWholeStrokes, v => Settings.EraseWholeStrokes = v),
        Head("Size"), Number(Presets.BroadMm, Units.Mm, "mm", "Eraser size", Settings.EraserSize, [2, 3, 4, 6, 8, 12, 16], v => Settings.EraserSize = v, "eraser"));

    private void ShapeOptions(UIElement near)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var k in Enum.GetValues<ShapeKind>())
        {
            var b = new IconButton { Icon = k.ToString(), ToolTip = k.ToString(), On = Settings.Shape == k };
            b.Click += (_, _) => { Settings.Shape = k; ShowTool(); Options.IsOpen = false; };
            p.Children.Add(b);
        }
        ShowOptions(near, Head("Shape", true), p, Note("Uses the colour and thickness of your current pen. Hold Shift for level lines, squares and circles."));
    }

    /// <summary>For the text being typed or selected, otherwise for the next text.</summary>
    private void TextOptions(UIElement? near = null)
    {
        bool now = Canvas.IsTyping || Canvas.Selected.Any(i => i is TextItem);
        ShowOptions(near ?? ButtonOf("text") ?? (UIElement)Toolbar, Head(now ? "Text size" : "Size of new text", true),
            Number(Presets.TextPt, Units.Pt, "pt", "Text size", now ? Canvas.TextLook.Size : Settings.TextSize, [8, 10, 12, 14, 18, 24, 36],
                v => { if (now) Canvas.Restyle(t => t with { Size = v }); else Settings.TextSize = v; }, "text"),
            Head("Colour"), Palette([Presets.Main], now ? Canvas.TextLook.Color : Settings.TextColor, c => { if (now) Canvas.Recolor(c); else Settings.TextColor = c; }, Settings.LastColors));
    }

    private bool _paperLines;
    private void PaperOptions(UIElement near)
    {
        if (Canvas.Page is not { } page) return;
        var colors = new ContentControl { Focusable = false, Margin = new Thickness(0, 8, 0, 0) };
        void ShowColors() => colors.Content = _paperLines
            ? Palette([Presets.Main], page.Paper.Line ?? "", c => Canvas.SetPaper(page.Paper with { Line = c }), Settings.LastPageColors, () => Canvas.SetPaper(page.Paper with { Line = null }))
            : Palette([Presets.Papers], page.Paper.Color, c => Canvas.SetPaper(page.Paper with { Color = c }), Settings.LastPageColors);
        ShowColors();
        var parts = new List<UIElement> { Head("This page", true), Choices(Papers, page.Paper.Kind, k => { Canvas.SetPaper(page.Paper with { Kind = k }); PaperOptions(near); }) };
        if (page.Paper.Kind != PaperKind.Blank)
        {
            parts.Add(Head(page.Paper.Kind switch { PaperKind.Lined => "Distance between lines", PaperKind.Grid => "Size of the squares", _ => "Distance between dots" }));
            parts.Add(Number(Presets.PaperMm, Units.Mm, "mm", "Distance", page.Paper.Spacing, [4, 5, 6, 7, 8, 10, 12], v => Canvas.SetPaper(page.Paper with { Spacing = v }), "paper"));
        }
        parts.Add(Head("Colour of"));
        parts.Add(Choices([("The page", false), (page.Paper.Kind switch { PaperKind.Grid => "The squares", PaperKind.Dots => "The dots", _ => "The lines" }, true)], _paperLines, v => { _paperLines = v; ShowColors(); }));
        parts.Add(colors);
        parts.Add(TextButtonOf("Use all this for new pages", () => { Settings.NewPagePaper = page.Paper; SaveList(); Options.IsOpen = false; Say("New pages will look like this one."); }));
        ShowOptions(near, [.. parts]);
    }
    private static readonly (string, PaperKind)[] Papers = [("Blank", PaperKind.Blank), ("Lined", PaperKind.Lined), ("Grid", PaperKind.Grid), ("Dots", PaperKind.Dots)];

    private static IconButton TextButtonOf(string label, Action run) { var b = new IconButton { Label = label, HorizontalAlignment = HorizontalAlignment.Left, Height = Look.Size(40, 34, 28) }; b.Click += (_, _) => run(); return b; }
    private static UIElement Spaced(FrameworkElement e) { e.Margin = new Thickness(0, 12, 0, 0); return e; }

    private void PenSettings(UIElement near)
    {
        var pen = Canvas.LastPenPressure is { } p ? $"Pen detected. Last pressure: {p:P0}." : "No pen seen yet. Move your pen over the page. If only the mouse pointer moves, turn on Windows Ink in your tablet's settings.";
        // Between two directions there has to be room for lines that go neither way.
        double every = Settings.HoldAngles, most = every / 4; double[] steps = [.. HoldSteps.Where(s => s <= most)]; bool holds = every > 0 && steps.Length > 0;
        double strength = holds ? Math.Clamp(Settings.HoldStrength, steps[0], steps[^1]) : 0;
        var hold = holds ? new StackPanel { Children = {
            Head("How strongly"), Number(steps, 1, "°", "How strongly lines are held", strength, [.. new double[] { 1, 2, 3, 5, 8, 10, 15, 20 }.Where(s => s <= most)], v => { Settings.HoldStrength = v; }, "hold") } } : new StackPanel();
        ShowOptions(near,
            Head("Pressure needed for thick lines", true), Choices([("Light", 0.65), ("Normal", 1.0), ("Firm", 1.6)], Settings.PressureCurve, v => Settings.PressureCurve = v),
            Head("Button on the side of the pen"), Choices([("Lasso", PenButton.Lasso), ("Eraser", PenButton.Eraser), ("Move page", PenButton.Pan)], Settings.PenButton, v => Settings.PenButton = v),
            Head("While a pen or the eraser is chosen, the mouse"), Choices([("Points and selects", false), ("Draws too", true)], Settings.MouseDraws, v => { Settings.MouseDraws = v; }),
            Head("Hold straight lines at every"), Choices([("90°", 90.0), ("45°", 45.0), ("30°", 30.0), ("15°", 15.0), ("Off", 0.0)], Settings.HoldAngles, v => { Settings.HoldAngles = v; SaveList(); PenSettings(near); }), hold,
            Note(holds ? "When you keep the pen still to make a line straight." : "Lines made straight by keeping the pen still go exactly where the pen is."),
            Head("Ink while you write"), Choices([("Right away", true), ("Normal", false)], Settings.FastInk, v => { Settings.FastInk = v; SaveList(); }),
            Note("Choose Normal if anything flickers while you write."),
            Note(pen));
    }

    private static readonly double[] HoldSteps = [.. Enumerable.Range(1, 40).Select(i => i * 0.5)];

    private void OpenBin()
    {
        new BinWindow(_library) { Owner = this }.ShowDialog();
        if (_current == null) OpenFirstPage(); else ShowSidebar();
    }

    // ---- floating bar next to the selection -------------------------------------------------

    private string _barFor = "";
    private NumberBox? _barSize;

    private void ShowSelectionBar()
    {
        var s = Canvas.Selected;
        bool typing = Canvas.IsTyping, show = s.Count > 0 || Canvas.IsCropping || typing || Canvas.HasTextSelection;
        SelectionBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) { _barFor = ""; return; }
        bool media = s is [MediaItem], ink = s.Any(i => i is StrokeItem or ShapeItem or TextItem), text = typing || s.Any(i => i is TextItem);
        var key = Canvas.IsCropping ? "crop" : Canvas.HasTextSelection ? "letters" : $"{media}{ink}{text}{typing}";
        if (key != _barFor)
        {
            _barFor = key; SelectionTools.Children.Clear(); _barSize = null;
            void Add(string? icon, string label, string tip, Action run, bool on = false)
            {
                // Not focusable, so using the bar never ends typing.
                var b = new IconButton { Icon = icon, Label = label, ToolTip = tip, On = on, Focusable = false };
                b.Click += (_, _) => run(); SelectionTools.Children.Add(b);
            }
            if (Canvas.IsCropping)
            {
                Add("check", "Crop", "Keep only the framed part (Enter)", () => Canvas.EndCrop(true), true);
                Add("copy", "Copy this area", "Copy the framed part and leave the page as it is (Ctrl+C)", Canvas.CopyCrop);
                Add("close", "Cancel", "Cancel (Esc)", () => Canvas.EndCrop(false));
            }
            else if (Canvas.HasTextSelection) Add("copy", "Copy text", "Copy the selected text (Ctrl+C)", Canvas.CopySelectedText);
            else
            {
                if (media) Add("crop", "Crop", "Crop, or copy part of it", Canvas.StartCrop);
                if (text)
                {
                    _barSize = new NumberBox(Presets.TextPt, Presets.TextPt[0], Presets.TextPt[^1], "pt", "Text size", true) { Margin = new Thickness(2, 0, 4, 0) };
                    _barSize.Changed += v => Canvas.Restyle(t => t with { Size = v * Units.Pt });
                    _barSize.Done += () => Canvas.ReturnFocus();
                    SelectionTools.Children.Add(_barSize);
                    Add("bold", "", "Bold", () => { bool on = !Canvas.TextLook.Bold; Canvas.Restyle(t => t.WithBold(on)); });
                }
                if (ink || typing)
                {
                    foreach (var c in new[] { "#1B1B1B", "#1F5FBF", "#D0342C", "#2E7D46" })
                    {
                        var b = new Button { Width = 24, Height = 24, Margin = new Thickness(4, 0, 4, 0), Focusable = false, ToolTip = Presets.Name(c), Template = (ControlTemplate)FindResource("SwatchTemplate"), Background = NoteCanvas.Frozen(c), BorderThickness = new Thickness(0) };
                        b.Click += (_, _) => { Canvas.Recolor(c); Remember(Settings.LastColors, c, SameColor); }; SelectionTools.Children.Add(b);
                    }
                    Add("palette", "", "More colours, and the pipette", () => ShowOptions(SelectionBar, Head("Colour", true), Palette([Presets.Main], Canvas.SelectedColor, Canvas.Recolor, Settings.LastColors)));
                }
                if (!typing)
                {
                    Add("copy", "", "Copy (Ctrl+C)", Canvas.Copy); Add("cut", "", "Cut (Ctrl+X)", Canvas.Cut);
                    Add("duplicate", "", "Duplicate (Ctrl+D)", Canvas.Duplicate); Add("trash", "", "Delete (Del)", Canvas.DeleteSelection);
                }
            }
        }
        if (_barSize is { IsEditing: false } size) size.Show(Math.Round(Canvas.TextLook.Size / Units.Pt, 1));
        PlaceSelectionBar();
    }

    private void PlaceSelectionBar()
    {
        if (SelectionBar.Visibility != Visibility.Visible) return;
        var r = Canvas.SelectionOnScreen;
        if (r.IsEmpty) return;
        SelectionBar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double w = SelectionBar.DesiredSize.Width, h = SelectionBar.DesiredSize.Height;
        double y = r.Top - h - 14;
        if (y < 8) y = r.Bottom + 14 + h < Canvas.ActualHeight ? r.Bottom + 14 : 8;
        System.Windows.Controls.Canvas.SetLeft(SelectionBar, Math.Clamp(r.X + r.Width / 2 - w / 2, 8, Math.Max(8, Canvas.ActualWidth - w - 8)));
        System.Windows.Controls.Canvas.SetTop(SelectionBar, Math.Clamp(y, 8, Math.Max(8, Canvas.ActualHeight - h - 8)));
    }

    // ---- view ------------------------------------------------------------------------------------

    private void ShowView()
    {
        var e = Canvas.Extent; var v = Canvas.ViewSize; var o = Canvas.ViewOrigin;
        VBar.Minimum = e.Top; VBar.Maximum = Math.Max(e.Bottom - v.Height, o.Y); VBar.ViewportSize = v.Height; VBar.LargeChange = v.Height * 0.9; VBar.SmallChange = 60; VBar.Value = o.Y;
        HBar.Minimum = e.Left; HBar.Maximum = Math.Max(e.Right - v.Width, o.X); HBar.ViewportSize = v.Width; HBar.LargeChange = v.Width * 0.9; HBar.SmallChange = 60; HBar.Value = o.X;
        ZoomLabel.Label = $"{Canvas.Zoom * 100:0}%";
        PlaceSelectionBar();
    }

    private void Bar_Scroll(object sender, ScrollEventArgs e)
    {
        bool down = sender == VBar;
        double by = e.ScrollEventType switch
        {
            ScrollEventType.LargeIncrement => 0.9, ScrollEventType.LargeDecrement => -0.9,
            ScrollEventType.SmallIncrement => 0.12, ScrollEventType.SmallDecrement => -0.12, _ => 0
        };
        if (by == 0) { if (e.ScrollEventType != ScrollEventType.EndScroll) Canvas.ScrollTo(HBar.Value, VBar.Value); return; }
        // The bar has already jumped. It goes back and then follows the page.
        ShowView(); Canvas.GlideScreens(down ? 0 : by, down ? by : 0);
    }
    private void ZoomIn_Click(object? s, RoutedEventArgs? e) => Canvas.ZoomBy(1.2);
    private void ZoomOut_Click(object? s, RoutedEventArgs? e) => Canvas.ZoomBy(1 / 1.2);
    private void ZoomReset_Click(object? s, RoutedEventArgs? e) => Canvas.GlideZoom(1);
    private void ZoomFit_Click(object? s, RoutedEventArgs? e) => Canvas.GlideFit();

    // ---- search ------------------------------------------------------------------------------------

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        bool any = SearchBox.Text.Length > 0;
        SearchHint.Visibility = any ? Visibility.Collapsed : Visibility.Visible; ClearSearch.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        _searchTimer.Stop(); _searchTimer.Start();
    }

    private void RunSearch()
    {
        var q = SearchBox.Text.Trim();
        Results.Visibility = q == "" ? Visibility.Collapsed : Visibility.Visible; Browse.Visibility = q == "" ? Visibility.Visible : Visibility.Collapsed;
        if (q == "") return;
        SaveNow();
        // Waits for the page being saved, so words typed a moment ago are found too.
        _saving.ContinueWith(_ => Dispatcher.BeginInvoke(() =>
        {
            if (SearchBox.Text.Trim() != q) return;
            var hits = _library.Search(q);
            ResultList.ItemsSource = hits;
            ResultCount.Text = hits.Count switch { 0 => "Nothing found. Handwriting can't be searched.", 1 => "1 result", >= 200 => "First 200 results", _ => $"{hits.Count} results" };
        }), TaskScheduler.Default);
    }

    private void Search_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { SearchBox.Clear(); Canvas.Focus(); e.Handled = true; }
        if (e.Key is Key.Down or Key.Enter && ResultList.Items.Count > 0) { ResultList.SelectedIndex = 0; (ResultList.ItemContainerGenerator.ContainerFromIndex(0) as UIElement)?.Focus(); e.Handled = true; }
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e) => SearchBox.Clear();

    private void Result_Selected(object sender, SelectionChangedEventArgs e)
    {
        if (ResultList.SelectedItem is not SearchHit h || _library.Locate(h.Page.Id) is not { } l) return;
        OpenPage(l.Item2, l.Item3);
        if (h.Item is { } id) Canvas.ShowFound(id, SearchBox.Text.Trim());
        SideDone();
    }

    // ---- keyboard --------------------------------------------------------------------------------------

    private void OnKeys(object sender, KeyEventArgs e)
    {
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0, shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0, alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        if (_grip != Grip.None) { if (e.Key == Key.Escape) EndGrip(); e.Handled = true; return; }
        if (_held is { Lifted: true }) { if (e.Key == Key.Escape) PutDown(false); e.Handled = true; return; }
        if (alt) return;
        if (FilePage.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape) { CloseFile(); e.Handled = true; }
            return;
        }
        e.Handled = true;
        switch (e.Key)
        {
            case Key.F11: SetFull(!_full); return;
            case Key.F9: ToggleSidebar(); return;
            case Key.P when ctrl: OpenFile("Print"); return;
            case Key.N when ctrl: NewPage(); return;
            case Key.F when ctrl: if (Side.Visibility != Visibility.Visible) ToggleSidebar(); SearchBox.Focus(); SearchBox.SelectAll(); return;
            case Key.OemPlus or Key.Add when ctrl: ZoomIn_Click(null, null); return;
            case Key.OemMinus or Key.Subtract when ctrl: ZoomOut_Click(null, null); return;
            case Key.D0 or Key.NumPad0 when ctrl: ZoomReset_Click(null, null); return;
        }
        if (e.Key == Key.Escape && Canvas.IsPicking) { Canvas.StopPicking(null); return; }
        if (e.Key == Key.Escape && Options.IsOpen) { Options.IsOpen = false; return; }
        if (Keyboard.FocusedElement is TextBoxBase) { e.Handled = false; return; }
        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.Z when shift: Redo_Click(null, null); return;
                case Key.Z: Undo_Click(null, null); return;
                case Key.Y: Redo_Click(null, null); return;
                case Key.C: Canvas.Copy(); return;
                case Key.X: Canvas.Cut(); return;
                case Key.V: Canvas.Paste(); return;
                case Key.D: Canvas.Duplicate(); return;
                case Key.A when Pages.IsKeyboardFocusWithin: Pages.SelectAll(); return;
                case Key.A: Canvas.SelectAll(); return;
            }
            e.Handled = false; return;
        }
        if (e.Key == Key.Delete && Pages.IsKeyboardFocusWithin && ChosenPages.Count > 0) { DeletePages(ChosenPages); return; }
        if (e.Key == Key.F2 && _current != null) { RenamePage(_current); return; }
        if (e.Key is Key.Left or Key.Right && PageAt(Keyboard.FocusedElement) is { } row) { Fold(row, e.Key == Key.Left); return; }
        // In lists and on buttons, letters and Space keep their normal meaning.
        if (!Canvas.IsKeyboardFocused) { e.Handled = false; return; }
        switch (e.Key)
        {
            case Key.Delete or Key.Back: Canvas.DeleteSelection(); return;
            case Key.Enter when Canvas.IsCropping: Canvas.EndCrop(true); return;
            case Key.Escape:
                if (Canvas.IsBusy) Canvas.CancelGesture(); else if (Canvas.IsCropping) Canvas.EndCrop(false); else if (_full && Canvas.Selected.Count == 0 && !Canvas.HasTextSelection) SetFull(false); else { Canvas.ClearSelection(); Canvas.ClearTextSelection(); }
                return;
            case Key.Space: Canvas.HoldSpace(true); return;
            case Key.PageDown: Canvas.GlideScreens(0, 0.9); return;
            case Key.PageUp: Canvas.GlideScreens(0, -0.9); return;
            case Key.Home: Canvas.GlideTo(0, 0); return;
            case Key.Down when Canvas.Selected.Count == 0: Canvas.GlideBy(new(0, 90)); return;
            case Key.Up when Canvas.Selected.Count == 0: Canvas.GlideBy(new(0, -90)); return;
            case Key.Right when Canvas.Selected.Count == 0: Canvas.GlideBy(new(90, 0)); return;
            case Key.Left when Canvas.Selected.Count == 0: Canvas.GlideBy(new(-90, 0)); return;
            case Key.V: Canvas.Tool = Tool.Select; return;
            case Key.L: Canvas.Tool = Tool.Lasso; return;
            case Key.T: Canvas.Tool = Tool.Text; return;
            case Key.P: Canvas.Tool = Tool.Pen; return;
            case Key.E: Canvas.Tool = Tool.Eraser; return;
            case Key.S: Canvas.Tool = Tool.Shape; return;
            case Key.A: Canvas.Tool = Tool.CopyArea; return;
            case Key.I: Canvas.Tool = Tool.Space; return;
            case Key.H: Canvas.Tool = Tool.Hand; return;
            case >= Key.D1 and <= Key.D9: PickPen(DrawPens.ElementAtOrDefault(e.Key - Key.D1)); return;
        }
        e.Handled = false;
    }
}
