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

    /// <summary>Display names of the rule's apps that are running.</summary>
    public static List<string> Find(CleaningRule rule, IReadOnlySet<string> running) =>
        rule.Apps.Where(app => app.Value.Any(running.Contains)).Select(app => app.Key).ToList();
}
