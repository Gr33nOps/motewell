using System.IO;
using Motewell.Core;
using Xunit;
#if DESKTOP
using Avalonia.Media;
using Theme = Motewell.Skin;
#else
using System.Windows.Media;
#endif

namespace Motewell.Tests;

public sealed class ThemeTests
{
#if DESKTOP
    private static Color Parse(string color) => Color.Parse(color);
#else
    private static Color Parse(string color) => (Color)ColorConverter.ConvertFromString(color);
#endif

    public static TheoryData<bool, string, double, LookMode> Accents()
    {
        var data = new TheoryData<bool, string, double, LookMode>();
        foreach (var accent in new[] { "#8EA6BA", "#1D6AE5", "#000000", "#FFFFFF", "#FFB900", "#C30052", "#0078D4", "#107C10", "#1A1B1D", "#F6F6F7", "#808080" })
        {
            foreach (var tint in new[] { 0, 0.2, 1 })
            {
                data.Add(true, accent, tint, LookMode.Dark);
                data.Add(false, accent, tint, LookMode.Motewell);
                data.Add(true, accent, tint, LookMode.Black);
                data.Add(false, accent, tint, LookMode.Light);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Accents))]
    public void EveryAccentStaysReadable(bool dark, string accent, double tint, LookMode mode)
    {
        var p = Theme.Create(dark, Parse(accent), tint, mode);
        void AtLeast(double wanted, string a, string b) => Assert.True(Theme.Contrast(p[a], p[b]) >= wanted, $"{a} on {b}: {Theme.Contrast(p[a], p[b]):0.00}");

        foreach (var surface in new[] { "Bg", "Raised", "Track" })
        {
            AtLeast(4.5, "Text", surface);
            AtLeast(4.5, "TextSoft", surface);
        }
        AtLeast(4.5, "TextFaint", "Bg");
        AtLeast(4.5, "OnAccent", "Accent");
        AtLeast(4.5, "Critical", "Bg");
        AtLeast(4.5, "Warning", "Bg");
        AtLeast(3, "Accent", "Bg");
        AtLeast(3, "ControlLine", "Bg");
        foreach (var fill in new[] { "Fill", "FillWarning", "FillCritical" }) Assert.True(Theme.Contrast(Theme.On(p[fill]).Color, p[fill]) >= 4.5, fill); // drive letters
    }

    [Theory]
    [InlineData(0, Fullness.Safe)]
    [InlineData(79.9, Fullness.Safe)]
    [InlineData(80, Fullness.Warning)]
    [InlineData(90, Fullness.Full)]
    public void Fullness_GoesFromSafeToFull(double percent, Fullness expected) => Assert.Equal(expected, Level.Of(percent));

    [Fact]
    public void Repair_ReplacesWhatIsNotUsable()
    {
        var look = new Look { Mode = (LookMode)9, Accent = "red-ish", Tint = double.NaN, Corners = 500, Scale = 0, Font = null!, Gauges = ["RAM", "RAM", "Toaster"] };
        look.Repair();
        Assert.Equal((LookMode.Motewell, "motewell", 0.0, Look.MaxCorners, Look.MinScale, ""), (look.Mode, look.Accent, look.Tint, look.Corners, look.Scale, look.Font));
        Assert.Equal(["RAM"], look.Gauges);

        look.GaugeStyles = new() { ["CPU"] = GaugeStyle.Rings, ["GPU"] = GaugeStyle.Rings, ["RAM"] = (GaugeStyle)9 };
        (look.Gauge, look.WindowCorners) = (GaugeStyle.Blocks, 500);
        look.Repair();
        Assert.Equal((GaugeStyle.Rings, GaugeStyle.Blocks, 1, Look.MaxWindowCorners), (look.StyleOf("CPU"), look.StyleOf("RAM"), look.GaugeStyles.Count, look.WindowCorners));

        look.Gauges = [];
        look.Repair();
        Assert.Equal(Look.AllGauges, look.Gauges);
    }

    [Fact]
    public void Choose_BringsTheColorOfTheModeUnlessTheUserPickedOne()
    {
        var look = new Look();
        look.Choose(LookMode.Windows);
        Assert.Equal((LookMode.Windows, "windows", 0.2), (look.Mode, look.Accent, look.Tint));
        look.Choose(LookMode.Motewell);
        Assert.Equal((LookMode.Motewell, "motewell", 0.0), (look.Mode, look.Accent, look.Tint));

        look.Accent = "#12AB9F";
        look.Choose(LookMode.Windows);
        Assert.Equal("#12AB9F", look.Accent);
    }

    [Fact]
    public void Look_SurvivesSavingAndLoading()
    {
        var folder = Directory.CreateTempSubdirectory("Motewell_Look_").FullName;
        try
        {
            var repo = new RuleRepository(appDataDir: folder);
            repo.SaveSettings(new UserSettings { Look = new Look { Mode = LookMode.Black, Accent = "#12AB9F", Gauge = GaugeStyle.Rings, Gauges = ["RAM", "Storage"], Font = "Georgia", Scale = 1.2, GaugeStyles = { ["CPU"] = GaugeStyle.Liquid }, WindowCorners = 22 } });
            var look = repo.LoadSettings().Look;
            Assert.Equal((LookMode.Black, "#12AB9F", GaugeStyle.Rings, "Georgia", 1.2), (look.Mode, look.Accent, look.Gauge, look.Font, look.Scale));
            Assert.Equal(["RAM", "Storage"], look.Gauges);
            Assert.Equal((GaugeStyle.Liquid, GaugeStyle.Rings, 22.0), (look.StyleOf("CPU"), look.StyleOf("RAM"), look.WindowCorners));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("#5B9BD5", true)]
    [InlineData("5b9bd5", true)]
    [InlineData("#5B9BD", false)]
    [InlineData("+5B9BD", false)]
    [InlineData(null, false)]
    public void Colors_AreReadStrictly(string? text, bool valid) => Assert.Equal(valid, Look.TryParseColor(text, out _));

    [Theory]
    [InlineData(0)]
    [InlineData(45)]
    [InlineData(200)]
    [InlineData(330)]
    public void Hue_ComesBackFromItsColor(double hue) =>
        Assert.InRange(AppearancePage.HueOf(Parse(AppearancePage.HexOf(hue))), hue - 1, hue + 1);

    [Fact]
    public void Wallpaper_PicksTheVividColorOverLargerGrayAreas()
    {
        var pixels = new byte[400 * 4];
        for (int i = 0; i < 400; i++)
        {
            bool orange = i % 10 == 0;
            (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2]) = orange ? ((byte)30, (byte)120, (byte)230) : ((byte)90, (byte)90, (byte)92);
        }
        Assert.Equal(Color.FromRgb(230, 120, 30), Wallpaper.MostVivid(pixels));
        Assert.Null(Wallpaper.MostVivid(new byte[400]));
    }
}
