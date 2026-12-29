using System.Globalization;
using System.IO;
using Motewell.Core;
using Xunit;

namespace Motewell.Tests;

public sealed class RepositoryAndCliTests : TestSandbox
{
    private RuleRepository Repo(string? rulesJson = null)
    {
        var path = In("rules.json");
        if (rulesJson is not null) File.WriteAllText(path, rulesJson);
        return new RuleRepository(path, In("data"));
    }

    [Fact]
    public void WorksWithoutRulesFile_AndSurvivesABrokenOne()
    {
        var embedded = Repo().LoadAllRules(new UserSettings());
        Assert.True(embedded.Count >= 25);

        var broken = Repo("{ not json");
        Assert.Equal(embedded.Count, broken.LoadAllRules(new UserSettings()).Count);
        Assert.Single(broken.Warnings);
    }

    [Fact]
    public void RepairsNullsInRules()
    {
        var rules = Repo("""[ null, {"id":"a","targets":null}, {"id":"b","name":null,"apps":null,"excludeNames":null,"targets":[null,{"path":"C:\\x"}]}, ] // ok""").LoadAllRules(new UserSettings());
        Assert.Equal("b", rules.Single().Name);
        Assert.Single(rules[0].Targets);
        Engine().ScanRule(rules[0]);
    }

    [Fact]
    public void SettingsRoundTrip()
    {
        var settings = new UserSettings { LifetimeBytesFreed = 5, CustomRules = [Rule("custom_1", Contents(In()))] };
        settings.RuleSelections["user_temp"] = false;
        Assert.True(Repo().SaveSettings(settings));

        var loaded = Repo().LoadSettings();
        Assert.Equal(5, loaded.LifetimeBytesFreed);
        Assert.False(loaded.IsSelected(new CleaningRule { Id = "user_temp" }));
        Assert.Equal("custom_1", loaded.CustomRules.Single().Id);
        Assert.Equal(["settings.json"], Directory.GetFiles(In("data")).Select(Path.GetFileName));
    }

    [Fact]
    public void DamagedSettings_AreKeptAside()
    {
        Write(@"data\settings.json");
        var repo = Repo();
        Assert.Empty(repo.LoadSettings().CustomRules);
        Assert.Single(repo.Warnings);
        Assert.Single(Directory.GetFiles(In("data"), "settings.damaged-*.json"));
    }

    [Fact]
    public void FailedImport_KeepsTheWorkingFile()
    {
        var repo = Repo();
        File.WriteAllText(In("good.ini"), $"[App *]\nFileKey1={In()}|*.log");
        File.WriteAllText(In("bad.ini"), "[Desktop]\nIconFile=x");
        Assert.True(repo.ImportWinapp2File(In("good.ini"), out var count, out _));
        Assert.Equal(1, count);
        Assert.False(repo.ImportWinapp2File(In("bad.ini"), out _, out var error));
        Assert.NotNull(error);
        Assert.True(repo.ImportWinapp2File(repo.Winapp2Path, out _, out _)); // choosing the stored copy itself

        var settings = new UserSettings { Winapp2Enabled = true };
        settings.RuleSelections["winapp2_app"] = true;
        repo.RemoveWinapp2(settings);
        Assert.False(File.Exists(repo.Winapp2Path));
        Assert.Empty(settings.RuleSelections);
    }

    [Theory]
    [InlineData("--dry-run", CliCommand.DryRun)]
    [InlineData("--SCAN", CliCommand.Scan)]
    [InlineData("--clean-safe", CliCommand.CleanSafe)]
    [InlineData("--free-memory", CliCommand.FreeMemory)]
    [InlineData("/?", CliCommand.Help)]
    public void ParsesCommands(string arg, CliCommand expected) => Assert.Equal(expected, CliOptions.Parse([arg], out _)!.Command);

