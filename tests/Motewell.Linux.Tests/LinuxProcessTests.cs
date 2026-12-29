using System.Diagnostics;
using Motewell.Core;
using Xunit;

namespace Motewell.Tests;

/// <summary>Only ever changes processes these tests started themselves.</summary>
public sealed class LinuxProcessTests : TestSandbox
{
    private static Process StartChild(string program = "sleep", params string[] args) => Process.Start(program, args.Length > 0 ? args : ["60"]);
    private static ProcessKey KeyOf(Process process) => LinuxProcesses.ReadProcesses().Single(p => p.Key.Id == process.Id).Key;
    private static AppUsage App(bool system = false, params ProcessKey[] processes) => new("child", "child", processes, 1, 50, system, false, false);

    [Fact]
    public void ReadsProcessLines()
    {
        var stat = "42 (a (b) c) S 7 1 1 0 -1 4194304 1 0 0 0 30 12 0 0 20 0 1 0 5555 1 1";
        Assert.Equal(new ProcessSample(new ProcessKey(42, 5555), "a (b) c", 0, 0, 42, 7), LinuxProcesses.ParseStat(42, stat));
        Assert.Null(LinuxProcesses.ParseStat(42, stat.Replace(") S", ") Z")));
        Assert.Equal((90, 200), LinuxProcesses.ParseCpuTimes("cpu  50 10 20 100 10 5 5 0 7 0"));
    }

    [Theory]
    [InlineData("/usr/bin/gnome-shell", true)]
    [InlineData("/usr/bin/plasmashell", true)]
    [InlineData("/usr/libexec/gvfsd", true)]
    [InlineData("/usr/bin/bash", true)]
    [InlineData("/usr/lib/firefox/firefox", false)]
    [InlineData("/opt/google/chrome/chrome", false)]
    public void TheDesktopItself_IsNotAnApp(string path, bool isSystem) => Assert.Equal(isSystem, LinuxProcesses.IsSystemProgram(path));

    [Fact]
    public void Read_SeesThisComputer_AndLeavesOutWhatStartedMotewell()
    {
        using var child = StartChild();
        try
        {
            var monitor = new SystemMonitor();
            monitor.Read();
            var snapshot = monitor.Read();
            Assert.InRange(snapshot.CpuPercent, 0, 100);
            Assert.InRange(snapshot.Memory.UsedBytes, 1, snapshot.Memory.TotalBytes);
            Assert.False(snapshot.KnowsFront); // no desktop here
            Assert.Contains(snapshot.Apps.Where(a => !a.IsWindows), a => a.Processes.Any(p => p.Id == child.Id));
            var self = LinuxProcesses.ReadProcesses().Single(p => p.Key.Id == Environment.ProcessId);
            Assert.DoesNotContain(snapshot.Apps.Where(a => !a.IsWindows), a => a.Processes.Any(p => p.Id == self.ParentId));
        }
        finally { child.Kill(); }
    }

    [Fact]
    public void SlowingDown_IsUndone()
    {
        if (Environment.ProcessorCount < 2) return;
        using var child = StartChild();
        try
        {
            string Cores() => File.ReadLines($"/proc/{child.Id}/status").Single(l => l.StartsWith("Cpus_allowed:"));
            var before = Cores();
            var app = App(processes: KeyOf(child));
            var manager = new PriorityManager();
            Assert.True(manager.Lower(app));
            Assert.NotEqual(before, Cores());
            manager.RestoreAll([app]);
            Assert.Equal(before, Cores());
        }
        finally { child.Kill(); }
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0 }, new byte[] { 0xC0, 0 })]
    [InlineData(new byte[] { 0x03, 0 }, new byte[] { 0x02, 0 })]
    [InlineData(new byte[] { 0x01, 0 }, null)]
    public void SlowedApps_KeepAQuarterOfTheCores(byte[] all, byte[]? expected) => Assert.Equal(expected, LinuxProcesses.Quarter(all));

    [Fact]
    public void ReusedProcessId_IsNotTouched()
    {
        using var child = StartChild();
        try
        {
            var stale = KeyOf(child) with { StartTime = 1 };
            Assert.False(LinuxProcesses.End([stale]));
            Assert.Null(LinuxProcesses.Slow(stale));
            Assert.False(child.HasExited);
        }
        finally { child.Kill(); }
    }

    [Theory]
    [InlineData("exec sleep 60")]
    [InlineData("trap '' TERM; while true; do sleep 0.1; done")] // does not want to
    public void End_StopsTheApp_ButNeverTheSystem(string script)
    {
        using var child = StartChild("bash", "-c", script);
        try
        {
            Thread.Sleep(200);
            var key = KeyOf(child);
            Assert.False(AppCloser.End(App(system: true, key)));
            Assert.False(child.HasExited);
            Assert.True(AppCloser.End(App(processes: key)));
        }
        finally { if (!child.HasExited) child.Kill(); }
    }

    [Fact]
    public void MenuEntries_GiveNames()
    {
        Directory.CreateDirectory(In("applications"));
        File.WriteAllText(In("applications", "a.desktop"), "[Desktop Entry]\nName=Fire Fox\nName[de]=Feuer\nExec=env A=1 /usr/lib/fire/fire %u\nIcon=fire\n[Desktop Action x]\nName=Other\n");
        File.WriteAllText(In("applications", "b.desktop"), "[Desktop Entry]\nName=Hidden\nExec=hidden\nNoDisplay=true\n");
        var entries = LinuxApps.Read([Sandbox]);
        Assert.Equal(new LinuxApps.Entry("Fire Fox", "fire"), entries["fire"]);
        Assert.False(entries.ContainsKey("hidden"));
    }
}
