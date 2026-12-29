using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Motewell.Core;

/// <summary>Reads what Linux knows about files, mounts, open files and memory.</summary>
internal static partial class LinuxNative
{
    [LibraryImport("libc", EntryPoint = "realpath", StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr RealPath(string path, IntPtr buffer);

    [LibraryImport("libc", EntryPoint = "free")]
    private static partial void Free(IntPtr memory);

    [LibraryImport("libc", EntryPoint = "geteuid")]
    private static partial uint GetEffectiveUser();

    [LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int StatX(int folder, string path, int flags, uint mask, Span<byte> result);

    private static readonly uint User = OperatingSystem.IsLinux() ? GetEffectiveUser() : 0;

    public static bool IsRoot => User == 0;
    public static int UserId => (int)User;

    public static string? GetFinalPath(string path)
    {
        var result = RealPath(path, IntPtr.Zero);
        if (result == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUTF8(result); }
        finally { Free(result); }
    }

    // ---- Files

    /// <summary>For tests: a file's change time cannot be set, so made-up old files would always look new.</summary>
    internal static bool IgnoreChangeTime { get; set; }

    /// <summary>
    /// Whether an entry may be considered at all: an ordinary file or a folder, owned by this user. Leaves out sockets
    /// and pipes, through which running programs talk, and everything of other users in shared folders such as /tmp.
    /// </summary>
    /// <param name="lastUsed">The latest of read, written and changed. The change time cannot be faked by unpacking an archive.</param>
    public static bool IsOwnFileOrFolder(string path, out DateTimeOffset lastUsed)
    {
        const int currentFolder = -100, noFollow = 0x100;
        const uint basicStats = 0x7ff;
        const int typeMask = 0xF000, regular = 0x8000, folder = 0x4000;
        lastUsed = DateTimeOffset.MaxValue;

        Span<byte> stat = stackalloc byte[256]; // struct statx, the same on every processor type
        if (StatX(currentFolder, path, noFollow, basicStats, stat) != 0) return false;
        if (MemoryMarshal.Read<uint>(stat[20..]) != User) return false;
        int type = MemoryMarshal.Read<ushort>(stat[28..]) & typeMask;
        if (type is not (regular or folder)) return false;

        long accessed = MemoryMarshal.Read<long>(stat[64..]), changed = MemoryMarshal.Read<long>(stat[96..]), written = MemoryMarshal.Read<long>(stat[112..]);
        long latest = IgnoreChangeTime ? written : Math.Max(changed, written);
        // Listing a folder counts as reading it, so for folders the access time says nothing.
        if (type == regular && !IgnoreChangeTime) latest = Math.Max(latest, accessed);
        lastUsed = DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(latest, 0, DateTimeOffset.MaxValue.ToUnixTimeSeconds()));
        return true;
    }

    /// <summary>
    /// Every file and folder a running program has open, has loaded or works in. Windows refuses to delete an open file;
    /// Linux deletes it without a word, so Motewell has to look for itself.
    /// </summary>
    public static HashSet<string> ReadOpenPaths()
    {
        var open = new HashSet<string>(StringComparer.Ordinal);
        foreach (var process in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(process), CultureInfo.InvariantCulture, out _)) continue;
            // Processes of other users cannot be read. Their files are not touched either.
            Try(() => Add(new FileInfo(process + "/cwd").LinkTarget));
            Try(() => Add(new FileInfo(process + "/exe").LinkTarget));
            Try(() =>
            {
                foreach (var handle in Directory.EnumerateFileSystemEntries(process + "/fd"))
                    Try(() => Add(new FileInfo(handle).LinkTarget));
            });
            Try(() =>
            {
                foreach (var line in File.ReadLines(process + "/maps"))
                {
                    int path = line.IndexOf('/');
                    if (path > 0) Add(line[path..]);
                }
            });
        }
        return open;

        void Add(string? path)
        {
            if (path is ['/', ..] && path.Length > 1) open.Add(path);
        }

        static void Try(Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the process ended, or is not ours */ }
        }
    }

    // ---- Folders

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);

    /// <summary>The standard folders of the XDG specification, which are usually not set because their defaults apply.</summary>
    public static string? Variable(string name) => name.ToUpperInvariant() switch
    {
        "HOME" => Home,
        "XDG_CACHE_HOME" => Set(name) ?? Home + "/.cache",
        "XDG_CONFIG_HOME" => Set(name) ?? Home + "/.config",
        "XDG_DATA_HOME" => Set(name) ?? Home + "/.local/share",
        "XDG_STATE_HOME" => Set(name) ?? Home + "/.local/state",
        "TMPDIR" => Set(name) ?? "/tmp",
        _ => Set(name)
    };

    // The specification says to ignore relative values.
    private static string? Set(string name) => Environment.GetEnvironmentVariable(name) is ['/', ..] value ? value : null;

    [GeneratedRegex("%([A-Za-z_][A-Za-z0-9_]*)%")]
    private static partial Regex VariableName();

    public static string ExpandVariables(string path) => VariableName().Replace(path, m => Variable(m.Groups[1].Value) ?? m.Value);

    // ---- Mounts

    internal sealed record Mount(string Path, string Type, string Source);

    /// <summary>Other drives, network folders and containers can be mounted anywhere, even inside a cache.</summary>
    public static List<Mount> ReadMounts()
    {
        try { return ParseMounts(File.ReadLines("/proc/self/mountinfo")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    internal static List<Mount> ParseMounts(IEnumerable<string> lines)
    {
        var mounts = new List<Mount>();
        foreach (var line in lines)
        {
            // 36 35 98:0 /root /mount/point options [optional...] - type source options
            var parts = line.Split(' ');
            int separator = Array.IndexOf(parts, "-");
            if (separator < 6 || parts.Length < separator + 3) continue;
            mounts.Add(new Mount(Unescape(parts[4]), parts[separator + 1], Unescape(parts[separator + 2])));
        }
        return mounts;

        static string Unescape(string text) =>
            Octal().Replace(text, m => ((char)Convert.ToInt32(m.Groups[1].Value, 8)).ToString());
    }

    [GeneratedRegex(@"\\([0-7]{3})")]
    private static partial Regex Octal();

    private static readonly HashSet<string> DiskTypes =
        ["ext2", "ext3", "ext4", "btrfs", "xfs", "zfs", "f2fs", "bcachefs", "jfs", "ntfs", "ntfs3", "fuseblk", "exfat", "overlay"];

    public static List<DriveSpaceInfo> GetFixedDrives()
    {
        var drives = new List<DriveSpaceInfo>();
        // One disk can be mounted in several places. The shortest path is the one people know.
        foreach (var mount in ReadMounts().Where(m => DiskTypes.Contains(m.Type)).OrderBy(m => m.Path.Length).DistinctBy(m => m.Source))
        {
            if (mount.Path.StartsWith("/boot", StringComparison.Ordinal) || mount.Path.StartsWith("/etc/", StringComparison.Ordinal) || mount.Path.StartsWith("/var/lib/", StringComparison.Ordinal)) continue;
            try
            {
                var drive = new DriveInfo(mount.Path);
                if (drive.TotalSize == 0) continue;
                drives.Add(new DriveSpaceInfo
                {
                    Name = mount.Path,
                    Label = mount.Path == "/" ? "System" : Path.GetFileName(mount.Path),
                    TotalBytes = drive.TotalSize,
                    FreeBytes = drive.AvailableFreeSpace
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return drives;
    }

    // ---- Trash

    /// <summary>The trash of the user's own drive. Other drives keep theirs in a .Trash folder, which is left alone.</summary>
    public static string TrashFolder => Path.Combine(Variable("XDG_DATA_HOME")!, "Trash");

    public static (long Bytes, int Items) QueryTrash(string trash)
    {
        var files = Path.Combine(trash, "files");
        if (!Directory.Exists(files) || PathGuard.IsReparsePoint(trash) || PathGuard.IsReparsePoint(files)) return (0, 0);
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            return (new DirectoryInfo(files).EnumerateFiles("*", options).Sum(f => f.Length), Directory.EnumerateFileSystemEntries(files).Count());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (0, 0); }
    }

    public static bool EmptyTrash(string trash)
    {
        if (PathGuard.IsReparsePoint(trash)) return false;
        bool complete = true;
        // A file's entry in "info" goes last: without it, a file that could not be deleted could not be restored.
        foreach (var part in new[] { "files", "info" })
        {
            var folder = Path.Combine(trash, part);
            if (!Directory.Exists(folder) || PathGuard.IsReparsePoint(folder)) continue;
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos().ToList())
            {
                if (part == "info" && Path.Exists(Path.Combine(trash, "files", Path.GetFileNameWithoutExtension(entry.Name)))) continue;
                try
                {
                    // Links are removed, never followed.
                    if (entry is DirectoryInfo { LinkTarget: null } sub) sub.Delete(recursive: true);
                    else entry.Delete();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { complete = false; }
            }
        }
        return complete;
    }

    // ---- Memory

    public static MemoryStatus ReadMemory()
    {
        try { return ParseMemory(File.ReadLines("/proc/meminfo")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return default; }
    }

    internal static MemoryStatus ParseMemory(IEnumerable<string> lines)
    {
        long total = 0, available = 0;
        foreach (var line in lines)
        {
            if (line.StartsWith("MemTotal:", StringComparison.Ordinal)) total = Kilobytes(line);
            else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal)) available = Kilobytes(line);
        }
        return new MemoryStatus(total, available);

        static long Kilobytes(string line) => long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1], CultureInfo.InvariantCulture) * 1024;
    }
}
