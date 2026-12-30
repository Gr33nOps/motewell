using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Motewell;

/// <summary>A soft light that crosses a button for as long as the work behind it goes on.</summary>
public sealed class Glide : Control
{
    /// <summary>One crossing, here and on the gauges, so that everything at work moves at the same pace.</summary>
    internal static readonly TimeSpan Crossing = TimeSpan.FromMilliseconds(1200);

    public static readonly StyledProperty<IBrush?> BrushProperty = AvaloniaProperty.Register<Glide, IBrush?>(nameof(Brush));

    private readonly Tween _tween;
    private double _at;

    static Glide() => AffectsRender<Glide>(BrushProperty);

    public Glide()
    {
        IsHitTestVisible = false;
        _tween = new Tween(this);
        AttachedToVisualTree += (_, _) => Run();
        DetachedFromVisualTree += (_, _) => _tween.Stop();
    }

    public IBrush? Brush { get => GetValue(BrushProperty); set => SetValue(BrushProperty, value); }

    internal bool IsMoving => _tween.IsRunning;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty) Run();
    }

    private void Run()
    {
        if (!IsVisible || !Skin.Animates)
        {
            _tween.Stop();
            return;
        }
        _tween.Start(Crossing, t =>
        {
            _at = t;
            InvalidateVisual();
        }, forever: true);
    }

    public override void Render(DrawingContext context)
    {
        if (!_tween.IsRunning) return;
        double band = Math.Max(40, Bounds.Width * 0.45);
        var rect = new Rect(_at * (Bounds.Width + band) - band, 0, band, Bounds.Height);
        using (context.PushClip(new Rect(Bounds.Size))) context.DrawRectangle(Light(Brush, 0.65, upright: false), null, rect);
    }

    /// <summary>The colour at its strongest in the middle and gone at both ends.</summary>
    internal static IBrush? Light(IBrush? brush, double strength, bool upright)
    {
        if (brush is not ISolidColorBrush { Color: var color }) return null;
        var clear = Color.FromArgb(0, color.R, color.G, color.B);
        return new LinearGradientBrush
        {
            EndPoint = upright ? new RelativePoint(0, 1, RelativeUnit.Relative) : new RelativePoint(1, 0, RelativeUnit.Relative),
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            GradientStops = { new(clear, 0), new(Color.FromArgb((byte)(255 * strength), color.R, color.G, color.B), 0.5), new(clear, 1) }
        };
    }
}
