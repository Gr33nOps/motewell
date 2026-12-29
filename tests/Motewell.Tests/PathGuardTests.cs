using System.IO;
using Motewell.Core;
using Xunit;

namespace Motewell.Tests;

public sealed class PathGuardTests : TestSandbox
{
    private static string Special(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
    private static readonly string Windows = Special(Environment.SpecialFolder.Windows);
    private static readonly string Profile = Special(Environment.SpecialFolder.UserProfile);
    private static readonly string Local = Special(Environment.SpecialFolder.LocalApplicationData);

    public static TheoryData<string> ProtectedPaths() => new(
        Path.GetPathRoot(Windows)!,
        Path.GetDirectoryName(Profile)!,                       // C:\Users holds every profile
        Path.Combine(Path.GetDirectoryName(Profile)!, "SomeoneElse", "AppData", "Local", "Temp"),
        Profile, Local, Path.GetDirectoryName(Local)!,
        Special(Environment.SpecialFolder.ApplicationData),
        Special(Environment.SpecialFolder.CommonApplicationData),
        Special(Environment.SpecialFolder.MyDocuments),
        Special(Environment.SpecialFolder.Desktop),
        Special(Environment.SpecialFolder.ProgramFiles),
        Path.Combine(Special(Environment.SpecialFolder.ProgramFiles), "Some App"),
        Path.Combine(Special(Environment.SpecialFolder.CommonApplicationData), "Package Cache", "x"),
        Windows,
        Path.Combine(Windows, "System32"), Path.Combine(Windows, "System32", "config"),
        Path.Combine(Windows, "WinSxS"), Path.Combine(Windows, "Installer"), Path.Combine(Windows, "Fonts"),
        Path.Combine(Windows, "SoftwareDistribution"),
        Path.Combine(Local, "Packages", "Vendor.App_123"),
        Path.Combine(Local, "Packages", "Vendor.App_123", "LocalState", "cache"),
        Path.Combine(Local, "Google", "Chrome", "User Data", "Default", "IndexedDB"),
        Path.Combine(Profile, ".ssh"), Path.Combine(Profile, ".claude", "projects"),
        Path.Combine(Profile, ".codex"), Path.Combine(Profile, ".codex", "sessions"), Path.Combine(Profile, ".codex", ".sandbox"), Path.Combine(Profile, ".codex", "cache"), Path.Combine(Profile, ".cursor", "x"), Path.Combine(Profile, ".ollama", "models"), Path.Combine(Profile, ".config", "opencode"), Path.Combine(Profile, ".local"),
        Path.Combine(Profile, ".gemini", "antigravity"),
        Path.Combine(Profile, ".gemini", "antigravity", "brain", "x"),
        @"\\?\" + Profile, @"\\localhost\C$\Users", @"\\server\share", "relative\\cache", " ", "C:cache");

    [Theory]
    [MemberData(nameof(ProtectedPaths))]
    public void RefusesProtectedPaths(string path)
    {
        Assert.False(PathGuard.IsSafeTargetDirectory(path, out var reason), path);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Fact]
    public void AllowsDisposableFolders()
    {
        foreach (var path in new[]
        {
            Sandbox,
            Path.Combine(Windows, "Temp"),
            Path.Combine(Windows, "SoftwareDistribution", "Download"),
            Path.Combine(Local, "CrashDumps"),
            Path.Combine(Local, "Packages", "Vendor.App_123", "LocalCache", "x")
        })
            Assert.True(PathGuard.IsSafeTargetDirectory(path, out var reason), $"{path}: {reason}");
    }

    [Fact]
    public void RefusesFolderBehindJunction_NotOnlyTheJunctionItself()
    {
        var real = Path.GetDirectoryName(Write(@"real\cache\a.bin"))!;
        var link = Junction("link", Path.GetDirectoryName(real)!);

        Assert.False(PathGuard.IsSafeTargetDirectory(link, out _));
        Assert.False(PathGuard.IsSafeTargetDirectory(Path.Combine(link, "cache"), out var reason));
        Assert.Contains("junction", reason);
    }

    [Fact]
    public void ResolvesDifferentSpellingsToOnePath()
    {
        Directory.CreateDirectory(In("Mixed Case Folder"));
        Assert.True(PathGuard.TryResolveTarget(In("mixed case folder") + @"\.\", out var a, out _));
        Assert.True(PathGuard.TryResolveTarget(@"\\?\" + In("MIXED CASE FOLDER"), out var b, out _));
        Assert.Equal(a, b, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData(@"C:\a", @"C:\a", true)]
    [InlineData(@"C:\a\b", @"C:\a", true)]
    [InlineData(@"C:\ab", @"C:\a", false)]
    [InlineData(@"C:\a", @"C:\", true)]
    public void ComparesWholeFolderNames(string path, string folder, bool expected) => Assert.Equal(expected, PathGuard.IsSameOrInside(path, folder));

    [Theory]
    [InlineData(@"C:\a", @"\\?\C:\a")]
    [InlineData(@"\\srv\share\a", @"\\?\UNC\srv\share\a")]
    public void ExtendedPrefixRoundTrips(string path, string extended)
    {
        Assert.Equal(extended, PathGuard.ToExtended(path));
        Assert.Equal(path, PathGuard.StripExtendedPrefix(extended));
    }
}
