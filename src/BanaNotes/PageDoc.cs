namespace BanaNotes;

/// <summary>An open page: its items plus undo history.</summary>
public sealed class PageDoc
{
    private sealed record Edit(Item[] Removed, Item[] Added);

    private readonly Dictionary<Guid, Item> _items = [];
    private readonly Stack<Edit> _undo = new(), _redo = new();

    public Guid Id { get; }
    public DateTime Created { get; }
    public string Title { get; private set; }
    public Paper Paper { get; private set; }

    /// <summary>Raised after items change on the page: (removed, added).</summary>
    public event Action<IReadOnlyList<Item>, IReadOnlyList<Item>>? ItemsChanged;
    /// <summary>Raised when there is something new to save.</summary>
    public event Action? Dirty;

    public PageDoc(PageFile file)
    {
        Id = file.Id; Created = file.Created; Title = file.Title ?? ""; Paper = (file.Paper ?? new()).Mended();
        foreach (var i in file.Items ?? []) if (i?.Mended() is { } good) _items[good.Id] = good;
    }

    public IReadOnlyCollection<Item> Items => _items.Values;
    public Item? Find(Guid id) => _items.GetValueOrDefault(id);
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public double NextZ() => _items.Count == 0 ? 1 : _items.Values.Max(i => i.Z) + 1;
    public double LowestZ() => _items.Count == 0 ? 0 : _items.Values.Min(i => i.Z);

    public void Change(IEnumerable<Item> removed, IEnumerable<Item> added)
    {
        var e = new Edit(removed.ToArray(), added.ToArray());
        if (e.Removed.Length == 0 && e.Added.Length == 0) return;
        Swap(e.Removed, e.Added);
        Record(e);
    }

    /// <summary>Changes the page without an undo step; used while erasing, before <see cref="Commit"/>.</summary>
    public void Preview(IReadOnlyList<Item> removed, IReadOnlyList<Item> added) => Swap(removed, added);

    /// <summary>Records changes already shown with <see cref="Preview"/> as one undo step.</summary>
    public void Commit(IEnumerable<Item> removed, IEnumerable<Item> added)
    {
        var e = new Edit(removed.ToArray(), added.ToArray());
        if (e.Removed.Length + e.Added.Length > 0) Record(e);
    }

    private void Record(Edit e)
    {
        _undo.Push(e); _redo.Clear(); Dirty?.Invoke();
    }

    public void Undo()
    {
        if (!_undo.TryPop(out var e)) return;
        Swap(e.Added, e.Removed); _redo.Push(e); Dirty?.Invoke();
    }

    public void Redo()
    {
        if (!_redo.TryPop(out var e)) return;
        Swap(e.Removed, e.Added); _undo.Push(e); Dirty?.Invoke();
    }

    private void Swap(IReadOnlyList<Item> removed, IReadOnlyList<Item> added)
    {
        foreach (var i in removed) _items.Remove(i.Id);
        foreach (var i in added) _items[i.Id] = i;
        ItemsChanged?.Invoke(removed, added);
    }

    public void SetTitle(string title)
    {
        if (title == Title) return;
        Title = title; Dirty?.Invoke();
    }

    public void SetPaper(Paper paper)
    {
        if (paper == Paper) return;
        Paper = paper; Dirty?.Invoke();
    }

    /// <param name="typing">Text that is being typed and isn't on the page yet, with the item it stands for.</param>
    public PageFile Snapshot((Guid Of, TextItem? Now)? typing = null) => new()
    {
        Id = Id, Title = Title, Created = Created, Paper = Paper,
        Items = (typing is not { } t ? _items.Values : _items.Values.Where(i => i.Id != t.Of).Concat(t.Now == null ? [] : [t.Now])).OrderBy(i => i.Z).ToArray()
    };
}
