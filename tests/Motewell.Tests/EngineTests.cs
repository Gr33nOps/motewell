using System.IO;
using Motewell.Core;
using Xunit;

namespace Motewell.Tests;

public sealed class EngineTests : TestSandbox
{
    private static readonly TimeSpan TwoDays = TimeSpan.FromDays(2);

    [Fact]
    public async Task IgnoresOverlap_CountsEachFileOnce()
    {
        Write(@"temp\a.bin", 100);
        Write(@"temp\sub\b.bin", 1000);
        CleaningRule[] rules =
        [
            Rule("outer", Contents(In("temp")), Contents(In(OperatingSystem.IsWindows() ? "TEMP" : "temp") + Path.DirectorySeparatorChar)),
            Rule("inner", Contents(In("temp", "sub"))),
            Rule("same", Contents(In("temp")))
        ];

        var scan = await Engine().ScanAllAsync(rules);

        Assert.Equal([100, 1000, 0], scan.Select(s => s.TotalBytes));
        Assert.Contains("already covered by \"outer\"", scan[2].Notes.Single());
        Assert.Equal(1100, (await Engine().CleanRulesAsync(rules, dryRun: true)).TotalBytesFreed);
    }

    [Fact]
    public async Task UntickedRule_ProtectsItsFolderInsideACleanedOne()
    {
        var junk = Write(@"temp\a.bin");
        var kept = Write(@"temp\sub\b.bin");
        var outer = Rule("outer", Contents(In("temp")));
        var inner = Rule("inner", Contents(In("temp", "sub")));

        await Engine().CleanRulesAsync([outer], dryRun: false, knownRules: [outer, inner]);

        Assert.False(File.Exists(junk));
        Assert.True(File.Exists(kept));
    }

    [Fact]
    public async Task Cancelling_StillReportsWhatWasDeleted()
    {
        for (int i = 0; i < 3; i++) Write($@"r{i}\file.bin", 100);
        using var cancel = new CancellationTokenSource();
        var progress = new Callback(p => { if (p.Done == 1) cancel.Cancel(); });

        var report = await Engine().CleanRulesAsync(Enumerable.Range(0, 3).Select(i => Rule($"r{i}", Contents(In($"r{i}")))), false, progress, cancel.Token);

        Assert.True(report.WasCancelled);
        Assert.Equal(100, report.TotalBytesFreed);
        Assert.False(File.Exists(In("r0", "file.bin")));
        Assert.True(File.Exists(In("r1", "file.bin")));
    }

    private sealed class Callback(Action<(int Done, int Total, string Name, long Freed)> action) : IProgress<(int, int, string, long)>
    {
        public void Report((int, int, string, long) value) => action(value);
    }

    [Fact]
    public async Task ScanCancels()
    {
        Write(@"a\b.bin");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Engine().ScanAllAsync([Rule("a", Contents(In("a")))], ct: cancel.Token));
    }

#if !LINUX // LinuxTests has its own version: creation dates cannot be set there
    [Fact]
    public async Task MinAge_KeepsFreshlyUnpackedFilesWithOldModificationDates()
    {
        var old = Write(@"temp\old.tmp", age: TwoDays);
        var unpacked = Write(@"temp\setup.dll");
        File.SetLastWriteTimeUtc(unpacked, DateTime.UtcNow.AddYears(-3)); // created just now
        var target = Contents(In("temp"));
        target.MinAgeMinutes = 1440;

        await Clean(Rule("temp", target));

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(unpacked));
    }
#endif

    [Fact]
    public async Task MinAge_KeepsNewEmptyFolders_RemovesOldOnes()
    {
        Directory.CreateDirectory(In("temp", "new"));
        Directory.CreateDirectory(In("temp", "old"));
        SetAge(In("temp", "old"), TwoDays);
        var target = Contents(In("temp"));
        target.MinAgeMinutes = 1440;

        await Clean(Rule("temp", target));

        Assert.True(Directory.Exists(In("temp", "new")));
        Assert.False(Directory.Exists(In("temp", "old")));
    }

