using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Motewell;

/// <summary>A window without the system's title bar. The empty part of its top edge moves it.</summary>
public abstract class ChromeWindow : Window
{
    private const double CaptionHeight = 42, Edge = 6;

    protected ChromeWindow()
    {
        // On Linux "BorderOnly" would come with a shadow, which is a black band on desktops without transparency.
        WindowDecorations = OperatingSystem.IsLinux() ? WindowDecorations.None : WindowDecorations.BorderOnly;
        // Without this Windows 10 keeps a white strip along the top.
        ExtendClientAreaToDecorationsHint = OperatingSystem.IsWindows();
        // Windows still offers its own edges for resizing. Linux desktops do not without a title bar.
        if (!OperatingSystem.IsLinux()) return;
        AddHandler(PointerMovedEvent, (_, e) => Cursor = EdgeAt(e) is { } edge ? new Cursor(CursorOf(edge)) : null, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (EdgeAt(e) is not { } edge || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            BeginResizeDrag(edge, e);
        }, RoutingStrategies.Tunnel);
    }

    protected override Type StyleKeyOverride => typeof(ChromeWindow);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Handled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.GetPosition(this).Y > CaptionHeight * Skin.Look.Scale) return;
        if (e.ClickCount == 2 && CanResize) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        else BeginMoveDrag(e);
    }

    private WindowEdge? EdgeAt(PointerEventArgs e)
    {
        if (!CanResize || WindowState != WindowState.Normal) return null;
        var at = e.GetPosition(this);
        return Find(at, Bounds.Size);
    }

    internal static WindowEdge? Find(Point at, Size size)
    {
        bool left = at.X < Edge, right = at.X >= size.Width - Edge, top = at.Y < Edge, bottom = at.Y >= size.Height - Edge;
        return (left, right, top, bottom) switch
        {
            (true, _, true, _) => WindowEdge.NorthWest,
            (true, _, _, true) => WindowEdge.SouthWest,
            (_, true, true, _) => WindowEdge.NorthEast,
            (_, true, _, true) => WindowEdge.SouthEast,
            (true, _, _, _) => WindowEdge.West,
            (_, true, _, _) => WindowEdge.East,
            (_, _, true, _) => WindowEdge.North,
            (_, _, _, true) => WindowEdge.South,
            _ => null
        };
    }

    private static StandardCursorType CursorOf(WindowEdge edge) => edge switch
    {
        WindowEdge.NorthWest => StandardCursorType.TopLeftCorner,
        WindowEdge.NorthEast => StandardCursorType.TopRightCorner,
        WindowEdge.SouthWest => StandardCursorType.BottomLeftCorner,
        WindowEdge.SouthEast => StandardCursorType.BottomRightCorner,
        WindowEdge.West => StandardCursorType.LeftSide,
        WindowEdge.East => StandardCursorType.RightSide,
        WindowEdge.North => StandardCursorType.TopSide,
        _ => StandardCursorType.BottomSide
    };
}
