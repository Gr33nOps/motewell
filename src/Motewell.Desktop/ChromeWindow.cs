using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using System.Runtime.InteropServices;

namespace Motewell;

/// <summary>A window without the system's title bar. The empty part of its top edge moves it.</summary>
public abstract partial class ChromeWindow : Window
{
    private const double CaptionHeight = 42, Edge = 6;

    protected ChromeWindow()
    {
        // Nothing of the system's own frame: Windows 10 draws a white line along its top, and its corners cannot be changed.
        WindowDecorations = WindowDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        if (OperatingSystem.IsWindows()) KeepSnapping();
        // A window is never attached to anything, so the events for that do not come.
        Opened += (_, _) => { Skin.Changed += Round; Round(); };
        Closed += (_, _) => Skin.Changed -= Round;
        AddHandler(PointerMovedEvent, (_, e) => Cursor = EdgeAt(e) is { } edge ? new Cursor(CursorOf(edge)) : null, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (EdgeAt(e) is not { } edge || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            BeginResizeDrag(edge, e);
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>Windows only lines up windows with the edges of the screen when they have a frame, so this one has one that takes no room and is not drawn.</summary>
    private void KeepSnapping()
    {
        const uint thickFrame = 0x00040000;
        const uint calculateSize = 0x0083, paintFrame = 0x0085, activateFrame = 0x0086;
        const int renderingPolicy = 2, disabled = 1;
        Win32Properties.SetWindowCornerPreference(this, Win32Properties.WindowCornerPreference.DoNotRound);
        Win32Properties.AddWindowStylesCallback(this, (style, extended) => (CanResize ? style | thickFrame : style, extended));
        Win32Properties.AddWndProcHookCallback(this, (IntPtr window, uint message, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (message is not (calculateSize or paintFrame or activateFrame) || message == calculateSize && WindowState == WindowState.Maximized) return IntPtr.Zero;
            handled = true;
            return message == activateFrame ? 1 : IntPtr.Zero;
        });
        Opened += (_, _) =>
        {
            int value = disabled;
            if (TryGetPlatformHandle() is { } handle) _ = DwmSetWindowAttribute(handle.Handle, renderingPolicy, ref value, sizeof(int));
        };
    }

    protected void SetSize(double width, double height)
    {
        // Avalonia would add room for the frame, which here takes none, and the window would grow with every change.
        if (OperatingSystem.IsWindows() && IsVisible && TryGetPlatformHandle() is { HandleDescriptor: "HWND" } handle)
        {
            const uint noMove = 2, noOrder = 4, noActivate = 16;
            SetWindowPos(handle.Handle, 0, 0, 0, (int)Math.Round(width * RenderScaling), (int)Math.Round(height * RenderScaling), noMove | noOrder | noActivate);
        }
        else
        {
            (Width, Height) = (width, height);
        }
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    public static readonly StyledProperty<CornerRadius> RoundingProperty = AvaloniaProperty.Register<ChromeWindow, CornerRadius>(nameof(Rounding));

    public CornerRadius Rounding { get => GetValue(RoundingProperty); private set => SetValue(RoundingProperty, value); }

    /// <summary>Square where the corners would come out black, and where they meet those of the screen.</summary>
    private void Round() => Rounding = new CornerRadius(WindowState == WindowState.Normal && ActualTransparencyLevel == WindowTransparencyLevel.Transparent ? Skin.Look.WindowCorners : 0);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty || change.Property == ActualTransparencyLevelProperty) Round();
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
