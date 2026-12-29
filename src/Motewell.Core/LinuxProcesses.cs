using System.Globalization;
using System.Runtime.InteropServices;

namespace Motewell.Core;

/// <summary>Reads and adjusts running programs on Linux.</summary>
internal static partial class LinuxProcesses
{
    [LibraryImport("libc", EntryPoint = "kill")]
    private static partial int Kill(int process, int signal);

    [LibraryImport("libc", EntryPoint = "sched_getaffinity")]
    private static partial int GetAffinity(int thread, nint size, Span<byte> cores);

    [LibraryImport("libc", EntryPoint = "sched_setaffinity")]
    private static partial int SetAffinity(int thread, nint size, ReadOnlySpan<byte> cores);

    public static (long Busy, long Total) ReadCpuTimes()
    {
        try { return ParseCpuTimes(File.ReadLines("/proc/stat").First()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return default; }
    }

    internal static (long Busy, long Total) ParseCpuTimes(string line)
    {
        // cpu user nice system idle iowait irq softirq steal ...; the rest is already part of user and nice.
        var times = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Take(8).Select(t => long.Parse(t, CultureInfo.InvariantCulture)).ToArray();
        long total = times.Sum();
        return (total - times[3] - times[4], total);
    }

    /// <summary>Running processes. The user takes the place of the Windows session: what is not ours is part of the system.</summary>
    public static List<ProcessSample> ReadProcesses()
    {
        var processes = new List<ProcessSample>();
        foreach (var folder in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(folder), NumberStyles.None, CultureInfo.InvariantCulture, out int id)) continue;
            try
            {
                if (ParseStat(id, File.ReadAllText(folder + "/stat")) is not { } sample) continue;
                var pages = File.ReadAllText(folder + "/statm").Split(' ');
                long own = long.Parse(pages[1], CultureInfo.InvariantCulture) - long.Parse(pages[2], CultureInfo.InvariantCulture);
                var user = File.ReadLines(folder + "/status").First(l => l.StartsWith("Uid:", StringComparison.Ordinal)).Split('\t')[1];
                processes.Add(sample with { PrivateWorkingSet = Math.Max(0, own) * Environment.SystemPageSize, SessionId = int.Parse(user, CultureInfo.InvariantCulture) });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { /* it just ended */ }
        }
        return processes;
    }

    internal static ProcessSample? ParseStat(int id, string stat)
    {
        // "12 (any (name) here) S 1 ...": the name may contain spaces and brackets.
        int open = stat.IndexOf('('), close = stat.LastIndexOf(')');
        if (open < 0 || close < open) return null;
        var rest = stat[(close + 2)..].Split(' ');
        if (rest[0] is "Z" or "X") return null; // ended, only its parent has not noticed yet
        long Number(int field) => long.Parse(rest[field - 3], CultureInfo.InvariantCulture);
        return new ProcessSample(new ProcessKey(id, Number(22)), stat[(open + 1)..close], 0, 0, Number(14) + Number(15), (int)Number(4));
    }

    // ---- Which program a process belongs to

    /// <summary>The program's file, or null for anything that is part of the system or the desktop.</summary>
    public static string? GetAppPath(ProcessSample process, IReadOnlyDictionary<int, ProcessSample> all, IReadOnlySet<int> ancestors)
    {
        if (ancestors.Contains(process.Key.Id)) return null; // the terminal or desktop Motewell itself was started from
        var path = GetPath(process.Key.Id);
        // Browsers hide what their page processes run. They have the name of the process that started them.
        for (var current = process; path is null && all.TryGetValue(current.ParentId, out var parent) && parent.Name == process.Name && parent.SessionId == process.SessionId; current = parent)
            path = GetPath(parent.Key.Id);
        return path is null || IsSystemProgram(path) || IsSessionService(process.Key.Id) ? null : path;
    }

