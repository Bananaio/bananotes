using System.IO;
using System.Text;
using BanaNotes;
using BanaNotes.Agent;

const string Help = """
    BanaNotes for AI agents and scripts.

      mcp                                  serve an AI app (Model Context Protocol)
      list [SECTION]                       notebooks, sections and pages
      search WORDS                         titles, typed text and PDFs
      read PAGE [PART]                     the text of a page
      view PAGE FILE.png [SHEET]           a picture of a page
      add-page SECTION TITLE [TEXT]        a new page
      add-text PAGE TEXT                   text at the end of a page
      add-section NOTEBOOK NAME            a new section
      add-notebook NAME [FIRST-SECTION]    a new notebook

    PAGE is an id from list or search. SECTION and NOTEBOOK are ids or names.
    TEXT can be - to read it from the input. --library FOLDER uses other notes.
    BanaNotes has to allow it first, under File > AI agents.
    """;

var words = args.ToList(); int at = words.IndexOf("--library");
if (at >= 0 && at + 1 >= words.Count) { Console.Error.WriteLine("--library needs a folder."); return 2; }
var root = App.LibraryFolder(args); if (at >= 0) words.RemoveRange(at, 2);

if (words is ["mcp"])
{
    new Mcp(r => AgentLine.Ask(root, r)).Run(Console.OpenStandardInput(), Console.OpenStandardOutput());
    return 0;
}

Console.OutputEncoding = new UTF8Encoding(false);
string Said(string s) { if (s != "-") return s; using var i = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)); return i.ReadToEnd(); }
int Count(string s) => int.TryParse(s, out int n) && n > 0 ? n : -1;
string? file = null;
AgentRequest? request = words switch
{
    ["list"] => new() { Do = "list" },
    ["list", var s] => new() { Do = "list", Section = s },
    ["search", _, ..] => new() { Do = "search", Text = string.Join(' ', words.Skip(1)) },
    ["read", var p] => new() { Do = "read", Page = p },
    ["read", var p, var n] => new() { Do = "read", Page = p, Number = Count(n) },
    ["view", var p, var f] => new() { Do = "view", Page = p, Name = file = f },
    ["view", var p, var f, var n] => new() { Do = "view", Page = p, Name = file = f, Number = Count(n) },
    ["add-page", var s, var t] => new() { Do = "add-page", Section = s, Name = t },
    ["add-page", var s, var t, var x] => new() { Do = "add-page", Section = s, Name = t, Text = Said(x) },
    ["add-text", var p, var x] => new() { Do = "add-text", Page = p, Text = Said(x) },
    ["add-section", var b, var n] => new() { Do = "add-section", Notebook = b, Name = n },
    ["add-notebook", var n] => new() { Do = "add-notebook", Name = n },
    ["add-notebook", var n, var s] => new() { Do = "add-notebook", Name = n, Section = s },
    _ => null
};
if (request == null) { Console.WriteLine(Help); return words.Count == 0 || words is ["help" or "--help" or "-h"] ? 0 : 2; }
var answer = AgentLine.Ask(root, request);
if (answer.Failed) { Console.Error.WriteLine(answer.Text); return 1; }
if (file != null && answer.Png != null)
    try { File.WriteAllBytes(file, answer.Png); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { Console.Error.WriteLine("The picture couldn't be saved. " + e.Message); return 1; }
Console.WriteLine(answer.Text);
return 0;
