using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace BanaNotes;

/// <summary>The File page: new things, export, print, backup and the bin.</summary>
public partial class MainWindow
{
    internal enum Scope { Page, Pages, Section, Notebook }
    /// <summary>What was chosen in the list when the File page was opened.</summary>
    private List<PageRef> _chosen = [];

    private void File_Click(object sender, RoutedEventArgs e) => OpenFile("New");

    /// <param name="chosen">Starts with the chosen pages instead of the open one.</param>
    internal void OpenFile(string entry, bool chosen = false)
    {
        _chosen = WithHidden(ChosenPages);
        Options.IsOpen = false; Canvas.CancelGesture(); Canvas.StopPicking(null); Canvas.EndCrop(false); Canvas.CommitText(); SaveNow();
        FileMenu.Children.Clear();
        void Entry(string icon, string label, string tip, Action run)
        {
            var b = new IconButton { Icon = icon, Label = label, ToolTip = tip, On = label == entry, HorizontalContentAlignment = HorizontalAlignment.Left, Style = (Style)FindResource("FileEntry") };
            b.Click += (_, _) => run(); FileMenu.Children.Add(b);
        }
        Entry("back", "Back to notes", "Back to notes (Esc)", CloseFile);
        FileMenu.Children.Add(new Border { Height = Look.Size(18, 12, 6) });
        Entry("plus", "New", "New page, section or notebook", () => OpenFile("New"));
        Entry("import", "Import", "Bring in notes from OneNote", () => OpenFile("Import"));
        Entry("export", "Export", "Save as PDF, picture or OneNote file", () => OpenFile("Export"));
        Entry("print", "Print", "Print (Ctrl+P)", () => OpenFile("Print"));
        Entry("box", "Backup", "Keep a copy of all notes", () => OpenFile("Backup"));
        Entry("agent", "AI agents", "Let AI programs work with your notes", () => OpenFile("AI agents"));
        Entry("trash", $"Bin ({_library.Data.Bin.Count})", "Deleted pages, sections and notebooks", () => { OpenBin(); OpenFile(entry); });
        DropSheets();
        FileBody.Content = _busy != null && entry is "Import" or "Export" && _busyPanel != null ? _busyPanel : entry switch { "Export" => SheetPanel(false, chosen), "Print" => SheetPanel(true, chosen), "Backup" => BackupPanel(), "AI agents" => AgentPanel(), "Import" => ImportPanel(), _ => NewPanel() };
        FilePage.Visibility = Visibility.Visible;
        ((UIElement)FileMenu.Children[0]).Focus();
    }

    internal void CloseFile()
    {
        if (FilePage.Visibility != Visibility.Visible) return;
        FilePage.Visibility = Visibility.Collapsed; FileBody.Content = null; DropSheets(); Canvas.ReturnFocus();
    }

