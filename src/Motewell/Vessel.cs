using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Motewell.Core;

namespace Motewell;

/// <summary>One bar of a <see cref="Vessel"/>. Shares are 0 to 1 of its height; the dust is part of what is used.</summary>
public readonly record struct Level(double Used, double Dust, string Label = "", bool IsCritical = false);

/// <summary>
/// Shows how full something is, with whatever can be cleaned lying on top as dust.
/// Dust falls in when it is found and is blown off while it is being cleaned.
/// </summary>
public sealed class Vessel : FrameworkElement
{
    private const double Gap = 4, FallSeconds = 0.7;
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    private sealed class Bar
    {
        public Level Target;
        public double Used, Dust;
        public double FellAt = double.NegativeInfinity;
    }

    private readonly List<Bar> _bars = [];
    private double _last;
    private bool _running;

    public static readonly DependencyProperty TrackProperty = Register(nameof(Track));
    public static readonly DependencyProperty FillProperty = Register(nameof(Fill));
    public static readonly DependencyProperty CriticalProperty = Register(nameof(Critical));
    public static readonly DependencyProperty DustProperty = Register(nameof(Dust));
    public static readonly DependencyProperty LabelBrushProperty = Register(nameof(LabelBrush));

    public static readonly DependencyProperty IsSweepingProperty = DependencyProperty.Register(
        nameof(IsSweeping), typeof(bool), typeof(Vessel), new FrameworkPropertyMetadata(false, (d, _) => ((Vessel)d).Run()));

    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
        nameof(Radius), typeof(double), typeof(Vessel), new FrameworkPropertyMetadata(7.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>A fixed style, for the samples people choose from. Otherwise the chosen one is used.</summary>
    public GaugeStyle? Sample { get; set; }
    public double Radius { get => (double)GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }

    private static DependencyProperty Register(string name) =>
        DependencyProperty.Register(name, typeof(Brush), typeof(Vessel), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush Critical { get => (Brush)GetValue(CriticalProperty); set => SetValue(CriticalProperty, value); }
    public Brush Dust { get => (Brush)GetValue(DustProperty); set => SetValue(DustProperty, value); }
    public Brush LabelBrush { get => (Brush)GetValue(LabelBrushProperty); set => SetValue(LabelBrushProperty, value); }
    public bool IsSweeping { get => (bool)GetValue(IsSweepingProperty); set => SetValue(IsSweepingProperty, value); }

    public Vessel()
    {
        IsVisibleChanged += (_, _) => Run();
        // The style and the animation setting can change while the gauge is on screen.
        Loaded += (_, _) => Theme.Changed += Restyle;
        Unloaded += (_, _) =>
        {
            Theme.Changed -= Restyle;
            Stop();
        };
    }

    private void Restyle()
    {
        Run();
        InvalidateVisual();
    }

    public void Show(IReadOnlyList<Level> levels)
    {
        while (_bars.Count > levels.Count) _bars.RemoveAt(_bars.Count - 1);
        while (_bars.Count < levels.Count) _bars.Add(new Bar());
        for (int i = 0; i < levels.Count; i++)
        {
            var bar = _bars[i];
            if (bar.Dust < 0.001 && levels[i].Dust >= 0.001 && !IsSweeping) bar.FellAt = Clock.Elapsed.TotalSeconds;
            bar.Target = levels[i];
        }
        Run();
    }

    private void Run()
    {
        if (!Theme.Animates || !IsVisible)
        {
            foreach (var bar in _bars) (bar.Used, bar.Dust, bar.FellAt) = (bar.Target.Used, bar.Target.Dust, double.NegativeInfinity);
            Stop();
            InvalidateVisual();
            return;
        }
        if (_running) return;
        _running = true;
        _last = Clock.Elapsed.TotalSeconds;
        CompositionTarget.Rendering += Step;
    }

    private void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= Step;
    }

    private void Step(object? sender, EventArgs e)
    {
        double now = Clock.Elapsed.TotalSeconds, ease = 1 - Math.Exp(-(now - _last) * 6);
        _last = now;
        bool moving = IsSweeping;
        foreach (var bar in _bars)
        {
            bar.Used += (bar.Target.Used - bar.Used) * ease;
            bar.Dust += (bar.Target.Dust - bar.Dust) * ease;
            if (Math.Abs(bar.Target.Used - bar.Used) < 0.0008 && Math.Abs(bar.Target.Dust - bar.Dust) < 0.0008) (bar.Used, bar.Dust) = (bar.Target.Used, bar.Target.Dust);
            else moving = true;
            if (now - bar.FellAt < FallSeconds * 2) moving = true;
        }
        InvalidateVisual();
        if (!moving) Stop(); // nothing runs while nothing changes
    }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth, height = ActualHeight;
        if (width < 1 || height < 1) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height)); // clickable everywhere
        int count = Math.Max(1, _bars.Count);
        double now = Clock.Elapsed.TotalSeconds;
        var style = Sample ?? Theme.Look.Gauge;
        if (style == GaugeStyle.Rings)
        {
            DrawRings(dc, width, height, now);
            return;
        }

        double each = (width - Gap * (count - 1)) / count, radius = Math.Min(Radius, each / 2);
        for (int i = 0; i < count; i++)
        {
            var rect = new Rect(i * (each + Gap), 0, each, height);
            var bar = i < _bars.Count ? _bars[i] : null;
            if (style == GaugeStyle.Blocks)
            {
                DrawBlocks(dc, bar, rect, now);
            }
            else
            {
                dc.PushClip(new RectangleGeometry(rect, radius, radius));
                dc.DrawRectangle(Track, null, rect);
                if (bar is not null && style == GaugeStyle.Liquid) DrawLiquid(dc, bar, rect, now, i);
                else if (bar is not null) DrawBar(dc, bar, rect, now, i);
                dc.Pop();
            }
            if (bar is not null) DrawLabel(dc, bar, new Point(rect.X + rect.Width / 2, rect.Bottom - (style == GaugeStyle.Blocks ? 12.5 : 14 + radius / 4)), 11);
        }
    }

    /// <summary>The dust as part of the whole, never so little that it cannot be seen.</summary>
    private static double DustShare(Bar bar, double length) => bar.Dust < 0.0005 ? 0 : Math.Min(Math.Clamp(bar.Used, 0, 1), Math.Max(7 / length, bar.Dust));

    private Brush FillOf(Bar bar) => bar.Target.IsCritical ? Critical : Fill;

    private void DrawLabel(DrawingContext dc, Bar bar, Point center, double size)
    {
        if (bar.Target.Label.Length == 0) return;
        var family = (FontFamily)GetValue(System.Windows.Documents.TextElement.FontFamilyProperty);
        var text = new FormattedText(bar.Target.Label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(family, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), size, LabelBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(text, new Point(center.X - text.Width / 2, center.Y - text.Height / 2));
    }

    /// <summary>Two layers of liquid. The surface ripples while something changes and lies calm otherwise.</summary>
    private void DrawLiquid(DrawingContext dc, Bar bar, Rect rect, double now, int index)
    {
        double used = Math.Clamp(bar.Used, 0, 1) * rect.Height, dust = DustShare(bar, rect.Height) * rect.Height;
        double stir = Math.Min(1, Math.Abs(bar.Target.Used - bar.Used) * 14 + Math.Abs(bar.Target.Dust - bar.Dust) * 14 + (IsSweeping ? 1 : 0));
        double swell = Theme.Animates ? 2.2 + 4 * stir : 2.2;
        if (dust > 0)
        {
            dc.PushOpacity(0.75);
            Wave(rect.Bottom - used, Dust, 1.7);
            dc.Pop();
        }
        if (used - dust > 0) Wave(rect.Bottom - used + dust, FillOf(bar), 0);

        void Wave(double top, Brush brush, double phase)
        {
            var shape = new StreamGeometry();
            using (var c = shape.Open())
            {
                c.BeginFigure(new Point(rect.Left, rect.Bottom), true, true);
                for (double x = 0; x <= rect.Width + 3; x += 3)
                    c.LineTo(new Point(rect.Left + x, top + swell * Math.Sin(x / 15 + phase + index * 2 + (Theme.Animates ? now * 5 : 0))), false, false);
                c.LineTo(new Point(rect.Right, rect.Bottom), false, false);
            }
            shape.Freeze();
            dc.DrawGeometry(brush, null, shape);
        }
    }

    /// <summary>A stack of blocks. While cleaning, the ones on top light up in turn.</summary>
    private void DrawBlocks(DrawingContext dc, Bar? bar, Rect rect, double now)
    {
        const double wanted = 11, space = 3;
        int count = Math.Max(4, (int)((rect.Height + space) / (wanted + space)));
        double each = (rect.Height - space * (count - 1)) / count, radius = Math.Min(Radius * 0.5, Math.Min(each, rect.Width) / 2);
        int used = bar is null ? 0 : (int)Math.Ceiling(Math.Clamp(bar.Used, 0, 1) * count - 0.001);
        int dust = bar is null || bar.Dust < 0.0005 ? 0 : Math.Min(used, Math.Max(1, (int)Math.Round(bar.Dust * count)));
        // The drive letter needs a block it fits in.
        int first = bar?.Target.Label.Length > 0 && used - dust >= 2 ? 1 : 0;
        for (int i = first; i < count; i++)
        {
            var block = new Rect(rect.X, rect.Bottom - i * (each + space) - each, rect.Width, each);
            if (i == first && first > 0) block.Height += each + space;
            bool isDust = i < used && i >= used - dust;
            dc.PushOpacity(isDust ? Blink(now, used - i) : 1);
            dc.DrawRoundedRectangle(i >= used ? Track : isDust ? Dust : FillOf(bar!), null, block, radius, radius);
            dc.Pop();
        }
    }

    private double Blink(double now, double place) => IsSweeping && Theme.Animates ? 0.25 + 0.75 * Math.Pow(0.5 + 0.5 * Math.Sin(now * 9 - place * 0.8), 2) : 1;

    /// <summary>One ring per bar, below each other, with the dust as the last stretch of what is used.</summary>
    private void DrawRings(DrawingContext dc, double width, double height, double now)
    {
        int count = Math.Max(1, _bars.Count);
        double cell = height / count, size = Math.Min(width, cell - (count > 1 ? 8 : 0)), thick = Math.Clamp(size * 0.15, 4, 18), radius = Math.Max(1, (size - thick) / 2);
        for (int i = 0; i < count; i++)
        {
            var center = new Point(width / 2, cell * (i + 0.5));
            dc.DrawEllipse(null, new Pen(Track, thick), center, radius, radius);
            if (i >= _bars.Count) continue;
            var bar = _bars[i];
            double used = Math.Clamp(bar.Used, 0, 1), dust = DustShare(bar, 2 * Math.PI * radius);
            Arc(center, radius, 0, used - dust, FillOf(bar), 1);
            if (dust > 0) Arc(center, radius, used - dust, used, Dust, Blink(now, 0));
            DrawLabel(dc, bar, center, Math.Clamp(size * 0.2, 9, 15));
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

    private void DrawBar(DrawingContext dc, Bar bar, Rect rect, double now, int index)
    {
        double used = Math.Clamp(bar.Used, 0, 1) * rect.Height;
        double dust = DustShare(bar, rect.Height) * rect.Height;
        double solid = Math.Max(0, used - dust), dustTop = rect.Height - solid - dust;
        dc.DrawRectangle(FillOf(bar), null, new Rect(rect.X, rect.Height - solid, rect.Width, solid));

        if (dust > 0)
        {
            double sinceFall = now - bar.FellAt;
            dc.PushOpacity(0.34 * Math.Clamp(sinceFall / FallSeconds, 0, 1));
            dc.DrawRectangle(Dust, null, new Rect(rect.X, dustTop, rect.Width, dust));
            dc.Pop();
            DrawSpecks(dc, rect, dustTop, dust, sinceFall, now, index);
        }
    }

    private void DrawSpecks(DrawingContext dc, Rect rect, double top, double height, double sinceFall, double now, int index)
    {
        int count = (int)Math.Clamp(rect.Width * (height + 6) / 20, 6, 420);
        for (int i = 0; i < count; i++)
        {
            // Always the same specks, so the dust lies still between frames.
            double a = Noise(i, index), b = Noise(i + 7919, index), c = Noise(i + 104729, index);
            double x = rect.X + a * rect.Width, y = top - 5 + b * (height + 5), radius = 0.7 + c * 1.3, opacity = 0.55 + 0.45 * c;

            double fall = Math.Clamp((sinceFall - c * 0.5) / FallSeconds, 0, 1);
            if (fall < 1)
            {
                y -= (1 - fall * fall) * (y + 6);
                opacity *= Math.Min(1, fall * 4);
            }
            if (IsSweeping && Theme.Animates)
            {
                // Each stroke passes from left to right and carries off what it reaches, the top layer furthest.
                double phase = (now * 1.15 - a * 0.55 - c * 0.12) % 1;
                double flight = Math.Clamp(phase / 0.6, 0, 1), lift = 1 - b * 0.55;
                x += flight * flight * 46 * lift;
                y -= Math.Sin(flight * Math.PI * 0.62) * 44 * lift;
                opacity *= 1 - flight;
            }
            if (opacity <= 0.02) continue;
            dc.PushOpacity(opacity);
            dc.DrawEllipse(Dust, null, new Point(x, y), radius, radius);
            dc.Pop();
        }
    }

    private static double Noise(int i, int seed)
    {
        double v = Math.Sin(i * 12.9898 + seed * 78.233 + 1) * 43758.5453;
        return v - Math.Floor(v);
    }
}
