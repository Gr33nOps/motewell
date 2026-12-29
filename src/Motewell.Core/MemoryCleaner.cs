using System.Runtime.Versioning;

namespace Motewell.Core;

public sealed record MemoryReport(MemoryStatus Before, MemoryStatus After, int AppsTrimmed, bool FileCacheCleared, bool FileCacheFailed, string? FullDrive = null)
{
    public long GainedBytes => Math.Max(0, After.AvailableBytes - Before.AvailableBytes);
}

/// <summary>
/// Makes apps hand back memory they hold but are not using. Nothing is closed and no data is lost: an app that needs
/// a page again reads it back, which is why busy apps are left alone.
/// </summary>
[SupportedOSPlatform("windows")]
public static class MemoryCleaner
{
    /// <summary>Share of the whole processor above which an app counts as working.</summary>
    public const double BusyPercent = 1;
    private const long WorthTrimming = 10L << 20;

    internal static List<AppUsage> SelectIdle(IEnumerable<AppUsage> apps) =>
        apps.Where(a => !a.IsWindows && !a.IsInFront && !AiApps.Contains(a.Id) && a.CpuPercent < BusyPercent && a.MemoryBytes >= WorthTrimming).ToList();

    /// <summary>
    /// How much may be moved out. Windows writes such memory to the page file, and makes that file bigger when it runs
    /// full. On a drive that is low on space that would cost the user the very space Motewell is meant to win.
    /// </summary>
    internal static (long Bytes, string? Drive) Budget(IReadOnlyList<PageFile> pageFiles, IReadOnlyList<DriveSpaceInfo> drives)
    {
        var tight = pageFiles.FirstOrDefault(f => drives.Any(d => d.Name.Equals(f.Drive, StringComparison.OrdinalIgnoreCase) && (d.IsWarning || d.IsCritical)));
        if (tight is null) return (long.MaxValue, null);
        // Windows starts growing the file before it is completely full.
        return (Math.Max(0, pageFiles.Sum(f => f.TotalBytes / 100 * 80 - f.UsedBytes)), tight.Drive);
    }

    /// <summary>The largest apps that fit together.</summary>
    internal static List<AppUsage> Fit(IEnumerable<AppUsage> apps, long budget)
    {
        var chosen = new List<AppUsage>();
        foreach (var app in apps.OrderByDescending(a => a.MemoryBytes))
        {
            if (app.MemoryBytes > budget) continue;
            budget -= app.MemoryBytes;
            chosen.Add(app);
        }
        return chosen;
    }

    /// <summary>The apps that would be trimmed, and the drive that limits them if there is one.</summary>
    public static (List<AppUsage> Chosen, string? FullDrive) Choose(SystemSnapshot snapshot)
    {
        var idle = SelectIdle(snapshot.Apps);
        var (budget, drive) = Budget(ProcessNative.ReadPageFiles(), WindowsNative.GetFixedDrives());
        var chosen = Fit(idle, budget);
        return (chosen, chosen.Count < idle.Count ? drive : null);
    }

    /// <summary>Needs a snapshot with a processor average, so not the very first one of a monitor.</summary>
    public static async Task<MemoryReport> FreeAsync(SystemSnapshot snapshot, bool clearFileCache, CancellationToken ct = default)
    {
        return await Task.Run(async () =>
        {
            var (chosen, fullDrive) = Choose(snapshot);
            var before = ProcessNative.ReadMemory();
            int trimmed = 0;
            foreach (var app in chosen)
            {
                ct.ThrowIfCancellationRequested();
                if (app.Processes.Count(ProcessNative.Trim) > 0) trimmed++;
            }

            bool cleared = false;
            if (WindowsNative.IsAdministrator())
            {
                if (clearFileCache) cleared = ProcessNative.ClearFileCache();
                else ProcessNative.WriteModifiedPages();
            }

            // Windows moves the pages in the background, so an immediate reading would be too low.
            await Task.Delay(1500, ct);
            return new MemoryReport(before, ProcessNative.ReadMemory(), trimmed, cleared, clearFileCache && !cleared, fullDrive);
        }, ct);
    }

    public static async Task<SystemSnapshot> MeasureAsync(SystemMonitor monitor, CancellationToken ct = default)
    {
        await Task.Run(monitor.Read, ct);
        await Task.Delay(1000, ct);
        return await Task.Run(monitor.Read, ct);
    }

    /// <summary>For the window, where one short line has to do.</summary>
    public static string DescribeShort(MemoryReport report) =>
        report.GainedBytes >= Noise ? $"{ByteFormatter.Format(report.GainedBytes)} of RAM freed"
        : report.FullDrive is { } drive ? $"{drive} is too full. Clean storage first."
        : "RAM is already clean";

    // Below this the difference is ordinary fluctuation, not something Motewell did.
    private const long Noise = 20L << 20;

