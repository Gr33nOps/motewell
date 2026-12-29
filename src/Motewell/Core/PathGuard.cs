using System.IO;

namespace Motewell.Core;

/// <summary>
/// The last line of defence for every rule, whether built in, custom or imported.
/// A target is only cleaned when both the path as written and the real path on disk pass these checks.
/// </summary>
public static class PathGuard
{
    /// <summary>
    /// File and folder names that hold sign-ins, sessions, databases, settings or chats.
    /// Skipped wherever they turn up inside a folder that is being cleaned.
    /// </summary>
    public static readonly HashSet<string> ProtectedSegmentNames = new(StringComparer.OrdinalIgnoreCase)
    {
        // Chromium / Electron profile data
        "Cookies", "Cookies-journal", "Extension Cookies", "Login Data", "Login Data-journal",
        "Login Data For Account", "Web Data", "Web Data-journal", "Local Storage", "Session Storage",
        "IndexedDB", "Network", "Preferences", "Secure Preferences", "Local State", "Bookmarks",
        "Bookmarks.bak", "History", "History-journal", "Extensions", "Extension State",
        "Local Extension Settings", "Sync Extension Settings", "Sync Data", "File System", "databases",
        // Firefox family profile data
        "cookies.sqlite", "places.sqlite", "favicons.sqlite", "formhistory.sqlite", "permissions.sqlite",
        "webappsstore.sqlite", "storage.sqlite", "key4.db", "cert9.db", "logins.json", "logins-backup.json",
        "prefs.js", "sessionstore.jsonlz4", "sessionstore-backups", "bookmarkbackups",
        // Editors, AI tools, packaged apps, games
        "globalStorage", "workspaceStorage", "LocalState", "vm_bundles", "claude-code-sessions",
        "local-agent-mode-sessions", "sessions", "sqlite", "brain", "conversations", "scratch", "Saved Games"
    };

