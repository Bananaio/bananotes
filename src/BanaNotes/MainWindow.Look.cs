using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace BanaNotes;

/// <summary>How the window is arranged: tabs, appearance, sidebar and fullscreen.</summary>
public partial class MainWindow
{
    // ---- tabs --------------------------------------------------------------------------

    private void Tab_Click(object sender, RoutedEventArgs e) { ShowTab(sender == MyTab ? "My" : ((IconButton)sender).Label); Canvas.ReturnFocus(); }
    internal void ShowTab(string name)
    {
        foreach (var (tab, tools) in new[] { (DrawTab, DrawTools), (InsertTab, InsertTools), (ViewTab, ViewTools), (MyTab, MyTools) })
        {
            tab.On = tab == MyTab ? name == "My" : tab.Label == name;
            tools.Visibility = tab.On ? Visibility.Visible : Visibility.Collapsed;
        }
        ShowCorner();
    }

    // ---- appearance ----------------------------------------------------------------------

    private void ApplyLook()
    {
        Look.Apply(Settings); Look.TitleBar(this, Settings.Theme);
        // Small spacing puts the tabs and tools in one row, which leaves the most room for the page.
        bool one = Settings.Spacing == Spacing.Small;
        Grid.SetRow(Tools, one ? 0 : 1); Grid.SetColumn(Tools, one ? 1 : 0); Grid.SetColumnSpan(Tools, one ? 1 : 3);
        Tools.Margin = one ? new Thickness(10, 1, 10, 1) : new Thickness(0, 0, 0, Look.Size(5, 2, 0));
        Tools.VerticalAlignment = VerticalAlignment.Center;
        FitToWidth(); ShowSidebar(); ShowTop();
    }

    /// <summary>Changes the look and shows the options again.</summary>
    private void Relook(Action change, Action show)
    {
        change(); ApplyLook(); SaveList(); show();
        // The button may have moved. A popup only follows when its offset changes.
        // Switching between light and dark restyles the window, which closes it.
        Dispatcher.BeginInvoke(() => { if (!Options.IsOpen) show(); Options.HorizontalOffset += 0.1; Options.HorizontalOffset -= 0.1; }, DispatcherPriority.ContextIdle);
    }

    private void LookOptions(UIElement near)
    {
        void Set(Action change) => Relook(change, () => LookOptions(near));
        var accents = new UniformGrid { Columns = Presets.Columns, Margin = new Thickness(-3, 0, -3, 0) };
        foreach (var (name, color) in Look.Accents)
        {
            var b = Cell(name, color); b.BorderThickness = new Thickness(color == Settings.Accent ? 2.5 : 0);
            b.Click += (_, _) => Set(() => Settings.Accent = color); accents.Children.Add(b);
        }
        ShowOptions(near,
            Head("Colours", true), Choices([("Light", Theme.Light), ("Dark", Theme.Dark), ("Black", Theme.Black)], Settings.Theme, v => Set(() => Settings.Theme = v)),
            Head("Highlight"), accents,
            Head("Spacing"), Choices([("Large", Spacing.Large), ("Medium", Spacing.Medium), ("Small", Spacing.Small)], Settings.Spacing, v => Set(() => Settings.Spacing = v)),
            Head("Notebooks and pages"), Choices([("Two columns", SidebarStyle.TwoColumns), ("One column", SidebarStyle.OneColumn), ("Hidden", SidebarStyle.Hidden)], Settings.Sidebar,
                v => Set(() => { Settings.Sidebar = v; _sideOpen = v != SidebarStyle.Hidden; })),
            Head("Words next to the icons"), Choices([("Show", true), ("Hide", false)], Settings.Labels, v => Set(() => Settings.Labels = v)),
            Head("At the top in fullscreen"), Choices([("Pens", FullTop.Pens), ("All tools", FullTop.All), ("Nothing", FullTop.Nothing)], Settings.FullTop, v => Set(() => Settings.FullTop = v)),
            Note(Settings.Sidebar == SidebarStyle.Hidden ? "Open the notebooks with F9 or the Notebooks button. They close again when you choose a page." : "The page keeps its own colour. You can change it under Paper."));
    }

    private static Button Cell(string name, string color)
    {
        // Not focusable, so choosing a colour never ends typing.
        var b = new Button
        {
            Height = Look.Size(33, 29, 25), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(0), MinWidth = 20,
            Tag = color, ToolTip = name, Focusable = false, Template = (ControlTemplate)Application.Current.FindResource("CellTemplate"), Background = NoteCanvas.Frozen(color)
        };
        System.Windows.Automation.AutomationProperties.SetName(b, name);
        return b;
    }

