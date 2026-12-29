using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Motewell;

/// <summary>One movement at a time from 0 to 1. It draws nothing once it has arrived.</summary>
public sealed class Tween(Visual owner)
{
    private int _run;

    public bool IsRunning { get; private set; }

    /// <param name="frame">Shortest time between two steps. Numbers change all the time, so a fast screen would cost a lot.</param>
    public void Start(TimeSpan time, Action<double> step, bool forever = false, double frame = 14)
    {
        int run = ++_run;
        if (TopLevel.GetTopLevel(owner) is not { } top || !Skin.Animates || time <= TimeSpan.Zero)
        {
            IsRunning = false;
            step(1);
            return;
        }
        IsRunning = true;
        TimeSpan? start = null;
        TimeSpan last = default;
        step(0);
        top.RequestAnimationFrame(Next);

        void Next(TimeSpan now)
        {
            if (run != _run) return;
            start ??= now;
            double progress = (now - start.Value) / time;
            if (progress >= 1 && !forever)
            {
                IsRunning = false;
                step(1);
                return;
            }
            if ((now - last).TotalMilliseconds >= frame)
            {
                last = now;
                step(forever ? progress % 1 : progress);
            }
            top.RequestAnimationFrame(Next);
        }
    }

    public void Stop()
    {
        _run++;
        IsRunning = false;
    }
}

/// <summary>The few movements the app uses. All of them jump straight to the end when animations are off.</summary>
public static class Motion
{
    private static readonly AttachedProperty<Tween?> TweenProperty = AvaloniaProperty.RegisterAttached<Control, Tween?>("Tween", typeof(Motion));

    private static Tween Of(Control element)
    {
        if (element.GetValue(TweenProperty) is not { } tween) element.SetValue(TweenProperty, tween = new Tween(element));
        return tween;
    }

    public static double Out(double t) => 1 - Math.Pow(1 - t, 3);

    /// <summary>Swaps pages: the new one fades in while settling into place, from the right going in and from the left coming back.</summary>
    public static void Swap(Control from, Control to, bool forward)
    {
        from.IsVisible = false;
        to.IsVisible = true;
        var shift = new TranslateTransform();
        to.RenderTransform = shift;
        Of(to).Start(TimeSpan.FromMilliseconds(180), t =>
        {
            to.Opacity = t;
            shift.X = (forward ? 16 : -16) * (1 - Out(t));
        });
    }

    /// <summary>Brings a message up from the bottom edge, or takes it away again.</summary>
    public static void Rise(Control element, bool show)
    {
        if (element.RenderTransform is not TranslateTransform shift) element.RenderTransform = shift = new TranslateTransform(0, 12);
        element.IsHitTestVisible = show;
        double opacity = element.Opacity, y = shift.Y;
        Of(element).Start(TimeSpan.FromMilliseconds(show ? 220 : 160), t =>
        {
            element.Opacity = opacity + ((show ? 1 : 0) - opacity) * t;
            shift.Y = y + ((show ? 0 : 12) - y) * Out(t);
        });
    }

    public static void Fade(Control element, double to)
    {
        double from = element.Opacity;
        Of(element).Start(TimeSpan.FromMilliseconds(160), t => element.Opacity = from + (to - from) * t);
    }

    public static void Spin(Control element, bool on)
    {
        var turn = new RotateTransform();
        element.RenderTransform = turn;
        if (on && Skin.Animates) Of(element).Start(TimeSpan.FromSeconds(0.9), t => turn.Angle = 360 * t, forever: true);
        else Of(element).Stop();
    }
}
