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
}
