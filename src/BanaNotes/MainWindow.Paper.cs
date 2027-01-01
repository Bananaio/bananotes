using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BanaNotes;

/// <summary>The paper of the open page, or of several pages at once.</summary>
public partial class MainWindow
{
    private static readonly (string, PaperKind)[] Papers = [("Blank", PaperKind.Blank), ("Lined", PaperKind.Lined), ("Grid", PaperKind.Grid), ("Dots", PaperKind.Dots)];
    private bool _paperLines;

    private void PaperOptions(UIElement near)
    {
        if (Canvas.Page is not { } page) return;
        ShowOptions(near, [Head("This page", true), .. PaperParts(() => [page.Paper], f => Canvas.SetPaper(f(page.Paper)), () => PaperOptions(near)),
            TextButtonOf("Use all this for new pages", () => { Settings.NewPagePaper = page.Paper; SaveList(); Options.IsOpen = false; Say("New pages will look like this one."); })]);
    }

    /// <summary>What can be chosen about paper. Where the pages differ nothing is marked, and choosing something changes only that on all of them.</summary>
    private List<UIElement> PaperParts(Func<IReadOnlyList<Paper>> now, Action<Func<Paper, Paper>> set, Action again)
    {
        var all = now(); var first = all[0]; bool Same<T>(Func<Paper, T> f) => all.Select(f).Distinct().Count() == 1;
        var ruled = all.Where(p => p.Kind != PaperKind.Blank).ToList(); var kind = ruled.Count == 0 ? PaperKind.Blank : ruled.Select(p => p.Kind).Distinct().Count() == 1 ? ruled[0].Kind : PaperKind.Lined;
        var colors = new ContentControl { Focusable = false, Margin = new Thickness(0, 8, 0, 0) };
        void ShowColors()
        {
            all = now(); first = all[0];
            colors.Content = _paperLines
                ? Palette([Presets.Main], Same(p => p.Line) ? first.Line ?? "" : "", c => set(p => p with { Line = c }), Settings.LastPageColors, () => set(p => p with { Line = null }))
                : Palette([Presets.Papers], Same(p => (p.Color, p.Texture)) ? first.Color : "", c => set(p => p with { Color = c, Texture = null }), Settings.LastPageColors, null, "",
                    new Skin(Same(p => p.Texture) ? first.Texture : null, 300, (c, t) => set(p => p with { Color = Below(c, t), Texture = t }), true));
        }
        ShowColors();
        var parts = new List<UIElement> { Choices(Papers, Same(p => p.Kind) ? first.Kind : (PaperKind)(-1), k => { set(p => p with { Kind = k }); again(); }) };
        if (ruled.Count > 0)
        {
            parts.Add(Head(kind switch { PaperKind.Lined => "Distance between lines", PaperKind.Grid => "Size of the squares", _ => "Distance between dots" }));
            parts.Add(Number(Presets.PaperMm, Units.Mm, "mm", "Distance", ruled[0].Spacing, [4, 5, 6, 7, 8, 10, 12], v => set(p => p with { Spacing = v }), "paper"));
        }
        parts.Add(Head("Colour of"));
        parts.Add(Choices([("The page", false), (kind switch { PaperKind.Grid => "The squares", PaperKind.Dots => "The dots", _ => "The lines" }, true)], _paperLines, v => { _paperLines = v; ShowColors(); }));
        parts.Add(colors);
        return parts;
    }

    /// <summary>A softer texture fades into white paper, or into dark paper when it is dark, so writing on it stays easy to read.</summary>
    internal static string Below(string average, Texture t) => t.Strength >= 1 ? average : Paper.Brightness(Item.ParseColor(average)) > 0.35 ? "#FFFFFF" : "#1E1F22";

    // ---- several pages ---------------------------------------------------------------------------------

    /// <summary>New papers of pages that aren't open, until they are written. Trying out colours shouldn't write every page every time.</summary>
    private readonly Dictionary<Guid, Paper> _papers = [];
    private System.Windows.Threading.DispatcherTimer? _paperTimer;

