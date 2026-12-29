using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Motewell;

/// <summary>The icons programs carry, which people recognise faster than names.</summary>
public static class AppIcons
{
    private static readonly ConcurrentDictionary<string, ImageSource?> Known = new(StringComparer.OrdinalIgnoreCase);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIconsW(string file, int index, int width, int height, [Out] IntPtr[] icons, IntPtr ids, uint count, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    /// <summary>Reads from disk the first time, so call it away from the UI thread.</summary>
    public static ImageSource? Get(string programPath) => Known.GetOrAdd(programPath, Load);

    private static ImageSource? Load(string path)
    {
        var icons = new IntPtr[1];
        if (PrivateExtractIconsW(path, 0, 48, 48, icons, IntPtr.Zero, 1, 0) is 0 or uint.MaxValue || icons[0] == IntPtr.Zero) return null;
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(icons[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is COMException or ArgumentException)
        {
            return null;
        }
        finally
        {
            DestroyIcon(icons[0]);
        }
    }
}
