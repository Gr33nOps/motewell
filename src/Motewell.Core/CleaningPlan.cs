using System.IO;
using System.Text.RegularExpressions;

namespace Motewell.Core;

/// <summary>One real folder that a rule will clean.</summary>
internal sealed record PlannedFolder(string Root, string[]? Patterns, bool Recursive, int MinAgeMinutes)
{
    public bool CoversWholeTree => Patterns is null && Recursive;
}

internal sealed record PlannedExclusion(string Folder, string Pattern, bool Recursive);

internal sealed class PlannedRule(CleaningRule rule)
{
    public CleaningRule Rule { get; } = rule;
    public List<PlannedFolder> Folders { get; } = [];
    public List<PlannedExclusion> Exclusions { get; } = [];
    public List<string> Notes { get; } = [];
    public List<string> RunningApps { get; init; } = [];
    public bool IncludesRecycleBin { get; set; }

    /// <summary>Folders that belong to a more specific target and are therefore not entered from a parent folder.</summary>
    public required IReadOnlySet<string> ForeignRoots { get; init; }

    /// <summary>Linux only: what running programs have open. Windows guards open files itself.</summary>
    public required IReadOnlySet<string> OpenPaths { get; init; }
}

/// <summary>
/// Turns rules into real folders and gives every folder exactly one owner. Without this, a folder reachable through two
/// rules is counted twice, and unticking one rule would not protect its folder from another rule covering the parent.
/// </summary>
internal static partial class CleaningPlan
{
    [GeneratedRegex(@"%[^%\\/]+%")]
    private static partial Regex UnresolvedVariable();

    public static List<PlannedRule> Build(IReadOnlyList<CleaningRule> rules, IReadOnlySet<string> runningProcesses, CancellationToken ct)
    {
        // Community rules see each other's folders as well; ours ignore them, so importing a file never changes built-in results.
        var ownRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var owners = new Dictionary<string, CleaningRule>(StringComparer.OrdinalIgnoreCase);

        IReadOnlySet<string> openPaths = new HashSet<string>();
        if (!OperatingSystem.IsWindows())
        {
            openPaths = LinuxNative.ReadOpenPaths();
            foreach (var mount in LinuxNative.ReadMounts())
            {
                ownRoots.Add(mount.Path);
                allRoots.Add(mount.Path);
            }
        }

        var planned = new PlannedRule[rules.Count];
        Parallel.For(0, rules.Count, new ParallelOptions { CancellationToken = ct }, i =>
        {
            var rule = rules[i];
            var plan = new PlannedRule(rule)
            {
                RunningApps = RunningApps.Find(rule, runningProcesses),
                ForeignRoots = IsCommunity(rule) ? allRoots : ownRoots,
                OpenPaths = openPaths
            };
            Resolve(plan, runningProcesses);
            planned[i] = plan;
        });

        // Whole trees claim their folders first, so a pattern target inside one is recognised as already covered.
        foreach (bool wholeTrees in new[] { true, false })
        {
            foreach (var plan in planned.OrderBy(p => IsCommunity(p.Rule)))
            {
                bool community = IsCommunity(plan.Rule);
                foreach (var folder in plan.Folders.Where(f => f.CoversWholeTree == wholeTrees).ToList())
                {
                    ct.ThrowIfCancellationRequested();
                    if (FindOwner(folder, community) is { } owner)
                    {
                        plan.Folders.Remove(folder);
                        if (owner != plan.Rule) plan.Notes.Add($"{folder.Root} is already covered by \"{owner.Name}\"");
                    }
                    else if (wholeTrees)
                    {
                        owners[folder.Root] = plan.Rule;
                        allRoots.Add(folder.Root);
                        if (!community) ownRoots.Add(folder.Root);
                    }
                }
            }
        }
        return [.. planned];

        CleaningRule? FindOwner(PlannedFolder folder, bool community)
        {
            if (owners.TryGetValue(folder.Root, out var exact)) return exact;
            for (var dir = Path.GetDirectoryName(folder.Root); dir is not null; dir = Path.GetDirectoryName(dir))
            {
                if (!owners.TryGetValue(dir, out var owner)) continue;
                // A nested tree keeps its own entry, except where a community rule reaches into one of ours.
                if (!folder.CoversWholeTree || (community && !IsCommunity(owner))) return owner;
            }
            return null;
        }
    }

