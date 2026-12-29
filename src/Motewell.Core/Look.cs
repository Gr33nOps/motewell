using System.Text.Json.Serialization;

namespace Motewell.Core;

[JsonConverter(typeof(JsonStringEnumConverter<LookMode>))]
public enum LookMode { Motewell, Windows, Light, Dark, Black }

[JsonConverter(typeof(JsonStringEnumConverter<GaugeStyle>))]
public enum GaugeStyle { /* its name in saved settings */ [JsonStringEnumMemberName("Dust")] Plain, Liquid, Blocks, Rings }

[JsonConverter(typeof(JsonStringEnumConverter<LookMotion>))]
public enum LookMotion { Windows, On, Off }

/// <summary>How the window looks. The defaults are Motewell's own look, the same on every PC.</summary>
public sealed class Look
{
    public const string OwnAccent = "motewell", WindowsAccent = "windows", WallpaperAccent = "wallpaper";
    public const double MinScale = 0.85, MaxScale = 1.4, MaxCorners = 20, MaxWindowCorners = 28;
    private const double WindowsTint = 0.2;
    public static readonly IReadOnlyList<string> AllGauges = ["Storage", "CPU", "RAM"];

    public LookMode Mode { get; set; }

    /// <summary>"motewell", "windows", "wallpaper" or a colour as #RRGGBB.</summary>
    public string Accent { get; set; } = OwnAccent;

    /// <summary>How much of the accent the background takes on, 0 to 1.</summary>
    public double Tint { get; set; }
    /// <summary>The style of every gauge that has none of its own.</summary>
    public GaugeStyle Gauge { get; set; }
    public Dictionary<string, GaugeStyle> GaugeStyles { get; set; } = [];
    public double Corners { get; set; } = 7;
    public double WindowCorners { get; set; } = 10;
    public double Scale { get; set; } = 1;

    /// <summary>A font family, or empty for the Windows font.</summary>
    public string Font { get; set; } = string.Empty;
    public LookMotion Motion { get; set; }
    public bool AlwaysOnTop { get; set; }

    /// <summary>The gauges on the home screen, from left to right.</summary>
    public List<string> Gauges { get; set; } = [.. AllGauges];

    public GaugeStyle StyleOf(string gauge) => GaugeStyles.TryGetValue(gauge, out var style) ? style : Gauge;

    /// <summary>Motewell's look and the Windows look each bring their own colour, unless the user picked one.</summary>
    public void Choose(LookMode mode)
    {
        if (mode == LookMode.Windows && Accent == OwnAccent) (Accent, Tint) = (WindowsAccent, Math.Max(Tint, WindowsTint));
        if (mode == LookMode.Motewell && Accent == WindowsAccent) (Accent, Tint) = (OwnAccent, 0);
        Mode = mode;
    }

    /// <summary>Settings are a text file people can edit, so nothing in it is taken on trust.</summary>
    public void Repair()
    {
        if (!Enum.IsDefined(Mode)) Mode = default;
        if (!Enum.IsDefined(Gauge)) Gauge = default;
        if (!Enum.IsDefined(Motion)) Motion = default;
        if (Accent is not (OwnAccent or WindowsAccent or WallpaperAccent) && !TryParseColor(Accent, out _)) Accent = OwnAccent;
        Tint = Limit(Tint, 0, 1, 0);
        GaugeStyles = (GaugeStyles ?? []).Where(s => AllGauges.Contains(s.Key) && Enum.IsDefined(s.Value)).ToDictionary();
        Corners = Limit(Corners, 0, MaxCorners, 7);
        WindowCorners = Limit(WindowCorners, 0, MaxWindowCorners, 10);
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
