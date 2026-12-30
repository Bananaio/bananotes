using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace BanaNotes;

/// <summary>
/// Turns one OneNote page, as OneNote describes it in XML, into a BanaNotes page. It reads only what it is given,
/// so it can be tested without OneNote. Sizes in the XML are points and grow to page units here.
/// </summary>
internal sealed class OneNoteReader
{
    private static readonly XNamespace N = OneNoteApp.Space;
    private const double P = Units.Pt;
    /// <summary>Room for the title and date that BanaNotes shows itself.</summary>
    private const double Top = NoteCanvas.PaperTop, Left = 8;
    /// <summary>Space between the lines of a table and its text: beside it and above or below it.</summary>
    private const double CellSide = 5.3, CellTop = 3.4;

    private readonly Func<byte[], string, string> _addAsset;
    private readonly Func<string, string> _assetPath;
    private readonly List<Item> _items = [];
    private readonly Dictionary<string, XElement> _styles = [];
    private readonly Dictionary<string, XElement> _tags = [];
    private readonly List<(byte[] data, string name)> _pdfs = [];
    private readonly List<(MediaItem item, BitmapSource picture)> _printed = [];
    private readonly SortedSet<string> _notes = new(StringComparer.Ordinal);
    private string _ink = "#1B1B1B";
    private double _z;

    /// <summary>What didn't come over exactly as it was, in words for the reader of the notes.</summary>
    public IReadOnlyCollection<string> Notes => _notes;

    /// <param name="addAsset">Stores a picture or PDF and returns its name.</param>
    /// <param name="assetPath">Where a stored file is.</param>
    public OneNoteReader(Func<byte[], string, string> addAsset, Func<string, string> assetPath) { _addAsset = addAsset; _assetPath = assetPath; }

    public PageFile Read(string xml, Paper usual)
    {
        var page = XDocument.Parse(xml, LoadOptions.PreserveWhitespace).Root!;
        foreach (var q in page.Elements(N + "QuickStyleDef")) _styles[(string?)q.Attribute("index") ?? ""] = q;
        foreach (var t in page.Elements(N + "TagDef")) _tags[(string?)t.Attribute("index") ?? ""] = t;
        var paper = ReadPaper(page.Element(N + "PageSettings"), usual);
        _ink = paper.Ink;

        var title = page.Element(N + "Title") is { } head ? ReadTitle(head) : "";
        foreach (var e in page.Elements().OrderBy(e => Number(e.Element(N + "Position"), "z")))
        {
            var at = e.Element(N + "Position"); var size = e.Element(N + "Size");
            double x = Number(at, "x") * P, y = Number(at, "y") * P, w = Number(size, "width") * P, h = Number(size, "height") * P;
            switch (e.Name.LocalName)
            {
                case "Outline": ReadOutline(e, x, y, w); break;
                case "Image": ReadPicture(e, x, y); break;
                case "InkDrawing": ReadInk(e, new Rect(x, y, w, h)); break;
                case "InsertedFile": ReadFile(e, x, y); break;
                case "MediaFile": Skipped(e, x, y, "recording"); break;
                case "FutureObject": _notes.Add("Something that OneNote doesn't pass on to other programs was left out."); break;
            }
        }
        UseRealPdf();
        MakeRoom();
        var name = ((string?)page.Attribute("name") ?? "").Trim();
        return new PageFile
        {
            Id = Guid.NewGuid(), Title = title != "" ? title : name is "Untitled" or "Untitled page" ? "" : Cut(name),
            Created = Date(page, "dateTime"), Paper = paper, Items = [.. _items]
        };
    }

