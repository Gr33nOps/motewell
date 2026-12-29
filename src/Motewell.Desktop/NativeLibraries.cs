using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using Motewell.Core;

namespace Motewell;

/// <summary>
/// The native build is one file, but the system only loads libraries from files.
/// So the drawing libraries are unpacked once and used from there. Other builds have them beside the program.
/// </summary>
internal static class NativeLibraries
{
    private static readonly Dictionary<string, IntPtr> Loaded = [];

    public static void Load()
    {
        using var packed = typeof(NativeLibraries).Assembly.GetManifestResourceStream("Motewell.native.zip");
        if (packed is null) return;
        using var zip = new ZipArchive(packed);
        Unpack(zip, OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Motewell", "lib")
            : Path.Combine(LinuxNative.Variable("XDG_CACHE_HOME")!, "motewell", "lib"), path => Loaded[Path.GetFileNameWithoutExtension(path)] = NativeLibrary.Load(path));
        foreach (var user in (Assembly[])[typeof(SkiaSharp.SKObject).Assembly, typeof(HarfBuzzSharp.NativeObject).Assembly])
            NativeLibrary.SetDllImportResolver(user, (name, _, _) => Loaded.GetValueOrDefault(Path.GetFileNameWithoutExtension(name)));
    }

    /// <summary>Each version has its own folder, so an open older Motewell is not disturbed.</summary>
    internal static void Unpack(ZipArchive zip, string root, Action<string> load)
    {
        var folder = Path.Combine(root, string.Join('-', zip.Entries.Select(e => e.Crc32.ToString("x8"))));
        Directory.CreateDirectory(folder);
        foreach (var entry in zip.Entries)
        {
            var path = Path.Combine(folder, entry.Name);
            if (!IsSame(entry, path))
            {
                var temporary = $"{path}.{Environment.ProcessId}.tmp";
                entry.ExtractToFile(temporary, overwrite: true);
                File.Move(temporary, path, overwrite: true);
            }
            // Held open while it is checked again and loaded: another program must not swap it in between.
            using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!IsSame(entry, held)) throw new IOException($"{path} was changed by another program.");
            load(path);
        }
        foreach (var old in Directory.EnumerateDirectories(root).Where(d => d != folder))
        {
            try { Directory.Delete(old, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // still in use
        }
    }

    private static bool IsSame(ZipArchiveEntry entry, string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            return IsSame(entry, file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool IsSame(ZipArchiveEntry entry, FileStream file)
    {
        if (file.Length != entry.Length) return false;
        using var wanted = entry.Open();
        byte[] a = new byte[1 << 16], b = new byte[1 << 16];
        int read;
        while ((read = wanted.ReadAtLeast(a, a.Length, throwOnEndOfStream: false)) > 0)
        {
            if (file.ReadAtLeast(b.AsSpan(0, read), read, throwOnEndOfStream: false) != read || !a.AsSpan(0, read).SequenceEqual(b.AsSpan(0, read))) return false;
        }
        return true;
    }
}
