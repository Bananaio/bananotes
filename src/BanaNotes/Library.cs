using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BanaNotes;

public sealed class PageRef
{
    public Guid Id { get; set; }
    public string Title { get; set; } = "";
    public DateTime Created { get; set; }
    /// <summary>How far the page is indented, 0 to 2. See PageTree.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Level { get; set; }
    /// <summary>The pages inside this one are hidden in the list.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Folded { get; set; }

    // For the list on screen.
    [JsonIgnore] public bool HasPages { get; set; }
    /// <summary>The open page is hidden inside this one.</summary>
    [JsonIgnore] public bool HoldsOpenPage { get; set; }
}
public sealed class Section { public Guid Id { get; set; } = Guid.NewGuid(); public string Name { get; set; } = ""; public string Color { get; set; } = "#3E7C4F"; [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Texture? Texture { get; set; } public List<PageRef> Pages { get; set; } = []; }
public sealed class Notebook
{
    public Guid Id { get; set; } = Guid.NewGuid(); public string Name { get; set; } = "";
    /// <summary>Null for no colour.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Color { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Texture? Texture { get; set; }
    public List<Section> Sections { get; set; } = [];
}

/// <summary>Something in the bin. Exactly one of Notebook, Section and Page is set.</summary>
public sealed class BinEntry
{
    public DateTime Deleted { get; set; }
    public Guid ParentId { get; set; }
    public string ParentName { get; set; } = "";
    public Notebook? Notebook { get; set; }
    public Section? Section { get; set; }
    public PageRef? Page { get; set; }
    /// <summary>The pages that were inside Page.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<PageRef>? Inside { get; set; }

    [JsonIgnore] public string Name => Notebook?.Name ?? Section?.Name ?? (Page!.Title == "" ? "Untitled page" : Page.Title);
    [JsonIgnore] public string Kind => Notebook != null ? "Notebook" : Section != null ? "Section" : Inside == null ? "Page" : $"Page with {Inside.Count} inside";
    [JsonIgnore]
    public IEnumerable<PageRef> Pages => Page != null ? [Page, .. Inside ?? []]
        : Section != null ? Section.Pages : Notebook!.Sections.SelectMany(s => s.Pages);
}

public sealed class LibraryFile
{
    public int Format { get; set; } = 1;
    public List<Notebook> Notebooks { get; set; } = [];
    public List<BinEntry> Bin { get; set; } = [];
    public Guid LastPage { get; set; }
    public bool CleanUpAssets { get; set; }
}

public sealed class PenPreset
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Color { get; set; } = "#1B1B1B";
    public double Width { get; set; } = 2;
    public bool Highlighter { get; set; }
    public bool Pressure { get; set; } = true;
    /// <summary>A picture in place of the colour.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Texture? Texture { get; set; }
    /// <summary>Not on the Draw tab, only on an own toolbar.</summary>
    public bool OnlyMine { get; set; }
}

public enum PenButton { Lasso, Eraser, Pan }
public enum HoldMoves { Off, Pictures, All }
/// <summary>How the colour of a notebook shows in the list.</summary>
public enum BookStyle { Row, Cover }

