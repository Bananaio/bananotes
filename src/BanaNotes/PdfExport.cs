using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BanaNotes;

/// <summary>Upright or lying A4 sheets. Automatic picks what suits each page of notes.</summary>
public enum SheetTurn { Portrait, Landscape, Automatic }

/// <summary>Writes a page as a PDF. Ink, shapes and text become vector shapes and PDF pages stay real PDF content, so all of it stays sharp.</summary>
public static class PdfExport
{
    private const double Short = 595.28, Long = 841.89, Margin = 28;
    /// <summary>Content of one output sheet: an area of the note and where it goes.</summary>
    private sealed record Sheet(Rect Area, double W, double H, double Scale, double Left, double Top);

    public static void Save(PageFile page, Func<string, string> assetPath, string file, bool a4, SheetTurn turn = SheetTurn.Portrait) => Save([page], assetPath, file, a4, turn);

    /// <summary>Writes pages one after another. Each starts on a new sheet.</summary>
    public static void Save(IReadOnlyList<PageFile> pages, Func<string, string> assetPath, string file, bool a4, SheetTurn turn = SheetTurn.Portrait)
    {
        lock (Pdf.Gate)
        {
            Pdf.Init();
            var doc = Fpdf.FPDF_CreateNewDocument();
            var forms = new Dictionary<(string, int, Rect), IntPtr>();
            try
            {
                int n = 0;
                foreach (var page in pages)
                {
                    var items = page.Items.ToList();
                    if (page.Title.Trim().Length > 0)
                        items.Add(new TextItem { Text = page.Title, Color = page.Paper.Ink, X = NoteCanvas.TitleX, Y = NoteCanvas.TitleY, Size = NoteCanvas.TitleSize, Z = -1 });
                    items = items.OrderBy(Layer).ThenBy(i => i.Z).ToList();
                    var bounds = items.ToDictionary(i => i.Id, i => i.Bounds);
                    foreach (var s in Sheets(items, bounds, a4, turn))
                    {
                        var p = Fpdf.FPDFPage_New(doc, n++, s.W, s.H);
                        var m = new Matrix(s.Scale, 0, 0, -s.Scale, s.Left - s.Area.X * s.Scale, s.H - s.Top + s.Area.Y * s.Scale);
                        // On A4 the paper fills the whole sheet, like real lined paper. Otherwise the page is exactly as large as the notes.
                        var back = m; back.Invert(); var full = a4 ? new Rect(back.Transform(new Point(0, s.H)), back.Transform(new Point(s.W, 0))) : s.Area;
                        DrawPaper(doc, p, page.Paper, full, m, false);
                        foreach (var i in items)
                            if (bounds[i.Id].IntersectsWith(s.Area)) Draw(doc, p, i, m, assetPath, forms);
                        if (a4)
                        {
                            // Whatever reaches over the cut belongs to the sheet before or after, so paper covers it here.
                            if (items.Any(i => bounds[i.Id].IntersectsWith(s.Area) && bounds[i.Id].Top < s.Area.Top - 0.01)) DrawPaper(doc, p, page.Paper, new Rect(full.TopLeft, new Point(full.Right, s.Area.Top)), m, true);
                            if (items.Any(i => bounds[i.Id].IntersectsWith(s.Area) && bounds[i.Id].Bottom > s.Area.Bottom + 0.01)) DrawPaper(doc, p, page.Paper, new Rect(new Point(full.Left, s.Area.Bottom), full.BottomRight), m, true);
                            Fpdf.FPDFPage_GenerateContent(p); Fpdf.FPDF_ClosePage(p);
                            continue;
                        }
                        Fpdf.FPDFPage_GenerateContent(p);
                        var clip = Fpdf.FPDF_CreateClipPath((float)s.Left, (float)(s.H - s.Top - s.Area.Height * s.Scale),
                            (float)(s.Left + s.Area.Width * s.Scale), (float)(s.H - s.Top));
                        Fpdf.FPDFPage_InsertClipPath(p, clip); Fpdf.FPDF_DestroyClipPath(clip);
                        Fpdf.FPDF_ClosePage(p);
                    }
                }
                Write(doc, file);
            }
            finally
            {
                foreach (var x in forms.Values) Fpdf.FPDF_CloseXObject(x);
                Fpdf.FPDF_CloseDocument(doc);
            }
        }
    }

    public static int Layer(Item i) => i switch { MediaItem => 0, StrokeItem { Highlighter: true } => 1, _ => 2 };

