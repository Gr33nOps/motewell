using System.Diagnostics;
using Motewell.Core;
using Xunit;

namespace Motewell.Tests;

/// <summary>Only ever changes processes these tests started themselves.</summary>
public sealed class PerformanceTests
{
    private const int OwnSession = 1, OwnId = 999;
    private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    private static ProcessSample Sample(int id, long memory = 0, long cpu = 0, int session = OwnSession) => new(new ProcessKey(id, 100), $"p{id}", session, memory, cpu);

    private static Dictionary<string, AppUsage> Group(ProcessSample[] processes, Dictionary<int, string?> paths, Dictionary<int, long>? before = null, params int[] windows) =>
        SystemMonitor.Group(processes, (before ?? []).ToDictionary(b => new ProcessKey(b.Key, 100), b => b.Value), 1000, k => paths[k.Id], p => "name of " + p, windows, OwnSession, OwnId)
            .ToDictionary(a => a.Id);

    private static AppUsage App(string id, double cpu = 0, long mb = 100, bool windows = false, bool front = false, params ProcessKey[] processes) =>
        new(id, id, processes, mb << 20, cpu, windows, HasWindow: true, front);

    [Fact]
    public void Group_AddsUpProcessesOfOneProgram()
    {
        var apps = Group([Sample(1, 10, 500), Sample(2, 20, 300)], new() { [1] = @"C:\Apps\a.exe", [2] = @"c:\apps\A.exe" }, new() { [1] = 400, [2] = 250 });
        var app = Assert.Single(apps).Value;
        Assert.Equal((30, 15.0, 2), (app.MemoryBytes, app.CpuPercent, app.Processes.Count));
        Assert.StartsWith("name of", app.Name);
    }

    [Fact]
    public void Group_CountsNewProcessesOnlyFromTheNextReading()
    {
        // Its whole lifetime of CPU time would otherwise show up as a sudden peak.
        Assert.Equal(0, Group([Sample(1, cpu: 900)], new() { [1] = @"C:\a.exe" })[@"C:\a.exe"].CpuPercent);
    }

    [Fact]
    public void Group_TreatsWindowsServicesAndHiddenProcessesAsWindows()
    {
        var apps = Group(
            [Sample(1), Sample(2, session: 0), Sample(3), Sample(4), Sample(OwnId)],
            new() { [1] = Windows + @"\explorer.exe", [2] = @"C:\Apps\service.exe", [3] = null, [4] = Windows + @"Tools\app.exe", [OwnId] = @"C:\Motewell.exe" });
        Assert.Equal(3, apps[SystemMonitor.WindowsId].Processes.Count);
        Assert.True(apps[SystemMonitor.WindowsId].IsWindows);
        Assert.False(apps[Windows + @"Tools\app.exe"].IsWindows);
        Assert.Equal(2, apps.Count); // Motewell itself is not listed
    }

    [Fact]
    public void Group_FindsTheAppUsedBeforeMotewell()
    {
        var apps = Group([Sample(1), Sample(2), Sample(3)], new() { [1] = "a", [2] = "b", [3] = "c" }, null, OwnId, 2, 1);
        Assert.Equal((false, true, false), (apps["a"].IsInFront, apps["b"].IsInFront, apps["c"].IsInFront));
        Assert.Equal((true, true, false), (apps["a"].HasWindow, apps["b"].HasWindow, apps["c"].HasWindow));
    }

    [Fact]
    public void OnlyIdleAppsAreTrimmed()
    {
        var idle = MemoryCleaner.SelectIdle([App("idle"), App("busy", cpu: 5), App("front", front: true), App("windows", windows: true), App("tiny", mb: 2)]);
        Assert.Equal("idle", Assert.Single(idle).Id);
    }

    [Fact]
    public void OnlyBusyBackgroundAppsAreSlowed()
    {
        var heavy = new PriorityManager().SelectHeavy([App("idle"), App("busy", cpu: 5), App("front", cpu: 50, front: true), App("windows", cpu: 50, windows: true)]);
        Assert.Equal("busy", Assert.Single(heavy).Id);
    }

    [Theory]
    [InlineData(@"C:\Program Files\WindowsApps\OpenAI.Codex_26.1_x64__2p2nqsd0c76g0\app\Codex.exe", true)]
    [InlineData(@"C:\Users\a\AppData\Local\Programs\antigravity\resources\bin\language_server.exe", true)]
    [InlineData(@"C:\Users\a\.local\bin\claude.exe", true)]
    [InlineData(@"C:\Users\a\AppData\Local\Programs\LM Studio\LM Studio.exe", true)]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", false)]
    [InlineData(@"C:\Apps\Claudette\precursor.exe", false)]
    public void AiApps_AreNeverPickedAutomatically(string path, bool isAi)
    {
        Assert.Equal(isAi ? 0 : 1, MemoryCleaner.SelectIdle([App(path)]).Count);
        Assert.Equal(isAi ? 0 : 1, new PriorityManager().SelectHeavy([App(path, cpu: 50)]).Count);
    }

