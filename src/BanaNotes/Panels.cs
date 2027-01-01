using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace BanaNotes;

/// <summary>A size as a number: type it, or step through sensible sizes with minus and plus, the arrow keys or the wheel.</summary>
public sealed class NumberBox : Border
{
    private readonly double[] _steps;
    private readonly double _min, _max;
    private readonly TextBox _text;
    private double _value;
    private bool _showing;

    public event Action<double>? Changed;
    /// <summary>Enter or Escape was pressed.</summary>
    public event Action? Done;
    public bool IsEditing => _text.IsKeyboardFocused;

    public NumberBox(double[] steps, double min, double max, string unit, string name, bool compact = false)
    {
        _steps = steps; _min = min; _max = max;
        Height = Look.Size(40, 34, 28); CornerRadius = new CornerRadius(8); BorderThickness = new Thickness(1); SetResourceReference(BackgroundProperty, "Field");
        SetResourceReference(BorderBrushProperty, "Line");
        _text = new TextBox { TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, MinWidth = compact ? 26 : 44, MaxLength = 6, FontSize = Look.Size(15.5, 14, 13) };
        _text.SetResourceReference(StyleProperty, "CanvasTextBox");
        AutomationProperties.SetName(_text, name);
        var label = new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0), FontSize = 12 };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        RepeatButton Button(string icon, int by, string tip)
        {
            var b = new RepeatButton { Delay = 400, Interval = 90, Focusable = false, Width = compact ? 28 : 38, ToolTip = tip, Content = Icons.Get(icon) };
            b.SetResourceReference(StyleProperty, "StepButton");
            AutomationProperties.SetName(b, tip);
            b.Click += (_, _) => Step(by);
            return b;
        }
        var middle = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Background = Brushes.Transparent, Children = { _text, label } };
        var less = Button("minus", -1, "Smaller"); var more = Button("plus", 1, "Larger");
        DockPanel.SetDock(less, Dock.Left); DockPanel.SetDock(more, Dock.Right);
        Child = new DockPanel { Children = { less, more, middle } };

        _text.TextChanged += (_, _) => { if (!_showing && Parse() is { } v && v >= _min && v <= _max) Set(v, false); };
        _text.GotKeyboardFocus += (_, _) => _text.Dispatcher.BeginInvoke(_text.SelectAll);
        _text.LostKeyboardFocus += (_, _) => Finish();
        _text.PreviewKeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Up: Step(1); break;
                case Key.Down: Step(-1); break;
                case Key.Enter: Finish(); _text.SelectAll(); Done?.Invoke(); break;
                case Key.Escape: Show(_value); Done?.Invoke(); break;
                default: return;
            }
            e.Handled = true;
        };
        PreviewMouseWheel += (_, e) => { Step(Math.Sign(e.Delta)); e.Handled = true; };
    }

    public double Value => _value;

    /// <summary>Shows a value without reporting a change.</summary>
    public void Show(double v)
    {
        _value = v; _showing = true;
        _text.Text = v.ToString(v < 10 ? "0.##" : "0.#", CultureInfo.CurrentCulture); _showing = false;
    }

    // Comma and point both work as the decimal sign.
    private double? Parse() => double.TryParse(_text.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v) ? v : null;

    private void Finish() { if (Parse() is { } v && v != _value && Math.Abs(v - _value) > 0.051) Set(Math.Clamp(v, _min, _max), true); else Show(_value); }

    private void Set(double v, bool show)
    {
        bool changed = Math.Abs(v - _value) > 1e-6;
        _value = v; if (show) Show(v);
        if (changed) Changed?.Invoke(v);
    }

    private void Step(int by)
    {
        const double near = 0.026;
        double next = by > 0 ? _steps.FirstOrDefault(s => s > _value + near, _max) : _steps.LastOrDefault(s => s < _value - near, _min);
        Set(Math.Clamp(next, _min, _max), true);
    }
}

