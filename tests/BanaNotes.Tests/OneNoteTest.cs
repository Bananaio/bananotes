using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using BanaNotes;

/// <summary>Checks against the real OneNote on this PC. Not part of the normal tests, because most PCs don't have it.</summary>
internal static class OneNoteTest
{
    /// <summary>--onread SECTION_ID FOLDER: imports every page of a section and puts it next to OneNote's own PDF of it.</summary>
    public static int Compare(string section, string folder)
    {
        Directory.CreateDirectory(folder);
        var library = new Library(Path.Combine(folder, "library"));
        using var on = new OneNoteApp(); XNamespace n = OneNoteApp.Space;
        foreach (var p in XDocument.Parse(on.Tree(section)).Descendants(n + "Page"))
        {
            string id = (string)p.Attribute("ID")!, name = (string)p.Attribute("name")!;
            var reader = new OneNoteReader(library.AddAsset, library.AssetPath);
            var page = reader.Read(on.Page(id), new Paper());
            if (page.Items.Length == 0) continue;
            Console.WriteLine($"{name}: {string.Join(", ", page.Items.GroupBy(i => i.GetType().Name).Select(g => $"{g.Count()} {g.Key}"))}{string.Concat(reader.Notes.Select(x => "\n   note: " + x))}");
            foreach (var t in page.Items.OfType<TextItem>()) Console.WriteLine($"   text at {t.X:0},{t.Y:0} w {t.W:0} size {t.Size:0.0} {t.Font}: {t.Text.Replace("\n", "|")}");
            string safe = string.Concat(name.Split(Path.GetInvalidFileNameChars())), mine = Path.Combine(folder, safe + "-mine.pdf"), theirs = Path.Combine(folder, safe + "-onenote.pdf");
            File.Delete(mine); File.Delete(theirs);
            PdfExport.Save([page], library.AssetPath, mine, false);
            try { on.Publish(id, theirs, 3); } catch (OneNoteException e) { Console.WriteLine("   " + e.Message); continue; }
            SideBySide(mine, theirs, Path.Combine(folder, safe + ".png"));
        }
        return 0;
    }

