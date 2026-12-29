using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;

namespace Motewell.Core;

public sealed class CleaningEngine(Func<IReadOnlySet<string>>? runningProcesses = null)
{
    private const int ProgressInterval = 256;
    private static readonly int Workers = Math.Clamp(Environment.ProcessorCount, 2, 8);

    private static readonly EnumerationOptions ListOptions = new()
    {
        AttributesToSkip = 0, // hidden and system files are junk too; links are filtered in Walk
        IgnoreInaccessible = true,
        RecurseSubdirectories = false
    };

    private readonly Func<IReadOnlySet<string>> _runningProcesses = runningProcesses ?? RunningApps.Snapshot;

    public static List<string> ExpandPathPattern(string rawPath) => CleaningPlan.Expand(rawPath);

    public RuleScanResult ScanRule(CleaningRule rule, CancellationToken ct = default) =>
        Measure(CleaningPlan.Build([rule], _runningProcesses(), ct)[0], ct);

    public async Task<List<RuleScanResult>> ScanAllAsync(
        IEnumerable<CleaningRule> rules,
        IProgress<(int Done, int Total, string CurrentName)>? progress = null,
        CancellationToken ct = default)
    {
        var ruleList = rules.ToList();
        var plan = await Task.Run(() => CleaningPlan.Build(ruleList, _runningProcesses(), ct), ct).ConfigureAwait(false);
        var results = new RuleScanResult[plan.Count];
        int completed = 0;

        await Parallel.ForEachAsync(
            Enumerable.Range(0, plan.Count),
            new ParallelOptions { MaxDegreeOfParallelism = Workers, CancellationToken = ct },
            (i, token) =>
            {
                results[i] = Measure(plan[i], token);
                progress?.Report((Interlocked.Increment(ref completed), plan.Count, plan[i].Rule.Name));
                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);

        return [.. results];
    }

    /// <param name="rules">The rules to clean.</param>
    /// <param name="knownRules">
    /// Every rule the user can see. Folders belonging to a rule that is not in <paramref name="rules"/> are left alone,
    /// even when they lie inside a folder that is cleaned.
    /// </param>
    /// <returns>Always a report, also after cancellation, because files deleted up to then are gone.</returns>
    public async Task<CleanReport> CleanRulesAsync(
        IEnumerable<CleaningRule> rules,
        bool dryRun,
        IProgress<(int Done, int Total, string CurrentName, long FreedSoFar)>? progress = null,
        CancellationToken ct = default,
        IEnumerable<CleaningRule>? knownRules = null)
    {
        var timer = Stopwatch.StartNew();
        var report = new CleanReport { WasDryRun = dryRun };
        var selected = rules.ToHashSet();
        var all = (knownRules ?? []).Union(selected).ToList();

        await Task.Run(() =>
        {
            try
            {
                var plan = CleaningPlan.Build(all, _runningProcesses(), ct).Where(p => selected.Contains(p.Rule)).ToList();
                for (int i = 0; i < plan.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var rule = plan[i].Rule;
                    long freedBefore = report.TotalBytesFreed;
                    var summary = new RuleCleanSummary { RuleId = rule.Id, RuleName = rule.Name };
                    report.Items.Add(summary);
                    int done = i;
                    Clean(plan[i], dryRun, summary, () => progress?.Report((done, plan.Count, rule.Name, freedBefore + summary.BytesFreed)), ct);
                    progress?.Report((i + 1, plan.Count, rule.Name, freedBefore + summary.BytesFreed));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                report.WasCancelled = true;
            }
        }, CancellationToken.None).ConfigureAwait(false);

        report.Duration = timer.Elapsed;
        return report;
    }

    private static RuleScanResult Measure(PlannedRule plan, CancellationToken ct)
    {
        var result = new RuleScanResult { Rule = plan.Rule };
        result.Notes.AddRange(plan.Notes);
        result.RunningApps.AddRange(plan.RunningApps);

        if (plan.IncludesRecycleBin)
        {
            var (bytes, items) = Machine.QueryTrash();
            result.TotalBytes += bytes;
            result.FileCount += items;
        }

        foreach (var folder in plan.Folders)
        {
            var (bytes, files) = MeasureFolder(plan, folder, ct);
            result.Locations.Add(new ScannedLocation(folder.Root, bytes, files));
            result.TotalBytes += bytes;
            result.FileCount += files;
        }
        result.Locations.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        return result;
    }

    private static (long Bytes, int Files) MeasureFolder(PlannedRule plan, PlannedFolder folder, CancellationToken ct)
    {
        long totalBytes = 0;
        int totalFiles = 0;

        // Package caches hold hundreds of thousands of files. Fan out until there is enough work to share, then measure in parallel.
        var pending = new Queue<string>([PathGuard.ToExtended(folder.Root)]);
        while (pending.Count is > 0 and < 64)
            MeasureOne(pending.Dequeue(), pending.Enqueue, ref totalBytes, ref totalFiles);

        if (pending.Count > 0)
        {
            Parallel.ForEach(pending, new ParallelOptions { MaxDegreeOfParallelism = Workers, CancellationToken = ct }, start =>
            {
                long bytes = 0;
                int files = 0;
                var stack = new Stack<string>([start]);
                while (stack.TryPop(out var dir))
                    MeasureOne(dir, stack.Push, ref bytes, ref files);
                Interlocked.Add(ref totalBytes, bytes);
                Interlocked.Add(ref totalFiles, files);
            });
        }
        return (totalBytes, totalFiles);

        void MeasureOne(string dir, Action<string> onFolder, ref long bytes, ref int files)
        {
            long dirBytes = 0;
            int dirFiles = 0;
            ListFolder(dir, plan, folder, ct,
                (ref FileSystemEntry file) => { dirBytes += file.Length; dirFiles++; },
                (ref FileSystemEntry sub) => onFolder(sub.ToFullPath()),
                onProtected: null);
            bytes += dirBytes;
            files += dirFiles;
        }
    }

    private static void Clean(PlannedRule plan, bool dryRun, RuleCleanSummary summary, Action onProgress, CancellationToken ct)
    {
        summary.Warnings.AddRange(plan.Notes);

        if (plan.IncludesRecycleBin)
        {
            var (bytes, items) = Machine.QueryTrash();
            if (items > 0)
            {
                if (dryRun || Machine.EmptyTrash())
                {
                    var (bytesLeft, itemsLeft) = dryRun ? (0L, 0) : Machine.QueryTrash();
                    summary.BytesFreed += Math.Max(0, bytes - bytesLeft);
                    summary.FilesDeleted += Math.Max(0, items - itemsLeft);
                }
                else
                {
                    summary.Warnings.Add(OperatingSystem.IsWindows() ? "Windows could not empty the Recycle Bin." : "Some files in the trash could not be deleted.");
                }
            }
        }

        foreach (var folder in plan.Folders)
            CleanFolder(plan, folder, dryRun, summary, onProgress, ct);
    }

    private static void CleanFolder(PlannedRule plan, PlannedFolder folder, bool dryRun, RuleCleanSummary summary, Action onProgress, CancellationToken ct)
    {
        var cutoff = Cutoff(folder);
        var emptied = new List<string>();
        var stack = new Stack<string>([PathGuard.ToExtended(folder.Root)]);
        int sinceProgress = 0;

        while (stack.TryPop(out var dir))
        {
            // The listing is a moment old by now: never enter a folder that has been swapped for a link.
            if (PathGuard.IsReparsePoint(dir)) continue;

            ListFolder(dir, plan, folder, ct,
                (ref FileSystemEntry file) =>
                {
                    long length = file.Length;
                    if (dryRun || TryDelete(file.ToFullPath(), file.Attributes))
                    {
                        summary.BytesFreed += length;
                        summary.FilesDeleted++;
                    }
                    else
                    {
                        summary.FilesSkippedLocked++;
                    }
                    if (++sinceProgress >= ProgressInterval)
                    {
                        sinceProgress = 0;
                        onProgress();
                    }
                },
                (ref FileSystemEntry sub) =>
                {
                    var path = sub.ToFullPath();
                    stack.Push(path);
                    // Times are read before anything inside is deleted, which would make the folder look recently used.
                    if (IsOldEnough(ref sub, path, cutoff)) emptied.Add(path);
                },
                onProtected: () => summary.FilesSkippedProtected++);
        }

        if (dryRun || !folder.CoversWholeTree) return;

        // Children come after their parents in the list, so walk it backwards.
        for (int i = emptied.Count - 1; i >= 0; i--)
        {
            try
            {
                if (!PathGuard.IsReparsePoint(emptied[i])) Directory.Delete(emptied[i], recursive: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // not empty, or in use
            }
        }
    }

    private static bool TryDelete(string path, FileAttributes attributes)
    {
        bool readOnly = (attributes & FileAttributes.ReadOnly) != 0;
        try
        {
            if (readOnly) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (readOnly)
            {
                try { File.SetAttributes(path, attributes); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            return false;
        }
    }

    private static DateTimeOffset? Cutoff(PlannedFolder folder) =>
        folder.MinAgeMinutes > 0 ? DateTimeOffset.UtcNow.AddMinutes(-folder.MinAgeMinutes) : null;

    /// <summary>
    /// Checks creation as well as modification: an installer that was just unpacked keeps the old modification dates of its files.
    /// </summary>
    private static bool IsOldEnough(ref FileSystemEntry entry, string path, DateTimeOffset? cutoff) =>
        cutoff is null || (OperatingSystem.IsWindows()
            ? entry.LastWriteTimeUtc <= cutoff && entry.CreationTimeUtc <= cutoff
            : LinuxNative.IsOwnFileOrFolder(path, out var lastUsed) && lastUsed <= cutoff);

    private delegate void EntryAction(ref FileSystemEntry entry);

    /// <summary>
    /// Lists one folder in a single pass, without allocating per file, and applies every rule about what may be touched.
    /// Scanning and deleting both go through here, so a preview cannot disagree with a clean.
    /// </summary>
    private static void ListFolder(string dir, PlannedRule plan, PlannedFolder folder, CancellationToken ct, EntryAction onFile, EntryAction onFolder, Action? onProtected)
    {
        ct.ThrowIfCancellationRequested();
        var cutoff = Cutoff(folder);
        if (IsExcludedTree(dir, plan)) return;
        var exclusions = ExclusionsFor(dir, plan);

        var entries = new FileSystemEnumerable<int>(dir, static (ref FileSystemEntry _) => 0, ListOptions)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) =>
            {
                ct.ThrowIfCancellationRequested();
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) return false;
                if (PathGuard.IsProtectedFileOrFolderName(entry.FileName, plan.Rule.ExcludeNames))
                {
                    onProtected?.Invoke();
                    return false;
                }

                // Windows needs no path for a file here, and there can be hundreds of thousands.
                var path = OperatingSystem.IsWindows() && !entry.IsDirectory ? string.Empty : entry.ToFullPath();
                if (!OperatingSystem.IsWindows() && (plan.OpenPaths.Contains(path) || !LinuxNative.IsOwnFileOrFolder(path, out _))) return false;

                if (entry.IsDirectory)
                {
                    if (folder.Recursive && !plan.ForeignRoots.Contains(PathGuard.StripExtendedPrefix(path)) && !IsExcludedTree(path, plan))
                        onFolder(ref entry);
                    return false;
                }

                if (folder.Patterns is not null && !MatchesAny(entry.FileName, folder.Patterns)) return false;
                if (!IsOldEnough(ref entry, path, cutoff)) return false;
                if (exclusions is not null)
                {
                    foreach (var e in exclusions)
                    {
                        if (Matches(entry.FileName, e.Pattern)) return false;
                    }
                }
                onFile(ref entry);
                return false;
            }
        };

        try
        {
            foreach (var _ in entries) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The folder vanished or cannot be read. The rest of the scan goes on.
        }
    }

    /// <summary>Such a folder is not entered and, even when empty, not removed.</summary>
    private static bool IsExcludedTree(string dir, PlannedRule plan) =>
        ExclusionsFor(dir, plan)?.Any(e => e.Recursive && CleaningPlan.ParsePatterns(e.Pattern) is null) == true;

    private static List<PlannedExclusion>? ExclusionsFor(string dir, PlannedRule plan)
    {
        if (plan.Exclusions.Count == 0) return null;
        var path = PathGuard.StripExtendedPrefix(dir);
        return plan.Exclusions.FindAll(e => e.Recursive ? PathGuard.IsSameOrInside(path, e.Folder) : path.Equals(e.Folder, StringComparison.OrdinalIgnoreCase));
    }

    private static bool MatchesAny(ReadOnlySpan<char> name, string[] patterns)
    {
        foreach (var pattern in patterns)
        {
            if (Matches(name, pattern)) return true;
        }
        return false;
    }

    private static bool Matches(ReadOnlySpan<char> name, string pattern) =>
        pattern is "*" or "*.*" || FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true);
}
