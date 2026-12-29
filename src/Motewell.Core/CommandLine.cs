using System.IO;

namespace Motewell.Core;

public enum CliCommand { Help, Scan, DryRun, CleanSafe, FreeMemory }

public sealed record CliOptions(CliCommand Command, string? OutFile)
{
    /// <summary>Returns null with an error for anything unclear: a typo must not open a window or clean something else.</summary>
    public static CliOptions? Parse(IReadOnlyList<string> args, out string? error)
    {
        CliCommand? command = null;
        string? outFile = null;
        error = null;

        for (int i = 0; i < args.Count; i++)
        {
            CliCommand? parsed = args[i].ToLowerInvariant() switch
            {
                "--help" or "-h" or "-?" or "/?" => CliCommand.Help,
                "--scan" => CliCommand.Scan,
                "--dry-run" => CliCommand.DryRun,
                "--clean-safe" => CliCommand.CleanSafe,
                "--free-memory" => CliCommand.FreeMemory,
                _ => null
            };

            if (parsed is not null)
            {
                if (command is not null && command != parsed)
                {
                    error = "Use only one of --scan, --dry-run, --clean-safe and --free-memory.";
                    return null;
                }
                command = parsed;
            }
            else if (args[i].Equals("--out", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    error = "--out needs a file name.";
                    return null;
                }
                outFile = args[++i];
            }
            else
            {
                error = $"Unknown option: {args[i]}";
                return null;
            }
        }

        if (command is null) error = "Nothing to do. Add --scan, --dry-run, --clean-safe or --free-memory.";
        return command is null ? null : new CliOptions(command.Value, outFile);
    }
}

public static class CliRunner
{
    public const int Success = 0, Failure = 1, BadArguments = 2, Cancelled = 3;

