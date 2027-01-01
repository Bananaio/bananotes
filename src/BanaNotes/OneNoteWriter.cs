using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BanaNotes;

/// <summary>
/// Describes a BanaNotes page in the XML that OneNote takes in, and has OneNote save it as a OneNote file.
/// Page units shrink to points here.
/// </summary>
internal static class OneNoteWriter
{
    private const double P = 1 / Units.Pt;
    private static string F(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
    /// <summary>Text for XML, without the control characters that XML can't hold.</summary>
    private static string Safe(string s) => SecurityElement.Escape(string.Concat(s.Where(c => c >= ' ' || c is '\t' or '\n')))!;

    /// <param name="workFolder">Holds copies of attached PDFs until OneNote has taken them in.</param>
    public static string Page(PageFile page, string id, Func<string, string> assetPath, string workFolder, int level = 0)
    {
        var x = new StringBuilder();
        x.Append($"<?xml version=\"1.0\"?><one:Page xmlns:one=\"{OneNoteApp.Space}\" ID=\"{Safe(id)}\" dateTime=\"{page.Created.ToUniversalTime():yyyy-MM-ddTHH:mm:ss.fffZ}\" pageLevel=\"{level + 1}\">");
        var paper = page.Paper; string line = Css.Hex(paper.LineColor);
        x.Append($"<one:PageSettings RTL=\"false\" color=\"{(paper.Color == "#FFFFFF" ? "automatic" : paper.Color)}\"><one:PageSize><one:Automatic/></one:PageSize>");
        // OneNote has no dots, so they become squares of the same size.
        if (paper.Kind == PaperKind.Blank) x.Append("<one:RuleLines visible=\"false\"/>");
        else x.Append($"<one:RuleLines visible=\"true\"><one:Horizontal color=\"{line}\" spacing=\"{F(paper.Spacing * P)}\"/>{(paper.Kind == PaperKind.Lined ? "" : $"<one:Vertical color=\"{line}\" spacing=\"{F(paper.Spacing * P)}\"/>")}</one:RuleLines>");
        x.Append($"</one:PageSettings><one:Title><one:OE style=\"font-family:'Segoe UI';font-size:20.0pt;color:{paper.Ink}\"><one:T><![CDATA[{Safe(page.Title)}]]></one:T></one:OE></one:Title>");

        int z = 0; var pdfs = new Dictionary<string, MediaItem>();
        // The same layers as on screen: pictures at the back, highlighter, then the rest.
        var word = new StrokeCollection(); var wordBox = Rect.Empty; bool wordMarker = false;
        foreach (var i in page.Items.OrderBy(i => i switch { MediaItem => 0, StrokeItem { Highlighter: true } => 1, _ => 2 }).ThenBy(i => i.Z))
        {
            if (i is not StrokeItem) Ink(x, word, ref z);
            switch (i)
            {
                case MediaItem m:
                    if (Picture(m, assetPath) is not { } data) break;
                    x.Append($"<one:Image format=\"{(data[0] == 0xFF ? "jpg" : "png")}\"{(m is { IsPdf: true, IsCropped: false } ? " isPrintOut=\"true\"" : "")}><one:Position x=\"{F(m.X * P)}\" y=\"{F(m.Y * P)}\" z=\"{z++}\"/><one:Size width=\"{F(m.W * P)}\" height=\"{F(m.H * P)}\" isSetByUser=\"true\"/><one:Data>{Convert.ToBase64String(data)}</one:Data></one:Image>");
                    if (m is { IsPdf: true, IsCropped: false }) pdfs.TryAdd(m.Asset, m);
                    break;
                case StrokeItem s:
                    bool sparse = false; for (int k = 3; k < s.Points.Length && !sparse; k += 3) sparse = Math.Abs(s.Points[k] - s.Points[k - 3]) + Math.Abs(s.Points[k + 1] - s.Points[k - 2]) > 5;
                    // OneNote joins points with straight lines, so a fast stroke is sent with the points of its curve.
                    var pts = sparse ? s.FullInk.StylusPoints : new StylusPointCollection(Enumerable.Range(0, s.Points.Length / 3).Select(k => new StylusPoint(s.Points[k * 3], s.Points[k * 3 + 1], Math.Clamp(s.Points[k * 3 + 2], 0, 1))));
                    var piece = Look(pts, s.Color, s.Width, s.Highlighter, s.Pressure); var box = s.Bounds;
                    // Strokes written one after another and close together stay together, like a word. OneNote needs a moment for
                    // every separate piece of ink, so this also makes a full page several times faster.
                    var near = word.Count == 0 ? Rect.Empty : Rect.Inflate(wordBox, 10, 2); var both = Rect.Union(wordBox, box);
                    if (word.Count > 0 && (s.Highlighter || wordMarker || !near.IntersectsWith(box) || both.Width > 260 || both.Height > 90)) Ink(x, word, ref z);
                    if (word.Count == 0) wordBox = Rect.Empty;
                    word.Add(piece); wordBox.Union(box); wordMarker = s.Highlighter;
                    break;
                case ShapeItem s:
                    // All parts of a shape stay together. Flattening drops lines that enclose nothing, and those are made of straight pieces already.
                    foreach (var f in (s.Kind is ShapeKind.Line or ShapeKind.Arrow ? PathGeometry.CreateFromGeometry(s.Outline) : s.Outline.GetFlattenedPathGeometry(0.05, ToleranceType.Absolute)).Figures)
                    {
                        var line2 = new List<Point> { f.StartPoint };
                        foreach (var seg in f.Segments) line2.AddRange(seg switch { PolyLineSegment l => l.Points, LineSegment l => [l.Point], _ => [] });
                        if (f.IsClosed && line2[^1] != line2[0]) line2.Add(line2[0]);
                        word.Add(Look(new StylusPointCollection(line2.Select(q => new StylusPoint(q.X, q.Y))), s.Color, s.Width, false, false));
                    }
                    break;
                case TextItem t: Text(x, t, ref z); break;
            }
        }
        Ink(x, word, ref z);
        foreach (var (asset, first) in pdfs)
        {
            // The PDF itself goes beside its first page, as OneNote does with printouts, so nothing of it is lost.
            if (!File.Exists(assetPath(asset))) continue;
            var copy = Path.Combine(workFolder, asset); if (!File.Exists(copy)) File.Copy(assetPath(asset), copy);
            var name = string.Concat((page.Title.Trim() == "" ? "Printout" : page.Title.Trim()).Split(Path.GetInvalidFileNameChars()));
            x.Append($"<one:InsertedFile pathSource=\"{Safe(Path.GetFullPath(copy))}\" preferredName=\"{Safe((name.Length > 80 ? name[..80] : name) + ".pdf")}\"><one:Position x=\"{F((first.X + first.W + 12) * P)}\" y=\"{F(first.Y * P)}\" z=\"{z++}\"/></one:InsertedFile>");
        }
        return x.Append("</one:Page>").ToString();
    }

    private static Stroke Look(StylusPointCollection pts, string color, double width, bool marker, bool pressure)
    {
        if (pts.Count == 0) pts.Add(new StylusPoint());
        var c = Item.ParseColor(color); if (marker) c.A = 0x80;
        return new Stroke(pts, new DrawingAttributes
        {
            Color = c, Width = marker ? Math.Max(1, width * 0.35) : width, Height = width, FitToCurve = false,
            StylusTip = marker ? StylusTip.Rectangle : StylusTip.Ellipse, IgnorePressure = marker || !pressure
        });
    }

    /// <summary>Writes the collected strokes as one piece of ink and empties the collection.</summary>
    private static void Ink(StringBuilder x, StrokeCollection strokes, ref int z)
    {
        if (strokes.Count == 0) return;
        // The place and size are those of the middle of the lines. The smallest size is one step of the ink format.
        var box = Rect.Empty; foreach (var s in strokes) foreach (var p in s.StylusPoints) box.Union(p.ToPoint());
        const double Least = 0.0567;
        using var ms = new MemoryStream(); strokes.Save(ms); strokes.Clear();
        x.Append($"<one:InkDrawing><one:Position x=\"{F(box.X * P)}\" y=\"{F(box.Y * P)}\" z=\"{z++}\"/><one:Size width=\"{F(Math.Max(Least, box.Width * P))}\" height=\"{F(Math.Max(Least, box.Height * P))}\"/><one:Data>{Convert.ToBase64String(ms.GetBuffer(), 0, (int)ms.Length)}</one:Data></one:InkDrawing>");
    }

    private static byte[]? Picture(MediaItem m, Func<string, string> assetPath)
    {
        var path = assetPath(m.Asset);
        try
        {
            if (m.IsPdf)
            {
                // 200 dots per inch for the visible part, within reason.
                var f = m.FullRect; double k = Math.Min(200 / 96.0, 5000 / Math.Max(m.W, m.H));
                return Pictures.ToPng(Pdf.Render(path, m.Page, m.Crop, f.Width * k, f.Height * k));
            }
            // Photos without a crop go over as they are, unless they have to be turned upright first.
            return Pictures.ToPng(Pictures.Part(Pictures.Load(path), m.Crop)) is var png && !m.IsCropped && File.ReadAllBytes(path) is [0xFF, 0xD8, ..] jpg && jpg.Length < png.Length && Pictures.IsUpright(path) ? jpg : png;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or FileFormatException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    private static void Text(StringBuilder x, TextItem t, ref int z)
    {
        double w = t.W > 0 ? t.W : Math.Max(t.Layout.WidthIncludingTrailingWhitespace + 12, 40);
        string font = (t.Font ?? "Segoe UI").Replace("'", "").Replace("\"", ""), box = $"font-family:'{font}';font-size:{F(t.Size * P)}pt;color:{t.Color}";
        x.Append($"<one:Outline><one:Position x=\"{F(t.X * P)}\" y=\"{F(t.Y * P)}\" z=\"{z++}\"/><one:Size width=\"{F(w * P)}\" height=\"{F(t.Bounds.Height * P)}\" isSetByUser=\"true\"/><one:OEChildren>");
        int at = 0;
        foreach (var line in t.Text.Split('\n'))
        {
            x.Append($"<one:OE style=\"{Safe(box)}\"><one:T><![CDATA[");
            // Cuts the line wherever a look starts or ends.
            var cuts = new SortedSet<int> { 0, line.Length };
            foreach (var r in t.Runs ?? []) foreach (int c in new[] { r.Start - at, r.Start + r.Length - at }) if (c > 0 && c < line.Length) cuts.Add(c);
            foreach (var (a, b) in cuts.Zip(cuts.Skip(1)))
            {
                var look = new Dictionary<string, string>(); if (t.Bold) look["font-weight"] = "bold"; var lines = new List<string>();
                foreach (var r in t.Runs ?? [])
                {
                    if (r.Start > at + a || r.Start + r.Length < at + b) continue;
                    if (r.Bold is { } bold) look["font-weight"] = bold ? "bold" : "normal";
                    if (r.Italic) look["font-style"] = "italic"; if (r.Color != null) look["color"] = r.Color;
                    if (r.Mark != null) { look["background"] = r.Mark; look["mso-highlight"] = r.Mark; }
                    if (r.Font != null) look["font-family"] = $"'{r.Font.Replace("'", "").Replace("\"", "")}'"; if (r.Scale != 1) look["font-size"] = F(t.Size * r.Scale * P) + "pt";
                    if (r.Underline) lines.Add("underline"); if (r.Strike) lines.Add("line-through");
                }
                if (lines.Count > 0) look["text-decoration"] = string.Join(' ', lines);
                // Spaces at the ends and doubled ones would otherwise be dropped.
                var words = Safe(line[a..b]).Replace("\t", "    ").Replace("  ", "&nbsp; "); if (words.StartsWith(' ')) words = "&nbsp;" + words[1..]; if (words.EndsWith(' ')) words = words[..^1] + "&nbsp;";
                x.Append(look.Count == 0 ? words : $"<span style=\"{Safe(string.Join(';', look.Select(l => $"{l.Key}:{l.Value}")))}\">{words}</span>");
            }
            x.Append("]]></one:T></one:OE>"); at += line.Length + 1;
        }
        x.Append("</one:OEChildren></one:Outline>");
    }

    /// <summary>
    /// Saves pages as one OneNote file: .one for a page or a section, .onepkg for a notebook. OneNote makes them in a
    /// notebook inside the temporary folder, which is closed and removed again, so none of its own notebooks change.
    /// </summary>
    public static void Save(IReadOnlyList<(string Section, IReadOnlyList<PageFile> Pages)> sections, string name, Func<string, string> assetPath, string file, bool notebook, Action<int>? done = null, CancellationToken stop = default, Func<Guid, int>? level = null)
    {
        var work = Path.Combine(Path.GetTempPath(), "BanaNotes", "onenote-" + Guid.NewGuid().ToString("N")); var files = Path.Combine(work, "files");
        Directory.CreateDirectory(files);
        using var on = new OneNoteApp(); string? book = null;
        try
        {
            book = on.Open(Path.Combine(work, FileName(name, "Notes")), "", 1);
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase); string last = ""; int n = 0;
            foreach (var (title, pages) in sections)
            {
                string start = FileName(title, "Section"), unique = start; for (int k = 2; !used.Add(unique); k++) unique = $"{start} {k}";
                last = on.Open(unique + ".one", book, 3);
                int above = -1;
                foreach (var p in pages)
                {
                    above = Math.Min(level?.Invoke(p.Id) ?? 0, above + 1);
                    stop.ThrowIfCancellationRequested();
                    var id = on.NewPage(last); on.Write(Page(p, id, assetPath, files, above)); done?.Invoke(++n);
                }
            }
            // OneNote refuses to replace a file, so it saves beside it first.
            var fresh = Path.Combine(work, notebook ? "saved.onepkg" : "saved.one");
            if (!notebook)
            {
                // The section in the closed notebook already is such a file. Asking OneNote to save it makes version 16.0.20625 crash.
                on.Close(book); book = null; var home = Path.Combine(work, FileName(name, "Notes")); long size = -1;
                for (int k = 0; k < 60; k++)
                {
                    var made = Directory.EnumerateFiles(home, "*.one").Select(p => new FileInfo(p)).FirstOrDefault();
                    if (made is { Length: > 0 } && made.Length == size) try { File.Copy(made.FullName, fresh, true); break; } catch (IOException) { }
                    size = made?.Length ?? -1; Thread.Sleep(400);
                }
                // Files kept beside the section would be missing in it.
                if (Directory.EnumerateDirectories(home).Any(d => !d.Contains("RecycleBin"))) File.Delete(fresh);
                if (!File.Exists(fresh)) { book = on.Open(home, "", 0); last = on.Open(Directory.EnumerateFiles(home, "*.one").First(), "", 0); on.Publish(last, fresh, 0); }
            }
            else on.Publish(book, fresh, 1);
            for (int k = 0; !File.Exists(fresh) && k < 40; k++) Thread.Sleep(250);
            File.Copy(fresh, file, true);
        }
        finally
        {
            try { if (book != null) on.Close(book); } catch (OneNoteException) { }
            // OneNote lets go of the files a moment after closing. What is left is cleared at the next start.
            for (int k = 0; k < 12; k++) try { Directory.Delete(work, true); break; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(250); }
        }
    }

    internal static string FileName(string s, string other)
    {
        s = string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is '#' or '%' or '&' or '{' or '}' or '~' ? ' ' : c)).Trim(' ', '.');
        if (s.Length > 60) s = s[..60].Trim(' ', '.');
        return s == "" ? other : s;
    }
}