    /// <summary>
    /// Names that may not appear anywhere in a target's own path. Shorter than <see cref="ProtectedSegmentNames"/>
    /// because words such as "scratch" or "sessions" are ordinary folder names higher up a path.
    /// </summary>
    private static readonly HashSet<string> ForbiddenTargetSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cookies", "Login Data", "Local Storage", "Session Storage", "IndexedDB", "Local Extension Settings",
        "Sync Data", "globalStorage", "workspaceStorage", "LocalState", "vm_bundles", "claude-code-sessions",
        "local-agent-mode-sessions", "Saved Games", "sessionstore-backups", "bookmarkbackups",
        "WindowsApps", "WinSxS", "System Volume Information", "$Recycle.Bin"
    };

    private static readonly HashSet<string> ForbiddenRootFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Boot", "EFI", "Recovery", "Config.Msi", "Windows.old", "PerfLogs", "$WinREAgent"
    };

    /// <summary>The only parts of the Windows folder that hold disposable files.</summary>
    private static readonly string[] CleanableWindowsFolders =
    [
        "Temp", "Logs", "Minidump", "LiveKernelReports", "Prefetch",
        @"SoftwareDistribution\Download", @"SoftwareDistribution\DeliveryOptimization",
        @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"
    ];

    /// <summary>Cache folders, relative to a Chromium/Electron profile, that the app rebuilds by itself.</summary>
    public static readonly string[] SafeElectronCacheRelPaths =
    [
        @"Cache\Cache_Data", "Cache", "Code Cache", "GPUCache", "GrShaderCache", "ShaderCache",
        "GraphiteDawnCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "GPUPersistentCache",
        @"Crashpad\reports", "Crash Reports", "logs", "CachedData", "CachedExtensions", "CachedExtensionVSIXs"
    ];

    /// <summary>
    /// Storage that a running app holds references into. Cleaned only while the app is closed, and never for browsers.
    /// "Service Worker\ScriptCache" is deliberately absent: its entries are referenced by "Service Worker\Database",
    /// and removing one without the other leaves broken service worker registrations behind.
    /// </summary>
    public static readonly string[] ClosedAppOnlyRelPaths = [@"Service Worker\CacheStorage", "blob_storage"];

    private static readonly Locations Known = Locations.Discover();

    /// <summary>Full path without a trailing separator or \\?\ prefix. Drive roots keep theirs ("C:\").</summary>
    public static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(StripExtendedPrefix(path)));

    public static string StripExtendedPrefix(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + path[8..];
        return path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal) ? path[4..] : path;
    }

    /// <summary>
    /// Adds the \\?\ prefix so Win32 neither limits the length nor "fixes" names ending in a dot or space,
    /// which could otherwise make a delete hit a different file.
    /// </summary>
    public static string ToExtended(string normalizedPath)
    {
        if (normalizedPath.StartsWith(@"\\?\", StringComparison.Ordinal)) return normalizedPath;
        return normalizedPath.StartsWith(@"\\", StringComparison.Ordinal)
            ? @"\\?\UNC\" + normalizedPath[2..]
            : @"\\?\" + normalizedPath;
    }

    /// <summary>True for junctions and symlinks, and for anything whose attributes cannot be read.</summary>
    public static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch
        {
            return true;
        }
    }

    public static bool IsSafeTargetDirectory(string path, out string? reason) => TryResolveTarget(path, out _, out reason);

    /// <summary>
    /// Validates a target and returns its real location, with 8.3 names, SUBST drives and relocated profiles resolved.
    /// Two spellings of one folder therefore always resolve to the same string.
    /// </summary>
    public static bool TryResolveTarget(string path, out string realPath, out string? reason)
    {
        realPath = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            reason = "Refused: empty path";
            return false;
        }

        string full;
        try
        {
            if (!Path.IsPathFullyQualified(path))
            {
                reason = $"Refused: not a full path ({path})";
                return false;
            }
            full = Normalize(path);
        }
        catch
        {
            reason = "Refused: invalid path";
            return false;
        }

        reason = FindBlockReason(full);
        if (reason is not null) return false;

        for (var dir = full; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            // A whole profile can legitimately live behind a junction; anything below it may not.
            if (IsReparsePoint(dir) && !Known.RelocatableBases.Contains(dir))
            {
                reason = $"Skipped: {dir} is a junction or symlink";
                return false;
            }
        }

        realPath = WindowsNative.GetFinalPath(full) ?? full;
        if (!realPath.Equals(full, StringComparison.OrdinalIgnoreCase))
            reason = FindBlockReason(realPath);
        return reason is null;
    }

    private static string? FindBlockReason(string full)
    {
        var root = Path.GetPathRoot(full);
        if (string.IsNullOrEmpty(root) || Path.TrimEndingDirectorySeparator(root).Equals(Path.TrimEndingDirectorySeparator(full), StringComparison.OrdinalIgnoreCase))
            return "Refused: a whole drive or share cannot be cleaned";

        // \\pc\C$\... would sidestep every check that compares local paths.
        if (full.StartsWith(@"\\", StringComparison.Ordinal) && Path.TrimEndingDirectorySeparator(root).EndsWith('$'))
            return "Refused: administrative shares are protected";

        foreach (var blocked in Known.Blocked)
        {
            if (IsSameOrInside(blocked, full))
                return $"Refused: {full} is, or contains, a protected folder";
        }

        foreach (var tree in Known.BlockedTrees)
        {
            if (IsSameOrInside(full, tree))
                return $"Refused: {tree} is protected";
        }

        foreach (var parent in Known.BlockedParents)
        {
            if (parent.Equals(Path.GetDirectoryName(full), StringComparison.OrdinalIgnoreCase))
                return $"Refused: {full} is an application's main folder";
        }

        foreach (var windows in Known.WindowsFolders)
        {
            if (IsSameOrInside(full, windows) && !CleanableWindowsFolders.Any(c => IsSameOrInside(full, Path.Combine(windows, c))))
                return "Refused: this part of the Windows folder is protected";
        }

        foreach (var users in Known.UsersRoots)
        {
            if (IsSameOrInside(full, users) && !Known.Profiles.Any(p => IsSameOrInside(full, p)))
                return "Refused: another user's profile";
        }

        var segments = full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length > 0 && ForbiddenRootFolders.Contains(segments[0]))
            return $"Refused: {segments[0]} is a system folder";
        var forbidden = segments.FirstOrDefault(ForbiddenTargetSegments.Contains);
        return forbidden is null ? null : $"Refused: \"{forbidden}\" holds app data, not cache";
    }

    /// <summary>Both arguments must already be normalized.</summary>
    public static bool IsSameOrInside(string path, string folder)
    {
        if (!path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) return false;
        return path.Length == folder.Length || folder[^1] == Path.DirectorySeparatorChar || path[folder.Length] == Path.DirectorySeparatorChar;
    }

    public static bool IsProtectedFileOrFolderName(string name, IReadOnlyCollection<string>? extraExcludes = null) =>
        IsProtectedFileOrFolderName(name.AsSpan(), extraExcludes);

    public static bool IsProtectedFileOrFolderName(ReadOnlySpan<char> name, IReadOnlyCollection<string>? extraExcludes = null)
    {
        if (ProtectedSegmentNames.GetAlternateLookup<ReadOnlySpan<char>>().Contains(name))
            return true;

        if (extraExcludes is { Count: > 0 })
        {
            foreach (var exclude in extraExcludes)
            {
                if (name.Equals(exclude, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }

    /// <summary>Well-known folders of this PC, each stored both as configured and as it really is on disk.</summary>
    private sealed class Locations
    {
        /// <summary>May not be cleaned themselves, nor may any folder above them.</summary>
        public HashSet<string> Blocked { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Nothing at or below these may be cleaned.</summary>
        public HashSet<string> BlockedTrees { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Direct children may not be cleaned, deeper folders may.</summary>
        public HashSet<string> BlockedParents { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> WindowsFolders { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> UsersRoots { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Profiles { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> RelocatableBases { get; } = new(StringComparer.OrdinalIgnoreCase);

        public static Locations Discover()
        {
            var k = new Locations();
            static string Folder(Environment.SpecialFolder f) => Environment.GetFolderPath(f, Environment.SpecialFolderOption.DoNotVerify);

            var profile = Folder(Environment.SpecialFolder.UserProfile);
            var local = Folder(Environment.SpecialFolder.LocalApplicationData);
            var roaming = Folder(Environment.SpecialFolder.ApplicationData);
            var programData = Folder(Environment.SpecialFolder.CommonApplicationData);
            var windows = Folder(Environment.SpecialFolder.Windows);

            Add(k.Profiles, profile);
            Add(k.WindowsFolders, windows);
            Add(k.UsersRoots, Path.GetDirectoryName(profile));

            foreach (var f in new[] { profile, local, roaming, programData, windows })
            {
                Add(k.Blocked, f);
                for (var dir = f; !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
                    k.RelocatableBases.Add(Path.TrimEndingDirectorySeparator(dir));
            }

            foreach (var f in new[]
            {
                Environment.SpecialFolder.Desktop, Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments,
                Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyMusic,
                Environment.SpecialFolder.Favorites, Environment.SpecialFolder.StartMenu, Environment.SpecialFolder.CommonStartMenu
            })
                Add(k.Blocked, Folder(f));

            foreach (var name in new[] { "Desktop", "Documents", "Pictures", "Videos", "Music", "Downloads", "OneDrive", "Contacts", ".cache", ".config" })
                Add(k.Blocked, Under(profile, name));
            foreach (var variable in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
                Add(k.Blocked, Environment.GetEnvironmentVariable(variable));
            foreach (var name in new[] { "Programs", "Packages", "Microsoft", @"Microsoft\Windows", "Google", "Mozilla" })
                Add(k.Blocked, Under(local, name));
            foreach (var name in new[] { "Microsoft", @"Microsoft\Windows", "Mozilla" })
                Add(k.Blocked, Under(roaming, name));
            foreach (var name in new[] { "Microsoft", @"Microsoft\Windows" })
                Add(k.Blocked, Under(programData, name));
            Add(k.Blocked, Under(profile, @"AppData\LocalLow"));

            foreach (var name in new[] { ".ssh", ".gnupg", ".aws", ".azure", ".kube" })
                Add(k.BlockedTrees, Under(profile, name));
            foreach (var home in AiApps.Homes)
            {
                Add(k.Blocked, Under(profile, home));
                Add(k.BlockedTrees, Under(profile, home));
            }
            foreach (var variable in AiApps.HomeVariables)
            {
                // Neither these folders nor any folder above them. A value such as the profile itself would block everything.
                if (Environment.GetEnvironmentVariable(variable) is not { Length: > 0 } home || k.RelocatableBases.Contains(Path.TrimEndingDirectorySeparator(home))) continue;
                Add(k.Blocked, home);
                Add(k.BlockedTrees, home);
            }
            Add(k.BlockedTrees, Under(programData, "Package Cache")); // needed to repair or uninstall MSI software

            foreach (var f in new[] { Folder(Environment.SpecialFolder.ProgramFiles), Folder(Environment.SpecialFolder.ProgramFilesX86), Environment.GetEnvironmentVariable("ProgramW6432") })
            {
                Add(k.Blocked, f);
                Add(k.BlockedParents, f);
            }
            Add(k.BlockedParents, Under(local, "Packages"));
            Add(k.BlockedParents, Under(local, "Programs"));
            return k;
        }

        private static string? Under(string parent, string child) => string.IsNullOrEmpty(parent) ? null : Path.Combine(parent, child);

        private static void Add(HashSet<string> set, string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var full = Normalize(path);
                if (Path.GetPathRoot(full) == full) return;
                set.Add(full);
                if (WindowsNative.GetFinalPath(full) is { } real) set.Add(real);
            }
            catch { /* a malformed variable protects nothing */ }
        }
    }
}
