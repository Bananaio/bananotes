using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace BanaNotes;

/// <summary>AI agents: answering them while the window is open, and the page under File that lets them in.</summary>
public partial class MainWindow
{
    private CancellationTokenSource? _agents;

    /// <summary>Listens only while agents are allowed in.</summary>
    private void ListenToAgents()
    {
        if ((_agents != null) == (Settings.Agents != AgentAccess.Off)) return;
        if (_agents != null) { _agents.Cancel(); _agents = null; return; }
        _agents = new(); var notes = new OpenNotes(this);
        _ = AgentLine.Listen(_library.Root, r => AgentDesk.Answer(notes, r), _agents.Token);
    }

    /// <summary>The notes in this window. Everything that touches them runs on the window's own thread.</summary>
    private sealed class OpenNotes(MainWindow w) : AgentNotes(w._library)
    {
        public override T Look<T>(Func<T> f)
        {
            T result = default!; AgentException? no = null;
            w.Dispatcher.Invoke(() => { try { result = f(); } catch (AgentException e) { no = e; } });
            return no != null ? throw no : result;
        }

        public override void Change(string what, Action change)
        {
            // Not in the middle of a stroke.
            for (int i = 0; i < 400; i++)
            {
                if (Look(() => { if (w._agents == null) throw new AgentException(AgentLine.IsClosing); if (w.Canvas.IsBusy) return false; change(); w.ShowSidebar(); w.Say($"An AI agent {what}."); return true; })) return;
                Thread.Sleep(50);
            }
            throw new AgentException("The user is writing. Try again in a moment.");
        }

        public override PageFile? Read(Guid id)
        {
            var (now, saving) = Look(() => (w._open.TryGetValue(id, out var d) ? System.Text.Json.JsonSerializer.Serialize(d.Snapshot(d == w.Canvas.Page ? w.Canvas.Typing : null), Library.Json) : null, w._saving));
            if (now != null) return System.Text.Json.JsonSerializer.Deserialize<PageFile>(now, Library.Json);
            saving.Wait(); return base.Read(id);
        }

        /// <summary>Like something done by hand: it shows at once if the page is open, and can be undone.</summary>
        public override void Append(PageRef page, string text)
        {
            var doc = w.DocOf(page) ?? throw new AgentException(AgentDesk.Unreadable);
            var there = doc.Items.AsEnumerable(); if (doc == w.Canvas.Page && w.Canvas.Typing?.Now is { } typing) there = there.Append(typing);
            doc.Change([], [AgentText.Item(text, doc.Paper, w.Settings.TextSize, AgentText.Below(there), doc.NextZ())]);
        }
    }

    // ---- the page under File --------------------------------------------------------------------

    internal static string AgentTool => Path.Combine(AppContext.BaseDirectory, "BanaNotes.Agent.exe");
    /// <summary>What starts the tool with these notes. Other than the usual ones have to be named.</summary>
    private string[] AgentCommand => string.Equals(App.LibraryFolder([]), _library.Root, StringComparison.OrdinalIgnoreCase) ? ["mcp"] : ["mcp", "--library", _library.Root];
    internal string AgentSetupLine => $"claude mcp add --scope user bananotes -- \"{AgentTool}\" {string.Join(' ', AgentCommand.Select(a => a.Contains('\\') ? $"\"{a}\"" : a))}";
    internal string AgentSetupJson => System.Text.Json.JsonSerializer.Serialize(new { mcpServers = new { bananotes = new { command = AgentTool, args = AgentCommand } } },
        new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    private UIElement AgentPanel()
    {
        var body = new StackPanel { Children = { Title2("AI agents"), Wide("Lets AI programs on this PC, such as Claude, work with your notes. Off until you choose otherwise.") } };
        foreach (var (access, name, about) in new[]
        {
            (AgentAccess.Off, "Off", "No agent gets in through BanaNotes."),
            (AgentAccess.Read, "Read", "Agents can list, search, read and look at your pages."),
            (AgentAccess.Add, "Read and add", "They can also add text, pages, sections and notebooks. BanaNotes tells you when they do. They can't change or delete anything.")
        })
        {
            var choice = new RadioButton { Content = name, GroupName = "Agents", IsChecked = Settings.Agents == access, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Left }; choice.SetResourceReference(ForegroundProperty, "Ink");
            choice.Checked += (_, _) => { Settings.Agents = access; SaveList(); ListenToAgents(); };
            var text = Wide(about); text.Margin = new Thickness(26, 2, 0, 12); body.Children.Add(choice); body.Children.Add(text);
        }
        body.Children.Add(Wide("BanaNotes itself stays offline. But what an agent reads usually goes to the company behind it, unless its AI runs on this PC."));
        body.Children.Add(Head("Connect an agent"));
        if (!File.Exists(AgentTool)) body.Children.Add(Wide("The tool BanaNotes.Agent.exe isn't beside BanaNotes. It comes with the packaged app."));
        void Copy(string icon, string label, string tip, Func<string> text) => body.Children.Add(Big(icon, label, tip, () => { if (Canvas.CopyText(text())) Say("Copied."); }));
        Copy("copy", "Copy the command for Claude Code", "Paste it into a terminal", () => AgentSetupLine);
        Copy("copy", "Copy the settings for other apps", "For the settings file of an app that supports MCP", () => AgentSetupJson);
        if (Path.Combine(AppContext.BaseDirectory, "docs", "AI-AGENTS.md") is var guide && File.Exists(guide))
            body.Children.Add(Big("book", "Read the guide", "How to connect agents, and what they can do", () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", $"\"{guide}\""))));
        return new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
    }
}
