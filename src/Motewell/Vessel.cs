using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Motewell.Core;

namespace Motewell;

/// <summary>Blue, yellow and red: room to spare, getting full, full.</summary>
public enum Fullness { Safe, Warning, Full }

/// <summary>One bar of a <see cref="Vessel"/>. Shares are 0 to 1 of its height; what can be cleaned is part of what is used.</summary>
public readonly record struct Level(double Used, double Cleanable, string Label = "", Fullness Fullness = Fullness.Safe)
{
    /// <summary>For CPU and RAM. Drives judge by the space that is left.</summary>
    public static Fullness Of(double percent) => percent >= 90 ? Fullness.Full : percent >= 80 ? Fullness.Warning : Fullness.Safe;
}

/// <summary>
/// Shows how full something is, with whatever can be cleaned as the lighter part on top.
/// It moves only when a number changes, and draws nothing in between.
/// </summary>
public sealed class Vessel : FrameworkElement
{
    private const double Gap = 4, Seam = 2, Light = 0.45, Noticeable = 0.002;

    private sealed class Bar
    {
        public Level Target;
        public double FromUsed, FromCleanable, Used, Cleanable;
    }

    private readonly List<Bar> _bars = [];

    /// <summary>How far the bars are on their way to the latest numbers.</summary>
    private static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        "Progress", typeof(double), typeof(Vessel), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender, (d, e) => ((Vessel)d).Place((double)e.NewValue)));

    /// <summary>The strength of the lighter part, which fades in and out while it is being cleaned.</summary>
    private static readonly DependencyProperty LightProperty = DependencyProperty.Register(
        "Light", typeof(double), typeof(Vessel), new FrameworkPropertyMetadata(Light, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackProperty = Register(nameof(Track));
    public static readonly DependencyProperty FillProperty = Register(nameof(Fill));
    public static readonly DependencyProperty WarningProperty = Register(nameof(Warning));
    public static readonly DependencyProperty CriticalProperty = Register(nameof(Critical));
    public static readonly DependencyProperty LabelBrushProperty = Register(nameof(LabelBrush));

    public static readonly DependencyProperty IsSweepingProperty = DependencyProperty.Register(
        nameof(IsSweeping), typeof(bool), typeof(Vessel), new FrameworkPropertyMetadata(false, (d, _) => ((Vessel)d).Fade()));

    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
        nameof(Radius), typeof(double), typeof(Vessel), new FrameworkPropertyMetadata(7.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>A fixed style, for the samples people choose from. Otherwise the chosen one is used.</summary>
    public GaugeStyle? Sample { get; set; }
    public double Radius { get => (double)GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }

    private static DependencyProperty Register(string name) =>
        DependencyProperty.Register(name, typeof(Brush), typeof(Vessel), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush Warning { get => (Brush)GetValue(WarningProperty); set => SetValue(WarningProperty, value); }
    public Brush Critical { get => (Brush)GetValue(CriticalProperty); set => SetValue(CriticalProperty, value); }
    public Brush LabelBrush { get => (Brush)GetValue(LabelBrushProperty); set => SetValue(LabelBrushProperty, value); }
    public bool IsSweeping { get => (bool)GetValue(IsSweepingProperty); set => SetValue(IsSweepingProperty, value); }

    public Vessel()
    {
        IsVisibleChanged += (_, _) => Restyle();
        // The style and the animation setting can change while the gauge is on screen.
        Loaded += (_, _) => Theme.Changed += Restyle;
        Unloaded += (_, _) => Theme.Changed -= Restyle;
    }

    private bool Moves => Theme.Animates && IsVisible;

    private void Restyle()
    {
        if (!Moves) Arrive();
        Fade();
        InvalidateVisual();
    }

    public void Show(IReadOnlyList<Level> levels)
    {
        bool moved = levels.Count != _bars.Count;
        while (_bars.Count > levels.Count) _bars.RemoveAt(_bars.Count - 1);
        while (_bars.Count < levels.Count) _bars.Add(new Bar());
        for (int i = 0; i < levels.Count; i++)
        {
            var old = _bars[i].Target;
            moved |= Math.Abs(old.Used - levels[i].Used) > Noticeable || Math.Abs(old.Cleanable - levels[i].Cleanable) > Noticeable;
        }
        // Too small to see: keep what is shown, and any movement under way.
        for (int i = 0; i < levels.Count; i++)
        {
            var bar = _bars[i];
            bar.Target = moved ? levels[i] : levels[i] with { Used = bar.Target.Used, Cleanable = bar.Target.Cleanable };
            if (moved) (bar.FromUsed, bar.FromCleanable) = (bar.Used, bar.Cleanable);
        }
        if (moved && Moves)
        {
            var rise = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(450)) { EasingFunction = Motion.Out };
            Timeline.SetDesiredFrameRate(rise, 60); // the numbers change all the time, so a fast screen would cost a lot
            BeginAnimation(ProgressProperty, rise);
        }
        else if (moved)
        {
            Arrive();
        }
        InvalidateVisual();
    }

    private void Arrive()
    {
        BeginAnimation(ProgressProperty, null);
        Place(1);
    }

    private void Place(double progress)
    {
        foreach (var bar in _bars)
        {
            bar.Used = bar.FromUsed + (bar.Target.Used - bar.FromUsed) * progress;
            bar.Cleanable = bar.FromCleanable + (bar.Target.Cleanable - bar.FromCleanable) * progress;
        }
    }

    private void Fade()
    {
        if (!IsSweeping || !Moves)
        {
            BeginAnimation(LightProperty, null);
            return;
        }
        var fade = new DoubleAnimation(Light, 0.15, TimeSpan.FromMilliseconds(700)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
        Timeline.SetDesiredFrameRate(fade, 30);
        BeginAnimation(LightProperty, fade);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth, height = ActualHeight;
        if (width < 1 || height < 1) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height)); // clickable everywhere
        int count = Math.Max(1, _bars.Count);
        double light = (double)GetValue(LightProperty);
        var style = Sample ?? Theme.Look.Gauge;
        if (style == GaugeStyle.Rings)
        {
            DrawRings(dc, width, height, light);
            return;
        }

        double each = (width - Gap * (count - 1)) / count, radius = Math.Min(Radius, each / 2);
        for (int i = 0; i < count; i++)
        {
            var rect = new Rect(i * (each + Gap), 0, each, height);
            var bar = i < _bars.Count ? _bars[i] : null;
            if (style == GaugeStyle.Blocks)
            {
                DrawBlocks(dc, bar, rect, light);
            }
            else
            {
                dc.PushClip(new RectangleGeometry(rect, radius, radius));
                dc.DrawRectangle(Track, null, rect);
                if (bar is not null && style == GaugeStyle.Liquid) DrawLiquid(dc, bar, rect, light);
                else if (bar is not null) DrawBar(dc, bar, rect, light);
                dc.Pop();
            }
            if (bar is not null) DrawLabel(dc, bar, bar.Used * rect.Height > 24 ? FillOf(bar) : Track, new Point(rect.X + rect.Width / 2, rect.Bottom - (style == GaugeStyle.Blocks ? 12.5 : 14 + radius / 4)), 11);
        }
    }

    /// <summary>What can be cleaned as part of the whole, never so little that it cannot be seen.</summary>
    private static double LightShare(Bar bar, double length) => bar.Cleanable < 0.0005 ? 0 : Math.Min(Math.Clamp(bar.Used, 0, 1), Math.Max(7 / length, bar.Cleanable));

    private Brush FillOf(Bar bar) => bar.Target.Fullness switch { Fullness.Full => Critical, Fullness.Warning => Warning, _ => Fill };

    /// <param name="on">What the label lies on, if that is not the window itself.</param>
    private void DrawLabel(DrawingContext dc, Bar bar, Brush? on, Point center, double size)
    {
        if (bar.Target.Label.Length == 0) return;
        var family = (FontFamily)GetValue(System.Windows.Documents.TextElement.FontFamilyProperty);
        var text = new FormattedText(bar.Target.Label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(family, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), size, on is SolidColorBrush under ? Theme.On(under.Color) : LabelBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
    }

    /// <summary>Liquid with a gently curved surface, and the lighter part floating on it.</summary>
    private void DrawLiquid(DrawingContext dc, Bar bar, Rect rect, double light)
    {
        double used = Math.Clamp(bar.Used, 0, 1) * rect.Height, top = LightShare(bar, rect.Height) * rect.Height;
        if (top > 0)
        {
            dc.PushOpacity(light);
            Pour(rect.Bottom - used, rect.Bottom - used + top);
            dc.Pop();
        }
        if (used - top > 0) Pour(rect.Bottom - used + top + (top > 0 ? Seam : 0), null);

        // One soft S across the bar, on both edges of the lighter part.
        void Pour(double from, double? to)
        {
            double bend = Math.Min(5, rect.Width / 12), third = rect.Width / 3;
            var shape = new StreamGeometry();
            using (var c = shape.Open())
            {
                c.BeginFigure(new Point(rect.Left, from), true, true);
                c.BezierTo(new Point(rect.Left + third, from - bend * 2), new Point(rect.Right - third, from + bend * 2), new Point(rect.Right, from), false, false);
                c.LineTo(new Point(rect.Right, to ?? rect.Bottom + bend), false, false);
                if (to is { } y) c.BezierTo(new Point(rect.Right - third, y + bend * 2), new Point(rect.Left + third, y - bend * 2), new Point(rect.Left, y), false, false);
                else c.LineTo(new Point(rect.Left, rect.Bottom + bend), false, false);
            }
            shape.Freeze();
            dc.DrawGeometry(FillOf(bar), null, shape);
        }
    }

    /// <summary>A stack of blocks.</summary>
    private void DrawBlocks(DrawingContext dc, Bar? bar, Rect rect, double light)
    {
        const double wanted = 11, space = 3;
        int count = Math.Max(4, (int)((rect.Height + space) / (wanted + space)));
        double each = (rect.Height - space * (count - 1)) / count, radius = Math.Min(Radius * 0.5, Math.Min(each, rect.Width) / 2);
        int used = bar is null ? 0 : (int)Math.Ceiling(Math.Clamp(bar.Used, 0, 1) * count - 0.001);
        int top = bar is null || bar.Cleanable < 0.0005 ? 0 : Math.Min(used, Math.Max(1, (int)Math.Round(bar.Cleanable * count)));
        // The drive letter needs a block it fits in.
        int first = bar?.Target.Label.Length > 0 && used - top >= 2 ? 1 : 0;
        for (int i = first; i < count; i++)
        {
            var block = new Rect(rect.X, rect.Bottom - i * (each + space) - each, rect.Width, each);
            if (i == first && first > 0) block.Height += each + space;
            bool isLight = i < used && i >= used - top;
            dc.PushOpacity(isLight ? light : 1);
            dc.DrawRoundedRectangle(i >= used ? Track : FillOf(bar!), null, block, radius, radius);
            dc.Pop();
        }
    }

    /// <summary>One ring per bar, below each other, with the lighter part as the last stretch of what is used.</summary>
    private void DrawRings(DrawingContext dc, double width, double height, double light)
    {
        int count = Math.Max(1, _bars.Count);
        double cell = height / count, size = Math.Min(width, cell - (count > 1 ? 8 : 0)), thick = Math.Clamp(size * 0.15, 4, 18), radius = Math.Max(1, (size - thick) / 2);
        for (int i = 0; i < count; i++)
        {
            var center = new Point(width / 2, cell * (i + 0.5));
            dc.DrawEllipse(null, new Pen(Track, thick), center, radius, radius);
            if (i >= _bars.Count) continue;
            var bar = _bars[i];
            double used = Math.Clamp(bar.Used, 0, 1), top = LightShare(bar, 2 * Math.PI * radius), seam = top > 0 ? Seam / (2 * Math.PI * radius) : 0;
            Arc(center, radius, 0, used - top - seam, FillOf(bar), 1);
            if (top > 0) Arc(center, radius, used - top, used, FillOf(bar), light);
            DrawLabel(dc, bar, null, center, Math.Clamp(size * 0.2, 9, 15));
        }

        void Arc(Point center, double r, double from, double to, Brush brush, double opacity)
        {
            if (to - from < 0.001) return;
            dc.PushOpacity(opacity);
            if (to - from > 0.999)
            {
                dc.DrawEllipse(null, new Pen(brush, thick), center, r, r);
            }
            else
            {
                Point At(double share) => new(center.X + r * Math.Sin(share * 2 * Math.PI), center.Y - r * Math.Cos(share * 2 * Math.PI));
                var shape = new StreamGeometry();
                using (var c = shape.Open())
                {
                    c.BeginFigure(At(from), false, false);
                    c.ArcTo(At(to), new Size(r, r), 0, to - from > 0.5, SweepDirection.Clockwise, true, false);
                }
                shape.Freeze();
                dc.DrawGeometry(null, new Pen(brush, thick), shape);
            }
            dc.Pop();
        }
    }

    private void DrawBar(DrawingContext dc, Bar bar, Rect rect, double light)
    {
        double used = Math.Clamp(bar.Used, 0, 1) * rect.Height, top = LightShare(bar, rect.Height) * rect.Height;
        double solid = Math.Max(0, used - top - (top > 0 ? Seam : 0));
        dc.DrawRectangle(FillOf(bar), null, new Rect(rect.X, rect.Height - solid, rect.Width, solid));
        if (top <= 0) return;
        dc.PushOpacity(light);
        dc.DrawRectangle(FillOf(bar), null, new Rect(rect.X, rect.Height - used, rect.Width, top));
        dc.Pop();
    }
}