    [Theory]
    [InlineData(0, "There was no unused memory to free.")]
    [InlineData(-500, "There was no unused memory to free.")]
    [InlineData(1024, "Freed 1 GB of memory from 3 idle apps.")]
    public void Report_ClaimsOnlyWhatWasMeasured(int gainedMb, string expected)
    {
        var before = new MemoryStatus(16L << 30, 4L << 30);
        var report = new MemoryReport(before, before with { AvailableBytes = before.AvailableBytes + ((long)gainedMb << 20) }, 3, false, false);
        Assert.Equal(expected, MemoryCleaner.Describe(report));
        Assert.Equal(gainedMb > 0 ? "1 GB of RAM freed" : "RAM is already clean", MemoryCleaner.DescribeShort(report));
        var limited = MemoryCleaner.Describe(report with { FullDrive = "C:" });
        Assert.StartsWith(gainedMb > 0 ? expected + " The rest was left alone. Moving it out" : "Idle memory was left alone. Moving it out", limited);
    }

    [Fact]
    public void Read_SeesThisComputer()
    {
        var monitor = new SystemMonitor();
        monitor.Read();
        var snapshot = monitor.Read();
        Assert.InRange(snapshot.Memory.UsedBytes, 1L << 28, snapshot.Memory.TotalBytes);
        Assert.InRange(snapshot.CpuPercent, 0, 100);
        Assert.True(snapshot.Apps.Single(a => a.IsWindows).Processes.Count > 10);
    }

    [Theory]
    [InlineData(200, long.MaxValue, null)] // plenty of room: the page file may grow
    [InlineData(12, 3L << 30, "C:")]
    public void FullDrive_LimitsWhatIsMovedToThePageFile(long freeGb, long expected, string? drive)
    {
        var drives = new[] { new DriveSpaceInfo { Name = "C:", TotalBytes = 238L << 30, FreeBytes = freeGb << 30 } };
        var (bytes, tight) = MemoryCleaner.Budget([new PageFile("C:", 5L << 30, 1L << 30)], drives);
        Assert.InRange(bytes, expected - 100, expected);
        Assert.Equal(drive, tight);
        Assert.Equal(0, MemoryCleaner.Budget([new PageFile("C:", 5L << 30, 5L << 30)], [new DriveSpaceInfo { Name = "C:", TotalBytes = 238L << 30, FreeBytes = 1 }]).Bytes);
        Assert.Equal(long.MaxValue, MemoryCleaner.Budget([], drives).Bytes); // no page file, nothing to grow
    }

    [Fact]
    public void Fit_StaysWithinTheBudget() =>
        Assert.Equal(["big", "small"], MemoryCleaner.Fit([App("small", mb: 50), App("medium", mb: 200), App("big", mb: 300)], 400L << 20).Select(a => a.Id));

    [Fact]
    public void ReadPageFiles_IsPlausible() =>
        Assert.All(ProcessNative.ReadPageFiles(), f => { Assert.Matches("^[A-Z]:$", f.Drive); Assert.InRange(f.UsedBytes, 0, f.TotalBytes); });

    private static Process StartChild() =>
        Process.Start(new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;

    private static ProcessKey KeyOf(Process process) => ProcessNative.ReadProcesses().Single(p => p.Key.Id == process.Id).Key;

    [Fact]
    public void ReadProcesses_AgreesWithDotNet()
    {
        using var child = StartChild();
        try
        {
            var sample = ProcessNative.ReadProcesses().Single(p => p.Key.Id == child.Id);
            Assert.Equal("PING.EXE", sample.Name, ignoreCase: true);
            Assert.Equal(child.SessionId, sample.SessionId);
            Assert.Equal(child.StartTime.ToFileTime(), sample.Key.StartTime);
            Assert.InRange(sample.PrivateWorkingSet, 1, child.WorkingSet64 * 2);
            Assert.EndsWith("ping.exe", ProcessNative.GetPath(sample.Key), StringComparison.OrdinalIgnoreCase);
            Assert.True(ProcessNative.Trim(sample.Key));
        }
        finally { child.Kill(); }
    }

    [Fact]
    public void SlowingDown_IsUndone()
    {
        using var child = StartChild();
        try
        {
            child.PriorityClass = ProcessPriorityClass.AboveNormal;
            var app = App("child", processes: KeyOf(child));
            var manager = new PriorityManager();
            Assert.True(manager.Lower(app));
            Assert.True(manager.IsLowered("CHILD"));
            Assert.Equal(ProcessNative.BelowNormalPriority, ProcessNative.GetPriority(app.Processes[0]));

            manager.RestoreAll([app]);
            Assert.False(manager.IsLowered("child"));
            Assert.Equal(0x8000u, ProcessNative.GetPriority(app.Processes[0])); // above normal, as before
        }
        finally { child.Kill(); }
    }

    [Fact]
    public void ReusedProcessId_IsNotTouched()
    {
        using var child = StartChild();
        try
        {
            var stale = KeyOf(child) with { StartTime = 1 };
            Assert.False(ProcessNative.End(stale));
            Assert.False(ProcessNative.Trim(stale));
            Assert.Null(ProcessNative.SetPriority(stale, ProcessNative.BelowNormalPriority));
            Assert.False(child.HasExited);
        }
        finally { child.Kill(); }
    }

    [Fact]
    public void End_StopsTheApp_ButNeverWindows()
    {
        using var child = StartChild();
        try
        {
            var key = KeyOf(child);
            Assert.False(AppCloser.End(App("windows", windows: true, processes: key)));
            Assert.False(child.HasExited);
            Assert.True(AppCloser.End(App("child", processes: key)));
            Assert.True(child.WaitForExit(2000));
        }
        finally { if (!child.HasExited) child.Kill(); }
    }
}