#if !LINUX // Windows file names, attributes and locks
    [Fact]
    public async Task DeletesReadOnlyHiddenSystemLongAndOddlyNamedFiles_AndEmptiedFolders()
    {
        File.SetAttributes(Write(@"c\ro.bin"), FileAttributes.ReadOnly);
        File.SetAttributes(Write(@"c\hidden.bin"), FileAttributes.Hidden | FileAttributes.System);
        var deep = PathGuard.ToExtended(In("c", string.Join('\\', Enumerable.Repeat(new string('x', 60), 6))));
        Directory.CreateDirectory(deep);
        File.WriteAllText(Path.Combine(deep, "long.bin"), "x");
        Assert.True(deep.Length > 300);
        // Win32 would silently read "name." as "name".
        File.WriteAllText(PathGuard.ToExtended(In("c")) + @"\name.", "x");

        var report = await Clean(Rule("c", Contents(In("c"))));

        Assert.Equal(4, report.TotalFilesDeleted);
        Assert.Equal(0, report.TotalFilesSkippedLocked);
        Assert.True(Directory.Exists(In("c")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(In("c")));
    }

    [Fact]
    public async Task LockedReadOnlyFile_KeepsItsAttribute()
    {
        var file = Write(@"c\locked.bin");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        using var hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);

        var report = await Clean(Rule("c", Contents(In("c"))));

        Assert.Equal(1, report.TotalFilesSkippedLocked);
        Assert.True((File.GetAttributes(file) & FileAttributes.ReadOnly) != 0);
    }
#endif

    [Fact]
    public async Task KeepsAndCountsUserDataByName()
    {
        Write(@"c\junk.bin");
        Write(@"c\Cookies");
        Write(@"c\places.sqlite");
        Write(@"c\IndexedDB\chat.ldb");

        var report = await Clean(Rule("c", Contents(In("c"))));

        Assert.Equal(1, report.TotalFilesDeleted);
        Assert.Equal(3, report.Items[0].FilesSkippedProtected);
        Assert.True(File.Exists(In("c", "IndexedDB", "chat.ldb")));
    }

    [Fact]
    public async Task RunningApp_KeepsSiteStorage_AndTargetsThatNeedItClosed()
    {
        Write(@"app\Cache\Cache_Data\f", 1);
        var site = Write(@"app\Service Worker\CacheStorage\x", 10);
        var script = Write(@"app\Service Worker\ScriptCache\x", 100);
        Write(@"media\m", 1000);
        var rule = Rule("app", new RuleTarget { Path = In("app"), Kind = TargetKind.ElectronCacheScan }, new RuleTarget { Path = In("media"), RequireAppClosed = true });
        rule.Apps["My App"] = ["myapp"];

        var open = Engine("MyApp").ScanRule(rule);
        Assert.Equal(1, open.TotalBytes);
        Assert.Equal(["My App"], open.RunningApps);
        Assert.Contains("while My App is open", open.Notes.Single());
        Assert.Equal(1011, Engine().ScanRule(rule).TotalBytes);

        await Engine("myapp").CleanRulesAsync([rule], false);
        Assert.True(File.Exists(site));
        await Engine().CleanRulesAsync([rule], false);
        Assert.False(File.Exists(site));
        Assert.True(File.Exists(script)); // referenced by Service Worker\Database
    }

