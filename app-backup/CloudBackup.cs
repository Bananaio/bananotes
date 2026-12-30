// Backups of one app to a cloud or a folder. One file, no packages. See APP-BACKUP.md for the rules it follows.
// It has no network code and needs no sign-in: for Let's Go Cloud (Jottacloud) it starts jotta-cli, which comes with that app.
// OneDrive, Google Drive, Dropbox and others keep a folder on the PC and upload what is put there.
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AppBackup;

/// <summary>Something went wrong that the user should read. The message is written for them.</summary>
public sealed class BackupException(string message, Exception? inner = null) : Exception(message, inner);

/// <param name="Md5">Empty where the place can't tell without reading the whole file.</param>
public sealed record CloudFile(string Name, long Size, string Md5);

/// <summary>A place for backups. Paths look like "BanaNotes/2026-12-30 PC.zip" and always start with the folder of the app.</summary>
public interface ICloud
{
    /// <summary>The files directly in a folder. Empty if the folder does not exist.</summary>
    List<CloudFile> List(string folder);
    /// <summary>True if there is nothing in a folder, no folders either, or no such folder.</summary>
    bool IsEmpty(string folder);
    /// <summary>Stores a file, in place of one with the same name. Fails if it can already tell that not all of it arrived.</summary>
    void Upload(string file, string to);
    void Download(string from, string file);
}

/// <summary>Archive/Backups in Let's Go Cloud. There is no way to delete on purpose.</summary>
public sealed class LetsGoCloud : ICloud
{
    /// <summary>The cloud minds capital letters: the folder is Backups, not backups.</summary>
    public const string Root = "Backups";

    public static string? FindTool()
    {
        var places = new List<string?> { Environment.GetEnvironmentVariable("JOTTA_CLI"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LetsGo", "Update", "Data", "Current", "jotta-cli.exe") };
        places.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(p => Path.IsPathFullyQualified(p)).Select(p => Path.Combine(p, "jotta-cli.exe")));
        return places.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p));
    }

    private static string Look(string folder)
    {
        var text = Encoding.UTF8.GetString(Run(TimeSpan.FromMinutes(1), null, "ls", $"Archive/{Root}/{folder}", "--json")).Trim();
        return text.StartsWith("nothing found", StringComparison.OrdinalIgnoreCase) ? "" : text;
    }

    public bool IsEmpty(string folder) => Look(folder) is "" or "{}";

    public List<CloudFile> List(string folder)
    {
        var text = Look(folder); if (text == "") return [];
        try
        {
            using var json = JsonDocument.Parse(text);
            return !json.RootElement.TryGetProperty("Files", out var files) || files.ValueKind != JsonValueKind.Array ? []
                : [.. files.EnumerateArray().Select(f => new CloudFile(f.GetProperty("Name").GetString()!, f.GetProperty("Size").GetInt64(), f.GetProperty("Checksum").GetString()!))];
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { throw new BackupException("Let's Go Cloud gave an answer that can't be read: " + Short(text), e); }
    }

    public void Upload(string file, string to) => Run(Patience(new FileInfo(file).Length), null, "archive", file, $"--remote={Root}/{to}", "--nogui");

    public void Download(string from, string file)
    {
        // With -O it waits until everything is here. Without it the download would only be started.
        using var s = File.Create(file);
        Run(TimeSpan.FromHours(2), s, "download", "-O", $"Archive/{Root}/{from}");
    }

    private static TimeSpan Patience(long bytes) => TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(bytes / 100_000.0);
    private static string Short(string s) => s.Length <= 200 ? s : s[..200] + "…";

    private static byte[] Run(TimeSpan patience, Stream? to, params string[] args)
    {
        var tool = FindTool() ?? throw new BackupException("The Let's Go Cloud app isn't installed on this PC.");
        var start = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var p = Process.Start(start) ?? throw new BackupException("Let's Go Cloud could not be started.");
        p.StandardInput.Close();
        using var kept = new MemoryStream();
        var output = p.StandardOutput.BaseStream.CopyToAsync(to ?? kept); var errors = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit((int)Math.Min(int.MaxValue, patience.TotalMilliseconds)))
        {
            try { p.Kill(true); } catch (InvalidOperationException) { }
            throw new BackupException("Let's Go Cloud did not answer in time. Is the PC online?");
        }
        Task.WaitAll(output, errors);
        var said = (errors.Result + (to == null ? "\n" + Encoding.UTF8.GetString(kept.ToArray()) : "")).Trim();
        if (p.ExitCode != 0 || said.StartsWith("ERROR", StringComparison.Ordinal))
            throw new BackupException(said.Contains("connect", StringComparison.OrdinalIgnoreCase) || said.Contains("login", StringComparison.OrdinalIgnoreCase)
                ? "The Let's Go Cloud app isn't running or isn't signed in. Open it once, then try again. (" + Short(said) + ")" : "Let's Go Cloud reports: " + Short(said));
        return kept.ToArray();
    }
}

