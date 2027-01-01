using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BanaNotes;

// Plain checks without a test framework, so building and testing need no downloads.
if ((args.Contains("--ui") || args.Contains("--looks") || args.Contains("--colors") || args.Contains("--pages") || args.Contains("--bars") || args.Contains("--fingers")) || args.Contains("--perf") || args.Contains("--thick") || args.Contains("--lag"))
{
    int code = 1; var ui = new Thread(() => code = UiTest.Run(args, MiniPdf)); ui.SetApartmentState(ApartmentState.STA); ui.Start(); ui.Join();
    return code;
}
if (args is ["--lagat", var lagTitle, var lagX, var lagY, var lagWide, var lagSpeed]) return LagTest.Other(lagTitle, int.Parse(lagX), int.Parse(lagY), int.Parse(lagWide), double.Parse(lagSpeed));
if (args is ["--panat", var panTitle, var panX, var panY, var panW, var panH]) return LagTest.Pan(panTitle, int.Parse(panX), int.Parse(panY), int.Parse(panW), int.Parse(panH));
if (args is ["--onread", var section, var folder])
{
    int code = 1; var on = new Thread(() => code = OneNoteTest.Compare(section, folder)); on.SetApartmentState(ApartmentState.STA); on.Start(); on.Join();
    return code;
}
if (args is ["--cloud", var action, var cloudApp, var cloudFolder]) return BackupTest.Real(action, cloudApp, cloudFolder, MiniPdf("Fourier series", 0));
if (args is ["--scale", var scaleAt])
{
    // Years of notes: how long the slow things take
    const int count = 3000; var t = System.Diagnostics.Stopwatch.StartNew(); void Took(string what) { Console.WriteLine($"{what,-44} {t.ElapsedMilliseconds,6} ms"); t.Restart(); }
    if (!Directory.Exists(scaleAt))
    {
        var l = new Library(scaleAt); var words = "integral limit matrix vector energy force entropy circuit signal protein market history language theorem".Split(' '); var r = new Random(1); var book = l.Data.Notebooks[0];
        for (int k = 0; k < 40; k++) book.Sections.Add(new Section { Name = "Section " + k });
        for (int i = 0; i < count; i++)
        {
            var p = new PageFile { Id = Guid.NewGuid(), Title = "Page " + i, Items = [.. Enumerable.Range(0, 3).Select(_ => new TextItem { Text = string.Join(' ', Enumerable.Range(0, 300).Select(_ => words[r.Next(words.Length)])) })] };
            l.SavePage(p); book.Sections[i % 40 + 1].Pages.Add(new PageRef { Id = p.Id, Title = p.Title });
        }
        l.Save(); Took($"making {count} pages");
    }
    t.Restart(); var lib = new Library(scaleAt); Took("opening the notes"); lib.Save(); Took("saving the list");
    lib.Search("entropy"); Took("search, common word"); lib.Search("nothing like this"); Took("search, nothing found"); MainWindow.BackupContents(scaleAt); Took("list for a backup"); return 0;
}
if (args is ["--onwrite", var output])
{
    int code = 1; var on = new Thread(() => code = OneNoteTest.RoundTrip(output, MiniPdf("Fourier series", 0))); on.SetApartmentState(ApartmentState.STA); on.Start(); on.Join();
    return code;
}
int failed = 0, passed = 0;
var dir = Path.Combine(Path.GetTempPath(), "BanaNotesTests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(dir);

void Check(bool ok, string what) { if (ok) passed++; else { failed++; Console.WriteLine("FAILED: " + what); } }
bool Near(double a, double b, double by = 0.5) => Math.Abs(a - b) <= by;
void Test(string name, Action run)
{
    try { run(); } catch (Exception e) { failed++; Console.WriteLine($"FAILED: {name}: {e}"); }
}
StrokeItem Line(double x1, double y1, double x2, double y2, double z = 1) => new() { Points = [(float)x1, (float)y1, .5f, (float)x2, (float)y2, .5f], Width = 4, Color = "#D0342C", Z = z };
byte[] Pixel(BitmapSource b, double fx, double fy)
{
    var c = new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0); var px = new byte[4];
    c.CopyPixels(new Int32Rect((int)(fx * (c.PixelWidth - 1)), (int)(fy * (c.PixelHeight - 1)), 1, 1), px, 4, 0); return px;
}

