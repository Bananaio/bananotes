using System.IO;
using System.Security.Cryptography;
using AppBackup;
using BanaNotes;

/// <summary>A folder that plays the cloud, and can lose or damage what it gets.</summary>
internal sealed class PretendCloud(string root) : ICloud
{
    /// <summary>Shows a list this many times as it was before the last upload, as the real cloud does for some seconds.</summary>
    public int Late; private int _late; private List<CloudFile> _before = [];
    public bool Damages, DamagesBack, Offline; public List<string> Sent = [], Fetched = [];
    private string At(string p) => Path.Combine(root, p.Replace('/', Path.DirectorySeparatorChar));
    private void Online() { if (Offline) throw new BackupException("Let's Go Cloud did not answer in time. Is the PC online?"); }
    public List<CloudFile> List(string folder) { Online(); return _late-- > 0 ? _before : Now(folder); }
    private List<CloudFile> Now(string folder) { return !Directory.Exists(At(folder)) ? [] : [.. new DirectoryInfo(At(folder)).GetFiles().Select(f => new CloudFile(f.Name, f.Length, Convert.ToHexStringLower(MD5.HashData(File.ReadAllBytes(f.FullName)))))]; }
    public bool IsEmpty(string folder) { Online(); return !Directory.Exists(At(folder)) || !Directory.EnumerateFileSystemEntries(At(folder)).Any(); }
    public void Upload(string file, string to) { Online(); _before = Now(to[..to.LastIndexOf('/')]); _late = Late; Directory.CreateDirectory(Path.GetDirectoryName(At(to))!); File.Copy(file, At(to), true); Sent.Add(to); if (Damages) using (var s = File.OpenWrite(At(to))) s.WriteByte(1); }
    public void Download(string from, string file) { Online(); Fetched.Add(from); File.Copy(At(from), file, true); if (DamagesBack) File.AppendAllText(file, "x"); }
}

internal static class BackupTest
{
    /// <summary>A small notes folder with a page, a PDF on it and a page inside another.</summary>
    public static Library Notes(string root, byte[] pdf)
    {
        var lib = new Library(root); var s = lib.Data.Notebooks[0].Sections[0]; lib.Data.Notebooks[0].Name = "Winter semester"; s.Name = "Analysis";
        var asset = lib.AddAsset(pdf, ".pdf"); var first = s.Pages[0]; first.Title = "Limits";
        lib.SavePage(new PageFile { Id = first.Id, Title = "Limits", Items = [new MediaItem { Asset = asset, Page = 0, W = 595, H = 842 }, new TextItem { Text = "Größe ∑", X = 5, Y = 6 }] });
        var second = lib.AddPage(s, -1, 1); second.Title = "Exercises"; lib.SavePage(new PageFile { Id = second.Id, Title = "Exercises", Items = [new StrokeItem { Points = [1, 2, .5f, 30, 40, .5f] }] });
        lib.Save(); lib.SaveSettings(); return lib;
    }