/// <summary>
/// The folder Backups inside another folder: one that a cloud app uploads, a USB stick, another disk or a network drive.
/// There is no way to delete here either.
/// </summary>
public sealed class FolderPlace(string folder, string? name = null) : ICloud
{
    private readonly string _name = name ?? folder;
    private string At(string path) => Path.Combine(folder, LetsGoCloud.Root, path.Replace('/', Path.DirectorySeparatorChar));
    /// <summary>A stick that isn't plugged in must not turn into a new folder somewhere else.</summary>
    private void Reach() { if (!Directory.Exists(folder)) throw new BackupException($"{_name} can't be reached. Is it connected? ({folder})"); }

    public List<CloudFile> List(string path)
    {
        Reach(); var d = new DirectoryInfo(At(path));
        // Only names and sizes. Reading the files could download all of them again where the cloud app keeps them online only.
        return !d.Exists ? [] : [.. d.EnumerateFiles().Where(f => !f.Name.EndsWith(".part")).Select(f => new CloudFile(f.Name, f.Length, ""))];
    }

    public bool IsEmpty(string path) { Reach(); return !Directory.Exists(At(path)) || !Directory.EnumerateFileSystemEntries(At(path)).Any(); }

    public void Upload(string file, string to)
    {
        Reach(); var there = At(to); var part = there + ".part"; Directory.CreateDirectory(Path.GetDirectoryName(there)!);
        try
        {
            using (var from = File.OpenRead(file)) using (var s = new FileStream(part, FileMode.Create, FileAccess.Write)) { from.CopyTo(s); s.Flush(true); }
            using (var a = File.OpenRead(file)) using (var b = File.OpenRead(part)) if (!MD5.HashData(a).SequenceEqual(MD5.HashData(b))) throw new BackupException($"{Path.GetFileName(there)} did not arrive completely in {_name}.");
            // A cloud app may be reading the old file at this moment.
            for (int i = 1; ; i++) try { File.Move(part, there, true); break; } catch (Exception e) when (i < 10 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(300); }
        }
        finally { try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    public void Download(string from, string file) { Reach(); File.Copy(At(from), file, true); }
}

/// <summary>A place that can be chosen for backups. The Id is what an app remembers.</summary>
/// <param name="Folder">Where it is on this PC, or null for Let's Go Cloud, which has no folder.</param>
/// <param name="Program">The program that uploads the folder, or null if it isn't known.</param>
public sealed record BackupPlace(string Id, string Name, string? Folder, string? Program = null)
{
    private const string Own = "Folder: ";
    public bool IsOwnFolder => Id.StartsWith(Own, StringComparison.Ordinal);
    /// <summary>False if the program that uploads the folder is known not to run at the moment.</summary>
    public bool Uploads { get { if (Program == null) return true; var p = Process.GetProcessesByName(Program); foreach (var x in p) x.Dispose(); return p.Length > 0; } }
    public ICloud Open() => Folder == null ? new LetsGoCloud() : new FolderPlace(Folder, Name);

    /// <summary>A folder someone chose. Choosing the backups themselves, or the folder Backups, means the folder around them.</summary>
    public static BackupPlace Of(string folder, string app)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        bool Is(string name) => string.Equals(Path.GetFileName(folder), name, StringComparison.OrdinalIgnoreCase);
        if (Is(app) && string.Equals(Path.GetFileName(Path.GetDirectoryName(folder)), LetsGoCloud.Root, StringComparison.OrdinalIgnoreCase)) folder = Path.GetDirectoryName(folder)!;
        if (Is(LetsGoCloud.Root) && Path.GetDirectoryName(folder) is { } outer) folder = outer;
        return new(Own + folder, folder, folder);
    }

    /// <summary>The place an app remembered, or null if it isn't on this PC any more.</summary>
    public static BackupPlace? Get(string id) => id.StartsWith(Own, StringComparison.Ordinal) ? new(id, id[Own.Length..], id[Own.Length..]) : Find().Find(p => p.Id == id);

    /// <summary>The cloud services that are set up on this PC.</summary>
    public static List<BackupPlace> Find()
    {
        var found = new List<BackupPlace>();
        void Add(string name, string? folder, string program)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder) || !Directory.Exists(folder) || found.Any(p => p.Id == name || string.Equals(p.Folder, folder, StringComparison.OrdinalIgnoreCase))) return;
            found.Add(new(name, name, folder, program));
        }
        void Try(Action a) { try { a(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or JsonException or InvalidOperationException or ArgumentException) { } }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        if (LetsGoCloud.FindTool() != null) found.Add(new("Let's Go Cloud", "Let's Go Cloud", null));
        Try(() =>
        {
            using var accounts = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts");
            foreach (var n in accounts?.GetSubKeyNames() ?? [])
            {
                using var a = accounts!.OpenSubKey(n); var company = a?.GetValue("DisplayName") as string;
                Add(n == "Personal" ? "OneDrive" : $"OneDrive ({(string.IsNullOrWhiteSpace(company) ? n : company)})", a?.GetValue("UserFolder") as string, "OneDrive");
            }
        });
        Try(() =>
        {
            // Google Drive is a drive of its own, or a folder in the user's folder. Its main folder is named in the language of the PC.
            string[] mine = ["My Drive", "Meine Ablage", "Mon Drive", "Mi unidad", "Il mio Drive", "Meu Drive", "O meu disco", "Mijn Drive", "Mój dysk"];
            foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.VolumeLabel.Contains("Google", StringComparison.OrdinalIgnoreCase)))
                foreach (var m in mine) Add("Google Drive", Path.Combine(d.Name, m), "GoogleDriveFS");
            foreach (var m in mine) Add("Google Drive", Path.Combine(home, m), "GoogleDriveFS");
        });
        foreach (var f in new[] { Path.Combine(local, "Dropbox", "info.json"), Path.Combine(roaming, "Dropbox", "info.json") }) Try(() =>
        {
            if (!File.Exists(f)) return;
            using var json = JsonDocument.Parse(File.ReadAllText(f));
            foreach (var a in json.RootElement.EnumerateObject()) if (a.Value.TryGetProperty("path", out var p)) Add(a.Name == "personal" ? "Dropbox" : $"Dropbox ({a.Name})", p.GetString(), "Dropbox");
        });
        // Its program has had several names, so whether it runs isn't checked.
        Try(() => { var f = Path.Combine(home, "iCloudDrive"); if (Directory.Exists(f)) found.Add(new("iCloud Drive", "iCloud Drive", f)); });
        Try(() =>
        {
            var f = Path.Combine(roaming, "Nextcloud", "nextcloud.cfg"); if (!File.Exists(f)) return;
            foreach (var l in File.ReadLines(f)) if (Regex.Match(l, @"\\localPath=(.+)$") is { Success: true } m) Add("Nextcloud", Path.TrimEndingDirectorySeparator(Path.GetFullPath(m.Groups[1].Value.Trim())), "nextcloud");
        });
        return found;
    }
}

