using System.Runtime.InteropServices;

namespace Motewell.Core;

/// <summary>
/// Asks the X11 desktop which windows are open. Wayland tells no program about the windows of others, so there nobody
/// knows which app is in front.
/// </summary>
internal static partial class LinuxWindows
{
    private const string X11 = "libX11.so.6";

    [LibraryImport(X11)]
    private static partial IntPtr XOpenDisplay(IntPtr name);

    [LibraryImport(X11)]
    private static partial nint XDefaultRootWindow(IntPtr display);

    [LibraryImport(X11, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint XInternAtom(IntPtr display, string name, int onlyIfExists);

    [LibraryImport(X11)]
    private static partial int XGetWindowProperty(IntPtr display, nint window, nint property, nint offset, nint length, int delete, nint type, out nint actualType, out int format, out nint count, out nint left, out IntPtr data);

    [LibraryImport(X11)]
    private static partial int XFree(IntPtr data);

    private static readonly Lazy<IntPtr> Display = new(() =>
    {
        if (Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is { Length: > 0 } || Environment.GetEnvironmentVariable("DISPLAY") is not { Length: > 0 }) return IntPtr.Zero;
        try { return XOpenDisplay(IntPtr.Zero); }
        catch (DllNotFoundException) { return IntPtr.Zero; }
    });

    /// <summary>Process ids of the open windows, front to back, or null when that cannot be known.</summary>
    public static List<int>? Read()
    {
        if (Display.Value == IntPtr.Zero) return null;
        var windows = Property(XDefaultRootWindow(Display.Value), "_NET_CLIENT_LIST_STACKING");
        if (windows is null) return null;
        windows.Reverse();
        return windows.ConvertAll(w => Property(w, "_NET_WM_PID") is [var id, ..] ? (int)id : 0);
    }

    private static List<nint>? Property(nint window, string name)
    {
        var display = Display.Value;
        var property = XInternAtom(display, name, 1);
        if (property == 0 || XGetWindowProperty(display, window, property, 0, 4096, 0, 0, out _, out int format, out nint count, out _, out var data) != 0 || data == IntPtr.Zero) return null;
        try
        {
            if (format != 32) return null;
            var values = new List<nint>();
            for (int i = 0; i < count; i++) values.Add(Marshal.ReadIntPtr(data, i * IntPtr.Size)); // X11 hands out 32-bit values as longs
            return values;
        }
        finally { _ = XFree(data); }
    }
}
