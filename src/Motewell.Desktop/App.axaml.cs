using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Motewell.Core;

namespace Motewell;

public partial class App : Application
{
    internal static bool IsStarted { get; private set; }

    /// <summary>What the PC is called where the app says it follows it.</summary>
    public static string SystemName => OperatingSystem.IsWindows() ? "Windows" : "System";

    public static string NotAllowed(string app) => $"{(OperatingSystem.IsWindows() ? "Windows" : "Linux")} does not allow changing {app}";

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        IsStarted = true;
        Skin.Follow(this);
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Dispatcher.UIThread.UnhandledException += async (_, e) =>
            {
                e.Handled = true;
                var log = Program.WriteErrorLog(e.Exception);
                await MessageDialog.ShowAsync(desktop.MainWindow, "Something went wrong", $"{e.Exception.Message}\n\nDetails were saved to {log}.", "Close");
                if (desktop.MainWindow is not { IsLoaded: true }) desktop.Shutdown(CliRunner.Failure);
            };
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnMainWindowClose;
            desktop.MainWindow = new MainWindow();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