    /// <summary>--onwrite FOLDER: saves a made-up notebook as OneNote files, reads them back through OneNote and compares.</summary>
    public static int RoundTrip(string folder, byte[] pdf)
    {
        int bad = 0; void Check(bool ok, string what) { if (!ok) { bad++; Console.WriteLine("FAILED: " + what); } }
        Directory.CreateDirectory(folder); var library = new Library(Path.Combine(folder, "library"));
        var asset = library.AddAsset(pdf, ".pdf"); var size = Pdf.PageSizes(library.AssetPath(asset))[0];
        float[] Wave(double x, double y, double step) => [.. Enumerable.Range(0, 60).SelectMany(i => new[] { (float)(x + i * step), (float)(y + 20 * Math.Sin(i / 6.0)), (float)(0.15 + i / 80.0) })];
        var page = new PageFile
        {
            Id = Guid.NewGuid(), Title = "Week 1 & <limits> größe ∑", Created = new DateTime(2025, 10, 6, 9, 30, 0), Paper = new Paper(PaperKind.Grid, 24) { Color = "#FFF9E5" },
            Items =
            [
                new StrokeItem { Points = Wave(60, 150, 4), Color = "#1F5FBF", Width = 3, Z = 1 }, new StrokeItem { Points = Wave(60, 210, 9), Color = "#D0342C", Width = 2, Pressure = false, Z = 2 },
                new StrokeItem { Points = Wave(60, 270, 4), Color = "#FFD400", Width = 18, Highlighter = true, Pressure = false, Z = 3 }, new StrokeItem { Points = [70, 330, .5f], Width = 4, Z = 4 },
                new ShapeItem { Kind = ShapeKind.Rectangle, X1 = 400, Y1 = 140, X2 = 560, Y2 = 220, Color = "#2E7D46", Width = 2, Z = 5 }, new ShapeItem { Kind = ShapeKind.Arrow, X1 = 400, Y1 = 260, X2 = 560, Y2 = 300, Width = 2, Z = 6 },
                new TextItem { Text = "Definition: f is continuous\n  if  & only if x < y", X = 60, Y = 350, Size = 18, Runs = [new(0, 11) { Bold = true, Color = "#D0342C" }, new(12, 1) { Italic = true, Mark = "#FFFF00" }], Z = 7 },
                new MediaItem { Asset = asset, Page = 0, X = 60, Y = 440, W = size.Width * 0.6, H = size.Height * 0.6, Z = 8 },
                (new MediaItem { Asset = asset, Page = 0, X = 700, Y = 440, W = 300, H = 300 * size.Height / size.Width, Z = 9 }).CropTo(new Rect(750, 470, 120, 90)),
            ]
        };
        var second = new PageFile { Id = Guid.NewGuid(), Title = "Dark", Created = DateTime.Now, Paper = new Paper { Color = "#1B1B1B" }, Items = [new StrokeItem { Points = Wave(60, 150, 4), Color = "#F4F4F0" }] };
        using var on = new OneNoteApp(); XNamespace n = OneNoteApp.Space; int before = XDocument.Parse(on.Tree()).Root!.Elements(n + "Notebook").Count();
        foreach (var (file, book) in new[] { ("test.one", false), ("test.onepkg", true) })
        {
            var target = Path.Combine(folder, file); var clock = System.Diagnostics.Stopwatch.StartNew();
            OneNoteWriter.Save(book ? [("Analysis: 1/2", [page]), ("Analysis: 1/2", [second])] : [("Analysis", [page, second])], "My notes", library.AssetPath, target, book);
            Check(new FileInfo(target) is { Exists: true, Length: > 5000 }, file + " exists"); Console.WriteLine($"{file}: {new FileInfo(target).Length / 1024} KB in {clock.Elapsed.TotalSeconds:0.0} s");
        }
        Check(XDocument.Parse(on.Tree()).Root!.Elements(n + "Notebook").Count() == before, "no notebook stays open in OneNote");
        // The reader needs the file inside a notebook, as the app does it.
        var pack = OneNoteImport.OpenFile(on, Path.Combine(folder, "test.onepkg"), Path.Combine(folder, "boxed"));
        try
        {
            var tree = OneNoteImport.Tree(on, pack); foreach (var p in tree.SelectMany(b => b.Children).SelectMany(s => s.Children)) p.Chosen = true;
            var r = OneNoteImport.Run(on, tree, library);
            Check(r.Pages == 2 && r.Notebooks is [{ Sections: [{ Pages.Count: 1 }, { Pages.Count: 1 }] }], $"the notebook file comes back with two sections: {r.Pages} pages, {string.Join(", ", r.Notebooks.SelectMany(b => b.Sections).Select(s => s.Name))} {string.Join(" ", r.Notes)}");
        }
        finally { on.Close(pack); }
        var id = OneNoteImport.OpenFile(on, Path.Combine(folder, "test.one"), Path.Combine(folder, "box"));
        try
        {
            var pages = XDocument.Parse(on.Tree(id)).Descendants(n + "Page").ToList(); Check(pages.Count == 2, $"two pages come back, not {pages.Count}");
            var xml = on.Page((string)pages[0].Attribute("ID")!); File.WriteAllText(Path.Combine(folder, "back.xml"), xml);
            var reader = new OneNoteReader(library.AddAsset, library.AssetPath); var back = reader.Read(xml, new Paper());
            Console.WriteLine($"back: {string.Join(", ", back.Items.GroupBy(i => i.GetType().Name).Select(g => $"{g.Count()} {g.Key}"))}{string.Concat(reader.Notes.Select(x => "\n   note: " + x))}");
            Check(back.Title == page.Title, "title: " + back.Title); Check(back.Created == page.Created, "date: " + back.Created);
            Check(back.Paper.Kind == PaperKind.Grid && back.Paper.Color == "#FFF9E5" && Math.Abs(back.Paper.Spacing - 24) < 0.2, "paper: " + back.Paper);
            var ink = back.Items.OfType<StrokeItem>().ToList();
            foreach (var s in page.Items.OfType<StrokeItem>())
            {
                var m = ink.FirstOrDefault(i => i.Color == s.Color && i.Highlighter == s.Highlighter && (i.Bounds.TopLeft - s.Bounds.TopLeft).Length < 1);
                Check(m != null, $"stroke {s.Color} at {s.Bounds}"); if (m == null) { foreach (var i in ink.Where(i => i.Color == s.Color)) Console.WriteLine("   is at " + i.Bounds); continue; }
                Check(Math.Abs(m.Width - s.Width) < 0.1 && m.Pressure == (s.Pressure && s.Points.Length > 3) && Math.Abs(m.Bounds.Width - s.Bounds.Width) < 1, $"stroke {s.Color}: width {m.Width}, pressure {m.Pressure}, {m.Bounds} instead of {s.Bounds}");
                Check(Math.Abs(m.Points[2] - s.Points[2]) < 0.02, $"pressure of {s.Color}: {m.Points[2]} instead of {s.Points[2]}");
            }
            foreach (var s in page.Items.OfType<ShapeItem>())
            {
                var parts = ink.Where(i => i.Color == s.Color && s.Bounds.IntersectsWith(i.Bounds)).Aggregate(Rect.Empty, (r, i) => Rect.Union(r, i.Bounds));
                Check(!parts.IsEmpty && (parts.TopLeft - s.Bounds.TopLeft).Length < 1.5 && (parts.BottomRight - s.Bounds.BottomRight).Length < 1.5, $"shape {s.Kind}: {parts} instead of {s.Bounds}");
            }
            var t = back.Items.OfType<TextItem>().SingleOrDefault(); var was = page.Items.OfType<TextItem>().Single();
            Check(t != null && t.Text == was.Text && Math.Abs(t.Size - 18) < 0.4 && Math.Abs(t.X - 60) < 1 && Math.Abs(t.Y - 350) < 1, $"text: {t?.Text} {t?.Size} at {t?.X},{t?.Y}");
            Check(t?.Runs?.Any(r => r is { Start: 0, Length: 11, Bold: true, Color: "#D0342C" }) == true && t.Runs.Any(r => r is { Italic: true, Mark: "#FFFF00" }), "looks of the text: " + string.Join(" ", t?.Runs ?? []));
            Check(back.Items.OfType<MediaItem>().Any(m => m.IsPdf && m.Asset == asset && Math.Abs(m.Y - 440) < 1), "the PDF page comes back as the real PDF page");
            Check(back.Items.OfType<MediaItem>().Count() == 2, "the crop comes back as a picture");
            Check(new OneNoteReader(library.AddAsset, library.AssetPath).Read(on.Page((string)pages[1].Attribute("ID")!), new Paper()).Paper.IsDark, "dark paper stays dark");
            string mine = Path.Combine(folder, "mine.pdf"), again = Path.Combine(folder, "again.pdf"); PdfExport.Save([page], library.AssetPath, mine, false); PdfExport.Save([back], library.AssetPath, again, false); SideBySide(mine, again, Path.Combine(folder, "roundtrip.png"));
            on.Publish((string)pages[0].Attribute("ID")!, Path.Combine(folder, "onenote.pdf"), 3); SideBySide(mine, Path.Combine(folder, "onenote.pdf"), Path.Combine(folder, "onenote.png"));
        }
        finally { on.Close(id); }
        // Words of six strokes, six words to a line.
        float[] Letter(double x, double y) => [.. Enumerable.Range(0, 25).SelectMany(i => new[] { (float)(x + 5 * Math.Cos(i / 4.0)), (float)(y + 9 * Math.Sin(i / 4.0)), (float)(0.2 + i / 40.0) })];
        // A full lecture: twelve PDF pages with a thousand strokes on them.
        var many = Path.Combine(folder, "many.pdf"); PdfExport.Save([.. Enumerable.Range(1, 12).Select(i => new PageFile { Title = $"Slide {i}", Items = [new TextItem { Text = new string((char)('A' + i), i * 2), X = 60, Y = 100 + i * 40, Size = 40 }] })], library.AssetPath, many, true);
        var slides = library.AddAsset(File.ReadAllBytes(many), ".pdf"); var s0 = Pdf.PageSizes(many)[0]; int count = Pdf.PageSizes(many).Count;
        var full = new PageFile { Id = Guid.NewGuid(), Title = "Full", Created = DateTime.Now, Items = [.. Enumerable.Range(0, count).Select(i => new MediaItem { Asset = slides, Page = i, X = 40, Y = 120 + i * (s0.Height + 16), W = s0.Width, H = s0.Height, Z = i }),
            .. Enumerable.Range(0, 1000).Select(i => new StrokeItem { Points = Letter(60 + i / 6 % 6 * 100 + i % 6 * 13, 150 + i / 36 * 40), Color = "#1F5FBF", Width = 2, Z = 100 + i })] };
        var time = System.Diagnostics.Stopwatch.StartNew(); var big = Path.Combine(folder, "full.one"); OneNoteWriter.Save([("Full", [full])], "Full", library.AssetPath, big, false); double wrote = time.Elapsed.TotalSeconds;
        var fullId = OneNoteImport.OpenFile(on, big, Path.Combine(folder, "fullbox"));
        try
        {
            var tree = OneNoteImport.Tree(on, fullId); foreach (var p in tree.SelectMany(b => b.Children).SelectMany(s => s.Children)) p.Chosen = true;
            time.Restart(); var fullXml = on.Page(tree[0].Children[0].Children[0].Id); double asked = time.Elapsed.TotalSeconds; time.Restart(); new OneNoteReader(library.AddAsset, library.AssetPath).Read(fullXml, new Paper()); Console.WriteLine($"   OneNote answers in {asked:0.0} s with {fullXml.Length / 1024} KB, reading it takes {time.Elapsed.TotalSeconds:0.0} s");
            time.Restart(); OneNoteWriter.Page(full, "x", library.AssetPath, folder); Console.WriteLine($"   describing the page takes {time.Elapsed.TotalSeconds:0.0} s");
            time.Restart(); var r = OneNoteImport.Run(on, tree, library); double read = time.Elapsed.TotalSeconds;
            var items = library.OpenPage(r.Notebooks[0].Sections[0].Pages[0].Id)!.Items;
            Console.WriteLine($"full lecture: {new FileInfo(big).Length / 1024} KB, saved in {wrote:0.0} s, read in {read:0.0} s; {items.Count(i => i is StrokeItem)} strokes, {items.OfType<MediaItem>().Count(m => m.IsPdf)} PDF pages {string.Join(" ", r.Notes)}");
            Check(items.Count(i => i is StrokeItem) == 1000 && items.OfType<MediaItem>().OrderBy(m => m.Y).Select(m => m.Page).SequenceEqual(Enumerable.Range(0, count)), "everything in the full lecture comes back, PDF pages in order");
        }
        finally { on.Close(fullId); }
        Check(XDocument.Parse(on.Tree()).Root!.Elements(n + "Notebook").Count() == before, "nothing stays open in OneNote afterwards");
        Console.WriteLine(bad == 0 ? "OneNote round trip: all checks passed" : $"OneNote round trip: {bad} failed");
        return bad;
    }

    public static void SideBySide(string a, string b, string png)
    {
        var v = new DrawingVisual(); double x = 0, h = 100;
        using (var dc = v.RenderOpen())
            foreach (var f in new[] { a, b })
            {
                var s = Pdf.PageSizes(f)[0]; double hh = Math.Min(s.Height, 1300);
                dc.DrawRectangle(Brushes.White, new Pen(Brushes.Gray, 1), new Rect(x, 0, s.Width, hh));
                dc.DrawImage(Pdf.Render(f, 0, new Rect(0, 0, 1, hh / s.Height), s.Width * 1.5, s.Height * 1.5), new Rect(x, 0, s.Width, hh)); x += s.Width + 10; h = Math.Max(h, hh);
            }
        var r = new RenderTargetBitmap((int)x, (int)h, 96, 96, PixelFormats.Pbgra32); r.Render(v);
        File.WriteAllBytes(png, Pictures.ToPng(r));
    }
}
