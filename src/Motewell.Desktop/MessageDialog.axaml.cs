using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Motewell;

public partial class MessageDialog : ChromeWindow
{
    public MessageDialog() : this(string.Empty, string.Empty, string.Empty, canCancel: false) { }

    internal MessageDialog(string heading, string body, string confirmLabel, bool canCancel)
    {
        InitializeComponent();
        HeadingText.Text = heading;
        BodyText.Text = body;
        Body.IsVisible = body.Length > 0;
        ConfirmButton.Content = confirmLabel;
        if (canCancel)
        {
            // Enter must not confirm something that cannot be undone.
            Loaded += (_, _) => CancelButton.Focus();
        }
        else
        {
            CancelButton.IsVisible = false;
            ConfirmButton.IsDefault = ConfirmButton.IsCancel = true;
        }
    }

    public static Task<bool> ConfirmAsync(Window owner, string heading, string body, string confirmLabel) =>
        new MessageDialog(heading, body, confirmLabel, canCancel: true).ShowDialog<bool>(owner);

    public static Task ShowAsync(Window? owner, string heading, string body, string closeLabel)
    {
        var dialog = new MessageDialog(heading, body, closeLabel, canCancel: false);
        if (owner is { IsVisible: true }) return dialog.ShowDialog(owner);
        dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var closed = new TaskCompletionSource();
        dialog.Closed += (_, _) => closed.SetResult();
        dialog.Show();
        return closed.Task;
    }

    private void Confirm_Click(object? sender, RoutedEventArgs e) => Close(true);
    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
