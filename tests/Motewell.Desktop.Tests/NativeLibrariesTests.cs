using System.IO.Compression;
using Motewell.Tests;
using Xunit;

namespace Motewell.Desktop.Tests;

public sealed class NativeLibrariesTests : TestSandbox
{
    private static MemoryStream Zip(string content)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry("drawing.dll").Open())) writer.Write(content);
        return stream;
    }

    private string Unpack(string content)
    {
        using var zip = new ZipArchive(Zip(content));
        var loaded = "";
        NativeLibraries.Unpack(zip, In("lib"), path => loaded = path);
        return loaded;
    }

    [Fact]
    public void Unpack_RepairsChangedFiles_AndRemovesOldVersions()
    {
        var first = Unpack("version one");
        Assert.Equal("version one", File.ReadAllText(first));

        File.WriteAllText(first, "version bad"); // same length
        Assert.Equal(first, Unpack("version one"));
        Assert.Equal("version one", File.ReadAllText(first));

        var second = Unpack("version two");
        Assert.Equal("version two", File.ReadAllText(second));
        Assert.False(File.Exists(first));
        Assert.Single(Directory.GetFiles(In("lib"), "*", SearchOption.AllDirectories));
    }
}
