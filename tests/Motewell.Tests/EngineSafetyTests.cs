using System.Diagnostics;
using System.IO;
using Motewell.Core;
using Xunit;

namespace Motewell.Tests;

public sealed class EngineSafetyTests : IDisposable
{
    private readonly string _sandbox;

    public EngineSafetyTests()
    {
        _sandbox = Path.Combine(Path.GetTempPath(), "Motewell_Tests_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_sandbox);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_sandbox))
                Directory.Delete(_sandbox, recursive: true);
        }
        catch { /* best effort cleanup */ }
    }

    [Fact]
    public void PathGuard_BlocksCriticalRootsAndUserFolders()
    {
        var blocked = new[]
        {
            @"C:\",
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity", "brain"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity", "conversations"),
        };

        foreach (var path in blocked)
        {
            Assert.False(PathGuard.IsSafeTargetDirectory(path, out var reason), $"Expected {path} to be blocked.");
            Assert.False(string.IsNullOrWhiteSpace(reason));
        }
    }

    [Fact]
    public async Task ElectronCacheScan_CleansOnlyCaches_PreservesLoginsAndDatabases()
    {
        var appDir = Path.Combine(_sandbox, "MockElectronApp");
        var cacheData = Path.Combine(appDir, "Cache", "Cache_Data");
        var codeCache = Path.Combine(appDir, "Code Cache");
        var swCache = Path.Combine(appDir, "Service Worker", "CacheStorage");
        var swDb = Path.Combine(appDir, "Service Worker", "Database");
        var indexedDb = Path.Combine(appDir, "IndexedDB");
        var localStorage = Path.Combine(appDir, "Local Storage");
        var partCache = Path.Combine(appDir, "Partitions", "session1", "Cache");

        foreach (var d in new[] { cacheData, codeCache, swCache, swDb, indexedDb, localStorage, partCache })
            Directory.CreateDirectory(d);

        var junk1 = Path.Combine(cacheData, "f_00001");
        var junk2 = Path.Combine(codeCache, "bundle.jsc");
        var junk3 = Path.Combine(swCache, "media.bin");
        var junk4 = Path.Combine(partCache, "tile.png");

        var keep1 = Path.Combine(appDir, "Cookies");
        var keep2 = Path.Combine(appDir, "Preferences");
        var keep3 = Path.Combine(indexedDb, "messages.ldb");
        var keep4 = Path.Combine(localStorage, "auth_token.ldb");
        var keep5 = Path.Combine(swDb, "sw.db");

        File.WriteAllText(junk1, new string('a', 1024));
        File.WriteAllText(junk2, new string('b', 2048));
        File.WriteAllText(junk3, new string('c', 512));
        File.WriteAllText(junk4, new string('d', 256));

        foreach (var k in new[] { keep1, keep2, keep3, keep4, keep5 })
            File.WriteAllText(k, "IMPORTANT_DATA");

        var rule = new CleaningRule
        {
            Id = "test_electron",
            Name = "Mock Electron",
            Targets = [new RuleTarget { Path = appDir, Kind = TargetKind.ElectronCacheScan }]
        };

        var engine = new CleaningEngine();
        var scan = engine.ScanRule(rule);
        Assert.Equal(4, scan.FileCount);
        Assert.Equal(1024 + 2048 + 512 + 256, scan.TotalBytes);

        // Dry run deletes nothing
        var dry = await engine.CleanRulesAsync([rule], dryRun: true);
        Assert.Equal(4, dry.TotalFilesDeleted);
        Assert.True(File.Exists(junk1));

        // Real clean deletes ONLY junk, preserves ALL auth/DB files
        var real = await engine.CleanRulesAsync([rule], dryRun: false);
        Assert.Equal(4, real.TotalFilesDeleted);
        Assert.Equal(1024 + 2048 + 512 + 256, real.TotalBytesFreed);

        Assert.False(File.Exists(junk1));
        Assert.False(File.Exists(junk2));
        Assert.False(File.Exists(junk3));
        Assert.False(File.Exists(junk4));

        foreach (var k in new[] { keep1, keep2, keep3, keep4, keep5 })
            Assert.True(File.Exists(k), $"Protected file was deleted: {k}");
    }

    [Fact]
    public async Task CleaningEngine_SkipsJunctionsAndNeverDeletesTargetContents()
    {
        var cacheDir = Path.Combine(_sandbox, "CacheWithJunction");
        var preciousTarget = Path.Combine(_sandbox, "PreciousTarget");
        Directory.CreateDirectory(cacheDir);
        Directory.CreateDirectory(preciousTarget);

        var normalJunk = Path.Combine(cacheDir, "temp.tmp");
        var preciousFile = Path.Combine(preciousTarget, "important.txt");
        File.WriteAllText(normalJunk, "disposable");
        File.WriteAllText(preciousFile, "DO_NOT_DELETE");

        var junctionPath = Path.Combine(cacheDir, "linked_folder");
        using var proc = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionPath}\" \"{preciousTarget}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        });
        proc?.WaitForExit(5000);
        Assert.True(PathGuard.IsReparsePoint(junctionPath));

        var rule = new CleaningRule
        {
            Id = "test_junction",
            Name = "Junction Test",
            Targets = [new RuleTarget { Path = cacheDir, Kind = TargetKind.DirectoryContents, Recursive = true }]
        };

        var engine = new CleaningEngine();
        var scan = engine.ScanRule(rule);
        Assert.Equal(1, scan.FileCount);

        var report = await engine.CleanRulesAsync([rule], dryRun: false);
        Assert.Equal(1, report.TotalFilesDeleted);
        Assert.False(File.Exists(normalJunk));
        Assert.True(File.Exists(preciousFile), "Engine traversed a junction and deleted target file!");

        // Remove junction cleanly before sandbox teardown
        Directory.Delete(junctionPath, false);
    }

    [Fact]
    public async Task CleaningEngine_HandlesLockedFilesAndMinAgeMinutes()
    {
        var dir = Path.Combine(_sandbox, "TempAgeAndLock");
        Directory.CreateDirectory(dir);

        var oldFile = Path.Combine(dir, "old.tmp");
        var freshFile = Path.Combine(dir, "fresh.tmp");
        var lockedFile = Path.Combine(dir, "locked.tmp");

        File.WriteAllText(oldFile, "old_junk_data");
        File.SetCreationTimeUtc(oldFile, DateTime.UtcNow.AddHours(-2));
        File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddHours(-2));

        File.WriteAllText(freshFile, "just_created");
        File.SetLastWriteTimeUtc(freshFile, DateTime.UtcNow);

        File.WriteAllText(lockedFile, "in_use_by_app");
        File.SetCreationTimeUtc(lockedFile, DateTime.UtcNow.AddHours(-2));
        File.SetLastWriteTimeUtc(lockedFile, DateTime.UtcNow.AddHours(-2));

        var rule = new CleaningRule
        {
            Id = "test_temp",
            Name = "Temp Test",
            Targets = [new RuleTarget { Path = dir, Kind = TargetKind.DirectoryContents, Recursive = true, MinAgeMinutes = 15 }]
        };

        using var lockStream = new FileStream(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var engine = new CleaningEngine();
        var report = await engine.CleanRulesAsync([rule], dryRun: false);

        Assert.Equal(1, report.TotalFilesDeleted);
        Assert.Equal(1, report.TotalFilesSkippedLocked);
        Assert.False(File.Exists(oldFile));
        Assert.True(File.Exists(freshFile), "Fresh file younger than MinAgeMinutes should be kept.");
        Assert.True(File.Exists(lockedFile), "Locked file should remain intact.");
    }

    [Fact]
    public void Winapp2Importer_FiltersRiskyRulesAndMarksSafeRulesOptional()
    {
        var sampleCache = Path.Combine(_sandbox, "SampleAppCache");
        Directory.CreateDirectory(sampleCache);
        File.WriteAllText(Path.Combine(sampleCache, "a.log"), "log");

        var iniPath = Path.Combine(_sandbox, "Winapp2.ini");
        File.WriteAllText(iniPath, $"""
            [Sample App Logs *]
            Section=Applications
            DetectFile={sampleCache}
            FileKey1={sampleCache}|*.log|RECURSE

            [Browser Cookies *]
            Section=Browsers
            DetectFile={sampleCache}
            FileKey1={sampleCache}|*.*|RECURSE
            """);

        var parsed = Winapp2Importer.ParseFile(iniPath, onlyDetectedOnSystem: true);
        Assert.Single(parsed);
        Assert.Equal("Sample App Logs", parsed[0].Name);
        Assert.Equal(SafetyTier.Optional, parsed[0].SafetyTier);
        Assert.False(parsed[0].EnabledByDefault);
    }

    [Fact]
    public void BuiltInRulesJson_LoadsCleanlyWithUniqueIds()
    {
        var rulesPath = Path.Combine(AppContext.BaseDirectory, "rules.json");
        var repo = new RuleRepository(builtInRulesPath: rulesPath, appDataDir: _sandbox);
        var rules = repo.LoadAllRules(new UserSettings());

        Assert.True(rules.Count >= 18, $"Expected at least 18 built-in rules, got {rules.Count}");
        Assert.Equal(rules.Count, rules.Select(r => r.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }
}
