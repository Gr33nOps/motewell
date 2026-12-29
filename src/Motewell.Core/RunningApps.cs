using System.Diagnostics;

namespace Motewell.Core;

public static class RunningApps
{
    public static IReadOnlySet<string> Snapshot()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try { names.Add(process.ProcessName); }
                catch { /* exited in the meantime */ }
            }
        }
        return names;
    }

    /// <summary>
    /// The folders directly inside <paramref name="unpacked"/> that running copies of a program loaded their files from.
    /// Null when that cannot be told for every one of them.
    /// </summary>
    public static IReadOnlySet<string>? FoldersInUse(string processName, string unpacked)
    {
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inside = unpacked.TrimEnd('\\') + '\\';
        foreach (var process in Process.GetProcessesByName(processName))
        {
            using (process)
            {
                try
                {
                    var used = process.Modules.Cast<ProcessModule>().Select(m => m.FileName)
                        .Where(f => f.StartsWith(inside, StringComparison.OrdinalIgnoreCase) && f.IndexOf('\\', inside.Length) > 0)
                        .Select(f => f[..f.IndexOf('\\', inside.Length)]).ToList();
                    if (used.Count == 0) return null;
                    folders.UnionWith(used);
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    return null;
                }
            }
        }
        return folders.Count > 0 ? folders : null;
    }

    /// <summary>Display names of the rule's apps that are running.</summary>
    public static List<string> Find(CleaningRule rule, IReadOnlySet<string> running) =>
        rule.Apps.Where(app => app.Value.Any(running.Contains)).Select(app => app.Key).ToList();
}