    public static string Describe(MemoryReport report)
    {
        var text = report.GainedBytes < Noise
            ? "There was no unused memory to free."
            : $"Freed {ByteFormatter.Format(report.GainedBytes)} of memory from {report.AppsTrimmed} idle {(report.AppsTrimmed == 1 ? "app" : "apps")}.";
        if (report.FullDrive is { } drive)
        {
            var reason = $"it out would make the page file on {drive} bigger, and that drive is low on space.";
            text = $"{(report.GainedBytes < Noise ? "Idle memory" : text + " The rest")} was left alone. Moving {reason}";
        }
        if (report.FileCacheCleared) text += " The file cache is empty.";
        if (report.FileCacheFailed) text += " The file cache could not be cleared.";
        return text;
    }
}

/// <summary>Lets the app in use go first by lowering the priority of others. Undone by <see cref="Restore"/>.</summary>
public sealed class PriorityManager
{
    /// <summary>Share of the whole processor above which a background app is worth slowing down.</summary>
    public const double HeavyPercent = 3;
    private readonly Dictionary<string, Dictionary<ProcessKey, object>> _lowered = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<string> LoweredApps => _lowered.Keys;
    public bool IsLowered(string appId) => _lowered.ContainsKey(appId);

    public List<AppUsage> SelectHeavy(IEnumerable<AppUsage> apps) =>
        apps.Where(a => !a.IsWindows && !a.IsInFront && !AiApps.Contains(a.Id) && a.CpuPercent >= HeavyPercent && !IsLowered(a.Id)).ToList();

    public bool Lower(AppUsage app)
    {
        if (app.IsWindows) return false;
        var before = _lowered.GetValueOrDefault(app.Id) ?? [];
        foreach (var process in app.Processes.Where(p => !before.ContainsKey(p)))
        {
            if (Slow(process) is { } state) before[process] = state;
        }
        if (before.Count == 0) return false;
        _lowered[app.Id] = before;
        return true;
    }

    private const uint IdlePriority = 0x40;

    /// <summary>Returns what is needed to undo it: the priority on Windows, the processor cores on Linux.</summary>
    private static object? Slow(ProcessKey process)
    {
        if (!OperatingSystem.IsWindows()) return LinuxProcesses.Slow(process);
        // One that already runs lower than this chose so itself.
        if (ProcessNative.GetPriority(process) is 0 or IdlePriority) return null;
        return ProcessNative.SetPriority(process, ProcessNative.BelowNormalPriority);
    }

    private static void Undo(ProcessKey process, object? before)
    {
        if (!OperatingSystem.IsWindows())
        {
            if (before is byte[] cores) LinuxProcesses.Restore(process, cores);
            else LinuxProcesses.RestoreInherited(process);
        }
        else if (before is uint priority)
        {
            ProcessNative.SetPriority(process, priority);
        }
        else if (ProcessNative.GetPriority(process) == ProcessNative.BelowNormalPriority)
        {
            ProcessNative.SetPriority(process, ProcessNative.NormalPriority);
        }
    }

    /// <param name="current">The app now. Processes it started meanwhile inherited the low priority.</param>
    public void Restore(string appId, AppUsage? current = null)
    {
        if (!_lowered.Remove(appId, out var before)) return;
        foreach (var (process, state) in before) Undo(process, state);
        foreach (var process in current?.Processes.Where(p => !before.ContainsKey(p)) ?? []) Undo(process, null);
    }

    /// <summary>Drops apps that closed, so one opened again later starts as a normal one.</summary>
    public void Forget(IReadOnlyCollection<AppUsage> running)
    {
        var processes = running.SelectMany(a => a.Processes).ToHashSet();
        foreach (var id in _lowered.Where(l => !l.Value.Keys.Any(processes.Contains)).Select(l => l.Key).ToList()) _lowered.Remove(id);
    }

    public void RestoreAll(IReadOnlyCollection<AppUsage> apps)
    {
        foreach (var id in _lowered.Keys.ToList()) Restore(id, apps.FirstOrDefault(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase)));
    }
}

public static class AppCloser
{
    /// <summary>Closes the app's windows as if the user had. Returns whether it is gone afterwards.</summary>
    [SupportedOSPlatform("windows")]
    public static async Task<bool> CloseAsync(AppUsage app, CancellationToken ct = default)
    {
        if (app.IsWindows) return false;
        var ids = app.Processes.Select(p => p.Id).ToHashSet();
        foreach (var (window, _) in ProcessNative.ReadWindows().Where(w => ids.Contains(w.ProcessId))) ProcessNative.AskToClose(window);
        for (int i = 0; i < 25; i++)
        {
            await Task.Delay(200, ct);
            if (!await Task.Run(() => IsRunning(app), ct)) return true;
        }
        return false;
    }

    public static bool End(AppUsage app) => !app.IsWindows &&
        (OperatingSystem.IsWindows() ? app.Processes.Count(ProcessNative.End) > 0 && !IsRunning(app) : LinuxProcesses.End(app.Processes));

    private static bool IsRunning(AppUsage app)
    {
        var keys = app.Processes.ToHashSet();
        return Machine.ReadProcesses().Any(p => keys.Contains(p.Key));
    }
}
