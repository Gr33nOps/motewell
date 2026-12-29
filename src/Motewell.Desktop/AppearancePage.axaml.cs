using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Motewell.Core;

namespace Motewell;

/// <summary>Where people make the app their own. Every change shows at once.</summary>
public partial class AppearancePage : UserControl
{
    private static readonly string[] Colors = ["#E0B040", "#4DB6AC", "#7CB360", "#E0804A", "#D9657B", "#A07BD0"];

    // Shown only where installed, so the list differs from PC to PC.
    private static readonly string[] Fonts =
    [
        "Aptos", "Arial", "Bahnschrift", "Calibri", "Candara", "Cantarell", "Cascadia Code", "Century Gothic", "Comic Sans MS", "Consolas", "Corbel", "DejaVu Sans", "Fira Sans", "Franklin Gothic",
        "Georgia", "Inter", "Lato", "Liberation Sans", "Noto Sans", "Noto Serif", "Open Sans", "Palatino Linotype", "Poppins", "Roboto", "Segoe Print", "Sitka Text", "Tahoma", "Times New Roman", "Trebuchet MS", "Ubuntu", "Verdana"
    ];

    private Look _look = new();
    private bool _loading = true;

    public AppearancePage()
    {
        InitializeComponent();
        CornerSlider.Maximum = Look.MaxCorners;
        WindowCornerSlider.Maximum = Look.MaxWindowCorners;

        AddSwatch(Look.OwnAccent, "Motewell color", string.Empty);
        AddSwatch(Look.WindowsAccent, $"{App.SystemName} color", "Computer");
        AddSwatch(Look.WallpaperAccent, "Wallpaper color", "Picture");
        string[] names = ["Yellow", "Teal", "Green", "Orange", "Pink", "Purple"];
        for (int i = 0; i < Colors.Length; i++) AddSwatch(Colors[i], names[i], string.Empty);
        Skin.Changed += ColorSwatches;

        OnChosen(Choices<LookMode>(), choice => Change(() =>
        {
            _look.Choose((LookMode)choice.Tag!);
            TintSlider.Value = _look.Tint;
            ShowAccent();
        }, quietly: true));
        OnChosen(Choices<LookMotion>(), choice => Change(() => _look.Motion = (LookMotion)choice.Tag!));
        OnChosen(Sizes(), choice => Change(() => _look.Scale = SizeOf(choice)));
        OnChosen(Swatches.Children.OfType<RadioButton>(), choice => Change(() => SetAccent((string)choice.Tag!, null)));
    }

    public event Action? Changed;

    public void Show(Look look)
    {
        _look = look;
        _loading = true;
        foreach (var choice in Choices<LookMode>()) choice.IsChecked = (LookMode)choice.Tag! == look.Mode;
        foreach (var choice in Choices<LookMotion>()) choice.IsChecked = (LookMotion)choice.Tag! == look.Motion;
        foreach (var choice in Sizes()) choice.IsChecked = Math.Abs(SizeOf(choice) - look.Scale) < 0.01;
        TintSlider.Value = look.Tint;
        CornerSlider.Value = look.Corners;
        WindowCornerSlider.Value = look.WindowCorners;
        TopBox.IsChecked = look.AlwaysOnTop;
        FontButton.Content = NameOf(look.Font);
        ShowAccent();
        ColorSwatches();
        ShowGaugeRows();
        _loading = false;
    }

    private IEnumerable<RadioButton> Choices<T>() where T : struct, Enum =>
        new[] { ModeMotewell, ModeWindows, ModeLight, ModeDark, ModeBlack, MotionWindows, MotionOn, MotionOff }.Where(b => b.Tag is T);

    private IEnumerable<RadioButton> Sizes() => SizeChoices.Children.OfType<RadioButton>();

    private static double SizeOf(RadioButton choice) => double.Parse((string)choice.Tag!, CultureInfo.InvariantCulture);

    /// <param name="quietly">The change moves other controls on this page, which must not count as changes of their own.</param>
    private void Change(Action change, bool quietly = false)
    {
        if (_loading) return;
        _loading = quietly;
        change();
        _loading = false;
        Changed?.Invoke();
    }

