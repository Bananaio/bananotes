using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AppBackup;

namespace BanaNotes;

/// <summary>Automatic backups to clouds and folders. Off until a place is chosen under File, Backup.</summary>
public partial class MainWindow
{
    /// <summary>What is known about the last backup to one place.</summary>
    internal sealed class BackupState { public DateTime? Last { get; set; } public string Notes { get; set; } = ""; public string Problem { get; set; } = ""; public DateTime? Since { get; set; } }

    // The tests put pretend places here.
    internal static Func<List<BackupPlace>> FindPlaces = BackupPlace.Find;
    internal static Func<BackupPlace, ICloud> OpenPlace = p => p.Open();
    private const string AppName = "BanaNotes";
    private static readonly TimeSpan BackupPause = TimeSpan.FromMinutes(30);
    /// <summary>For each place, by its Id. In the notes folder, as backup.json.</summary>
    private string BackupStatePath => Path.Combine(_library.Root, "backup.json");
    private Dictionary<string, BackupState>? _backups;
    private bool _backingUp, _backupWarned;
    /// <summary>The Backup page shows this again when something changes.</summary>
    private Action? _backupChanged;

    internal BackupState BackupOf(string place)
    {
        if (_backups == null)
        {
            // The version before kept this for one place only, which can't be read any more. That just means one more backup.
            try { _backups = JsonSerializer.Deserialize<Dictionary<string, BackupState>>(File.ReadAllText(BackupStatePath)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
            _backups ??= [];
        }
        return _backups.TryGetValue(place, out var s) && s != null ? s : _backups[place] = new();
    }

    private void StartBackups()
    {
        var often = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        often.Tick += (_, _) => { often.Interval = TimeSpan.FromMinutes(5); if (Settings.BackupTo.Count > 0 && !Canvas.IsBusy) _ = BackupNow(false); };
        often.Start();
    }

    /// <summary>Changes whenever a page, the list of pages or a PDF does. Settings and the open page don't count.</summary>
    private static string NotesNow(string root, byte[] lists)
    {
        using var all = new MemoryStream(); all.Write(lists);
        using (var w = new StreamWriter(all, leaveOpen: true))
            foreach (var d in new[] { "pages", "assets" })
                foreach (var f in new DirectoryInfo(Path.Combine(root, d)).EnumerateFiles().Where(f => f.Extension is not (".bak" or ".tmp")).OrderBy(f => f.Name, StringComparer.Ordinal))
                    w.Write($"{f.Name} {f.Length} {f.LastWriteTimeUtc.Ticks}\n");
        return Convert.ToHexString(SHA256.HashData(all.ToArray()));
    }

    internal static (List<BackupFile> Files, List<BackupFile> Once) BackupContents(string root)
    {
        // The list goes first. A page that is added while packing is then in the backup but not in its list, and is found again as a recovered page.
        var files = new List<BackupFile> { new("library.json", Path.Combine(root, "library.json")), new("settings.json", Path.Combine(root, "settings.json")) };
        files.AddRange(Directory.EnumerateFiles(Path.Combine(root, "pages"), "*.json").Select(f => new BackupFile("pages/" + Path.GetFileName(f), f)));
        // PDFs and pictures are named after their content, so each has to be stored only once.
        var once = Directory.EnumerateFiles(Path.Combine(root, "assets")).Where(f => !f.Contains(".tmp")).Select(f => new BackupFile("assets/" + Path.GetFileName(f), f)).ToList();
        return (files, once);
    }

    /// <summary>Backs up to every chosen place if something changed, at most every half hour. Asked for by hand it always does.</summary>
    internal async Task<bool> BackupNow(bool asked)
    {
        if (_backingUp || _busy != null) { if (asked) Say(_backingUp ? "A backup is already running." : "Wait until OneNote is done, so that the backup is complete."); return false; }
        bool Due(BackupState s) => asked || s.Last is not { } last || DateTime.Now - last >= BackupPause || DateTime.Now < last;
        var due = Settings.BackupTo.Where(id => Due(BackupOf(id))).ToList(); if (due.Count == 0) return false;
        _backingUp = true; int good = 0; var bad = new List<string>();
        try
        {
            if (asked) Canvas.CommitText();
            SaveNow(); await _saving;
            var root = _library.Root; var lists = JsonSerializer.SerializeToUtf8Bytes(new { _library.Data.Notebooks, _library.Data.Bin });
            var notes = await Task.Run(() => NotesNow(root, lists)); due.RemoveAll(id => !asked && BackupOf(id).Notes == notes); if (due.Count == 0) return false;
            _backupChanged?.Invoke(); SaveList();
            // Without words when it runs by itself: writing goes on, and only a real problem is worth a message.
            foreach (var id in due)
            {
                var state = BackupOf(id);
                try
                {
                    await Task.Run(() =>
                    {
                        var place = PlaceOf(id) ?? throw new BackupException($"{id} isn't set up on this PC any more.");
                        var (files, once) = BackupContents(root); new AppBackups(OpenPlace(place), AppName).Save(files, once);
                    });
                    _backups![id] = new() { Last = DateTime.Now, Notes = notes }; good++;
                }
                // One place that can't be reached must not keep the others from getting theirs.
                catch (Exception e)
                { state.Problem = e.Message; state.Since ??= DateTime.Now; bad.Add(NameOf(id)); }
            }
            if (asked) Say(bad.Count == 0 ? "Backed up." : $"The backup to {string.Join(" and ", bad)} didn't work.{(good > 0 ? " The other places have theirs." : "")}");
            var late = Settings.BackupTo.Where(id => BackupOf(id) is { Problem: not "" } s && DateTime.Now - (s.Last ?? s.Since) > TimeSpan.FromDays(3)).Select(NameOf).ToList();
            if (!asked && !_backupWarned && late.Count > 0) { _backupWarned = true; Say($"There has been no backup to {string.Join(" and ", late)} for days. See File, Backup."); }
            return good > 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (asked) Say("The backup didn't work. " + e.Message); return false; }
        finally
        {
            _backingUp = false;
            try { File.WriteAllText(BackupStatePath, JsonSerializer.Serialize(_backups)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            _backupChanged?.Invoke();
        }
    }

    private static BackupPlace? PlaceOf(string id) => FindPlaces().Find(p => p.Id == id) ?? BackupPlace.Get(id);
    private static string NameOf(string id) => id.StartsWith("Folder: ") ? id[8..] : id;

    /// <summary>Adds the notebooks of a backup next to the ones that are here. Nothing is replaced.</summary>
    internal async Task<int> BringBack(BackupPlace place, BackupCopy copy)
    {
        var work = Path.Combine(Path.GetTempPath(), "BanaNotes", "backup-" + Guid.NewGuid().ToString("N")); var backups = new AppBackups(OpenPlace(place), AppName);
        try
        {
            var books = await Task.Run(() =>
            {
                backups.Load(copy, work, name => name.StartsWith("assets/") ? _library.AssetPath(name) : null);
                return _library.CopyOf(work);
            });
            foreach (var b in books) if (_library.Data.Notebooks.Any(n => n.Name == b.Name)) b.Name += $" ({copy.Day:d MMM yyyy})";
            _library.Data.Notebooks.AddRange(books); SaveList(); ShowSidebar();
            return books.Sum(b => b.Sections.Sum(s => s.Pages.Count));
        }
        finally { try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    // ---- the page under File --------------------------------------------------------------------

    private UIElement BackupPanel()
    {
        var body = new StackPanel { Children = { Title2("Backup"), Head("Back up automatically to", true) } };
        var rows = new StackPanel(); var from = new StackPanel(); var old = new StackPanel { Margin = new Thickness(0, 10, 0, 0) }; var places = new List<BackupPlace>(); int asked = 0; var words = new Dictionary<string, TextBlock>();
        var now = Big("box", "Back up now", "To all the places chosen above", async () => await BackupNow(true));
        body.Children.Add(rows);
        body.Children.Add(Big("folder", "Another folder…", "A USB stick, another disk, a network drive, or the folder of another cloud service", () => { if (ChooseFolder("Choose where backups go") is { } f) Add(f); }));
        body.Children.Add(Wide("While you work, changes are backed up every half hour, and one backup is kept for each day. They aren't encrypted. Google Drive, Dropbox, iCloud Drive and Nextcloud show up here once their app is set up on this PC."));
        body.Children.Add(now); body.Children.Add(Head("Bring notes back")); body.Children.Add(from); body.Children.Add(old);

        void Add(string folder)
        {
            var p = BackupPlace.Of(folder, AppName); var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_library.Root)) + Path.DirectorySeparatorChar;
            if ((p.Folder! + Path.DirectorySeparatorChar).StartsWith(root, StringComparison.OrdinalIgnoreCase)) { Say("That is inside your notes folder. Choose a place outside it."); return; }
            // A folder that belongs to a service in the list is that service.
            var id = places.Find(x => string.Equals(x.Folder, p.Folder, StringComparison.OrdinalIgnoreCase))?.Id ?? p.Id;
            if (!Settings.BackupTo.Contains(id)) Settings.BackupTo.Add(id);
            SaveList(); Fill(); _ = BackupNow(false);
        }

        string About(BackupPlace p)
        {
            var s = BackupOf(p.Id); bool on = Settings.BackupTo.Contains(p.Id); var t = new List<string>();
            if (on) t.Add(_backingUp ? "Backing up…" : s.Last is { } last ? $"Last backup: {When(last)}." : "No backup yet.");
            if (on && !_backingUp && s.Problem != "") t.Add("The last try didn't work. " + s.Problem);
            t.Add(p.Folder == "" ? "This isn't set up on this PC any more." : p.Folder == null ? "Uploaded by the Let's Go Cloud app, to Archive/Backups/BanaNotes." : p.IsOwnFolder ? "In Backups\\BanaNotes." : $"In {Path.Combine(p.Folder, "Backups", AppName)}. The {p.Name.Split(" (")[0]} app uploads it.");
            if (on && !p.Uploads) t.Add($"{p.Name} isn't running, so new backups stay on this PC until it is.");
            if (on && p.IsOwnFolder && string.Equals(Path.GetPathRoot(p.Folder), Path.GetPathRoot(Path.GetFullPath(_library.Root)), StringComparison.OrdinalIgnoreCase) && !places.Any(x => x.Folder != null && !x.IsOwnFolder && p.Folder!.StartsWith(x.Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                t.Add("This is the same disk as your notes, so it doesn't help if that disk breaks.");
            return string.Join("\n", t);
        }

        // Asking which services exist can take a moment, for example when a network drive doesn't answer.
        async void Fill()
        {
            var found = await Task.Run(() => FindPlaces());
            foreach (var id in Settings.BackupTo) if (found.All(p => p.Id != id)) found.Add(id.StartsWith("Folder: ") ? BackupPlace.Get(id)! : new BackupPlace(id, id, "", null));
            places = found; rows.Children.Clear(); from.Children.Clear(); words.Clear();
            foreach (var p in places)
            {
                var check = new CheckBox { Content = p.Name, IsChecked = Settings.BackupTo.Contains(p.Id), Margin = new Thickness(0, 4, 0, 0) }; check.SetResourceReference(ForegroundProperty, "Ink");
                var about = Wide(About(p)); about.Margin = new Thickness(26, 2, 0, 12); words[p.Id] = about;
                check.Click += (_, _) =>
                {
                    Settings.BackupTo.Remove(p.Id); if (check.IsChecked == true) Settings.BackupTo.Add(p.Id);
                    SaveList(); Show(); if (check.IsChecked == true) _ = BackupNow(false); else if (p.IsOwnFolder) Fill();
                };
                rows.Children.Add(check); rows.Children.Add(about);
                if (p.Folder != "") from.Children.Add(Big("import", "From " + (p.IsOwnFolder ? Short(p.Name) : p.Name), $"Shows the backups in {p.Name}", () => List(p)));
            }
            from.Children.Add(Big("folder", "From another folder…", "For example a USB stick with backups from another PC", () => { if (ChooseFolder("Choose the folder with the backups") is { } f) List(BackupPlace.Of(f, AppName)); }));
            Show();
        }
        void Show()
        {
            now.IsEnabled = !_backingUp && Settings.BackupTo.Count > 0;
            foreach (var p in places) if (words.TryGetValue(p.Id, out var t)) t.Text = About(p);
        }
        _backupChanged = () => { if (body.IsLoaded) Show(); };

        async void List(BackupPlace place, bool all = false)
        {
            int mine = ++asked; old.Children.Clear(); old.Children.Add(Note($"Looking in {place.Name}…"));
            try
            {
                var copies = await Task.Run(() => new AppBackups(OpenPlace(place), AppName).All()); if (mine != asked) return; old.Children.Clear();
                old.Children.Add(Wide(copies.Count == 0 ? $"There are no backups in {place.Name} yet." : $"Backups in {place.Name}. Choose a day: its notebooks are added next to yours, so nothing you have now is replaced."));
                foreach (var c in all ? copies : copies.Take(6))
                    old.Children.Add(Big("undo", $"{c.Day:ddd, d MMM yyyy}", $"From {c.Computer}, {Math.Max(1, c.Size / 1024):N0} KB without PDFs and pictures", async () =>
                    {
                        old.IsEnabled = false; Say("Bringing the notes back…");
                        try { var n = await BringBack(place, c); Say(n == 1 ? "1 page is back, in its own notebook." : $"{n} pages are back, in their own notebooks."); }
                        catch (Exception e) when (e is BackupException or IOException or UnauthorizedAccessException or InvalidDataException or JsonException or System.ComponentModel.Win32Exception) { Say("It couldn't be brought back. " + e.Message); }
                        finally { old.IsEnabled = true; }
                    }));
                if (!all && copies.Count > 6) old.Children.Add(Big("plus", $"{copies.Count - 6} older ones", "Show all days", () => List(place, true)));
                old.UpdateLayout(); old.BringIntoView(new Rect(0, 0, 1, Math.Min(old.ActualHeight, 460)));
            }
            catch (Exception e) when (e is BackupException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { if (mine != asked) return; old.Children.Clear(); old.Children.Add(Wide(e.Message)); }
        }

        body.Children.Add(Head("By hand")); body.Children.Add(Wide("One zip file with all notebooks, PDFs, pictures and settings. To go back to it, close BanaNotes and unpack the file into the notes folder."));
        body.Children.Add(Big("box", "Save a backup file…", "Choose where to keep the copy", () => Backup()));
        body.Children.Add(Big("folder", "Open notes folder", _library.Root, () => System.Diagnostics.Process.Start("explorer.exe", $"\"{_library.Root}\"")));
        Fill();
        return new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
    }

    private string? ChooseFolder(string title) { var d = new Microsoft.Win32.OpenFolderDialog { Title = title }; return d.ShowDialog(this) == true ? d.FolderName : null; }

    private static string When(DateTime t) => t.Date == DateTime.Today ? $"today at {t:HH:mm}" : t.Date == DateTime.Today.AddDays(-1) ? $"yesterday at {t:HH:mm}" : $"{t:d MMM yyyy} at {t:HH:mm}";
}