    /// <summary>Pages with what is hidden inside them, in the order of the list.</summary>
    private List<PageRef> WithHidden(IEnumerable<PageRef> chosen)
    {
        if (_section?.Pages is not { } all) return [];
        var take = chosen.SelectMany(p => p.Folded ? PageTree.Family(all, p) : [p]).ToHashSet(); return all.Where(take.Contains).ToList();
    }

    private Paper PaperOf(PageRef p) => _open.TryGetValue(p.Id, out var d) ? d.Paper : _papers.TryGetValue(p.Id, out var waiting) ? waiting : _library.PaperOf(p.Id);

    private void SetPaper(PageRef p, Paper paper)
    {
        if (p == _current && Canvas.Page != null) Canvas.SetPaper(paper);
        else if (_open.TryGetValue(p.Id, out var d)) d.SetPaper(paper);
        else { _papers[p.Id] = paper; _paperTimer ??= Timer(900, WritePapers); _paperTimer.Stop(); _paperTimer.Start(); }
    }

    private void WritePapers()
    {
        _paperTimer?.Stop(); if (_papers.Count == 0) return;
        var work = _papers.ToList(); _papers.Clear();
        _saving = _saving.ContinueWith(_ =>
        {
            foreach (var (id, paper) in work)
                try { _library.SetPaper(id, paper); }
                catch (Exception e) { Dispatcher.BeginInvoke(() => { if (!_open.ContainsKey(id) && _papers.TryAdd(id, paper)) { _paperTimer?.Stop(); _paperTimer?.Start(); } Say("Saving failed; trying again. " + e.Message); }); }
        }, TaskScheduler.Default);
    }

    /// <summary>The paper of any pages, also closed ones.</summary>
    private void PagePapers(List<PageRef> pages, FrameworkElement? row, Dictionary<PageRef, Paper>? before = null)
    {
        if (pages.Count == 0) return;
        _saving.Wait(); before ??= pages.ToDictionary(p => p, PaperOf);
        var sample = new PaperPicture(() => PaperOf(pages[0])) { Height = 74 }; var frame = new Border { Child = sample, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7), Margin = new Thickness(0, 0, 0, 12) };
        frame.SetResourceReference(Border.BorderBrushProperty, "Line");
        void Again() => PagePapers(pages, null, before);
        List<UIElement> parts = [Head(pages.Count == 1 ? Short(pages[0].Title == "" ? "Untitled page" : pages[0].Title) : $"{pages.Count} pages", true), frame,
            .. PaperParts(() => pages.Select(PaperOf).ToList(), f => { foreach (var p in pages) SetPaper(p, f(PaperOf(p))); sample.InvalidateVisual(); }, Again),
            TextButtonOf("Back to how it was", () => { foreach (var (p, paper) in before) SetPaper(p, paper); Again(); })];
        ShowBeside(row, [.. parts]);
    }

    private void DuplicatePages(List<PageRef> pages)
    {
        if (_section is not { } s) return;
        SaveNow(); WritePapers(); _saving.Wait();
        try
        {
            var copies = _library.CopyPages(s, pages); ShowSidebar(true); SelectPages(copies);
            Say(copies.Count == 1 ? "Page duplicated." : $"{copies.Count} pages duplicated.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowSidebar(true); Say("Not everything could be duplicated. " + e.Message); }
    }
}

/// <summary>A small piece of paper, for the menus.</summary>
public sealed class PaperPicture(Func<Paper> paper) : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        if (RenderSize.Width < 2 || RenderSize.Height < 2) return;
        dc.PushClip(new RectangleGeometry(new Rect(RenderSize), 6, 6));
        NoteCanvas.DrawPaper(dc, paper(), RenderSize, 20, NoteCanvas.PaperTop - 14, 1, new Vector(-20, 14 - NoteCanvas.PaperTop), VisualTreeHelper.GetDpi(this).DpiScaleX, true);
    }
}