    private static bool IsCommunity(CleaningRule rule) => rule.Source == "Winapp2";

    private static void Resolve(PlannedRule plan, IReadOnlySet<string> runningProcesses)
    {
        var rule = plan.Rule;
        bool appRunning = plan.RunningApps.Count > 0;

        foreach (var target in rule.Targets)
        {
            if (target.Kind == TargetKind.RecycleBin)
            {
                plan.IncludesRecycleBin = true;
                continue;
            }

            foreach (var match in Expand(target.Path))
            {
                if (!PathGuard.TryResolveTarget(match, out var root, out var reason, searchOnly: target.Kind == TargetKind.ElectronCacheScan))
                {
                    // A profile wildcard also matches folders like IndexedDB. Passing over those is expected, not news.
                    if (target.Kind != TargetKind.ElectronCacheScan || !target.Path.Contains('*')) AddNote(reason);
                    continue;
                }

                if (target.RequireAppClosed && appRunning)
                {
                    AddNote($"Skipped while {string.Join(" and ", plan.RunningApps)} is open: {root}");
                    continue;
                }

                if (target.Kind == TargetKind.ElectronCacheScan)
                {
                    foreach (var cache in FindElectronCaches(root, includeSiteStorage: !target.KeepSiteStorage && !appRunning))
                        AddFolder(new PlannedFolder(cache, null, true, target.MinAgeMinutes));
                }
                else if (target.Kind == TargetKind.UnpackedApps)
                {
                    foreach (var app in Expand(Path.Combine(root, "*")))
                    {
                        var name = Path.GetFileName(app);
                        IReadOnlySet<string>? inUse = null;
                        bool open = runningProcesses.Contains(name);
                        if (open && (inUse = RunningApps.FoldersInUse(name, app)) is null)
                        {
                            AddNote($"Skipped while {name} is open: {app}");
                            continue;
                        }
                        // While the app is open, its other copies are left over from earlier versions.
                        foreach (var copy in open ? Expand(Path.Combine(app, "*")).Where(c => !inUse!.Contains(c)) : [app])
                        {
                            if (PathGuard.TryResolveTarget(copy, out var real, out _)) AddFolder(new PlannedFolder(real, null, true, target.MinAgeMinutes));
                        }
                    }
                }
                else
                {
                    AddFolder(new PlannedFolder(root, ParsePatterns(target.Pattern), target.Recursive, target.MinAgeMinutes));
                }
            }
        }

        foreach (var exclusion in rule.Exclusions)
        {
            foreach (var match in Expand(exclusion.Path))
                plan.Exclusions.Add(new PlannedExclusion(Machine.GetFinalPath(match) ?? match, exclusion.Pattern, exclusion.Recursive));
        }

        void AddFolder(PlannedFolder folder)
        {
            if (plan.OpenPaths.Count > 0)
            {
                var inUse = plan.OpenPaths.Where(p => p.Length > folder.Root.Length && PathGuard.IsSameOrInside(p, folder.Root)).ToList();
                if (inUse.Count > 0 && folder.MinAgeMinutes == 0)
                {
                    // A cache an app is working with, even if we do not know the app.
                    AddNote($"Skipped while in use: {folder.Root}");
                    return;
                }
                // In a shared temporary folder, everything next to an open file belongs to the same program.
                foreach (var path in inUse)
                {
                    int end = path.IndexOf('/', folder.Root.Length + 1);
                    var child = end < 0 ? path : path[..end];
                    if (!plan.Exclusions.Any(e => e.Folder == child)) plan.Exclusions.Add(new PlannedExclusion(child, "*", true));
                }
            }
            // The same folder is often reachable twice, e.g. %TEMP% and %LOCALAPPDATA%\Temp.
            if (!plan.Folders.Any(f => f.Root.Equals(folder.Root, StringComparison.OrdinalIgnoreCase)
                && (f.CoversWholeTree || (f.Recursive == folder.Recursive && (f.Patterns ?? []).SequenceEqual(folder.Patterns ?? [])))))
                plan.Folders.Add(folder);
        }

        void AddNote(string? note)
        {
            if (note is not null && !plan.Notes.Contains(note)) plan.Notes.Add(note);
        }
    }