    public static readonly string Usage = OperatingSystem.IsWindows() ? """
        Motewell cleans caches and temporary files, and frees memory.

          Motewell.exe                 Open the window
          Motewell.exe --scan          List what can be cleaned
          Motewell.exe --dry-run       Go through a clean without deleting anything
          Motewell.exe --clean-safe    Clean the selected "safe" items without asking
          Motewell.exe --free-memory   Take back memory that idle apps are not using
          Motewell.exe --help          Show this text

          --out <file>                   Write the report to a file instead of the console

        Exit codes: 0 done, 1 failed, 2 wrong arguments, 3 cancelled
        """ : """
        Motewell cleans caches and temporary files.

          motewell                 Open the window
          motewell --scan          List what can be cleaned
          motewell --dry-run       Go through a clean without deleting anything
          motewell --clean-safe    Clean the "safe" items without asking
          motewell --help          Show this text

          --out <file>             Write the report to a file instead of the terminal

        Run it as yourself, not with sudo. It only cleans files that belong to you.

        Exit codes: 0 done, 1 failed, 2 wrong arguments, 3 cancelled
        """;

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter errors, RuleRepository repository, CleaningEngine engine, CancellationToken ct = default)
    {
        var options = CliOptions.Parse(args, out var problem);
        if (options is null)
        {
            errors.WriteLine(problem);
            errors.WriteLine();
            errors.WriteLine(Usage);
            return BadArguments;
        }
        if (options.Command == CliCommand.Help)
        {
            output.WriteLine(Usage);
            return Success;
        }

        try
        {
            if (options.OutFile is null) return await ReportAsync(options.Command, output, errors, repository, engine, ct);

            // Opened first: a bad path must fail before anything is deleted, not after.
            await using var file = new StreamWriter(options.OutFile);
            return await ReportAsync(options.Command, file, errors, repository, engine, ct);
        }
        catch (OperationCanceledException)
        {
            errors.WriteLine("Cancelled.");
            return Cancelled;
        }
        catch (Exception ex)
        {
            errors.WriteLine($"Motewell failed: {ex.Message}");
            return Failure;
        }
    }

    private static async Task<int> ReportAsync(CliCommand command, TextWriter output, TextWriter errors, RuleRepository repository, CleaningEngine engine, CancellationToken ct)
    {
        if (command == CliCommand.FreeMemory && !OperatingSystem.IsWindows())
        {
            var now = Machine.ReadMemory();
            output.WriteLine($"Available: {ByteFormatter.Format(now.AvailableBytes)} of {ByteFormatter.Format(now.TotalBytes)}");
            output.WriteLine("Linux hands out unused memory by itself, so there is nothing for Motewell to free. Nothing was changed.");
            return Success;
        }
        if (OperatingSystem.IsWindows() && command == CliCommand.FreeMemory)
        {
            // The file cache is only cleared from the window, where its cost is explained.
            var memory = await MemoryCleaner.FreeAsync(await MemoryCleaner.MeasureAsync(new SystemMonitor(), ct), clearFileCache: false, ct);
            output.WriteLine(MemoryCleaner.Describe(memory));
            output.WriteLine($"Available: {ByteFormatter.Format(memory.Before.AvailableBytes)} before, {ByteFormatter.Format(memory.After.AvailableBytes)} after, of {ByteFormatter.Format(memory.After.TotalBytes)}");
            return Success;
        }

        var settings = repository.LoadSettings();
        var rules = repository.LoadAllRules(settings);
        foreach (var warning in repository.Warnings) errors.WriteLine($"Warning: {warning}");

        output.WriteLine($"Motewell {typeof(CliRunner).Assembly.GetName().Version?.ToString(3)} {command switch { CliCommand.CleanSafe => "clean", CliCommand.DryRun => "dry run", _ => "scan" }}");
        if (OperatingSystem.IsWindows()) output.WriteLine($"Administrator: {(Machine.IsAdministrator() ? "yes" : "no")}");
        else if (Machine.IsAdministrator()) output.WriteLine("Running as root: only root's own files are cleaned.");
        output.WriteLine();
        foreach (var d in Machine.GetFixedDrives())
            output.WriteLine($"  {d.Name} {ByteFormatter.Format(d.FreeBytes),8} free of {ByteFormatter.Format(d.TotalBytes)}  ({d.Label})");

        var results = await engine.ScanAllAsync(rules, ct: ct);
        output.WriteLine();
        foreach (var r in results.Where(r => r.FileCount > 0).OrderByDescending(r => r.TotalBytes))
        {
            var state = r.Rule.SafetyTier == SafetyTier.Optional ? "optional" : settings.IsSelected(r.Rule) ? "safe" : "safe, off";
            var open = r.RunningApps.Count > 0 ? $"  [open: {string.Join(", ", r.RunningApps)}]" : string.Empty;
            output.WriteLine($"  {ByteFormatter.Format(r.TotalBytes),8} {r.FileCount,8} files  {state,-9}  {r.Rule.Name}{open}");
        }

        foreach (var note in results.SelectMany(r => r.Notes).Where(n => n.StartsWith("Skipped while", StringComparison.Ordinal)).Distinct())
            output.WriteLine($"  {note}");

        long Sum(SafetyTier tier) => results.Where(r => r.Rule.SafetyTier == tier).Sum(r => r.TotalBytes);
        output.WriteLine();
        output.WriteLine($"Safe:     {ByteFormatter.Format(Sum(SafetyTier.Safe))}");
        output.WriteLine($"Optional: {ByteFormatter.Format(Sum(SafetyTier.Optional))}");
        if (command == CliCommand.Scan) return Success;

        // What the user has unticked in the window stays untouched here too.
        var selected = rules.Where(r => r.SafetyTier == SafetyTier.Safe && settings.IsSelected(r));
        bool dryRun = command == CliCommand.DryRun;
        var report = await engine.CleanRulesAsync(selected, dryRun, ct: ct, knownRules: rules);

        output.WriteLine();
        output.WriteLine($"{(dryRun ? "Would free" : "Freed")} {ByteFormatter.Format(report.TotalBytesFreed)} in {report.TotalFilesDeleted} files, " +
            $"skipped {report.TotalFilesSkippedLocked} in use or not permitted, took {report.Duration.TotalSeconds:0.0} s.");
        if (dryRun) output.WriteLine("Nothing was deleted.");

        if (!dryRun)
        {
            settings.RecordClean(report);
            if (!repository.SaveSettings(settings)) errors.WriteLine("Warning: the settings file could not be saved.");
        }
        if (!report.WasCancelled) return Success;
        output.WriteLine("Cancelled before the end.");
        return Cancelled;
    }
}