    private static TextBlock Note(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); t.SetResourceReference(TextBlock.FontSizeProperty, "WordsSmall");
        return t;
    }

    // ---- sidebar ---------------------------------------------------------------------------

    private bool _sideOpen = true;
    /// <summary>Lies on top of the page instead of beside it, and closes after a choice.</summary>
    private bool SideFloats => _full || Settings.Sidebar == SidebarStyle.Hidden;
    private double SideWidth
    {
        get
        {
            bool tight = ActualWidth < 1400;
            return Settings.Sidebar == SidebarStyle.OneColumn ? Look.Size(290, 240, 190) : Look.Size(tight ? 390 : 470, tight ? 330 : 430, 290);
        }
    }

    private void Sidebar_Click(object sender, RoutedEventArgs e) => ToggleSidebar();
    private void ToggleSidebar() { _sideOpen = !_sideOpen; LaySidebar(); }
    private void SideDone() { if (SideFloats && _sideOpen) ToggleSidebar(); }

    private void LaySidebar()
    {
        bool one = Settings.Sidebar == SidebarStyle.OneColumn, tight = ActualWidth < 1400;
        Side.Visibility = _sideOpen ? Visibility.Visible : Visibility.Collapsed;
        SideColumn.Width = new GridLength(_sideOpen && !SideFloats ? SideWidth : 0);
        Grid.SetColumnSpan(Side, SideFloats ? 2 : 1);
        Side.Width = SideFloats ? SideWidth : double.NaN; Side.HorizontalAlignment = SideFloats ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        PageColumn.Visibility = one ? Visibility.Collapsed : Visibility.Visible;
        SectionColumn.Width = one ? new GridLength(1, GridUnitType.Star) : new GridLength(Look.Size(tight ? 185 : 225, tight ? 158 : 205, 138));
        PageColumnWidth.Width = one ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        SearchHint.Text = SideWidth < 230 ? "Search" : "Search notes and PDFs";
        foreach (var (b, e) in ToolButtons) if (e.Key == "notebooks") b.On = _sideOpen;
        SideQuick.Visibility = _sideOpen ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Puts the list of pages in its own column, or under the open section.</summary>
    private void PlacePages(UIElement? section)
    {
        bool one = Settings.Sidebar == SidebarStyle.OneColumn;
        foreach (FrameworkElement e in new FrameworkElement[] { NewPageButton, Pages }) (e.Parent as Panel)?.Children.Remove(e);
        Pages.Margin = new Thickness(one ? 14 : 0, 0, 0, 0); NewPageButton.Margin = new Thickness(one ? 14 : 0, 0, 0, one ? 6 : 4);
        if (!one) { PageDock.Children.Add(NewPageButton); PageDock.Children.Add(Pages); return; }
        int at = section == null ? Notebooks.Children.Count : Notebooks.Children.IndexOf(section) + 1;
        Notebooks.Children.Insert(at, Pages); Notebooks.Children.Insert(at + 1, NewPageButton);
    }

    /// <summary>In one column the whole list scrolls together, so the page list passes the wheel on.</summary>
    private void Pages_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (Settings.Sidebar != SidebarStyle.OneColumn) return;
        e.Handled = true; NotebookScroll.ScrollToVerticalOffset(NotebookScroll.VerticalOffset - e.Delta * 0.6);
    }

    // ---- fullscreen ---------------------------------------------------------------------------

    private bool _full, _sideBefore;
    private WindowState _stateBefore;
    internal bool IsFull => _full;

    private void Full_Click(object sender, RoutedEventArgs e) { SetFull(!_full); Canvas.ReturnFocus(); }
    /// <summary>What is above the page: the toolbar, or in fullscreen what was chosen for it.</summary>
    private void ShowTop()
    {
        static Visibility When(bool b) => b ? Visibility.Visible : Visibility.Collapsed;
        Toolbar.Visibility = When(!_full || Settings.FullTop == FullTop.All); FullTopBar.Visibility = When(_full && Settings.FullTop == FullTop.Pens);
        FullBar.Visibility = When(_full && Settings.FullTop == FullTop.Nothing); MoreButton.Visibility = When(_full); ShowCorner();
    }

    private void FullTools_Click(object sender, RoutedEventArgs e)
    {
        object Way(string text, FullTop top)
        {
            var i = Pick(text, () => { Settings.FullTop = top; ShowTop(); SaveList(); Canvas.ReturnFocus(); }); i.IsChecked = Settings.FullTop == top;
            return i;
        }
        var items = new List<object> { Way("Pens and chosen tools", FullTop.Pens), Way("All tools", FullTop.All), Way("Nothing", FullTop.Nothing) };
        if (Settings.FullTop == FullTop.Pens) { items.Add(new Separator()); items.Add(Pick("Add to this bar", null, Sign("plus"), true, AddItems(AllBars[4]))); items.Add(SettingsItem((UIElement)sender)); }
        ShowMenu(items);
    }

    /// <summary>Only the page, over the whole screen including the taskbar.</summary>
    internal void SetFull(bool on)
    {
        if (_full == on) return;
        Options.IsOpen = false; CloseFile();
        if (on) { _stateBefore = WindowState; _sideBefore = _sideOpen; }
        FullButton.Icon = on ? "unfull" : "full"; foreach (var (b, e) in ToolButtons) if (e.Key == "full") b.Icon = FullButton.Icon;
        FullButton.ToolTip = on ? "Leave fullscreen (F11 or Esc)" : "Fullscreen (F11)";
        _full = on; _sideOpen = !on && _sideBefore;
        ShowTop();
        // A maximised window keeps clear of the taskbar unless it is maximised again without its frame.
        if (on) WindowState = WindowState.Normal;
        WindowStyle = on ? WindowStyle.None : WindowStyle.SingleBorderWindow; ResizeMode = on ? ResizeMode.NoResize : ResizeMode.CanResize;
        WindowState = on ? WindowState.Maximized : _stateBefore;
        LaySidebar();
        if (on) Say("Fullscreen. Press F11 or Esc to leave.");
    }
}
