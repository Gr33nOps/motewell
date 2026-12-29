using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Motewell;

/// <summary>The few movements the app uses. All of them jump straight to the end when Windows animations are off.</summary>
public static class Motion
{
    private static readonly IEasingFunction Out = new CubicEase { EasingMode = EasingMode.EaseOut };

    /// <summary>Pages lie side by side: a detail page comes in from the right while the one before it moves back a little.</summary>
    public static void Slide(FrameworkElement from, FrameworkElement to, bool forward)
    {
        double width = Math.Max(from.ActualWidth, 1);
        var (front, back) = forward ? (to, from) : (from, to);
        System.Windows.Controls.Panel.SetZIndex(front, 1);
        System.Windows.Controls.Panel.SetZIndex(back, 0);
        to.Visibility = Visibility.Visible;
        from.IsHitTestVisible = false;
        to.IsHitTestVisible = true;
        Move(front, forward ? width : 0, forward ? 0 : width, () =>
        {
            if (!from.IsHitTestVisible) from.Visibility = Visibility.Collapsed;
        });
        Move(back, forward ? 0 : -width / 4, forward ? -width / 4 : 0, null);
    }

    private static void Move(FrameworkElement element, double start, double end, Action? done)
    {
        var shift = new TranslateTransform(end, 0);
        element.RenderTransform = shift;
        if (!Theme.Animates)
        {
            done?.Invoke();
            return;
        }
        var animation = new DoubleAnimation(start, end, TimeSpan.FromMilliseconds(260)) { EasingFunction = Out };
        if (done is not null) animation.Completed += (_, _) => done();
        shift.BeginAnimation(TranslateTransform.XProperty, animation);
    }

    /// <summary>Brings a message up from the bottom edge, or takes it away again.</summary>
    public static void Rise(FrameworkElement element, bool show)
    {
        if (element.RenderTransform is not TranslateTransform shift || shift.IsFrozen) element.RenderTransform = shift = new TranslateTransform(0, 12);
        element.IsHitTestVisible = show;
        var time = Theme.Animates ? TimeSpan.FromMilliseconds(show ? 220 : 160) : TimeSpan.Zero;
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(show ? 1 : 0, time));
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(show ? 0 : 12, time) { EasingFunction = Out });
    }
}
