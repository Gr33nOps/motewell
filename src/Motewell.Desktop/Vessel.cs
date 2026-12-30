using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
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
public sealed class Vessel : Control
{
    private const double Gap = 4, Seam = 2, Light = 0.45, Noticeable = 0.002;

    private sealed class Bar
    {
        public Level Target;
        public double FromUsed, FromCleanable, Used, Cleanable;
    }

    private readonly List<Bar> _bars = [];

    private readonly Tween _rise, _fade, _measure;
    /// <summary>Where the light is that shows a number is being worked out, and how strong. It is not there at 0.</summary>
    private double _lightAt, _glow;
    private bool _isMeasuring;
    /// <summary>The strength of the lighter part, which fades in and out while it is being cleaned.</summary>
    private double _light = Light;

    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<Vessel, IBrush?>(nameof(Track));
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<Vessel, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<IBrush?> WarningProperty = AvaloniaProperty.Register<Vessel, IBrush?>(nameof(Warning));
    public static readonly StyledProperty<IBrush?> CriticalProperty = AvaloniaProperty.Register<Vessel, IBrush?>(nameof(Critical));
    public static readonly StyledProperty<IBrush?> LabelBrushProperty = AvaloniaProperty.Register<Vessel, IBrush?>(nameof(LabelBrush));
    public static readonly StyledProperty<double> RadiusProperty = AvaloniaProperty.Register<Vessel, double>(nameof(Radius), 7);
    private bool _isSweeping;

    static Vessel() => AffectsRender<Vessel>(TrackProperty, FillProperty, WarningProperty, CriticalProperty, LabelBrushProperty, RadiusProperty);

    /// <summary>A fixed style, for the samples people choose from. Otherwise the one chosen for <see cref="Gauge"/> is used.</summary>
    public GaugeStyle? Sample { get; set; }
    /// <summary>Which of <see cref="Look.AllGauges"/> this is.</summary>
    public string Gauge { get; set; } = string.Empty;
    public double Radius { get => GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }
    public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public IBrush? Warning { get => GetValue(WarningProperty); set => SetValue(WarningProperty, value); }
    public IBrush? Critical { get => GetValue(CriticalProperty); set => SetValue(CriticalProperty, value); }
    public IBrush? LabelBrush { get => GetValue(LabelBrushProperty); set => SetValue(LabelBrushProperty, value); }

    public bool IsSweeping
    {
        get => _isSweeping;
        set
        {
            if (_isSweeping == value) return;
            _isSweeping = value;
            Fade();
        }
    }

    /// <summary>Sends a light along the gauge until the number is there. Then it fades on its way.</summary>
    public bool IsMeasuring
    {
        get => _isMeasuring;
        set
        {
            if (_isMeasuring == value) return;
            _isMeasuring = value;
            Travel();
        }
    }

    internal bool IsLit => _glow > 0;

    private void Travel()
    {
        double at = _lightAt, glow = _glow;
        if (!Moves || TopLevel.GetTopLevel(this) is null || !_isMeasuring && glow == 0)
        {
            _measure.Stop();
            _glow = 0;
            InvalidateVisual();
        }
        else if (_isMeasuring)
        {
            _measure.Start(Glide.Crossing, t =>
            {
                _lightAt = t;
                _glow = Math.Min(1, _glow + 0.08);
                InvalidateVisual();
            }, forever: true);
        }
        else
        {
            var time = TimeSpan.FromMilliseconds(400);
            _measure.Start(time, t =>
            {
                _lightAt = at + t * (time / Glide.Crossing);
                _glow = glow * (1 - t);
                InvalidateVisual();
            });
        }
    }

    public Vessel()
    {
        (_rise, _fade, _measure) = (new Tween(this), new Tween(this), new Tween(this));
        // The style and the animation setting can change while the gauge is on screen.
        AttachedToVisualTree += (_, _) => { Skin.Changed += Restyle; Restyle(); };
        DetachedFromVisualTree += (_, _) => Skin.Changed -= Restyle;
        EffectiveViewportChanged += (_, _) => { if (!IsEffectivelyVisible) Arrive(); };
    }

