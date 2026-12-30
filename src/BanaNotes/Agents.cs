using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Windows;

namespace BanaNotes;

/// <summary>What AI agents may do with the notes. They can never change or delete what is there.</summary>
public enum AgentAccess { Off, Read, Add }

/// <summary>One thing an agent asks for. Which fields count depends on Do, see <see cref="AgentDesk"/>.</summary>
public sealed class AgentRequest
{
    public string Do { get; set; } = "";
    /// <summary>The Id of a page.</summary>
    public string Page { get; set; } = "";
    /// <summary>The Id or the name of a section or notebook.</summary>
    public string Section { get; set; } = "";
    public string Notebook { get; set; } = "";
    /// <summary>The name of something new.</summary>
    public string Name { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>Which part of a long text, which sheet, or how many results. 0 when nothing was said.</summary>
    public int Number { get; set; }
}

public sealed class AgentAnswer
{
    public string Text { get; set; } = "";
    public bool Failed { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public byte[]? Png { get; set; }
}

/// <summary>Something the agent can put right or tell its user. The message is shown to it as it is.</summary>
internal sealed class AgentException(string message) : Exception(message);

/// <summary>The notes as an agent gets at them: through the open window, or straight from the files when BanaNotes is closed.</summary>
internal abstract class AgentNotes(Library library)
{
    public Library Library => library;
    public virtual AgentAccess Access => Library.Settings.Agents;
    /// <summary>Runs something where the list of notes can be looked at.</summary>
    public virtual T Look<T>(Func<T> f) => f();
    /// <summary>Runs something that changes the list of notes, and says what happened to whoever sits in front of it.</summary>
    public virtual void Change(string what, Action change) => change();
    /// <summary>A copy of a page as it is now, or null if it can't be read.</summary>
    public virtual PageFile? Read(Guid id) => Library.OpenPage(id)?.Snapshot();
    /// <summary>Puts text below everything else on a page.</summary>
    public abstract void Append(PageRef page, string text);
}

internal sealed class ClosedNotes(Library library) : AgentNotes(library)
{
    public override void Append(PageRef page, string text)
    {
        var doc = Library.OpenPage(page.Id) ?? throw new AgentException(AgentDesk.Unreadable);
        doc.Change([], [AgentText.Item(text, doc.Paper, Library.Settings.TextSize, AgentText.Below(doc.Items), doc.NextZ())]);
        Library.SavePage(doc.Snapshot());
    }
}

/// <summary>Answers agents. The words here are read by them, so they say what to do next.</summary>
internal static class AgentDesk
{
    internal const string Unreadable = "This page can't be read. Its file is missing or damaged.";
    internal const int PartLength = 40_000, MostText = 20_000;
    private const int MostListed = 150;

    public static AgentAnswer Answer(AgentNotes notes, AgentRequest r)
    {
        try
        {
            if (notes.Access == AgentAccess.Off) throw new AgentException(AgentLine.IsOff);
            return r.Do switch
            {
                "list" => List(notes, r), "search" => Search(notes, r), "read" => Read(notes, r), "view" => View(notes, r),
                "add-page" or "add-text" or "add-section" or "add-notebook" => notes.Access == AgentAccess.Add ? Add(notes, r)
                    : throw new AgentException("Agents may only read these notes. The user can allow adding in BanaNotes, under File > AI agents."),
                _ => throw new AgentException($"There is no \"{r.Do}\".")
            };
        }
        catch (AgentException e) { return new() { Text = e.Message, Failed = true }; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException) { return new() { Text = "It didn't work. " + e.Message, Failed = true }; }
    }

    // ---- finding -----------------------------------------------------------------------------

    /// <summary>Names on one line, so they can't be mistaken for something else in an answer.</summary>
    private static string Quote(string s) => $"\"{string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Replace('"', '\'')}\"";
    private static string Line(PageRef p) => $"page {p.Id:N} {Quote(p.Title == "" ? "Untitled page" : p.Title)} ({p.Created:yyyy-MM-dd})";
    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static (Notebook, Section, PageRef) Page(Library l, string id) =>
        Guid.TryParse(id, out var g) ? l.Locate(g) ?? throw new AgentException("There is no page with this id. It may have been deleted. Use the list or the search to find pages.")
        : throw new AgentException("A page is named by its id, which the list and the search show.");

