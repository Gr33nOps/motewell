using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Motewell;

/// <summary>Finds the colour that stands out most in the desktop picture.</summary>
public static class Wallpaper
{
    private static (string Path, DateTime Written, Color? Accent) _last;

    public static Color? Accent()
    {
        try
        {
            if (SystemLook.WallpaperPath() is not { } path || !File.Exists(path)) return null;

            var written = File.GetLastWriteTimeUtc(path);
            if (_last.Path != path || _last.Written != written) _last = (path, written, Read(path));
            return _last.Accent;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return null; // no picture, or one that cannot be decoded
        }
    }

    private static Color? Read(string path)
    {
        using var file = File.OpenRead(path);
        using var image = Bitmap.DecodeToWidth(file, 64);
        var data = new byte[image.PixelSize.Width * image.PixelSize.Height * 4];
        var pinned = GCHandle.Alloc(data, GCHandleType.Pinned);
        try { image.CopyPixels(new PixelRect(image.PixelSize), pinned.AddrOfPinnedObject(), data.Length, image.PixelSize.Width * 4); }
        finally { pinned.Free(); }
        if (image.Format == PixelFormats.Rgba8888)
        {
            for (int i = 0; i + 3 < data.Length; i += 4) (data[i], data[i + 2]) = (data[i + 2], data[i]);
        }
        return MostVivid(data);
    }

    /// <summary>Counts pixels by hue, vivid ones for more, and averages the winning hue. Null for a picture without colour.</summary>
    internal static Color? MostVivid(byte[] bgr32)
    {
        const int hues = 24;
        var sums = new double[hues, 4];
        for (int i = 0; i + 3 < bgr32.Length; i += 4)
        {
            double b = bgr32[i], g = bgr32[i + 1], r = bgr32[i + 2], max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), range = max - min;
            if (range < 24 || max < 40) continue;
            double hue = max == r ? (g - b) / range + 6 : max == g ? (b - r) / range + 2 : (r - g) / range + 4;
            double weight = range / max * (max / 255);
            int slot = (int)(hue % 6 / 6 * hues) % hues;
            sums[slot, 0] += weight;
            sums[slot, 1] += r * weight;
            sums[slot, 2] += g * weight;
            sums[slot, 3] += b * weight;
        }
        int best = 0;
        for (int i = 1; i < hues; i++) if (sums[i, 0] > sums[best, 0]) best = i;
        double total = sums[best, 0];
        return total < bgr32.Length / 4 * 0.004 ? null : Color.FromRgb((byte)Math.Round(sums[best, 1] / total), (byte)Math.Round(sums[best, 2] / total), (byte)Math.Round(sums[best, 3] / total));
    }
}