public sealed class Settings
{
    public List<PenPreset> Pens { get; set; } =
    [
        new() { Color = "#1B1B1B", Width = 2.2 }, new() { Color = "#1F5FBF", Width = 2.2 },
        new() { Color = "#D0342C", Width = 2.2 }, new() { Color = "#2E7D46", Width = 2.2 },
        new() { Color = "#FFD400", Width = 18, Highlighter = true, Pressure = false },
        new() { Color = "#7BE07B", Width = 18, Highlighter = true, Pressure = false }
    ];
    public int Pen { get; set; }
    public bool EraseWholeStrokes { get; set; } = true;
    public double EraserSize { get; set; } = 16;
    public ShapeKind Shape { get; set; } = ShapeKind.Line;
    /// <summary>Above 1 needs a firmer hand, below 1 a lighter one.</summary>
    public double PressureCurve { get; set; } = 1;
    public PenButton PenButton { get; set; } = PenButton.Lasso;
    public Paper NewPagePaper { get; set; } = new();
    public double TextSize { get; set; } = 16;
    public string TextColor { get; set; } = "#1B1B1B";
    /// <summary>Written by older versions. Moves to LastColors.</summary>
    public List<string> OwnColors { get; set; } = [];
    /// <summary>The last colours chosen for ink and text, and for pages, newest first.</summary>
    public List<string> LastColors { get; set; } = [];
    public List<string> LastPageColors { get; set; } = [];
    public List<string> LastBookColors { get; set; } = [];
    /// <summary>The last sizes, for each kind of size.</summary>
    public Dictionary<string, List<double>> LastSizes { get; set; } = [];
    /// <summary>Pens taken off the toolbars, newest first.</summary>
    public List<PenPreset> OldPens { get; set; } = [];
    /// <summary>The own toolbar and the bar in fullscreen (see MainWindow.Bars.cs).</summary>
    public string MyName { get; set; } = "My tools";
    public List<string> MyBar { get; set; } = [];
    /// <summary>The other bars, and the order of the tabs.</summary>
    public List<string> DrawBar { get; set; } = ["undo", "redo", "|", "select", "lasso", "hand", "text", "|", "pens", "eraser", "shape", "|", "area", "space", "settings"];
    public List<string> InsertBar { get; set; } = ["pdf", "picture", "|", "newpage"];
    public List<string> ViewBar { get; set; } = ["look", "penlook", "pointer", "paper", "|", "notebooks", "full"];
    public List<string> Tabs { get; set; } = [];
    /// <summary>Tools, pens and tabs can be dragged to another place.</summary>
    public bool MoveTools { get; set; } = true;
    public FullTop FullTop { get; set; } = FullTop.Pens;
    /// <summary>Which way A4 sheets are turned for export and print.</summary>
    public SheetTurn SheetTurn { get; set; } = SheetTurn.Portrait;
    public List<string> FullBar { get; set; } = ["undo", "redo", "|", "pens", "eraser"];
    /// <summary>What was brought up to date in settings of older versions. 1: undo and redo on the bar in fullscreen.</summary>
    public int Updated { get; set; }
    /// <summary>Once a pen has been used, the mouse points and selects while the pen writes.</summary>
    public bool PenSeen { get; set; }
    public bool MouseDraws { get; set; }
    public Theme Theme { get; set; } = Theme.Light;
    public Spacing Spacing { get; set; } = Spacing.Medium;
    /// <summary>Pens in the toolbar: their look, rim (null: the usual one for the look) and size.</summary>
    public PenStyle PenStyle { get; set; } = PenStyle.Full;
    public Rim? PenRim { get; set; }
    public double PenSize { get; set; } = 1;
    /// <summary>What follows the pen or mouse over the page.</summary>
    public PointerLook DrawPointer { get; set; } = new() { Shape = PointerShape.Dot };
    public PointerLook SelectPointer { get; set; } = new() { Shape = PointerShape.Windows };
    public List<string> LastPointerColors { get; set; } = [];
    /// <summary>The area drawn to select things.</summary>
    public AreaLook Area { get; set; } = new();
    /// <summary>The stroke being written goes straight to the screen instead of through the window's normal drawing.</summary>
    public bool FastInk { get; set; } = true;
    /// <summary>A line made straight by holding the pen still is held at every multiple of this angle. 90 is level and upright, 0 is off.</summary>
    public double HoldAngles { get; set; } = 90;
    /// <summary>How far, in degrees, the pen can be away from such an angle with the line still exactly on it.</summary>
    public double HoldStrength { get; set; } = 5;
    /// <summary>Which things are held level or upright while they are moved, and how strongly, in pixels on the screen.</summary>
    public HoldMoves HoldMoves { get; set; } = HoldMoves.Pictures;
    public double HoldMoveStrength { get; set; } = 12;
    /// <summary>Pictures to choose from wherever a colour is chosen.</summary>
    public List<SavedTexture> Textures { get; set; } = [];
    public BookStyle BookStyle { get; set; } = BookStyle.Row;
    public SidebarStyle Sidebar { get; set; } = SidebarStyle.TwoColumns;
    /// <summary>Marks whatever is selected in the menus and lists.</summary>
    public string Accent { get; set; } = "#FFD94D";
    /// <summary>Words next to the icons in the toolbar.</summary>
    public bool Labels { get; set; } = true;
    /// <summary>Written by an older version. Moves to BackupTo.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool CloudBackup { get; set; }
    /// <summary>The places that automatic backups go to, see BackupPlace.Id.</summary>
    public List<string> BackupTo { get; set; } = [];
    /// <summary>What AI agents may do, see Agents.cs.</summary>
    public AgentAccess Agents { get; set; }
    /// <summary>Left, top, width and height of the window, and whether it was maximised.</summary>
    public double[]? Window { get; set; }
    public bool Maximized { get; set; }
}