    private static IEnumerable<Sheet> Sheets(List<Item> items, Dictionary<Guid, Rect> bounds, bool a4, SheetTurn turn)
    {
        var all = Rect.Empty;
        foreach (var b in bounds.Values) all.Union(b);
        if (all.IsEmpty) all = new Rect(0, 0, 794, 1123);
        if (!a4)
        {
            all.Inflate(24, 24);
            // PDF pages may be at most 200 inches tall, so very long notes continue on another page.
            double scale = Math.Min(0.75, 14000 / all.Width);
            foreach (var (y, h) in Cut(all, 14000 / scale, bounds.Values))
                yield return new Sheet(new Rect(all.X, y, all.Width, h), all.Width * scale, h * scale, scale, 0, 0);
            yield break;
        }
        // Inserted PDF pages that are the widest thing on the page decide how it is laid out.
        var pdfs = items.OfType<MediaItem>().Where(m => m.IsPdf && m.W > all.Width * 0.6).ToList();
        bool lying = turn == SheetTurn.Landscape || turn == SheetTurn.Automatic && (pdfs.Count > 0 ? pdfs.Count(m => m.W > m.H) * 2 > pdfs.Count : all.Width * 0.75 > (Short - 2 * Margin) * 1.2);
        double w = lying ? Long : Short, tall = lying ? Short : Long, across = w - 2 * Margin, down = tall - 2 * Margin;
        // A sheet never enlarges handwriting, and shrinks it only when it is wider than the paper.
        double fit = Math.Min(0.75, across / all.Width);
        if (pdfs.Count > 0)
        {
            var tallest = pdfs.Max(m => m.H);
            if (!lying) fit = Math.Min(fit, Math.Max(fit * 0.7, down / tallest));
            else
            {
                // Slides fill a lying sheet each. The first one shares it with the title above it.
                var first = pdfs.MinBy(m => m.Y)!; double above = first.Y - all.Top;
                if (above < first.H * 0.4) tallest = Math.Max(tallest, above + first.H);
                fit = Math.Clamp(Math.Min(across / all.Width, down / tallest), Math.Min(fit, 0.75) * 0.5, 1.5);
            }
        }
        double left = Margin;
        // Notes keep their distance to the left. PDF pages on a lying sheet go in the middle.
        if (all.X > 0 && all.Right * fit <= across && !(lying && pdfs.Count > 0)) { all = new Rect(0, all.Y, all.Right, all.Height); }
        else left = (w - all.Width * fit) / 2;
        foreach (var (y, h) in Cut(all, down / fit, bounds.Values))
            yield return new Sheet(new Rect(all.X, y, all.Width, h), w, tall, fit, left, Margin);
    }

    /// <summary>Splits a tall area into sheets, moving a cut up when it would slice through something that fits on the next sheet.</summary>
    internal static IEnumerable<(double y, double h)> Cut(Rect all, double max, IEnumerable<Rect> things)
    {
        var list = things.Where(t => !t.IsEmpty).ToArray();
        double y = all.Top;
        while (y < all.Bottom - 0.5)
        {
            double end = Math.Min(y + max, all.Bottom);
            if (end < all.Bottom - 0.5)
                for (bool moved = true; moved;)
                {
                    moved = false;
                    foreach (var t in list)
                        if (t.Top < end - 0.5 && t.Bottom > end + 0.5 && t.Top > y + max * 0.25 && t.Height <= max) { end = t.Top; moved = true; }
                }
            yield return (y, end - y);
            y = end;
        }
    }

