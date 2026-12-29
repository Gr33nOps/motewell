using System.Diagnostics;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Motewell.Core;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Motewell.Tests;

public sealed class LinuxTests : TestSandbox
{
    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static readonly TimeSpan Months = TimeSpan.FromDays(60);
    private static RuleTarget Aged(string path) => new() { Path = path, MinAgeMinutes = 1440 };

    // ---- What may never be cleaned

    public static TheoryData<string> Protected() => new(
        "/", "/usr", "/usr/share/x", "/etc/x/y", "/var/lib/x", "/var/log/x", "/var/cache/apt", "/opt/app/cache", "/home", "/home/someone-else/.cache/x", "/root2",
        "/proc/1", "/run/user/1000/x", "/mnt/disk", "/snap/x/y", "/boot/x",
        Home, Home + "/.cache", Home + "/.config", Home + "/.config/app", Home + "/.local", Home + "/.local/share", Home + "/.local/share/app",
        Home + "/.ssh", Home + "/.gnupg/x", Home + "/.mozilla/firefox/a/cache2", Home + "/.local/share/keyrings/x", Home + "/.local/share/Trash/files",
        Home + "/Documents", Home + "/.var/app/org.app", Home + "/snap/app", Home + "/.claude/projects", Home + "/.codex/.sandbox", Home + "/.config/opencode/x",
        "/tmp/../etc/x/y", "relative/x");

    [Theory]
    [MemberData(nameof(Protected))]
    public void RefusesProtectedPaths(string path)
    {
        Assert.False(PathGuard.IsSafeTargetDirectory(path, out var reason), path);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Fact]
    public void AllowsDisposableFolders()
    {
        foreach (var path in new[] { "/tmp", "/var/tmp", Sandbox, Home + "/.cache/thumbnails", Home + "/.config/Claude/Cache", Home + "/.npm/_cacache", "/mnt/disk/my/cache", "/data/cache" })
            Assert.True(PathGuard.IsSafeTargetDirectory(path, out var reason), $"{path}: {reason}");
    }

    [Fact]
    public void AppFolders_MayBeSearched_ButNeverCleanedWhole()
    {
        var folder = Home + "/.config/Code";
        Assert.True(PathGuard.TryResolveTarget(folder, out _, out _, searchOnly: true));
        Assert.False(PathGuard.IsSafeTargetDirectory(folder, out _));
        Assert.False(PathGuard.TryResolveTarget(Home + "/.config", out _, out _, searchOnly: true));
        Assert.False(PathGuard.TryResolveTarget(Home + "/.ssh/x", out _, out _, searchOnly: true));
    }

    [Fact]
    public async Task Links_AreNeitherFollowedNorDeleted()
    {
        var precious = Write(@"precious\a.txt");
        Write(@"cache\junk");
        File.CreateSymbolicLink(In("cache", "file"), precious);
        Directory.CreateSymbolicLink(In("cache", "folder"), In("precious"));

        await Clean(Rule("c", Contents(In("cache"))));

        Assert.True(File.Exists(precious));
        Assert.False(File.Exists(In("cache", "junk")));
        Assert.True(Directory.Exists(In("cache", "folder")));
    }

    // ---- Running programs

