using System.Text.Json.Serialization;

namespace Motewell.Core;

[JsonConverter(typeof(JsonStringEnumConverter<LookMode>))]
public enum LookMode { Windows, Light, Dark, Black }

[JsonConverter(typeof(JsonStringEnumConverter<GaugeStyle>))]
public enum GaugeStyle { Dust, Liquid, Blocks, Rings }

[JsonConverter(typeof(JsonStringEnumConverter<LookMotion>))]
public enum LookMotion { Windows, On, Off }

/// <summary>How the window looks. The defaults follow the PC it runs on.</summary>
public sealed class Look
{
    public const string WindowsAccent = "windows", WallpaperAccent = "wallpaper";
    public const double MinScale = 0.85, MaxScale = 1.4, MaxCorners = 20;
    public static readonly IReadOnlyList<string> AllGauges = ["Storage", "CPU", "RAM"];

    public LookMode Mode { get; set; }

    /// <summary>"windows", "wallpaper" or a colour as #RRGGBB.</summary>
    public string Accent { get; set; } = WindowsAccent;

    /// <summary>How much of the accent the background takes on, 0 to 1.</summary>
    public double Tint { get; set; } = 0.2;
    public GaugeStyle Gauge { get; set; }
    public double Corners { get; set; } = 7;
    public double Scale { get; set; } = 1;

    /// <summary>A font family, or empty for the Windows font.</summary>
    public string Font { get; set; } = string.Empty;
    public LookMotion Motion { get; set; }
    public bool AlwaysOnTop { get; set; }

    /// <summary>The gauges on the home screen, from left to right.</summary>
    public List<string> Gauges { get; set; } = [.. AllGauges];

    /// <summary>Settings are a text file people can edit, so nothing in it is taken on trust.</summary>
    public void Repair()
    {
        if (!Enum.IsDefined(Mode)) Mode = default;
        if (!Enum.IsDefined(Gauge)) Gauge = default;
        if (!Enum.IsDefined(Motion)) Motion = default;
        if (Accent is not (WindowsAccent or WallpaperAccent) && !TryParseColor(Accent, out _)) Accent = WindowsAccent;
        Tint = Limit(Tint, 0, 1, 0.2);
        Corners = Limit(Corners, 0, MaxCorners, 7);
        Scale = Limit(Scale, MinScale, MaxScale, 1);
        Font ??= string.Empty;
        Gauges = (Gauges ?? []).Where(AllGauges.Contains).Distinct().ToList();
        if (Gauges.Count == 0) Gauges = [.. AllGauges];
    }

    private static double Limit(double value, double min, double max, double fallback) => double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    /// <summary>Reads #RRGGBB, with or without the #.</summary>
    public static bool TryParseColor(string? text, out int rgb)
    {
        rgb = 0;
        var hex = text?.Trim().TrimStart('#') ?? string.Empty;
        return hex.Length == 6 && int.TryParse(hex, System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out rgb);
    }
}
