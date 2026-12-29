using System.IO;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Motewell.Core;

/// <summary>
/// Reads community cleaning rules in Winapp2.ini format (github.com/MoscaDotTo/Winapp2).
/// Every imported rule is opt-in and still subject to <see cref="PathGuard"/>. An entry that cannot be fully understood
/// is dropped rather than run without the part that was not understood.
/// </summary>
public static class Winapp2Importer
{
    private static readonly string[] RiskyNames =
        ["cookie", "password", "history", "session", "login", "token", "bookmark", "database", "save", "backup", "config"];

    private static readonly Dictionary<string, string> LangSecRefNames = new()
    {
        ["3001"] = "Internet Explorer", ["3002"] = "Windows Explorer", ["3003"] = "System", ["3004"] = "Advanced",
        ["3005"] = "Microsoft Edge", ["3006"] = "Microsoft Edge", ["3021"] = "Applications", ["3022"] = "Internet",
        ["3023"] = "Multimedia", ["3024"] = "Utilities", ["3025"] = "Windows", ["3026"] = "Firefox", ["3027"] = "Opera",
        ["3028"] = "Safari", ["3029"] = "Google Chrome", ["3030"] = "Thunderbird", ["3031"] = "Windows Store",
        ["3033"] = "Vivaldi", ["3034"] = "Brave"
    };