var thread = new Thread(() =>
{
    Test("pointer of an older version", () =>
{
    var old = Path.Combine(dir, "old-pointer"); Directory.CreateDirectory(old);
    File.WriteAllText(Path.Combine(old, "settings.json"), """{ "EraserSize": 23, "DrawPointer": { "Shape": "Pen", "Color": "#D0342C", "Sizes": { "Pen": 40 } } }""");
    var s = new Library(old).Settings;
    Check(s.EraserSize == 23 && s.DrawPointer.Shape == PointerShape.Rhombus && s.DrawPointer.Color == "#D0342C" && s.DrawPointer.SizeOf(PointerShape.Rhombus) == 10 && s.DrawPointer.HideWhileWriting, "the pen pointer becomes the rhombus and nothing else is lost");
});
Test("page file keeps every value", () =>
    {
        Item[] items =
        [
            Line(0, 0, 10, 10) with { Pressure = false }, new StrokeItem { Points = [1, 2, .3f], Highlighter = true },
            new ShapeItem { Kind = ShapeKind.Ellipse, X2 = 5, Y2 = 6 }, new MediaItem { Asset = "a.pdf", Page = 0, W = 10, H = 10, CropX = .25, CropW = .5 },
            new TextItem { Text = "Größe ∑", Bold = true, W = 0 }
        ];
        var back = JsonSerializer.Deserialize<PageFile>(JsonSerializer.Serialize(new PageFile { Title = "T", Paper = new(PaperKind.Grid, 22), Items = items }, Library.Json), Library.Json)!;
        Check(back.Items.Length == 5 && back.Paper == new Paper(PaperKind.Grid, 22), "all items return");
        Check(back.Items[0] is StrokeItem { Pressure: false } s && s.Points.Length == 6 && s.Id == items[0].Id, "stroke settings and id return");
        Check(back.Items[3] is MediaItem { Page: 0, CropX: .25, CropW: .5, CropH: 1 }, "first PDF page and crop return");
        Check(back.Items[4] is TextItem { Bold: true, Text: "Größe ∑" }, "text returns");
    });

    Test("looks follow the words while editing", () =>
    {
        TextRun[] bold = [new(6, 4) { Bold = true }];
        string Marked(string old, string now) => TextRun.Follow(bold, old, now) is [var r] ? now.Substring(r.Start, r.Length) : "-";
        Check(Marked("Every wave counts", "Not every wave counts") == "wave", "typing before keeps the word bold");
        Check(Marked("Every wave counts", "Every wave really counts") == "wave", "typing after does too");
        Check(Marked("Every wave counts", "Every weave counts") == "weave", "typing inside makes it longer");
        Check(Marked("Every wave counts", "Every counts") == "-", "deleting the word removes its look");
        Check(Marked("Every wave counts", "Every wa") == "wa", "cutting the end off shortens it");
        Check(Marked("Every wave counts", "Every wave counts") == "wave", "no change, no difference");
        var t = new TextItem { Text = "Every wave counts", Runs = [new(6, 4) { Bold = true, Color = "#D0342C" }] };
        Check(t.WithBold(true).Runs is [{ Bold: null, Color: "#D0342C" }] && t.WithBold(true).WithColor("#1F5FBF").Runs == null, "bold and colour for the whole box replace single words");
        Check(JsonSerializer.Deserialize<Item>(JsonSerializer.Serialize<Item>(t, Library.Json), Library.Json) is TextItem { Runs: [{ Start: 6, Bold: true }] }, "looks are saved");
        Check(!JsonSerializer.Serialize<Item>(new TextItem { Text = "a" }, Library.Json).Contains("Runs"), "plain text is stored as before");
        Check(((TextItem)t.Scale(new Point(), 2)).Runs!.Length == 1 && t.Bounds.Width > new TextItem { Text = t.Text }.Bounds.Width, "bold words take their room");
        var f = Path.Combine(dir, "looks.pdf");
        PdfExport.Save([new PageFile { Items = [new TextItem { Text = "MMMM MMMM", X = 0, Y = 0, Size = 60, Runs = [new(5, 4) { Color = "#D0342C", Mark = "#FFFF00" }] }] }], _ => "", f, false);
        var size = Pdf.PageSizes(f)[0]; var pic = new FormatConvertedBitmap(Pdf.Render(f, 0, new Rect(0, 0, 1, 1), size.Width, size.Height), PixelFormats.Bgra32, null, 0);
        var px = new byte[pic.PixelWidth * pic.PixelHeight * 4]; pic.CopyPixels(px, pic.PixelWidth * 4, 0); int red = 0, yellow = 0, black = 0;
        for (int i = 0; i < px.Length; i += 4) { if (px[i + 2] > 180 && px[i + 1] < 90) red++; else if (px[i + 2] > 240 && px[i + 1] > 240 && px[i] < 60) yellow++; else if (px[i + 2] < 60) black++; }
        Check(red > 500 && yellow > 500 && black > 500, $"all colours are in the exported PDF: {red} {yellow} {black}");
    });

    Test("reading OneNote pages", () =>
    {
        const string Ns = "xmlns:one=\"http://schemas.microsoft.com/office/onenote/2013/onenote\"";
        var lib = new Library(Path.Combine(dir, "onenote")); List<string> notes = [];
        PageFile Read(string inside) { var r = new OneNoteReader(lib.AddAsset, lib.AssetPath); var p = r.Read($"<one:Page {Ns} ID=\"x\" name=\"N\" dateTime=\"2025-10-06T07:30:00.000Z\">{inside}</one:Page>", new Paper()); notes = [.. r.Notes]; return p; }
        string Box(string oes, int y = 120, string size = "<one:Size width=\"300\" height=\"50\"/>") => $"<one:Outline><one:Position x=\"60\" y=\"{y}\" z=\"0\"/>{size}<one:OEChildren>{oes}</one:OEChildren></one:Outline>";

        var p = Read("<one:QuickStyleDef index=\"1\" name=\"h1\" fontColor=\"#1E4E79\" highlightColor=\"automatic\" font=\"Calibri\" fontSize=\"16.0\" spaceBefore=\"0.0\" spaceAfter=\"0.0\"/><one:Title><one:OE><one:T><![CDATA[Limits &amp; <span\nstyle='font-weight:bold'>series</span>]]></one:T></one:OE></one:Title>"
            + Box("<one:OE quickStyleIndex=\"1\"><one:T><![CDATA[Heading]]></one:T></one:OE><one:OE><one:T><![CDATA[one <span style='font-style:italic;color:#D0342C'>two</span>\nx<span style='vertical-align:super'>2</span>]]></one:T></one:OE><one:OE><one:List><one:Number text=\"1.\"/></one:List><one:T><![CDATA[first]]></one:T></one:OE>"));
        Check(p.Title == "Limits & series" && p.Created == new DateTime(2025, 10, 6, 7, 30, 0, DateTimeKind.Utc).ToLocalTime(), "title and date: " + p.Title);
        var texts = p.Items.OfType<TextItem>().ToList();
        Check(texts.Count == 2 && texts[0].Text == "Heading\none two x²" && texts[1].Text == "1. first", "text: " + string.Join(" / ", texts.Select(t => t.Text)));
        Check(texts[0].Runs!.Any(r => r is { Italic: true, Color: "#D0342C", Length: 3 }) && Near(texts[0].X, 80) && Near(texts[0].Y, 160), "place and looks of the text");
        Check(texts[1].X < 80 && texts[1].Y > texts[0].Y + 40, "numbers hang to the left, below the text before them");

        // Each picture of a printed PDF becomes the page itself, whatever the order; a stranger stays a picture.
        var two = Path.Combine(dir, "two.pdf"); PdfExport.Save([new PageFile { Title = "Alpha beta gamma" }, new PageFile { Title = "Nothing alike", Items = [Line(50, 300, 500, 700)] }], _ => "", two, true);
        string Shot(int n) { var s = Pdf.PageSizes(two)[n]; return Convert.ToBase64String(Pictures.ToPng(Pdf.Render(two, n, new Rect(0, 0, 1, 1), s.Width, s.Height))); }
        string Print(string data, int y) => $"<one:Image format=\"png\" isPrintOut=\"true\"><one:Position x=\"36\" y=\"{y}\" z=\"0\"/><one:Size width=\"596\" height=\"843\"/><one:Data>{data}</one:Data></one:Image>";
        var other = Path.Combine(dir, "other.pdf"); PdfExport.Save([new PageFile { Items = [Line(400, 100, 40, 900), Line(60, 60, 600, 60)] }], _ => "", other, true);
        var os = Pdf.PageSizes(other)[0]; var strange = Convert.ToBase64String(Pictures.ToPng(Pdf.Render(other, 0, new Rect(0, 0, 1, 1), os.Width, os.Height)));
        p = Read(Box($"<one:OE><one:InsertedFile pathCache=\"{two}\" preferredName=\"two.pdf\"/></one:OE>", 86) + Print(Shot(1), 160) + Print(strange, 1010) + Print(Shot(0), 1860));
        var media = p.Items.OfType<MediaItem>().OrderBy(m => m.Y).ToList();
        Check(media.Count == 3 && media[0].Page == 1 && media[1].Page == -1 && media[2].Page == 0, "printed pages: " + string.Join(" ", media.Select(m => m.Page)));
        p = Read(Box($"<one:OE><one:InsertedFile pathCache=\"{two}\" preferredName=\"two.pdf\"/></one:OE>"));
        Check(p.Items.OfType<MediaItem>().Count(m => m.IsPdf) == 2 && notes.Count == 1, "a PDF that was only attached is added below");

        p = Read(Box("<one:OE><one:InsertedFile pathCache=\"C:\\nowhere\\a.bin\" preferredName=\"table.xlsx\"/></one:OE><one:OE><one:T><![CDATA[<!--[if mathML]><math xmlns=\"http://www.w3.org/1998/Math/MathML\"><mfrac><mi>a</mi><msup><mi>b</mi><mn>2</mn></msup></mfrac></math><![endif]-->]]></one:T></one:OE>"));
        Check(p.Items.OfType<TextItem>().Any(t => t.Text.Contains("table.xlsx")) && p.Items.OfType<TextItem>().Any(t => t.Text == "a/(b²)" || t.Text == "a/b²") && notes.Count == 2, "files are named, formulas become a line: " + string.Join(" / ", p.Items.OfType<TextItem>().Select(t => t.Text)));
        p = Read("<one:Outline><one:Position x=\"-90\" y=\"-20\" z=\"0\"/><one:OEChildren><one:OE><one:T><![CDATA[left]]></one:T></one:OE></one:OEChildren></one:Outline><one:Image><one:Position x=\"0\" y=\"0\"/></one:Image><one:InkDrawing><one:Data>AAAA</one:Data></one:InkDrawing>");
        Check(p.Items.Length == 1 && p.Items[0].Bounds.X >= 0 && p.Items[0].Bounds.Y >= 60 && notes.Count >= 1, "content outside the page moves onto it, and damaged parts don't stop the rest");
    });

    Test("a page goes to OneNote's form and back", () =>
    {
        var lib = new Library(Path.Combine(dir, "back")); var wave = Enumerable.Range(0, 40).SelectMany(i => new[] { 60f + i * 3, 200f + (float)Math.Sin(i / 5.0) * 20, .2f + i / 60f }).ToArray();
        var page = new PageFile
        {
            Id = Guid.NewGuid(), Title = "A ]]> & <b>", Created = new DateTime(2025, 1, 2, 3, 4, 5), Paper = new Paper(PaperKind.Lined, 30),
            Items = [new StrokeItem { Points = wave, Color = "#1F5FBF", Width = 3 }, new StrokeItem { Points = wave, Color = "#FFD400", Width = 18, Highlighter = true, Pressure = false }, new ShapeItem { Kind = ShapeKind.Arrow, X1 = 300, Y1 = 200, X2 = 420, Y2 = 260, Color = "#2E7D46" },
                new ShapeItem { Kind = ShapeKind.Rectangle, X1 = 300, Y1 = 300, X2 = 420, Y2 = 360, Color = "#D0342C" }, new TextItem { Text = "x < y ]]> \"quoted\"\n\n  end", X = 60, Y = 400, Runs = [new(4, 1) { Underline = true }] }]
        };
        var xml = OneNoteWriter.Page(page, "id", lib.AssetPath, dir); var back = new OneNoteReader(lib.AddAsset, lib.AssetPath).Read(xml, new Paper());
        Check(back.Title == page.Title && back.Created == page.Created && back.Paper.Kind == PaperKind.Lined && Near(back.Paper.Spacing, 30), "title, date and paper: " + back.Title);
        foreach (var s in page.Items.OfType<StrokeItem>())
        {
            var m = back.Items.OfType<StrokeItem>().FirstOrDefault(i => i.Color == s.Color);
            Check(m != null && m.Highlighter == s.Highlighter && Near(m.Width, s.Width, .1) && Near(m.Bounds.X, s.Bounds.X) && Near(m.Bounds.Right, s.Bounds.Right) && Near(m.Bounds.Bottom, s.Bounds.Bottom), $"{s.Color} returns in place: {m?.Bounds} {s.Bounds}");
        }
        foreach (var s in page.Items.OfType<ShapeItem>())
        {
            var r = back.Items.OfType<StrokeItem>().Where(i => i.Color == s.Color).Aggregate(Rect.Empty, (a, i) => Rect.Union(a, i.Bounds));
            Check(!r.IsEmpty && Near(r.X, s.Bounds.X, 1.5) && Near(r.Right, s.Bounds.Right, 1.5) && Near(r.Bottom, s.Bounds.Bottom, 1.5), $"{s.Kind} returns with straight sides: {r} {s.Bounds}");
        }
        var t = back.Items.OfType<TextItem>().Single(); Check(t.Text == "x < y ]]> \"quoted\"\n\n  end" && t.Runs is [{ Start: 4, Length: 1, Underline: true }], "text returns: " + t.Text);
    });

    Test("the list of OneNote notebooks", () =>
    {
        var tree = OneNoteImport.Parse("<one:Notebooks xmlns:one=\"http://schemas.microsoft.com/office/onenote/2013/onenote\"><one:Notebook name=\"a\" nickname=\"Uni\" ID=\"1\"><one:Section name=\"Loose\" ID=\"2\"><one:Page ID=\"3\" name=\"One\" pageLevel=\"1\"/><one:Page ID=\"4\" name=\"Two\" pageLevel=\"2\"/><one:Page ID=\"5\" name=\"Gone\" isInRecycleBin=\"true\"/></one:Section><one:SectionGroup name=\"Year 1\"><one:Section name=\"Maths\" ID=\"6\" locked=\"true\"/></one:SectionGroup><one:SectionGroup name=\"Bin\" isRecycleBin=\"true\"><one:Section name=\"Old\" ID=\"7\"/></one:SectionGroup></one:Notebook><one:Notebook name=\"empty\" ID=\"8\"/></one:Notebooks>");
        Check(tree is [{ Name: "Uni", Children: [{ Name: "Loose", Children: [{ Level: 0 }, { Level: 1, Name: "Two" }] }, { Name: "Year 1 / Maths", Problem: not null }] }], "groups, locked sections and the bin");
    });

    Test("pages inside pages", () =>
    {
        // Written as names with one dot per level; + means closed.
        static List<PageRef> Make(string s) => [.. s.Split(' ').Select(x => new PageRef { Id = Guid.NewGuid(), Title = x.Trim('.', '+'), Level = x.Count(c => c == '.'), Folded = x.Contains('+') })];
        static string Text(IEnumerable<PageRef> l) => string.Join(" ", l.Select(p => new string('.', p.Level) + p.Title + (p.Folded ? "+" : "")));
        List<PageRef> l = []; List<PageRef> Of(string names) => [.. l.Where(p => names.Contains(p.Title))];
        void Moved(string start, string what, int at, int level, string want) { l = Make(start); PageTree.Move(l, PageTree.Tops(l, Of(what)), l, at, level); Check(Text(l) == want, $"{start}: {what} to {at}/{level} gives {Text(l)}, not {want}"); }
        void Shifted(string start, string what, int by, string want) { l = Make(start); PageTree.Shift(l, PageTree.Tops(l, Of(what)), by); Check(Text(l) == want, $"{start}: {what} by {by} gives {Text(l)}, not {want}"); }

        l = Make("a .b ..c .d e"); Check(Text(PageTree.Family(l, l[0])) == "a .b ..c .d" && Text(PageTree.Family(l, l[1])) == ".b ..c", "what is inside"); Check(Text(PageTree.Above(l, l[2])) == ".b a", "what is around");
        l = Make("a .b+ ..c .d e"); Check(Text(PageTree.Shown(l)) == "a .b+ .d e", "closed pages hide theirs"); l[0].Folded = true; Check(Text(PageTree.Shown(l)) == "a+ e", "also several levels");
        Check(Text(PageTree.Tops(l, Of("abe"))) == "a+ e", "pages inside chosen ones come along anyway");
        Moved("a b c", "c", 1, 1, "a .c b"); Moved("a .b c", "a", 3, 0, "c a .b"); Moved("a .b c .d", "c", 2, 1, "a .b .c ..d"); Moved("a b c d", "bd", 1, 1, "a .b .d c");
        Moved("a .b ..c d", "a", 4, 1, "d .a ..b ..c"); Moved("a .b c", "b", -1, 0, "a c b"); Moved("a b", "a", 2, 2, "b .a");
        Shifted("a b", "b", 1, "a .b"); Shifted("a b", "b", 2, "a .b"); Shifted("a .b c", "c", 2, "a .b ..c"); Shifted("a b", "a", 1, "a b"); Shifted("a .b .c", "b", -1, "a b .c"); Shifted("a b c", "bc", 1, "a .b .c"); Shifted("a b .c", "b", 1, "a .b ..c"); Shifted("a b c d", "bd", 1, "a .b c .d");
        l = Make("..a ...b c+"); PageTree.Tidy(l); Check(Text(l) == "a .b c", "impossible levels are put right: " + Text(l));

        var lib = new Library(Path.Combine(dir, "tree"));
        var s = lib.AddSection(lib.Data.Notebooks[0], "Tree"); var a = lib.AddPage(s); var b = lib.AddPage(s, 1, 1); var c = lib.AddPage(s, 2, 2); var d = lib.AddPage(s); b.Folded = true; lib.Save();
        var again = new Library(lib.Root).Data.Notebooks[0].Sections.Find(x => x.Name == "Tree")!; Check(string.Join("", again.Pages.Select(p => p.Level)) == "0120" && again.Pages[1].Folded, "levels are saved");
        lib.DeletePage(s, b); Check(s.Pages.Count == 2 && lib.Data.Bin[0] is { Inside.Count: 1 } e && e.Pages.Count() == 2, "a page goes to the bin with what is inside");
        lib.Restore(lib.Data.Bin[0]); Check(s.Pages.SequenceEqual([a, d, b, c]) && b.Level == 0 && c.Level == 1, "and comes back with it");
        lib.DeletePage(s, b); lib.DeleteForever(lib.Data.Bin); Check(lib.OpenPage(c.Id) == null, "emptying the bin removes both"); lib.DeleteSection(lib.Data.Notebooks[0], s); lib.DeleteForever(lib.Data.Bin);
    });

    Test("undo and redo", () =>
    {
        var d = new PageDoc(new PageFile { Id = Guid.NewGuid() });
        var a = Line(0, 0, 10, 0); d.Change([], [a]); var b = (Item)a.Move(new Vector(5, 0)); d.Change([a], [b]);
        d.Undo(); Check(ReferenceEquals(d.Find(a.Id), a), "undo returns the old version");
        d.Undo(); Check(d.Items.Count == 0, "undo removes the added stroke");
        d.Redo(); d.Redo(); Check(ReferenceEquals(d.Find(a.Id), b), "redo repeats both");
        d.Undo(); d.Change([], [Line(1, 1, 2, 2)]); Check(!d.CanRedo, "a new edit ends redo");
    });

    Test("moved copies do not keep the old shape", () =>
    {
        var a = Line(0, 0, 100, 0); _ = a.Bounds; var b = a.Move(new Vector(0, 50));
        Check(Near(b.Bounds.Top - a.Bounds.Top, 50), "stroke bounds follow");
        var t = new TextItem { Text = "Hello", Size = 10 }; _ = t.Bounds; Check(t.Scale(new Point(), 2).Bounds.Height > t.Bounds.Height * 1.8, "text layout follows");
    });

    Test("ink smoothing", () =>
    {
        // A quarter circle with few samples: every smoothed point should stay near the true circle.
        var p = new List<float>(); for (int i = 0; i <= 6; i++) p.AddRange([(float)(100 * Math.Cos(i * Math.PI / 12)), (float)(100 * Math.Sin(i * Math.PI / 12)), .5f]);
        var s = InkMath.Smooth(p);
        Check(s.Count > 40, "fills in points"); Check(s.Skip(12).Take(s.Count - 24).All(q => Math.Abs(Math.Sqrt(q.X * q.X + q.Y * q.Y) - 100) < 0.6), "follows the curve");
        var one = new StrokeItem { Points = [5, 5, .5f] }; Check(!one.Bounds.IsEmpty, "a dot is visible");
    });

    Test("crop geometry", () =>
    {
        var m = new MediaItem { Asset = "x", Page = 0, X = 100, Y = 200, W = 400, H = 600 };
        var c = m.CropTo(new Rect(200, 350, 100, 150));
        Check(Near(c.CropX, .25, 1e-9) && Near(c.CropY, .25, 1e-9) && Near(c.CropW, .25, 1e-9), "crop fractions");
        var f = c.FullRect; Check(Near(f.X, 100, 1e-6) && Near(f.Height, 600, 1e-6), "the full page can be found again");
        Check(c.CropTo(c.FullRect) is { IsCropped: false }, "uncrop");
    });

    Library lib = null!;
    string asset = "";
    var pdf = Path.Combine(dir, "made.pdf");
    Test("export to PDF", () =>
    {
        lib = new Library(Path.Combine(dir, "notes"));
        var png = new RenderTargetBitmap(80, 40, 96, 96, PixelFormats.Pbgra32); var v = new DrawingVisual();
        using (var dc = v.RenderOpen()) { dc.DrawRectangle(Brushes.Lime, null, new Rect(0, 0, 40, 40)); dc.DrawRectangle(Brushes.Blue, null, new Rect(40, 0, 40, 40)); }
        png.Render(v); asset = lib.AddAsset(Pictures.ToPng(png), ".png");
        var page = new PageFile { Items = [new MediaItem { Asset = asset, X = 0, Y = 0, W = 400, H = 200 }, Line(0, 300, 400, 300), new TextItem { Text = "Hi", X = 0, Y = 350, Size = 40 }] };
        PdfExport.Save(page, lib.AssetPath, pdf, false);
        var size = Pdf.PageSizes(pdf); Check(size.Count == 1, "one page");
        var img = Pdf.Render(pdf, 0, new Rect(0, 0, 1, 1), size[0].Width, size[0].Height);
        double X(double x) => (x + 24 + 2) / size[0].Width; double Y(double y) => (y + 24) / size[0].Height;
        Check(Pixel(img, X(100), Y(100)) is [< 40, > 200, < 40, _], "left half of the picture is green and upright");
        Check(Pixel(img, X(300), Y(100)) is [> 200, < 40, < 40, _], "right half is blue");
        Check(Pixel(img, X(200), Y(300)) is [< 90, < 90, > 180, _], "the ink line is where it was drawn");
    });

    Test("cropped PDF pages in exports", () =>
    {
        var name = lib.AddAsset(File.ReadAllBytes(pdf), ".pdf"); var s = Pdf.PageSizes(lib.AssetPath(name))[0];
        var whole = new MediaItem { Asset = name, Page = 0, X = 50, Y = 150, W = s.Width, H = s.Height };
        // Keep part of the blue half only, plus the whole page further down.
        var part = whole.CropTo(new Rect(50 + 26 + 220, 150 + 40, 150, 100));
        var o = Path.Combine(dir, "crop.pdf");
        PdfExport.Save(new PageFile { Items = [part, whole with { Id = Guid.NewGuid(), Y = 700 }] }, lib.AssetPath, o, false);
        var size = Pdf.PageSizes(o)[0]; var img = Pdf.Render(o, 0, new Rect(0, 0, 1, 1), size.Width, size.Height);
        double ox = 50 - 24, oy = part.Y - 24;
        byte[] At(double x, double y) => Pixel(img, (x - ox) / size.Width, (y - oy) / size.Height);
        Check(At(part.X + 75, part.Y + 50) is [> 200, < 40, < 40, _], "the kept part shows in its place");
        Check(At(part.X - 60, part.Y + 50) is [> 240, > 240, > 240, _], "the cut part does not show");
        Check(At(50 + 26 + 100, 700 + 24 + 100) is [< 40, > 200, < 40, _], "an uncropped copy of the same page is still whole");
        o = Path.Combine(dir, "grid.pdf"); // A new name: opened PDFs are remembered by path.
        PdfExport.Save(new PageFile { Paper = new(PaperKind.Grid), Items = [whole with { Y = 700 }] }, lib.AssetPath, o, false);
        size = Pdf.PageSizes(o)[0]; img = Pdf.Render(o, 0, new Rect(0, 0, 1, 1), size.Width, size.Height);
        bool White(double x) => Enumerable.Range(5, (int)s.Height - 10).All(y => Pixel(img, (x + 24) / size.Width, (y + 24) / size.Height) is [> 250, > 250, > 250, _]);
        Check(White(8) && White(15), "the grid does not show through an exported PDF page"); Check(!White(-10), "but is there around it");
    });

    Test("quick taps become dots", () =>
    {
        // Shapes of taps as a real Wacom reported them: firm at first, then sliding away while lifting.
        Check(InkMath.IsDot([0, 0, .79f, -.4f, 2.6f, .07f], 1), "sliding away while lifting");
        Check(InkMath.IsDot([0, 0, .65f, -.3f, .3f, .74f, -.7f, .5f, .78f, -1, .8f, .78f, -.1f, .7f, .07f], 1), "settling and lifting");
        Check(InkMath.IsDot([0, 0, .62f, 2.2f, .4f, .13f], 1), "sideways");
        Check(!InkMath.IsDot([0, 0, .6f, 1.5f, 3, .7f, 1, 6, .6f], 1), "a comma stays a comma");
        Check(!InkMath.IsDot([0, 0, .7f, 2, 0, .7f, 4, 0, .6f], 1), "a short dash stays a dash");
        Check(!InkMath.IsDot([0, 0, .6f, .8f, 0, .7f, .8f, 1, .7f], 5), "small marks drawn while zoomed in stay");
    });

    Test("page colours", () =>
    {
        var p = new PageFile { Paper = new Paper(PaperKind.Grid, 5 * Units.Mm) { Color = "#1B2A41", Line = "#D0342C" }, Items = [Line(0, 300, 400, 300)] };
        var back = System.Text.Json.JsonSerializer.Deserialize<PageFile>(System.Text.Json.JsonSerializer.Serialize(p, Library.Json), Library.Json)!;
        Check(back.Paper == p.Paper && back.Paper.IsDark, "are saved with the page");
        var old = System.Text.Json.JsonSerializer.Deserialize<PageFile>("{\"Paper\":{\"Kind\":\"Grid\",\"Spacing\":28}}", Library.Json)!;
        Check(old.Paper is { Color: "#FFFFFF", Line: null, Spacing: 28 }, "older pages open as they were");
        var o = Path.Combine(dir, "dark.pdf"); PdfExport.Save(p, lib.AssetPath, o, false);
        var size = Pdf.PageSizes(o)[0]; var img = Pdf.Render(o, 0, new Rect(0, 0, 1, 1), size.Width, size.Height);
        Check(Pixel(img, 0.01, 0.02) is [> 55 and < 75, > 35 and < 50, > 20 and < 35, _] || Pixel(img, 0.015, 0.05) is [> 55 and < 75, > 35 and < 50, > 20 and < 35, _], "are in the exported PDF");
        Check(Presets.Main.Concat(Presets.Papers).Concat(Presets.Bright).All(c => { Item.ParseColor(c); return true; }) && Presets.Main.Distinct().Count() == 60, "every ready-made colour is valid");
    });

    Test("letters of a PDF", () =>
    {
        var o = Path.Combine(dir, "letters.pdf"); File.WriteAllBytes(o, MiniPdf("Fourier transform basics", 0));
        var t = Pdf.Letters(o, 0); var hit = Pdf.Find(o, 0, "transform")[0]; var mid = new Point(hit.X + hit.Width / 2, hit.Y + hit.Height / 2);
        int at = t.At(mid, 0, 0); var (a, b) = t.Word(at); Check(at >= 0 && t.Text(a, b) == "transform", "finds the word under the pointer: " + t.Text(a, b));
        int from = t.Gap(new Point(hit.Left + 0.001, mid.Y), new Rect(0, 0, 1, 1), 1.4), to = t.Gap(new Point(1, mid.Y), new Rect(0, 0, 1, 1), 1.4);
        Check(t.Text(from, to) == "transform basics", "selects to the end of the line: " + t.Text(from, to)); Check(t.Lines(from, to).Count == 1, "as one box");
        Check(t.At(new Point(0.95, 0.95), 0.01, 0.01) < 0, "nothing where there is no text");
    });

    Test("A4 export", () =>
    {
        var name = lib.AddAsset(File.ReadAllBytes(pdf), ".pdf"); var pages = new List<Item>();
        for (int i = 0; i < 4; i++) pages.Add(new MediaItem { Asset = name, Page = 0, X = 36, Y = 112 + i * 1139, W = 794, H = 1123 });
        var o = Path.Combine(dir, "a4.pdf"); PdfExport.Save(new PageFile { Title = "Lecture", Paper = new(PaperKind.Lined), Items = [.. pages] }, lib.AssetPath, o, true);
        var sizes = Pdf.PageSizes(o);
        Check(sizes.All(s => Near(s.Width, 793.7, 1) && Near(s.Height, 1122.5, 1)), "every sheet is A4");
        Check(sizes.Count is 4 or 5, $"one sheet per PDF page, not {sizes.Count}");
        var cuts = PdfExport.Cut(new Rect(0, 0, 100, 250), 100, [new Rect(0, 80, 10, 40)]).ToList();
        Check(Near(cuts[0].h, 80) && Near(cuts.Sum(c => c.h), 250), "cuts move above things they would split");
    });

    Test("landscape", () =>
    {
        var shots = args is ["--sheets", var to] ? to : null; if (shots != null) Directory.CreateDirectory(shots);
        var slide = Path.Combine(dir, "slide.pdf"); PdfExport.Save(new PageFile { Paper = new() { Color = "#CBE0F5" }, Items = [new TextItem { Text = "Slide title", X = 40, Y = 40, Size = 60 }, Line(20, 20, 1000, 20), Line(1000, 20, 1000, 560), Line(1000, 560, 20, 560), Line(20, 560, 20, 20)] }, lib.AssetPath, slide, false);
        var ss = Pdf.PageSizes(slide)[0]; Check(ss.Width > ss.Height, "the slide lies"); var wide = lib.AddAsset(File.ReadAllBytes(slide), ".pdf"); var tall = lib.AddAsset(File.ReadAllBytes(pdf), ".pdf");
        PageFile Slides(string title) => new() { Title = title, Paper = new(PaperKind.Lined), Items = [.. Enumerable.Range(0, 5).Select(i => (Item)new MediaItem { Asset = wide, Page = 0, X = 36, Y = 112 + i * (794 * ss.Height / ss.Width + 16), W = 794, H = 794 * ss.Height / ss.Width, Z = i })] };
        PageFile Papers() => new() { Title = "Script", Items = [.. Enumerable.Range(0, 3).Select(i => (Item)new MediaItem { Asset = tall, Page = 0, X = 36, Y = 112 + i * 1139, W = 794, H = 1123, Z = i })] };
        PageFile Notes(double right, PaperKind kind = PaperKind.Grid, string color = "#FFFFFF") => new() { Title = "Notes", Paper = new(kind) { Color = color }, Items = [new TextItem { Text = "Written from the left", X = 60, Y = 160, Color = new Paper { Color = color }.Ink }, Line(60, 220, right, 300), Line(60, 900, 300, 1500)] };
        List<Size> Out(string file, SheetTurn turn, params PageFile[] pages)
        {
            var o = Path.Combine(dir, file + ".pdf"); PdfExport.Save(pages, lib.AssetPath, o, true, turn); var sizes = Pdf.PageSizes(o);
            for (int i = 0; shots != null && i < Math.Min(2, sizes.Count); i++) File.WriteAllBytes(Path.Combine(shots, $"{file}-{i + 1}.png"), Pictures.ToPng(Pdf.Render(o, i, new Rect(0, 0, 1, 1), sizes[i].Width * 0.5, sizes[i].Height * 0.5)));
            return sizes;
        }
        bool Lies(Size s) => Near(s.Width, 1122.5, 1) && Near(s.Height, 793.7, 1); bool Stands(Size s) => Near(s.Width, 793.7, 1) && Near(s.Height, 1122.5, 1);
        var a = Out("slides-landscape", SheetTurn.Landscape, Slides("Lecture")); Check(a.Count == 5 && a.All(Lies), $"a slide fills each lying sheet ({a.Count})");
        a = Out("slides-portrait", SheetTurn.Portrait, Slides("Lecture")); Check(a.All(Stands), "portrait stays portrait");
        a = Out("papers-landscape", SheetTurn.Landscape, Papers()); Check(a.All(Lies) && a.Count is 3 or 4, $"upright PDF pages are shrunk to a lying sheet, not cut ({a.Count})");
        a = Out("notes-landscape", SheetTurn.Landscape, Notes(700)); Check(a.All(Lies) && a.Count == 3, $"notes on lying sheets ({a.Count})");
        a = Out("wide-landscape", SheetTurn.Landscape, Notes(1400, PaperKind.Lined, "#1B2A41")); Check(a.All(Lies), "wide notes on lying sheets");
        a = Out("wide-portrait", SheetTurn.Portrait, Notes(1400, PaperKind.Lined, "#1B2A41")); Check(a.All(Stands), "and on standing ones");
        a = Out("auto", SheetTurn.Automatic, Slides("Lecture"), Papers(), Notes(700), Notes(1400)); int s1 = a.TakeWhile(Lies).Count(); Check(s1 == 5 && Lies(a[^1]) && a.Skip(5).Take(3).All(Stands), $"automatic picks for each page ({string.Concat(a.Select(x => Lies(x) ? 'L' : 'P'))})");
        // Lined paper fills the sheet, and what a cut goes through is shown on one sheet up to the cut and on the next from there
        var paper = Path.Combine(dir, "paper.pdf"); PdfExport.Save(new PageFile { Paper = new() { Color = "#CBE0F5" }, Items = [Line(300, 200, 300, 2200)] }, lib.AssetPath, paper, true, SheetTurn.Landscape);
        var first = Pdf.Render(paper, 0, new Rect(0, 0, 1, 1), 1122, 794); Check(new[] { (.01, .01), (.99, .01), (.99, .99), (.01, .99) }.All(q => Pixel(first, q.Item1, q.Item2)[2] == 0xCB), "the paper colour fills the sheet");
        double lineX = (28 + 300 * 0.75) / 841.89; Check(Pixel(first, lineX, 0.5)[2] == 0xD0 && Pixel(first, lineX, 0.99)[2] == 0xCB, "a long line stops at the lower margin"); var second = Pdf.Render(paper, 1, new Rect(0, 0, 1, 1), 1122, 794); Check(Pixel(second, lineX, 0.06)[2] == 0xD0 && Pixel(second, lineX, 0.01)[2] == 0xCB, "and goes on below the upper margin of the next sheet");
        // Every sheet of the slides holds a whole one: the blue is as tall on all of them
        var f = Path.Combine(dir, "slides-landscape.pdf"); var blue = Enumerable.Range(0, 5).Select(i => { var b = Pdf.Render(f, i, new Rect(0, 0, 1, 1), 561, 397); return Enumerable.Range(0, 100).Count(y => { var p = Pixel(b, 0.5, y / 99.0); return p[0] > 225 && p[2] < 225; }); }).ToList();
        Check(blue.Max() - blue.Min() <= 3 && blue.Min() > 60, $"no slide is cut ({string.Join(" ", blue)})");
    });

    Test("selection area", () =>
    {
        // As before this could be chosen: a frame takes what it touches, a lasso most of the ink
        static bool Before(System.Windows.Rect area, Item i) => area.Contains(i.Bounds) || i is not MediaItem { IsPdf: true } && area.IntersectsWith(i.Bounds) && i switch
        {
            StrokeItem s => s.Ink.HitTest(area, 1) || s.Points.Length <= 6,
            ShapeItem s => s.Outline.GetWidenedPathGeometry(s.Pen).FillContainsWithDetail(new RectangleGeometry(area)) != IntersectionDetail.Empty,
            _ => true
        };
        var rnd = new Random(4); double R(double a, double b) => a + rnd.NextDouble() * (b - a); int differ = 0, order = 0, taken = 0; var usual = new AreaLook();
        for (int n = 0; n < 400; n++)
        {
            double x = R(0, 500), y = R(0, 500); var pts = new List<float>(); for (int k = 0; k < rnd.Next(1, 30); k++) { pts.AddRange([(float)x, (float)y, 0.5f]); x += R(-15, 20); y += R(-15, 20); }
            Item thing = (n % 4) switch { 0 or 1 => new StrokeItem { Points = [.. pts], Width = 3 }, 2 => new ShapeItem { Kind = (ShapeKind)(n % 3), X1 = R(0, 500), Y1 = R(0, 500), X2 = R(0, 500), Y2 = R(0, 500), Width = 3 }, _ => new MediaItem { Asset = "x.png", X = R(0, 400), Y = R(0, 400), W = R(20, 200), H = R(20, 200) } };
            var area = new System.Windows.Rect(R(0, 300), R(0, 300), R(20, 400), R(20, 400)); System.Windows.Point[] ring = [area.TopLeft, area.TopRight, area.BottomRight, area.BottomLeft]; var g = new RectangleGeometry(area);
            if (AreaLook.Takes(usual.Frame, area, thing) != Before(area, thing)) differ++;
            if (thing is StrokeItem st && AreaLook.Takes(usual.Lasso, g, ring, thing) != st.Ink.HitTest(ring, 60) && !area.Contains(thing.Bounds)) differ++;
            bool[] f = [.. new[] { Take.Touched, Take.Half, Take.Whole }.Select(t => AreaLook.Takes(t, area, thing))], l = [.. new[] { Take.Touched, Take.Half, Take.Whole }.Select(t => AreaLook.Takes(t, g, ring, thing))];
            if (f[2] && !f[1] || f[1] && !f[0] || l[2] && !l[1] || l[1] && !l[0]) order++; if (f[0]) taken++;
        }
        Check(differ == 0, $"without choosing anything it selects what it did before ({differ} differ)"); Check(order == 0 && taken > 100, $"a stricter rule never takes more ({order} of {taken})");
        StrokeItem Ink(double from, double to) => new() { Points = [.. Enumerable.Range(0, 41).SelectMany(k => new[] { (float)(from + (to - from) * k / 40), 50f, 0.5f })], Width = 2 };
        var box = new System.Windows.Rect(0, 0, 100, 100); var round = new EllipseGeometry(new System.Windows.Point(50, 50), 60, 60); System.Windows.Point[] circle = [.. Enumerable.Range(0, 72).Select(k => new System.Windows.Point(50 + 60 * Math.Cos(k * Math.PI / 36), 50 + 60 * Math.Sin(k * Math.PI / 36)))];
        var pdfPage = new MediaItem { Asset = "x.pdf", Page = 0, X = 10, Y = 10, W = 200, H = 60 };
        string Which(Take t, bool lasso) => string.Concat(new (string, Item)[] { ("a", Ink(10, 90)), ("b", Ink(40, 120)), ("c", Ink(92, 300)), ("d", Ink(130, 300)), ("e", new ShapeItem { Kind = ShapeKind.Line, X1 = 20, Y1 = 20, X2 = 60, Y2 = 60, Width = 2 }), ("f", new MediaItem { Asset = "x.png", X = 40, Y = 40, W = 80, H = 20 }), ("g", new MediaItem { Asset = "x.png", X = 95, Y = 40, W = 80, H = 20 }), ("p", pdfPage), ("q", pdfPage with { W = 60 }) }
            .Where(x => lasso ? AreaLook.Takes(t, round, circle, x.Item2) : AreaLook.Takes(t, box, x.Item2)).Select(x => x.Item1));
        Check(Which(Take.Touched, false) == "abcefgq", "frame, touched: " + Which(Take.Touched, false)); Check(Which(Take.Half, false) == "abefq", "frame, half: " + Which(Take.Half, false)); Check(Which(Take.Whole, false) == "aeq", "frame, whole: " + Which(Take.Whole, false));
        Check(Which(Take.Touched, true) == "abcefgq", "lasso, touched: " + Which(Take.Touched, true)); Check(Which(Take.Half, true) == "abefq", "lasso, half: " + Which(Take.Half, true)); Check(Which(Take.Whole, true) == "aeq", "lasso, whole: " + Which(Take.Whole, true));
        // The veil of OneNote, measured on its page: white becomes 247 and the line is 147
        var fill = (SolidColorBrush)usual.Veil(); double white = 255 * (1 - fill.Opacity) + fill.Color.R * fill.Opacity; Check(Near(white, 247, 1.2) && usual.LineColor() == Color.FromRgb(147, 147, 147), $"looks like OneNote ({white:0.0})");
    });

    Test("looks of the selection area", () =>
    {
        // Everything has to be seen on white and on dark, in every combination, and a small area must not break anything
        int unseen = 0, all = 0; foreach (var paper in new[] { Colors.White, Color.FromRgb(27, 42, 65) }) foreach (var fill in Enum.GetValues<AreaFill>()) foreach (var rim in Enum.GetValues<AreaRim>()) foreach (var corners in Enum.GetValues<AreaCorners>())
        {
            var look = new AreaLook { Style = AreaStyle.Blue, Fill = fill, Rim = rim, Corners = corners }; var v = new DrawingVisual(); using (var dc = v.RenderOpen()) { dc.DrawRectangle(new SolidColorBrush(paper), null, new System.Windows.Rect(0, 0, 80, 60)); look.Draw(dc, new System.Windows.Rect(8, 8, 64, 44), paper); look.Draw(dc, new System.Windows.Rect(2, 2, 0, 0), paper); look.Draw(dc, new System.Windows.Rect(74, 2, 3, 0), paper); }
            var b = new RenderTargetBitmap(80, 60, 96, 96, PixelFormats.Pbgra32); b.Render(v); var px = new byte[80 * 60 * 4]; b.CopyPixels(px, 320, 0); int seen = 0; for (int i = 0; i < px.Length; i += 4) if (Math.Abs(px[i] - paper.B) + Math.Abs(px[i + 1] - paper.G) + Math.Abs(px[i + 2] - paper.R) > 20) seen++;
            all++; if (seen < 60) { unseen++; Console.WriteLine($"{fill} {rim} {corners}: {seen}"); }
        }
        Check(unseen == 0, $"every look can be seen ({unseen} of {all} can't)"); Check(AreaLook.Styles.Length == Enum.GetValues<AreaStyle>().Length, "every look has its values");
        var kept = JsonSerializer.Deserialize<AreaLook>(JsonSerializer.Serialize(new AreaLook { Style = AreaStyle.Lilac, Fill = AreaFill.Checks, Glow = false }, Library.Json), Library.Json)!; Check(kept is { Style: AreaStyle.Lilac, Fill: AreaFill.Checks, Glow: false, Rim: null } && kept.RimNow == AreaRim.Double, "and is kept");
    });

    Test("toolbars of older versions", () =>
    {
        var root = Path.Combine(dir, "old-bars"); Directory.CreateDirectory(root); var file = Path.Combine(root, "settings.json"); File.WriteAllText(file, """{ "FullBar": ["pens", "lasso", "eraser"], "MyBar": ["pdf"], "Area": { "Style": "Blue", "Color": "#2E7D46" } }""");
        var l = new Library(root); Check(string.Join(" ", l.Settings.FullBar) == "undo redo | pens lasso eraser" && l.Settings.MyBar is ["pdf"] && l.Settings.DrawBar[0] == "undo" && l.Settings.MoveTools, "undo and redo are added in fullscreen"); Check(l.Settings.Area is { Style: AreaStyle.Blue, Color: "#2E7D46", Fill: null }, "and the area stays as it was");
        l.Settings.FullBar.RemoveAll(k => k is "undo" or "redo"); l.SaveSettings(); Check(!new Library(root).Settings.FullBar.Contains("undo"), "once: removed, they stay away");
    });

    Test("scrolling and guessing", () =>
    {
        Check(NoteCanvas.Share(1, 24) == 0 && NoteCanvas.Share(10, 10) == 1 && NoteCanvas.Share(20, 10) == 1 && NoteCanvas.Share(6, 16) == 1, "only a movement that is almost straight is made straight"); Check(Enumerable.Range(0, 100).All(i => NoteCanvas.Share(i + 1, 100) >= NoteCanvas.Share(i, 100) && NoteCanvas.Share(i + 1, 100) - NoteCanvas.Share(i, 100) < 0.13), "without a sudden step");

        // Touchpad reports every 7 ms, pictures at the pace of the screen
        foreach (int hz in new[] { 60, 75, 120, 144, 240 })
        {
            double Way(double t) => 700 * Math.Clamp(t, 0, 0.3); double owed = 0, speed = 0, last = 0, sum = 0, ahead = 0, behind = 0; var raw = new List<double>(); var even = new List<double>();
            for (int i = 1; i <= hz; i++)
            {
                double p = Way(Math.Floor(i / (double)hz / 0.007) * 0.007), by = p - last; last = p; double step = NoteCanvas.Even(by, 1.0 / hz, ref owed, ref speed); sum += step;
                ahead = Math.Max(ahead, sum - p); behind = Math.Max(behind, p - sum); if (i > hz * 0.05 && i < hz * 0.28) { raw.Add(by * hz); even.Add(step * hz); } if (step < 0) ahead = 99;
            }
            double Rough(List<double> v) => Math.Sqrt(v.Average(x => (x / 700 - 1) * (x / 700 - 1)));
            Check(Rough(even) < Math.Max(Rough(raw) * 0.62, 0.09), $"{hz} Hz: fingers move the page evenly, {Rough(raw):P0} off becomes {Rough(even):P0}"); Check(ahead < 1e-9 && behind < 10 && Near(sum, 210, 1e-9), $"{hz} Hz: never ahead, at most {behind:0.0} px behind, ends where the fingers do");
        }

        // Straight lines that are held at some angles
        Point From = new(100, 50); Point At(double deg, double len = 200) => From + new Vector(Math.Cos(deg * Math.PI / 180), Math.Sin(deg * Math.PI / 180)) * len;
        double Held(double deg, double every, double strength) { var d = NoteCanvas.HoldAngle(From, At(deg), every, strength) - From; return Math.Atan2(d.Y, d.X) * 180 / Math.PI; }
        Check(new[] { -4.9, -2, 0, 3, 4.9 }.All(o => NoteCanvas.HoldAngle(From, At(o), 90, 5).Y == 50 && NoteCanvas.HoldAngle(From, At(180 + o), 90, 5).Y == 50 && NoteCanvas.HoldAngle(From, At(90 + o), 90, 5).X == 100 && NoteCanvas.HoldAngle(From, At(o - 90), 90, 5).X == 100), "a line that is almost level or upright is exactly that, in all four directions");
        Check(NoteCanvas.HoldAngle(From, At(3), 90, 5).X > 299.9 && NoteCanvas.HoldAngle(From, At(177), 90, 5).X < -99.9 && NoteCanvas.HoldAngle(From, At(-93), 90, 5).Y < -149.9, "it keeps its length and its direction");
        Check(NoteCanvas.HoldAngle(From, At(11), 90, 5) == At(11) && NoteCanvas.HoldAngle(From, At(45), 90, 5) == At(45) && NoteCanvas.HoldAngle(From, At(2), 0, 5) == At(2) && NoteCanvas.HoldAngle(From, At(2), 90, 0) == At(2) && NoteCanvas.HoldAngle(From, From, 90, 5) == From && NoteCanvas.HoldAngle(From, At(2), double.NaN, 5) == At(2), "other lines, and all lines with this off, stay as they are");
        Check(Near(Held(47, 45, 5), 45, 1e-6) && Near(Held(-131, 45, 5), -135, 1e-6) && Near(Held(61, 30, 5), 60, 1e-6) && Near(Held(16, 15, 3), 15, 1e-6), "45, 30 and 15 degrees hold too");
        foreach (var (every, strength) in new[] { (90.0, 5.0), (90, 20), (45, 5), (45, 20), (15, 20), (15, 1) })
        {
            double most = 0, was = Held(-179.5, every, strength); bool forward = true; var free = 0; for (double deg = -179.4; deg < 179.5; deg += 0.1) { double h = Held(deg, every, strength); double turn = ((h - was) % 360 + 540) % 360 - 180; most = Math.Max(most, Math.Abs(turn)); forward &= turn >= -1e-6; was = h; if (Near(h, deg, 1e-6)) free++; }
            Check(most < 0.21 && forward && free > 0, $"every {every} with {strength}: turning the pen never makes the line jump ({most:0.00})");
        }
        var olds = System.Text.Json.JsonSerializer.Deserialize<Settings>("{}", Library.Json)!; Check(olds.HoldAngles == 90 && olds.HoldStrength == 5, "settings of older versions hold level and upright lines");
        // Handwriting: loops of about 6 mm, two a second, 200 messages a second. The guess has to be better than no guess, and never far off.
        var g = new InkGuess(); System.Windows.Point Pen(double ms) { double t = ms / 1000; return new(60 * t + 14 * Math.Sin(t * 4 * Math.PI), 100 - 12 * Math.Cos(t * 4 * Math.PI)); } double with = 0, without = 0, worst = 0; int n = 0; var shake = new Random(3);
        for (double ms = 0; ms < 3000; ms += 5) { var p = Pen(ms); g.Add(ms, new(p.X + shake.NextDouble() * 0.2 - 0.1, p.Y + shake.NextDouble() * 0.2 - 0.1)); if (ms < 100) continue; var real = Pen(ms + 15); double miss = (g.Ahead(15) - real).Length; with += miss; without += (Pen(ms) - real).Length; worst = Math.Max(worst, miss); n++; }
        Check(with < without * 0.4 && worst < 2, $"the guess follows handwriting (off by {with / n:0.00}, {without / n:0.00} without it, {worst:0.00} at worst)");
        g.Rest(); Check((g.Ahead(20) - Pen(2995)).Length < 0.3, "a pen that rests isn't pushed on"); g.Reset(); g.Add(0, new(5, 5)); g.Add(5, new(9, 5)); Check(g.Ahead(20) == new System.Windows.Point(9, 5), "two points say too little");
        // A sharp corner: the ink must not shoot past it
        g.Reset(); double past = 0; for (int i = 0; i <= 40; i++) { g.Add(i * 5, i <= 20 ? new(i * 5, 0) : new(100, (i - 20) * 5)); past = Math.Max(past, g.Ahead(10).X - 100); } Check(past < 11, $"a sharp corner stays one ({past:0.0})");
    });

    Test("things that move straight", () =>
    {
        Vector Hold(double x, double y, double s = 12) => NoteCanvas.HoldStraight(new(x, y), s);
        Check(Hold(200, 11) == new Vector(200, 0) && Hold(-200, -11) == new Vector(-200, 0) && Hold(11, 200) == new Vector(0, 200) && Hold(-9, -200) == new Vector(0, -200), "almost straight becomes straight, in all four directions");
        Check(Hold(200, 30) == new Vector(200, 30) && Hold(150, 150) == new Vector(150, 150) && Hold(200, 5, 0) == new Vector(200, 5) && Hold(200, 5, double.NaN) == new Vector(200, 5) && Hold(0, 0) == new Vector(), "anything else is free, and it can be off");
        Check(Hold(10, 4) != new Vector(10, 0) && Hold(200, 30, 40).Y == 0, "a short way holds less, and the strength counts");
        foreach (var s in new[] { 4.0, 12, 48 })
        {
            double worst = 0; bool forward = true; for (double y = -199; y < 199; y += 0.5) { double a = Hold(200, y, s).Y, b = Hold(200, y + 0.5, s).Y; worst = Math.Max(worst, Math.Abs(b - a)); forward &= b >= a; }
            Check(worst <= 1.01 && forward, $"it never jumps with {s} ({worst:0.00})");
        }
        var olds = JsonSerializer.Deserialize<Settings>("{}", Library.Json)!; Check(olds.HoldMoves == HoldMoves.Pictures && olds.HoldMoveStrength == 12 && olds.Textures.Count == 0, "settings of older versions help with pictures");
    });

    Test("thick strokes need fewer spots", () =>
    {
        foreach (var (width, most) in new[] { (2.2, 0.75), (38.0, 0.45) })
        {
            // Fast and wavy, with changing pressure, and a hook at the end
            var pts = Enumerable.Range(0, 120).SelectMany(i => new[] { (float)(60 + i * 4), (float)(150 + 70 * Math.Sin(i / 9.0)), 0.5f + 0.4f * (float)Math.Sin(i / 15.0) }).Concat([520f, 130f, .6f, 500f, 140f, .6f]).ToArray();
            var s = new StrokeItem { Points = pts, Width = width, Color = "#000000" }; var all = s.FullInk; int a = all.StylusPoints.Count, b = s.Ink.StylusPoints.Count;
            byte[] Draw(System.Windows.Ink.Stroke k) { var v = new DrawingVisual(); using (var dc = v.RenderOpen()) { dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 1200, 600)); dc.PushTransform(new ScaleTransform(2, 2)); k.Draw(dc); } var r = new RenderTargetBitmap(1200, 600, 96, 96, PixelFormats.Pbgra32); r.Render(v); var px = new byte[1200 * 600 * 4]; r.CopyPixels(px, 4800, 0); return px; }
            var (x, y) = (Draw(all), Draw(s.Ink)); int worst = 0, off = 0; for (int i = 0; i < x.Length; i += 4) { int d = Math.Abs(x[i] - y[i]); worst = Math.Max(worst, d); if (d > 40) off++; }
            Check(b < a * most && s.Ink.StylusPoints[^1] == all.StylusPoints[^1] && s.Ink.StylusPoints[0] == all.StylusPoints[0], $"width {width}: {b} of {a} spots are left"); Check(worst < 90 && off < 40, $"width {width}: it looks the same ({worst} of 255 at most, {off} pixels)");
        }
        Check(new StrokeItem { Points = [5, 5, .5f], Width = 38 }.Ink.StylusPoints.Count == 1 && new StrokeItem { Points = [5, 5, .5f, 5, 5, .9f, 5, 5, .5f], Width = 38 }.Ink.GetBounds().Width > 38, "dots and pressure on one spot stay");
    });

    Test("textures", () =>
    {
        var root = Path.Combine(dir, "textures"); var l = new Library(root); Textures.Folder = Path.Combine(root, "assets");
        // Left half red, right half blue: as a repeated pattern its edges differ as much as its middle, so it needs no mirror.
        string Made(string name, int w, int h, Func<int, int, Color> color)
        {
            var px = new byte[w * h * 4]; for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { var q = color(x, y); int i = (y * w + x) * 4; px[i] = q.B; px[i + 1] = q.G; px[i + 2] = q.R; px[i + 3] = q.A; }
            var f = Path.Combine(dir, name); File.WriteAllBytes(f, Pictures.ToPng(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4))); return f;
        }
        var t = Textures.Add(l, Made("halves.png", 64, 64, (x, _) => x < 32 ? Colors.Red : Colors.Blue)); var tex = new Texture { File = t.File, Size = 40 };
        Check(t.Name == "halves" && t.Color is "#7F007F" or "#800080" && Textures.Find(t.File) is { Mirrored: false }, $"a picture becomes a texture ({t.Color})");
        Check(Textures.Find(Textures.Add(l, Made("slope.png", 64, 64, (x, _) => Color.FromRgb((byte)(x * 4), 0, 0))).File) is { Mirrored: true } m && m.Place(tex).Width == 80, "one whose edges don't meet is mirrored");
        var clear = Textures.Add(l, Made("clear.png", 8, 8, (_, _) => Color.FromArgb(0, 0, 0, 0))); Check(clear.Color == "#FFFFFF", "see-through parts become white: " + clear.Color);
        var wide = Textures.Add(l, Made("wide.png", 2000, 20, (_, _) => Colors.Green)); Check(Textures.Find(wide.File)!.Sizes[0].PixelWidth <= 1024, "large pictures are made smaller");
        bool refused = false; try { var bad = Path.Combine(dir, "bad.png"); File.WriteAllText(bad, "no picture"); Textures.Add(l, bad); } catch (Exception e) when (e is NotSupportedException or FileFormatException or IOException or System.Runtime.InteropServices.COMException) { refused = true; } Check(refused, "something else is refused");

        // Stored, moved and made larger with what it is on
        var ink = Line(10, 20, 210, 20) with { Width = 30, Color = t.Color, Texture = tex }; var box = new ShapeItem { Kind = ShapeKind.Rectangle, X1 = 10, Y1 = 60, X2 = 210, Y2 = 160, Width = 20, Color = t.Color, Texture = tex };
        Check(ink.Move(new(5, 7)) is StrokeItem { Texture: { X: 5, Y: 7, Size: 40 } } && ink.Scale(new(0, 0), 2) is StrokeItem { Texture.Size: 80 } && box.Move(new(5, 7)) is ShapeItem { Texture: { X: 5, Y: 7 } } && box.Scale(new(10, 0), 2) is ShapeItem { Texture: { X: -10, Size: 80 } }, "the pattern stays where it is on the ink");
        var page = new PageFile { Id = l.Data.Notebooks[0].Sections[0].Pages[0].Id, Title = "T", Items = [ink, box], Paper = new Paper { Color = t.Color, Texture = tex with { Strength = 0.5 } } }; l.SavePage(page);
        var d = l.OpenPage(page.Id)!; Check(d.Paper == page.Paper && d.Items.OfType<StrokeItem>().Single().Texture == tex && d.Items.OfType<ShapeItem>().Single().Texture == tex, "everything comes back");
        Check(!JsonSerializer.Serialize(new PageFile { Items = [Line(0, 0, 1, 1), new ShapeItem()] }, Library.Json).Contains("Texture"), "pages without one are stored as before");
        Check((new Paper { Texture = new Texture { File = "", Size = 5 } }).Mended().Texture == null && (new Paper { Texture = tex with { Size = double.NaN, Strength = 9 } }).Mended().Texture is { Size: 200, Strength: 1 }, "impossible values are mended");

        // On the screen and in a PDF
        foreach (bool pdfs in new[] { false, true })
        {
            byte[] At(double x, double y, PageFile p)
            {
                if (!pdfs)
                {
                    var v = new DrawingVisual(); using (var dc = v.RenderOpen()) { NoteCanvas.FillPaper(dc, p.Paper, new Rect(0, 0, 300, 300), 2); foreach (var i in p.Items) if (i is StrokeItem k) k.Draw(dc); else if (i is ShapeItem h) dc.DrawGeometry(null, h.Pen, h.Outline); }
                    var b = new RenderTargetBitmap(300, 300, 96, 96, PixelFormats.Pbgra32); b.Render(v); return Pixel(b, x / 300, y / 300);
                }
                var f = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".pdf"); var anchor = new ShapeItem { Kind = ShapeKind.Rectangle, X1 = 0, Y1 = 0, X2 = 300, Y2 = 300, Width = 0.2, Color = "#FFFFFF" }; PdfExport.Save([new PageFile { Paper = p.Paper, Items = [anchor, .. p.Items] }], l.AssetPath, f, false);
                var s = Pdf.PageSizes(f)[0]; double edge = (s.Width - 300.2) / 2; return Pixel(Pdf.Render(f, 0, new Rect(0, 0, 1, 1), (int)s.Width * 2, (int)s.Height * 2), (x + edge) / s.Width, (y + (s.Height - 300.2) / 2) / s.Height);
            }
            string n = pdfs ? "PDF: " : "screen: "; var plain = new PageFile { Items = page.Items, Paper = new Paper { Kind = PaperKind.Blank } };
            bool Red(byte[] p) => p[2] > 200 && p[0] < 60 && p[1] < 60; bool Blue(byte[] p) => p[0] > 200 && p[2] < 60 && p[1] < 60;
            var (a, b2, c2, e2) = (At(50, 20, plain), At(70, 20, plain), At(90, 60, plain), At(110, 60, plain));
            Check(Red(a) && Blue(b2), $"{n}ink shows the pattern ({string.Join(",", a)} / {string.Join(",", b2)})"); Check(Red(c2) && Blue(e2), $"{n}shapes do too ({string.Join(",", c2)} / {string.Join(",", e2)})");
            var soft = new PageFile { Paper = new Paper { Kind = PaperKind.Blank, Color = "#FFFFFF", Texture = tex with { Strength = 0.5 } } }; var half = At(50, 200, soft); Check(half[2] > 240 && half[1] is > 110 and < 145, $"{n}a soft texture lets the colour through ({string.Join(",", half)})");
        }
        Check(Textures.Brush("#123456", new Texture { File = "missing.png" }) is SolidColorBrush { Color: { R: 0x12 } }, "a missing picture leaves the plain colour");

        // Cleaning up keeps every texture that is used anywhere, and only those
        string Own(byte shade) => Textures.Add(l, Made($"own{shade}.png", 8, 8, (_, _) => Color.FromRgb(shade, 1, 2))).File; var names = Enumerable.Range(1, 8).Select(i => Own((byte)(i * 20))).ToArray();
        l.Settings.Textures.Add(new SavedTexture { File = names[0] }); l.Settings.Pens[0].Texture = new() { File = names[1] }; l.Settings.NewPagePaper = l.Settings.NewPagePaper with { Texture = new() { File = names[2] } };
        var nb = l.Data.Notebooks[0]; nb.Color = "#3E7C4F"; nb.Texture = new() { File = names[3] }; nb.Sections[0].Texture = new() { File = names[4] };
        var gone = l.AddSection(nb, "Gone"); gone.Texture = new() { File = names[5] }; l.DeleteSection(nb, gone); var goneBook = l.AddNotebook("Gone too"); goneBook.Texture = new() { File = names[6] }; l.DeleteNotebook(goneBook); var old = l.AddPage(nb.Sections[0]); l.DeletePage(nb.Sections[0], old); l.DeleteForever([l.Data.Bin.First(b => b.Page?.Id == old.Id)]); l.Save(); l.SaveSettings();
        l = new Library(root); var kept = names.Select(x => File.Exists(l.AssetPath(x))).ToArray(); Check(kept.Take(7).All(x => x) && !kept[7] && File.Exists(l.AssetPath(t.File)), "textures in use stay, others go: " + string.Join(" ", kept));
        Check(l.Data.Notebooks[0] is { Color: "#3E7C4F", Texture: not null }, "notebooks keep their colour");
    });

    Test("many pages and sections", () =>
    {
        var l = new Library(Path.Combine(dir, "many")); var nb = l.Data.Notebooks[0]; var s = nb.Sections[0]; s.Pages.Clear();
        foreach (var (title, level) in new[] { ("a", 0), ("b", 1), ("c", 2), ("d", 0) }) { var p = l.AddPage(s); p.Title = title; p.Level = level; l.SavePage(new PageFile { Id = p.Id, Title = title, Items = [new TextItem { Text = title }] }); }
        string Now() => string.Join(" ", s.Pages.Select(p => new string('.', p.Level) + p.Title)); var first = s.Pages.ToList();
        var copies = l.CopyPages(s, [first[0]]); Check(Now() == "a .b ..c a (copy) d", "a copy never splits what is inside a page: " + Now()); s.Pages.Remove(copies[0]);
        copies = l.CopyPages(s, [first[0], first[1]]); Check(copies.Count == 2 && Now() == "a .b ..c a (copy) .b (copy) d", "copies keep their levels: " + Now());
        Check(copies.All(x => first.All(f => f.Id != x.Id)) && l.OpenPage(copies[1].Id) is { Title: "b (copy)" } o && o.Items.OfType<TextItem>().Single().Text == "b", "and are pages of their own");
        var paper = new Paper(PaperKind.Grid, 22) { Color = "#FBF3DC" }; l.SetPaper(first[3].Id, paper); Check(l.PaperOf(first[3].Id) == paper && l.OpenPage(first[3].Id) is { Paper: var back } od && back == paper && od.Items.Count == 1 && od.Title == "d", "the paper of a closed page changes, and nothing else");
        l.SetPaper(Guid.NewGuid(), paper); Check(l.PaperOf(Guid.NewGuid()) == new Paper(), "a missing page is no problem");
        var big = new PageFile { Id = first[2].Id, Title = new string('x', 9000), Paper = paper, Items = [new TextItem { Text = "kept" }] }; l.SavePage(big); Check(l.PaperOf(first[2].Id) == paper, "the paper is also found behind a very long title");
        var x = l.AddSection(nb, "x"); var y = l.AddSection(nb, "y"); var z = l.AddSection(nb, "z", nb.Sections.IndexOf(x) + 1); Check(string.Join("", nb.Sections.Skip(1).Select(q => q.Name)) == "xzy", "a section can come between others");
    });

    Test("damaged and unusual files", () =>
    {
        var root = Path.Combine(dir, "damaged"); var l = new Library(root); var r = l.Data.Notebooks[0].Sections[0].Pages[0]; var path = Path.Combine(root, "pages", r.Id.ToString("N") + ".json");
        void Write(string items, string paper = "") { File.Delete(path + ".bak"); File.WriteAllText(path, $$"""{"Id":"{{r.Id}}","Title":"T"{{paper}},"Items":[{{items}}]}"""); }
        Write("""{"type":"stroke","Points":[]},{"type":"stroke","Points":[1,2,0.5,9],"Color":"pink-ish"},{"type":"shape","X1":"NaN"},{"type":"media","Asset":"x.png","W":0,"H":5,"CropW":0},{"type":"text","Text":"Hi","Size":0},{"type":"text"}""", ""","Paper":{"Kind":"Lined","Spacing":0}""");
        var d = l.OpenPage(r.Id)!; Check(d.Items.Count == 3 && d.Paper.Spacing > 1 && d.Items.All(i => !i.Bounds.IsEmpty && i.Move(new(1, 1)).Bounds.Width >= 0), $"what can be used is kept ({d.Items.Count})"); foreach (var i in d.Items) if (i is StrokeItem k) k.Ink.GetGeometry();
        Write("", ""","Format":99"""); Check(l.OpenPage(r.Id) == null, "a page of a newer version isn't opened and flattened");
        Write("""{"type":"text","Text":"now"}"""); File.WriteAllText(path + ".bak", File.ReadAllText(path).Replace("now", "before"));
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Check(l.OpenPage(r.Id) == null, "a page in use doesn't turn into the version before");
        var hold = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); Task.Delay(400).ContinueWith(_ => hold.Dispose()); Check(l.OpenPage(r.Id)?.Items.OfType<TextItem>().Single().Text == "now", "and is read a moment later");
        l.SavePage(new PageFile { Id = r.Id, Items = [new TextItem { Text = "ok", X = double.NaN }, new TextItem { Text = "kept" }] }); Check(l.OpenPage(r.Id)!.Items.Count == 1, "one impossible number can't keep a page from being saved");
        var newer = Path.Combine(dir, "newer"); _ = new Library(newer); File.WriteAllText(Path.Combine(newer, "library.json"), """{"Format":2,"Notebooks":[]}"""); string said = ""; try { _ = new Library(newer); } catch (IOException e) { said = e.Message; } Check(said.Contains("newer"), "notes of a newer version stay as they are"); Check(File.ReadAllText(Path.Combine(newer, "library.json")).Contains("\"Format\":2"), "and aren't written over");
        var old = Path.Combine(dir, "old-backup"); Directory.CreateDirectory(old); File.WriteAllText(Path.Combine(old, "settings.json"), """{"CloudBackup":true}"""); var os = new Library(old); os.SaveSettings(); Check(os.Settings.BackupTo is ["Let's Go Cloud"] && !File.ReadAllText(Path.Combine(old, "settings.json")).Contains("CloudBackup"), "automatic backups stay on after the update");
        var doc = new PageDoc(new PageFile { Id = Guid.NewGuid(), Items = [new TextItem { Text = "a", Z = 1 }] }); var a = doc.Items.OfType<TextItem>().Single(); Check(doc.Snapshot((a.Id, a with { Text = "ab" })).Items is [TextItem { Text: "ab" }] && doc.Snapshot((a.Id, null)).Items.Length == 0 && doc.Snapshot().Items is [TextItem { Text: "a" }], "text being typed is saved in place of the old one");
    });
    Test("nothing personal in the program", () =>
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var f in new[] { "BanaNotes.dll", "BanaNotes.Agent.dll" })
        {
            var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, f));
            Check(!System.Text.Encoding.Latin1.GetString(bytes).Contains(home, StringComparison.OrdinalIgnoreCase) && !System.Text.Encoding.Unicode.GetString(bytes).Contains(home, StringComparison.OrdinalIgnoreCase), f + " doesn't name the folder it was built in");
        }
    });
    Test("AI agents", () => AgentTest.Rules(Directory.CreateDirectory(Path.Combine(dir, "agents")).FullName, MiniPdf("Fourier transform basics", 0), Check));
    Test("backup", () => BackupTest.Rules(Directory.CreateDirectory(Path.Combine(dir, "backup")).FullName, File.ReadAllBytes(pdf), Check));
    Test("search in a PDF", () =>
    {
        var o = Path.Combine(dir, "text.pdf"); File.WriteAllBytes(o, MiniPdf("Fourier transform basics", 90));
        Check(Pdf.Text(o, 0, null).Contains("Fourier transform"), "reads the text");
        var r = Pdf.Find(o, 0, "transform"); Check(r.Count == 1 && r[0].Width > 0 && new Rect(0, 0, 1, 1).Contains(r[0]), "finds the word inside the page");
        Check(Pdf.Text(o, 0, new Rect(r[0].X - .01, r[0].Y - .01, r[0].Width + .02, r[0].Height + .02)).Contains("transform"), "reads text from part of a rotated page");
        var name = lib.AddAsset(File.ReadAllBytes(o), ".pdf"); var s = Pdf.PageSizes(o)[0]; Check(s.Width > s.Height, "page rotation is respected");
        var sec = lib.Data.Notebooks[0].Sections[0]; var p = lib.AddPage(sec);
        lib.SavePage(new PageFile { Id = p.Id, Items = [new MediaItem { Asset = name, Page = 0, W = s.Width, H = s.Height }, new TextItem { Text = "Über Größen" }] });
        Check(lib.Search("FOURIER").Count == 1 && lib.Search("uber").Count == 1 && lib.Search("zebra").Count == 0, "search finds PDF and typed text");
        Check(new Library(lib.Root).Search("basics").Count == 1, "search still works after a restart");
        // Exporting a rotated page must keep it upright.
        var e = Path.Combine(dir, "rot.pdf"); PdfExport.Save(new PageFile { Items = [new MediaItem { Asset = name, Page = 0, X = 0, Y = 0, W = s.Width, H = s.Height }] }, lib.AssetPath, e, false);
        var es = Pdf.PageSizes(e)[0]; var q = Pdf.Find(e, 0, "Fourier");
        Check(q.Count == 1 && Near(q[0].X * es.Width - 24, r[0].X * s.Width - (r[0].X - Pdf.Find(o, 0, "Fourier")[0].X) * s.Width, 3), "a rotated page exports in the right place");
    });

    Test("bin, restore and clean-up", () =>
    {
        var sec = lib.Data.Notebooks[0].Sections[0]; var p = lib.AddPage(sec); var lone = lib.AddAsset([1, 2, 3], ".png");
        lib.SavePage(new PageFile { Id = p.Id, Items = [new MediaItem { Asset = lone, W = 1, H = 1 }] });
        lib.DeletePage(sec, p); Check(lib.Locate(p.Id) == null && lib.Data.Bin.Count == 1, "goes to the bin");
        lib.Restore(lib.Data.Bin[0]); Check(lib.Locate(p.Id) != null, "comes back");
        lib.DeletePage(sec, p); lib.DeleteForever(lib.Data.Bin); Check(lib.OpenPage(p.Id) == null, "is gone after emptying");
        Check(File.Exists(lib.AssetPath(lone)), "files stay until the next start");
        lib = new Library(lib.Root); Check(!File.Exists(lib.AssetPath(lone)), "unused files are cleared");
        Check(lib.Search("Fourier").Count == 1 && lib.Data.Notebooks[0].Sections[0].Pages.All(x => lib.OpenPage(x.Id) != null), "everything else is still there");
    });

    Test("damaged files recover", () =>
    {
        var sec = lib.Data.Notebooks[0].Sections[0]; var p = sec.Pages[^1]; var f = Path.Combine(lib.Root, "pages", p.Id.ToString("N") + ".json");
        lib.SavePage(new PageFile { Id = p.Id, Title = "one", Items = [Line(0, 0, 1, 1)] }); lib.SavePage(new PageFile { Id = p.Id, Title = "two" });
        File.WriteAllText(f, "{ broken"); Check(lib.OpenPage(p.Id)?.Title == "one", "falls back to the previous version");
        int count = lib.Data.Notebooks.Sum(n => n.Sections.Sum(s => s.Pages.Count));
        foreach (var x in new[] { "library.json", "library.json.bak" }) File.WriteAllText(Path.Combine(lib.Root, x), "nonsense");
        var again = new Library(lib.Root); Check(again.Data.Notebooks.Sum(n => n.Sections.Sum(s => s.Pages.Count)) == count, "pages are listed again when the list is lost");
    });

    Test("the app has no network code", () =>
    {
        var refs = typeof(Library).Assembly.GetReferencedAssemblies().Select(a => a.Name!).ToList();
        Check(!refs.Any(r => r.StartsWith("System.Net")), "references: " + string.Join(", ", refs.Where(r => r.StartsWith("System.Net"))));
    });
});
thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
try { Directory.Delete(dir, true); } catch (IOException) { }
Console.WriteLine($"{passed} checks passed, {failed} failed");
return failed == 0 ? 0 : 1;

// The smallest useful PDF: one page with one line of text, optionally rotated.
static byte[] MiniPdf(string text, int rotate)
{
    var body = $"BT /F1 24 Tf 72 500 Td ({text}) Tj ET";
    string[] objs = ["<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>",
        $"<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Rotate {rotate}/Contents 4 0 R/Resources<</Font<</F1 5 0 R>>>>>>",
        $"<</Length {body.Length}>>stream\n{body}\nendstream", "<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>"];
    var sb = new System.Text.StringBuilder("%PDF-1.4\n"); var at = new List<int>();
    for (int i = 0; i < objs.Length; i++) { at.Add(sb.Length); sb.Append($"{i + 1} 0 obj\n{objs[i]}\nendobj\n"); }
    int x = sb.Length; sb.Append($"xref\n0 {objs.Length + 1}\n0000000000 65535 f \n"); foreach (var a in at) sb.Append($"{a:D10} 00000 n \n");
    sb.Append($"trailer<</Size {objs.Length + 1}/Root 1 0 R>>\nstartxref\n{x}\n%%EOF");
    return System.Text.Encoding.Latin1.GetBytes(sb.ToString());
}