    /// <summary>Colour and lines of the paper in one area of the note.</summary>
    private static void DrawPaper(IntPtr doc, IntPtr page, Paper paper, Rect a, Matrix m, bool cover)
    {
        if (paper.Texture is { } t && Textures.Find(t.File) != null && a.Width > 0 && a.Height > 0)
        {
            double k = Math.Min(2, Math.Sqrt(8e6 / (a.Width * a.Height)));
            InsertBitmap(doc, page, Picture(a, k, dc => NoteCanvas.FillPaper(dc, paper, a, k)), a, m, true);
        }
        else if (cover || paper.Color != "#FFFFFF")
        {
            var to = new Rect(m.Transform(a.TopLeft), m.Transform(a.BottomRight));
            var sheet = Fpdf.FPDFPageObj_CreateNewPath((float)to.Left, (float)to.Top);
            foreach (var (x, y) in new[] { (to.Right, to.Top), (to.Right, to.Bottom), (to.Left, to.Bottom) }) Fpdf.FPDFPath_LineTo(sheet, (float)x, (float)y);
            Fpdf.FPDFPath_Close(sheet);
            var c = Item.ParseColor(paper.Color);
            Fpdf.FPDFPageObj_SetFillColor(sheet, c.R, c.G, c.B, 255); Fpdf.FPDFPath_SetDrawMode(sheet, 2, 0); Fpdf.FPDFPage_InsertObject(page, sheet);
        }
        if (paper.Kind == PaperKind.Blank) return;
        var rule = paper.LineColor;
        double step = paper.Spacing, first = NoteCanvas.PaperTop;
        void Line(Point from, Point to)
        {
            var (p, q) = (m.Transform(from), m.Transform(to));
            var l = Fpdf.FPDFPageObj_CreateNewPath((float)p.X, (float)p.Y);
            Fpdf.FPDFPath_LineTo(l, (float)q.X, (float)q.Y);
            Fpdf.FPDFPageObj_SetStrokeColor(l, rule.R, rule.G, rule.B, 255); Fpdf.FPDFPageObj_SetStrokeWidth(l, 0.5f);
            Fpdf.FPDFPath_SetDrawMode(l, 0, 1); Fpdf.FPDFPage_InsertObject(page, l);
        }
        double y0 = first + Math.Max(0, Math.Ceiling((a.Top - first) / step)) * step;
        double x0 = Math.Ceiling(a.Left / step) * step;
        if (paper.Kind == PaperKind.Dots)
        {
            IntPtr path = 0;
            for (double y = y0; y <= a.Bottom; y += step)
                for (double x = x0; x <= a.Right; x += step)
                {
                    Point[] q = [m.Transform(new Point(x - .8, y - .8)), m.Transform(new Point(x + .8, y - .8)), m.Transform(new Point(x + .8, y + .8)), m.Transform(new Point(x - .8, y + .8))];
                    if (path == 0) path = Fpdf.FPDFPageObj_CreateNewPath((float)q[0].X, (float)q[0].Y); else Fpdf.FPDFPath_MoveTo(path, (float)q[0].X, (float)q[0].Y);
                    for (int k = 1; k < 4; k++) Fpdf.FPDFPath_LineTo(path, (float)q[k].X, (float)q[k].Y);
                    Fpdf.FPDFPath_Close(path);
                }
            if (path == 0) return;
            Fpdf.FPDFPageObj_SetFillColor(path, rule.R, rule.G, rule.B, 255); Fpdf.FPDFPath_SetDrawMode(path, 2, 0); Fpdf.FPDFPage_InsertObject(page, path);
            return;
        }
        for (double y = y0; y <= a.Bottom; y += step) Line(new(a.Left, y), new(a.Right, y));
        if (paper.Kind == PaperKind.Grid)
            for (double x = x0; x <= a.Right && a.Bottom > first; x += step) Line(new(x, Math.Max(a.Top, first)), new(x, a.Bottom));
    }

    private static void Draw(IntPtr doc, IntPtr page, Item item, Matrix m, Func<string, string> assetPath, Dictionary<(string, int, Rect), IntPtr> forms)
    {
        switch (item)
        {
            case StrokeItem { Texture: { } } or ShapeItem { Texture: { } } when Pattern(doc, page, item, m): break;
            case StrokeItem s:
                Fill(page, s.Ink.GetGeometry(), Item.ParseColor(s.Color), m, s.Highlighter);
                break;
            case ShapeItem s:
                Fill(page, s.Outline.GetWidenedPathGeometry(s.Pen, 0.02, ToleranceType.Absolute), Item.ParseColor(s.Color), m, false);
                break;
            case TextItem { Runs: not null } t:
                var parts = new DrawingGroup(); using (var dc = parts.Open()) t.Draw(dc);
                FillParts(page, parts, m);
                break;
            case TextItem t:
                Fill(page, t.Layout.BuildGeometry(new Point(t.X, t.Y)), Item.ParseColor(t.Color), m, false);
                break;
            case MediaItem { IsPdf: true } p:
                InsertPdf(doc, page, p, m, assetPath(p.Asset), forms);
                break;
            case MediaItem p:
                InsertPicture(doc, page, p, m, assetPath(p.Asset));
                break;
        }
    }

