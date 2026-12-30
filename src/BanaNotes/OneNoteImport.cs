using System.IO;
using System.Xml.Linq;

namespace BanaNotes;

/// <summary>A notebook, section or page in OneNote, as shown in the list to choose from.</summary>
internal sealed class OneNoteEntry
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>How deep a page is indented below another.</summary>
    public int Level { get; init; }
    /// <summary>Why it can't be imported, or null.</summary>
    public string? Problem { get; init; }
    public List<OneNoteEntry> Children { get; init; } = [];
    public bool Chosen { get; set; }
}

/// <summary>Copies pages out of OneNote. OneNote is only ever asked, never told to change its notes.</summary>
internal static class OneNoteImport
{
    private static readonly XNamespace N = OneNoteApp.Space;

    /// <summary>The notebooks open in OneNote, each with its sections, each with its pages.</summary>
    public static List<OneNoteEntry> Tree(OneNoteApp on, string start = "") => Parse(on.Tree(start));

    internal static List<OneNoteEntry> Parse(string xml)
    {
        var root = XDocument.Parse(xml).Root!;
        var books = new List<OneNoteEntry>();
        foreach (var b in root.DescendantsAndSelf().Where(e => e.Name == N + "Notebook" || e.Name == N + "OpenSections"))
        {
            var book = new OneNoteEntry { Id = Text(b, "ID"), Name = b.Name.LocalName == "OpenSections" ? "Single sections" : First(Text(b, "nickname"), Text(b, "name"), "Notebook") };
            Sections(b, "", book.Children);
            if (book.Children.Count > 0) books.Add(book);
        }
        return books;
    }

    private static string Text(XElement e, string name) => (string?)e.Attribute(name) ?? "";
    private static string First(params string[] s) => s.First(x => x.Trim() != "").Trim();
    private static bool Is(XElement e, string name) => Text(e, name) == "true";

    /// <summary>Sections in groups get the name of the group in front, because BanaNotes has no groups.</summary>
    private static void Sections(XElement parent, string group, List<OneNoteEntry> into)
    {
        foreach (var e in parent.Elements())
        {
            if (Is(e, "isRecycleBin") || Is(e, "isInRecycleBin")) continue;
            if (e.Name == N + "SectionGroup") Sections(e, group + First(Text(e, "name"), "Group") + " / ", into);
            if (e.Name != N + "Section") continue;
            var pages = e.Elements(N + "Page").Where(p => !Is(p, "isInRecycleBin")).Select(p => new OneNoteEntry
            { Id = Text(p, "ID"), Name = First(Text(p, "name"), "Untitled page"), Level = Math.Max(0, (int?)p.Attribute("pageLevel") - 1 ?? 0) }).ToList();
            bool locked = Is(e, "locked");
            into.Add(new OneNoteEntry
            {
                Id = Text(e, "ID"), Name = group + First(Text(e, "name"), "Section"), Children = pages,
                Problem = locked ? "locked with a password; unlock it in OneNote first" : pages.Count == 0 ? "no pages" : null
            });
        }
    }

    /// <summary>
    /// Opens a copy of a .one or .onepkg file, so the file itself stays as it is, and returns the notebook it is in.
    /// Close that notebook afterwards.
    /// </summary>
    public static string OpenFile(OneNoteApp on, string file, string work)
    {
        var name = OneNoteWriter.FileName(Path.GetFileNameWithoutExtension(file), "Notes");
        var folder = Path.Combine(work, name); Directory.CreateDirectory(work);
        if (Path.GetExtension(file).Equals(".onepkg", StringComparison.OrdinalIgnoreCase))
        {
            var copy = Path.Combine(work, "opened.onepkg"); File.Copy(file, copy, true);
            return Loaded(on, on.OpenPackage(copy, folder), folder);
        }
        Directory.CreateDirectory(folder); File.Copy(file, Path.Combine(folder, name + ".one"), true);
        File.SetAttributes(Path.Combine(folder, name + ".one"), FileAttributes.Normal);
        var book = on.Open(folder, "", 1);
        try { on.Open(name + ".one", book, 0); } catch (OneNoteException) { on.Close(book); throw; }
        return Loaded(on, book, folder);
    }

