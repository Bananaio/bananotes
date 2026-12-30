using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace BanaNotes;

/// <summary>Moving tools, pens and tabs by holding and dragging them, and the settings of the toolbar.</summary>
public partial class MainWindow
{
    /// <summary>What is held: it follows the pointer while the others make room.</summary>
    private sealed class Held(Panel panel, FrameworkElement what, Point from)
    {
        public readonly Panel Panel = panel; public readonly FrameworkElement What = what; public readonly Point From = from;
        public readonly List<UIElement> Before = [.. panel.Children.OfType<UIElement>()];
        public bool Lifted, Went; public Vector Grip; public Point Now = from;
    }
    private Held? _held;
    private DispatcherTimer? _holdTimer;
    /// <summary>Further than a hand slips while tapping. Then it is moved even if it wasn't held for long.</summary>
    private const double Pull = 14;

    private void MakeMovable()
    {
        _holdTimer = Timer(320, () => { if (_held is { Lifted: false }) Lift(); });
        foreach (var p in AllBars.Select(b => b.Panel).Append(Tabs))
        {
            p.PreviewMouseLeftButtonDown += (_, e) => Hold(p, e);
            p.PreviewMouseMove += (_, e) => { if (_held?.Panel == p) Drag(e.GetPosition(p)); };
            p.PreviewMouseLeftButtonUp += (_, e) => { if (_held?.Panel != p) return; if (_held.Lifted) { e.Handled = true; PutDown(true); } else LetGo(); };
            p.LostMouseCapture += (_, e) => { if (_held is { Lifted: true } h && h.Panel == p && e.OriginalSource == p) PutDown(true); };
        }
        LayTabs();
    }

    private List<FrameworkElement> Parts(Panel p) => p == Tabs ? [.. p.Children.OfType<FrameworkElement>().Where(t => t != SideQuick)] : Movable(p);

    private void Hold(Panel p, MouseButtonEventArgs e)
    {
        _held = null; if (!Settings.MoveTools) return;
        // By place, because a button that can't be used now, such as redo, doesn't notice the mouse itself.
        var at = e.GetPosition(p);
        if (Parts(p).Find(f => new Rect(SpotOf(f), f.RenderSize).Contains(at)) is { } what) { _held = new(p, what, at); _holdTimer!.Stop(); _holdTimer.Start(); }
    }
    private void LetGo() { _held = null; _holdTimer!.Stop(); }

    private void Lift()
    {
        var h = _held!; _holdTimer!.Stop();
        // The bar takes the mouse from the button, so letting go doesn't press it.
        if (Mouse.LeftButton != MouseButtonState.Pressed || !h.Panel.CaptureMouse()) { _held = null; return; }
        Options.IsOpen = false; h.Lifted = true; h.Grip = h.From - SpotOf(h.What); Panel.SetZIndex(h.What, 5); h.What.Opacity = 0.85; Mouse.OverrideCursor = Cursors.SizeAll;
        Follow(h);
    }

    /// <summary>Where something has its place on the bar, wherever it is drawn just now.</summary>
    private static Point SpotOf(Visual v) => (Point)VisualTreeHelper.GetOffset(v);

    private void Drag(Point at)
    {
        var h = _held!; h.Now = at; h.Went |= (at - h.From).Length >= Pull;
        if (!h.Lifted) { if ((at - h.From).Length < Pull) return; Lift(); if (_held == null) return; }
        var parts = Parts(h.Panel); var others = parts.Where(x => x != h.What).ToList(); double middle = at.X - h.Grip.X + h.What.RenderSize.Width / 2;
        FrameworkElement? next = others.Find(o => { var p = SpotOf(o); return at.Y < p.Y || at.Y < p.Y + o.RenderSize.Height && middle < p.X + o.RenderSize.Width / 2; });
        int now = parts.IndexOf(h.What), to = next == null ? others.Count : others.IndexOf(next);
        if (to != now)
        {
            var was = h.Panel.Children.OfType<FrameworkElement>().ToDictionary(x => x, x => SpotOf(x) + Shift(x));
            h.Panel.Children.Remove(h.What);
            h.Panel.Children.Insert(next != null ? h.Panel.Children.IndexOf(next) : others.Count == 0 ? h.Panel.Children.Count : h.Panel.Children.IndexOf(others[^1]) + 1, h.What);
            h.Panel.UpdateLayout();
            foreach (var (x, old) in was) if (x != h.What) Glide(x, old - SpotOf(x));
        }
        Follow(h);
    }