/// <summary>One backup: the state of one day on one computer.</summary>
/// <param name="Md5">Empty where the place can't tell.</param>
public sealed record BackupCopy(string File, DateOnly Day, string Computer, long Size, string Md5);

/// <summary>A file to back up: its name inside the backup, with / between folders, and where it is now.</summary>
public sealed record BackupFile(string Name, string Path);

/// <summary>
/// The backups of one app, in the folder Backups/APP of a place:
///   about.txt               says what the folder is
///   2026-12-30 PC.zip       everything small, one for each day. A later backup on the same day replaces it
///   once/NAME               large files that never change under the same name (named after their content). Stored once
/// Nothing is ever deleted there.
/// </summary>
public sealed class AppBackups
{
    private sealed record OnceFile(string Name, long Size, string Md5);
    private sealed record Manifest(int Format, string App, string Computer, DateTime Made, List<OnceFile> Once);
    private const string ManifestName = "backup.json";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly ICloud _cloud; private readonly string _app, _computer;
    /// <summary>The cloud's list shows a new file only after about five seconds. This is how long a file may take to appear.</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(60);

    public AppBackups(ICloud cloud, string app, string? computer = null)
    {
        if (app.Trim() != app || app is "" or "." or ".." || app.IndexOfAny([.. Path.GetInvalidFileNameChars(), '/', '\\']) >= 0) throw new ArgumentException("Not usable as a folder name.", nameof(app));
        _cloud = cloud; _app = app; _computer = Regex.Replace(computer ?? Environment.MachineName, @"[^\p{L}\p{N}_-]", "-");
    }