    private static (Notebook, Section) SectionOf(Library l, string name)
    {
        var all = l.Data.Notebooks.SelectMany(n => n.Sections.Select(s => (n, s))).ToList();
        var fit = Guid.TryParse(name, out var id) ? all.Where(x => x.s.Id == id).ToList()
            : all.Where(x => Same(x.s.Name, name) || Same($"{x.n.Name} / {x.s.Name}", name) || Same($"{x.n.Name} › {x.s.Name}", name)).ToList();
        return fit.Count switch
        {
            1 => fit[0], 0 => throw new AgentException($"There is no section {Quote(name)}. The list shows all sections."),
            _ => throw new AgentException($"There are {fit.Count} sections called {Quote(name)}. Use the id: " + string.Join(", ", fit.Select(x => $"{x.s.Id:N} in {Quote(x.n.Name)}")))
        };
    }

    private static Notebook NotebookOf(Library l, string name)
    {
        var fit = l.Data.Notebooks.Where(n => Guid.TryParse(name, out var id) ? n.Id == id : Same(n.Name, name)).ToList();
        return fit.Count switch
        {
            1 => fit[0], 0 => throw new AgentException($"There is no notebook {Quote(name)}. The list shows all notebooks."),
            _ => throw new AgentException($"There are {fit.Count} notebooks called {Quote(name)}. Use the id: " + string.Join(", ", fit.Select(n => $"{n.Id:N}")))
        };
    }

    private static AgentAnswer List(AgentNotes notes, AgentRequest r) => notes.Look(() =>
    {
        var t = new StringBuilder(); var data = notes.Library.Data;
        void Pages(Section s, string indent) { foreach (var p in s.Pages) t.AppendLine(indent + new string(' ', p.Level * 2) + Line(p)); }
        if (r.Section.Trim() != "")
        {
            var (n, s) = SectionOf(notes.Library, r.Section);
            t.AppendLine($"section {s.Id:N} {Quote(s.Name)} in notebook {Quote(n.Name)}, {s.Pages.Count} pages"); Pages(s, "  ");
            return new AgentAnswer { Text = t.ToString().TrimEnd() };
        }
        bool all = data.Notebooks.Sum(n => n.Sections.Sum(s => s.Pages.Count)) <= MostListed;
        foreach (var n in data.Notebooks)
        {
            t.AppendLine($"notebook {n.Id:N} {Quote(n.Name)}");
            foreach (var s in n.Sections) { t.AppendLine($"  section {s.Id:N} {Quote(s.Name)}, {s.Pages.Count} pages"); if (all) Pages(s, "    "); }
        }
        if (!all) t.AppendLine("There are many pages, so only sections are listed. Name a section to see its pages, or search.");
        return new AgentAnswer { Text = t.Length == 0 ? "There are no notebooks." : t.ToString().TrimEnd() };
    });

    private static AgentAnswer Search(AgentNotes notes, AgentRequest r)
    {
        if (r.Text.Trim() == "") throw new AgentException("Say what to search for.");
        int most = Math.Clamp(r.Number == 0 ? 30 : r.Number, 1, 100);
        var hits = notes.Look(() => notes.Library.Search(r.Text, most + 1));
        if (hits.Count == 0) return new() { Text = $"Nothing found for {Quote(r.Text)}. The search looks for exactly these words in titles, typed text and PDFs, so try fewer or other words. Handwriting can't be searched." };
        return new() { Text = string.Join("\n", hits.Take(most).Select(h => $"{Line(h.Page)} in {Quote(h.Place)}: {Quote(h.Snippet)}")) + (hits.Count > most ? "\nThere are more. Search for something more exact." : "") };
    }

    // ---- reading -----------------------------------------------------------------------------