/// <summary>What search needs to know about one page.</summary>
public sealed class PageIndex
{
    public sealed class Entry { public Guid Item { get; set; } public string Text { get; set; } = ""; public bool Pdf { get; set; } }
    public List<Entry> Entries { get; set; } = [];
}

public sealed record SearchHit(PageRef Page, string Place, string Snippet, Guid? Item);

/// <summary>
/// The notes folder. Plain files, no database and no network:
///   library.json        notebooks, sections and page order
///   pages/ID.json       one file per page
///   assets/HASH.ext     PDFs and pictures, each stored once
///   index/ID.json       text for search; safe to delete
/// </summary>
public sealed class Library
{
    public static readonly JsonSerializerOptions Json = new()
    { Converters = { new JsonStringEnumConverter() }, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals, Converters = { new JsonStringEnumConverter() } };

    private readonly object _write = new();
    private readonly Dictionary<Guid, PageIndex> _index = [];

    public string Root { get; }
    public LibraryFile Data { get; private set; } = new();
    public Settings Settings { get; private set; } = new();

    private string P(params string[] parts) => Path.Combine([Root, .. parts]);
    private string PagePath(Guid id) => P("pages", id.ToString("N") + ".json");
    private string IndexPath(Guid id) => P("index", id.ToString("N") + ".json");
    public string AssetPath(string name) => P("assets", Path.GetFileName(name));

    /// <param name="visit">Opened for a moment by the agent tool, so tidying up waits for the next real start.</param>
    public Library(string root, bool visit = false)
    {
        Root = root;
        foreach (var d in new[] { "pages", "assets", "index" }) Directory.CreateDirectory(P(d));
        Settings = ReadJson<Settings>(P("settings.json"), Pretty) ?? new Settings();
        if (Settings.Pens.Count == 0) Settings.Pens = new Settings().Pens;
        if (Settings.LastColors.Count == 0) Settings.LastColors = [.. Settings.OwnColors];
        Settings.OwnColors = [];
        if (Settings.Updated < 1) { Settings.Updated = 1; if (!Settings.FullBar.Contains("undo") && !Settings.FullBar.Contains("redo")) Settings.FullBar.InsertRange(0, ["undo", "redo", "|"]); }
        if (Settings.CloudBackup) { Settings.CloudBackup = false; if (Settings.BackupTo.Count == 0) Settings.BackupTo.Add("Let's Go Cloud"); }
        foreach (var look in new[] { Settings.DrawPointer, Settings.SelectPointer }) if (look.Shape == PointerShape.Pen) look.Shape = PointerShape.Rhombus;
        bool existed = File.Exists(P("library.json"));
        Data = ReadJson<LibraryFile>(P("library.json"), Pretty) ?? new LibraryFile();
        // Saving would drop everything this version doesn't know.
        if (Data.Format > new LibraryFile().Format) throw new IOException("These notes were saved by a newer version of BanaNotes. Open them with that one.");
        if (!existed && !Directory.EnumerateFiles(P("pages")).Any()) CreateFirstNotebook();
        else RecoverUnlistedPages();
        if (Data.CleanUpAssets && !visit) RemoveUnusedAssets();
        LoadIndex();
    }

    /// <summary>The setting for agents, read without opening the notes.</summary>
    internal static AgentAccess AgentsIn(string root) => ReadJson<Settings>(Path.Combine(root, "settings.json"), Pretty)?.Agents ?? AgentAccess.Off;

    private void CreateFirstNotebook()
    {
        var nb = AddNotebook("My notebook");
        AddPage(nb.Sections[0]);
    }

    // ---- files -------------------------------------------------------------