    internal static string[]? ParsePatterns(string? pattern)
    {
        var parts = (pattern ?? "*").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 0 || parts.Any(p => p is "*" or "*.*") ? null : parts;
    }

    /// <summary>
    /// Expands environment variables and wildcards in folder names. Returns only existing folders, and nothing at all
    /// when a variable is not defined on this PC.
    /// </summary>
    internal static List<string> Expand(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return [];
        var expanded = (OperatingSystem.IsWindows() ? Environment.ExpandEnvironmentVariables(rawPath.Trim()) : LinuxNative.ExpandVariables(rawPath.Trim())).Replace("\"", string.Empty);
        // A relative value would be resolved against the current folder, which is never what a rule means.
        if (UnresolvedVariable().IsMatch(expanded) || !Path.IsPathFullyQualified(expanded)) return [];

        try
        {
            expanded = PathGuard.Normalize(expanded);
        }
        catch
        {
            return [];
        }

        if (expanded.AsSpan().IndexOfAny('*', '?') < 0)
            return Directory.Exists(expanded) ? [expanded] : [];

        var root = Path.GetPathRoot(expanded)!;
        var segments = expanded[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        int firstWildcard = Array.FindIndex(segments, IsWildcard);
        var current = new List<string> { Path.Combine([root, .. segments[..firstWildcard]]) };

        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        foreach (var segment in segments[firstWildcard..])
        {
            var next = new List<string>();
            foreach (var dir in current)
            {
                if (!IsWildcard(segment))
                {
                    var candidate = Path.Combine(dir, segment);
                    if (Directory.Exists(candidate) && !PathGuard.IsReparsePoint(candidate)) next.Add(candidate);
                    continue;
                }
                try
                {
                    next.AddRange(Directory.EnumerateDirectories(dir, segment, options));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // missing or unreadable: nothing to clean there
                }
            }
            current = next;
        }
        return current.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        static bool IsWildcard(string s) => s.AsSpan().IndexOfAny('*', '?') >= 0;
    }

    /// <summary>Known cache folders of a Chromium/Electron profile and of each of its Partitions.</summary>
    internal static List<string> FindElectronCaches(string profile, bool includeSiteStorage)
    {
        var found = new List<string>();
        Check(profile);

        var partitions = Path.Combine(profile, "Partitions");
        if (Directory.Exists(partitions) && !PathGuard.IsReparsePoint(partitions))
        {
            try
            {
                foreach (var partition in Directory.EnumerateDirectories(partitions, "*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }))
                    Check(partition);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return found;

        void Check(string baseDir)
        {
            foreach (var relative in includeSiteStorage ? PathGuard.SafeElectronCacheRelPaths.Concat(PathGuard.ClosedAppOnlyRelPaths) : PathGuard.SafeElectronCacheRelPaths)
            {
                var full = Path.Combine(baseDir, relative);
                // Cache\Cache_Data lies inside Cache; whichever exists first in the list wins.
                if (relative == "Cache" && found.Contains(Path.Combine(full, "Cache_Data"), StringComparer.OrdinalIgnoreCase)) continue;
                if (Directory.Exists(full) && PathGuard.TryResolveTarget(full, out var real, out _)) found.Add(real);
            }
        }
    }
}
