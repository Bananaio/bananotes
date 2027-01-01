using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace BanaNotes;

/// <summary>Import and export with OneNote, on the File page.</summary>
public partial class MainWindow
{
    /// <summary>Set while OneNote is working for BanaNotes; cancelling it stops at the next page.</summary>
    private CancellationTokenSource? _busy;
    private bool _closeAfter;
    internal static TimeSpan BusyLook = TimeSpan.FromSeconds(5);
    internal void StuckForTest(bool on) { if (on) { OpenFile("Import"); Busy("Import", "Asking OneNote for its notebooks…"); } else { _busy = null; _busyPanel = null; _closeAfter = false; } }
    internal bool WaitToCloseForTest() => WaitToClose();
    /// <summary>Shows how far OneNote is. It is found again under Import and Export after writing notes in the meantime.</summary>
    private UIElement? _busyPanel;
    private bool Watching => FilePage.Visibility == Visibility.Visible && _busyPanel != null && FileBody.Content == _busyPanel;

    /// <summary>True when closing has to wait for a moment, so that OneNote isn't left with a half-made notebook.</summary>
    private bool WaitToClose()
    {
        // Closing a second time always works: OneNote may be stuck, for example on a question in its own window.
        if (_busy == null || _closeAfter) return false;
        _busy.Cancel(); _closeAfter = true; Say("Stopping OneNote first. BanaNotes then closes by itself. Close it again if you don't want to wait."); return true;
    }

    /// <summary>OneNote is done. Returns true when the window is closing now.</summary>
    private bool Finished()
    {
        _busy = null; _busyPanel = null;
        if (_closeAfter) Close();
        return _closeAfter;
    }

    private static TextBlock Wide(string text) { var t = Note(text); t.MaxWidth = 520; t.HorizontalAlignment = HorizontalAlignment.Left; t.Margin = new Thickness(0, 0, 0, 16); return t; }

    private UIElement ImportPanel()
    {
        var body = new StackPanel { Children = { Title2("Import") } };
        if (!OneNoteApp.Installed)
        {
            body.Children.Add(Wide("OneNote notes are read through the OneNote desktop app, and that isn't installed on this PC. PDFs and pictures can be dropped onto a page or added on the Insert tab."));
            return body;
        }
        body.Children.Add(Wide("Copies pages out of the OneNote app on this PC into a new notebook. Your notes in OneNote stay as they are, and BanaNotes doesn't go online for this."));
        body.Children.Add(Big("book", "Choose from OneNote…", "Shows the notebooks that are open in OneNote", () => _ = ReadOneNote(null), true));
        body.Children.Add(Big("folder", "Open a OneNote file…", "A .one or .onepkg file", () =>
        {
            var d = new OpenFileDialog { Filter = "OneNote files|*.one;*.onepkg" };
            if (d.ShowDialog(this) == true) _ = ReadOneNote(d.FileName);
        }));
        return body;
    }

    /// <summary>A panel with one line of text and a Stop button, shown while OneNote works.</summary>
    private (TextBlock text, CancellationToken stop) Busy(string title, string first, string? more = null)
    {
        _busy = new CancellationTokenSource(); var mine = _busy;
        var text = Wide(first); AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        var stop = Big("close", "Stop", "Stops after the current page", () => { mine.Cancel(); text.Text = "Stopping…"; });
        var body = new StackPanel { Children = { Title2(title), text } };
        if (more != null) body.Children.Add(Wide(more));
        var hint = Wide("OneNote is taking a while. Look whether it shows a question in its own window."); hint.Visibility = Visibility.Collapsed; body.Children.Add(hint);
        body.Children.Add(stop); FileBody.Content = _busyPanel = body;
        // Only when nothing has moved for a while, since full pages take their time.
        var said = text.Text; int same = 0; var watch = new System.Windows.Threading.DispatcherTimer { Interval = BusyLook };
        watch.Tick += (_, _) => { if (_busy != mine) { watch.Stop(); return; } same = text.Text == said ? same + 1 : 0; said = text.Text; hint.Visibility = same >= 5 ? Visibility.Visible : Visibility.Collapsed; }; watch.Start();
        return (text, _busy.Token);
    }

