using System.IO;
using System.Text.RegularExpressions;
using Motewell.Core;
using Xunit;

namespace Motewell.Tests;

/// <summary>Checks the shipped rules themselves, for any PC and not just the one running the tests.</summary>
public sealed class BuiltInRulesTests : TestSandbox
{
    private readonly List<CleaningRule> _rules;

    public BuiltInRulesTests() => _rules = new RuleRepository(In("none.json"), Sandbox).LoadAllRules(new UserSettings());

    private IEnumerable<(CleaningRule Rule, RuleTarget Target)> FolderTargets =>
        _rules.SelectMany(r => r.Targets.Where(t => t.Kind != TargetKind.RecycleBin).Select(t => (r, t)));

    [Fact]
    public void AreComplete()
    {
        Assert.All(_rules, r =>
        {
            Assert.NotEmpty(r.Description);
            Assert.NotEmpty(r.ProtectedNote);
            Assert.NotEmpty(r.Targets);
            Assert.Equal(r.SafetyTier == SafetyTier.Safe, r.EnabledByDefault);
        });
        Assert.Equal(_rules.Count, _rules.Select(r => r.Id).Distinct().Count());
    }

    [Fact]
    public void AreNotTiedToOnePc() => Assert.All(FolderTargets, x => Assert.Matches("^%[A-Za-z_()0-9]+%", x.Target.Path));

