using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace BanaNotes;

/// <summary>Turns a page's level into the space at its left.</summary>
public sealed class Indent : IValueConverter
{
    public static readonly Indent Of = new();
    public static double Step => Look.Size(20, 17, 13);
    public object Convert(object value, Type t, object p, CultureInfo c) => new Thickness(Math.Clamp((int)value, 0, PageTree.Deepest) * Step, 0, 0, 0);
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>The list of pages: choosing one or several, dragging them, and showing or hiding the pages inside others.</summary>
public partial class MainWindow
{
    private List<PageRef> ChosenPages => _section == null ? [] : _section.Pages.Where(Pages.SelectedItems.Contains).ToList();

    private List<PageRef>? RowsToShow()
    {
        if (_section?.Pages is not { } all) return null;
        var rows = PageTree.Shown(all); var holder = _current == null || rows.Contains(_current) ? null : PageTree.Above(all, _current).Find(rows.Contains);
        for (int i = 0; i < all.Count; i++) { all[i].HasPages = PageTree.End(all, i) > i + 1; all[i].HoldsOpenPage = all[i] == holder; }
        return rows;
    }

    private void Pages_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Only the keyboard gets here; the pointer is handled below.
        if (_filling || _section == null || Pages.SelectedItems is not [PageRef p]) return;
        OpenPage(_section, p); SideDone();
    }

    private void SelectPages(IEnumerable<PageRef> pages)
    {
        var want = pages.Where(Pages.Items.Contains).ToList();
        if (want.Count == Pages.SelectedItems.Count && want.All(Pages.SelectedItems.Contains)) return;
        _filling = true; Pages.SelectedItems.Clear(); foreach (var p in want) Pages.SelectedItems.Add(p); _filling = false;
    }

    private void SelectOpenPage() => SelectPages(_current == null ? [] : [_current]);
    private ListBoxItem? RowOf(PageRef p) => Pages.ItemContainerGenerator.ContainerFromItem(p) as ListBoxItem;

