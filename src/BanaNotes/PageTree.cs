namespace BanaNotes;

/// <summary>
/// The pages of a section are one list. A page's level says how far it is indented, and it belongs to the nearest page
/// above it with a lower level, so moving a page means moving it together with the more indented ones that follow.
/// </summary>
public static class PageTree
{
    public const int Deepest = 2;

    /// <summary>The place after a page and everything inside it.</summary>
    public static int End(IReadOnlyList<PageRef> pages, int at)
    {
        int i = at + 1;
        while (i < pages.Count && pages[i].Level > pages[at].Level) i++;
        return i;
    }

    /// <summary>A page and everything inside it.</summary>
    public static List<PageRef> Family(List<PageRef> pages, PageRef p)
    {
        int i = pages.IndexOf(p);
        return i < 0 ? [] : pages.GetRange(i, End(pages, i) - i);
    }

    /// <summary>The pages a page is inside of, nearest first.</summary>
    public static List<PageRef> Above(List<PageRef> pages, PageRef p)
    {
        var found = new List<PageRef>(); int level = p.Level;
        for (int i = pages.IndexOf(p) - 1; i >= 0 && level > 0; i--)
            if (pages[i].Level < level) { found.Add(pages[i]); level = pages[i].Level; }
        return found;
    }

    /// <summary>What the list shows: everything except what is inside closed pages.</summary>
    public static List<PageRef> Shown(IReadOnlyList<PageRef> pages)
    {
        var shown = new List<PageRef>();
        for (int i = 0; i < pages.Count; i = pages[i].Folded ? End(pages, i) : i + 1) shown.Add(pages[i]);
        return shown;
    }

    /// <summary>The chosen pages in list order, without those that come along anyway because a page around them is chosen.</summary>
    public static List<PageRef> Tops(List<PageRef> pages, ICollection<PageRef> chosen)
    {
        var tops = new List<PageRef>();
        for (int i = 0; i < pages.Count;) if (chosen.Contains(pages[i])) { tops.Add(pages[i]); i = End(pages, i); } else i++;
        return tops;
    }

    /// <summary>No page is more than one step further in than the one above it, and only pages with something inside can be closed.</summary>
    public static void Tidy(IReadOnlyList<PageRef> pages)
    {
        int last = -1;
        foreach (var p in pages) last = p.Level = Math.Clamp(p.Level, 0, Math.Min(Deepest, last + 1));
        for (int i = 0; i < pages.Count; i++) if (pages[i].Folded && End(pages, i) == i + 1) pages[i].Folded = false;
    }

    /// <summary>The level each page would get when these are moved in or out where they are. Pages inside them move along.</summary>
    public static Dictionary<PageRef, int> Shifted(List<PageRef> pages, IReadOnlyList<PageRef> tops, int by)
    {
        var now = new Dictionary<PageRef, int>();
        foreach (var t in tops)
        {
            int i = pages.IndexOf(t), above = i == 0 ? -1 : now.GetValueOrDefault(pages[i - 1], pages[i - 1].Level);
            int step = Math.Clamp(t.Level + by, 0, Math.Min(Deepest, above + 1)) - t.Level;
            foreach (var p in Family(pages, t)) now[p] = Math.Clamp(p.Level + step, 0, Deepest);
        }
        return now;
    }

    public static void Shift(List<PageRef> pages, IReadOnlyList<PageRef> tops, int by)
    {
        foreach (var (p, level) in Shifted(pages, tops, by)) p.Level = level;
        Tidy(pages);
    }

    /// <summary>Moves pages, with everything inside them, in front of the page now at that place. A negative place is the end.</summary>
    public static void Move(List<PageRef> from, IReadOnlyList<PageRef> tops, List<PageRef> to, int at, int level)
    {
        var moving = new List<PageRef>();
        foreach (var t in tops)
        {
            var family = Family(from, t); int step = level - t.Level; moving.AddRange(family);
            foreach (var p in family) p.Level = Math.Clamp(p.Level + step, 0, Deepest);
        }
        var before = at < 0 ? null : to.Skip(at).FirstOrDefault(p => !moving.Contains(p));
        from.RemoveAll(moving.Contains);
        to.InsertRange(before == null ? to.Count : to.IndexOf(before), moving);
        Tidy(from); Tidy(to);
    }
}
