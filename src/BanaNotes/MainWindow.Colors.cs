using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;

namespace BanaNotes;

/// <summary>Textures in the colour menus, and the colours of notebooks and sections.</summary>
public partial class MainWindow
{
    // ---- textures in a palette ------------------------------------------------------------------------

    /// <summary>Lets a palette offer textures too.</summary>
    /// <param name="Usual">Width of a pattern until another one is chosen, in page units. 0 where the size can't be chosen.</param>
    private sealed record Skin(Texture? First, double Usual, Action<string, Texture> Choose, bool Fades = false)
    {
        public Texture? Now { get; set; } = First;
        public Action? Show { get; set; }
    }

    private static Brush InkOf(PenPreset p) => Textures.Chip(p.Color, p.Texture, 30);

    private StackPanel TexturePart(Skin skin, Action chosen)
    {
        var body = new StackPanel();
        void Use(SavedTexture t, double? size = null)
        {
            skin.Now = new Texture { File = t.File, Size = size ?? skin.Now?.Size ?? (skin.Usual > 0 ? skin.Usual : 100), Strength = skin.Now?.Strength ?? 1 };
            skin.Choose(t.Color, skin.Now); chosen(); Show();
        }
        void Change(Func<Texture, Texture> f) { if (skin.Now is not { } t) return; skin.Now = f(t); skin.Choose(ColorFor(skin.Now.File), skin.Now); }
        string ColorFor(string file) => Settings.Textures.Find(t => t.File == file)?.Color ?? Hex(Textures.ColorOf(Textures.Chip("#808080", new Texture { File = file }), Colors.Gray));
        void Show()
        {
            body.Children.Clear(); var list = Settings.Textures.ToList();
            if (skin.Now is { } now && list.All(t => t.File != now.File)) list.Add(new SavedTexture { File = now.File, Name = "Texture", Color = ColorFor(now.File) });
            if (list.Count > 0)
            {
                body.Children.Add(Head("Textures (experimental)")); var grid = new UniformGrid { Columns = Presets.Columns / 2, Margin = new Thickness(-3, 0, -3, 0) };
                foreach (var t in list)
                {
                    var b = Cell(t.Name, t.Color); b.Tag = t; b.Background = Textures.Chip(t.Color, new Texture { File = t.File }, 56); b.BorderThickness = new Thickness(skin.Now?.File == t.File ? 2.5 : 0);
                    b.Click += (_, _) => Use(t);
                    b.ContextMenu = Menu(("Remove from this list", () => { Settings.Textures.RemoveAll(x => x.File == t.File); SaveList(); Show(); }));
                    grid.Children.Add(b);
                }
                body.Children.Add(grid);
            }
            var add = new IconButton { Icon = "picture", Label = "Add a texture…", ToolTip = "Experimental: use a picture with a pattern in place of a colour", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-8, list.Count > 0 ? 4 : 0, 0, 0), Height = Look.Size(40, 34, 28), Focusable = false };
            add.Click += (_, _) => AddTexture(t => Use(t)); body.Children.Add(add);
            if (skin.Now is { } chosenNow && skin.Usual > 0)
            {
                body.Children.Add(Head("Size of the pattern"));
                body.Children.Add(Number(Presets.TextureMm, Units.Mm, "mm", "Size of the pattern", chosenNow.Size, skin.Fades ? [20, 40, 60, 80, 100, 150, 200] : [3, 5, 10, 15, 20, 30, 50], v => Change(t => t with { Size = Math.Round(v, 2) }), skin.Fades ? "pagetexture" : "texture"));
                // The panel is already open, so this number belongs to it and not to the next one.
                if (Options.IsOpen) { _sizeChosen += _sizeNext; _sizeNext = null; }
                if (skin.Fades) { body.Children.Add(Head("How strong it is")); body.Children.Add(Choices([("Full", 1.0), ("Medium", 0.5), ("Soft", 0.25), ("Faint", 0.12)], chosenNow.Strength, v => Change(t => t with { Strength = v }))); }
            }
        }
        skin.Show = Show; Show();
        return body;
    }

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>Asks for a picture and adds it to the textures.</summary>
    private void AddTexture(Action<SavedTexture> use)
    {
        Options.IsOpen = false;
        var d = new OpenFileDialog { Title = "Choose a picture with a pattern", Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp;*.heic" };
        if (d.ShowDialog(this) == true && SaveTexture(d.FileName) is { } t) use(t);
        Options.IsOpen = true;
    }

    internal SavedTexture? SaveTexture(string file)
    {
        try
        {
            var t = Textures.Add(_library, file);
            Settings.Textures.RemoveAll(x => x.File == t.File); Settings.Textures.Insert(0, t); SaveList(); return t;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or FileFormatException or UnauthorizedAccessException or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException)
        { Say($"{Path.GetFileName(file)} can't be used as a texture."); return null; }
    }

    // ---- notebooks and sections ------------------------------------------------------------------------

    /// <summary>Shows the colour of a notebook or section again without building the list anew.</summary>
    private readonly Dictionary<object, Action> _dress = [];

    private FrameworkElement NotebookRow(Notebook n)
    {
        var row = new DockPanel { Margin = new Thickness(0, Look.Size(10, 6, 2), 0, Look.Size(3, 2, 0)), Tag = n, Background = Brushes.Transparent };
        var add = new IconButton { Icon = "plus", ToolTip = $"New section in {n.Name}", Height = Look.Size(34, 28, 24), MinWidth = Look.Size(34, 28, 24), Focusable = true };
        add.Click += (_, _) => NewSection(n); DockPanel.SetDock(add, Dock.Right); row.Children.Add(add);
        var name = new TextBlock { Text = n.Name, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = n.Name };
        // On a pattern, words need something calm behind them.
        var calm = new Border { Child = name, CornerRadius = new CornerRadius(5), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        var cover = new Border { Width = Look.Size(17, 15, 13), Height = Look.Size(22, 19, 16), CornerRadius = new CornerRadius(2, 4, 4, 2), BorderThickness = new Thickness(0.7), Margin = new Thickness(5, 0, 3, 0), Child = new Border { Width = 1.2, Background = Brushes.Black, Opacity = 0.35, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(2.5, 0, 0, 0) } };
        cover.SetResourceReference(Border.BorderBrushProperty, "Outline"); DockPanel.SetDock(cover, Dock.Left);
        var bar = new Border { CornerRadius = new CornerRadius(7), Child = new DockPanel { Children = { cover, calm } } }; row.Children.Add(bar);
        void Dress()
        {
            bool full = n.Color != null && Settings.BookStyle == BookStyle.Row, pattern = full && n.Texture != null;
            cover.Visibility = n.Color != null && !full ? Visibility.Visible : Visibility.Collapsed; if (n.Color != null) cover.Background = Textures.Chip(n.Color, n.Texture, 26);
            bar.Background = full ? Textures.Chip(n.Color!, n.Texture, 48) : null; bar.Padding = new Thickness(full ? Look.Size(8, 7, 5) : 0, Look.Size(6, 4, 2), 4, Look.Size(7, 5, 3));
            calm.Margin = new Thickness(full ? 0 : 4, 0, 0, 0); calm.Padding = pattern ? new Thickness(6, 0, 6, 1) : new Thickness();
            if (pattern) calm.SetResourceReference(Border.BackgroundProperty, "Field"); else calm.Background = null;
            if (full && !pattern) name.Foreground = NoteCanvas.Frozen(Paper.Brightness(Item.ParseColor(n.Color!)) > 0.55 ? "#23261F" : "#FFFFFF"); else name.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        }
        _dress[n] = Dress; Dress();
        row.ContextMenu = Menu(("New section…", () => NewSection(n)), ("New notebook…", NewNotebook),
            ("Rename…", () => { if (Ask.For(this, "Rename notebook", n.Name) is { } t) { n.Name = t; SaveList(); ShowSidebar(); } }), ("Colour…", () => BookColor(n)),
            ("Move up", () => Shift(_library.Data.Notebooks, n, -1)), ("Move down", () => Shift(_library.Data.Notebooks, n, 1)),
            ("Delete notebook", () => { Forget(n.Sections.SelectMany(s => s.Pages)); _library.DeleteNotebook(n); AfterDelete(n.Sections.Contains(_section!), "Notebook"); }));
        return row;
    }

    private Button SectionButton(Notebook n, Section s)
    {
        var b = new IconButton { Label = s.Name, On = s == _section && Settings.Sidebar != SidebarStyle.OneColumn, FontWeight = s == _section && Settings.Sidebar == SidebarStyle.OneColumn ? FontWeights.SemiBold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Stretch, Height = Look.Size(42, 34, 26), Tag = s, ToolTip = s.Name };
        // A coloured tab, like the dividers in a ring binder. A pattern needs more room to be seen.
        var tab = new Border { Height = Look.Size(24, 20, 16), CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Left };
        var name = new TextBlock { Text = s.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        void Dress() { tab.Width = s.Texture == null ? 5 : 14; tab.Background = Textures.Chip(s.Color, s.Texture, 26); name.Margin = new Thickness(tab.Width + 9, 0, 0, 1); }
        _dress[s] = Dress; Dress();
        var row = new Grid { Children = { tab, name } };
        b.Template = (ControlTemplate)FindResource("SectionTemplate"); b.Content = row;
        b.Click += (_, _) => { if (_section != s) OpenSection(s); };
        b.ContextMenu = Menu(("New section…", () => NewSection(n, s)), ("Rename…", () => { if (Ask.For(this, "Rename section", s.Name) is { } t) { s.Name = t; SaveList(); ShowSidebar(); } }),
            ("Colour…", () => BookColor(s)), ("Move up", () => Shift(n.Sections, s, -1)), ("Move down", () => Shift(n.Sections, s, 1)),
            ("Delete section", () => { Forget(s.Pages); _library.DeleteSection(n, s); AfterDelete(s == _section, "Section"); }));
        return b;
    }

    internal FrameworkElement? BookRow(object what) => Notebooks.Children.OfType<FrameworkElement>().FirstOrDefault(x => x.Tag == what);

    /// <summary>The colours to choose from for a notebook or a section, beside it so it can be seen changing.</summary>
    internal void BookColor(object what)
    {
        if (BookRow(what) is not { } row) return;
        var (n, s) = (what as Notebook, what as Section); string now = n != null ? n.Color ?? "" : s!.Color;
        void Set(string? color, Texture? t)
        {
            if (n != null) (n.Color, n.Texture) = (color, t); else (s!.Color, s.Texture) = (color ?? s.Color, t);
            if (_dress.TryGetValue(what, out var show)) show(); SaveList();
        }
        var parts = new List<UIElement>
        {
            Head($"Colour of {Short(n?.Name ?? s!.Name)}", true),
            Palette([Presets.Main], now, c => Set(c, null), Settings.LastBookColors, n != null ? () => Set(null, null) : null, "No colour", new Skin(n != null ? n.Texture : s!.Texture, 0, Set))
        };
        if (n != null) { parts.Add(Head("Notebooks show it as")); parts.Add(Choices([("The whole row", BookStyle.Row), ("A small book", BookStyle.Cover)], Settings.BookStyle, v => { Settings.BookStyle = v; foreach (var d in _dress.Values) d(); SaveList(); })); }
        ShowBeside(row, [.. parts]);
    }

    private Rect _beside;
    /// <summary>Shows options beside a row of the lists. The rows are made anew when something changes, so the place is remembered and not the row.</summary>
    private void ShowBeside(FrameworkElement? row, params UIElement[] content)
    {
        if (row != null) { var r = Place(row); _beside = new Rect(r.X, Math.Clamp(r.Y, 0, Math.Max(0, Browse.ActualHeight - 10)), r.Width, Math.Max(1, r.Height)); }
        // Closes first, since an open panel would keep its old place.
        if (Options.IsOpen && Options.PlacementTarget != Browse) Options.IsOpen = false;
        ShowOptions(Browse, content);
    }
}