    /// <summary>Makes today's backup and checks that it arrived. Blocks, so call it from a background thread.</summary>
    /// <param name="files">Packed into the zip. Files that disappear in the meantime are left out.</param>
    /// <param name="once">Large files whose content never changes under the same name. Their last names have to be unique.</param>
    public BackupCopy Save(IEnumerable<BackupFile> files, IEnumerable<BackupFile>? once = null, DateTime? now = null)
    {
        var made = now ?? DateTime.Now; CleanUp(); var work = Directory.CreateTempSubdirectory(Temp).FullName;
        try
        {
            ClaimFolder(work);
            var there = _cloud.List(_app + "/once").ToDictionary(f => f.Name); var large = new List<OnceFile>(); var sent = new List<OnceFile>();
            foreach (var f in once ?? [])
            {
                var name = f.Name[(f.Name.LastIndexOf('/') + 1)..]; var size = new FileInfo(f.Path).Length;
                if (there.TryGetValue(name, out var have) && have.Size == size) { large.Add(new(f.Name, size, have.Md5 != "" ? have.Md5 : Known(f.Path))); continue; }
                var o = new OnceFile(f.Name, size, Md5(f.Path)); _cloud.Upload(f.Path, $"{_app}/once/{name}"); large.Add(o); sent.Add(o);
            }
            if (sent.Count > 0)
            {
                Arrived("/once", [.. sent.Select(o => (o.Name[(o.Name.LastIndexOf('/') + 1)..], o.Size, o.Md5))]);
            }

            var file = $"{made:yyyy-MM-dd} {_computer}.zip"; var zipPath = Path.Combine(work, "backup.zip");
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                foreach (var f in files)
                    try
                    {
                        using var from = new FileStream(f.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        using var to = zip.CreateEntry(f.Name, CompressionLevel.Optimal).Open(); from.CopyTo(to);
                    }
                    catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
                using var m = zip.CreateEntry(ManifestName).Open(); JsonSerializer.Serialize(m, new Manifest(1, _app, _computer, made, large), Json);
            }
            var md5 = Md5(zipPath); _cloud.Upload(zipPath, $"{_app}/{file}");
            var length = new FileInfo(zipPath).Length; Arrived("", [(file, length, md5)]);
            return new(file, DateOnly.FromDateTime(made), _computer, length, md5);
        }
        finally { Remove(work); }
    }

    private void Arrived(string folder, List<(string Name, long Size, string Md5)> sent)
    {
        for (var t = Stopwatch.StartNew(); ; Thread.Sleep(1000))
        {
            var there = _cloud.List(_app + folder).ToDictionary(f => f.Name); var missing = sent.Find(s => !there.TryGetValue(s.Name, out var f) || f.Size != s.Size || f.Md5 != "" && f.Md5 != s.Md5).Name;
            if (missing == null) return;
            if (t.Elapsed >= Patience) throw new BackupException($"{missing} did not arrive completely.");
        }
    }

    /// <summary>All backups, newest first, also those of other computers.</summary>
    public List<BackupCopy> All() => [.. _cloud.List(_app).Select(f => (f, m: Regex.Match(f.Name, @"^(\d{4}-\d\d-\d\d) (.+)\.zip$")))
        .Where(x => x.m.Success && DateOnly.TryParseExact(x.m.Groups[1].Value, "yyyy-MM-dd", out _))
        .Select(x => new BackupCopy(x.f.Name, DateOnly.ParseExact(x.m.Groups[1].Value, "yyyy-MM-dd"), x.m.Groups[2].Value, x.f.Size, x.f.Md5)).OrderByDescending(c => c.File, StringComparer.Ordinal)];

