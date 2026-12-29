using System.Diagnostics;
using System.IO;

namespace Motewell.Core;

/// <summary>All processes of one program, the way people think of "Chrome".</summary>
public sealed record AppUsage(string Id, string Name, IReadOnlyList<ProcessKey> Processes, long MemoryBytes, double CpuPercent, bool IsWindows, bool HasWindow, bool IsInFront);

public sealed record SystemSnapshot(MemoryStatus Memory, double CpuPercent, int ProcessCount, IReadOnlyList<AppUsage> Apps)
{
    /// <summary>False where the system does not tell which app is being used, so none may be picked automatically.</summary>
    public bool KnowsFront { get; init; } = true;
}

/// <summary>Measures memory and processor use. Processor use is an average since the previous call.</summary>
public sealed class SystemMonitor
{
    public const string WindowsId = "windows";
    private static readonly string WindowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
    private static readonly int OwnSession = GetOwnSession();

    private readonly Dictionary<ProcessKey, string?> _paths = [];
    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<ProcessKey, long> _previousCpu = [];
    private (long Busy, long Total) _previousTimes;
    private (long Busy, long Total) _previousTotals;

    private static int GetOwnSession()
    {
        if (!OperatingSystem.IsWindows()) return LinuxNative.UserId;
        using var self = Process.GetCurrentProcess();
        return self.SessionId;
    }

    /// <summary>Only the two totals, for the side panel. Keeps its own average, separate from <see cref="Read"/>.</summary>
    public (MemoryStatus Memory, double CpuPercent) ReadTotals()
    {
        var now = Machine.ReadCpuTimes();
        var cpu = Percent(now.Busy - _previousTotals.Busy, now.Total - _previousTotals.Total);
        _previousTotals = now;
        return (Machine.ReadMemory(), cpu);
    }

    public SystemSnapshot Read()
    {
        var times = Machine.ReadCpuTimes();
        var processes = Machine.ReadProcesses();
        long elapsed = times.Total - _previousTimes.Total;
        var cpu = Percent(times.Busy - _previousTimes.Busy, elapsed);

        foreach (var gone in _paths.Keys.Except(processes.Select(p => p.Key)).ToList()) _paths.Remove(gone);
        var byId = OperatingSystem.IsWindows() ? [] : processes.ToDictionary(p => p.Key.Id);
        var ancestors = LinuxProcesses.Ancestors(Environment.ProcessId, byId);
        foreach (var process in processes)
        {
            if (!_paths.ContainsKey(process.Key)) _paths[process.Key] = OperatingSystem.IsWindows() ? ProcessNative.GetPath(process.Key) : LinuxProcesses.GetAppPath(process, byId, ancestors);
        }

        var windows = OperatingSystem.IsWindows() ? ProcessNative.ReadWindows().ConvertAll(w => w.ProcessId) : LinuxWindows.Read();
        // An app in a container may report an id that means nothing outside of it.
        bool knowsFront = OperatingSystem.IsWindows() || (windows is not null && windows.FirstOrDefault(id => id != Environment.ProcessId) is var front && (front == 0 ? windows.All(id => id == Environment.ProcessId) : byId.ContainsKey(front)));
        var apps = Group(processes, _previousCpu, elapsed, key => _paths[key], NameOf, windows ?? [], OwnSession, Environment.ProcessId);

        _previousTimes = times;
        _previousCpu = processes.ToDictionary(p => p.Key, p => p.CpuTicks);
        return new SystemSnapshot(Machine.ReadMemory(), cpu, processes.Count, apps) { KnowsFront = knowsFront };
    }

    private static double Percent(long part, long whole) => whole <= 0 ? 0 : Math.Clamp(100.0 * part / whole, 0, 100);

    /// <param name="elapsed">Processor time that passed on all cores together since <paramref name="previousCpu"/>.</param>
    /// <param name="windows">Process ids of the visible windows, front to back.</param>
    internal static List<AppUsage> Group(
        IReadOnlyList<ProcessSample> processes, IReadOnlyDictionary<ProcessKey, long> previousCpu, long elapsed,
        Func<ProcessKey, string?> pathOf, Func<string, string> nameOf, IReadOnlyList<int> windows, int ownSession, int ownId)
    {
        // The user clicked in Motewell, so the app they were using is the frontmost one behind it.
        int inFront = windows.FirstOrDefault(id => id != ownId, -1);
        var withWindow = windows.ToHashSet();
        var apps = new List<AppUsage>();
        foreach (var group in processes.Where(p => p.Key.Id != ownId).GroupBy(p => AppId(p, pathOf(p.Key), ownSession), StringComparer.OrdinalIgnoreCase))
        {
            var members = group.ToList();
            // A process that started since the last reading has no average yet.
            long ticks = members.Sum(p => previousCpu.TryGetValue(p.Key, out var before) ? Math.Max(0, p.CpuTicks - before) : 0);
            bool isWindows = group.Key == WindowsId;
            apps.Add(new AppUsage(
                group.Key,
                isWindows ? OperatingSystem.IsWindows() ? "Windows and services" : "System" : nameOf(group.Key),
                members.ConvertAll(p => p.Key),
                members.Sum(p => p.PrivateWorkingSet),
                Percent(ticks, elapsed),
                isWindows,
                members.Any(p => withWindow.Contains(p.Key.Id)),
                members.Any(p => p.Key.Id == inFront)));
        }
        return apps;
    }

    /// <summary>
    /// The program's path. Anything that is part of Windows, runs for another user or as a service, or does not let us
    /// see its path counts as Windows, which Motewell shows but never touches.
    /// </summary>
    private static string AppId(ProcessSample process, string? path, int ownSession) =>
        process.SessionId != ownSession || path is null || (OperatingSystem.IsWindows() && path.StartsWith(WindowsFolder, StringComparison.OrdinalIgnoreCase)) ? WindowsId : path;

    private string NameOf(string path)
    {
        if (_names.TryGetValue(path, out var known)) return known;
        if (!OperatingSystem.IsWindows()) return _names[path] = LinuxApps.Find(path)?.Name ?? Path.GetFileName(path);
        string? name = null;
        try { name = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return _names[path] = string.IsNullOrEmpty(name) ? Path.GetFileNameWithoutExtension(path) : name;
    }
}