    private static IEnumerable<DependencyObject> Outward(object? source)
    {
        for (var d = source as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d)) yield return d;
    }
    private PageRef? PageAt(object? source) => Outward(source).OfType<ListBoxItem>().FirstOrDefault() is { } row && Pages.ItemContainerGenerator.ItemFromContainer(row) is PageRef p ? p : null;

    /// <summary>The empty space of the list of pages.</summary>
    private bool InPageSpace(object? source)
    {
        return _section != null && InSpaceOf(source, Settings.Sidebar == SidebarStyle.OneColumn ? NotebookScroll : PageColumn);
    }
    private static bool InSpaceOf(object? source, FrameworkElement place)
    {
        var around = Outward(source).ToList();
        return around.Contains(place) && !around.Any(x => x is ButtonBase or ScrollBar or TextBoxBase or ListBoxItem || x is DockPanel { ContextMenu: not null });
    }

    // ---- new, close, move, delete --------------------------------------------------------------

    /// <summary>Adds a page below another one and everything inside it, equally far in. Without one it goes to the end.</summary>
    private PageRef AddPageBelow(PageRef? p, bool inside = false)
    {
        var all = _section!.Pages; int i = p == null ? -1 : all.IndexOf(p);
        if (i < 0) return _library.AddPage(_section);
        if (inside) p!.Folded = false;
        return _library.AddPage(_section, PageTree.End(all, i), Math.Min(PageTree.Deepest, p!.Level + (inside ? 1 : 0)));
    }

    private void NewPageAt(PageRef? p, bool inside = false)
    {
        if (_section == null) return;
        OpenPage(_section, AddPageBelow(p, inside)); Canvas.FocusTitle(); SideDone();
    }

    private void Fold_Click(object sender, RoutedEventArgs e) { if (PageAt(sender) is { } p) Fold(p, !p.Folded); }
    private void Fold(PageRef p, bool folded)
    {
        if (p.Folded == folded || PageTree.Family(_section!.Pages, p).Count < 2) return;
        bool focused = Pages.IsKeyboardFocusWithin; p.Folded = folded; SaveList(); ShowSidebar(true);
        if (focused) { UpdateLayout(); RowOf(p)?.Focus(); }
    }

    private void DeletePages(List<PageRef> chosen)
    {
        if (_section is not { } s) return;
        var tops = PageTree.Tops(s.Pages, chosen); if (tops.Count == 0) return;
        var gone = tops.SelectMany(t => PageTree.Family(s.Pages, t)).ToList(); int row = PageTree.Shown(s.Pages).IndexOf(tops[0]);
        Forget(gone);
        // The last one first, so the bin lists them in the order they had.
        foreach (var t in Enumerable.Reverse(tops)) _library.DeletePage(s, t);
        if (_current != null && gone.Contains(_current))
        {
            _current = null; Canvas.Show(null); var left = PageTree.Shown(s.Pages);
            if (left.Count > 0) OpenPage(s, left[Math.Clamp(row, 0, left.Count - 1)]); else ShowUndo();
        }
        ShowSidebar(); Say($"{(gone.Count == 1 ? "Page" : $"{gone.Count} pages")} moved to the bin. You can restore {(gone.Count == 1 ? "it" : "them")} under File.");
    }

    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        base.OnContextMenuOpening(e);
        if (e.Handled) return;
        if (PageAt(e.OriginalSource) is not { } p)
        {
            bool pages = InPageSpace(e.OriginalSource), books = InSpaceOf(e.OriginalSource, NotebookScroll); if (!pages && !books) return;
            var space = new List<object>(); if (pages) space.Add(Pick("New page", () => NewPageAt(null)));
            var book = _library.Data.Notebooks.Find(n => n.Sections.Contains(_section!)) ?? _library.Data.Notebooks.LastOrDefault();
            if (books) { if (book != null) space.Add(Pick($"New section in {Short(book.Name)}…", () => NewSection(book))); space.Add(Pick("New notebook…", NewNotebook)); }
            e.Handled = true; ShowMenu(space); return;
        }
        if (_section == null) return;
        e.Handled = true;
        var chosen = ChosenPages; if (!chosen.Contains(p)) chosen = [p];
        int count = PageTree.Tops(_section.Pages, chosen).Sum(t => PageTree.Family(_section.Pages, t).Count);
        var items = new List<object> { Pick("New page", () => NewPageAt(p)) };
        if (p.Level < PageTree.Deepest) items.Add(Pick("New page inside this one", () => NewPageAt(p, true)));
        if (chosen.Count == 1) items.Add(Pick("Rename…", () => RenamePage(p)));
        // Changes that go for everything that is chosen.
        var all = WithHidden(chosen); var tops = PageTree.Tops(_section.Pages, chosen); bool one = all.Count == 1;
        items.Add(new Separator());
        items.Add(Pick(one ? "Paper and colour…" : $"Paper and colour of {all.Count} pages…", () => PagePapers(all, RowOf(p))));
        items.Add(Pick(one ? "Duplicate" : $"Duplicate {all.Count} pages", () => DuplicatePages(all)));
        items.Add(Pick("Move to", null, null, true, MoveItems(tops)));
        items.Add(Pick(one ? "Export…" : $"Export {all.Count} pages…", () => { SelectPages(chosen); OpenFile("Export", true); }));
        items.Add(Pick(one ? "Print…" : $"Print {all.Count} pages…", () => { SelectPages(chosen); OpenFile("Print", true); }));
        items.Add(new Separator());
        items.Add(Pick(count == 1 ? "Delete page" : chosen.Count == 1 ? $"Delete page and {count - 1} inside" : $"Delete {count} pages", () => DeletePages(chosen)));
        ShowMenu(items);
    }

    /// <summary>Every section, by notebook, to move pages to.</summary>
    private IEnumerable<object> MoveItems(List<PageRef> tops)
    {
        object To(Section s) => Pick(s.Name, () => DropPages(tops, new(s, null, -1, 0, null)), new Border { Width = 5, Height = 15, CornerRadius = new CornerRadius(2), Background = Textures.Chip(s.Color, s.Texture, 20) }, s != _section);
        var books = _library.Data.Notebooks.Where(n => n.Sections.Count > 0).ToList();
        return books.Count == 1 ? books[0].Sections.Select(To) : books.Select(n => (object)Pick(n.Name, null, null, true, n.Sections.Select(To)));
    }

    // ---- choosing and dragging with the pointer ------------------------------------------------

    private enum Grip { None, Page, Space, Book }
    /// <summary>Where dragged pages would go: into another section, in or out where they are, or in front of a place in the list.</summary>
    private sealed record Goal(Section? Section, int? Steps, int At, int Level, PageRef? Unfold);

    private Grip _grip; private bool _gripMoved, _gripWasChosen;
    private Point _gripFrom, _bandFrom;
    private PageRef? _gripPage, _rangeFrom;
    private List<PageRef> _gripBase = [], _gripTops = [];
    private HashSet<PageRef> _gripMoving = [];
    private Goal? _goal;
    private DispatcherTimer? _gripTimer;

    private Rect Place(FrameworkElement e) => e.TransformToAncestor(Browse).TransformBounds(new Rect(e.RenderSize));
    private ScrollViewer? PageScroll => Settings.Sidebar == SidebarStyle.OneColumn ? NotebookScroll : Pages.Template?.FindName("Scroll", Pages) as ScrollViewer;

    private void Browse_Down(object sender, MouseButtonEventArgs e)
    {
        if (_grip != Grip.None) return;
        if (BookAt(e.OriginalSource) is { } book) { e.Handled = true; HoldBook(book, e.GetPosition(Browse)); return; }
        if (_section == null || Outward(e.OriginalSource).Any(x => x is ButtonBase or ScrollBar)) return;
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0, shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var p = PageAt(e.OriginalSource);
        if (p == null && (!InPageSpace(e.OriginalSource) || Pages.Items.Count == 0)) return;
        e.Handled = true; _gripFrom = e.GetPosition(Browse); _gripMoved = false; _gripPage = p;
        if (p == null)
        {
            _grip = Grip.Space; _gripBase = ctrl || shift ? ChosenPages : [];
            // Remembered as a place in the list, so the frame grows when the list scrolls.
            if (BandHost is { } host) _bandFrom = Browse.TransformToDescendant(host)?.Transform(_gripFrom) ?? default;
        }
        else
        {
            _grip = Grip.Page; _gripWasChosen = Pages.SelectedItems.Contains(p);
            if (shift)
            {
                var rows = Pages.Items.Cast<PageRef>().ToList(); int a = _rangeFrom == null ? -1 : rows.IndexOf(_rangeFrom); if (a < 0 && _current != null) a = rows.IndexOf(_current);
                int b = rows.IndexOf(p); if (a < 0) a = b;
                var range = rows.GetRange(Math.Min(a, b), Math.Abs(a - b) + 1); SelectPages(ctrl ? ChosenPages.Union(range) : range);
            }
            else
            {
                _rangeFrom = p;
                if (!_gripWasChosen) SelectPages(ctrl ? [.. ChosenPages, p] : [p]);
            }
            RowOf(p)?.Focus();
        }
        if (!Browse.CaptureMouse()) EndGrip();
    }

    private Visual? BandHost => Pages.Items.Count > 0 && Pages.ItemContainerGenerator.ContainerFromIndex(0) is { } first ? VisualTreeHelper.GetParent(first) as Visual : null;

    private void Browse_Move(object sender, MouseEventArgs e)
    {
        if (_grip == Grip.None) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndGrip(); return; }
        var at = e.GetPosition(Browse);
        if (!_gripMoved)
        {
            if ((at - _gripFrom).Length < 6) return;
            _gripMoved = true; Marks.Visibility = Visibility.Visible;
            foreach (UIElement m in Marks.Children) m.Visibility = Visibility.Collapsed;
            if (_grip == Grip.Page)
            {
                _gripTops = PageTree.Tops(_section!.Pages, ChosenPages); _gripMoving = [.. _gripTops.SelectMany(t => PageTree.Family(_section.Pages, t))];
                if (_gripMoving.Count == 0) { EndGrip(); return; }
                foreach (var p in _gripMoving) if (RowOf(p) is { } row) row.Opacity = 0.55;
            }
            else if (_grip == Grip.Book) _gripBook!.Opacity = 0.55;
            _gripTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(25), DispatcherPriority.Input, (_, _) => GripScroll(), Dispatcher);
        }
        FollowGrip(at);
    }

    /// <summary>Near the top and bottom the list scrolls along.</summary>
    private void GripScroll()
    {
        if ((_grip == Grip.Book ? NotebookScroll : PageScroll) is not { } s) return;
        var at = Mouse.GetPosition(Browse); var box = Place(s); double by = at.Y < box.Top + 22 ? -9 : at.Y > box.Bottom - 22 ? 9 : 0;
        if (by == 0 || at.X < box.Left || by < 0 && s.VerticalOffset <= 0 || by > 0 && s.VerticalOffset >= s.ScrollableHeight) return;
        s.ScrollToVerticalOffset(s.VerticalOffset + by); s.UpdateLayout(); FollowGrip(at);
    }

    private void FollowGrip(Point at) { if (_grip == Grip.Space) FollowBand(at); else if (_grip == Grip.Book) FollowBook(at); else FollowPages(at); }

    private static void Show(FrameworkElement mark, Rect? r)
    {
        mark.Visibility = r == null ? Visibility.Collapsed : Visibility.Visible; if (r is not { } b) return;
        System.Windows.Controls.Canvas.SetLeft(mark, b.X); System.Windows.Controls.Canvas.SetTop(mark, b.Y); mark.Width = b.Width; mark.Height = b.Height;
    }

    private void FollowBand(Point at)
    {
        if (BandHost is not { } host || PageScroll is not { } s) return;
        var frame = new Rect(host.TransformToAncestor(Browse).Transform(_bandFrom), at); var room = Place(Settings.Sidebar == SidebarStyle.OneColumn ? s : PageColumn);
        var hit = Pages.Items.Cast<PageRef>().Where(p => RowOf(p) is { } row && Place(row).IntersectsWith(frame)).ToList();
        SelectPages((Keyboard.Modifiers & ModifierKeys.Control) != 0 ? [.. _gripBase.Except(hit), .. hit.Except(_gripBase)] : _gripBase.Union(hit));
        frame.Intersect(room); Show(Band, frame.IsEmpty ? null : frame);
    }

    private void FollowPages(Point at)
    {
        _goal = null; Rect? into = null, gap = null; var levels = new Dictionary<PageRef, int>();
        var all = _section!.Pages; var column = Place(Pages);
        // A hand never moves perfectly up or down, so the first step needs a clear movement.
        double wide = Math.Max(Indent.Step, 17) * 1.3, dx = at.X - _gripFrom.X; int steps = Math.Sign(dx) * (int)((Math.Abs(dx) + wide * 0.35) / wide);
        if (Outward(Browse.InputHitTest(at)).OfType<Button>().FirstOrDefault(b => b.Tag is Section) is { } button)
        {
            if (button.Tag is Section other && other != _section) { _goal = new(other, null, -1, 0, null); into = Place(button); }
        }
        else if (Settings.Sidebar == SidebarStyle.OneColumn || at.X > Place(PageColumn).Left)
        {
            var rows = Pages.Items.Cast<PageRef>().ToList(); var still = rows.Where(p => !_gripMoving.Contains(p)).ToList();
            Rect Row(PageRef p) => RowOf(p) is { } r ? Place(r) : default;
            var over = rows.Find(p => at.Y < Row(p).Bottom); PageRef? above = null, below = null; bool own = false;
            if (over == null) above = still.LastOrDefault();
            else if (_gripMoving.Contains(over)) own = true;
            else
            {
                var r = Row(over); double part = (at.Y - r.Top) / Math.Max(1, r.Height); int n = still.IndexOf(over);
                if (over.Level < PageTree.Deepest && part is > 0.28 and < 0.72)
                {
                    _goal = new(null, null, PageTree.End(all, all.IndexOf(over)), over.Level + 1, over); into = r;
                }
                else if (part < 0.5) { below = over; above = n > 0 ? still[n - 1] : null; }
                else { above = over; below = still.ElementAtOrDefault(n + 1); }
            }
            if (_goal == null)
            {
                // Next to its own place nothing moves up or down: only sideways counts.
                int first = all.IndexOf(_gripTops[0]), to = below == null ? all.Count : all.IndexOf(below);
                bool together = all.FindLastIndex(_gripMoving.Contains) - first + 1 == _gripMoving.Count;
                if (own || together && to == first + _gripMoving.Count)
                {
                    levels = PageTree.Shifted(all, _gripTops, steps); if (levels.Any(l => l.Key.Level != l.Value)) _goal = new(null, steps, 0, 0, null);
                }
                else
                {
                    int most = above == null ? 0 : Math.Min(PageTree.Deepest, above.Level + 1), least = Math.Min(most, below?.Level ?? 0), level = Math.Clamp(_gripTops[0].Level + steps, least, most);
                    _goal = new(null, null, to, level, above is { Folded: true } && level > above.Level ? above : null);
                    double y = below != null && (above == null || over == below) ? Row(below).Top : above != null ? Row(above).Bottom : column.Top, x = column.Left + level * Indent.Step;
                    gap = new Rect(x, y - 4, Math.Max(10, column.Right - x), 8);
                }
            }
        }
        // Moving in or out shows on the rows themselves.
        foreach (var p in _gripMoving) if (RowOf(p) is { } row) { if (levels.TryGetValue(p, out int l)) row.Margin = new Thickness(l * Indent.Step, 0, 0, 0); else row.ClearValue(MarginProperty); }
        Show(IntoMark, into); Show(GapMark, gap);
        CountMark.Visibility = _gripMoving.Count > 1 ? Visibility.Visible : Visibility.Collapsed; CountText.Text = $"{_gripMoving.Count} pages";
        System.Windows.Controls.Canvas.SetLeft(CountMark, at.X + 14); System.Windows.Controls.Canvas.SetTop(CountMark, at.Y + 14);
    }

    private void Browse_Up(object sender, MouseButtonEventArgs e)
    {
        if (_grip == Grip.None) return;
        e.Handled = true;
        var (grip, moved, p, goal, tops) = (_grip, _gripMoved, _gripPage, _goal, _gripTops); bool was = _gripWasChosen; var (held, to) = (_gripBook?.Tag, _bookGoal);
        EndGrip();
        if (grip == Grip.Book)
        {
            if (moved) { if (to != null) DropBook(held!, to.Value); }
            else if (held is Section s && s != _section) OpenSection(s);
            return;
        }
        if (grip == Grip.Space)
        {
            if (!moved) SelectOpenPage();
            else if (ChosenPages is [.., var last]) RowOf(last)?.Focus();
            return;
        }
        if (moved) { if (goal != null) DropPages(tops, goal); return; }
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) return;
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) { if (was) SelectPages(ChosenPages.Where(x => x != p)); return; }
        SelectPages([p!]); OpenPage(_section!, p!); SideDone();
    }

    private void Browse_Lost(object sender, MouseEventArgs e) { if (e.OriginalSource == Browse) EndGrip(); }

    /// <summary>Ends dragging without moving anything.</summary>
    private void EndGrip()
    {
        if (_grip == Grip.None) return;
        _grip = Grip.None; _goal = null; _gripTimer?.Stop(); _gripTimer = null; Marks.Visibility = Visibility.Collapsed;
        foreach (var p in _gripMoving) if (RowOf(p) is { } row) { row.ClearValue(OpacityProperty); row.ClearValue(MarginProperty); }
        _gripBook?.ClearValue(OpacityProperty); _gripBook = null; _bookGoal = null;
        _gripMoving = []; _gripTops = [];
        if (Browse.IsMouseCaptured) Browse.ReleaseMouseCapture();
    }

    private void DropPages(List<PageRef> tops, Goal g)
    {
        var from = _section!; var moving = tops.SelectMany(t => PageTree.Family(from.Pages, t)).ToList();
        if (g.Steps is { } steps)
        {
            PageTree.Shift(from.Pages, tops, steps);
            // Moving into a closed page opens it, so nothing seems to vanish.
            foreach (var t in tops) PageTree.Above(from.Pages, t).ForEach(x => x.Folded = false);
        }
        else
        {
            if (g.Unfold != null) g.Unfold.Folded = false;
            PageTree.Move(from.Pages, tops, (g.Section ?? from).Pages, g.At, g.Level);
        }
        SaveList();
        if (g.Section != null)
        {
            if (_current != null && moving.Contains(_current)) _section = g.Section;
            Say($"{(moving.Count == 1 ? "Page" : $"{moving.Count} pages")} moved to {g.Section.Name}.");
        }
        ShowSidebar(g.Section == null);
        if (g.Section == null) { SelectPages(tops); UpdateLayout(); RowOf(tops[0])?.Focus(); }
    }

    // ---- dragging sections and notebooks -----------------------------------------------------------

    private FrameworkElement? _gripBook;
    /// <summary>The notebook a section goes into, or null when a notebook is moved, and the place in the list.</summary>
    private (Notebook? Book, int At)? _bookGoal;

    /// <summary>The row of a section or notebook, unless something on it has its own use, such as the plus.</summary>
    private static FrameworkElement? BookAt(object? source)
    {
        foreach (var d in Outward(source)) { if (d is FrameworkElement { Tag: Section or Notebook } row) return row; if (d is ButtonBase or ScrollBar or ListBoxItem) return null; }
        return null;
    }

    private void HoldBook(FrameworkElement row, Point at)
    {
        _grip = Grip.Book; _gripBook = row; _gripFrom = at; _gripMoved = false; row.Focus();
        if (!Browse.CaptureMouse()) EndGrip();
    }

    private void FollowBook(Point at)
    {
        _bookGoal = null; Rect? gap = null; var room = Place(NotebookScroll); var books = _library.Data.Notebooks; var what = _gripBook!.Tag;
        if (at.X > room.Left - 40 && at.X < room.Right + 60)
        {
            // Every place it could go, with its height on the screen.
            var rows = Notebooks.Children.OfType<FrameworkElement>().Where(x => x.Tag is Section or Notebook).ToList(); var places = new List<(Notebook? Book, int At, double Y)>();
            double end = Notebooks.Children.OfType<FrameworkElement>().Where(x => x.IsVisible).Select(x => Place(x).Bottom).DefaultIfEmpty(room.Top).Max(); Notebook? book = null; int n = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                if (what is Notebook) { if (rows[i].Tag is Notebook b) places.Add((null, books.IndexOf(b), Place(rows[i]).Top - 2)); continue; }
                if (rows[i].Tag is Notebook next) (book, n) = (next, 0); else n++;
                // Pages can be listed below the open section, and a new place is below them. The last place of a notebook keeps clear of the next one.
                places.Add((book, n, i + 1 == rows.Count ? end : rows[i + 1].Tag is Notebook ? Place(rows[i + 1]).Top - rows[i + 1].Margin.Top : Place(rows[i + 1]).Top));
            }
            if (what is Notebook) places.Add((null, books.Count, end));
            double y = Math.Clamp(at.Y, room.Top, room.Bottom); var best = places.MinBy(p => Math.Abs(p.Y - y));
            int now = what is Notebook m ? books.IndexOf(m) : best.Book?.Sections.IndexOf((Section)what) ?? -1;
            if (places.Count > 0 && !(now >= 0 && (best.At == now || best.At == now + 1))) { _bookGoal = (best.Book, best.At); gap = new Rect(room.Left + 2, Math.Clamp(best.Y, room.Top + 4, room.Bottom - 4) - 4, Math.Max(10, room.Width - 6), 8); }
        }
        Show(GapMark, gap); CountMark.Visibility = Visibility.Visible; CountText.Text = Short((what as Section)?.Name ?? ((Notebook)what).Name);
        System.Windows.Controls.Canvas.SetLeft(CountMark, at.X + 14); System.Windows.Controls.Canvas.SetTop(CountMark, at.Y + 14);
    }

    private void DropBook(object what, (Notebook? Book, int At) to)
    {
        if (what is Notebook n) { var all = _library.Data.Notebooks; int was = all.IndexOf(n); all.RemoveAt(was); all.Insert(to.At > was ? to.At - 1 : to.At, n); }
        else if (what is Section s && to.Book is { } book && _library.Data.Notebooks.Find(x => x.Sections.Contains(s)) is { } from)
        {
            int was = from.Sections.IndexOf(s); from.Sections.RemoveAt(was); book.Sections.Insert(from == book && to.At > was ? to.At - 1 : to.At, s);
            if (from != book) Say($"{s.Name} moved to {book.Name}.");
        }
        SaveList(); ShowSidebar(true); BookRow(what)?.Focus();
    }
}