    private static void Tidy(string? folder)
    {
        for (int i = 0; folder != null && i < 12; i++)
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); return; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(250); }
    }

    /// <summary>Lists what is in OneNote, or in a OneNote file, to choose from.</summary>
    internal bool IsBusyWithOneNote => _busy != null;
    internal async Task ReadOneNote(string? file)
    {
        OpenFile("Import"); var (_, stop) = Busy("Import", file == null ? "Asking OneNote for its notebooks…" : "Opening the file with OneNote…");
        string? work = file == null ? null : Path.Combine(Path.GetTempPath(), "BanaNotes", "onenote-" + Guid.NewGuid().ToString("N"));
        try
        {
            var books = await Task.Run(() =>
            {
                using var on = new OneNoteApp();
                if (file == null) return OneNoteImport.Tree(on);
                var id = OneNoteImport.OpenFile(on, file, work!);
                try { return OneNoteImport.Tree(on, id); } finally { on.Close(id); }
            });
            await Task.Run(() => Tidy(work));
            bool watching = Watching; if (Finished() || !watching) return;
            if (stop.IsCancellationRequested) OpenFile("Import"); else FileBody.Content = ChoicePanel(books, file);
        }
        // Whatever went wrong, BanaNotes must not go on believing that OneNote is busy: it couldn't be closed any more.
        catch (Exception x)
        {
            await Task.Run(() => Tidy(work));
            bool watching = Watching; if (Finished()) return;
            if (watching) OpenFile("Import"); Say(x.Message);
        }
    }

    internal UIElement ChoicePanel(List<OneNoteEntry> books, string? file)
    {
        var body = new StackPanel { Children = { Title2("Import") } };
        if (books.Count == 0) { body.Children.Add(Wide("There are no notebooks here. In OneNote, open the notebook you need, wait until its pages show, then try again.")); body.Children.Add(Big("back", "Back", "Back to the start of the import", () => OpenFile("Import"))); return body; }
        body.Children.Add(Wide("Choose what to copy. For a first try, a few different pages are enough."));
        var go = Big("import", "Import", "Copies the chosen pages into a new notebook", () => { }, true); go.Margin = new Thickness(0, 18, 0, 0);
        // Every tick shown knows how to match the choice, so opened sections stay open when something else changes.
        var ticks = new List<Action>();
        void Count()
        {
            foreach (var t in ticks) t();
            int n = books.SelectMany(b => b.Children).SelectMany(s => s.Children).Count(p => p.Chosen);
            go.IsEnabled = n > 0; go.Label = n == 0 ? "Import" : n == 1 ? "Import 1 page" : $"Import {n} pages";
        }
        foreach (var b in books)
        {
            var pages = b.Children.SelectMany(s => s.Children).ToList();
            body.Children.Add(Branch(b.Name, pages, 0, books.Count == 1 || b.Children.Count <= 3, null, into =>
            {
                foreach (var s in b.Children)
                    into.Children.Add(Branch(s.Name, s.Children, 1, false, s.Problem, rows =>
                    {
                        foreach (var p in s.Children)
                        {
                            var c = Tick(p.Name, p.Chosen, 3.2 + Math.Min(p.Level, 2) * 0.8, on => { p.Chosen = on; Count(); });
                            ticks.Add(() => c.IsChecked = p.Chosen); rows.Children.Add(c);
                        }
                    }));
            }));
        }
        go.Click += (_, _) => RunImport(books, file); Count();
        body.Children.Add(go);
        return body;

        CheckBox Tick(string name, bool? on, double depth, Action<bool> change)
        {
            var c = new CheckBox { Content = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 460 }, IsChecked = on, Margin = new Thickness(26 * depth, 4, 0, 4), HorizontalAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(c, name); c.SetResourceReference(ForegroundProperty, "Ink"); c.Click += (_, _) => change(c.IsChecked == true);
            return c;
        }

        // A notebook or section with an arrow. Its rows are made when it is opened first, since there can be thousands of pages.
        StackPanel Branch(string name, List<OneNoteEntry> pages, int depth, bool open, string? problem, Action<StackPanel> fill)
        {
            var rows = new StackPanel { Visibility = Visibility.Collapsed }; bool full = false;
            var arrow = new IconButton { Icon = "back", ToolTip = "Show or hide " + name, Width = 24, Height = 24, Padding = new Thickness(3), Margin = new Thickness(26 * depth - 2, 0, 2, 0), RenderTransformOrigin = new Point(0.5, 0.5), IsEnabled = pages.Count > 0 };
            CheckBox check = null!;
            void Mark() { int n = pages.Count(p => p.Chosen); check.IsChecked = n == 0 ? false : n == pages.Count ? true : null; }
            void Show(bool on) { if (on && !full) { fill(rows); full = true; } rows.Visibility = on ? Visibility.Visible : Visibility.Collapsed; arrow.RenderTransform = new System.Windows.Media.RotateTransform(on ? -90 : 180); }
            check = Tick(name + (problem != null ? $"  ({problem})" : $"  ({pages.Count})"), false, 0, on => { foreach (var p in pages) p.Chosen = on; Count(); });
            check.IsEnabled = pages.Count > 0; AutomationProperties.SetName(check, name); Mark(); ticks.Add(Mark);
            arrow.Click += (_, _) => Show(rows.Visibility != Visibility.Visible); Show(open && pages.Count > 0);
            return new StackPanel { Children = { new StackPanel { Orientation = Orientation.Horizontal, Children = { arrow, check } }, rows } };
        }
    }

    private async void RunImport(List<OneNoteEntry> books, string? file)
    {
        int all = books.SelectMany(b => b.Children).SelectMany(s => s.Children).Count(p => p.Chosen);
        var (text, stop) = Busy("Import", "Starting…", "OneNote hands over about 60 pen strokes a second, so full pages take a while. You can go back to your notes and keep writing in the meantime.");
        string? work = file == null ? null : Path.Combine(Path.GetTempPath(), "BanaNotes", "onenote-" + Guid.NewGuid().ToString("N"));
        OneNoteImport.Result? result = null; string? problem = null;
        try
        {
            result = await Task.Run(() =>
            {
                using var on = new OneNoteApp(); string? id = file == null ? null : OneNoteImport.OpenFile(on, file, work!);
                try { return OneNoteImport.Run(on, id == null ? books : OneNoteImport.Same(books, OneNoteImport.Tree(on, id)), _library, (n, name) => Dispatcher.BeginInvoke(() => { if (!stop.IsCancellationRequested) text.Text = $"Page {n + 1} of {all}: {name}"; }), stop); }
                finally { if (id != null) on.Close(id); }
            });
        }
        catch (Exception x) { problem = x.Message; }
        await Task.Run(() => Tidy(work));
        bool watching = Watching;
        if (result != null) AddImported(result);
        if (Finished()) return;
        if (result == null) { if (watching) OpenFile("Import"); Say(problem ?? ""); }
        else if (watching) FileBody.Content = ImportedPanel(result);
        else Say(result.Pages == 0 ? "Nothing was imported." : $"{result.Pages} pages from OneNote are in {string.Join(" and ", result.Notebooks.Select(b => b.Name))}.");
    }

    internal void AddImported(OneNoteImport.Result r) { _library.Data.Notebooks.AddRange(r.Notebooks); SaveList(); ShowSidebar(); }

    internal UIElement ImportedPanel(OneNoteImport.Result r)
    {
        var body = new StackPanel { Children = { Title2(r.Pages == 0 ? "Nothing was imported" : r.Pages == 1 ? "1 page imported" : $"{r.Pages} pages imported") } };
        if (r.Notebooks.SelectMany(b => b.Sections).FirstOrDefault() is { } s)
        {
            body.Children.Add(Wide("They are in " + string.Join(" and ", r.Notebooks.Select(b => b.Name)) + "."));
            body.Children.Add(Big("book", "Look at them", "Opens the first page", () => { CloseFile(); OpenPage(s, s.Pages[0]); }, true));
        }
        if (r.Notes.Count > 0)
        {
            body.Children.Add(Head(r.Pages == 0 ? "Why" : "What is different from OneNote"));
            // The same remark for many pages is said once.
            foreach (var g in r.Notes.GroupBy(n => n.Note).Take(60))
            {
                var pages = g.Select(n => n.Page).Distinct().ToList();
                var t = Wide($"{g.Key}\n{string.Join(", ", pages.Take(6))}{(pages.Count > 6 ? $" and {pages.Count - 6} more" : "")}"); t.Margin = new Thickness(0, 0, 0, 10); body.Children.Add(t);
            }
        }
        return body;
    }

    private async void SaveForOneNote(Scope scope)
    {
        var book = _library.Data.Notebooks.FirstOrDefault(n => n.Sections.Contains(_section!)); bool whole = scope == Scope.Notebook;
        var name = OneNoteWriter.FileName(scope switch { Scope.Page => Canvas.Page?.Title ?? "", Scope.Pages => _chosen.FirstOrDefault()?.Title ?? "", Scope.Section => _section?.Name ?? "", _ => book?.Name ?? "" }, "Notes");
        var d = new SaveFileDialog { Filter = whole ? "OneNote notebook|*.onepkg" : "OneNote section|*.one", FileName = name + (whole ? ".onepkg" : ".one") };
        if (d.ShowDialog(this) != true) return;
        await SaveOneNoteFile(scope, d.FileName);
    }

    internal async Task SaveOneNoteFile(Scope what, string file)
    {
        string? problem = null; var (text, stop) = Busy("Export", "Preparing the pages…");
        try
        {
            var book = _library.Data.Notebooks.First(n => n.Sections.Contains(_section!));
            var levels = book.Sections.SelectMany(s => s.Pages).ToDictionary(p => p.Id, p => p.Level);
            var parts = new List<(string, IReadOnlyList<PageFile>)>();
            foreach (var s in what == Scope.Notebook ? book.Sections : [_section!])
            {
                var pages = await Gather(what == Scope.Page ? [_current!] : what == Scope.Pages ? _chosen : s.Pages, true);
                if (pages.Count > 0) parts.Add((s.Name, pages));
            }
            int all = parts.Sum(p => p.Item2.Count);
            await Task.Run(() => OneNoteWriter.Save(parts, book.Name, _library.AssetPath, file, what == Scope.Notebook, n => Dispatcher.BeginInvoke(() => { if (!stop.IsCancellationRequested) text.Text = $"Page {n} of {all}"; }), stop, id => levels.GetValueOrDefault(id)));
        }
        catch (OperationCanceledException) { problem = "Stopped. No file was saved."; }
        catch (Exception x) { problem = "The OneNote file couldn't be saved. " + x.Message; }
        bool watching = Watching; if (Finished()) return;
        if (watching) OpenFile("Export"); Say(problem ?? "Saved " + Path.GetFileName(file) + ".");
    }
}