    private static string? GetPath(int id)
    {
        try
        {
            var path = new FileInfo($"/proc/{id}/exe").LinkTarget;
            const string replaced = " (deleted)"; // updated while running
            return path?.EndsWith(replaced, StringComparison.Ordinal) == true ? path[..^replaced.Length] : path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static bool IsSessionService(int id)
    {
        try { return File.ReadAllText($"/proc/{id}/cgroup") is var group && (group.Contains("/session.slice/", StringComparison.Ordinal) || group.Contains("/init.scope", StringComparison.Ordinal)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Ending one of these would end the whole session, or the sound, or the network.</summary>
    internal static bool IsSystemProgram(string path)
    {
        if (SystemFolders.Any(f => path.StartsWith(f, StringComparison.Ordinal))) return true;
        var name = Path.GetFileName(path);
        return SystemPrograms.Contains(name) || SystemPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));
    }

    private static readonly string[] SystemFolders = ["/usr/lib/systemd/", "/lib/systemd/", "/usr/libexec/", "/usr/sbin/", "/sbin/", "/usr/lib/polkit", "/usr/lib/gvfs", "/usr/lib/xorg/"];

    private static readonly string[] SystemPrefixes =
    [
        "gnome-shell", "gnome-session", "gnome-keyring", "gsd-", "plasma", "kwin", "startplasma", "ksmserver", "kded", "kactivitymanager", "kglobalaccel", "org_kde_", "xdg-", "xfce4-", "xfwm", "xfdesktop", "xfsettingsd", "xfconfd", "cinnamon", "nemo-desktop",
        "mate-", "lxqt-", "lxsession", "lxpanel", "budgie", "cosmic-", "dbus", "pipewire", "at-spi", "ibus", "fcitx", "polkit", "gvfs", "systemd", "Xorg", "Xwayland", "Xvfb", "Xvnc", "Xtigervnc", "snapd", "flatpak"
    ];

    private static readonly HashSet<string> SystemPrograms = new(StringComparer.OrdinalIgnoreCase)
    {
        "X", "marco", "muffin", "mutter", "openbox", "i3", "i3bar", "sway", "swaybar", "swaybg", "swayidle", "hyprland", "labwc", "wayfire", "river", "niri", "bspwm", "awesome", "qtile", "dwm", "fluxbox", "icewm", "enlightenment", "gala",
        "wireplumber", "pulseaudio", "ssh-agent", "sshd", "gpg-agent", "login", "sudo", "su", "bwrap", "nm-applet", "blueman-applet", "picom", "compton", "waybar", "polybar", "dunst", "mako", "swaync", "evolution-alarm-notify",
        "sh", "bash", "dash", "zsh", "fish", "nu", "tmux", "screen"
    };

    /// <summary>The processes Motewell was started by, up to the first one of the system.</summary>
    public static HashSet<int> Ancestors(int id, IReadOnlyDictionary<int, ProcessSample> all)
    {
        var ancestors = new HashSet<int>();
        while (all.TryGetValue(id, out var process) && process.ParentId > 0 && ancestors.Add(process.ParentId)) id = process.ParentId;
        return ancestors;
    }

    // ---- Changing

    private static bool IsStill(ProcessKey key)
    {
        try { return ParseStat(key.Id, File.ReadAllText($"/proc/{key.Id}/stat"))?.Key == key; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Asks the processes to end, and makes those end that have not after a few seconds.</summary>
    public static bool End(IReadOnlyList<ProcessKey> processes)
    {
        const int askToEnd = 15, end = 9;
        bool any = false;
        foreach (var signal in new[] { askToEnd, end })
        {
            foreach (var process in processes.Where(p => p.Id > 1 && IsStill(p))) any |= Kill(process.Id, signal) == 0;
            for (int i = 0; i < 30 && processes.Any(IsStill); i++) Thread.Sleep(100);
        }
        return any && !processes.Any(IsStill);
    }

    private const int MaskBytes = 128;

    private static byte[]? CoresOf(int thread)
    {
        var cores = new byte[MaskBytes];
        return GetAffinity(thread, MaskBytes, cores) == 0 ? cores : null;
    }

    /// <summary>
    /// The last quarter of the given cores, at least one. Lowering the priority would be the obvious way to slow an app
    /// down, but Linux does not let ordinary users raise it again, so it could not be undone.
    /// </summary>
    internal static byte[]? Quarter(byte[] cores)
    {
        int count = cores.Sum(b => int.PopCount(b)), wanted = Math.Max(1, count / 4);
        if (count < 2) return null;
        var few = new byte[cores.Length];
        for (int core = cores.Length * 8 - 1; core >= 0 && wanted > 0; core--)
        {
            if ((cores[core / 8] & (1 << core % 8)) == 0) continue;
            few[core / 8] |= (byte)(1 << core % 8);
            wanted--;
        }
        return few;
    }

    /// <summary>Returns the cores it could use before, or null when nothing was changed.</summary>
    public static byte[]? Slow(ProcessKey process) =>
        IsStill(process) && CoresOf(process.Id) is { } before && Quarter(before) is { } few && Move(process.Id, before, few) ? before : null;

    public static void Restore(ProcessKey process, byte[] before)
    {
        if (IsStill(process) && Quarter(before) is { } few) Move(process.Id, few, before);
    }

    /// <summary>For a process started by a slowed one, which inherits its cores.</summary>
    public static void RestoreInherited(ProcessKey process)
    {
        if (CoresOf(0) is { } all) Restore(process, all);
    }

    private static bool Move(int process, byte[] from, byte[] to)
    {
        bool moved = false;
        // Twice, for threads started in between. One that chose its cores itself keeps them.
        for (int i = 0; i < 2; i++)
        {
            try
            {
                foreach (var folder in Directory.EnumerateDirectories($"/proc/{process}/task"))
                {
                    int thread = int.Parse(Path.GetFileName(folder), CultureInfo.InvariantCulture);
                    if (CoresOf(thread) is { } now && now.AsSpan().SequenceEqual(from)) moved |= SetAffinity(thread, MaskBytes, to) == 0;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { break; }
        }
        return moved;
    }
}