    /// <summary>Text in several colours, piece by piece.</summary>
    private static void FillParts(IntPtr page, DrawingGroup parts, Matrix m)
    {
        if (parts.Transform is { } t) m = t.Value * m;
        foreach (var d in parts.Children)
            switch (d)
            {
                case DrawingGroup g: FillParts(page, g, m); break;
                case GlyphRunDrawing r when r.ForegroundBrush is SolidColorBrush b: Fill(page, r.GlyphRun.BuildGeometry(), b.Color, m, false); break;
                case GeometryDrawing x:
                    if (x.Brush is SolidColorBrush f) Fill(page, x.Geometry, f.Color, m, false);
                    if (x.Pen is { Brush: SolidColorBrush p }) Fill(page, x.Geometry.GetWidenedPathGeometry(x.Pen, 0.02, ToleranceType.Absolute), p.Color, m, false);
                    break;
            }
    }

    private static void Fill(IntPtr page, Geometry g, Color c, Matrix m, bool highlighter)
    {
        var flat = g.GetFlattenedPathGeometry(0.02, ToleranceType.Absolute);
        IntPtr path = 0;
        foreach (var f in flat.Figures)
        {
            var a = m.Transform(f.StartPoint);
            if (path == 0) path = Fpdf.FPDFPageObj_CreateNewPath((float)a.X, (float)a.Y); else Fpdf.FPDFPath_MoveTo(path, (float)a.X, (float)a.Y);
            foreach (var seg in f.Segments)
            {
                IEnumerable<Point> pts = seg switch { PolyLineSegment pl => pl.Points, LineSegment l => [l.Point], _ => [] };
                foreach (var q in pts) { var b = m.Transform(q); Fpdf.FPDFPath_LineTo(path, (float)b.X, (float)b.Y); }
            }
            Fpdf.FPDFPath_Close(path);
        }
        if (path == 0) return;
        Fpdf.FPDFPageObj_SetFillColor(path, c.R, c.G, c.B, highlighter ? (uint)(NoteCanvas.HighlighterOpacity * 255) : 255u);
        Fpdf.FPDFPath_SetDrawMode(path, flat.FillRule == FillRule.Nonzero ? 2 : 1, 0);
        Fpdf.FPDFPage_InsertObject(page, path);
    }

    /// <summary>Ink with a texture becomes a picture at 288 dots per inch. False when its texture is missing, and then it is drawn in its colour.</summary>
    private static bool Pattern(IntPtr doc, IntPtr page, Item item, Matrix m)
    {
        var texture = (item as StrokeItem)?.Texture ?? (item as ShapeItem)?.Texture; if (texture == null || Textures.Find(texture.File) == null) return false;
        var a = item.Bounds; a.Inflate(1, 1); double k = Math.Min(3, Math.Sqrt(6e6 / (a.Width * a.Height)));
        InsertBitmap(doc, page, Picture(a, k, dc =>
        {
            if (item is StrokeItem s) { dc.PushOpacity(s.Highlighter ? NoteCanvas.HighlighterOpacity : 1); s.Draw(dc); dc.Pop(); }
            else if (item is ShapeItem h) dc.DrawGeometry(null, h.Pen, h.Outline);
        }), a, m, false);
        return true;
    }

    private static BitmapSource Picture(Rect a, double k, Action<DrawingContext> draw)
    {
        var v = new DrawingVisual(); using (var dc = v.RenderOpen()) { dc.PushTransform(new MatrixTransform(k, 0, 0, k, -a.X * k, -a.Y * k)); draw(dc); }
        var b = new RenderTargetBitmap(Math.Max(1, (int)Math.Round(a.Width * k)), Math.Max(1, (int)Math.Round(a.Height * k)), 96, 96, PixelFormats.Pbgra32); b.Render(v); b.Freeze(); return b;
    }

