using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Motewell;

/// <summary>The few movements the app uses. All of them jump straight to the end when Windows animations are off.</summary>
public static class Motion
{
    internal static readonly IEasingFunction Out = new CubicEase { EasingMode = EasingMode.EaseOut };

    /// <summary>Swaps pages: the new one fades in while settling into place, from the right going in and from the left coming back.</summary>
    public static void Swap(FrameworkElement from, FrameworkElement to, bool forward)
    {
        from.Visibility = Visibility.Collapsed;
        to.Visibility = Visibility.Visible;
        if (!Theme.Animates)
        {
            to.RenderTransform = Transform.Identity;
            return;
        }
        var shift = new TranslateTransform();
        to.RenderTransform = shift;
        var time = TimeSpan.FromMilliseconds(180);
        to.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, time) { FillBehavior = FillBehavior.Stop });
        shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(forward ? 16 : -16, 0, time) { EasingFunction = Out });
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