    private static TextBlock Title2(string t) => new() { Text = t, FontSize = Look.Size(28, 25, 21), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, Look.Size(22, 16, 10)) };
    private static IconButton Big(string icon, string label, string tip, Action run, bool main = false)
    {
        var b = new IconButton { Icon = icon, Label = label, ToolTip = tip, On = main, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, Look.Size(8, 4, 2)) };
        b.Click += (_, _) => run(); return b;
    }

    // ---- new and backup ------------------------------------------------------------------------

    private UIElement NewPanel()
    {
        void Do(Action a) { CloseFile(); a(); }
        var p = new StackPanel { Children = { Title2("New") } };
        if (_section != null)
        {
            p.Children.Add(Big("paper", "Page", $"In the section {_section.Name} (Ctrl+N)", () => Do(NewPage)));
            p.Children.Add(Big("pdf", "Page from a PDF…", "Makes a page for each PDF you choose", () => Do(PagesFromPdf)));
        }
        if (_library.Data.Notebooks.FirstOrDefault(n => n.Sections.Contains(_section!)) is { } nb) p.Children.Add(Big("folder", $"Section in {nb.Name}…", "Sections hold pages", () => Do(() => NewSection(nb))));
        p.Children.Add(Big("book", "Notebook…", "Notebooks hold sections", () => Do(() => NewNotebook_Click(this, new RoutedEventArgs()))));
        return p;
    }

    private async void PagesFromPdf()
    {
        var d = new OpenFileDialog { Filter = "PDF files|*.pdf", Multiselect = true };
        if (d.ShowDialog(this) != true) return;
        foreach (var f in d.FileNames)
        {
            if (_section == null) return;
            OpenPage(_section, AddPageBelow(_current));
            Canvas.Page!.SetTitle(Path.GetFileNameWithoutExtension(f)); Canvas.ShowTitle(); RefreshPageNames();
            await Canvas.InsertFilesAsync([f]);
        }
    }

    private async void Backup()
    {
        if (_busy != null) { Say("Wait until OneNote is done, so that the backup is complete."); return; }
        var d = new SaveFileDialog { Filter = "Zip files|*.zip", FileName = $"BanaNotes backup {DateTime.Now:yyyy-MM-dd}.zip" };
        if (d.ShowDialog(this) != true) return;
        Say("Saving the backup…");
        try { await BackupTo(d.FileName); Say("Backup saved: " + Path.GetFileName(d.FileName)); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Say("The backup couldn't be saved. " + x.Message); }
    }

    internal async Task BackupTo(string file)
    {
        Canvas.CommitText(); SaveNow(); SaveList(); await _saving;
        var root = _library.Root;
        await Task.Run(() =>
        {
            var part = file + ".part";
            try
            {
                using (var zip = ZipFile.Open(part, ZipArchiveMode.Create))
                    foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                    {
                        var name = Path.GetRelativePath(root, f).Replace('\\', '/');
                        // The search index is rebuilt by itself, and location.txt only makes sense on this PC.
                        if (name.StartsWith("index/") || name is "error.log" or "error.log.old" or "location.txt" or "backup.json" || name.EndsWith(".part") || Path.GetFullPath(f) == Path.GetFullPath(file)) continue;
                        zip.CreateEntryFromFile(f, name, CompressionLevel.Fastest);
                    }
                File.Move(part, file, true);
            }
            finally { File.Delete(part); }
        });
    }

    // ---- export and print ---------------------------------------------------------------------------

    /// <summary>A PDF in the temporary folder that the preview shows and that is then saved or printed.</summary>
    private string? _sheets;
    private int _sheetsVersion;
    private static string SheetFolder => Path.Combine(Path.GetTempPath(), "BanaNotes");

    private void DropSheets()
    {
        _sheetsVersion++;
        if (_sheets is { } f) { _sheets = null; Pdf.Forget(f); try { File.Delete(f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    private static void ClearOldSheets()
    {
        try { foreach (var f in Directory.Exists(SheetFolder) ? Directory.GetFiles(SheetFolder) : []) if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-1)) File.Delete(f);
            foreach (var d in Directory.Exists(SheetFolder) ? Directory.GetDirectories(SheetFolder) : []) if (Directory.GetCreationTime(d) < DateTime.Now.AddDays(-1)) Directory.Delete(d, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private List<PageRef> PagesIn(Scope s) => s switch
    {
        Scope.Page => _current == null ? [] : [_current],
        Scope.Pages => _chosen,
        Scope.Section => _section?.Pages.ToList() ?? [],
        _ => _library.Data.Notebooks.FirstOrDefault(n => n.Sections.Contains(_section!))?.Sections.SelectMany(x => x.Pages).ToList() ?? []
    };

    private Task<List<PageFile>> Gather(Scope scope, bool paper) => Gather(PagesIn(scope), paper);

    private async Task<List<PageFile>> Gather(IReadOnlyList<PageRef> pages, bool paper)
    {
        SaveNow(); await _saving;
        var list = new List<PageFile>();
        foreach (var p in pages)
        {
            // Text layouts cached on the live items belong to this thread, so the export works on its own copy.
            var json = _open.TryGetValue(p.Id, out var live) ? System.Text.Json.JsonSerializer.Serialize(live.Snapshot(), Library.Json) : null;
            var f = await Task.Run(() => json != null ? System.Text.Json.JsonSerializer.Deserialize<PageFile>(json, Library.Json) : _library.OpenPage(p.Id)?.Snapshot());
            if (f == null) continue;
            // On dark paper the ink is usually light, so its colour has to stay.
            if (!paper) f.Paper = f.Paper.IsDark ? f.Paper with { Kind = PaperKind.Blank } : new Paper();
            list.Add(f);
        }
        var used = list.Where(f => f.Items.Length > 0 || f.Title.Trim() != "").ToList();
        return used.Count > 0 ? used : list.Take(1).ToList();
    }

    private UIElement SheetPanel(bool print, bool chosen)
    {
        var left = new StackPanel { Width = Look.Size(330, 300, 270), Children = { Title2(print ? "Print" : "Export") } };
        if (_current == null) { left.Children.Add(Note("Open a page first.")); return left; }

        var scope = chosen && _chosen.Count > 0 ? Scope.Pages : Scope.Page; string kind = "a4"; bool paper = true; int shown = 0, count = 0;
        var image = new Image { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, MaxHeight = Math.Max(260, ActualHeight - 210), MaxWidth = Math.Clamp(ActualWidth - 700, 240, 620) };
        var frame = new Border { Child = image, Background = Brushes.White, BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left };
        frame.SetResourceReference(Border.BorderBrushProperty, "Line");
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        var back = new IconButton { Icon = "back", ToolTip = "Previous sheet" }; var next = new IconButton { Icon = "back", ToolTip = "Next sheet", RenderTransform = new ScaleTransform(-1, 1), RenderTransformOrigin = new Point(0.5, 0.5) };
        var turn = new StackPanel { Orientation = Orientation.Horizontal, Children = { back, label, next }, Margin = new Thickness(0, 0, 0, 8) };
        var go = Big(print ? "print" : "export", print ? "Print…" : "Save…", print ? "Choose a printer" : "Choose where to save it", () => { }, true);
        go.Margin = new Thickness(0, Look.Size(24, 18, 12), 0, 0);

        void Turn(int to)
        {
            if (_sheets is not { } f || count == 0) return;
            shown = Math.Clamp(to, 0, count - 1); back.IsEnabled = shown > 0; next.IsEnabled = shown < count - 1;
            label.Text = count == 1 ? "1 sheet" : $"Sheet {shown + 1} of {count}";
            var s = Pdf.PageSizes(f)[shown]; double k = Math.Min(1200 / s.Width, 1700 / s.Height);
            try { image.Source = Pdf.Render(f, shown, new Rect(0, 0, 1, 1), s.Width * k, s.Height * k); } catch (InvalidDataException) { image.Source = null; }
        }

        async void Make()
        {
            DropSheets(); int mine = _sheetsVersion;
            go.IsEnabled = back.IsEnabled = next.IsEnabled = false; label.Text = "Preparing…";
            var turned = Settings.SheetTurn; var file = Path.Combine(SheetFolder, Guid.NewGuid().ToString("N") + ".pdf");
            try
            {
                var pages = await Gather(scope, paper);
                if (mine != _sheetsVersion) return;
                await Task.Run(() => { Directory.CreateDirectory(SheetFolder); PdfExport.Save(pages, _library.AssetPath, file, kind == "a4", turned); });
                if (mine != _sheetsVersion) { File.Delete(file); return; }
                _sheets = file; count = Pdf.PageSizes(file).Count; go.IsEnabled = count > 0; Turn(0);
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException or InvalidDataException) { if (mine == _sheetsVersion) label.Text = "This can't be prepared. " + x.Message; }
        }

        var how = new StackPanel();
        void ShowHow()
        {
            how.Children.Clear();
            if (!print) ShowKinds();
            if (!print && kind != "a4") return;
            how.Children.Add(Head("Direction"));
            how.Children.Add(Choices([("Portrait", SheetTurn.Portrait), ("Landscape", SheetTurn.Landscape), ("Automatic", SheetTurn.Automatic)], Settings.SheetTurn, v => { Settings.SheetTurn = v; SaveList(); ShowHow(); Make(); }));
            if (Settings.SheetTurn == SheetTurn.Automatic) how.Children.Add(Note("Each page gets what suits it: landscape for slides and wide notes, portrait for the rest."));
        }
        void ShowKinds()
        {
            if (scope != Scope.Page && kind == "png") kind = "a4";
            var options = new List<(string, string)> { ("PDF, A4 sheets", "a4"), ("PDF, one long page", "long") };
            if (scope == Scope.Page) options.Add(("Picture (PNG)", "png"));
            if (OneNoteApp.Installed) options.Add(("OneNote file", "one"));
            how.Children.Add(Head("As")); how.Children.Add(Choices(options, kind, v => { kind = v; ShowHow(); Make(); }));
        }
        var book = _library.Data.Notebooks.FirstOrDefault(n => n.Sections.Contains(_section!));
        left.Children.Add(Head("What", true));
        left.Children.Add(Choices([("This page", Scope.Page), .. _chosen.Count > 1 || scope == Scope.Pages ? new[] { (_chosen.Count == 1 ? "The chosen page" : $"{_chosen.Count} chosen pages", Scope.Pages) } : [], ($"All of {Short(_section!.Name)}", Scope.Section), ($"Notebook {Short(book?.Name ?? "")}", Scope.Notebook)], scope, v => { scope = v; ShowHow(); Make(); }));
        ShowHow(); left.Children.Add(how);
        var check = new CheckBox { Content = "Page colour and lines", IsChecked = true, Margin = new Thickness(0, 14, 0, 0) };
        check.SetResourceReference(ForegroundProperty, "Ink"); check.Click += (_, _) => { paper = check.IsChecked == true; Make(); };
        left.Children.Add(check); left.Children.Add(go);

        back.Click += (_, _) => Turn(shown - 1); next.Click += (_, _) => Turn(shown + 1);
        go.Click += (_, _) => { if (_sheets is { } f) { if (print) Print(f, count); else if (kind == "one") SaveForOneNote(scope); else SaveSheets(f, count, scope, kind == "png"); } };
        Make();
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { left, new StackPanel { Margin = new Thickness(36, 0, 0, 0), Children = { turn, frame } } } };
    }

    private static string Short(string s) => s.Length <= 22 ? s : s[..21] + "…";

    private void SaveSheets(string sheets, int count, Scope scope, bool picture)
    {
        var title = scope switch { Scope.Page => Canvas.Page?.Title ?? "", Scope.Pages => _chosen.FirstOrDefault()?.Title ?? "", Scope.Section => _section?.Name ?? "", _ => _library.Data.Notebooks.FirstOrDefault(n => n.Sections.Contains(_section!))?.Name ?? "" };
        var name = string.Concat((title == "" ? "Untitled page" : title).Split(Path.GetInvalidFileNameChars())).Trim();
        var d = new SaveFileDialog { Filter = picture ? "PNG pictures|*.png" : "PDF files|*.pdf", FileName = (name == "" ? "Notes" : name) + (picture ? ".png" : ".pdf") };
        if (d.ShowDialog(this) != true) return;
        try
        {
            if (picture) SavePictures(sheets, count, d.FileName); else File.Copy(sheets, d.FileName, true);
            Say("Saved " + Path.GetFileName(d.FileName) + ".");
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or InvalidDataException) { Say("It couldn't be saved. If the file is open in another program, close it there first."); }
    }

    internal static void SavePictures(string sheets, int count, string file)
    {
        for (int i = 0; i < count; i++)
        {
            var s = Pdf.PageSizes(sheets)[i]; double k = Math.Min(2, 12000 / Math.Max(s.Width, s.Height));
            var to = i == 0 ? file : Path.Combine(Path.GetDirectoryName(file)!, $"{Path.GetFileNameWithoutExtension(file)} {i + 1}.png");
            File.WriteAllBytes(to, Pictures.ToPng(Pdf.Render(sheets, i, new Rect(0, 0, 1, 1), s.Width * k, s.Height * k)));
        }
    }

    private void Print(string sheets, int count)
    {
        var d = new PrintDialog { UserPageRangeEnabled = count > 1, MinPage = 1, MaxPage = (uint)count, PageRange = new PageRange(1, count) };
        try
        {
            var sizes = Pdf.PageSizes(sheets);
            if (sizes.All(s => s.Width > s.Height)) d.PrintTicket.PageOrientation = System.Printing.PageOrientation.Landscape;
            if (d.ShowDialog() != true) return;
            var (from, to) = d.PageRangeSelection == PageRangeSelection.UserPages ? (Math.Max(1, d.PageRange.PageFrom), Math.Min(count, d.PageRange.PageTo)) : (1, count);
            Mouse.OverrideCursor = Cursors.Wait;
            d.PrintDocument(new SheetPrinter(sheets, from - 1, to - from + 1, new Size(d.PrintableAreaWidth, d.PrintableAreaHeight)), "BanaNotes");
            Say("Sent to the printer.");
        }
        catch (Exception x) when (x is System.Printing.PrintSystemException or IOException or InvalidDataException or InvalidOperationException) { Say("Printing didn't work. " + x.Message); }
        finally { Mouse.OverrideCursor = null; }
    }
}

/// <summary>Hands the sheets of a PDF to a printer, one at a time and at 300 dots per inch.</summary>
internal sealed class SheetPrinter(string file, int first, int count, Size paper) : System.Windows.Documents.DocumentPaginator
{
    public override bool IsPageCountValid => true;
    public override int PageCount => count;
    public override Size PageSize { get; set; } = paper;
    public override System.Windows.Documents.IDocumentPaginatorSource? Source => null;

    public override System.Windows.Documents.DocumentPage GetPage(int n)
    {
        var s = Pdf.PageSizes(file)[first + n];
        // A lying sheet among upright ones is turned, so it fills the paper too.
        bool turned = s.Width > s.Height && PageSize.Width < PageSize.Height; var room = turned ? new Size(PageSize.Height, PageSize.Width) : PageSize;
        double k = Math.Min(1, Math.Min(room.Width / s.Width, room.Height / s.Height)), dots = k * 300 / 96;
        var picture = Pdf.Render(file, first + n, new Rect(0, 0, 1, 1), s.Width * dots, s.Height * dots);
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen())
        {
            if (turned) dc.PushTransform(new MatrixTransform(0, 1, -1, 0, PageSize.Width, 0));
            dc.DrawImage(picture, new Rect((room.Width - s.Width * k) / 2, (room.Height - s.Height * k) / 2, s.Width * k, s.Height * k));
        }
        return new System.Windows.Documents.DocumentPage(v, PageSize, new Rect(PageSize), new Rect(PageSize));
    }
}
