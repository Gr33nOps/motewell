using System.Globalization;
using System.Text.Json.Serialization;

namespace Motewell.Core;

[JsonConverter(typeof(JsonStringEnumConverter<SafetyTier>))]
public enum SafetyTier
{
    /// <summary>Disposable files that apps and Windows rebuild unnoticed. Selected by default.</summary>
    Safe,

    /// <summary>Safe to delete, but costs a long rebuild or download, or cannot be undone. Opt-in.</summary>
    Optional
}

[JsonConverter(typeof(JsonStringEnumConverter<TargetKind>))]
public enum TargetKind
{
    /// <summary>Everything inside the folder. The folder itself stays.</summary>
    DirectoryContents,

    /// <summary>Files matching Pattern. Several patterns are separated by semicolons.</summary>
    FilePattern,

    /// <summary>The Recycle Bin on all drives.</summary>
    RecycleBin,

    /// <summary>Only the known cache folders of a Chromium/Electron profile, never its sign-ins or databases.</summary>
    ElectronCacheScan,

    /// <summary>The copies that single-file .NET apps unpack for themselves, one folder per app, except the ones in use. A missing copy is unpacked again at the next start.</summary>
    UnpackedApps
}

public sealed class RuleTarget
{
    public string Path { get; set; } = string.Empty;
    public TargetKind Kind { get; set; } = TargetKind.DirectoryContents;
    public string? Pattern { get; set; }
    public bool Recursive { get; set; } = true;

    /// <summary>Keeps files created or changed within this many minutes.</summary>
    public int MinAgeMinutes { get; set; }

    /// <summary>For browsers: leaves site-owned storage alone, because web apps keep offline downloads in it.</summary>
    public bool KeepSiteStorage { get; set; }

    /// <summary>Skips this target while one of the rule's apps is running.</summary>
    public bool RequireAppClosed { get; set; }
}

/// <summary>Files or folders a rule must leave alone, as given by ExcludeKey lines in Winapp2.ini.</summary>
public sealed class RuleExclusion
{
    public string Path { get; set; } = string.Empty;
    public string Pattern { get; set; } = "*";
    public bool Recursive { get; set; }
}

public sealed class CleaningRule
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = "General";
    public string Description { get; set; } = string.Empty;
    public string ProtectedNote { get; set; } = string.Empty;
    public SafetyTier SafetyTier { get; set; } = SafetyTier.Safe;
    public bool RequiresAdmin { get; set; }
    public bool EnabledByDefault { get; set; } = true;
    public string Source { get; set; } = "BuiltIn";
    public List<RuleTarget> Targets { get; set; } = [];
    public List<string> ExcludeNames { get; set; } = [];
    public List<RuleExclusion> Exclusions { get; set; } = [];

    /// <summary>App display name to process names, used to tell when a cache is in use.</summary>
    public Dictionary<string, List<string>> Apps { get; set; } = [];
}

public sealed record ScannedLocation(string Path, long Bytes, int Files);

public sealed class RuleScanResult
{
    public required CleaningRule Rule { get; init; }
    public long TotalBytes { get; set; }
    public int FileCount { get; set; }
    public List<ScannedLocation> Locations { get; } = [];
    public List<string> Notes { get; } = [];
    public List<string> RunningApps { get; } = [];
    public IReadOnlyList<string> ResolvedPaths => Locations.ConvertAll(l => l.Path);
}

public sealed class RuleCleanSummary
{
    public required string RuleId { get; init; }
    public required string RuleName { get; init; }
    public long BytesFreed { get; set; }
    public int FilesDeleted { get; set; }

    /// <summary>Files that were in use or that this account may not delete.</summary>
    public int FilesSkippedLocked { get; set; }

    /// <summary>Entries kept because their name marks them as user data.</summary>
    public int FilesSkippedProtected { get; set; }
    public List<string> Warnings { get; } = [];
}

public sealed class CleanReport
{
    public bool WasDryRun { get; init; }
    public bool WasCancelled { get; set; }
    public TimeSpan Duration { get; set; }
    public long TotalBytesFreed => Items.Sum(i => i.BytesFreed);
    public int TotalFilesDeleted => Items.Sum(i => i.FilesDeleted);
    public int TotalFilesSkippedLocked => Items.Sum(i => i.FilesSkippedLocked);
    public List<RuleCleanSummary> Items { get; } = [];
}

public sealed class DriveSpaceInfo
{
    private const long GB = 1024L * 1024 * 1024;

    public string Name { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public long TotalBytes { get; init; }
    public long FreeBytes { get; init; }
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
    public double UsedPercent => TotalBytes > 0 ? Math.Round((double)UsedBytes / TotalBytes * 100.0, 1) : 0;

    // Capped both ways: 90% of a 4 TB drive is plenty of room, and 8 GB free on a 10 GB partition is too.
    public bool IsCritical => FreeBytes < Math.Min(10 * GB, TotalBytes / 10);
    public bool IsWarning => !IsCritical && FreeBytes < Math.Min(25 * GB, TotalBytes / 5);
}

public sealed class UserSettings
{
    public Dictionary<string, bool> RuleSelections { get; set; } = [];
    public List<CleaningRule> CustomRules { get; set; } = [];
    public bool Winapp2Enabled { get; set; }
    public bool FreeMemoryWithClean { get; set; }
    public bool ClearFileCache { get; set; }
    public DateTime? LastCleanUtc { get; set; }
    public long LifetimeBytesFreed { get; set; }
    public int TotalCleansRun { get; set; }
    public Look Look { get; set; } = new();

    public bool IsSelected(CleaningRule rule) => RuleSelections.TryGetValue(rule.Id, out var saved) ? saved : rule.EnabledByDefault;

    public void RecordClean(CleanReport report)
    {
        LastCleanUtc = DateTime.UtcNow;
        LifetimeBytesFreed += report.TotalBytesFreed;
        TotalCleansRun++;
    }
}

public static class ByteFormatter
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB"];

    /// <summary>Three significant digits, in the user's number format: 512 B, 4.2 MB, 38 MB, 1.25 GB.</summary>
    public static string Format(long bytes, CultureInfo? culture = null)
    {
        double value = Math.Max(0, bytes);
        int unit = 0;
        while (value >= 999.5 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        var format = unit == 0 || value >= 99.95 ? "0" : value >= 9.995 ? "0.#" : "0.##";
        return $"{value.ToString(format, culture ?? CultureInfo.CurrentCulture)} {Units[unit]}";
    }
}
