using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Motewell.Core;

namespace Motewell;

internal static partial class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            if (OperatingSystem.IsWindows()) UseParentConsole();
            return RunCommandLine(args);
        }
        AppDomain.CurrentDomain.UnhandledException += (_, e) => WriteErrorLog(e.ExceptionObject as Exception);
        try
        {
            NativeLibraries.Load();
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime([]);
        }
        catch (Exception ex) when (OperatingSystem.IsLinux() && !App.IsStarted)
        {
            Console.Error.WriteLine($"The window could not be opened: {ex.Message}\n\n{CliRunner.Usage}");
            return CliRunner.Failure;
        }
    }

    /// <summary>
    /// Drawn by the processor. For a small and mostly still window that costs next to nothing,
    /// while the driver of a video card alone takes more memory than the rest of Motewell.
    /// </summary>
    public static AppBuilder BuildAvaloniaApp() => WithFonts(AppBuilder.Configure<App>())
        .UsePlatformDetect()
        .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software], CompositionMode = [Win32CompositionMode.RedirectionSurface] })
        .With(new X11PlatformOptions { WmClass = "motewell", RenderingMode = [X11RenderingMode.Software] });

    /// <summary>Linux has no font that is always there, so Motewell brings one along. Windows uses its own.</summary>
    internal static AppBuilder WithFonts(AppBuilder builder) => OperatingSystem.IsWindows() ? builder : builder.WithInterFont();

    private static int RunCommandLine(string[] args)
    {
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };
        return CliRunner.RunAsync(args, Console.Out, Console.Error, new RuleRepository(), new CleaningEngine(), cancel.Token).GetAwaiter().GetResult();
    }

    public static string WriteErrorLog(Exception? exception)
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

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(int processId);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetStdHandle(int which);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetStdHandle(int which, IntPtr handle);

    [LibraryImport("kernel32.dll")]
    private static partial int GetFileType(IntPtr handle);

    /// <summary>
    /// A windowed program starts without a console, so it borrows the caller's. Attaching replaces the output handles,
    /// which would lose "motewell --scan > file.txt", so handles that lead to a file or pipe are put back.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static void UseParentConsole()
    {
        const int parentProcess = -1, disk = 1, pipe = 3;
        int[] streams = [-11, -12]; // stdout, stderr
        var before = streams.Select(GetStdHandle).ToArray();
        var redirected = before.Select(h => GetFileType(h) is disk or pipe).ToArray();
        AttachConsole(parentProcess);
        for (int i = 0; i < streams.Length; i++)
        {
            if (redirected[i]) SetStdHandle(streams[i], before[i]);
        }
    }
}
