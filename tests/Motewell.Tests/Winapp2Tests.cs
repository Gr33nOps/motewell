using System.IO;
using Microsoft.Win32;
using Motewell.Core;
using Xunit;

namespace Motewell.Tests;

public sealed class Winapp2Tests : TestSandbox
{
    private List<CleaningRule> Parse(string body)
    {
        var ini = In("Winapp2.ini");
        File.WriteAllText(ini, body);
        return Winapp2Importer.ParseFile(ini);
    }

    [Fact]
    public async Task HonoursEveryPattern()
    {
        Write(@"a\x.log");
        Write(@"a\x.tmp");
        var keep = Write(@"a\x.txt");
        await Clean(Parse($"[App *]\nFileKey1={In("a")}|*.log;*.tmp").Single());
        Assert.Equal([keep], Directory.GetFiles(In("a")));
    }

    [Fact]
    public async Task HonoursExcludeKeys()
    {
        var pathExcluded = Write(@"a\keep\deep\x.bin");
        var fileExcluded = Write(@"a\settings.dat");
        var shortForm = Write(@"a\licence.key");
        var byPattern = Write(@"a\sub\y.db");
        var elsewhere = Write(@"a\sub\settings.dat"); // FILE applies to its own folder only
        var junk = Write(@"a\junk.bin");

        await Clean(Parse($"""
            [App *]
            FileKey1={In("a")}|*.*|RECURSE
            ExcludeKey1=PATH|{In("a", "keep")}\|*.*
            ExcludeKey2=FILE|{In("a")}|settings.dat
            ExcludeKey3=FILE|{In("a", "licence.key")}
            ExcludeKey4=PATH|{In("a")}\|*.db;*.xyz
            ExcludeKey5=REG|HKCU\Software\X
            """).Single());

        foreach (var kept in new[] { pathExcluded, fileExcluded, shortForm, byPattern }) Assert.True(File.Exists(kept), kept);
        foreach (var gone in new[] { elsewhere, junk }) Assert.False(File.Exists(gone), gone);
    }

    [Fact]
    public void DropsEntryWithUnreadableExclusion() => Assert.Empty(Parse($"[App *]\nFileKey1={In()}|*.*\nExcludeKey1=SOMETHING|new"));

    [Fact]
    public void DetectsByRegistry()
    {
        var name = @"Software\Motewell_Test_" + Guid.NewGuid().ToString("N");
        string Body(string key) => $"[App *]\nDetect=HKCU\\{key}\nFileKey1={In()}|*.log";
        Assert.Empty(Parse(Body(name)));
        using (var key = Registry.CurrentUser.CreateSubKey(name)) key.SetValue("Path", "x");
        try
        {
            Assert.Single(Parse(Body(name)));
            Assert.Single(Parse(Body(name + "|Path")));
            Assert.Empty(Parse(Body(name + "|Other")));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKey(name);
        }
    }

    [Fact]
    public void DetectsFilesAndWildcards()
    {
        Write(@"v2.1\app.exe");
        foreach (var (detect, found) in new[] { (In("v2.1", "app.exe"), true), (In("v*", "app.exe"), true), (In("v*"), true), (In("q*"), false), (@"%NOT_SET_HERE%\x", false) })
            Assert.Equal(found, Parse($"[App *]\nDetectFile={detect}\nFileKey1={In()}|*.log").Count == 1);
        Assert.Empty(Parse($"[App *]\nSpecialDetect=DET_UNKNOWN\nFileKey1={In()}|*.log"));
    }

    [Theory]
    [InlineData("6.1|", true)]
    [InlineData("|5.1", false)]
    [InlineData("10.0|", true)]
    [InlineData("6.0|6.3", false)]
    public void ComparesOsVersion(string range, bool expected) => Assert.Equal(expected, Winapp2Importer.MatchesOs(range, new Version(10, 0, 19045)));

    [Fact]
    public void ReadsCategoryWarningAndDuplicateNames()
    {
        var rules = Parse($"; comment\n[App *]\nLangSecRef=3021\nWarning=Slow start\nFileKey1={In()}|*.log|REMOVESELF\n[App *]\nSection=Games\nFileKey1={In()}|*.tmp");
        Assert.Equal(["winapp2_app", "winapp2_app_2"], rules.Select(r => r.Id));
        Assert.Equal(["Winapp2: Applications", "Winapp2: Games"], rules.Select(r => r.Category));
        Assert.Contains("Slow start", rules[0].Description);
        Assert.Equal([true, false], rules.Select(r => r.Targets[0].Recursive));
        Assert.All(rules, r => Assert.False(r.EnabledByDefault));
    }

    [Fact]
    public void ProgramFilesMeansBothFolders()
    {
        var paths = Parse(@"[App *]" + "\n" + @"FileKey1=%ProgramFiles%\Vendor\Logs|*.log").Single().Targets.Select(t => t.Path);
        Assert.Contains(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Vendor", "Logs"), paths);
    }

    [Fact]
    public void IgnoresRegistryOnlyRiskyAndProtectedEntries() => Assert.Empty(Parse($"""
        [Registry only *]
        RegKey1=HKCU\Software\X
        [Browser Cookies *]
        FileKey1={In()}|*.*
        [Danger *]
        FileKey1=%WinDir%\System32|*.*|RECURSE
        [Users *]
        FileKey1=%SystemDrive%\Users|*.*|RECURSE
        [Malformed *]
        FileKey1={In()}
        """));

    [Fact]
    public async Task CannotReachIntoABuiltInRulesFolder()
    {
        Write(@"cache\sub\a.bin");
        var builtIn = Rule("builtin", Contents(In("cache")));
        var community = Parse($"[App *]\nFileKey1={In("cache", "sub")}|*.*|RECURSE").Single();
        var scan = await Engine().ScanAllAsync([community, builtIn]);
        Assert.Equal([0, 10], scan.Select(s => s.TotalBytes));
    }
}