    private static T? ReadJson<T>(string path, JsonSerializerOptions o) where T : class
    {
        // If the main file is damaged, fall back to the previous good version kept beside it.
        foreach (var p in new[] { path, path + ".bak" })
        {
            if (!File.Exists(p)) continue;
            try { using var s = OpenRead(p); if (JsonSerializer.Deserialize<T>(s, o) is { } v) return v; }
            // In use is not damaged. The version before must not quietly take its place.
            catch (IOException e) when (InUse(e)) { throw; }
            catch (Exception e) when (e is JsonException or IOException)
            {
                try { File.Copy(p, p + ".damaged", true); } catch (IOException) { }
            }
        }
        return null;
    }

    private static bool InUse(IOException e) => (e.HResult & 0xFFFF) is 32 or 33;
    /// <summary>Virus scanners and sync programs sometimes hold a file for a moment.</summary>
    private static FileStream OpenRead(string path)
    {
        for (int i = 1; ; i++)
            try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
            catch (IOException e) when (InUse(e) && i < 15) { Thread.Sleep(100); }
    }

    private void WriteJson<T>(string path, T value, JsonSerializerOptions o)
    {
        lock (_write)
        {
            var tmp = path + ".tmp";
            using (var s = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            {
                JsonSerializer.Serialize(s, value, o);
                s.Flush(true);
            }
            if (File.Exists(path)) File.Replace(tmp, path, path + ".bak", true);
            else File.Move(tmp, path);
        }
    }

    public void Save() => WriteJson(P("library.json"), Data, Pretty);
    public void SaveSettings() => WriteJson(P("settings.json"), Settings, Pretty);

    /// <summary>Pages on disk that the list does not mention (after a damaged library.json) are listed again.</summary>
    private void RecoverUnlistedPages()
    {
        var known = Data.Notebooks.SelectMany(n => n.Sections).SelectMany(s => s.Pages)
            .Concat(Data.Bin.SelectMany(b => b.Pages)).Select(p => p.Id).ToHashSet();
        var lost = new List<PageRef>();
        foreach (var f in Directory.EnumerateFiles(P("pages"), "*.json"))
        {
            if (!Guid.TryParse(Path.GetFileNameWithoutExtension(f), out var id) || known.Contains(id)) continue;
            if (ReadJson<PageFile>(f, Json) is { } page) lost.Add(new PageRef { Id = id, Title = page.Title, Created = page.Created });
        }
        if (lost.Count > 0)
        {
            var nb = Data.Notebooks.FirstOrDefault() ?? AddNotebook("My notebook");
            nb.Sections.Add(new Section { Name = "Recovered pages", Color = "#B5651D", Pages = lost });
        }
        bool empty = Data.Notebooks.Count == 0; if (empty) CreateFirstNotebook();
        // Only opening the notes doesn't write anything.
        if (empty || lost.Count > 0) Save();
    }

    // ---- notebooks, sections, pages ----------------------------------------

    private static readonly string[] SectionColors = ["#3E7C4F", "#1F5FBF", "#C2572B", "#7A4FA3", "#B8860B", "#1D7F8C", "#B03A5B"];

    internal static string SectionColor(int n) => SectionColors[n % SectionColors.Length];

    public Notebook AddNotebook(string name)
    {
        var nb = new Notebook { Name = name };
        Data.Notebooks.Add(nb); AddSection(nb, "Notes");
        return nb;
    }

    /// <summary>
    /// Copies the notebooks of another notes folder into this one, as new pages, and returns them. They are not in the list yet.
    /// Safe to call from a background thread. Uses up the other folder.
    /// </summary>
    public List<Notebook> CopyOf(string folder)
    {
        var other = new Library(folder); var books = new List<Notebook>();
        foreach (var f in Directory.EnumerateFiles(Path.Combine(folder, "assets")))
        {
            var to = AssetPath(Path.GetFileName(f)); if (File.Exists(to)) continue;
            var tmp = to + ".tmp" + Guid.NewGuid().ToString("N"); File.Copy(f, tmp); File.Move(tmp, to, true);
        }
        foreach (var n in other.Data.Notebooks)
        {
            var book = new Notebook { Name = n.Name, Color = n.Color, Texture = n.Texture };
            foreach (var s in n.Sections)
            {
                var section = new Section { Name = s.Name, Color = s.Color, Texture = s.Texture };
                foreach (var p in s.Pages)
                {
                    if (ReadJson<PageFile>(other.PagePath(p.Id), Json) is not { } page) continue;
                    page.Id = Guid.NewGuid(); SavePage(page);
                    section.Pages.Add(new PageRef { Id = page.Id, Title = p.Title, Created = p.Created, Level = p.Level, Folded = p.Folded });
                }
                PageTree.Tidy(section.Pages); book.Sections.Add(section);
            }
            books.Add(book);
        }
        return books;
    }

    /// <param name="at">The place among the sections, or -1 for the end.</param>
    public Section AddSection(Notebook nb, string name, int at = -1)
    {
        var s = new Section { Name = name, Color = SectionColors[nb.Sections.Count % SectionColors.Length] };
        nb.Sections.Insert(at < 0 || at > nb.Sections.Count ? nb.Sections.Count : at, s); Save();
        return s;
    }

    public PageRef AddPage(Section s, int at = -1, int level = 0)
    {
        var r = new PageRef { Id = Guid.NewGuid(), Created = DateTime.Now, Level = level };
        WriteJson(PagePath(r.Id), new PageFile { Id = r.Id, Created = r.Created, Paper = Settings.NewPagePaper }, Json);
        s.Pages.Insert(at < 0 ? s.Pages.Count : Math.Min(at, s.Pages.Count), r); PageTree.Tidy(s.Pages); Save();
        return r;
    }

    /// <summary>Adds a page that is already written.</summary>
    public PageRef AddPage(Section s, PageFile page)
    {
        SavePage(page); var r = new PageRef { Id = page.Id, Title = page.Title, Created = page.Created };
        s.Pages.Add(r); PageTree.Tidy(s.Pages); Save();
        return r;
    }

    /// <summary>Copies pages, with their levels, to the place after them. Returns the copies.</summary>
    public List<PageRef> CopyPages(Section s, IReadOnlyList<PageRef> pages)
    {
        var copies = new List<PageRef>(); int at = pages.Count == 0 ? 0 : pages.Max(p => s.Pages.IndexOf(p)) + 1;
        foreach (var p in pages)
        {
            if (ReadJson<PageFile>(PagePath(p.Id), Json) is not { } page) continue;
            page.Id = Guid.NewGuid(); page.Created = DateTime.Now; if (page.Title.Trim() != "") page.Title += " (copy)";
            SavePage(page); copies.Add(new PageRef { Id = page.Id, Title = page.Title, Created = page.Created, Level = p.Level, Folded = p.Folded });
        }
        // Never in the middle of what is inside another page.
        while (copies.Count > 0 && at < s.Pages.Count && s.Pages[at].Level > copies[0].Level) at++;
        s.Pages.InsertRange(at, copies); PageTree.Tidy(s.Pages); Save();
        return copies;
    }

    /// <summary>The paper of a page that isn't open. Only reads the start of the file, since the ink after it can be long.</summary>
    public Paper PaperOf(Guid id)
    {
        try
        {
            using var s = OpenRead(PagePath(id)); var start = new byte[8192]; int n = s.ReadAtLeast(start, start.Length, false);
            var r = new Utf8JsonReader(start.AsSpan(0, n), false, default);
            while (r.Read())
                if (r.TokenType == JsonTokenType.PropertyName && r.CurrentDepth == 1 && r.ValueTextEquals("Paper") && r.Read()) return (JsonSerializer.Deserialize<Paper>(ref r, Json) ?? new()).Mended();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        return OpenPage(id)?.Paper ?? new Paper();
    }

    /// <summary>Changes only the paper of a page that isn't open. Safe to call from a background thread.</summary>
    public void SetPaper(Guid id, Paper paper)
    {
        if (!File.Exists(PagePath(id)) || ReadJson<PageFile>(PagePath(id), Json) is not { } page || page.Format > new PageFile().Format) return;
        page.Paper = paper; WriteJson(PagePath(id), page, Json);
    }

    public (Notebook, Section, PageRef)? Locate(Guid page)
    {
        foreach (var n in Data.Notebooks)
            foreach (var s in n.Sections)
                if (s.Pages.Find(p => p.Id == page) is { } r) return (n, s, r);
        return null;
    }

    /// <summary>Moves a page to the bin, together with the pages inside it.</summary>
    public void DeletePage(Section s, PageRef p)
    {
        var family = PageTree.Family(s.Pages, p); if (family.Count == 0) return;
        s.Pages.RemoveAll(family.Contains); PageTree.Tidy(s.Pages);
        Data.Bin.Insert(0, new BinEntry { Deleted = DateTime.Now, ParentId = s.Id, ParentName = s.Name, Page = p, Inside = family.Count > 1 ? family[1..] : null }); Save();
    }

    public void DeleteSection(Notebook n, Section s)
    {
        n.Sections.Remove(s);
        Data.Bin.Insert(0, new BinEntry { Deleted = DateTime.Now, ParentId = n.Id, ParentName = n.Name, Section = s }); Save();
    }

    public void DeleteNotebook(Notebook n)
    {
        Data.Notebooks.Remove(n);
        Data.Bin.Insert(0, new BinEntry { Deleted = DateTime.Now, Notebook = n }); Save();
    }

    public void Restore(BinEntry e)
    {
        Data.Bin.Remove(e);
        if (e.Notebook != null) Data.Notebooks.Add(e.Notebook);
        else if (e.Section != null)
            (Data.Notebooks.Find(n => n.Id == e.ParentId) ?? Data.Notebooks.FirstOrDefault() ?? AddNotebook("My notebook")).Sections.Add(e.Section);
        else
        {
            var s = Data.Notebooks.SelectMany(n => n.Sections).FirstOrDefault(x => x.Id == e.ParentId);
            if (s == null)
            {
                var nb = Data.Notebooks.FirstOrDefault() ?? AddNotebook("My notebook");
                s = nb.Sections.Find(x => x.Name == "Restored") ?? AddSection(nb, "Restored");
            }
            // It comes back at the end, with the pages that were inside it.
            foreach (var p in e.Inside ?? []) p.Level -= e.Page!.Level;
            e.Page!.Level = 0; s.Pages.AddRange(e.Pages); PageTree.Tidy(s.Pages);
        }
        Save();
    }

    public void DeleteForever(IEnumerable<BinEntry> entries)
    {
        foreach (var e in entries.ToArray())
        {
            Data.Bin.Remove(e);
            foreach (var p in e.Pages)
            {
                lock (_index) _index.Remove(p.Id);
                foreach (var f in new[] { PagePath(p.Id), PagePath(p.Id) + ".bak", IndexPath(p.Id), IndexPath(p.Id) + ".bak" }) File.Delete(f);
            }
        }
        // PDFs and pictures are cleared at the next start, when nothing on screen or on the clipboard can still need them.
        Data.CleanUpAssets = true; Save();
    }

    private void RemoveUnusedAssets()
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase); void Use(Texture? t) { if (t?.File is { } f) used.Add(f); }
        foreach (var t in Settings.Textures) used.Add(t.File);
        foreach (var p in Settings.Pens.Concat(Settings.OldPens)) Use(p.Texture);
        Use(Settings.NewPagePaper.Texture);
        var binned = Data.Bin.Select(b => b.Notebook).OfType<Notebook>().ToList();
        foreach (var n in Data.Notebooks.Concat(binned)) { Use(n.Texture); foreach (var s in n.Sections) Use(s.Texture); }
        foreach (var b in Data.Bin) Use(b.Section?.Texture);
        foreach (var f in Directory.EnumerateFiles(P("pages"), "*.json*"))
        {
            // A page that cannot be read might still need its files, so then nothing is removed.
            try { using var s = File.OpenRead(f); var page = JsonSerializer.Deserialize<PageFile>(s, Json)!; Use(page.Paper?.Texture); foreach (var i in page.Items) { if (i is MediaItem m) used.Add(m.Asset); Use((i as StrokeItem)?.Texture ?? (i as ShapeItem)?.Texture); } }
            catch (Exception e) when (e is JsonException or IOException or NullReferenceException or ArgumentNullException) { return; }
        }
        foreach (var f in Directory.EnumerateFiles(P("assets")))
            if (!used.Contains(Path.GetFileName(f))) try { File.Delete(f); } catch (IOException) { }
        Data.CleanUpAssets = false; Save();
    }

