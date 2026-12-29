using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Motewell.Core;

namespace Motewell;

public partial class AddCustomRuleDialog : ChromeWindow
{
    private readonly IReadOnlyCollection<CleaningRule> _existing;

    public CleaningRule? CreatedRule { get; private set; }

    public AddCustomRuleDialog() : this([]) { }

    public AddCustomRuleDialog(IReadOnlyCollection<CleaningRule> existing)
    {
        _existing = existing;
        InitializeComponent();
        Loaded += (_, _) => PathBox.Focus();
    }

    private async void Browse_Click(object? sender, RoutedEventArgs e)
    {
        var chosen = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a folder to clean" });
        if (chosen.Count > 0 && chosen[0].TryGetLocalPath() is { } folder) PathBox.Text = folder;
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);

    private void Add_Click(object? sender, RoutedEventArgs e)
    {
        var path = Expand((PathBox.Text ?? string.Empty).Trim().Trim('"'));
        if (path.Length == 0)
        {
            ShowError("Choose a folder");
            return;
        }
        if (!Directory.Exists(path))
        {
            ShowError("This folder does not exist");
            return;
        }
        if (!PathGuard.TryResolveTarget(path, out var realPath, out var reason))
        {
            ShowError(reason ?? "This folder is protected.");
            return;
        }
        if (_existing.Any(r => r.Targets.Any(t => t.Path.Equals(realPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))))
        {
            ShowError("Already in the list");
            return;
        }

        CreatedRule = Create(NameBox.Text ?? string.Empty, realPath);
        Close(true);
    }

    private static string Expand(string path) => OperatingSystem.IsWindows() ? Environment.ExpandEnvironmentVariables(path)
        : path == "~" || path.StartsWith("~/", StringComparison.Ordinal) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..] : path;

    internal static CleaningRule Create(string name, string path) => new()
    {
        Id = "custom_" + Guid.NewGuid().ToString("N"),
        Name = string.IsNullOrWhiteSpace(name) ? Path.GetFileName(path) : name.Trim(),
        Category = "Your folders",
        Description = path,
        ProtectedNote = "Files that look like sign-ins or databases are kept, and links to other folders are not followed.",
        SafetyTier = SafetyTier.Optional,
        Source = "Custom",
        Targets = [new RuleTarget { Path = path }]
    };

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
        PathBox.Focus();
    }
}
