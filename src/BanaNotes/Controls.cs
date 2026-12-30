using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace BanaNotes;

/// <summary>A toolbar button with an icon, a label, or both. The tooltip doubles as its name for screen readers.</summary>
public class IconButton : Button
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(string), typeof(IconButton),
        new PropertyMetadata(null, (d, e) => ((IconButton)d).Shape = e.NewValue is string k ? Icons.Get(k) : null));
    public static readonly DependencyProperty ShapeProperty = DependencyProperty.Register(nameof(Shape), typeof(Geometry), typeof(IconButton));
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(IconButton), new PropertyMetadata(""));
    public static readonly DependencyProperty OnProperty = DependencyProperty.Register(nameof(On), typeof(bool), typeof(IconButton));

    public string? Icon { get => (string?)GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public Geometry? Shape { get => (Geometry?)GetValue(ShapeProperty); set => SetValue(ShapeProperty, value); }
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public bool On { get => (bool)GetValue(OnProperty); set => SetValue(OnProperty, value); }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == ToolTipProperty || e.Property == LabelProperty)
            AutomationProperties.SetName(this, Label.Length > 0 ? Label : ToolTip as string ?? "");
    }
}

/// <summary>A choice shown as a picture (its content) with its name below.</summary>
public sealed class Tile : IconButton;

public class PenButtonControl : Button
{
    public static readonly DependencyProperty InkBrushProperty = DependencyProperty.Register(nameof(InkBrush), typeof(Brush), typeof(PenButtonControl));
    public static readonly DependencyProperty HighlighterProperty = DependencyProperty.Register(nameof(Highlighter), typeof(bool), typeof(PenButtonControl));
    public static readonly DependencyProperty OnProperty = DependencyProperty.Register(nameof(On), typeof(bool), typeof(PenButtonControl));
    public Brush? InkBrush { get => (Brush?)GetValue(InkBrushProperty); set => SetValue(InkBrushProperty, value); }
    public bool Highlighter { get => (bool)GetValue(HighlighterProperty); set => SetValue(HighlighterProperty, value); }
    public bool On { get => (bool)GetValue(OnProperty); set => SetValue(OnProperty, value); }
}

