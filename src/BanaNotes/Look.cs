using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace BanaNotes;

public enum Theme { Light, Dark, Black }
public enum Spacing { Large, Medium, Small }
public enum SidebarStyle { TwoColumns, OneColumn, Hidden }
/// <summary>What is at the top in fullscreen.</summary>
public enum FullTop { Pens, All, Nothing }

/// <summary>Colours and spacing of the window around the page. The page itself keeps its own paper colour.</summary>
public static class Look
{
    public static readonly (string name, string color)[] Accents =
    [
        ("Banana", "#FFD94D"), ("Orange", "#FFB26B"), ("Pink", "#F7A8C4"), ("Purple", "#C9B3F5"), ("Blue", "#A9CBFA"),
        ("Teal", "#93DDD6"), ("Green", "#B2DE9B"), ("Grey", "#C9CDD1"), ("Strong blue", "#2563C9"), ("Strong green", "#2B7A4B")
    ];

    private static readonly Dictionary<Theme, Dictionary<string, string>> Colors = new()
    {
        [Theme.Light] = new() { ["Chrome"] = "#F3F4F0", ["Bar"] = "#FBFBF9", ["Line"] = "#DEE1D9", ["Ink"] = "#23261F", ["Muted"] = "#62675B", ["Hover"] = "#E7E9E1", ["Press"] = "#DADDD2", ["Field"] = "#FFFFFF", ["Outline"] = "#5B6054" },
        [Theme.Dark] = new() { ["Chrome"] = "#232528", ["Bar"] = "#2C2F32", ["Line"] = "#41454A", ["Ink"] = "#ECEDEA", ["Muted"] = "#A9ADA8", ["Hover"] = "#3A3E42", ["Press"] = "#484D52", ["Field"] = "#1B1D1F", ["Outline"] = "#9DA29C" },
        [Theme.Black] = new() { ["Chrome"] = "#000000", ["Bar"] = "#0B0C0D", ["Line"] = "#2C2F31", ["Ink"] = "#EDEEEB", ["Muted"] = "#A2A6A0", ["Hover"] = "#1F2224", ["Press"] = "#2F3336", ["Field"] = "#151718", ["Outline"] = "#8E938D" }
    };

    public static Spacing Spacing { get; private set; } = Spacing.Medium;
    /// <summary>A size for the chosen spacing.</summary>
    public static double Size(double large, double medium, double small) => Spacing switch { Spacing.Large => large, Spacing.Small => small, _ => medium };
    public static string Color(Theme t, string key) => Colors[t][key];

    public static void Apply(Settings s)
    {
        var app = Application.Current; var r = app.Resources;
        var mode = s.Theme == Theme.Light ? ThemeMode.Light : ThemeMode.Dark;
        if (app.ThemeMode != mode) app.ThemeMode = mode;
        foreach (var (k, v) in Colors[s.Theme]) r[k] = NoteCanvas.Frozen(v);
        r["Accent"] = NoteCanvas.Frozen(s.Accent);
        r["OnAccent"] = NoteCanvas.Frozen(Paper.Brightness(Item.ParseColor(s.Accent)) > 0.5 ? "#23261F" : "#FFFFFF");

        Spacing = s.Spacing;
        r["Control"] = Size(46, 38, 30); r["ControlSmall"] = Size(38, 32, 26); r["Glyph"] = Size(23, 20, 17);
        r["ControlPad"] = new Thickness(Size(12, 9, 6), 0, Size(12, 9, 6), 0);
        r["PenHeight"] = Math.Round(Size(60, 52, 38) * s.PenSize); r["PenWidth"] = Math.Round(Size(40, 34, 28) * s.PenSize); r["PenScale"] = s.PenSize;
        r["PenKind"] = s.PenStyle; r["PenRim"] = s.PenRim ?? PenPicture.Usual(s.PenStyle);
        r["TabHeight"] = Size(42, 34, 30);
        r["Words"] = Size(15, 13.5, 12.5); r["WordsSmall"] = Size(13, 12, 11.5);
        r["RowPad"] = new Thickness(Size(13, 10, 8), Size(11, 7, 3), Size(13, 10, 8), Size(11, 7, 3)); r["RowGap"] = new Thickness(0, Size(2, 1, 0), 0, Size(2, 1, 0));
        r["FoldGap"] = new Thickness(-Size(13, 10, 8), -Size(11, 7, 3), 0, -Size(11, 7, 3)); r["FoldWidth"] = Size(18, 15, 13); r["FoldMark"] = new Thickness(0, Size(17, 12, 7.5), 0, 0);
        r["PanelPad"] = new Thickness(Size(22, 16, 11));
        r["BarPad"] = new Thickness(Size(12, 8, 4), 0, Size(12, 8, 4), 0);
        r["SearchGap"] = new Thickness(Size(16, 12, 7), Size(16, 12, 7), Size(16, 12, 7), Size(12, 8, 5));
        r["Divider"] = new Thickness(Size(10, 7, 4), 0, Size(10, 7, 4), 0);
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int what, ref int value, int size);
    /// <summary>Gives the title bar the colour of the toolbar. Windows 10 ignores this.</summary>
    public static void TitleBar(Window w, Theme t)
    {
        var h = new WindowInteropHelper(w).Handle; if (h == 0) return;
        var c = Item.ParseColor(Color(t, "Bar")); int v = c.R | c.G << 8 | c.B << 16;
        DwmSetWindowAttribute(h, 35, ref v, 4);
    }
}
