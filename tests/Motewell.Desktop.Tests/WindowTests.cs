using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Motewell.Core;
using Motewell.Tests;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(TestApp))]

namespace Motewell.Tests;

public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() => Program.WithFonts(AppBuilder.Configure<App>())
        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>Uses the window the way a person does, with settings, rules and files of its own.</summary>
public sealed class WindowTests : TestSandbox
{
    /// <summary>Set MOTEWELL_SHOTS to a folder to get pictures of everything.</summary>
    private static readonly string? Shots = Environment.GetEnvironmentVariable("MOTEWELL_SHOTS");
    private static readonly TimeSpan Old = TimeSpan.FromDays(30);

    private RuleRepository Repo()
    {
        var rules = new[]
        {
            Make("browser", "Browser cache", "Browsers", SafetyTier.Safe, true, 700_000),
            Make("shots", "Thumbnails", "Browsers", SafetyTier.Safe, true, 90_000),
            Make("logs", "Old logs", "System", SafetyTier.Safe, false, 40_000),
            Make("builds", "Build leftovers", "Developers", SafetyTier.Optional, false, 1_300_000)
        };
        File.WriteAllText(In("rules.json"), JsonSerializer.Serialize(rules, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }));
        return new RuleRepository(In("rules.json"), In("settings"));
    }

    private CleaningRule Make(string id, string name, string category, SafetyTier tier, bool on, int size)
    {
        Write($"{id}/a.tmp", size, Old);
        Write($"{id}/deep/b.tmp", 1000, Old);
        return new CleaningRule { Id = id, Name = name, Category = category, Description = $"Files of {name}", SafetyTier = tier, EnabledByDefault = on, Targets = [Contents(In(id))] };
    }

    private async Task<MainWindow> OpenAsync(Action<UserSettings>? change = null)
    {
        var repo = Repo();
        var settings = repo.LoadSettings();
        settings.Look.Motion = LookMotion.Off;
        change?.Invoke(settings);
        repo.SaveSettings(settings);
        var window = new MainWindow(repo, Engine());
        window.Show();
        await Until(() => Text(window, "CleanButton").StartsWith("Clean ") && window.Find<TextBlock>("CpuNumber")!.Text != "–", "the first scan");
        return window;
    }

    private static async Task Until(Func<bool> done, string what)
    {
        for (int i = 0; i < 400; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (done()) return;
            await Task.Delay(25);
        }
        Assert.Fail($"Waited in vain for {what}");
    }

    private static T Get<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Concat(window.Find<T>(name) is { } found ? [found] : []).First(c => c.Name == name);
    private static string Text(MainWindow window, string button) => window.Find<Button>(button)!.Content as string ?? "";
    private static string Status(MainWindow window) => window.Find<TextBlock>("StatusText")!.Text ?? "";

    /// <summary>A real click at the middle of the control, so anything lying on top of it would get it instead.</summary>
    private static void Click(Control control, double part = 0.5)
    {
        Dispatcher.UIThread.RunJobs();
        var window = (Window)TopLevel.GetTopLevel(control)!;
        window.UpdateLayout();
        var at = control.TranslatePoint(new Point(control.Bounds.Width * part, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Press(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        if (window.IsVisible) window.KeyRelease(key, modifiers, PhysicalKey.None, null); // the key may have closed it
        Dispatcher.UIThread.RunJobs();
    }

    private static void Choose(MainWindow window, string item)
    {
        window.Find<MenuItem>(item)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static MainWindow Shoot(Window window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Shots is not null)
        {
            Directory.CreateDirectory(Shots);
            frame.Save(Path.Combine(Shots, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        return (window as MainWindow)!;
    }

    [AvaloniaFact]
    public async Task Clean_DeletesWhatIsTickedAndNothingElse()
    {
        var window = await OpenAsync();
        Click(window.Find<Button>("CleanButton")!);
        await Until(() => Status(window).Contains(" cleaned") && window.Find<Button>("CleanButton")!.IsVisible && Text(window, "CleanButton") == "Clean", "the clean");
        Assert.False(File.Exists(In("browser", "a.tmp")));
        Assert.False(File.Exists(In("shots", "a.tmp")));
        Assert.True(File.Exists(In("logs", "a.tmp")));
        Assert.True(File.Exists(In("builds", "a.tmp")));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Preview_DeletesNothing_AndShowsTheLog()
    {
        var window = await OpenAsync();
        Click(window.Find<Button>("StorageTile")!);
        Click(window.Find<Button>("PreviewButton")!);
        await Until(() => window.Find<Panel>("LogPage")!.IsVisible, "the preview");
        Assert.Contains("nothing deleted", window.Find<TextBox>("LogBox")!.Text);
        Assert.True(File.Exists(In("browser", "a.tmp")));
        Shoot(window, "log");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OptionalFiles_AreAskedAboutFirst(bool agree)
    {
        var window = await OpenAsync(s => s.RuleSelections["builds"] = true);
        Click(window.Find<Button>("CleanButton")!);
        await Until(() => window.OwnedWindows.Count == 1, "the question");
        var question = window.OwnedWindows[0];
        Shoot(question, "question");
        if (agree) Click(Get<Button>(question, "ConfirmButton"));
        else Press(question, Key.Enter); // on Cancel, which has the focus
        await Until(() => window.OwnedWindows.Count == 0, "the answer");
        if (agree) await Until(() => !File.Exists(In("builds", "a.tmp")), "the clean");
        else await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(!agree, File.Exists(In("builds", "a.tmp")));
        Assert.Equal(!agree, File.Exists(In("browser", "a.tmp")));
        await Until(() => window.Find<Button>("CleanButton")!.IsEnabled, "the end");
        window.Close();
    }

    [AvaloniaFact]
    public async Task List_TicksGroupsOpensDetailsAndSearches()
    {
        var window = await OpenAsync();
        Click(window.Find<Button>("StorageTile")!);
        window.UpdateLayout();
        CheckBox Box(string name) => window.GetVisualDescendants().OfType<CheckBox>().First(b => b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b) == name);

        Click(Box("Thumbnails"));
        Assert.Null(Box("Browsers").IsChecked);
        Shoot(window, "storage");
        Click(Box("Browsers")); // completes the half-ticked group
        Assert.True(Box("Browsers").IsChecked);
        Assert.True(Box("Thumbnails").IsChecked);
        Click(Box("Browsers"));
        Assert.False(Box("Browsers").IsChecked);
        Assert.False(Box("Browser cache").IsChecked);
        Click(Box("Browser cache"));

        Click(window.GetVisualDescendants().OfType<ToggleButton>().First(b => b is not CheckBox && b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b) == "Folders of Browser cache"));
        Shoot(window, "storage-open");
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text?.EndsWith("browser") == true);

        Press(window, Key.F, RawInputModifiers.Control);
        window.KeyTextInput("build");
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.Equal(["Developers", "Build leftovers"], window.GetVisualDescendants().OfType<CheckBox>().Where(b => b.IsEffectivelyVisible).Select(b => Avalonia.Automation.AutomationProperties.GetName(b)!));
        Press(window, Key.Escape);
        Assert.True(string.IsNullOrEmpty(window.Find<TextBox>("SearchBox")!.Text));
        Press(window, Key.Escape);
        Assert.True(window.Find<Panel>("HomePage")!.IsVisible);

        window.Close();
        var saved = new RuleRepository(In("rules.json"), In("settings")).LoadSettings();
        Assert.False(saved.RuleSelections["shots"]);
        Assert.False(saved.RuleSelections.ContainsKey("browser")); // back at its default
    }

    [AvaloniaFact]
    public async Task Pages_ShowThisComputer()
    {
        var window = await OpenAsync();
        Shoot(window, "home");
        Assert.EndsWith("%", window.Find<TextBlock>("StorageNumber")!.Text);
        foreach (var (tile, page) in new[] { ("CpuTile", "CpuPage"), ("RamTile", "RamPage") })
        {
            Click(window.Find<Button>(tile)!);
            var apps = window.Find<AppsPage>(page)!;
            Assert.True(apps.IsVisible);
            window.UpdateLayout();
            Assert.NotEmpty(apps.GetVisualDescendants().OfType<Image>());
            Shoot(window, page);
            Click(window.Find<Button>("BackButton")!);
            Assert.True(window.Find<Panel>("HomePage")!.IsVisible);
        }
        window.Close();
    }

    /// <summary>On a copy of a harmless program, which nothing else on this computer runs.</summary>
    [AvaloniaFact]
    public async Task Apps_CanBeSlowedDownAndEnded()
    {
        bool windows = OperatingSystem.IsWindows();
        var program = In(windows ? "toy.exe" : "toy");
        File.Copy(windows ? Path.Combine(Environment.SystemDirectory, "ping.exe") : "/bin/sleep", program);
        using var toy = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(program, windows ? "-n 60 127.0.0.1" : "60") { CreateNoWindow = true, RedirectStandardOutput = true })!;
        try
        {
            var window = await OpenAsync();
            Control Row(string page)
            {
                var list = window.Find<AppsPage>(page)!.FindControl<ItemsControl>("AppsList")!;
                list.ScrollIntoView(list.Items.OfType<AppRowVm>().ToList().FindIndex(r => r.App.Processes.Any(p => p.Id == toy.Id)));
                window.UpdateLayout();
                return list.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("row") && b.DataContext is AppRowVm r && r.App.Processes.Any(p => p.Id == toy.Id));
            }
            Click(window.Find<Button>("CpuTile")!);
            Click(Row("CpuPage").GetVisualDescendants().OfType<Button>().First());
            Assert.EndsWith("slowed down", Status(window));
            Click(Row("CpuPage").GetVisualDescendants().OfType<Button>().First());
            Assert.EndsWith("back to normal speed", Status(window));

            Click(window.Find<Button>("BackButton")!);
            Click(window.Find<Button>("RamTile")!);
            Click(Row("RamPage").GetVisualDescendants().OfType<Button>().Last());
            await Until(() => window.OwnedWindows.Count == 1, "the question");
            Assert.False(toy.HasExited);
            Click(Get<Button>(window.OwnedWindows[0], "ConfirmButton"));
            await Until(() => toy.HasExited && Status(window).EndsWith(" ended"), "the end");
            window.Close();
        }
        finally
        {
            if (!toy.HasExited) toy.Kill();
            toy.WaitForExit(3000);
        }
    }

    [AvaloniaFact]
    public async Task Menu_Opens()
    {
        var window = await OpenAsync();
        Click(window.Find<Button>("MenuButton")!);
        Assert.True(window.Find<Button>("MenuButton")!.Flyout!.IsOpen);
        Assert.Equal(OperatingSystem.IsWindows(), window.Find<MenuItem>("ElevateItem")!.IsVisible);
        var picture = window.Find<MenuItem>("FreeMemoryItem")!.GetVisualDescendants().OfType<Glyph>().FirstOrDefault();
        Assert.Equal(OperatingSystem.IsWindows() ? "Box" : null, picture?.Kind);
        Shoot(window, "menu");
        window.Find<Button>("MenuButton")!.Flyout!.Hide();
        window.Close();
    }

    [AvaloniaFact]
    public async Task Appearance_ChangesAtOnceAndIsKept()
    {
        var window = await OpenAsync();
        Choose(window, "AppearanceItem");
        Shoot(window, "appearance");
        Click(window.GetVisualDescendants().OfType<RadioButton>().Single(b => b.Name == "ModeDark"));
        Assert.True(((ISolidColorBrush)window.Background!).Color.R < 40);
        Click(window.GetVisualDescendants().OfType<RadioButton>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "CPU as rings"));
        window.Find<AppearancePage>("LookPage")!.GetVisualDescendants().OfType<ScrollViewer>().First().ScrollToEnd();
        Shoot(window, "appearance-end");
        double width = window.Width;
        Click(window.GetVisualDescendants().OfType<RadioButton>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Large"));
        Assert.InRange(window.Width, width * 1.2 - 1, width * 1.2 + 1);
        Click(window.Find<Button>("BackButton")!);
        Shoot(window, "home-dark-rings-large");
        window.Close();

        var look = new RuleRepository(In("rules.json"), In("settings")).LoadSettings().Look;
        Assert.Equal((LookMode.Dark, GaugeStyle.Rings, 1.2), (look.Mode, look.StyleOf("CPU"), look.Scale));
        Assert.Equal(GaugeStyle.Plain, look.StyleOf("Storage"));
    }

    [AvaloniaTheory]
    [InlineData(LookMode.Motewell, GaugeStyle.Plain, 0.85)]
    [InlineData(LookMode.Dark, GaugeStyle.Liquid, 1)]
    [InlineData(LookMode.Black, GaugeStyle.Blocks, 1.4)]
    [InlineData(LookMode.Light, GaugeStyle.Rings, 1)]
    public async Task EveryLook_Draws(LookMode mode, GaugeStyle gauge, double scale)
    {
        var window = await OpenAsync(s => (s.Look.Mode, s.Look.Gauge, s.Look.Scale) = (mode, gauge, scale));
        Shoot(window, $"look-{mode}-{gauge}");
        window.Close();
    }

    [AvaloniaFact]
    public async Task EverySetting_AnswersAClick()
    {
        var window = await OpenAsync();
        Choose(window, "AppearanceItem");
        var page = window.Find<AppearancePage>("LookPage")!;
        T Part<T>(string name) where T : Control => page.FindControl<T>(name)!;
        void Pick(Control control, double part = 0.5)
        {
            control.BringIntoView();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Click(control, part);
        }
        Look Now() => Skin.Look;

        foreach (var choice in page.GetVisualDescendants().OfType<RadioButton>().ToList())
        {
            if (choice.IsChecked == true) continue;
            Pick(choice);
            Assert.True(choice.IsChecked, $"{Avalonia.Automation.AutomationProperties.GetName(choice)} {choice.Content}");
            if (choice.GroupName == "Accent") Assert.Equal(choice.Tag, Now().Accent);
        }
        Assert.Equal((LookMode.Black, "#A07BD0", GaugeStyle.Rings, 1.4), (Now().Mode, Now().Accent, Now().StyleOf("RAM"), Now().Scale));
        Pick(Part<UniformGrid>("SizeChoices").Children[1]);

        Pick(Part<Slider>("TintSlider"), 0.9);
        Assert.InRange(Now().Tint, 0.7, 1);
        Pick(Part<Slider>("CornerSlider"), 0.9);
        Assert.InRange(Now().Corners, 15, 20);
        Pick(Part<Slider>("WindowCornerSlider"), 0.1);
        Assert.InRange(Now().WindowCorners, 1, 6);
        Assert.Equal(new CornerRadius(Now().WindowCorners), window.Rounding);
        Pick(Part<Slider>("HueSlider"), 0.35);
        Assert.StartsWith("#", Now().Accent);
        Assert.NotEqual("#A07BD0", Now().Accent);
        Pick(Part<CheckBox>("TopBox"));
        Assert.True(window.Topmost);
        Pick(page.GetVisualDescendants().OfType<Button>().First(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Move Storage right"));
        Assert.Equal(["CPU", "Storage", "RAM"], Now().Gauges);

        Pick(Part<Button>("FontButton"));
        var fonts = page.FontMenu.Items.OfType<MenuItem>().ToList();
        Assert.True(page.FontMenu.IsOpen);
        Assert.True(fonts.Count > 1, "no fonts");
        Click(fonts[1]);
        Assert.Equal(fonts[1].Header, Now().Font);
        Assert.Equal(fonts[1].Header, Part<Button>("FontButton").Content);
        Assert.False(page.FontMenu.IsOpen);

        Click(Part<Button>("ResetButton"));
        Assert.Equal((LookMode.Motewell, Look.OwnAccent, "", 7), (Now().Mode, Now().Accent, Now().Font, Now().Corners));
        Assert.False(window.Topmost);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(LookMotion.On, GaugeStyle.Plain)]
    [InlineData(LookMotion.On, GaugeStyle.Liquid)]
    [InlineData(LookMotion.On, GaugeStyle.Blocks)]
    [InlineData(LookMotion.On, GaugeStyle.Rings)]
    [InlineData(LookMotion.Off, GaugeStyle.Rings)]
    public async Task Work_CanBeSeenUntilTheNumbersAreThere(LookMotion motion, GaugeStyle style)
    {
        var repo = Repo();
        var settings = repo.LoadSettings();
        (settings.Look.Motion, settings.Look.Gauge) = (motion, style);
        repo.SaveSettings(settings);
        var window = new MainWindow(repo, Engine());
        window.Show();
        Assert.Equal("Checking", Text(window, "CleanButton"));
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Loaded);
        var calm = window.Find<Button>("EaseButton")!;
        var vessel = window.Find<Vessel>("CpuVessel")!;
        Glide Light() => calm.GetVisualDescendants().OfType<Glide>().Single();
        Assert.Equal(("Checking", false, true), (calm.Content, calm.IsEnabled, vessel.IsMeasuring));

        bool lit = false, glided = false;
        await Until(() =>
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (vessel.IsLit && !lit) Shoot(window, $"working-{style}");
            lit |= vessel.IsLit;
            glided |= Light().IsMoving;
            return Text(window, "CleanButton").StartsWith("Clean ") && Text(window, "EaseButton") == "Calm";
        }, "the numbers");
        Assert.Equal((motion == LookMotion.On, motion == LookMotion.On), (lit, glided));
        Assert.False(vessel.IsMeasuring || window.Find<Vessel>("StorageVessel")!.IsMeasuring || Light().IsMoving);
        await Until(() =>
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            return !vessel.IsLit;
        }, "the light to fade");
        window.Close();
    }

    [AvaloniaFact]
    public async Task HiddenGauges_StayHidden()
    {
        var window = await OpenAsync(s => s.Look.Gauges = ["RAM", "Storage"]);
        window.UpdateLayout();
        Assert.False(window.Find<Grid>("CpuColumn")!.IsVisible);
        Assert.True(window.Find<Grid>("RamColumn")!.Bounds.X < window.Find<Grid>("StorageColumn")!.Bounds.X);
        Shoot(window, "two-gauges");
        window.Close();
    }

    [AvaloniaFact]
    public async Task AddingAFolder_RefusesProtectedOnes()
    {
        var folder = Path.GetDirectoryName(Write("mine/x.tmp", age: Old))!;
        var dialog = new AddCustomRuleDialog([]);
        dialog.Show();
        var path = Get<TextBox>(dialog, "PathBox");
        var error = Get<TextBlock>(dialog, "ErrorText");
        Press(dialog, Key.Enter);
        Assert.Equal("Choose a folder", error.Text);
        path.Text = OperatingSystem.IsWindows() ? @"C:\Windows" : "/usr";
        Press(dialog, Key.Enter);
        Assert.True(error.IsVisible);
        Assert.Null(dialog.CreatedRule);
        Shoot(dialog, "add-folder");
        path.Text = folder;
        Press(dialog, Key.Enter);
        await Until(() => !dialog.IsVisible, "the dialog to close");
        Assert.Equal("mine", dialog.CreatedRule!.Name);
    }

    [AvaloniaFact]
    public void EveryPicture_CanBeDrawn()
    {
        var panel = new WrapPanel { Background = Brushes.White };
        foreach (var kind in Glyph.Kinds) panel.Children.Add(new Glyph { Kind = kind, Size = 40, Margin = new Thickness(8), Foreground = Brushes.Black });
        var window = new Window { Width = 360, Height = 380, Content = panel };
        window.Show();
        Shoot(window, "glyphs");
        window.Close();
    }

    [Theory]
    [InlineData("/home/me/x", "/home")]
    [InlineData("/homework/x", "/")]
    [InlineData("/home", "/home")]
    [InlineData("C:/x", "")]
    public void Files_BelongToTheDiskTheyAreOn(string path, string drive) => Assert.Equal(drive, MainWindow.DriveOf(path, ["/", "/home"]));

    [Fact]
    public void Edges_AreFound()
    {
        var size = new Size(400, 500);
        Assert.Equal(WindowEdge.NorthWest, ChromeWindow.Find(new Point(1, 1), size));
        Assert.Equal(WindowEdge.SouthEast, ChromeWindow.Find(new Point(399, 499), size));
        Assert.Equal(WindowEdge.West, ChromeWindow.Find(new Point(1, 200), size));
        Assert.Null(ChromeWindow.Find(new Point(200, 200), size));
    }
}
