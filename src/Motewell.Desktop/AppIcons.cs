using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Motewell.Core;

namespace Motewell;

/// <summary>The icons programs carry, which people recognise faster than names.</summary>
public static partial class AppIcons
{
    private const int Size = 48;
    private static readonly ConcurrentDictionary<string, Bitmap?> Known = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    /// <summary>Reads from disk the first time, so call it away from the UI thread.</summary>
    public static Bitmap? Get(string programPath) => Known.GetOrAdd(programPath, path => OperatingSystem.IsWindows() ? LoadWindows(path) : LoadLinux(path));

    private static Bitmap? LoadLinux(string path)
    {
        if (LinuxApps.Find(path) is not { } app || LinuxApps.FindIcon(app.Icon) is not { } file) return null;
        try
        {
            using var picture = File.OpenRead(file);
            return Bitmap.DecodeToWidth(picture, Size);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { return null; }
    }

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PrivateExtractIconsW(string file, int index, int width, int height, [Out] IntPtr[] icons, IntPtr ids, uint count, uint flags);

    [LibraryImport("user32.dll")]
    private static partial int DestroyIcon(IntPtr icon);

    [LibraryImport("user32.dll")]
    private static partial int GetIconInfo(IntPtr icon, out IconInfo info);

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetDC(IntPtr window);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(IntPtr window, IntPtr context);

    [LibraryImport("gdi32.dll")]
    private static partial int GetDIBits(IntPtr context, IntPtr bitmap, uint start, uint lines, [Out] byte[] pixels, ref BitmapHeader header, uint usage);

    [LibraryImport("gdi32.dll")]
    private static partial int DeleteObject(IntPtr handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo { public int IsIcon, X, Y; public IntPtr Mask, Color; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, XPerMeter, YPerMeter, Used, Important; public int Unused; }

    [SupportedOSPlatform("windows")]
    private static Bitmap? LoadWindows(string path)
    {
        var icons = new IntPtr[1];
        if (PrivateExtractIconsW(path, 0, Size, Size, icons, IntPtr.Zero, 1, 0) is 0 or uint.MaxValue || icons[0] == IntPtr.Zero) return null;
        try
        {
            if (GetIconInfo(icons[0], out var info) == 0) return null;
            var screen = GetDC(IntPtr.Zero);
            try
            {
                if (info.Color == IntPtr.Zero || Read(screen, info.Color) is not { } pixels) return null;
                bool hasAlpha = false;
                for (int i = 3; i < pixels.Length && !hasAlpha; i += 4) hasAlpha = pixels[i] != 0;
                // Old icons say what is see-through in a second picture, where white means see-through.
                if (!hasAlpha && Read(screen, info.Mask) is { } mask)
                {
                    for (int i = 0; i < pixels.Length; i += 4) pixels[i + 3] = mask[i] == 0 ? (byte)255 : (byte)0;
                }
                var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                try { return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Unpremul, pinned.AddrOfPinnedObject(), new PixelSize(Size, Size), new Vector(96, 96), Size * 4); }
                finally { pinned.Free(); }
            }
            finally
            {
                _ = ReleaseDC(IntPtr.Zero, screen);
                _ = DeleteObject(info.Color);
                _ = DeleteObject(info.Mask);
            }
        }
        finally
        {
            _ = DestroyIcon(icons[0]);
        }
    }

    [SupportedOSPlatform("windows")]
    private static byte[]? Read(IntPtr screen, IntPtr bitmap)
    {
        var pixels = new byte[Size * Size * 4];
        var header = new BitmapHeader { Size = 40, Width = Size, Height = -Size, Planes = 1, Bits = 32 }; // negative: top row first
        return GetDIBits(screen, bitmap, 0, Size, pixels, ref header, 0) == Size ? pixels : null;
    }
}