    /// <summary>Puts a backup into an empty folder. It never writes over the app's own data: what to do with it is up to the app.</summary>
    /// <param name="have">For a large file by name: where it already is on this PC, or null. Then it isn't downloaded, and isn't put into the folder either.</param>
    public void Load(BackupCopy copy, string folder, Func<string, string?>? have = null)
    {
        Directory.CreateDirectory(folder);
        if (Directory.EnumerateFileSystemEntries(folder).Any()) throw new ArgumentException("The folder has to be empty.", nameof(folder));
        // Today's backup may have been replaced by a later one since the list was shown.
        copy = All().Find(c => c.File == copy.File) ?? throw new BackupException("This backup isn't there any more.");
        var zipPath = Path.Combine(folder, ".backup.zip"); _cloud.Download($"{_app}/{copy.File}", zipPath);
        if (copy.Md5 != "" && Md5(zipPath) != copy.Md5) throw new BackupException(Partly);
        // Unpacking checks every file in it as well.
        try { ZipFile.ExtractToDirectory(zipPath, folder); } catch (InvalidDataException e) { throw new BackupException(Partly, e); }
        File.Delete(zipPath);
        var list = Path.Combine(folder, ManifestName); var m = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(list)) ?? throw new BackupException("The backup has no contents list.");
        if (m.Format > 1) throw new BackupException("This backup was made by a newer version of the app.");
        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        foreach (var o in m.Once)
        {
            if (have?.Invoke(o.Name) is { } mine && File.Exists(mine) && new FileInfo(mine).Length == o.Size && Md5(mine) == o.Md5) continue;
            var to = Path.GetFullPath(Path.Combine(folder, o.Name));
            if (!to.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new BackupException("The backup contains a file outside its folder.");
            Directory.CreateDirectory(Path.GetDirectoryName(to)!); _cloud.Download($"{_app}/once/{o.Name[(o.Name.LastIndexOf('/') + 1)..]}", to);
            if (Md5(to) != o.Md5) throw new BackupException($"{o.Name} did not come back completely. Try again.");
        }
        File.Delete(list);
    }

    /// <summary>The first backup leaves a note. A folder with other things in it is never touched.</summary>
    private void ClaimFolder(string work)
    {
        if (_cloud.List(_app).Any(f => f.Name == "about.txt")) return;
        if (!_cloud.IsEmpty(_app)) throw new BackupException($"The folder {LetsGoCloud.Root}/{_app} is already used for something else.");
        var about = Path.Combine(work, "about.txt");
        File.WriteAllText(about, $"""
            Automatic backups of {_app}. Please don't rename or change these files.

            Each zip file is the state of one day on one computer. The folder "once" holds large files that several of them share.

            To get everything back without the app: unpack a zip file. Its backup.json lists the shared files under "Once".
            Copy each of them from the folder "once" to the place that "Name" says.

            """.ReplaceLineEndings("\r\n"));
        _cloud.Upload(about, $"{_app}/about.txt");
    }

    private const string Partly = "The backup did not come back completely. Try again.";
    private string Temp => $"app-backup-{_app}-";

    /// <summary>What an earlier backup left behind because the app was closed or the PC turned off in the middle of it.</summary>
    private void CleanUp()
    {
        foreach (var d in new DirectoryInfo(Path.GetTempPath()).EnumerateDirectories(Temp + "*")) if (d.CreationTime < DateTime.Now.AddDays(-1)) Remove(d.FullName);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, long, DateTime), string> Sums = new();
    /// <summary>The MD5 of a large file, worked out only once while the app runs.</summary>
    private static string Known(string path) { var f = new FileInfo(path); return Sums.GetOrAdd((path, f.Length, f.LastWriteTimeUtc), _ => Md5(path)); }

    private static string Md5(string path) { using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return Convert.ToHexStringLower(MD5.HashData(s)); }
    private static void Remove(string folder) { try { Directory.Delete(folder, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
}
