using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace BanaNotes;

/// <summary>Asks for one line of text.</summary>
internal static class Ask
{
    public static string? For(Window owner, string title, string value, string hint = "Name")
    {
        var box = new TextBox { Text = value, MinWidth = 320, MaxLength = 200, Margin = new Thickness(0, 6, 0, 18) };
        System.Windows.Automation.AutomationProperties.SetName(box, hint);
        var ok = new Button { Content = "Save", IsDefault = true, MinWidth = 84, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 84 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } };
        var w = new Window
        {
            Owner = owner, Title = title, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, FontFamily = owner.FontFamily, FontSize = owner.FontSize, Background = owner.Background,
            Content = new StackPanel { Margin = new Thickness(20, 16, 20, 18), Children = { new TextBlock { Text = hint }, box, buttons } }
        };
        w.SetResourceReference(Control.ForegroundProperty, "Ink");
        void Check() => ok.IsEnabled = box.Text.Trim().Length > 0;
        box.TextChanged += (_, _) => Check(); Check();
        ok.Click += (_, _) => w.DialogResult = true;
        w.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return w.ShowDialog() == true ? box.Text.Trim() : null;
    }
}

/// <summary>Deleted pages, sections and notebooks.</summary>
internal sealed class BinWindow : Window
{
    public BinWindow(Library library)
    {
        Title = "Bin"; Width = 560; Height = 460; WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false; FontSize = 13.5;
        SetResourceReference(BackgroundProperty, "Chrome"); SetResourceReference(ForegroundProperty, "Ink");
        var list = new ListBox { SelectionMode = SelectionMode.Extended, DisplayMemberPath = "Row", Margin = new Thickness(0, 0, 0, 12) };
        list.SetResourceReference(StyleProperty, "RowList");
        var empty = new TextBlock { Text = "The bin is empty.", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var restore = new Button { Content = "Restore", Margin = new Thickness(0, 0, 8, 0) };
        var delete = new Button { Content = "Delete forever…", Margin = new Thickness(0, 0, 8, 0) };
        var clear = new Button { Content = "Empty bin…" };
        void Fill()
        {
            list.ItemsSource = library.Data.Bin.Select(b => new { Entry = b, Row = $"{b.Kind}: {b.Name}   ·   deleted {b.Deleted:d MMM yyyy}{(b.ParentName == "" ? "" : "   ·   from " + b.ParentName)}" }).ToList();
            empty.Visibility = library.Data.Bin.Count == 0 ? Visibility.Visible : Visibility.Collapsed; clear.IsEnabled = library.Data.Bin.Count > 0;
            restore.IsEnabled = delete.IsEnabled = false;
        }
        List<BinEntry> Chosen() => list.SelectedItems.Cast<dynamic>().Select(d => (BinEntry)d.Entry).ToList();
        bool Sure(string q) => MessageBox.Show(this, q + " This can't be undone.", "Bin", MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;
        list.SelectionChanged += (_, _) => restore.IsEnabled = delete.IsEnabled = list.SelectedItems.Count > 0;
        restore.Click += (_, _) => { foreach (var b in Chosen()) library.Restore(b); Fill(); };
        delete.Click += (_, _) => { var c = Chosen(); if (Sure(c.Count == 1 ? $"Delete “{c[0].Name}” forever?" : $"Delete these {c.Count} things forever?")) library.DeleteForever(c); Fill(); };
        clear.Click += (_, _) => { if (Sure("Delete everything in the bin forever?")) library.DeleteForever(library.Data.Bin); Fill(); };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { restore, delete, clear } };
        DockPanel.SetDock(buttons, Dock.Bottom);
        var body = new Grid { Children = { list, empty } };
        Content = new DockPanel { Margin = new Thickness(18), Children = { buttons, body } };
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; Close(); } };
        Fill();
    }
}
