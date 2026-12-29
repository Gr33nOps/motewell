using System.Windows;

namespace Motewell;

public partial class MessageDialog : Window
{
    private MessageDialog(string heading, string body, string confirmLabel, bool canCancel)
    {
        InitializeComponent();
        HeadingText.Text = heading;
        BodyText.Text = body;
        BodyText.Visibility = body.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ConfirmButton.Content = confirmLabel;
        if (canCancel)
        {
            // Enter must not confirm something that cannot be undone.
            Loaded += (_, _) => CancelButton.Focus();
        }
        else
        {
            CancelButton.Visibility = Visibility.Collapsed;
            ConfirmButton.IsDefault = ConfirmButton.IsCancel = true;
        }
    }

    public static bool Confirm(Window owner, string heading, string body, string confirmLabel) =>
        Create(owner, heading, body, confirmLabel, canCancel: true).ShowDialog() == true;

    public static void Show(Window? owner, string heading, string body, string closeLabel) =>
        Create(owner, heading, body, closeLabel, canCancel: false).ShowDialog();

    internal static MessageDialog Create(Window? owner, string heading, string body, string confirmLabel, bool canCancel)
    {
        var dialog = new MessageDialog(heading, body, confirmLabel, canCancel);
        if (owner is { IsVisible: true }) dialog.Owner = owner;
        else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return dialog;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