#if !LINUX
    [Fact]
    public async Task UnpackedApps_GoOnceOld_UnlessTheAppIsOpen()
    {
        var day = TimeSpan.FromDays(2);
        var old = Write(@"temp\.net\Closed\v1\a.dll", 10, day);
        var fresh = Write(@"temp\.net\Closed\v2\a.dll", 100);
        var open = Write(@"temp\.net\Open\v1\a.dll", 1000, day);
        var other = Write(@"temp\left.tmp", 1, day);
        var rule = Rule("t",
            new RuleTarget { Path = In("temp"), MinAgeMinutes = 1440 },
            new RuleTarget { Path = In("temp", ".net"), Kind = TargetKind.UnpackedApps, MinAgeMinutes = 1440 });
        rule.ExcludeNames = [".net"];

        var scan = Engine("open").ScanRule(rule);
        Assert.Equal(11, scan.TotalBytes);
        Assert.Contains("while Open is open", scan.Notes.Single());

        await Engine("open").CleanRulesAsync([rule], false);
        Assert.False(File.Exists(old));
        Assert.False(File.Exists(other));
        Assert.True(File.Exists(fresh));
        Assert.True(File.Exists(open));
    }

    [Fact]
    public void FoldersInUse_FindsWhereARunningProgramLoadedItsFiles()
    {
        // Its own name: another test run on this computer must not count.
        var name = "toy" + Guid.NewGuid().ToString("N")[..8];
        var program = In("unpacked", "version", name + ".exe");
        Directory.CreateDirectory(Path.GetDirectoryName(program)!);
        File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), program);
        using var toy = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(program, "-n 30 127.0.0.1") { CreateNoWindow = true, RedirectStandardOutput = true })!;
        try
        {
            IReadOnlySet<string>? found = null;
            // A program that is still starting has no list of files yet.
            Assert.True(SpinWait.SpinUntil(() => (found = RunningApps.FoldersInUse(name, In("unpacked"))) is not null, 5000));
            Assert.Equal([In("unpacked", "version")], found!, StringComparer.OrdinalIgnoreCase);
            Assert.Null(RunningApps.FoldersInUse(name, In("elsewhere")));
        }
        finally
        {
            toy.Kill();
            toy.WaitForExit(3000);
        }
    }
#endif

    [Fact]
    public void Browsers_NeverLoseOfflineWebAppData()
    {
        Write(@"p\Service Worker\CacheStorage\song", 10);
        Write(@"p\Code Cache\js", 1);
        Assert.Equal(1, Engine().ScanRule(Rule("b", new RuleTarget { Path = In("p"), Kind = TargetKind.ElectronCacheScan, KeepSiteStorage = true })).TotalBytes);
    }

    [Fact]
    public async Task PatternTargets_AcceptSeveralPatterns_AndKeepFolders()
    {
        Write(@"d\a.log");
        Write(@"d\sub\b.TMP");
        var keep = Write(@"d\sub\c.txt");
        Directory.CreateDirectory(In("d", "empty"));

        var report = await Clean(Rule("d", new RuleTarget { Path = In("d"), Kind = TargetKind.FilePattern, Pattern = "*.log; *.tmp" }));

        Assert.Equal(2, report.TotalFilesDeleted);
        Assert.True(File.Exists(keep));
        Assert.True(Directory.Exists(In("d", "empty")));
    }

    [Fact]
    public void Scan_IsCorrectAcrossManyFolders()
    {
        for (int i = 0; i < 200; i++) Write($@"big\{i % 10}\{i}\f.bin", 7);
        var scan = Engine().ScanRule(Rule("big", Contents(In("big"))));
        Assert.Equal((1400, 200), (scan.TotalBytes, scan.FileCount));
    }

    [Fact]
    public void Expand_HandlesVariablesWildcardsAndNonsense()
    {
        Write(@"apps\one\cache\f");
        Write(@"apps\two\cache\f");
        Directory.CreateDirectory(In("apps", "three"));
        Junction(@"apps\link", In("apps", "one"));

        Assert.Equal([In("apps", "one", "cache"), In("apps", "two", "cache")], CleaningEngine.ExpandPathPattern(In("apps", "*", "cache")).Order());
        Assert.Empty(CleaningEngine.ExpandPathPattern(@"%SWEEPCLEAN_NOT_SET%\cache"));
        Assert.Empty(CleaningEngine.ExpandPathPattern("cache"));
        Assert.Empty(CleaningEngine.ExpandPathPattern(""));

        Directory.CreateDirectory(In("100% cache"));
        Assert.Single(CleaningEngine.ExpandPathPattern(In("100% cache")));
    }

    [Fact]
    public void MissingFolder_IsNotAnError()
    {
        var scan = Engine().ScanRule(Rule("x", Contents(In("nope"))));
        Assert.Equal(0, scan.FileCount);
        Assert.Empty(scan.Notes);
    }
}
