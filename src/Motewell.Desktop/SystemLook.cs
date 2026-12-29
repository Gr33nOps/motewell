using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Media;
using Microsoft.Win32;

namespace Motewell;

/// <summary>What the PC itself looks like: the parts Avalonia does not report.</summary>
internal static partial class SystemLook
{
    [LibraryImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static partial int GetParameter(uint action, uint parameter, out int value, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetSysColor")]
    private static partial uint GetColor(int index);

    private static readonly Lazy<bool> LinuxAnimates = new(() => Setting("org.gnome.desktop.interface", "enable-animations") != "false");

    public static bool Animates
    {
        get
        {
            const uint clientAreaAnimation = 0x1042;
            return OperatingSystem.IsWindows() ? GetParameter(clientAreaAnimation, 0, out int on, 0) == 0 || on != 0 : LinuxAnimates.Value;
        }
    }

    [SupportedOSPlatform("windows")]
    public static Color WindowsColor(int index)
    {
        uint v = GetColor(index);
        return Color.FromRgb((byte)v, (byte)(v >> 8), (byte)(v >> 16));
    }

    public static Color? Accent()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            // Stored as AABBGGRR.
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            return key?.GetValue("AccentColor") is int v ? Color.FromRgb((byte)v, (byte)(v >> 8), (byte)(v >> 16)) : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    public static string? WallpaperPath()
    {
        if (OperatingSystem.IsWindows())
        {
            using var desktop = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            if (desktop?.GetValue("WallPaper") is not string { Length: > 0 } path) return null;
            // Windows keeps its own copy, which is there even when the original was moved.
            return File.Exists(path) ? path : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
        }
        var plasma = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "plasma-org.kde.plasma.desktop-appletsrc");
        var picture = (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").Contains("KDE", StringComparison.OrdinalIgnoreCase) && File.Exists(plasma)
            ? File.ReadLines(plasma).LastOrDefault(l => l.StartsWith("Image=", StringComparison.Ordinal))?[6..]
            : Setting("org.gnome.desktop.background", "picture-uri");
        return picture is null ? null : picture.StartsWith("file://", StringComparison.Ordinal) ? Uri.UnescapeDataString(picture[7..]) : picture;
    }

    private static string? Setting(string schema, string key)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("gsettings", ["get", schema, key]) { RedirectStandardOutput = true, RedirectStandardError = true });
            if (process is null || !process.WaitForExit(1000)) return null;
            return process.StandardOutput.ReadToEnd().Trim().Trim('\'');
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return null; } // another desktop
    }
}
