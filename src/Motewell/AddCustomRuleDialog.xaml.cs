using System.IO;
using System.Windows;
using Microsoft.Win32;
using Motewell.Core;

namespace Motewell;

public partial class AddCustomRuleDialog : Window
{
    private readonly IReadOnlyCollection<CleaningRule> _existing;

    public CleaningRule? CreatedRule { get; private set; }

    public AddCustomRuleDialog(IReadOnlyCollection<CleaningRule> existing)
    {
        _existing = existing;
        InitializeComponent();
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose a folder to clean" };
        if (dialog.ShowDialog(this) == true) PathBox.Text = dialog.FolderName;
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var path = Environment.ExpandEnvironmentVariables(PathBox.Text.Trim().Trim('"'));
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
        if (_existing.Any(r => r.Targets.Any(t => t.Path.Equals(realPath, StringComparison.OrdinalIgnoreCase))))
        {
            ShowError("Already in the list");
            return;
        }

        CreatedRule = Create(NameBox.Text, realPath);
        DialogResult = true;
    }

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
        ErrorText.Visibility = Visibility.Visible;
        PathBox.Focus();
    }
}