    /// <summary>OneNote answers before it has read a newly opened file, so this waits until its list is complete and stays the same.</summary>
    private static string Loaded(OneNoteApp on, string book, string folder)
    {
        int files = Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.one", SearchOption.AllDirectories).Count(f => !f.Contains("OneNote_RecycleBin")) : 0, same = 0; (int, int) last = default;
        for (int i = 0; i < 60; i++)
        {
            Thread.Sleep(300);
            List<OneNoteEntry> sections;
            try { sections = Parse(on.Tree(book)).SelectMany(b => b.Children).ToList(); } catch (OneNoteException) when (i < 59) { continue; }
            var now = (sections.Count, sections.Sum(s => s.Children.Count));
            same = now == last ? same + 1 : 0; last = now;
            // Empty sections exist too, so after a while an unchanged list is taken as it is.
            if (now.Item2 > 0 && same >= (now.Item1 >= files && sections.All(s => s.Children.Count > 0) ? 2 : 20) || same >= 40) break;
        }
        return book;
    }

    /// <summary>
    /// OneNote gives pages new IDs each time a file is opened. This finds the pages that were chosen earlier in the
    /// newly read list, by their place and name.
    /// </summary>
    public static List<OneNoteEntry> Same(List<OneNoteEntry> chosen, List<OneNoteEntry> now)
    {
        void Match(List<OneNoteEntry> a, List<OneNoteEntry> b)
        {
            if (a.Count != b.Count) throw new OneNoteException("The file changed in the meantime. Open it again.");
            foreach (var (x, y) in a.Zip(b))
            {
                if (x.Name != y.Name) throw new OneNoteException("The file changed in the meantime. Open it again.");
                y.Chosen = x.Chosen; Match(x.Children, y.Children);
            }
        }
        Match(chosen, now); return now;
    }

    public sealed record Result(List<Notebook> Notebooks, int Pages, List<(string Page, string Note)> Notes);

    /// <summary>
    /// Reads the chosen pages and stores them. The notebooks returned are not in the library's list yet, so that can
    /// happen where the list is shown. When stopped, what was read so far is kept.
    /// </summary>
    public static Result Run(OneNoteApp on, IReadOnlyList<OneNoteEntry> books, Library library, Action<int, string>? progress = null, CancellationToken stop = default)
    {
        var result = new Result([], 0, []); int n = 0;
        foreach (var b in books)
        {
            var book = new Notebook { Name = b.Name + " (OneNote)" };
            foreach (var s in b.Children)
            {
                if (!s.Children.Any(p => p.Chosen)) continue;
                var section = new Section { Name = s.Name, Color = Library.SectionColor(book.Sections.Count) };
                foreach (var p in s.Children.Where(p => p.Chosen))
                {
                    if (stop.IsCancellationRequested) break;
                    progress?.Invoke(n, p.Name);
                    try
                    {
                        var reader = new OneNoteReader(library.AddAsset, library.AssetPath);
                        var page = reader.Read(on.Page(p.Id), library.Settings.NewPagePaper);
                        library.SavePage(page);
                        section.Pages.Add(new PageRef { Id = page.Id, Title = page.Title, Created = page.Created, Level = p.Level }); n++;
                        foreach (var x in reader.Notes) result.Notes.Add((p.Name, x));
                    }
                    // One page that can't be read must not end the whole import.
                    catch (Exception e)
                    { result.Notes.Add((p.Name, "This page wasn't imported. " + e.Message)); }
                }
                PageTree.Tidy(section.Pages);
                if (section.Pages.Count > 0) book.Sections.Add(section);
            }
            if (book.Sections.Count > 0) result.Notebooks.Add(book);
        }
        return result with { Pages = n };
    }
}
