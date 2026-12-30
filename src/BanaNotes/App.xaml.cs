using System.IO;
using System.Windows;

namespace BanaNotes;

public partial class App : Application
{
    private Mutex? _only;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var root = LibraryFolder(e.Args);
        _only = new Mutex(true, AgentLine.AppName(root), out bool first);
        if (!first)
        {
            // Two windows saving the same notes would overwrite each other.
            MessageBox.Show("BanaNotes is already open with these notes.", "BanaNotes");
            Shutdown(); return;
        }
        // An agent may be working with the files at this moment. From now on it asks this window instead.
        using (var tool = new Mutex(false, AgentLine.ToolName(root))) if (AgentLine.Take(tool, 20)) tool.ReleaseMutex();
        Library library;
        try { library = new Library(root); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"The notes folder can't be opened:\n{root}\n\n{x.Message}", "BanaNotes");
            Shutdown(); return;
        }
        DispatcherUnhandledException += (_, x) =>
        {
            x.Handled = true;
            Log(root, x.Exception);
            (MainWindow as MainWindow)?.AfterError();
        };
        // Too late to go on, but at least the reason is kept.
        AppDomain.CurrentDomain.UnhandledException += (_, x) => Log(root, x.ExceptionObject);
        var w = new MainWindow(library);
        MainWindow = w;
        w.Show();
    }

    private static void Log(string root, object what)
    {
        try
        {
            var f = new FileInfo(Path.Combine(root, "error.log")); if (f.Exists && f.Length > 1_000_000) f.MoveTo(f.FullName + ".old", true);
            File.AppendAllText(Path.Combine(root, "error.log"), $"{DateTime.Now:O}\n{what}\n\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// --library PATH, or the path written in location.txt, or %USERPROFILE%\BanaNotes.
    /// Not Documents: OneDrive often uploads that folder, and these notes should stay on this PC.
    /// </summary>
    internal static string LibraryFolder(string[] args)
    {
        int i = Array.IndexOf(args, "--library");
        if (i >= 0 && i + 1 < args.Length) return Path.GetFullPath(args[i + 1]);
        var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "BanaNotes");
        var pointer = Path.Combine(home, "location.txt");
        if (File.Exists(pointer) && File.ReadAllText(pointer).Trim() is { Length: > 0 } p) return Path.GetFullPath(p);
        return home;
    }
}