    private static AgentAnswer Read(AgentNotes notes, AgentRequest r)
    {
        var (n, s, p) = notes.Look(() => Page(notes.Library, r.Page));
        var page = notes.Read(p.Id) ?? throw new AgentException(Unreadable);
        var t = new StringBuilder(); int strokes = 0, shapes = 0, pictures = 0;
        foreach (var i in page.Items.OrderBy(i => i.Bounds.Top).ThenBy(i => i.Bounds.Left))
            switch (i)
            {
                case TextItem x: t.AppendLine(x.Text).AppendLine(); break;
                case MediaItem { IsPdf: true } m:
                    string words; try { words = notes.Library.PdfText(m).Trim(); } catch (Exception e) when (e is IOException or InvalidDataException) { words = ""; }
                    t.AppendLine($"[PDF, page {m.Page + 1}{(m.IsCropped ? ", part of it" : "")}{(words == "" ? ", without text" : "")}]"); if (words != "") t.AppendLine(words); t.AppendLine(); break;
                case MediaItem: pictures++; break;
                case StrokeItem: strokes++; break;
                case ShapeItem: shapes++; break;
            }
        var body = t.ToString().TrimEnd().Replace("\r\n", "\n"); int parts = Math.Max(1, (body.Length + PartLength - 1) / PartLength), part = r.Number == 0 ? 1 : r.Number;
        if (part < 1 || part > parts) throw new AgentException($"This page has {parts} part{(parts == 1 ? "" : "s")}.");
        var head = $"{Line(p)} in {Quote($"{n.Name} › {s.Name}")}\n";
        var unseen = new[] { (strokes, "handwritten stroke"), (shapes, "shape"), (pictures, "picture") }.Where(x => x.Item1 > 0).Select(x => $"{x.Item1} {x.Item2}{(x.Item1 == 1 ? "" : "s")}").ToList();
        if (unseen.Count > 0) head += $"Also on the page, without text: {string.Join(", ", unseen)}. View the page to see them.\n";
        if (parts > 1) head += $"Part {part} of {parts}.\n";
        return new() { Text = head + "---\n" + (body == "" ? "(no typed text)" : body[((part - 1) * PartLength)..Math.Min(body.Length, part * PartLength)]) };
    }

