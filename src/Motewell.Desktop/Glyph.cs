using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Motewell;

/// <summary>A small line drawing. Windows has a font for these and Linux does not, so Motewell draws its own.</summary>
public sealed class Glyph : Control
{
    private const double Grid = 16;

    // Drawn on a grid of 16 by 16.
    private static readonly Dictionary<string, string> Shapes = new()
    {
        ["More"] = "M3,8 H3.01 M8,8 H8.01 M13,8 H13.01",
        ["Back"] = "M13.5,8 H2.8 M7.3,3.5 L2.8,8 L7.3,12.5",
        ["Close"] = "M3,3 L13,13 M13,3 L3,13",
        ["Minimize"] = "M2.5,8 H13.5",
        ["Right"] = "M5.5,3 L10.5,8 L5.5,13",
        ["Left"] = "M10.5,3 L5.5,8 L10.5,13",
        ["Palette"] = "M8,1.8 A6.2,6.2 0 1 0 8,14.2 C9.5,14.2 9.7,13 9.1,12.2 C8.4,11.2 9.1,9.9 10.4,9.9 H12 A2.2,2.2 0 0 0 14.2,7.7 C14.2,4.4 11.4,1.8 8,1.8 Z M4.7,8.4 H4.71 M6.1,5.2 H6.11 M9.8,4.9 H9.81",
        ["Folder"] = "M1.8,13 V3.2 H6.3 L8,5 H14.2 V13 Z",
        ["Download"] = "M8,2 V10.2 M4.5,6.9 L8,10.4 L11.5,6.9 M2.8,13.5 H13.2",
        ["Trash"] = "M2.5,4.3 H13.5 M6,4.3 V2.3 H10 V4.3 M4,4.3 L4.8,13.7 H11.2 L12,4.3 M6.8,7 V11 M9.2,7 V11",
        ["Open"] = "M7,3 H2.8 V13.2 H13 V9 M9.4,2.6 H13.4 V6.6 M13.2,2.8 L7.4,8.6",
        ["Shield"] = "M8,1.8 L13.3,3.7 V7.8 C13.3,11 11.2,13.2 8,14.3 C4.8,13.2 2.7,11 2.7,7.8 V3.7 Z",
        ["Lines"] = "M2.5,4 H13.5 M2.5,8 H13.5 M2.5,12 H9",
        ["Done"] = "M8,1.9 A6.1,6.1 0 1 1 7.99,1.9 Z M5.2,8.2 L7.2,10.2 L10.9,6.1",
        ["Filter"] = "M2,4 H14 M4.5,8 H11.5 M6.8,12 H9.2",
        ["Refresh"] = "M13.2,8.4 A5.3,5.3 0 1 1 11.6,4.1 M11.9,1.6 V4.6 H8.9",
        ["Check"] = "M2.8,8.6 L6.3,12 L13.2,4.6",
        ["Eye"] = "M1.5,8 C3,4.9 5.4,3.4 8,3.4 C10.6,3.4 13,4.9 14.5,8 C13,11.1 10.6,12.6 8,12.6 C5.4,12.6 3,11.1 1.5,8 Z M10.1,8 A2.1,2.1 0 1 1 10.1,7.99 Z",
        ["Warning"] = "M8,2.2 L14.3,13.3 H1.7 Z M8,6.6 V9.4 M8,11.3 H8.01",
        ["Computer"] = "M1.8,2.8 H14.2 V11 H1.8 Z M5,13.6 H11 M8,11 V13.6",
        ["Picture"] = "M1.8,2.8 H14.2 V13.2 H1.8 Z M2,11.6 L5.8,7.8 L8.6,10.6 L10.6,8.6 L14,12 M10.7,5.8 H10.71",
        ["Sun"] = "M10.8,8 A2.8,2.8 0 1 1 10.8,7.99 Z M8,1.4 V2.6 M8,13.4 V14.6 M1.4,8 H2.6 M13.4,8 H14.6 M3.3,3.3 L4.2,4.2 M11.8,11.8 L12.7,12.7 M12.7,3.3 L11.8,4.2 M4.2,11.8 L3.3,12.7",
        ["Moon"] = "M13.6,9.6 A6,6 0 1 1 6.4,2.4 A4.8,4.8 0 0 0 13.6,9.6 Z",
        ["Box"] = "M2.3,2.3 H13.7 V13.7 H2.3 Z",
        ["BoxChecked"] = "M2.3,2.3 H13.7 V13.7 H2.3 Z M4.8,8.2 L7.1,10.5 L11.3,5.8",
        ["Undo"] = "M5.6,2.6 L2.4,5.8 L5.6,9 M2.6,5.8 H9.6 A3.9,3.9 0 0 1 9.6,13.6 H6"
    };

    private static readonly Dictionary<string, Geometry> Parsed = [];

    public static readonly StyledProperty<string> KindProperty = AvaloniaProperty.Register<Glyph, string>(nameof(Kind), string.Empty);
    public static readonly StyledProperty<double> SizeProperty = AvaloniaProperty.Register<Glyph, double>(nameof(Size), 14);
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<Glyph>();

    static Glyph()
    {
        AffectsRender<Glyph>(KindProperty, SizeProperty, ForegroundProperty);
        AffectsMeasure<Glyph>(SizeProperty);
    }

    public string Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public double Size { get => GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    internal static IEnumerable<string> Kinds => Shapes.Keys;

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    public override void Render(DrawingContext context)
    {
        if (!Shapes.TryGetValue(Kind, out var data)) return;
        if (!Parsed.TryGetValue(Kind, out var shape)) Parsed[Kind] = shape = Geometry.Parse(data);
        double scale = Size / Grid, line = Kind == "More" ? 2.2 : 1.15 / scale * Math.Clamp(Size / 14, 0.9, 1.2);
        var pen = new Pen(Foreground, line, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation((Bounds.Width - Size) / 2, (Bounds.Height - Size) / 2)))
            context.DrawGeometry(null, pen, shape);
    }
}