    [Fact]
    public void EveryCustomisableLocationAlsoHasItsDefault()
    {
        string[] always = ["%LOCALAPPDATA%", "%APPDATA%", "%PROGRAMDATA%", "%USERPROFILE%", "%WINDIR%", "%ProgramFiles(x86)%"];
        foreach (var rule in _rules.Where(r => r.Targets.Any(t => t.Kind != TargetKind.RecycleBin)))
            Assert.Contains(rule.Targets, t => always.Any(a => t.Path.StartsWith(a, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void AreAcceptedByThePathGuard()
    {
        foreach (var (rule, target) in FolderTargets.Where(x => x.Target.Kind != TargetKind.ElectronCacheScan))
        {
            // Stand-ins for wildcards and for variables that this PC does not define.
            var path = Regex.Replace(Environment.ExpandEnvironmentVariables(target.Path).Replace("*", "x"), "^%.+?%", In("custom").Replace("$", "$$"));
            if (path.StartsWith(Path.GetPathRoot(path)!) && Directory.Exists(path)) continue; // links on this PC are reported while scanning
            Assert.True(PathGuard.IsSafeTargetDirectory(path, out var reason) || reason!.Contains("junction"), $"{rule.Id}: {path}: {reason}");
        }
    }

    [Theory]
    [InlineData(@"Steam\htmlcache")]
    [InlineData("webcache")]
    [InlineData("chrome-devtools-mcp")]
    [InlineData("User Data")]
    [InlineData("EBWebView")]
    public void BrowserProfiles_AreNeverEmptiedWhole(string profile)
    {
        var targets = FolderTargets.Where(x => x.Target.Path.Contains(profile)).ToList();
        Assert.NotEmpty(targets);
        Assert.All(targets, x => Assert.Equal(TargetKind.ElectronCacheScan, x.Target.Kind));
    }

    [Fact]
    public void Browsers_KeepSiteStorage() =>
        Assert.All(FolderTargets.Where(x => x.Rule.Category == "Browsers" && x.Target.Kind == TargetKind.ElectronCacheScan), x => Assert.True(x.Target.KeepSiteStorage, x.Target.Path));

    [Fact]
    public void KnownUserData_IsNotTargeted()
    {
        // npx tools in use, plugin marketplaces and globally activated Dart tools.
        foreach (var path in new[] { @"\npm-cache", @".codex\.tmp", @"antigravity\cache", @"%PUB_CACHE%", @"Local\Pub\Cache" })
            Assert.DoesNotContain(FolderTargets, x => x.Target.Path.EndsWith(path, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Every rule, optional ones too, run for real on a made-up profile in which everything is old and no app is open.</summary>
    [Fact]
    public async Task NoRule_TouchesTheSettingsOfCodexOrClaude()
    {
        string[] keep =
        [
            @"p\.codex\config.toml", @"p\.codex\auth.json", @"p\.codex\state_5.sqlite", @"p\.codex\.sandbox\setup_marker.json", @"p\.codex\.sandbox\sandbox.log",
            @"p\.codex\.sandbox-bin\codex.exe", @"p\.codex\.sandbox-secrets\sandbox_users.json", @"p\.codex\.tmp\marketplaces\a.json", @"p\.codex\cache\a.json",
            @"p\.codex\tmp\arg0\a.exe", @"p\.codex\sessions\a.jsonl", @"p\.claude\settings.json", @"p\.claude\projects\a.jsonl", @"p\.claude.json",
            @"p\AppData\Local\OpenAI\Codex\bin\codex.exe", @"p\AppData\Local\OpenAI\Codex\runtimes\node.exe",
            @"p\AppData\Roaming\Codex\web\Codex\Local State", @"p\AppData\Roaming\Codex\web\Codex\artifact-sessions\a.json",
            @"p\AppData\Roaming\Codex\web\Codex\Default\Preferences", @"p\AppData\Roaming\Codex\web\Codex\Default\Network\Cookies"
        ];
        var age = TimeSpan.FromDays(60);
        foreach (var file in keep) Write(file, 10, age);
        var cache = Write(@"p\AppData\Roaming\Codex\web\Codex\ShaderCache\f_1", 10, age);

        await Engine().CleanRulesAsync(MoveIntoSandbox(), false);

        Assert.All(keep, file => Assert.Equal(10, File.Exists(In(file)) ? new FileInfo(In(file)).Length : -1));
        Assert.False(File.Exists(cache)); // the clean did run
    }

    /// <summary>The shipped rules, pointed at a made-up profile.</summary>
    private List<CleaningRule> MoveIntoSandbox()
    {
        foreach (var rule in _rules)
        {
            rule.Targets.RemoveAll(t => t.Kind == TargetKind.RecycleBin);
            foreach (var target in rule.Targets) target.Path = Move(target.Path);
            foreach (var exclusion in rule.Exclusions) exclusion.Path = Move(exclusion.Path);
        }
        return _rules.Where(r => r.Targets.Count > 0).ToList();

        string Move(string path)
        {
            var moved = Regex.Replace(path, "^%(.+?)%", m => m.Groups[1].Value.ToUpperInvariant() switch
            {
                "USERPROFILE" => In("p"),
                "APPDATA" => In(@"p\AppData\Roaming"),
                "LOCALAPPDATA" => In(@"p\AppData\Local"),
                "TEMP" => In(@"p\AppData\Local\Temp"),
                var other => In("other", other)
            });
            Assert.StartsWith(Sandbox, moved);
            return moved;
        }
    }

    [Fact]
    public async Task AiSessions_KeepTheirWorkFiles()
    {
        const string temp = @"p\AppData\Local\Temp\";
        TimeSpan week = TimeSpan.FromDays(7), months = TimeSpan.FromDays(60);
        string[] work = [Write(temp + @"claude\s\1\scratchpad\a.txt", 10, months), Write(temp + @"codex-artifact-session-X\ready", 10, months), Write(temp + @"antigravity\a", 10, months)];
        var recent = Write(temp + @"claude\s\2\a.txt", 10, week);
        var empty = Directory.CreateDirectory(In(temp + "codex-empty")).FullName;
        SetAge(empty, months);
        var junk = Write(temp + @"setup\a.tmp", 10, week);
        var rules = MoveIntoSandbox();
        var recommended = rules.Where(r => r.EnabledByDefault).ToList();

        await Engine().CleanRulesAsync(recommended, false, knownRules: rules);
        Assert.False(File.Exists(junk));
        Assert.All(work, f => Assert.True(File.Exists(f), f));
        Assert.True(Directory.Exists(empty));

        var old = rules.Single(r => r.Id == "ai_work_files");
        await Engine("claude").CleanRulesAsync([.. recommended, old], false, knownRules: rules);
        Assert.All(work, f => Assert.True(File.Exists(f), f));

        await Engine().CleanRulesAsync([old], false, knownRules: rules);
        Assert.All(work, f => Assert.False(File.Exists(f), f));
        Assert.True(File.Exists(recent));
    }

    [Theory]
    [InlineData("claude", @"Claude\Cache\a")]
    [InlineData("codex", @"Codex\web\Codex\ShaderCache\a")]
    [InlineData("ChatGPT", @"Codex\Cache\a")]
    [InlineData("Antigravity", @"Antigravity\logs\a")]
    [InlineData("OpenCode", @"ai.opencode.desktop\Cache\a")]
    [InlineData("Cursor", @"Cursor\CachedData\a")]
    public async Task OpenAiApps_AreLeftAlone(string process, string cache)
    {
        var file = Write(@"p\AppData\Roaming\" + cache, 10, TimeSpan.FromDays(60));
        var rules = MoveIntoSandbox();
        await Engine(process).CleanRulesAsync(rules, false);
        Assert.True(File.Exists(file));
        await Engine().CleanRulesAsync(rules, false);
        Assert.False(File.Exists(file));
    }
}