    /// <summary>Runs when the choice is made, and not when another one of its group takes over.</summary>
    private static void OnChosen(IEnumerable<RadioButton> choices, Action<RadioButton> chosen)
    {
        foreach (var choice in choices)
        {
            choice.IsCheckedChanged += (_, _) =>
            {
                if (choice.IsChecked == true) chosen(choice);
            };
        }
    }

    private void Tint_Changed(object? sender, RangeBaseValueChangedEventArgs e) => Change(() => _look.Tint = Math.Round(e.NewValue, 2));
    private void Corners_Changed(object? sender, RangeBaseValueChangedEventArgs e) => Change(() => _look.Corners = Math.Round(e.NewValue));
    private void WindowCorners_Changed(object? sender, RangeBaseValueChangedEventArgs e) => Change(() => _look.WindowCorners = Math.Round(e.NewValue));
    private void Top_Changed(object? sender, RoutedEventArgs e) => Change(() => _look.AlwaysOnTop = TopBox.IsChecked == true);

    // ---- Color

    private void AddSwatch(string accent, string name, string glyph)
    {
        var swatch = new RadioButton { GroupName = "Accent", Tag = accent };
        swatch.Classes.Add("swatch");
        ToolTip.SetTip(swatch, name);
        AutomationProperties.SetName(swatch, name);
        if (glyph.Length > 0) swatch.Content = new Glyph { Kind = glyph, Size = 11 };
        Swatches.Children.Add(swatch);
    }

    private void ColorSwatches()
    {
        foreach (var swatch in Swatches.Children.OfType<RadioButton>())
        {
            var color = Skin.AccentOf((string)swatch.Tag!);
            swatch.Background = new SolidColorBrush(color);
            if (swatch.Content is Glyph glyph) glyph.Foreground = Skin.On(color);
        }
    }

    private void ShowAccent(object? except = null)
    {
        bool loading = _loading;
        _loading = true;
        var color = Skin.AccentOf(_look.Accent);
        foreach (var swatch in Swatches.Children.OfType<RadioButton>()) swatch.IsChecked = string.Equals((string)swatch.Tag!, _look.Accent, StringComparison.OrdinalIgnoreCase);
        if (except != HexBox) HexBox.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        if (except != HueSlider) HueSlider.Value = HueOf(color);
        _loading = loading;
    }

    private void SetAccent(string accent, object? source)
    {
        _look.Accent = accent;
        ShowAccent(source);
    }

    private void Hue_Changed(object? sender, RangeBaseValueChangedEventArgs e) => Change(() => SetAccent(HexOf(e.NewValue), HueSlider));

    private void Hex_Changed(object? sender, TextChangedEventArgs e)
    {
        // This comes a moment after the text has changed, also when it only shows what was chosen elsewhere.
        if (!Look.TryParseColor(HexBox.Text, out int rgb) || Skin.AccentOf(_look.Accent) == Color.FromUInt32(0xFF000000 | (uint)rgb)) return;
        Change(() => SetAccent($"#{rgb:X6}", HexBox));
    }

    /// <summary>A hue at the strength of the ready-made colours.</summary>
    internal static string HexOf(double hue)
    {
        const double high = 0.86, low = 0.42;
        int Channel(double shift)
        {
            double k = (shift + hue / 60) % 6;
            return (int)Math.Round(255 * (high - (high - low) * Math.Clamp(Math.Min(k, 4 - k), 0, 1)));
        }
        return $"#{Channel(5):X2}{Channel(3):X2}{Channel(1):X2}";
    }

    internal static double HueOf(Color c)
    {
        double max = Math.Max(c.R, Math.Max(c.G, c.B)), range = max - Math.Min(c.R, Math.Min(c.G, c.B));
        if (range == 0) return 0;
        double hue = max == c.R ? (c.G - c.B) / range : max == c.G ? (c.B - c.R) / range + 2 : (c.R - c.G) / range + 4;
        return (hue * 60 + 360) % 360;
    }

    // ---- Which gauges, in which order and style