    /// <summary>A picture of one A4 sheet, since handwriting can only be seen.</summary>
    private static AgentAnswer View(AgentNotes notes, AgentRequest r)
    {
        var (_, _, p) = notes.Look(() => Page(notes.Library, r.Page));
        var page = notes.Read(p.Id) ?? throw new AgentException(Unreadable);
        var folder = Path.Combine(Path.GetTempPath(), "BanaNotes"); Directory.CreateDirectory(folder); var file = Path.Combine(folder, $"agent-{Guid.NewGuid():N}.pdf");
        try
        {
            PdfExport.Save(page, notes.Library.AssetPath, file, true, SheetTurn.Automatic);
            var sheets = Pdf.PageSizes(file); int sheet = r.Number == 0 ? 1 : r.Number;
            if (sheet < 1 || sheet > sheets.Count) throw new AgentException($"This page has {sheets.Count} sheet{(sheets.Count == 1 ? "" : "s")}.");
            // Large enough to read handwriting, and not larger than what vision models look at.
            var s = sheets[sheet - 1]; double k = 1560 / Math.Max(s.Width, s.Height);
            return new() { Text = $"{Line(p)}, sheet {sheet} of {sheets.Count}", Png = Pictures.ToPng(Pdf.Render(file, sheet - 1, new Rect(0, 0, 1, 1), s.Width * k, s.Height * k)) };
        }
        finally { Pdf.Forget(file); try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    // ---- adding ------------------------------------------------------------------------------

    private static string Name(string s, string what)
    {
        s = string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return s == "" ? throw new AgentException($"Give the {what} a name.") : s.Length <= 200 ? s : throw new AgentException("The name is too long. 200 letters are the most.");
    }

    private static AgentAnswer Add(AgentNotes notes, AgentRequest r)
    {
        var l = notes.Library; string said = "";
        if (r.Text.Length > MostText) throw new AgentException($"This text is too long for one box ({r.Text.Length} letters, {MostText} are the most). Add it in several pieces.");
        switch (r.Do)
        {
            case "add-page":
                var title = Name(r.Name, "page");
                notes.Change($"added the page “{title}”", () =>
                {
                    var (n, s) = SectionOf(l, r.Section); var paper = l.Settings.NewPagePaper;
                    var page = new PageFile { Id = Guid.NewGuid(), Title = title, Created = DateTime.Now, Paper = paper };
                    if (r.Text.Trim() != "") page.Items = [AgentText.Item(r.Text, paper, l.Settings.TextSize, NoteCanvas.PaperTop, 1)];
                    said = $"Added {Line(l.AddPage(s, page))} to {Quote($"{n.Name} › {s.Name}")}.";
                });
                break;
            case "add-text":
                if (r.Text.Trim() == "") throw new AgentException("There is no text to add.");
                var at = notes.Look(() => Page(l, r.Page).Item3);
                notes.Change($"added text to “{(at.Title == "" ? "Untitled page" : at.Title)}”", () => { Page(l, r.Page); notes.Append(at, r.Text); said = $"Added the text at the end of {Line(at)}."; });
                break;
            case "add-section":
                var name = Name(r.Name, "section");
                notes.Change($"added the section “{name}”", () => { var n = NotebookOf(l, r.Notebook); said = $"Added section {l.AddSection(n, name).Id:N} {Quote(name)} to {Quote(n.Name)}. It has no pages yet."; });
                break;
            default:
                var book = Name(r.Name, "notebook");
                notes.Change($"added the notebook “{book}”", () =>
                {
                    var n = l.AddNotebook(book); if (r.Section.Trim() != "") { n.Sections[0].Name = Name(r.Section, "section"); l.Save(); }
                    said = $"Added notebook {n.Id:N} {Quote(book)} with section {n.Sections[0].Id:N} {Quote(n.Sections[0].Name)}. It has no pages yet.";
                });
                break;
        }
        return new() { Text = said };
    }
}

/// <summary>Turns text from an agent into a text box.</summary>
internal static partial class AgentText
{
    private const double Width = 640;

    /// <summary>Where text below everything else starts.</summary>
    public static double Below(IEnumerable<Item> items) => Math.Max(NoteCanvas.PaperTop, items.Select(i => i.Bounds.Bottom + 24).DefaultIfEmpty(0).Max());

    public static TextItem Item(string text, Paper paper, double size, double y, double z)
    {
        var (plain, runs) = Looks(text);
        return new() { Text = plain, Runs = runs.Length > 0 ? runs : null, X = NoteCanvas.TitleX, Y = y, W = Width, Size = size, Color = paper.Ink, Z = z };
    }

    /// <summary>The little Markdown that agents use without being asked: headings, bold and lists. Everything else stays as it is.</summary>
    internal static (string text, TextRun[] runs) Looks(string markdown)
    {
        var t = new StringBuilder(); var runs = new List<TextRun>();
        foreach (var raw in markdown.Replace("\r\n", "\n").Replace('\r', '\n').Trim('\n').Split('\n'))
        {
            if (t.Length > 0) t.Append('\n');
            // Control characters can't be drawn or typed.
            var line = string.Concat(raw.Where(c => c == '\t' || !char.IsControl(c))).TrimEnd();
            if (Heading().Match(line) is { Success: true } h)
            {
                var words = h.Groups[2].Value.Replace("**", ""); runs.Add(new(t.Length, words.Length) { Bold = true, Scale = h.Groups[1].Length switch { 1 => 1.4, 2 => 1.2, _ => 1.05 } });
                t.Append(words); continue;
            }
            line = Bullet().Replace(line, "$1•  "); int from = 0;
            foreach (Match b in Bold().Matches(line))
            {
                t.Append(line, from, b.Index - from); runs.Add(new(t.Length, b.Groups[1].Length) { Bold = true });
                t.Append(b.Groups[1].Value); from = b.Index + b.Length;
            }
            t.Append(line, from, line.Length - from);
        }
        return (t.ToString(), [.. runs]);
    }

    [GeneratedRegex(@"^(#{1,6})\s+(\S.*)$")] private static partial Regex Heading();
    [GeneratedRegex(@"^(\s*)[-*]\s+(?=\S)")] private static partial Regex Bullet();
    [GeneratedRegex(@"\*\*(?=\S)(.+?)(?<=\S)\*\*")] private static partial Regex Bold();
}

/// <summary>
/// The line between the agent tool and an open BanaNotes: a named pipe that only programs of the same Windows user can open.
/// It isn't a network connection. While BanaNotes is closed, the tool opens the notes itself, for a moment at a time.
/// </summary>
internal static class AgentLine
{
    internal const string IsOff = "The user has not let agents in. They can do that in BanaNotes, under File > AI agents.";
    /// <summary>The tool waits when it hears this, and then goes on with the closed notes.</summary>
    internal const string IsClosing = "BanaNotes is closing. Try again.";
    private const int MostAsked = 1_000_000;

    private static string Of(string root) => "BanaNotes-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(root).ToLowerInvariant())))[..16];
    /// <summary>Exists while BanaNotes is open with these notes.</summary>
    public static string AppName(string root) => Of(root);
    /// <summary>Held while the tool works with the files itself. BanaNotes waits for it before it opens them.</summary>
    public static string ToolName(string root) => Of(root) + "-tool";
    private static string PipeName(string root) => Of(root) + "-agents";

    /// <summary>Waits for a mutex. One that was left behind by a program that crashed counts as free.</summary>
    public static bool Take(Mutex m, int seconds) { try { return m.WaitOne(seconds * 1000); } catch (AbandonedMutexException) { return true; } }

    // ---- in BanaNotes ------------------------------------------------------------------------

    public static async Task Listen(string root, Func<AgentRequest, AgentAnswer> answer, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new(PipeName(root), PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop); var mine = pipe; pipe = null;
                _ = Task.Run(() => Serve(mine, answer), CancellationToken.None);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { try { await Task.Delay(1000, stop); } catch (OperationCanceledException) { } }
            finally { pipe?.Dispose(); }
        }
    }

    private static async Task Serve(NamedPipeServerStream pipe, Func<AgentRequest, AgentAnswer> answer)
    {
        using (pipe)
            try
            {
                using var late = new CancellationTokenSource(10_000);
                var asked = JsonSerializer.Deserialize<AgentRequest>(await ReadLine(pipe, MostAsked, late.Token)); if (asked == null) return;
                AgentAnswer a; try { a = answer(asked); } catch (Exception e) { a = new() { Failed = true, Text = "It didn't work. " + e.Message }; }
                await pipe.WriteAsync((byte[])[.. JsonSerializer.SerializeToUtf8Bytes(a), (byte)'\n']); pipe.WaitForPipeDrain();
            }
            // Whoever asked is gone or didn't make sense. There is nobody to tell.
            catch (Exception e) when (e is IOException or JsonException or OperationCanceledException or ObjectDisposedException) { }
    }

    private static async Task<byte[]> ReadLine(Stream s, int most, CancellationToken stop)
    {
        var all = new MemoryStream(); var some = new byte[65536];
        while (true)
        {
            int n = await s.ReadAsync(some, stop); if (n == 0) throw new IOException("BanaNotes was closed in the middle of it. If you were adding something, look whether it is there before you try again.");
            all.Write(some, 0, n); if (some[n - 1] == '\n') return all.ToArray();
            if (all.Length > most) throw new IOException("That is too much at once.");
        }
    }

    // ---- in the tool -------------------------------------------------------------------------

    public static AgentAnswer Ask(string root, AgentRequest r)
    {
        static AgentAnswer No(string why) => new() { Failed = true, Text = why };
        try
        {
            if (!File.Exists(Path.Combine(root, "library.json"))) return No($"There are no notes in {root} yet. Open BanaNotes once.");
            if (Library.AgentsIn(root) == AgentAccess.Off) return No(IsOff);
            // BanaNotes may be starting or closing right now, so this looks again until one of the two ways works.
            for (var since = Environment.TickCount64; Environment.TickCount64 - since < 15_000; Thread.Sleep(100))
            {
                using (var mine = new Mutex(false, ToolName(root)))
                {
                    if (!Take(mine, 30)) return No("Another agent is still working with these notes. Try again.");
                    try
                    {
                        if (!Mutex.TryOpenExisting(AppName(root), out var app)) return AgentDesk.Answer(new ClosedNotes(new Library(root, true)), r);
                        app.Dispose();
                    }
                    finally { mine.ReleaseMutex(); }
                }
                using var pipe = new NamedPipeClientStream(".", PipeName(root), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try { pipe.Connect(500); pipe.Write([.. JsonSerializer.SerializeToUtf8Bytes(r), (byte)'\n']); } catch (Exception e) when (e is TimeoutException or IOException) { continue; }
                using var late = new CancellationTokenSource(120_000);
                var answer = JsonSerializer.Deserialize<AgentAnswer>(ReadLine(pipe, int.MaxValue, late.Token).GetAwaiter().GetResult()) ?? No("BanaNotes gave no answer. Try again.");
                if (answer.Text != IsClosing) return answer;
            }
            throw new TimeoutException();
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException) { return No("BanaNotes is open but doesn't answer. Look whether it shows a message, or close it and try again."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return No("It didn't work. " + e.Message); }
    }
}