/// <summary>Sizes and ready-made colours.</summary>
public static class Presets
{
    public static readonly double[] PenMm = [0.1, 0.2, 0.3, 0.4, 0.5, 0.6, 0.7, 0.8, 0.9, 1, 1.2, 1.4, 1.6, 1.8, 2, 2.5, 3, 3.5, 4, 5, 6, 8, 10];
    public static readonly double[] BroadMm = [1, 1.5, 2, 2.5, 3, 3.5, 4, 4.5, 5, 6, 7, 8, 9, 10, 12, 14, 16, 18, 20];
    public static readonly double[] TextPt = [6, 7, 8, 9, 10, 11, 12, 13, 14, 16, 18, 20, 22, 24, 28, 32, 36, 42, 48, 60, 72, 96];
    public static readonly double[] PaperMm = [2, 2.5, 3, 3.5, 4, 4.5, 5, 5.5, 6, 6.5, 7, 7.5, 8, 8.5, 9, 9.5, 10, 11, 12, 14, 15, 16, 18, 20, 25, 30, 40, 50];

    /// <summary>Widths of the pattern of a texture.</summary>
    public static readonly double[] TextureMm = [2, 3, 4, 5, 6, 7, 8, 10, 12, 15, 20, 25, 30, 35, 40, 50, 60, 70, 80, 100, 120, 150, 200, 250, 300, 400];

    public const int Columns = 10;
    private static readonly string[] Hues = ["Grey", "Brown", "Red", "Orange", "Yellow", "Green", "Cyan", "Blue", "Purple", "Pink"];
    private static readonly string[] Shades = ["very dark", "dark", "medium", "light", "lighter", "very light"];

    /// <summary>Ten hues in six shades, dark to light.</summary>
    public static readonly string[] Main =
    [
        "#1B1B1B", "#3E2515", "#7D1414", "#8A3B00", "#7A5B00", "#14512A", "#0B4F55", "#12326B", "#43196B", "#7A1247",
        "#5F6368", "#7A4B2A", "#D0342C", "#E8710A", "#C99700", "#2E7D46", "#0F8B8D", "#1F5FBF", "#8E3FB0", "#D6338A",
        "#8E9298", "#A06A3F", "#E5635C", "#F39140", "#FFC400", "#6BBF3A", "#2AA3D9", "#4C86E0", "#A968C6", "#E667A9",
        "#B9BCC1", "#C49A6C", "#EF918B", "#F8B27A", "#FFD84D", "#94D272", "#74C7EA", "#84AEEE", "#C597DA", "#F098C6",
        "#DFE1E4", "#DFC4A2", "#F7C0BC", "#FCD3B0", "#FFE994", "#BFE6A8", "#B0E1F5", "#B9D1F6", "#DFC5EB", "#F8C7E0",
        "#FFFFFF", "#F5EBDD", "#FDE8E6", "#FEEEDF", "#FFF8DC", "#E9F7E1", "#E4F5FC", "#E6EFFD", "#F4EAF8", "#FDEAF4"
    ];
    public static readonly string[] Bright = ["#FFD400", "#FFF04D", "#B8F04A", "#7BE07B", "#5CE0D8", "#6FD3FF", "#C9A6FF", "#FF9AD5", "#FF8A8A", "#FFB04D"];
    public static readonly string[] Papers =
    [
        "#FFFFFF", "#FDFBF4", "#FBF6E6", "#FFF9D6", "#F6EFE0", "#F3F4F6", "#EAF6EC", "#E8F2FC", "#F2ECFA", "#FCEBF0",
        "#E9DFC9", "#FFF0A8", "#DDE2E6", "#CFE8D3", "#CBE0F5", "#DCCFF0", "#F6CFDA", "#FAD9BF", "#C9D3C0", "#BFC7D1",
        "#4A4E57", "#33363B", "#1E1F22", "#000000", "#26313A", "#1B2A41", "#1F3A2E", "#3A2E25", "#3B2B45", "#4A2630"
    ];

    public static string Name(string c)
    {
        int i = Array.IndexOf(Main, c);
        return c switch { "#1B1B1B" => "Black", "#FFFFFF" => "White", "#000000" => "Pure black", _ => i < 0 ? "Colour" : $"{Hues[i % Columns]}, {Shades[i / Columns]}" };
    }
}