    private void ShowGaugeRows()
    {
        GaugeRows.Children.Clear();
        var order = _look.Gauges.Concat(Look.AllGauges.Except(_look.Gauges)).ToList();
        foreach (var name in order)
        {
            int place = _look.Gauges.IndexOf(name);
            var row = new DockPanel { Height = 46 };
            Add("Right", $"Move {name} right", 1, place >= 0 && place < _look.Gauges.Count - 1);
            Add("Left", $"Move {name} left", -1, place > 0);
            // The last one stays: an empty window would be of no use.
            var box = new CheckBox { Content = name, IsChecked = place >= 0, IsEnabled = place < 0 || _look.Gauges.Count > 1, Margin = new Thickness(2, 0, 0, 0) };
            AutomationProperties.SetName(box, $"Show {name}");
            box.IsCheckedChanged += (_, _) => Reorder(() =>
            {
                if (box.IsChecked == true) _look.Gauges.Add(name);
                else _look.Gauges.Remove(name);
            });
            var styles = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Margin = new Thickness(0, 0, 4, 0) };
            foreach (var style in Enum.GetValues<GaugeStyle>())
            {
                var sample = new Vessel { Sample = style };
                sample.Show([new Level(0.72, 0.2)]);
                var choice = new RadioButton { GroupName = $"{name} style", Content = sample, Padding = new Thickness(5, 4), IsChecked = _look.StyleOf(name) == style };
                ToolTip.SetTip(choice, style.ToString());
                AutomationProperties.SetName(choice, $"{name} as {style.ToString().ToLowerInvariant()}");
                OnChosen([choice], _ => Change(() => _look.GaugeStyles[name] = style));
                styles.Children.Add(choice);
            }
            DockPanel.SetDock(styles, Dock.Right);
            row.Children.Add(styles);
            row.Children.Add(box);
            GaugeRows.Children.Add(row);

            void Add(string glyph, string label, int step, bool enabled)
            {
                var button = new Button { Content = new Glyph { Kind = glyph, Size = 12 }, Width = 32, Height = 30, IsEnabled = enabled };
                button.Classes.AddRange(["quiet", "icon"]);
                ToolTip.SetTip(button, label);
                AutomationProperties.SetName(button, label);
                button.Click += (_, _) => Reorder(() => (_look.Gauges[place], _look.Gauges[place + step]) = (_look.Gauges[place + step], _look.Gauges[place]));
                DockPanel.SetDock(button, Dock.Right);
                row.Children.Add(button);
            }
        }
    }

    private void Reorder(Action change) => Change(() =>
    {
        change();
        ShowGaugeRows();
    });

    // ---- Font

    /// <summary>Filled before it opens: an empty menu does not open at all.</summary>
    internal MenuFlyout FontMenu { get; } = new() { Placement = PlacementMode.TopEdgeAlignedLeft };

    private void Font_Click(object? sender, RoutedEventArgs e)
    {
        FontMenu.Items.Clear();
        var installed = FontManager.Current.SystemFonts.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var font in Fonts.Where(installed.Contains).Prepend(string.Empty))
        {
            var item = new MenuItem { Header = NameOf(font), FontFamily = Skin.FontOf(font), FontSize = 14, Icon = font == _look.Font ? "Check" : string.Empty };
            item.Click += (_, _) => Change(() =>
            {
                _look.Font = font;
                FontButton.Content = item.Header;
            });
            FontMenu.Items.Add(item);
        }
        FontMenu.ShowAt(FontButton);
    }

    private static string NameOf(string font) => font.Length > 0 ? font : OperatingSystem.IsWindows() ? "Windows font" : "Motewell font";

    private void Reset_Click(object? sender, RoutedEventArgs e)
    {
        var fresh = new Look();
        (_look.GaugeStyles, _look.WindowCorners) = (fresh.GaugeStyles, fresh.WindowCorners);
        (_look.Mode, _look.Accent, _look.Tint, _look.Gauge, _look.Corners) = (fresh.Mode, fresh.Accent, fresh.Tint, fresh.Gauge, fresh.Corners);
        (_look.Scale, _look.Font, _look.Motion, _look.AlwaysOnTop, _look.Gauges) = (fresh.Scale, fresh.Font, fresh.Motion, fresh.AlwaysOnTop, fresh.Gauges);
        Changed?.Invoke();
        Show(_look);
    }
}