    private static Vector Shift(UIElement e) => e.RenderTransform is TranslateTransform t ? new(t.X, t.Y) : default;
    private static void Glide(UIElement e, Vector from)
    {
        if (from.Length < 0.5) return;
        var t = new TranslateTransform(); e.RenderTransform = t;
        DoubleAnimation To0(double v) => new(v, 0, TimeSpan.FromMilliseconds(140)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
        t.BeginAnimation(TranslateTransform.XProperty, To0(from.X)); t.BeginAnimation(TranslateTransform.YProperty, To0(from.Y));
    }
    private static void Follow(Held h) { var to = h.Now - h.Grip - SpotOf(h.What); h.What.RenderTransform = new TranslateTransform(to.X, to.Y); }

    /// <summary>Puts down what is held, or back where it was.</summary>
    private void PutDown(bool keep)
    {
        var h = _held!; LetGo(); Mouse.OverrideCursor = null; h.Panel.ReleaseMouseCapture(); var from = Shift(h.What);
        Panel.SetZIndex(h.What, 0); h.What.Opacity = 1; h.What.RenderTransform = null;
        if (!keep) { h.Panel.Children.Clear(); foreach (var x in h.Before) h.Panel.Children.Add(x); return; }
        Glide(h.What, from);
        // Held for long but not moved: that was a slow click.
        if (!h.Went) { if (h.What is System.Windows.Controls.Primitives.ButtonBase { IsEnabled: true } b) b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); return; }
        if (h.Panel == Tabs) { Settings.Tabs = [.. Parts(Tabs).Select(t => t.Name)]; SaveList(); return; }
        var bar = AllBars.First(b => b.Panel == h.Panel); var keys = Movable(h.Panel).Select(x => _keys[x]).ToList();
        ExpandAll(bar.Keys); if (keys.SequenceEqual(bar.Keys)) return;
        bar.Keys.Clear(); bar.Keys.AddRange(keys); Changed();
    }

    private void LayTabs()
    {
        var all = Parts(Tabs); FrameworkElement[] usual = [FileTab, DrawTab, InsertTab, ViewTab, MyTab];
        var order = Settings.Tabs.Select(n => all.Find(t => t.Name == n)).OfType<FrameworkElement>().Distinct().ToList(); order.AddRange(usual.Except(order));
        foreach (var t in order) { Tabs.Children.Remove(t); Tabs.Children.Add(t); }
    }

    /// <summary>For the pen: Windows waits a moment for a long press, which is a right-click, before it passes on that a pen went down. On the bars holding means moving.</summary>
    internal bool HoldMeansMove(Point screen)
    {
        if (!Settings.MoveTools) return false;
        foreach (FrameworkElement bar in new FrameworkElement[] { Toolbar, FullTopBar })
            if (bar.IsVisible && new Rect(bar.RenderSize).Contains(bar.PointFromScreen(screen))) return true;
        return false;
    }

    // ---- settings -------------------------------------------------------------------------------

    private void ToolbarOptions(UIElement near)
    {
        void Set(Action change) => Relook(change, () => ToolbarOptions(near));
        IconButton Do(string icon, string label, string tip, Action run) { var b = new IconButton { Icon = icon, Label = label, ToolTip = tip, HorizontalAlignment = HorizontalAlignment.Left, Height = Look.Size(40, 34, 28) }; b.Click += (_, _) => run(); return b; }
        var bar = BarNow; var name = IsMine(bar) ? Settings.MyName : bar.Name;
        var parts = new List<UIElement>
        {
            Head("Move tools, pens and tabs", true), Choices([("Hold and drag", true), ("Locked", false)], Settings.MoveTools, v => { Settings.MoveTools = v; SaveList(); }),
            Note("Hold something on the toolbar for a moment, then drag it to its new place. Esc puts it back. With a right-click you can add and remove things."),
            Head("Words next to the icons"), Choices([("Show", true), ("Hide", false)], Settings.Labels, v => Set(() => Settings.Labels = v)),
            Head("At the top in fullscreen"), Choices([("Pens", FullTop.Pens), ("All tools", FullTop.All), ("Nothing", FullTop.Nothing)], Settings.FullTop, v => Set(() => Settings.FullTop = v)),
            Head("More"), Do("pen", "Pen style", "How pens and highlighters look in the toolbar", () => PenLookOptions(near)), Do("palette", "Appearance", "Colours, spacing and layout of the app", () => LookOptions(near))
        };
        if (!IsMine(bar)) parts.Add(Do("undo", $"Usual tools on {name}", "Puts the tools of this bar back as they were at the start. Your pens stay", () => { ResetBar(bar); Say($"{name} has its usual tools again."); }));
        parts.Add(Do("undo", "Usual order of the tabs", "File, Draw, Insert, View and your own", () => { Settings.Tabs = []; LayTabs(); SaveList(); }));
        ShowOptions(near, [.. parts]);
    }
}