    public static void Rules(string dir, byte[] pdf, Action<bool, string> check)
    {
        static string Fails(Action a) { try { a(); return ""; } catch (Exception e) when (e is BackupException or ArgumentException) { return e.Message; } }
        var cloudDir = Path.Combine(dir, "cloud"); var cloud = new PretendCloud(cloudDir); var lib = Notes(Path.Combine(dir, "notes-a"), pdf); var b = new AppBackups(cloud, "BanaNotes", "My PC!") { Patience = TimeSpan.FromSeconds(3) };
        BackupCopy Save(DateTime at) { var (files, once) = MainWindow.BackupContents(lib.Root); return b.Save(files, once, at); }
        var day = new DateTime(2026, 12, 29, 20, 0, 0); var one = Save(day);
        check(one.File == "2026-12-29 My-PC-.zip" && File.Exists(Path.Combine(cloudDir, "BanaNotes", "about.txt")), "a dated file and a note: " + one.File);
        check(cloud.Sent.Count(x => x.Contains("/once/")) == 1, "the PDF is stored by itself"); cloud.Sent.Clear();
        var two = Save(day.AddDays(1)); check(!cloud.Sent.Any(x => x.Contains("/once/")) && cloud.Sent.Count == 1, "and not again the next day"); Save(day.AddDays(1).AddHours(1)); check(b.All().Count == 2 && b.All()[0].File == two.File, "one file for each day, newest first");

        // Coming back: into an empty folder only, byte for byte
        var back = Path.Combine(dir, "back"); b.Load(one, back);
        static string All(string root) => string.Join("\n", Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".bak") && !f.Contains("index")).Select(f => Path.GetRelativePath(root, f) + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))).Order());
        check(All(back) == All(lib.Root), "everything comes back exactly"); check(Fails(() => b.Load(one, back)) != "", "never over existing files");
        var mine = new Library(Path.Combine(dir, "notes-b")); int had = mine.Data.Notebooks.Count; cloud.Fetched.Clear(); var again = Path.Combine(dir, "again"); b.Load(two, again, n => lib.AssetPath(n)); check(cloud.Fetched.Count == 1 && !Directory.Exists(Path.Combine(again, "assets")), "a PDF that is still here isn't fetched");
        var books = mine.CopyOf(back); var sec = books.Single().Sections.Single(); check(mine.Data.Notebooks.Count == had, "the list is left to the app"); mine.Data.Notebooks.AddRange(books); mine.Save();
        check(books[0].Name == "Winter semester" && sec.Pages.Select(p => (p.Title, p.Level)).SequenceEqual([("Limits", 0), ("Exercises", 1)]), "notebook, titles and levels");
        var page = new Library(mine.Root).OpenPage(sec.Pages[0].Id)!; check(page.Items.OfType<TextItem>().Single().Text == "Größe ∑" && File.ReadAllBytes(mine.AssetPath(page.Items.OfType<MediaItem>().Single().Asset)).SequenceEqual(pdf), "the pages with their PDF");
        check(sec.Pages.All(p => lib.Data.Notebooks[0].Sections[0].Pages.All(q => q.Id != p.Id)), "as new pages, so nothing can be overwritten");

        // Trouble
        cloud.Late = 2; File.WriteAllText(Path.Combine(lib.Root, "pages", "late.json"), "{}"); var late = Save(day.AddDays(1).AddHours(2)); File.Delete(Path.Combine(lib.Root, "pages", "late.json")); cloud.Late = 0;
        check(b.All()[0].Md5 == late.Md5 && late.Md5 != two.Md5, "waits until the cloud lists the new file");
        cloud.Damages = true; check(Fails(() => Save(day.AddDays(2))).Contains("arrive"), "damage on the way is noticed"); cloud.Damages = false; File.Delete(Path.Combine(cloudDir, "BanaNotes", "2026-12-31 My-PC-.zip"));
        cloud.DamagesBack = true; check(Fails(() => b.Load(one, Path.Combine(dir, "bad"))).Contains("come back"), "and on the way back"); cloud.DamagesBack = false;
        cloud.Offline = true; check(Fails(() => Save(day)).Contains("online"), "no connection is an error"); cloud.Offline = false;
        Directory.CreateDirectory(Path.Combine(cloudDir, "Proxmox", "vm")); check(Fails(() => new AppBackups(cloud, "Proxmox").Save([])).Contains("something else") && !File.Exists(Path.Combine(cloudDir, "Proxmox", "about.txt")), "a folder of something else is left alone, also if it only holds folders");
        foreach (var bad in new[] { "", "..", "a/b", "a\\b", " a" }) check(Fails(() => new AppBackups(cloud, bad)) != "", $"no folder called '{bad}'");
        b.Save([new("gone.json", Path.Combine(dir, "gone.json"))], null, day.AddDays(5)); check(b.All()[0].Day == new DateOnly(2027, 1, 3), "a file that disappears doesn't stop it");

        // A folder, as for OneDrive, a USB stick or a network drive
        var drive = Directory.CreateDirectory(Path.Combine(dir, "drive")).FullName; var inFolder = new AppBackups(new FolderPlace(drive, "OneDrive"), "BanaNotes", "PC"); var (now, big) = MainWindow.BackupContents(lib.Root);
        var f1 = inFolder.Save(now, big, day); var inside = Path.Combine(drive, "Backups", "BanaNotes"); check(File.Exists(Path.Combine(inside, f1.File)) && Directory.GetFiles(Path.Combine(inside, "once")).Length == 1, "the same files in a folder");
        var stamp = File.GetLastWriteTimeUtc(Directory.GetFiles(Path.Combine(inside, "once"))[0]); inFolder.Save(now, big, day.AddHours(1)); check(inFolder.All().Count == 1 && File.GetLastWriteTimeUtc(Directory.GetFiles(Path.Combine(inside, "once"))[0]) == stamp && !Directory.EnumerateFiles(drive, "*.part", SearchOption.AllDirectories).Any(), "large files are stored once here too");
        inFolder.Load(inFolder.All()[0], Path.Combine(dir, "from-folder")); check(All(Path.Combine(dir, "from-folder")) == All(lib.Root), "and everything comes back exactly");
        var broken = Path.Combine(inside, f1.File); var bytes = File.ReadAllBytes(broken); File.WriteAllBytes(broken, bytes[..(bytes.Length / 2)]); check(Fails(() => inFolder.Load(inFolder.All()[0], Path.Combine(dir, "half"))).Contains("come back"), "half a file is noticed");
        check(Fails(() => new AppBackups(new FolderPlace(Path.Combine(dir, "no-stick")), "BanaNotes").Save(now, big)).Contains("connected") && !Directory.Exists(Path.Combine(dir, "no-stick")), "a missing stick is not made up");
        foreach (var chosen in new[] { drive, drive + "\\", Path.Combine(drive, "Backups"), inside }) check(BackupPlace.Of(chosen, "BanaNotes").Folder == drive, "any of the folders can be chosen: " + chosen);
        var places = BackupPlace.Find(); check(places.Select(p => p.Id).Distinct().Count() == places.Count && places.All(p => p.Folder == null || Directory.Exists(p.Folder)), "the places on this PC exist"); check(BackupPlace.Get(BackupPlace.Of(drive, "x").Id)?.Folder == drive && BackupPlace.Get("Gone Drive") == null, "a remembered place");

        check(typeof(ICloud).GetMethods().All(m => !m.Name.Contains("Delete")), "nothing can be deleted in the cloud");
    }

    /// <summary>With the real cloud: --cloud save|load APP FOLDER. Only for the test folder in it.</summary>
    public static int Real(string what, string app, string folder, byte[] pdf)
    {
        if (!app.EndsWith(" test")) { Console.WriteLine("Only for folders that end with \" test\"."); return 1; }
        try
        {
            var b = new AppBackups(new LetsGoCloud(), app);
            if (what == "save") { var lib = Notes(folder, pdf); var (files, once) = MainWindow.BackupContents(lib.Root); var t = System.Diagnostics.Stopwatch.StartNew(); Console.WriteLine($"saved {b.Save(files, once)} in {t.ElapsedMilliseconds} ms"); }
            else { var c = b.All()[0]; b.Load(c, folder); Console.WriteLine("loaded " + c.File); }
            foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".bak") && !f.Contains("index")).Order()) Console.WriteLine($"{Convert.ToHexStringLower(MD5.HashData(File.ReadAllBytes(f)))} {Path.GetRelativePath(folder, f)}");
            return 0;
        }
        catch (BackupException e) { Console.WriteLine("BackupException: " + e.Message); return 1; }
    }
}