    /// <summary>Null if the page can't be read.</summary>
    public PageDoc? OpenPage(Guid id)
    {
        try { return ReadJson<PageFile>(PagePath(id), Json) is { } f && f.Format <= new PageFile().Format ? new PageDoc(f) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Writes a page and its search text. Safe to call from a background thread.</summary>
    public void SavePage(PageFile page)
    {
        WriteJson(PagePath(page.Id), page, Json);
        UpdateIndex(page);
    }

    // ---- PDFs and pictures -------------------------------------------------

    /// <summary>Stores a file under its content hash, so the same PDF used on ten pages takes space once.</summary>
    public string AddAsset(byte[] data, string extension)
    {
        var name = Convert.ToHexStringLower(SHA256.HashData(data))[..32] + extension.ToLowerInvariant();
        var path = AssetPath(name);
        if (!File.Exists(path))
        {
            var tmp = path + ".tmp" + Guid.NewGuid().ToString("N");
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, path, true);
        }
        return name;
    }

    // ---- search ------------------------------------------------------------

    private void LoadIndex()
    {
        foreach (var f in Directory.EnumerateFiles(P("index"), "*.json"))
            if (Guid.TryParse(Path.GetFileNameWithoutExtension(f), out var id) && ReadJson<PageIndex>(f, Json) is { } ix)
                _index[id] = ix;
    }

    /// <summary>Rebuilds search text for pages that have none.</summary>
    public void IndexMissingPages()
    {
        foreach (var f in Directory.EnumerateFiles(P("pages"), "*.json").ToArray())
        {
            if (!Guid.TryParse(Path.GetFileNameWithoutExtension(f), out var id)) continue;
            lock (_index) if (_index.ContainsKey(id)) continue;
            if (ReadJson<PageFile>(f, Json) is { } page) UpdateIndex(page);
        }
    }

    private void UpdateIndex(PageFile page)
    {
        PageIndex? old;
        lock (_index) _index.TryGetValue(page.Id, out old);
        var ix = new PageIndex();
        foreach (var i in page.Items)
        {
            if (i is TextItem t) ix.Entries.Add(new() { Item = i.Id, Text = t.Text });
            else if (i is MediaItem { IsPdf: true } m)
            {
                var text = "";
                try { text = PdfText(m); } catch (Exception e) when (e is IOException or InvalidDataException) { }
                if (text.Length > 0) ix.Entries.Add(new() { Item = i.Id, Text = text, Pdf = true });
            }
        }
        lock (_index) _index[page.Id] = ix;
        if (old == null || !old.Entries.Select(e => (e.Item, e.Text)).SequenceEqual(ix.Entries.Select(e => (e.Item, e.Text))))
            WriteJson(IndexPath(page.Id), ix, Json);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string, int, double, double, double, double), string> _pdfText = new();
    internal string PdfText(MediaItem m) => _pdfText.GetOrAdd((m.Asset, m.Page, m.CropX, m.CropY, m.CropW, m.CropH),
        _ => Pdf.Text(AssetPath(m.Asset), m.Page, m.IsCropped ? m.Crop : null));

    public List<SearchHit> Search(string query, int limit = 200)
    {
        var hits = new List<SearchHit>();
        query = query.Trim();
        if (query.Length == 0) return hits;
        foreach (var n in Data.Notebooks)
            foreach (var s in n.Sections)
                foreach (var p in s.Pages)
                {
                    var place = $"{n.Name} › {s.Name}";
                    if (Contains(p.Title, query) >= 0) hits.Add(new(p, place, "Page title", null));
                    PageIndex? ix; lock (_index) _index.TryGetValue(p.Id, out ix);
                    foreach (var e in ix?.Entries ?? [])
                    {
                        int at = Contains(e.Text, query);
                        if (at >= 0) hits.Add(new(p, place + (e.Pdf ? " · PDF" : ""), Snippet(e.Text, at, query.Length), e.Item));
                        if (hits.Count >= limit) return hits;
                    }
                }
        return hits;
    }

    /// <summary>Ignores case and accents, so "uber" finds "Über".</summary>
    private static int Contains(string text, string q) => System.Globalization.CultureInfo.InvariantCulture.CompareInfo
        .IndexOf(text, q, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace);

    private static string Snippet(string t, int at, int len)
    {
        int a = Math.Max(0, at - 30), b = Math.Min(t.Length, at + len + 50);
        return (a > 0 ? "…" : "") + string.Join(' ', t[a..b].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) + (b < t.Length ? "…" : "");
    }
}
