using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using BanaNotes;
using BanaNotes.Agent;

/// <summary>The tool for AI agents: its rules, the protocol, and the real program.</summary>
internal static class AgentTest
{
    public static string Exe => Path.Combine(AppContext.BaseDirectory, "BanaNotes.Agent.exe");

    /// <summary>Runs the real tool. Returns what it wrote and its exit code.</summary>
    public static async Task<(string said, int code)> Run(string root, string input, params string[] args)
    {
        var start = new ProcessStartInfo(Exe) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false) };
        foreach (var a in args.Append("--library").Append(root)) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!; var said = p.StandardOutput.ReadToEndAsync(); var wrong = p.StandardError.ReadToEndAsync();
        await p.StandardInput.WriteAsync(input); p.StandardInput.Close();
        using var late = new CancellationTokenSource(60_000); try { await p.WaitForExitAsync(late.Token); } catch (OperationCanceledException) { p.Kill(); throw new TimeoutException("The agent tool doesn't end."); }
        return (await said + await wrong, p.ExitCode);
    }

    public static void Rules(string dir, byte[] pdf, Action<bool, string> check)
    {
        // Text
        var (plain, runs) = AgentText.Looks("# Title\r\n\r\nSome **bold** words, a*b*c and 2 ** 3\n- one\n  * two\n\u0007end");
        check(plain == "Title\n\nSome bold words, a*b*c and 2 ** 3\n•  one\n  •  two\nend", "headings, bold and lists: " + plain.Replace("\n", "\\n"));
        check(runs.Length == 2 && plain.Substring(runs[0].Start, runs[0].Length) == "Title" && runs[0].Scale > 1 && plain.Substring(runs[1].Start, runs[1].Length) == "bold" && runs[1].Bold == true, "the looks are on the right words");

        // Closed notes
        var root = Path.Combine(dir, "notes"); var lib = new Library(root); var sec = lib.Data.Notebooks[0].Sections[0]; var first = sec.Pages[0];
        var asset = lib.AddAsset(pdf, ".pdf"); var size = Pdf.PageSizes(lib.AssetPath(asset))[0];
        lib.SavePage(new PageFile { Id = first.Id, Title = "Limits", Created = DateTime.Now, Items = [new TextItem { Text = "Second line größe", X = 40, Y = 300, Z = 1 }, new TextItem { Text = "First line", X = 40, Y = 120, Z = 2 },
            new StrokeItem { Points = [60, 400, .5f, 200, 440, .5f], Z = 3, Width = 4 }, new MediaItem { Asset = asset, Page = 0, X = 40, Y = 500, W = size.Width, H = size.Height, Z = 4 }] }); first.Title = "Limits"; lib.Save();
        AgentAnswer Ask(string what, string page = "", string section = "", string notebook = "", string name = "", string text = "", int number = 0) => AgentLine.Ask(root, new() { Do = what, Page = page, Section = section, Notebook = notebook, Name = name, Text = text, Number = number });
        void Allow(AgentAccess a) { lib.Settings.Agents = a; lib.SaveSettings(); }
        string id = first.Id.ToString("N");
        check(Ask("list") is { Failed: true } off && off.Text.Contains("AI agents"), "nobody gets in at first"); check(new Settings().Agents == AgentAccess.Off, "off is the usual setting");
        Allow(AgentAccess.Read); var listBefore = File.GetLastWriteTimeUtc(Path.Combine(root, "library.json"));
        check(Ask("list").Text is var list && list.Contains("My notebook") && list.Contains($"page {id} \"Limits\""), "lists pages");
        check(Ask("search", text: "GROSSE").Failed == false && Ask("search", text: "FOURIER").Text is var found && found.Contains(id) && found.Contains("PDF"), "searches PDFs"); check(Ask("search", text: "xyzzy").Text.Contains("Nothing found"), "says when nothing is found");
        var read = Ask("read", id).Text; check(read.IndexOf("First line") is > 0 and var a1 && read.IndexOf("Second line größe") > a1 && read.IndexOf("Fourier") > read.IndexOf("Second"), "reads from top to bottom, with the PDF"); check(read.Contains("1 handwritten stroke"), "says that there is handwriting");
        var view = Ask("view", id); check(view.Png is [0x89, (byte)'P', ..] && view.Text.Contains("sheet 1 of"), "shows a picture of the page"); check(Ask("view", id, number: 99).Failed && Ask("read", id, number: 5).Failed && Ask("read", "nonsense").Failed && Ask("read", Guid.NewGuid().ToString()).Failed, "wrong numbers and ids are refused in words");
        check(Ask("add-page", section: "Notes", name: "No") is { Failed: true } no && no.Text.Contains("only read"), "reading doesn't allow adding"); check(File.GetLastWriteTimeUtc(Path.Combine(root, "library.json")) == listBefore, "reading writes nothing");
        Allow(AgentAccess.Add); var pageBefore = File.ReadAllText(Path.Combine(root, "pages", id + ".json"));
        check(!Ask("add-text", id, text: "**Summary**\nfrom an agent").Failed, "adds text"); var now = new Library(root).OpenPage(first.Id)!; var added = now.Items.OfType<TextItem>().Single(t => t.Text.StartsWith("Summary"));
        check(now.Items.Count == 5 && added.Y >= 500 + size.Height && added.Runs is [{ Bold: true }] && now.Items.All(i => i.Id == added.Id || pageBefore.Contains(i.Id.ToString())), "below everything, which all stays");
        check(!Ask("add-page", section: "My notebook / Notes", name: "New\npage", text: "Hello").Failed && new Library(root).Data.Notebooks[0].Sections[0].Pages is [_, { Title: "New page" } made] && new Library(root).OpenPage(made.Id)!.Items.Count == 1 && Ask("search", text: "hello").Text.Contains(made.Id.ToString("N")), "adds a page that can be found");
        check(!Ask("add-section", notebook: "my notebook", name: "Exams").Failed && !Ask("add-notebook", name: "Work", section: "Notes").Failed && Ask("add-page", section: "Notes", name: "x").Text.Contains("2 sections") && Ask("add-page", section: "Nowhere", name: "x").Failed, "adds sections and notebooks, and asks when a name isn't clear");
        check(Ask("add-page", section: "Exams", name: " ").Failed && Ask("add-text", id, text: new string('x', 30_000)).Failed && Ask("add-text", id).Failed && Ask("delete-page", id).Failed, "refuses what makes no sense, and deleting");
        check(AgentLine.Ask(Path.Combine(dir, "nowhere"), new() { Do = "list" }).Failed && !Directory.Exists(Path.Combine(dir, "nowhere")), "doesn't make a notes folder");
        var ids = Enumerable.Range(0, 12).AsParallel().WithDegreeOfParallelism(6).Select(i => Ask("add-page", section: "Exams", name: "At once " + i).Failed).ToList(); check(ids.All(f => !f) && new Library(root).Data.Notebooks[0].Sections[1].Pages.Count == 12, "several agents at once don't lose each other's pages");

        // The protocol
        var asked = new List<AgentRequest>(); var mcp = new Mcp(r => { asked.Add(r); return new() { Text = "ok", Png = r.Do == "view" ? [1, 2, 3] : null }; });
        JsonElement Send(Mcp to, string line) => JsonDocument.Parse(to.Answer(line)!).RootElement; const string M = "\"_meta\":{\"io.modelcontextprotocol/protocolVersion\":\"2026-07-28\",\"io.modelcontextprotocol/clientCapabilities\":{}}";
        int Code(JsonElement e) => e.GetProperty("error").GetProperty("code").GetInt32();
        var d = Send(mcp, "{\"jsonrpc\":\"2.0\",\"id\":\"a\",\"method\":\"server/discover\",\"params\":{" + M + "}}"); var dr = d.GetProperty("result");
        check(d.GetProperty("id").GetString() == "a" && dr.GetProperty("supportedVersions")[0].GetString() == "2026-07-28" && dr.GetProperty("resultType").GetString() == "complete" && dr.GetProperty("cacheScope").GetString() == "public" && dr.GetProperty("ttlMs").GetInt32() > 0 && dr.GetProperty("_meta").GetProperty("io.modelcontextprotocol/serverInfo").GetProperty("name").GetString() == "bananotes", "new protocol: discovery");
        var tools = Send(mcp, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\",\"params\":{" + M + "}}").GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
        check(tools.Count == 8 && tools.All(t => t.GetProperty("inputSchema").GetProperty("type").GetString() == "object") && tools.Count(t => t.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()) == 4, "eight tools, four of them only read");
        var seen = Send(mcp, "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"view_page\",\"arguments\":{\"page\":\"p\",\"sheet\":2}," + M + "}}").GetProperty("result");
        check(asked[^1] is { Do: "view", Page: "p", Number: 2 } && seen.GetProperty("content")[1].GetProperty("data").GetString() == "AQID" && !seen.GetProperty("isError").GetBoolean() && !seen.TryGetProperty("ttlMs", out _), "a call with a picture");
        check(Code(Send(mcp, "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/list\",\"params\":{\"_meta\":{\"io.modelcontextprotocol/protocolVersion\":\"1900-01-01\",\"io.modelcontextprotocol/clientCapabilities\":{}}}}")) == -32022, "unknown versions are refused by the book");
        check(Code(Send(mcp, "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/list\"}")) == -32602 && Code(Send(mcp, "not json")) == -32700 && Code(Send(mcp, "[]")) == -32600 && Code(Send(mcp, "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"nope\",\"params\":{" + M + "}}")) == -32601, "errors have the right numbers");
        foreach (var (args, why) in new[] { ("{}", "is missing"), ("{\"page\":5}", "text"), ("{\"page\":\"a\",\"part\":0}", "whole number"), ("{\"page\":\"a\",\"x\":1}", "no argument") })
        { int before = asked.Count; var r = Send(mcp, "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{\"name\":\"read_page\",\"arguments\":" + args + "," + M + "}}").GetProperty("result"); check(r.GetProperty("isError").GetBoolean() && asked.Count == before && r.GetProperty("content")[0].GetProperty("text").GetString()!.Contains(why), "wrong arguments are explained: " + why); }
        var older = new Mcp(_ => new() { Text = "ok" }); var hi = Send(older, "{\"jsonrpc\":\"2.0\",\"id\":0,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\",\"capabilities\":{},\"clientInfo\":{\"name\":\"t\",\"version\":\"1\"}}}").GetProperty("result");
        check(hi.GetProperty("protocolVersion").GetString() == "2025-06-18" && older.Answer("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}") == null && !Send(older, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}").GetProperty("result").TryGetProperty("resultType", out _) && Send(older, "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"ping\"}").TryGetProperty("result", out _), "older protocols with their handshake");

        // The real program
        var (said, code) = Run(root, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"search_notes\",\"arguments\":{\"query\":\"größe\"}," + M + "}}\n\n{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"view_page\",\"arguments\":{\"page\":\"" + id + "\"}," + M + "}}\n", "mcp").GetAwaiter().GetResult();
        var out2 = said.Split('\n', StringSplitOptions.RemoveEmptyEntries); check(code == 0 && out2.Length == 2 && out2.All(l => JsonDocument.Parse(l) != null) && out2[0].Contains("größe") && out2[1].Contains("image/png") && !said.StartsWith('\uFEFF'), "the program answers line by line and ends with its input");
        var piped = Run(root, "Grüße\naus der Leitung", "add-text", id, "-").GetAwaiter().GetResult(); check(piped.code == 0 && new Library(root).OpenPage(first.Id)!.Items.OfType<TextItem>().Any(t => t.Text == "Grüße\naus der Leitung"), "text from the input: " + piped.said);
        check(Run(root, "", "read", "nonsense").GetAwaiter().GetResult() is { code: 1 } && Run(root, "", "fly").GetAwaiter().GetResult() is { code: 2 }, "exit codes");
        check(!Directory.EnumerateFiles(Path.Combine(Path.GetTempPath(), "BanaNotes"), "agent-*").Any(f => File.GetLastWriteTime(f) > DateTime.Now.AddMinutes(-2)), "no pictures are left behind");
    }

    /// <summary>With the window open: the tool asks it, and what is added shows there.</summary>
    public static async Task Open(MainWindow w, Func<string, Task> shot, Action<bool, string> check)
    {
        var lib = w.LibraryForTest; var c = w.Canvas; var s = lib.Settings; var page = c.Page!; string id = page.Id.ToString("N"); var sec = lib.Locate(page.Id)!.Value.Item2;
        check((await Run(lib.Root, "", "list")).said.Contains("not let agents in"), "an open window lets nobody in at first");
        w.OpenFile("AI agents"); w.UpdateLayout(); await Task.Delay(100); await shot("file-agents.png");
        void Pick(string name) { foreach (var b in Buttons(w)) if (b.Content as string == name) b.IsChecked = true; }
        Pick("Read"); await Task.Delay(50); check(s.Agents == AgentAccess.Read, "the choice is stored"); var r = await Run(lib.Root, "", "add-text", id, "no"); check(r.code == 1 && r.said.Contains("only read"), "reading only: " + r.said);
        check(w.AgentSetupLine.StartsWith("claude mcp add") && w.AgentSetupLine.Contains(lib.Root) && JsonDocument.Parse(w.AgentSetupJson).RootElement.GetProperty("mcpServers").GetProperty("bananotes").GetProperty("args").GetArrayLength() == 3, "the settings to copy name these notes");
        Pick("Read and add"); await Task.Delay(50); w.CloseFile(); int items = page.Items.Count;
        c.StartTextForTest(new System.Windows.Point(300, 1500)); c.TypeForTest("Still typing"); check((await Run(lib.Root, "", "read", id)).said.Contains("Still typing"), "sees what is being typed");
        r = await Run(lib.Root, "", "add-text", id, "# From an agent\n- first\n- **second**"); check(r.code == 0 && page.Items.OfType<TextItem>().Any(t => t.Text.StartsWith("From an agent")) && c.IsTyping, "shows on the open page, and typing goes on: " + r.said);
        await shot("agent-added.png"); c.TypeForTest(""); c.CommitText(); page.Undo(); check(page.Items.Count == items, "and can be undone"); page.Redo(); check(page.Items.Count == items + 1, "and back"); page.Undo();
        int pages = sec.Pages.Count; r = await Run(lib.Root, "", "add-page", sec.Id.ToString(), "Agent page", "Hello"); check(r.code == 0 && sec.Pages.Count == pages + 1 && sec.Pages[^1].Title == "Agent page" && c.Page == page, "a new page is in the list, and the open page stays open: " + r.said);
        var other = sec.Pages[^1]; r = await Run(lib.Root, "", "add-text", other.Id.ToString("N"), "More"); await w.SavedForTest(); check(r.code == 0 && lib.OpenPage(other.Id)!.Items.Count == 2, "text on a page that isn't open is saved: " + r.said);
        var many = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Run(lib.Root, "", "add-text", other.Id.ToString("N"), "Many " + i))); await w.SavedForTest(); check(many.All(m => m.code == 0) && lib.OpenPage(other.Id)!.Items.Count == 8, "six at once: " + string.Join(" ", many.Where(m => m.code != 0).Select(m => m.said)));
        lib.DeletePage(sec, other); lib.DeleteForever([lib.Data.Bin[0]]); check((await Run(lib.Root, "", "read", other.Id.ToString("N"))).code == 1, "deleted pages are gone for agents too");
        w.OpenFile("AI agents"); w.UpdateLayout(); Pick("Off"); w.CloseFile(); check((await Run(lib.Root, "", "list")).code == 1 && s.Agents == AgentAccess.Off, "off is off again"); await w.SavedForTest();
    }

    private static IEnumerable<System.Windows.Controls.RadioButton> Buttons(System.Windows.DependencyObject o)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(o); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(o, i); if (c is System.Windows.Controls.RadioButton b) yield return b;
            foreach (var x in Buttons(c)) yield return x;
        }
    }
}