    [Fact]
    public async Task CacheInUse_IsSkippedWhole_EvenForAnUnknownApp()
    {
        var open = Write(@"cache\index");
        var other = Write(@"cache\data");
        using (new FileStream(open, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var report = await Clean(Rule("c", Contents(In("cache"))));
            Assert.Equal(0, report.TotalFilesDeleted);
            Assert.Contains("Skipped while in use", report.Items[0].Warnings.Single());
        }
        await Clean(Rule("c", Contents(In("cache"))));
        Assert.False(File.Exists(other));
    }

    [Fact]
    public async Task TemporaryFolder_KeepsEverythingNextToAnOpenFile()
    {
        var open = Write(@"temp\app\deep\open", age: Months);
        var beside = Write(@"temp\app\beside", age: Months);
        var junk = Write(@"temp\other\junk", age: Months);
        using var hold = new FileStream(open, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        await Clean(Rule("t", Aged(In("temp"))));

        Assert.True(File.Exists(open));
        Assert.True(File.Exists(beside));
        Assert.False(File.Exists(junk));
    }

    [Fact]
    public async Task TemporaryFolder_KeepsTheFolderAProgramWorksIn()
    {
        var file = Write(@"temp\project\a", age: Months);
        using var shell = Process.Start(new ProcessStartInfo("sleep", "30") { WorkingDirectory = In("temp", "project") })!;
        try
        {
            await Task.Delay(200);
            await Clean(Rule("t", Aged(In("temp"))));
            Assert.True(File.Exists(file));
        }
        finally { shell.Kill(); }
    }

    [Fact]
    public async Task Sockets_AreKept()
    {
        Directory.CreateDirectory(In("temp"));
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Bind(new UnixDomainSocketEndPoint(In("temp", "agent")));
        SetAge(In("temp", "agent"), Months);

        await Clean(Rule("t", Aged(In("temp"))), Rule("c", Contents(In("temp"))));

        Assert.True(File.Exists(In("temp", "agent")));
    }

    [Fact]
    public async Task FreshlyUnpackedOldFiles_AreKept()
    {
        LinuxNative.IgnoreChangeTime = false; // the real behaviour: the date inside an archive does not count
        try
        {
            var unpacked = Write(@"temp\a", age: Months);
            await Clean(Rule("t", Aged(In("temp"))));
            Assert.True(File.Exists(unpacked));
        }
        finally { LinuxNative.IgnoreChangeTime = true; }
    }

    // ---- Trash, mounts, memory

    [Fact]
    public void Trash_IsEmptied_WithoutFollowingLinks()
    {
        var precious = Write(@"precious\a.txt");
        Write(@"Trash\files\old.txt", 100);
        Write(@"Trash\files\folder\b.txt", 50);
        Write(@"Trash\info\old.txt.trashinfo");
        Directory.CreateSymbolicLink(In("Trash", "files", "link"), In("precious"));

        Assert.Equal((150L, 3), LinuxNative.QueryTrash(In("Trash")));
        Assert.True(LinuxNative.EmptyTrash(In("Trash")));
        Assert.Equal((0L, 0), LinuxNative.QueryTrash(In("Trash")));
        Assert.Empty(Directory.GetFileSystemEntries(In("Trash", "info")));
        Assert.True(File.Exists(precious));
    }

    [Fact]
    public void Trash_ThatIsALink_IsLeftAlone()
    {
        var precious = Write(@"precious\files\a.txt");
        Directory.CreateSymbolicLink(In("Trash"), In("precious"));
        Assert.Equal((0L, 0), LinuxNative.QueryTrash(In("Trash")));
        Assert.False(LinuxNative.EmptyTrash(In("Trash")));
        Assert.True(File.Exists(precious));
    }

    [Fact]
    public void ReadsMountsAndMemory()
    {
        var mount = Assert.Single(LinuxNative.ParseMounts([@"36 35 98:0 / /mnt/My\040Disk rw,noatime master:1 - ext4 /dev/sdb1 rw", "broken line"]));
        Assert.Equal(("/mnt/My Disk", "ext4", "/dev/sdb1"), (mount.Path, mount.Type, mount.Source));
        Assert.Contains(LinuxNative.ReadMounts(), m => m.Path == "/");
        Assert.Equal(new MemoryStatus(2048, 1024), LinuxNative.ParseMemory(["MemTotal:   2 kB", "MemFree: 0 kB", "MemAvailable:  1 kB"]));
        var now = LinuxNative.ReadMemory();
        Assert.InRange(now.AvailableBytes, 1, now.TotalBytes);
    }

    // ---- The shipped rules

    private List<CleaningRule> MoveIntoSandbox()
    {
        var rules = new RuleRepository(In("none.json"), Sandbox).LoadAllRules(new UserSettings());
        foreach (var rule in rules)
        {
            rule.Targets.RemoveAll(t => t.Kind == TargetKind.RecycleBin);
            foreach (var target in rule.Targets) target.Path = Move(target.Path);
            foreach (var exclusion in rule.Exclusions) exclusion.Path = Move(exclusion.Path);
        }
        return rules.Where(r => r.Targets.Count > 0).ToList();

        string Move(string path)
        {
            var moved = path.StartsWith('/') ? Sandbox + "/root" + path : Regex.Replace(path, "^%(.+?)%", m => m.Groups[1].Value switch
            {
                "HOME" => In("h"),
                "XDG_CACHE_HOME" => In("h", ".cache"),
                "XDG_CONFIG_HOME" => In("h", ".config"),
                "XDG_DATA_HOME" => In("h", ".local", "share"),
                "TMPDIR" => In("tmp"),
                var other => In("other", other)
            });
            Assert.StartsWith(Sandbox, moved);
            return moved;
        }
    }

    [Fact]
    public void Rules_AreCompleteAndAcceptedByThePathGuard()
    {
        var rules = new RuleRepository(In("none.json"), Sandbox).LoadAllRules(new UserSettings());
        Assert.True(rules.Count >= 25);
        Assert.Equal(rules.Count, rules.Select(r => r.Id).Distinct().Count());
        foreach (var rule in rules)
        {
            Assert.NotEmpty(rule.Description);
            Assert.NotEmpty(rule.ProtectedNote);
            Assert.Equal(rule.SafetyTier == SafetyTier.Safe, rule.EnabledByDefault);
            foreach (var target in rule.Targets.Where(t => t.Kind != TargetKind.RecycleBin))
            {
                Assert.DoesNotContain('\\', target.Path);
                var path = Regex.Replace(LinuxNative.ExpandVariables(target.Path).Replace("*", "x"), "^%.+?%", In("custom"));
                Assert.True(PathGuard.TryResolveTarget(path, out _, out var reason, searchOnly: target.Kind == TargetKind.ElectronCacheScan), $"{rule.Id}: {path}: {reason}");
            }
        }
    }

    [Fact]
    public async Task EveryRule_KeepsPersonalData()
    {
        string[] keep =
        [
            @"h\.codex\config.toml", @"h\.codex\.sandbox\a", @"h\.claude\settings.json", @"h\.ssh\id_ed25519", @"h\Documents\a.txt",
            @"h\.config\Claude\config.json", @"h\.config\Code\User\settings.json", @"h\.config\Code\Backups\a", @"h\.config\discord\Local Storage\a",
            @"h\.config\google-chrome\Default\Cookies", @"h\.config\google-chrome\Default\Login Data", @"h\.config\google-chrome\Default\Bookmarks", @"h\.config\google-chrome\Default\History",
            @"h\.config\google-chrome\Default\Service Worker\CacheStorage\a", @"h\.mozilla\firefox\p\logins.json", @"h\.mozilla\firefox\p\places.sqlite",
            @"h\.cache\spotify\Storage\song", @"h\.local\share\Steam\steamapps\common\game\a", @"h\.local\share\keyrings\login.keyring", @"h\.npm\_npx\a",
            @"tmp\claude\s\a", @"tmp\codex-x\a", @"tmp\tmux-1000\a", @"tmp\systemd-private-1\a", @"tmp\.X0-lock"
        ];
        string[] junk =
        [
            @"h\.cache\google-chrome\Default\Cache\Cache_Data\f", @"h\.config\google-chrome\Default\GPUCache\f", @"h\.cache\mozilla\firefox\p\cache2\f", @"h\.config\Claude\Cache\f",
            @"h\.config\Code\CachedData\f", @"h\.cache\thumbnails\large\f.png", @"h\.npm\_cacache\f", @"h\.var\app\org.mozilla.firefox\cache\mozilla\firefox\p\cache2\f", @"tmp\setup\f"
        ];
        foreach (var file in keep.Concat(junk)) Write(file, 10, Months);
        var rules = MoveIntoSandbox();

        await Engine().CleanRulesAsync(rules.Where(r => r.Id != "ai_work_files"), false, knownRules: rules);

        Assert.All(keep, f => Assert.True(File.Exists(In(f)), f));
        Assert.All(junk, f => Assert.False(File.Exists(In(f)), f));
    }
}