public static class Icons
{
    private static readonly Dictionary<string, string> Data = new()
    {
        ["sidebar"] = "M3,5 H21 V19 H3 Z M9,5 V19",
        ["undo"] = "M8,5 L4,9 L8,13 M4,9 H14 A5,5 0 0 1 14,19 H9",
        ["redo"] = "M16,5 L20,9 L16,13 M20,9 H10 A5,5 0 0 0 10,19 H15",
        ["select"] = "M6,3 L19,11 L13,12.7 L10,19 Z",
        ["lasso"] = "M12,4 C17,4 21,6.5 21,10 C21,13.5 17,16 12,16 C7,16 3,13.5 3,10 C3,6.5 7,4 12,4 M8,15.4 C5.5,17 7,20.5 10.5,19.8",
        ["text"] = "M5,7 V4 H19 V7 M12,4 V20 M9,20 H15",
        ["hand"] = "M8,13 V6.5 A1.5,1.5 0 0 1 11,6.5 V11 M11,11 V5 A1.5,1.5 0 0 1 14,5 V11 M14,11 V6 A1.5,1.5 0 0 1 17,6 V12 M17,9.5 A1.5,1.5 0 0 1 20,9.5 V15 A6,6 0 0 1 14,21 H13 C10,21 8.5,19.5 7,17 L4.5,13 A1.5,1.5 0 0 1 7,11.5 L8,13",
        ["eraser"] = "M9,20 L3.5,14.5 L13.5,4.5 L20.5,11.5 L12,20 Z M8.5,9.5 L15.5,16.5 M9,20 H20",
        ["Line"] = "M5,19 L19,5",
        ["Arrow"] = "M5,19 L19,5 M11,5 H19 V13",
        ["Rectangle"] = "M4,6 H20 V18 H4 Z",
        ["Ellipse"] = "M3,12 A9,6 0 1 1 21,12 A9,6 0 1 1 3,12 Z",
        ["space"] = "M4,12 H20 M12,9 V3 M9,6 L12,3 L15,6 M12,15 V21 M9,18 L12,21 L15,18",
        ["area"] = "M4,8 V4 H8 M16,4 H20 V7 M4,16 V20 H7 M11,11 H20 V20 H11 Z",
        ["pdf"] = "M6,3 H14 L19,8 V21 H6 Z M14,3 V8 H19 M9,13 H16 M9,17 H14",
        ["picture"] = "M3,5 H21 V19 H3 Z M3,16 L9,11 L14,16 L17,13.5 L21,17 M17,9 A1,1 0 1 1 15,9 A1,1 0 1 1 17,9",
        ["pen"] = "M4,20 L5.2,15.4 L16,4.6 A2.1,2.1 0 0 1 19.4,8 L8.6,18.8 Z M13.8,6.8 L17.2,10.2",
        ["pointer"] = "M4,4 L11,20 L13.2,13.2 L20,11 Z",
        ["paper"] = "M4,4 H20 V20 H4 Z M4,9.3 H20 M4,14.7 H20",
        ["pipette"] = "M4,20 L5,16 L13.5,7.5 L16.5,10.5 L8,19 Z M12,6 L18,12 M14.5,8.5 L18,5 A2,2 0 0 1 20.5,7.5 L16.5,10.5",
        ["palette"] = "M12,3 A9,9 0 1 0 12,21 C14,21 14,19.4 13.4,18.4 C12.6,17 13.4,15.5 15,15.5 H18 C20,15.5 21,13.8 21,12 C21,7 17,3 12,3 M7.5,11 V11.1 M10.5,7.5 V7.6 M15,7.5 V7.6 M7.8,15.2 V15.3",
        ["import"] = "M12,4 V15 M8,11 L12,15 L16,11 M5,13 V20 H19 V13",
        ["export"] = "M12,15 V4 M8,8 L12,4 L16,8 M5,13 V20 H19 V13",
        ["settings"] = "M4,7 H13 M17,7 H20 M15,5 V9 M4,17 H7 M11,17 H20 M9,15 V19",
        ["full"] = "M14,4 H20 V10 M20,4 L13.5,10.5 M10,20 H4 V14 M4,20 L10.5,13.5",
        ["unfull"] = "M20,10 H14 V4 M14,10 L20.5,3.5 M4,14 H10 V20 M10,14 L3.5,20.5",
        ["more"] = "M4.2,12 A0.8,0.8 0 1 0 5.8,12 A0.8,0.8 0 1 0 4.2,12 M11.2,12 A0.8,0.8 0 1 0 12.8,12 A0.8,0.8 0 1 0 11.2,12 M18.2,12 A0.8,0.8 0 1 0 19.8,12 A0.8,0.8 0 1 0 18.2,12",
        ["back"] = "M20,12 H4 M10,6 L4,12 L10,18",
        ["print"] = "M7,9 V3 H17 V9 M7,17 H4 V9 H20 V17 H17 M7,14 H17 V21 H7 Z",
        ["box"] = "M4,8 H20 V20 H4 Z M3,4 H21 V8 H3 Z M10,12 H14",
        ["folder"] = "M3,6 H10 L12,8.5 H21 V19 H3 Z",
        ["book"] = "M6,3 H19 V21 H6 A2,2 0 0 1 4,19 V5 A2,2 0 0 1 6,3 M8,3 V21",
        ["plus"] = "M12,5 V19 M5,12 H19",
        ["minus"] = "M5,12 H19",
        ["fit"] = "M3,12 H21 M7,8 L3,12 L7,16 M17,8 L21,12 L17,16",
        ["crop"] = "M7,2 V17 H22 M2,7 H17 V22",
        ["copy"] = "M9,9 H20 V20 H9 Z M15,9 V4 H4 V15 H9",
        ["cut"] = "M20,4 L8.5,15.5 M20,20 L8.5,8.5 M9,6 A3,3 0 1 1 3,6 A3,3 0 1 1 9,6 M9,18 A3,3 0 1 1 3,18 A3,3 0 1 1 9,18",
        ["duplicate"] = "M9,9 H20 V20 H9 Z M15,9 V4 H4 V15 H9 M14.5,11.7 V17.3 M11.7,14.5 H17.3",
        ["agent"] = "M5,8 H19 V19 H5 Z M12,8 V4 M9.5,12.5 V14.5 M14.5,12.5 V14.5 M2.5,12 V15.5 M21.5,12 V15.5 M11,4 H13",
        ["trash"] = "M4,6 H20 M9,6 V4 H15 V6 M6,6 L7,20 H17 L18,6 M10,10 V16 M14,10 V16",
        ["check"] = "M5,12.5 L10,17.5 L20,6.5",
        ["close"] = "M6,6 L18,18 M18,6 L6,18",
        ["bold"] = "M7,4 H13 A4,4 0 0 1 13,12 H7 Z M7,12 H14 A4,4 0 0 1 14,20 H7 Z",
        ["bigger"] = "M3,19 L9,5 L15,19 M5.2,14 H12.8 M19,5 V11 M16,8 H22",
        ["smaller"] = "M3,19 L9,5 L15,19 M5.2,14 H12.8 M16,8 H22",
    };
    public static Geometry Get(string key) { var g = Geometry.Parse(Data[key]); g.Freeze(); return g; }
}