    private bool Moves => Skin.Animates && IsEffectivelyVisible;

    private void Restyle()
    {
        if (!Moves) Arrive();
        Fade();
        if (_isMeasuring != _measure.IsRunning || !Moves) Travel();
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
            _rise.Start(TimeSpan.FromMilliseconds(450), t =>
            {
                Place(Motion.Out(t));
                InvalidateVisual();
            });
        }
        else if (moved)
        {
            Arrive();
        }
        InvalidateVisual();
    }

    private void Arrive()
    {
        _rise.Stop();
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
            _fade.Stop();
            _light = Light;
            InvalidateVisual();
            return;
        }
        _fade.Start(TimeSpan.FromMilliseconds(1400), t =>
        {
            _light = 0.15 + (Light - 0.15) * (0.5 + 0.5 * Math.Cos(t * 2 * Math.PI));
            InvalidateVisual();
        }, forever: true, frame: 33);
    }

    public override void Render(DrawingContext dc)
    {
        double width = Bounds.Width, height = Bounds.Height;
        if (width < 1 || height < 1) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height)); // clickable everywhere
        int count = Math.Max(1, _bars.Count);
        double light = _light;
        var style = Sample ?? Skin.Look.StyleOf(Gauge);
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
                using (dc.PushClip(new RoundedRect(rect, radius)))
                {
                    dc.DrawRectangle(Track, null, rect);
                    Shine(Fill, 0.5);
                    if (bar is not null && style == GaugeStyle.Liquid) DrawLiquid(dc, bar, rect, light);
                    else if (bar is not null) DrawBar(dc, bar, rect, light);
                    if (bar is not null)
                    {
                        using (dc.PushClip(rect.WithY(height * (1 - bar.Used)))) Shine(OnFill, 0.4);
                    }

                    void Shine(IBrush? brush, double strength)
                    {
                        if (_glow <= 0) return;
                        double band = height * 0.4;
                        dc.DrawRectangle(Glide.Light(brush, strength * _glow, upright: true), null, new Rect(rect.X, height - _lightAt * (height + band), each, band));
                    }
                }
            }
            if (bar is not null) DrawLabel(dc, bar, bar.Used * rect.Height > 24 ? FillOf(bar) : Track, new Point(rect.X + rect.Width / 2, rect.Bottom - (style == GaugeStyle.Blocks ? 12.5 : 14 + radius / 4)), 11, each - 4);
        }
    }

    /// <summary>The light on what is filled, which has a strong colour of its own. The empty part takes the colour of the gauge.</summary>
    private static readonly IBrush OnFill = Brushes.White;

    /// <summary>What can be cleaned as part of the whole, never so little that it cannot be seen.</summary>
    private static double LightShare(Bar bar, double length) => bar.Cleanable < 0.0005 ? 0 : Math.Min(Math.Clamp(bar.Used, 0, 1), Math.Max(7 / length, bar.Cleanable));

    private IBrush? FillOf(Bar bar) => bar.Target.Fullness switch { Fullness.Full => Critical, Fullness.Warning => Warning, _ => Fill };

    /// <param name="on">What the label lies on, if that is not the window itself.</param>
    private void DrawLabel(DrawingContext dc, Bar bar, IBrush? on, Point center, double size, double room)
    {
        if (bar.Target.Label.Length == 0) return;
        var text = new FormattedText(bar.Target.Label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(GetValue(TextElement.FontFamilyProperty), FontStyle.Normal, FontWeight.SemiBold), size, on is ISolidColorBrush under ? Skin.On(under.Color) : LabelBrush) { MaxTextWidth = Math.Max(8, room), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        dc.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
    }

    /// <summary>Liquid with a gently curved surface, and the lighter part floating on it.</summary>
    private void DrawLiquid(DrawingContext dc, Bar bar, Rect rect, double light)
    {
        double used = Math.Clamp(bar.Used, 0, 1) * rect.Height, top = LightShare(bar, rect.Height) * rect.Height;
        if (top > 0)
        {
            using (dc.PushOpacity(light)) Pour(rect.Bottom - used, rect.Bottom - used + top);
        }
        if (used - top > 0) Pour(rect.Bottom - used + top + (top > 0 ? Seam : 0), null);

        // One soft S across the bar, on both edges of the lighter part.
        void Pour(double from, double? to)
        {
            double bend = Math.Min(5, rect.Width / 12), third = rect.Width / 3;
            var shape = new StreamGeometry();
            using (var c = shape.Open())
            {
                c.BeginFigure(new Point(rect.Left, from), true);
                c.CubicBezierTo(new Point(rect.Left + third, from - bend * 2), new Point(rect.Right - third, from + bend * 2), new Point(rect.Right, from));
                c.LineTo(new Point(rect.Right, to ?? rect.Bottom + bend));
                if (to is { } y) c.CubicBezierTo(new Point(rect.Right - third, y + bend * 2), new Point(rect.Left + third, y - bend * 2), new Point(rect.Left, y));
                else c.LineTo(new Point(rect.Left, rect.Bottom + bend));
                c.EndFigure(true);
            }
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
            if (i == first && first > 0) block = block.WithHeight(block.Height + each + space);
            bool isLight = i < used && i >= used - top;
            using (dc.PushOpacity(isLight ? light : 1)) dc.DrawRectangle(i >= used ? Track : FillOf(bar!), null, block, radius, radius);
            double glow = _glow * 0.5 * (1 - Math.Abs((i + 0.5) / count - (_lightAt * 1.4 - 0.2)) / 0.2);
            if (glow <= 0) continue;
            using (dc.PushOpacity(glow)) dc.DrawRectangle(i < used ? OnFill : Fill, null, block, radius, radius);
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
            if (i >= _bars.Count)
            {
                Shine();
                continue;
            }
            var bar = _bars[i];
            double used = Math.Clamp(bar.Used, 0, 1), top = LightShare(bar, 2 * Math.PI * radius), seam = top > 0 ? Seam / (2 * Math.PI * radius) : 0;
            Arc(center, radius, 0, used - top - seam, FillOf(bar), 1);
            if (top > 0) Arc(center, radius, used - top, used, FillOf(bar), light);
            Shine();
            DrawLabel(dc, bar, null, center, Math.Clamp(size * 0.2, 9, 15), size - thick * 2);

            // Strongest at its head, with a tail that thins out.
            void Shine()
            {
                const int steps = 24;
                const double length = 0.3;
                for (int s = 0; _glow > 0 && s < steps; s++)
                {
                    double from = _lightAt - length + length * s / steps, part = length / steps;
                    bool filled = i < _bars.Count && (from + part / 2 + 1) % 1 < _bars[i].Used;
                    Arc(center, radius, from, from + part, filled ? OnFill : Fill, (filled ? 0.55 : 0.9) * _glow * (s + 1) / steps);
                }
            }
        }

        void Arc(Point center, double r, double from, double to, IBrush? brush, double opacity)
        {
            if (to - from < 0.001) return;
            using var see = dc.PushOpacity(opacity);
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
                    c.BeginFigure(At(from), false);
                    c.ArcTo(At(to), new Size(r, r), 0, to - from > 0.5, SweepDirection.Clockwise);
                    c.EndFigure(false);
                }
                dc.DrawGeometry(null, new Pen(brush, thick), shape);
            }
        }
    }

    private void DrawBar(DrawingContext dc, Bar bar, Rect rect, double light)
    {
        double used = Math.Clamp(bar.Used, 0, 1) * rect.Height, top = LightShare(bar, rect.Height) * rect.Height;
        double solid = Math.Max(0, used - top - (top > 0 ? Seam : 0));
        dc.DrawRectangle(FillOf(bar), null, new Rect(rect.X, rect.Height - solid, rect.Width, solid));
        if (top <= 0) return;
        using (dc.PushOpacity(light)) dc.DrawRectangle(FillOf(bar), null, new Rect(rect.X, rect.Height - used, rect.Width, top));
    }
}