    private static void InsertPdf(IntPtr doc, IntPtr page, MediaItem p, Matrix m, string path, Dictionary<(string, int, Rect), IntPtr> forms)
    {
        if (!File.Exists(path)) return;
        var src = Pdf.Load(path);
        var sp = Fpdf.FPDF_LoadPage(src, p.Page);
        if (sp == 0) return;
        var key = (p.Asset, p.Page, p.Crop);
        if (!forms.TryGetValue(key, out var x))
        {
            if (p.IsCropped)
            {
                // The crop box limits what is copied into the export. The page is put back to its full size below.
                var full = Pdf.ToPage(sp, new Rect(0, 0, 1, 1)); var c = Pdf.ToPage(sp, p.Crop);
                Fpdf.FPDFPage_SetCropBox(sp, (float)c.l, (float)c.b, (float)c.r, (float)c.t);
                x = Fpdf.FPDF_NewXObjectFromPage(doc, src, p.Page);
                Fpdf.FPDFPage_SetCropBox(sp, (float)full.l, (float)full.b, (float)full.r, (float)full.t);
            }
            else x = Fpdf.FPDF_NewXObjectFromPage(doc, src, p.Page);
            forms[key] = x;
        }
        Fpdf.FPDF_ClosePage(sp);
        if (x == 0) return;
        var o = Fpdf.FPDF_NewFormObjectFromXObject(x);
        if (o == 0) return;
        // PDF pages have no background of their own, so the note's grid or lines would show through.
        Fill(page, new RectangleGeometry(p.Bounds), Colors.White, m, false);
        // PDFium has already turned the copy upright and put the lower left corner of the visible part at 0,0.
        Fpdf.FPDF_GetPageSizeByIndexF(src, p.Page, out var size);
        var t = new Matrix(p.W / (size.W * p.CropW), 0, 0, -p.H / (size.H * p.CropH), p.X, p.Y + p.H); t.Append(m);
        Fpdf.FPDFPageObj_Transform(o, t.M11, t.M12, t.M21, t.M22, t.OffsetX, t.OffsetY);
        Fpdf.FPDFPage_InsertObject(page, o);
    }

    private static void InsertPicture(IntPtr doc, IntPtr page, MediaItem p, Matrix m, string path)
    {
        if (!File.Exists(path)) return;
        BitmapSource b;
        try { b = Pictures.Part(Pictures.Load(path), p.Crop); }
        catch (Exception e) when (e is IOException or NotSupportedException or FileFormatException) { return; }
        InsertBitmap(doc, page, b, p.Bounds, m, Path.GetExtension(path) is ".jpg" or ".jpeg");
    }

    private static void InsertBitmap(IntPtr doc, IntPtr page, BitmapSource b, Rect at, Matrix m, bool jpeg)
    {
        var o = Fpdf.FPDFPageObj_NewImageObj(doc);
        if (jpeg) LoadJpeg(o, b);
        else
        {
            var c = new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0);
            int stride = c.PixelWidth * 4; var px = new byte[stride * c.PixelHeight]; c.CopyPixels(px, stride, 0);
            var pin = GCHandle.Alloc(px, GCHandleType.Pinned);
            var bmp = Fpdf.FPDFBitmap_CreateEx(c.PixelWidth, c.PixelHeight, 4, pin.AddrOfPinnedObject(), stride);
            Fpdf.FPDFImageObj_SetBitmap(0, 0, o, bmp);
            Fpdf.FPDFBitmap_Destroy(bmp); pin.Free();
        }
        var t = new Matrix(at.Width, 0, 0, -at.Height, at.X, at.Bottom); t.Append(m);
        Fpdf.FPDFPageObj_Transform(o, t.M11, t.M12, t.M21, t.M22, t.OffsetX, t.OffsetY);
        Fpdf.FPDFPage_InsertObject(page, o);
    }

    private static void LoadJpeg(IntPtr obj, BitmapSource b)
    {
        var enc = new JpegBitmapEncoder { QualityLevel = 90 }; enc.Frames.Add(BitmapFrame.Create(b));
        using var ms = new MemoryStream(); enc.Save(ms);
        var data = ms.ToArray();
        Fpdf.GetBlock read = (_, pos, buf, size) =>
        {
            if (pos + (ulong)size > (ulong)data.Length) return 0;
            Marshal.Copy(data, (int)pos, buf, (int)size); return 1;
        };
        var fa = new Fpdf.FileAccess { Length = (uint)data.Length, GetBlock = Marshal.GetFunctionPointerForDelegate(read) };
        Fpdf.FPDFImageObj_LoadJpegFileInline(0, 0, obj, ref fa);
        GC.KeepAlive(read);
    }

    private static void Write(IntPtr doc, string file)
    {
        var tmp = file + ".tmp";
        bool ok;
        using (var fs = File.Create(tmp))
        {
            Fpdf.WriteBlock w = (_, data, size) =>
            {
                var buf = new byte[size]; Marshal.Copy(data, buf, 0, (int)size);
                try { fs.Write(buf); return 1; } catch (IOException) { return 0; }
            };
            var fw = new Fpdf.FileWrite { Version = 1, WriteBlock = Marshal.GetFunctionPointerForDelegate(w) };
            ok = Fpdf.FPDF_SaveAsCopy(doc, ref fw, 0) != 0;
            GC.KeepAlive(w);
        }
        if (!ok) { File.Delete(tmp); throw new IOException("The PDF could not be written."); }
        File.Move(tmp, file, true);
    }
}