    [Theory]
    [InlineData("--cleansafe")]
    [InlineData("--scan", "--clean-safe")]
    [InlineData("--dry-run", "--out")]
    [InlineData("--out", "x.txt")]
    [InlineData("--out", "--scan")]
    public async Task RejectsUnclearArguments(params string[] args)
    {
        var errors = new StringWriter();
        Assert.Equal(CliRunner.BadArguments, await CliRunner.RunAsync(args, new StringWriter(), errors, Repo(), Engine()));
        Assert.Contains("--clean-safe", errors.ToString());
    }

    private RuleRepository RepoWithTwoRules()
    {
        Write(@"one\a.bin", 100);
        Write(@"two\b.bin", 100);
        Write(@"opt\c.bin", 100);
        string Json(string id, string tier) => $$"""{"id":"{{id}}","name":"{{id}}","safetyTier":"{{tier}}","targets":[{"path":"{{In(id).Replace("\\", "\\\\")}}"}]}""";
        var repo = Repo($"[{Json("one", "Safe")},{Json("two", "Safe")},{Json("opt", "Optional")}]");
        var settings = new UserSettings();
        settings.RuleSelections["two"] = false;
        settings.RuleSelections["opt"] = true;
        repo.SaveSettings(settings);
        return repo;
    }

    [Fact]
    public async Task DryRun_DeletesNothing_WritesFile()
    {
        Assert.Equal(CliRunner.Success, await CliRunner.RunAsync(["--dry-run", "--out", In("out.txt")], new StringWriter(), new StringWriter(), RepoWithTwoRules(), Engine()));
        Assert.Contains("Would free 100 B in 1 files", File.ReadAllText(In("out.txt")));
        Assert.True(File.Exists(In("one", "a.bin")));
    }

    [Fact]
    public async Task CleanSafe_LeavesUntickedAndOptionalItems()
    {
        var repo = RepoWithTwoRules();
        Assert.Equal(CliRunner.Success, await CliRunner.RunAsync(["--clean-safe"], new StringWriter(), new StringWriter(), repo, Engine()));
        Assert.False(File.Exists(In("one", "a.bin")));
        Assert.True(File.Exists(In("two", "b.bin")));
        Assert.True(File.Exists(In("opt", "c.bin")));
        Assert.Equal((1, 100), (repo.LoadSettings().TotalCleansRun, repo.LoadSettings().LifetimeBytesFreed));
    }

    [Fact]
    public async Task BadOutputPath_FailsBeforeDeleting()
    {
        var errors = new StringWriter();
        Assert.Equal(CliRunner.Failure, await CliRunner.RunAsync(["--clean-safe", "--out", In("missing", "out.txt")], new StringWriter(), errors, RepoWithTwoRules(), Engine()));
        Assert.True(File.Exists(In("one", "a.bin")));
        Assert.Contains("failed", errors.ToString());
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(-5, "0 B")]
    [InlineData(1023, "1 KB")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(1072693248, "1 GB")]
    [InlineData(17_179_869_184, "16 GB")]
    public void FormatsSizes(long bytes, string expected) => Assert.Equal(expected, ByteFormatter.Format(bytes, CultureInfo.InvariantCulture));

    [Theory]
    [InlineData(4000, 400, false, false)] // 90% used, but 400 GB free
    [InlineData(500, 8, true, false)]
    [InlineData(500, 20, false, true)]
    [InlineData(10, 8, false, false)]     // small but nearly empty partition
    public void JudgesDrives(long totalGb, long freeGb, bool critical, bool warning)
    {
        var drive = new DriveSpaceInfo { TotalBytes = totalGb << 30, FreeBytes = freeGb << 30 };
        Assert.Equal((critical, warning), (drive.IsCritical, drive.IsWarning));
    }

#if !LINUX
    [Fact]
    public void Shortcut_WorksWithNonLatinPaths()
    {
        var link = In("清理 ж.lnk");
        Assert.True(WindowsNative.CreateShortcut(link, Environment.ProcessPath!, out var error), error);
        Assert.True(new FileInfo(link).Length > 0);
    }
#endif
}