    internal static DateTime Date(XElement e, string name) =>
        DateTime.TryParse((string?)e.Attribute(name), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d.ToLocalTime() : DateTime.Now;
    private static double Number(XElement? e, string name) =>
        double.TryParse((string?)e?.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : 0;
    private static string Cut(string s) => s.Length <= 200 ? s : s[..200];
    private void Add(Item i) => _items.Add(i with { Z = ++_z });

    private static Paper ReadPaper(XElement? s, Paper usual)
    {
        var paper = new Paper { Color = Css.Color((string?)s?.Attribute("color")) ?? "#FFFFFF" };
        var rules = s?.Element(N + "RuleLines");
        if ((string?)rules?.Attribute("visible") != "true") return paper;
        var across = rules!.Element(N + "Horizontal"); double step = Number(across, "spacing") * P;
        return paper with
        {
            Kind = rules.Element(N + "Vertical") != null ? PaperKind.Grid : PaperKind.Lined, Spacing = step is > 5 and < 200 ? step : usual.Spacing,
            Line = Css.Color((string?)across?.Attribute("color"))
        };
    }

    private string ReadTitle(XElement title)
    {
        var words = new List<string>();
        foreach (var oe in title.Elements(N + "OE"))
        {
            foreach (var t in oe.Elements(N + "T")) words.Add(new RichText().Add(t.Value, new Look2()).Text);
            var ink = oe.Descendants(N + "InkWord").ToList();
            // A handwritten title keeps its handwriting, and the words OneNote recognised name the page.
            foreach (var w in ink) if ((string?)w.Attribute("recognizedText") is { } r) words.Add(r);
            PlaceWords(ink, 36 * P, 14 * P, true);
        }
        return Cut(Regex.Replace(string.Join(" ", words), @"\s+", " ").Trim());
    }

    // ---- handwriting ---------------------------------------------------------------------------

    private void ReadInk(XElement e, Rect target)
    {
        if (Data(e) is not { } data) { _notes.Add("Some handwriting couldn't be read."); return; }
        foreach (var s in Strokes(data, target)) Add(s);
    }

    /// <summary>
    /// The strokes in OneNote's ink data (Microsoft's ISF format, which Windows can read itself).
    /// OneNote keeps the place and size of the middle lines of the strokes apart from the ink, so they are fitted to it.
    /// </summary>
    internal static List<StrokeItem> Strokes(byte[] isf, Rect target)
    {
        StrokeCollection ink;
        try { ink = new StrokeCollection(new MemoryStream(isf)); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or OverflowException or IndexOutOfRangeException) { return []; }
        var box = Rect.Empty;
        foreach (var s in ink) foreach (var p in s.StylusPoints) box.Union(p.ToPoint());
        if (box.IsEmpty) return [];
        double Fit(double from, double to) => from < 1 || to < 1 || Math.Abs(to / from - 1) < 0.01 ? 1 : to / from;
        double fx = Fit(box.Width, target.Width), fy = Fit(box.Height, target.Height);
        // A straight line has no width or no height to compare, so it follows the other direction.
        if (box.Width < 1) fx = fy; else if (box.Height < 1) fy = fx;
        var list = new List<StrokeItem>();
        foreach (var s in ink)
        {
            var a = s.DrawingAttributes; var pts = new List<float>(s.StylusPoints.Count * 3); float min = 1, max = 0;
            void Put(double x, double y, float p) { pts.Add((float)Math.Round(x, 2)); pts.Add((float)Math.Round(y, 2)); pts.Add((float)Math.Round(p, 3)); }
            foreach (var p in s.StylusPoints)
            {
                double x = target.X + (p.X - box.X) * fx, y = target.Y + (p.Y - box.Y) * fy; float now = p.PressureFactor;
                if (pts.Count > 0)
                {
                    // OneNote joins points with straight lines, and its shapes are only their corners. BanaNotes joins points with
                    // curves, so a point close to each end keeps long pieces straight.
                    double x0 = pts[^3], y0 = pts[^2], far = Math.Sqrt((x - x0) * (x - x0) + (y - y0) * (y - y0)); float was = pts[^1];
                    if (far > 8) { double t = 0.75 / far; Put(x0 + (x - x0) * t, y0 + (y - y0) * t, was); Put(x - (x - x0) * t, y - (y - y0) * t, now); }
                }
                Put(x, y, now); min = Math.Min(min, now); max = Math.Max(max, now);
            }
            // OneNote's highlighters are see-through ink with a flat tip.
            bool marker = a.IsHighlighter || a.Color.A < 250;
            list.Add(new StrokeItem
            {
                Points = [.. pts], Color = Css.Hex(a.Color), Highlighter = marker, Pressure = !marker && !a.IgnorePressure && max - min > 0.004,
                Width = Math.Round(Math.Clamp((marker ? Math.Max(a.Width, a.Height) : (a.Width + a.Height) / 2) * Math.Sqrt(fx * fy), 0.3, 200), 2)
            });
        }
        return list;
    }

    /// <summary>
    /// Handwriting that OneNote has sorted into words. Each word says where it is compared with its paragraph.
    /// Words inside a line of text can all say the same, and then follow each other like letters.
    /// </summary>
    private double PlaceWords(IReadOnlyList<XElement> words, double x, double y, bool inLine)
    {
        double bottom = 0, next = 0; (double, double)? last = null;
        foreach (var w in words)
        {
            double wx = (Number(w, "x") + Number(w, "inkOriginX")) * P, wy = (Number(w, "y") + Number(w, "inkOriginY")) * P, ww = Number(w, "width") * P, wh = Number(w, "height") * P;
            if (inLine && last is { } l && Math.Abs(l.Item1 - wx) < 0.5) wx = next; else last = (wx, wy);
            if (Data(w) is { } d) foreach (var s in Strokes(d, new Rect(x + wx, y + wy, ww, wh))) Add(s);
            next = wx + ww + 6; bottom = Math.Max(bottom, wy + wh);
        }
        return bottom;
    }

    private static byte[]? Data(XElement e)
    {
        if (e.Element(N + "Data") is not { } d) return null;
        try { return Convert.FromBase64String(d.Value); } catch (FormatException) { return null; }
    }

    // ---- pictures, PDFs and files ------------------------------------------------------------------

    /// <summary>Adds a picture and returns how tall it is.</summary>
    private double ReadPicture(XElement e, double x, double y)
    {
        var size = e.Element(N + "Size"); double w = Number(size, "width") * P, h = Number(size, "height") * P;
        if (Data(e) is not { } data) { _notes.Add("A picture couldn't be read."); return h; }
        BitmapSource picture;
        try
        {
            using (var ms = new MemoryStream(data)) picture = BitmapFrame.Create(ms, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            if (!(data is [0x89, (byte)'P', ..] or [0xFF, 0xD8, ..])) data = Pictures.ToPng(picture);
        }
        catch (Exception x2) when (x2 is NotSupportedException or FileFormatException or IOException or ArgumentException or OverflowException)
        { _notes.Add("A picture in a format that BanaNotes can't show was left out."); return h; }
        if (w <= 0 || h <= 0) { w = picture.PixelWidth; h = picture.PixelHeight; }
        var item = new MediaItem { Asset = _addAsset(data, data[0] == 0xFF ? ".jpg" : ".png"), X = x, Y = y, W = w, H = h, Z = ++_z };
        _items.Add(item);
        if ((string?)e.Attribute("isPrintOut") == "true") _printed.Add((item, picture));
        return h;
    }

    private double ReadFile(XElement e, double x, double y)
    {
        var name = (string?)e.Attribute("preferredName") ?? "file";
        if (name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            foreach (var path in new[] { (string?)e.Attribute("pathCache"), (string?)e.Attribute("pathSource") })
                try
                {
                    if (path == null || !File.Exists(path)) continue;
                    var data = File.ReadAllBytes(path);
                    if (data.AsSpan(0, Math.Min(1024, data.Length)).IndexOf("%PDF"u8) < 0) continue;
                    _pdfs.Add((data, name)); return 0;
                }
                catch (Exception f) when (f is IOException or UnauthorizedAccessException) { }
        return Skipped(e, x, y, "file");
    }

    private double Skipped(XElement e, double x, double y, string what)
    {
        var name = (string?)e.Attribute("preferredName") ?? "";
        _notes.Add($"The attached {what} {name} stays in OneNote; only its name came over.".Replace("  ", " "));
        var t = new TextItem { Text = $"[{what}: {name}]", X = x, Y = y, Size = 11 * P, Color = _ink };
        Add(t); return t.Bounds.Height;
    }

    /// <summary>
    /// OneNote shows a printed PDF as coarse pictures and keeps the PDF beside them. Each picture that looks like a page
    /// of that PDF is swapped for the page itself, which is sharp and can be searched.
    /// </summary>
    private void UseRealPdf()
    {
        var left = _printed.OrderBy(p => p.item.Y).ThenBy(p => p.item.X).ToList(); double below = 0;
        foreach (var (data, name) in _pdfs)
        {
            string asset; List<Size> sizes;
            try { asset = _addAsset(data, ".pdf"); sizes = [.. Pdf.PageSizes(_assetPath(asset))]; }
            catch (Exception e) when (e is InvalidDataException or IOException) { _notes.Add($"{name} couldn't be opened, so it stays in OneNote."); continue; }
            int page = 0; bool used = false;
            foreach (var p in left.ToArray())
            {
                // Normally the pictures follow the pages in order. When some were deleted or moved, all pages are compared.
                var order = Enumerable.Range(0, sizes.Count).OrderBy(i => (i - page + sizes.Count) % sizes.Count);
                foreach (int i in order)
                {
                    if (!SamePage(p.picture, _assetPath(asset), i, sizes[i])) continue;
                    int at = _items.FindIndex(x => x.Id == p.item.Id);
                    // OneNote rounds the picture to whole dots, so the page keeps its own proportions inside it.
                    double h = p.item.W * sizes[i].Height / sizes[i].Width;
                    _items[at] = p.item with { Asset = asset, Page = i, H = Math.Abs(h - p.item.H) < p.item.H * 0.02 ? h : p.item.H };
                    left.Remove(p); page = i + 1; used = true; break;
                }
            }
            if (used) continue;
            // Only attached, never printed onto the page: its pages go below everything else, so they aren't lost.
            if (below == 0) below = _items.Count == 0 ? Top : _items.Max(i => i.Bounds.Bottom) + 40;
            for (int i = 0; i < sizes.Count; i++) { Add(new MediaItem { Asset = asset, Page = i, X = 36 * P, Y = below, W = sizes[i].Width, H = sizes[i].Height }); below += sizes[i].Height + 16; }
            _notes.Add($"{name} was attached as a file; its pages are at the bottom of the page.");
        }
        if (left.Count > 0) _notes.Add("A printout came over as pictures, because the original PDF isn't on the page.");
    }

    /// <summary>Compares small grey versions of both.</summary>
    private static bool SamePage(BitmapSource picture, string pdf, int page, Size size)
    {
        double a = (double)picture.PixelWidth / picture.PixelHeight, b = size.Width / size.Height;
        if (Math.Abs(a / b - 1) > 0.02) return false;
        const int W = 96, H = 96;
        BitmapSource other;
        try { other = Pdf.Render(pdf, page, new Rect(0, 0, 1, 1), size.Width, size.Height); } catch (InvalidDataException) { return false; }
        var x = Small(picture); var y = Small(other);
        // Mostly white pages differ little overall, so the darker places count, not the average of everything.
        double diff = 0, mass = 0;
        for (int i = 0; i < W * H; i++) { diff += Math.Abs(x[i] - y[i]); mass += Math.Max(255 - x[i], 255 - y[i]); }
        return mass < W * H * 0.2 ? diff < W * H * 0.2 : diff < mass * 0.35;

        static byte[] Small(BitmapSource s)
        {
            // Box average over a fixed grid; WPF's own shrinking skips dots at this scale.
            var g = new FormatConvertedBitmap(new FormatConvertedBitmap(s, PixelFormats.Pbgra32, null, 0), PixelFormats.Gray8, null, 0);
            int w = g.PixelWidth, h = g.PixelHeight; var px = new byte[w * h]; g.CopyPixels(px, w, 0);
            var small = new byte[W * H];
            for (int r = 0; r < H; r++)
                for (int c = 0; c < W; c++)
                {
                    int y0 = r * h / H, y1 = Math.Max(y0 + 1, (r + 1) * h / H), x0 = c * w / W, x1 = Math.Max(x0 + 1, (c + 1) * w / W); long sum = 0;
                    for (int j = y0; j < Math.Min(y1, h); j++) for (int k = x0; k < Math.Min(x1, w); k++) sum += px[j * w + k];
                    small[r * W + c] = (byte)(sum / Math.Max(1, (Math.Min(y1, h) - y0) * (Math.Min(x1, w) - x0)));
                }
            return small;
        }
    }

    /// <summary>OneNote allows content left of and above its page; here the page starts at the corner, below the title.</summary>
    private void MakeRoom()
    {
        if (_items.Count == 0) return;
        double x = _items.Min(i => i.Bounds.X), y = _items.Min(i => i.Bounds.Y);
        var by = new Vector(x < Left ? Left - x : 0, y < Top - 20 ? Top - y : 0);
        if (by.Length > 0) for (int i = 0; i < _items.Count; i++) _items[i] = _items[i].Move(by);
    }

    // ---- typed text --------------------------------------------------------------------------------

    private void ReadOutline(XElement o, double x, double y, double w)
    {
        var steps = o.Element(N + "Indents")?.Elements(N + "Indent").ToDictionary(i => (int)Number(i, "level"), i => Number(i, "indent") * P);
        double Indent(int level) { double sum = 0; for (int i = 1; i <= level; i++) sum += steps != null && steps.TryGetValue(i, out var s) ? s : 27 * P; return sum; }
        ReadFlow(o.Element(N + "OEChildren"), x, y, w, 0, Indent);
    }

    /// <summary>Lays paragraphs out from the top, as OneNote does, and returns where they end.</summary>
    private double ReadFlow(XElement? children, double x, double y, double w, int level, Func<int, double> indent)
    {
        Box? box = null;
        void Flush() { if (box != null) { y = box.Place(this, y); box = null; } }
        void Walk(XElement? list, int depth)
        {
            foreach (var oe in list?.Elements(N + "OE") ?? [])
            {
                double left = x + indent(depth) - indent(level), room = Math.Max(20, x + w - left);
                var style = Style(oe);
                var before = new StringBuilder();
                if (oe.Element(N + "List") is { } l) before.Append(l.Element(N + "Number") is { } n ? ((string?)n.Attribute("text") ?? "•") + " " : "•  ");
                foreach (var t in oe.Elements(N + "Tag")) before.Append(TagSign(t));
                int hang = before.Length; var align = (string?)oe.Attribute("alignment") ?? "left";
                double above = Number(oe, "spaceBefore") * P + style.Above, under = Number(oe, "spaceAfter") * P + style.Under;

                var text = new RichText(); if (before.Length > 0) text.Add(WebUtility.HtmlEncode(before.ToString()).Replace("  ", "&nbsp; "), style with { Underline = false, Strike = false, Mark = null });
                bool any = false; int hung = hang;
                void Paragraph()
                {
                    if (!any && text.Text.Length == 0) return;
                    if (box == null || above > 0.5 || !box.Takes(depth, hung, room, align)) { Flush(); y += above; box = new Box(left, room, depth, hung, align, style); }
                    box.Add(text, style); if (under > 0.5) { Flush(); y += under; }
                    text = new RichText(); any = false; hung = 0; above = under = 0;
                }
                foreach (var e in oe.Elements())
                    switch (e.Name.LocalName)
                    {
                        case "T": text.Add(e.Value, style); any = true; if (text.HasMath) _notes.Add("Formulas came over as one line of text, such as (a)/(b)."); break;
                        case "Image": Paragraph(); Flush(); y += ReadPicture(e, left, y); break;
                        case "InkDrawing": Paragraph(); Flush(); var s = e.Element(N + "Size"); ReadInk(e, new Rect(left, y, Number(s, "width") * P, Number(s, "height") * P)); y += Number(s, "height") * P; break;
                        case "InkParagraph": Paragraph(); Flush(); y += PlaceWords([.. e.Elements(N + "InkWord")], left, y, false); break;
                        case "InsertedFile": Paragraph(); Flush(); y += ReadFile(e, left, y); break;
                        case "MediaFile": Paragraph(); Flush(); y += Skipped(e, left, y, "recording"); break;
                        case "Table": Paragraph(); Flush(); y = ReadTable(e, left, y); break;
                        case "FutureObject": _notes.Add("Something that OneNote doesn't pass on to other programs was left out."); break;
                    }
                var ink = oe.Elements(N + "InkWord").ToList();
                if (ink.Count > 0) { Paragraph(); Flush(); y += PlaceWords(ink, left, y, true); }
                Paragraph();
                Walk(oe.Element(N + "OEChildren"), depth + 1);
            }
        }
        Walk(children, level); Flush();
        return y;
    }

    /// <summary>Paragraphs that look alike share one text box, so they can be edited together.</summary>
    private sealed class Box(double x, double w, int depth, int hang, string align, Look2 look)
    {
        private readonly RichText _text = new();
        private bool _started;
        public bool Takes(int d, int h, double room, string a) => d == depth && a == align && (a == "left" || !_started) && (h == 0) == (hang == 0) && Math.Abs(h - hang) <= 1 && Math.Abs(room - w) < 1;
        public void Add(RichText t, Look2 style)
        {
            if (_started) _text.Add("<br>", style); _started = true;
            _text.Append(t);
        }
        public double Place(OneNoteReader r, double y)
        {
            var item = _text.ToItem(look, r._ink) with { X = x, Y = y };
            // The bullet or number hangs to the left of the text, as in OneNote.
            if (hang > 0) { double wide = (item with { Text = item.Text[..Math.Min(hang, item.Text.Length)], Runs = null }).Layout.WidthIncludingTrailingWhitespace; item = item with { X = x - wide }; w += wide; }
            double h = (item.Text == "" ? item with { Text = " " } : item).Bounds.Height;
            if (item.Layout.WidthIncludingTrailingWhitespace > Math.Min(w, 640) + 1) { item = item with { W = w + 3 }; h = item.Bounds.Height; }
            else if (align is "center" or "right") item = item with { X = x + (w - item.Layout.Width) / (align == "center" ? 2 : 1) };
            if (item.Text.Trim().Length > 0) r.Add(item with { Text = item.Text.TrimEnd() });
            return y + h;
        }
    }

    private Look2 Style(XElement oe)
    {
        var q = (string?)oe.Attribute("quickStyleIndex") is { } i ? _styles.GetValueOrDefault(i) : null;
        var s = new Look2();
        if (q != null) s = s with
        {
            Font = (string?)q.Attribute("font") ?? s.Font, Size = Number(q, "fontSize") is > 0 and var z ? z : s.Size, Color = Css.Color((string?)q.Attribute("fontColor")), Mark = Css.Color((string?)q.Attribute("highlightColor")),
            Bold = (string?)q.Attribute("bold") == "true", Italic = (string?)q.Attribute("italic") == "true", Underline = (string?)q.Attribute("underline") == "true", Strike = (string?)q.Attribute("strikethrough") == "true",
            Above = oe.Attribute("spaceBefore") == null ? Number(q, "spaceBefore") * P : 0, Under = oe.Attribute("spaceAfter") == null ? Number(q, "spaceAfter") * P : 0
        };
        return Css.Apply(s, (string?)oe.Attribute("style"));
    }

    private string TagSign(XElement t)
    {
        var def = _tags.GetValueOrDefault((string?)t.Attribute("index") ?? ""); int symbol = (int)Number(def, "symbol");
        bool done = (string?)t.Attribute("completed") == "true";
        // The first symbols are check boxes in different colours, and so are a few later ones.
        if (symbol is >= 1 and <= 12 or >= 28 and <= 31 or >= 69 and <= 72 or 94 or 95) return done ? "☑ " : "☐ ";
        if (symbol == 0) return "";
        var name = (string?)def?.Attribute("name");
        if (symbol != 13) _notes.Add($"The tag {name ?? "on a line"} came over as a star.");
        return "★ ";
    }

    private double ReadTable(XElement t, double x, double y)
    {
        var widths = t.Element(N + "Columns")?.Elements(N + "Column").Select(c => Number(c, "width") * P).ToList() ?? [];
        // The lines start a little to the left, so that the text in the first column lines up with the text around the table.
        y += 2; x -= CellSide;
        var lines = new List<double> { y }; double top = y;
        foreach (var row in t.Elements(N + "Row"))
        {
            double end = top + 12, left = x; int c = 0;
            foreach (var cell in row.Elements(N + "Cell"))
            {
                double w = c < widths.Count ? widths[c] : 72 * P; c++;
                end = Math.Max(end, ReadFlow(cell.Element(N + "OEChildren"), left + CellSide, top + CellTop, w, 0, l => l * 27 * P));
                left += w + CellSide + 1;
            }
            top = end + CellTop; lines.Add(top);
        }
        if ((string?)t.Attribute("bordersVisible") != "true" || widths.Count == 0) return top + 2;
        double right = x + widths.Sum(w => w + CellSide + 1), at = x;
        ShapeItem Rule(double x1, double y1, double x2, double y2) => new() { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Color = "#A3A3A3", Width = 1 };
        foreach (var l in lines) Add(Rule(x, l, right, l));
        Add(Rule(x, y, x, top)); foreach (var w in widths) { at += w + CellSide + 1; Add(Rule(at, y, at, top)); }
        _notes.Add("Tables came over as text and lines.");
        return top + 2;
    }
}

/// <summary>How a piece of OneNote text looks. Sizes in points.</summary>
internal sealed record Look2
{
    public string Font { get; init; } = "Calibri";
    public double Size { get; init; } = 11;
    public string? Color { get; init; }
    public string? Mark { get; init; }
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    public bool Underline { get; init; }
    public bool Strike { get; init; }
    /// <summary>1 above the line, -1 below it.</summary>
    public int Shift { get; init; }
    /// <summary>Space above and below the paragraph, in page units.</summary>
    public double Above { get; init; }
    public double Under { get; init; }
}

internal static partial class Css
{
    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>A colour as #RRGGBB, or null when it is automatic, none or unknown.</summary>
    public static string? Color(string? s)
    {
        s = s?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(s) || s is "automatic" or "none" or "auto" or "transparent" or "windowtext") return null;
        if (Rgb().Match(s) is { Success: true } m) return Hex(System.Windows.Media.Color.FromRgb((byte)Math.Min(255, int.Parse(m.Groups[1].Value)), (byte)Math.Min(255, int.Parse(m.Groups[2].Value)), (byte)Math.Min(255, int.Parse(m.Groups[3].Value))));
        try { return ColorConverter.ConvertFromString(s) is Color c ? Hex(c) : null; } catch (FormatException) { return null; }
    }

    public static Look2 Apply(Look2 l, string? css)
    {
        foreach (var part in (css ?? "").Split(';'))
        {
            int at = part.IndexOf(':'); if (at < 0) continue;
            var key = part[..at].Trim().ToLowerInvariant(); var v = part[(at + 1)..].Trim();
            switch (key)
            {
                case "font-family": var f = v.Split(',')[0].Trim(' ', '\'', '"'); if (f != "") l = l with { Font = f }; break;
                case "font-size": if (v.EndsWith("pt", StringComparison.OrdinalIgnoreCase) && double.TryParse(v[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s is > 0 and < 2000) l = l with { Size = s }; break;
                case "font-weight": l = l with { Bold = v is "bold" or "bolder" or "600" or "700" or "800" or "900" }; break;
                case "font-style": l = l with { Italic = v is "italic" or "oblique" }; break;
                case "text-decoration": l = l with { Underline = v.Contains("underline"), Strike = v.Contains("line-through") }; break;
                case "color": l = l with { Color = Color(v) }; break;
                case "background" or "background-color" or "mso-highlight": l = l with { Mark = Color(v) }; break;
                case "vertical-align": l = l with { Shift = v == "super" ? 1 : v == "sub" ? -1 : 0 }; break;
            }
        }
        return l;
    }

    [GeneratedRegex(@"^rgb\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})\s*\)$")] private static partial Regex Rgb();
}

/// <summary>Text with looks, filled from the small part of HTML that OneNote uses inside paragraphs.</summary>
internal sealed partial class RichText
{
    private readonly StringBuilder _text = new();
    private readonly List<(int start, int length, Look2 look)> _runs = [];
    public string Text => _text.ToString();
    public bool HasMath { get; private set; }

    public void Append(RichText t)
    {
        int at = _text.Length; _text.Append(t._text);
        foreach (var (s, n, l) in t._runs) _runs.Add((s + at, n, l));
        HasMath |= t.HasMath;
    }

    private void Put(string s, Look2 look)
    {
        if (s.Length == 0) return;
        if (look.Shift != 0)
        {
            // Small raised and lowered figures exist as characters of their own. Other text just becomes smaller.
            var moved = Shifted(s, look.Shift);
            if (moved != null) { s = moved; look = look with { Shift = 0 }; } else look = look with { Size = look.Size * 0.7 };
        }
        if (_runs.Count > 0 && _runs[^1] is var r && r.look == look) _runs[^1] = r with { length = r.length + s.Length };
        else _runs.Add((_text.Length, s.Length, look));
        _text.Append(s);
    }

    private const string Plain = "0123456789+-=()ni", Up = "⁰¹²³⁴⁵⁶⁷⁸⁹⁺⁻⁼⁽⁾ⁿⁱ", Down = "₀₁₂₃₄₅₆₇₈₉₊₋₌₍₎ₙᵢ";
    internal static string? Shifted(string s, int by)
    {
        var to = by > 0 ? Up : Down; var b = new StringBuilder();
        foreach (var c in s) { if (c == ' ') { b.Append(c); continue; } int i = Plain.IndexOf(c); if (i < 0) return null; b.Append(to[i]); }
        return b.ToString();
    }

    public RichText Add(string html, Look2 look)
    {
        var open = new Stack<(string tag, Look2 look)>(); int at = 0;
        foreach (Match m in Mark().Matches(html))
        {
            Words(html[at..m.Index]); at = m.Index + m.Length;
            if (m.Groups["math"].Success) { HasMath = true; Put(MathText.From(m.Groups["math"].Value), look); continue; }
            if (!m.Groups["tag"].Success) continue;
            var tag = m.Groups["tag"].Value.ToLowerInvariant();
            if (tag == "br") { Put("\n", look); continue; }
            if (m.Groups["end"].Success)
            {
                // Closes the nearest one that is open, together with anything left open inside it.
                if (!open.Any(o => o.tag == tag)) continue;
                while (open.TryPop(out var o)) { look = o.look; if (o.tag == tag) break; }
                continue;
            }
            open.Push((tag, look));
            look = tag switch
            {
                "b" or "strong" => look with { Bold = true }, "i" or "em" => look with { Italic = true }, "u" => look with { Underline = true }, "s" or "strike" or "del" => look with { Strike = true },
                "sup" => look with { Shift = 1 }, "sub" => look with { Shift = -1 }, "a" => look with { Color = "#0563C1", Underline = true }, _ => look
            };
            if (StyleOf().Match(m.Value) is { Success: true } s) look = Css.Apply(look, WebUtility.HtmlDecode(s.Groups[1].Success ? s.Groups[1].Value : s.Groups[2].Value));
        }
        Words(html[at..]);
        return this;
        // Line ends in the source are only there to keep its lines short.
        void Words(string s) => Put(WebUtility.HtmlDecode(Breaks().Replace(s, " ")).Replace('\u00A0', ' '), look);
    }

    [GeneratedRegex(@"<!--\[if mathML\]>(?<math>.*?)<!\[endif\]-->|<!--.*?-->|<(?<end>/)?(?<tag>[a-zA-Z][a-zA-Z0-9]*)(?:[^>""']|""[^""]*""|'[^']*')*>", RegexOptions.Singleline)] private static partial Regex Mark();
    [GeneratedRegex(@"\bstyle\s*=\s*(?:'([^']*)'|""([^""]*)"")", RegexOptions.IgnoreCase | RegexOptions.Singleline)] private static partial Regex StyleOf();
    [GeneratedRegex(@"\r?\n|\r")] private static partial Regex Breaks();

    /// <summary>One text box. What most of the text looks like becomes the look of the box, and the rest become runs.</summary>
    public TextItem ToItem(Look2 usual, string ink)
    {
        static (string, double, bool, string?) Key(Look2 l) => (l.Font, l.Size, l.Bold, l.Color);
        var most = _runs.Where(r => _text.ToString(r.start, r.length).Trim() != "").GroupBy(r => Key(r.look)).MaxBy(g => g.Sum(r => r.length))?.First().look ?? _runs.FirstOrDefault().look ?? usual;
        var runs = new List<TextRun>();
        foreach (var (start, length, l) in _runs)
        {
            var r = new TextRun(start, length)
            {
                Bold = l.Bold != most.Bold ? l.Bold : null, Italic = l.Italic, Underline = l.Underline, Strike = l.Strike, Mark = l.Mark,
                Color = l.Color != most.Color ? l.Color ?? ink : null, Font = l.Font != most.Font ? l.Font : null, Scale = Math.Round(l.Size / most.Size, 4)
            };
            if (!r.IsPlain) runs.Add(r);
        }
        return new TextItem { Text = Text, Size = most.Size * Units.Pt, Bold = most.Bold, Color = most.Color ?? ink, Font = most.Font, Runs = runs.Count > 0 ? [.. runs] : null };
    }
}

/// <summary>Writes a formula on one line: fractions as (a)/(b), roots as √(x), powers raised where characters exist for them.</summary>
internal static class MathText
{
    public static string From(string mathMl)
    {
        try { return Walk(XElement.Parse(mathMl.Trim())); }
        catch (System.Xml.XmlException) { return WebUtility.HtmlDecode(Regex.Replace(mathMl, "<[^>]*>", "")); }
    }

    private static string Walk(XElement e)
    {
        var c = e.Elements().Where(x => x.Name.LocalName is not ("annotation" or "annotation-xml")).ToList();
        string At(int i) => i < c.Count ? Walk(c[i]) : "";
        string All() => string.Concat(c.Select(Walk));
        string Moved(string s, int by) => s == "" ? "" : RichText.Shifted(s, by) ?? (by > 0 ? "^" : "_") + (s.Length == 1 ? s : $"({s})");
        string Group(string s) => s.Length <= 1 || s.All(char.IsLetterOrDigit) ? s : $"({s})";
        switch (e.Name.LocalName)
        {
            case "mfrac": return $"{Group(At(0))}/{Group(At(1))}";
            case "msqrt": return "√" + Group(All());
            case "mroot": return Moved(At(1), 1) + "√" + Group(At(0));
            case "msup": return At(0) + Moved(At(1), 1);
            case "msub": return At(0) + Moved(At(1), -1);
            case "msubsup" or "munderover": return At(0) + Moved(At(1), -1) + Moved(At(2), 1);
            case "munder": return At(0) + Moved(At(1), -1);
            case "mover": return At(0) + (At(1) is "¯" or "→" or "^" or "˙" or "~" or "‾" ? At(1) : Moved(At(1), 1));
            case "mfenced": return ((string?)e.Attribute("open") ?? "(") + string.Join((string?)e.Attribute("separators") is { Length: > 0 } s ? s[..1] : ",", c.Select(Walk)) + ((string?)e.Attribute("close") ?? ")");
            case "mtable": return "[" + string.Join("; ", c.Select(r => string.Join(", ", r.Elements().Select(Walk)))) + "]";
            case "mspace": return " ";
            case "mo": var o = e.Value.Trim(); return o is "\u2061" or "\u2062" or "\u2063" ? "" : o is "=" or "+" or "−" or "≤" or "≥" or "≠" or "≈" or "→" or "<" or ">" or "∈" ? $" {o} " : o;
            default: return c.Count > 0 ? All() : e.Value.Trim();
        }
    }
}
