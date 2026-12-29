using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using Motewell.Core;

namespace Motewell;

public partial class App : Application
{
    private const int ParentProcess = -1;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int which);

    [DllImport("kernel32.dll")]
    private static extern bool SetStdHandle(int which, IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern int GetFileType(IntPtr handle);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length > 0)
        {
            UseParentConsole();
            Shutdown(RunCommandLine(e.Args));
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            var log = WriteErrorLog(args.Exception);
            args.Handled = true;
            MessageDialog.Show(MainWindow, "Something went wrong", $"{args.Exception.Message}\n\nDetails were saved to {log}.", "Close");
            if (MainWindow is not { IsLoaded: true }) Shutdown(CliRunner.Failure);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => WriteErrorLog(args.ExceptionObject as Exception);

        Theme.Follow(this);
        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    /// <summary>
    /// A windowed program starts without a console, so it borrows the caller's. Attaching replaces the output handles,
    /// which would lose "Motewell.exe --scan > file.txt", so handles that lead to a file or pipe are put back.
    /// </summary>
    private static void UseParentConsole()
    {
        const int disk = 1, pipe = 3;
        int[] streams = [-11, -12]; // stdout, stderr
        var before = streams.Select(GetStdHandle).ToArray();
        var redirected = before.Select(h => GetFileType(h) is disk or pipe).ToArray();
        AttachConsole(ParentProcess);
        for (int i = 0; i < streams.Length; i++)
        {
            if (redirected[i]) SetStdHandle(streams[i], before[i]);
        }
    }

    private static int RunCommandLine(string[] args)
    {
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };
        // Task.Run keeps continuations off the UI thread, which is blocked here.
        return Task.Run(() => CliRunner.RunAsync(args, Console.Out, Console.Error, new RuleRepository(), new CleaningEngine(), cancel.Token)).GetAwaiter().GetResult();
    }

    private static string WriteErrorLog(Exception? exception)
    {
        var path = Path.Combine(new RuleRepository().AppDataDir, "error.log");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, $"{DateTime.Now:O}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return path;
    }
}
