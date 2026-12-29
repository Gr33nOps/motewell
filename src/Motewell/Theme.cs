using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Motewell.Core;

namespace Motewell;

/// <summary>
/// The app's look. Out of the box that is Motewell's own; it can also follow the PC, or be anything the user makes of it.
/// </summary>
public static class Theme
{
    private static readonly Color OwnBlue = Rgb(0x1D6AE5), Yellow = Rgb(0xFFC22E), Red = Rgb(0xF0403F);
    private const string WindowsFont = "Segoe UI Variable Text, Segoe UI";

    public static Look Look { get; private set; } = new();
    public static event Action? Changed;

    public static bool Animates => Look.Motion switch
    {
        LookMotion.On => true,
        LookMotion.Off => false,
        _ => SystemParameters.ClientAreaAnimation
    };

    public static void Follow(Application app)
    {
        Apply(app);
        // Covers the Windows theme, the accent colour, contrast themes, animations and the wallpaper.
        SystemEvents.UserPreferenceChanged += (_, _) => app.Dispatcher.BeginInvoke(() => Apply(app));
    }

    public static void Use(Look look)
    {
        Look = look;
        Apply(Application.Current);
    }

    private static void Apply(Application app)
    {
        bool dark = Look.Mode switch
        {
            LookMode.Light => false,
            LookMode.Motewell => false,
            LookMode.Dark or LookMode.Black => true,
            _ => ReadDword(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme") == 0
        };
        // Someone who needs a contrast theme needs it here too, unless they chose otherwise.
        bool contrast = SystemParameters.HighContrast && Look.Mode is LookMode.Motewell or LookMode.Windows;
        foreach (var (key, color) in contrast ? HighContrast() : Create(dark, AccentOf(Look.Accent), Look.Tint, Look.Mode))
        {
            if (app.Resources[key] is SolidColorBrush current && current.Color == color) continue;
            app.Resources[key] = Frozen(new SolidColorBrush(color));
        }

        double corner = Look.Corners;
        Set("Corner", new CornerRadius(corner));
        Set("CornerSmall", new CornerRadius(Math.Min(9, corner * 0.6)));
        Set("CornerCheck", new CornerRadius(Math.Min(9, corner * 0.45)));
        Set("CornerFocus", corner + 2);
        Set("Radius", corner);
        Set("Font", FontOf(Look.Font));
        Set("FontDisplay", Look.Font.Length > 0 ? FontOf(Look.Font) : new FontFamily("Segoe UI Variable Display, Segoe UI"));
        if (app.Resources["Scale"] is not ScaleTransform scale || scale.ScaleX != Look.Scale) app.Resources["Scale"] = Frozen(new ScaleTransform(Look.Scale, Look.Scale));
        Changed?.Invoke();

        void Set(string key, object value)
        {
            if (!value.Equals(app.Resources[key])) app.Resources[key] = value;
        }
    }

    public static FontFamily FontOf(string name) => new(name.Length > 0 ? $"{name}, {WindowsFont}" : WindowsFont);

    public static Color AccentOf(string accent) => accent switch
    {
        Look.OwnAccent => OwnBlue,
        Look.WindowsAccent => ReadAccent(),
        Look.WallpaperAccent => Wallpaper.Accent() ?? ReadAccent(),
        _ => Look.TryParseColor(accent, out int rgb) ? Rgb(rgb) : ReadAccent()
    };

    /// <summary>Black or white, whichever reads better on the colour.</summary>
    internal static SolidColorBrush On(Color color) => Contrast(color, Colors.White) >= Contrast(color, Colors.Black) ? Brushes.White : Brushes.Black;

    private static T Frozen<T>(T value) where T : Freezable
    {
        value.Freeze();
        return value;
    }

    internal static Dictionary<string, Color> Create(bool dark, Color accent, double tint = 0.2, LookMode mode = LookMode.Windows)
    {
        bool black = mode == LookMode.Black, own = mode == LookMode.Motewell;
        // The surfaces take a trace of the accent, so they look at home next to the taskbar and title bars.
        var plain = black ? Colors.Black : own ? Rgb(0xF7FAFD) : mode == LookMode.Dark ? Rgb(0x0D1117) : dark ? Rgb(0x1A1B1D) : Rgb(0xF6F6F7);
        var text = dark ? Rgb(0xF3F3F1) : Rgb(0x1A1B1D);
        double amount = tint * (dark ? 0.22 : 0.16);
        var bg = Mix(plain, accent, amount);
        // A pale accent would turn a dark window gray, so it gets less of it.
        while (Contrast(bg, text) < 11.5 && amount > 0) bg = Mix(plain, accent, amount = Math.Max(0, amount - 0.02));
        var raised = Mix(bg, text, black ? 0.13 : 0.08);
        accent = Readable(accent, bg, text, dark ? 3.2 : 4.6);
        var critical = Readable(dark ? Rgb(0xFF6B66) : Rgb(0xC2281F), bg, text, 4.6);
        return new()
        {
            ["Bg"] = bg,
            ["Panel"] = Mix(bg, dark ? Colors.Black : Colors.White, dark ? 0.22 : 0.7),
            ["Raised"] = raised,
            ["RaisedHover"] = Mix(bg, text, black ? 0.2 : 0.14),
            ["Track"] = Mix(bg, text, black ? 0.1 : 0.055),
            // Room to spare, getting full, full. Yellow and red mean the same in every look.
            ["Fill"] = accent,
            ["FillWarning"] = Yellow,
            ["FillCritical"] = Red,
            ["Line"] = Mix(bg, text, 0.12),
            ["ControlLine"] = Readable(Mix(bg, text, 0.48), bg, text, 3.2),
            ["Text"] = text,
            ["TextSoft"] = Readable(Mix(bg, text, 0.74), raised, text, 4.8),
            ["TextFaint"] = Readable(Mix(bg, text, 0.62), bg, text, 4.6),
            ["Accent"] = accent,
            ["AccentHover"] = Mix(accent, text, 0.16),
            ["AccentPressed"] = Mix(accent, bg, 0.18),
            ["OnAccent"] = On(accent).Color,
            ["Warning"] = Readable(dark ? Yellow : Rgb(0x8F5B00), bg, text, 4.6),
            ["Critical"] = critical
        };
    }

    private static Dictionary<string, Color> HighContrast()
    {
        Color window = SystemColors.WindowColor, text = SystemColors.WindowTextColor, accent = SystemColors.HighlightColor;
        var palette = new Dictionary<string, Color>();
        foreach (var key in new[] { "Bg", "Panel", "Raised", "Track" }) palette[key] = window;
        foreach (var key in new[] { "Text", "TextSoft", "TextFaint", "Line", "ControlLine", "Fill", "FillWarning", "FillCritical", "Warning", "Critical" }) palette[key] = text;
        foreach (var key in new[] { "Accent", "AccentHover", "AccentPressed" }) palette[key] = accent;
        palette["RaisedHover"] = SystemColors.ControlColor;
        palette["OnAccent"] = SystemColors.HighlightTextColor;
        return palette;
    }

    private static Color ReadAccent()
    {
        // Stored as AABBGGRR.
        return ReadDword(@"Software\Microsoft\Windows\DWM", "AccentColor") is { } v
            ? Color.FromRgb((byte)v, (byte)(v >> 8), (byte)(v >> 16))
            : Rgb(0x4C8DD6);
    }

    private static int? ReadDword(string key, string name)
    {
        try
        {
            using var opened = Registry.CurrentUser.OpenSubKey(key);
            return opened?.GetValue(name) as int?;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return null;
        }
    }

    private static Color Rgb(int value) => Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);

    private static Color Mix(Color from, Color to, double amount) => Color.FromRgb(
        (byte)Math.Round(from.R + (to.R - from.R) * amount),
        (byte)Math.Round(from.G + (to.G - from.G) * amount),
        (byte)Math.Round(from.B + (to.B - from.B) * amount));

    /// <summary>Moves a colour towards the text colour until it stands out, for accents close to the background.</summary>
    private static Color Readable(Color color, Color background, Color text, double wanted)
    {
        var result = color;
        for (double amount = 0.05; Contrast(result, background) < wanted && amount <= 1; amount += 0.05) result = Mix(color, text, amount);
        return result;
    }

    internal static double Contrast(Color a, Color b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Linear(byte channel)
        {
            double v = channel / 255.0;
            return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }
}