    /// <summary>SpecialDetect codes, translated into folders whose presence means the same.</summary>
    private static readonly Dictionary<string, string[]> SpecialDetectPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DET_CHROME"] = [@"%LocalAppData%\Google\Chrome*\User Data", @"%LocalAppData%\Chromium\User Data"],
        ["DET_MOZILLA"] = [@"%AppData%\Mozilla\Firefox"],
        ["DET_THUNDERBIRD"] = [@"%AppData%\Thunderbird"],
        ["DET_OPERA"] = [@"%AppData%\Opera Software"],
        ["DET_WINSTORE"] = [@"%LocalAppData%\Packages"]
    };

    private static readonly (string Name, Func<IEnumerable<string?>> Values)[] Variables =
    [
        ("%LocalLowAppData%", () => [Path.Combine(Folder(Environment.SpecialFolder.UserProfile), @"AppData\LocalLow")]),
        ("%LocalAppData%", () => [Folder(Environment.SpecialFolder.LocalApplicationData)]),
        ("%CommonAppData%", () => [Folder(Environment.SpecialFolder.CommonApplicationData)]),
        ("%AppData%", () => [Folder(Environment.SpecialFolder.ApplicationData)]),
        ("%UserProfile%", () => [Folder(Environment.SpecialFolder.UserProfile)]),
        // The format means both Program Files folders by this one name.
        ("%ProgramFiles%", () => [Folder(Environment.SpecialFolder.ProgramFiles), Folder(Environment.SpecialFolder.ProgramFilesX86)]),
        ("%Documents%", () => [Folder(Environment.SpecialFolder.MyDocuments)]),
        ("%Pictures%", () => [Folder(Environment.SpecialFolder.MyPictures)]),
        ("%Music%", () => [Folder(Environment.SpecialFolder.MyMusic)]),
        ("%Video%", () => [Folder(Environment.SpecialFolder.MyVideos)]),
        ("%WinDir%", () => [Folder(Environment.SpecialFolder.Windows)])
    ];

    private static string Folder(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder);

    private sealed class Entry(string name)
    {
        public string Name { get; } = name;
        public string Category { get; set; } = "Other";
        public string? Warning { get; set; }
        public string? DetectOs { get; set; }
        public List<string> DetectFiles { get; } = [];
        public List<string> DetectKeys { get; } = [];
        public List<string> SpecialDetects { get; } = [];
        public List<string> FileKeys { get; } = [];
        public List<string> ExcludeKeys { get; } = [];
    }

    /// <summary>True when the file has at least one entry with something to clean, whether or not it applies to this PC.</summary>
    public static bool LooksLikeWinapp2(string iniPath) => ReadEntries(iniPath).Any(e => e.FileKeys.Count > 0);

    public static List<CleaningRule> ParseFile(string iniPath, bool onlyDetectedOnSystem = true)
    {
        if (!File.Exists(iniPath)) return [];

        var rules = new List<CleaningRule>();
        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in ReadEntries(iniPath))
        {
            if (entry.FileKeys.Count == 0) continue;
            if (RiskyNames.Any(k => entry.Name.Contains(k, StringComparison.OrdinalIgnoreCase))) continue;
            if (onlyDetectedOnSystem && !IsDetected(entry)) continue;
            if (ToRule(entry) is not { } rule) continue;

            var baseId = rule.Id;
            for (int n = 2; !usedIds.Add(rule.Id); n++) rule.Id = $"{baseId}_{n}";
            rules.Add(rule);
        }
        return rules;
    }

    private static IEnumerable<Entry> ReadEntries(string iniPath)
    {
        Entry? entry = null;
        foreach (var rawLine in File.ReadLines(iniPath))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] == ';') continue;

            if (line[0] == '[' && line[^1] == ']')
            {
                if (entry is not null) yield return entry;
                entry = new Entry(line[1..^1].Trim().TrimEnd('*').Trim());
                continue;
            }

            int eq = line.IndexOf('=');
            if (entry is null || eq <= 0) continue;
            var value = line[(eq + 1)..].Trim();
            // DetectFile3, FileKey12, ... : the number only makes the key unique.
            switch (line[..eq].Trim().TrimEnd("0123456789".ToCharArray()).ToUpperInvariant())
            {
                case "SECTION": entry.Category = value; break;
                case "LANGSECREF": entry.Category = LangSecRefNames.GetValueOrDefault(value, "Other"); break;
                case "WARNING": entry.Warning = value; break;
                case "DETECTOS": entry.DetectOs = value; break;
                case "DETECTFILE": entry.DetectFiles.Add(value); break;
                case "DETECT": entry.DetectKeys.Add(value); break;
                case "SPECIALDETECT": entry.SpecialDetects.Add(value); break;
                case "FILEKEY": entry.FileKeys.Add(value); break;
                case "EXCLUDEKEY": entry.ExcludeKeys.Add(value); break;
            }
        }
        if (entry is not null) yield return entry;
    }

    private static bool IsDetected(Entry entry)
    {
        if (entry.DetectOs is not null && !MatchesOs(entry.DetectOs, Environment.OSVersion.Version)) return false;
        if (entry.DetectFiles.Count + entry.DetectKeys.Count + entry.SpecialDetects.Count == 0) return true;

        return entry.DetectFiles.Any(PathExists)
            || (OperatingSystem.IsWindows() && entry.DetectKeys.Any(RegistryKeyExists))
            || entry.SpecialDetects.Any(code => SpecialDetectPaths.TryGetValue(code, out var paths) && paths.Any(PathExists));
    }

    /// <summary>DetectOS is "min|max" where either side may be empty: "6.1|" is Windows 7 and later, "|5.1" is XP and earlier.</summary>
    internal static bool MatchesOs(string range, Version os)
    {
        var parts = range.Split('|');
        var current = new Version(os.Major, os.Minor);
        if (Version.TryParse(parts[0], out var min) && current < min) return false;
        return parts.Length < 2 || !Version.TryParse(parts[1], out var max) || current <= max;
    }

    private static bool PathExists(string raw)
    {
        foreach (var path in ExpandVariables(raw))
        {
            if (File.Exists(path) || Directory.Exists(path)) return true;
            if (path.AsSpan().IndexOfAny('*', '?') < 0 || !Path.IsPathFullyQualified(path)) continue;

            // Wildcards may be in the folders, in the last part, or in both, and the last part may be a file.
            foreach (var parent in CleaningPlan.Expand(Path.GetDirectoryName(path) ?? string.Empty))
            {
                try
                {
                    if (Directory.EnumerateFileSystemEntries(parent, Path.GetFileName(path)).Any()) return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        return false;
    }

    [SupportedOSPlatform("windows")]
    private static bool RegistryKeyExists(string raw)
    {
        // "HKCU\Software\Vendor" or "HKCU\Software\Vendor|ValueName"
        var parts = raw.Split('|', 2);
        int slash = parts[0].IndexOf('\\');
        if (slash < 0) return false;
        RegistryHive? hive = parts[0][..slash].ToUpperInvariant() switch
        {
            "HKCU" or "HKEY_CURRENT_USER" => RegistryHive.CurrentUser,
            "HKLM" or "HKEY_LOCAL_MACHINE" => RegistryHive.LocalMachine,
            "HKCR" or "HKEY_CLASSES_ROOT" => RegistryHive.ClassesRoot,
            "HKU" or "HKEY_USERS" => RegistryHive.Users,
            _ => null
        };
        if (hive is null) return false;

        // 32-bit programs register in their own view on 64-bit Windows.
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive.Value, view);
                using var key = root.OpenSubKey(parts[0][(slash + 1)..]);
                if (key is not null && (parts.Length == 1 || key.GetValue(parts[1]) is not null)) return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return false;
    }

    private static CleaningRule? ToRule(Entry entry)
    {
        var exclusions = new List<RuleExclusion>();
        foreach (var raw in entry.ExcludeKeys)
        {
            if (raw.StartsWith("REG|", StringComparison.OrdinalIgnoreCase)) continue; // registry is never touched
            if (ParseExcludeKey(raw) is not { } parsed) return null;
            exclusions.AddRange(parsed);
        }

        var targets = entry.FileKeys.SelectMany(ParseFileKey).ToList();
        if (targets.Count == 0) return null;

        var id = new string(entry.Name.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray()).Trim('_');
        return new CleaningRule
        {
            Id = "winapp2_" + id,
            Name = entry.Name,
            Category = $"Winapp2: {entry.Category}",
            Description = string.IsNullOrWhiteSpace(entry.Warning) ? "Community rule from Winapp2.ini." : $"Community rule. Warning from its author: {entry.Warning}",
            ProtectedNote = "Not checked by Motewell's authors. Sign-ins, system folders and junctions stay protected.",
            SafetyTier = SafetyTier.Optional,
            EnabledByDefault = false,
            Source = "Winapp2",
            Targets = targets,
            Exclusions = exclusions
        };
    }

    /// <summary>"Path|*.log;*.tmp|RECURSE". REMOVESELF is read as RECURSE: the emptied folder itself is kept.</summary>
    private static IEnumerable<RuleTarget> ParseFileKey(string raw)
    {
        var parts = raw.Split('|');
        if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[1])) yield break;

        var pattern = parts[1].Trim();
        bool everything = CleaningPlan.ParsePatterns(pattern) is null;
        bool recursive = parts.Length > 2 && parts[2].Trim().ToUpperInvariant() is "RECURSE" or "REMOVESELF";

        foreach (var path in ExpandVariables(parts[0].Trim()))
        {
            if (!path.Contains('*') && !path.Contains('?') && !PathGuard.IsSafeTargetDirectory(path, out _)) continue;
            yield return new RuleTarget
            {
                Path = path,
                Kind = everything ? TargetKind.DirectoryContents : TargetKind.FilePattern,
                Pattern = everything ? "*" : pattern,
                Recursive = recursive
            };
        }
    }

    /// <summary>"FILE|folder|a.db;b.db", "FILE|folder\a.db", "PATH|folder|*.*" or "PATH|folder". Null when malformed.</summary>
    private static List<RuleExclusion>? ParseExcludeKey(string raw)
    {
        var parts = raw.Split('|', StringSplitOptions.TrimEntries);
        bool isPath = parts[0].Equals("PATH", StringComparison.OrdinalIgnoreCase);
        if (parts.Length < 2 || parts[1].Length == 0 || (!isPath && !parts[0].Equals("FILE", StringComparison.OrdinalIgnoreCase))) return null;

        var folder = parts[1].TrimEnd('\\');
        var patterns = parts.Length > 2 && parts[2].Length > 0 ? parts[2] : null;
        if (patterns is null && !isPath)
        {
            int slash = folder.LastIndexOf('\\');
            if (slash < 0) return null;
            (folder, patterns) = (folder[..slash], folder[(slash + 1)..]);
        }

        var result = new List<RuleExclusion>();
        foreach (var path in ExpandVariables(folder))
        {
            foreach (var pattern in (patterns ?? "*").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                result.Add(new RuleExclusion { Path = path, Pattern = pattern, Recursive = isPath });
        }
        return result;
    }

    private static List<string> ExpandVariables(string raw)
    {
        var results = new List<string> { raw };
        foreach (var (name, values) in Variables)
        {
            if (!raw.Contains(name, StringComparison.OrdinalIgnoreCase)) continue;
            results = results.SelectMany(r => values()
                .Where(v => !string.IsNullOrEmpty(v))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(v => r.Replace(name, v, StringComparison.OrdinalIgnoreCase))).ToList();
        }
        return results.ConvertAll(Environment.ExpandEnvironmentVariables);
    }
}
