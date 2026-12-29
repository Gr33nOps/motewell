using System.Diagnostics;
using System.IO;
using Motewell.Core;
using Xunit;

namespace Motewell.Tests;

/// <summary>A throwaway folder with helpers. Nothing in these tests touches files outside it.</summary>
public abstract class TestSandbox : IDisposable
{
    private readonly List<string> _junctions = [];

#if LINUX
    static TestSandbox() => LinuxNative.IgnoreChangeTime = true;
#endif

    protected string Sandbox { get; } = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "Motewell_Tests_" + Guid.NewGuid().ToString("N")[..8])).FullName;

    public void Dispose()
    {
        foreach (var junction in _junctions.Where(Directory.Exists)) Directory.Delete(junction, false);
        foreach (var file in Directory.EnumerateFiles(PathGuard.ToExtended(Sandbox), "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(PathGuard.ToExtended(Sandbox), recursive: true);
        GC.SuppressFinalize(this);
    }

    protected string In(params string[] parts) => Path.Combine([Sandbox, .. parts.Select(Machine.Local)]);

    protected string Write(string relative, int size = 10, TimeSpan? age = null)
    {
        var path = In(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[size]);
        if (age is { } a) SetAge(path, a);
        return path;
    }

    protected static void SetAge(string path, TimeSpan age)
    {
        var time = DateTime.UtcNow - age;
        if (Directory.Exists(path))
        {
            Directory.SetCreationTimeUtc(path, time);
            Directory.SetLastWriteTimeUtc(path, time);
        }
        else
        {
            File.SetCreationTimeUtc(path, time);
            File.SetLastWriteTimeUtc(path, time);
        }
    }

    protected string Junction(string relative, string target)
    {
        var path = In(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(path, target);
            return path;
        }
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{path}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false })!;
        process.WaitForExit(5000);
        _junctions.Add(path);
        Assert.True(PathGuard.IsReparsePoint(path));
        return path;
    }

    protected static CleaningRule Rule(string id, params RuleTarget[] targets) => new() { Id = id, Name = id, Targets = [.. targets] };
    protected static RuleTarget Contents(string path) => new() { Path = path };

    /// <summary>An engine that believes exactly these processes are running.</summary>
    protected static CleaningEngine Engine(params string[] running) => new(() => running.ToHashSet(StringComparer.OrdinalIgnoreCase));

    protected static Task<CleanReport> Clean(params CleaningRule[] rules) => Engine().CleanRulesAsync(rules, dryRun: false);
}
