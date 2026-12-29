namespace Motewell.Core;

/// <summary>Names and icons of installed apps, from the entries of the app menu.</summary>
public static class LinuxApps
{
    public sealed record Entry(string Name, string Icon);

    private static readonly Lazy<Dictionary<string, Entry>> Known = new(() => Read(DataFolders()));

    private static IEnumerable<string> DataFolders()
    {
        var shared = Environment.GetEnvironmentVariable("XDG_DATA_DIRS") is { Length: > 0 } set ? set : "/usr/local/share:/usr/share";
        var data = LinuxNative.Variable("XDG_DATA_HOME")!;
        return shared.Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Prepend("/var/lib/snapd/desktop").Prepend("/var/lib/flatpak/exports/share").Prepend(data + "/flatpak/exports/share").Prepend(data).Distinct();
    }

    /// <summary>The menu entry a program belongs to, if it has one.</summary>
    public static Entry? Find(string programPath)
    {
        var known = Known.Value;
        return known.GetValueOrDefault(programPath) ?? known.GetValueOrDefault(Path.GetFileName(programPath)) ?? known.GetValueOrDefault(Path.GetDirectoryName(programPath) + "/");
    }

    internal static Dictionary<string, Entry> Read(IEnumerable<string> dataFolders)
    {
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        foreach (var folder in dataFolders.Select(f => f + "/applications").Where(Directory.Exists))
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.desktop", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            {
                try { Add(File.ReadLines(file)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        return entries;

        void Add(IEnumerable<string> lines)
        {
            var values = new Dictionary<string, string>();
            foreach (var line in lines.SkipWhile(l => l != "[Desktop Entry]").Skip(1).TakeWhile(l => !l.StartsWith('[')))
            {
                int equals = line.IndexOf('=');
                if (equals > 0) values.TryAdd(line[..equals].Trim(), line[(equals + 1)..].Trim());
            }
            if (!values.TryGetValue("Name", out var name) || !values.TryGetValue("Exec", out var command) || values.GetValueOrDefault("NoDisplay") == "true") return;
            var entry = new Entry(name, values.GetValueOrDefault("Icon", string.Empty));

            if (values.TryGetValue("StartupWMClass", out var windowClass)) entries.TryAdd(windowClass, entry);
            var program = Program(command);
            // One terminal, shell or container starts many different apps.
            if (program is "" or "flatpak" or "snap" or "sh" or "bash" or "python3" or "java") return;
            entries.TryAdd(Path.GetFileName(program), entry);
            var full = program.StartsWith('/') ? program : "/usr/bin/" + program;
            if (LinuxNative.GetFinalPath(full) is not { } real) return;
            entries.TryAdd(real, entry);
            // /usr/bin/google-chrome leads to a script next to the program itself.
            var home = Path.GetDirectoryName(real) + "/";
            if (home is not ("/usr/bin/" or "/bin/" or "/usr/local/bin/" or "/usr/games/" or "/snap/bin/")) entries.TryAdd(home, entry);
        }
    }

    private static string Program(string command)
    {
        foreach (var word in command.StartsWith('"') ? [command[1..].Split('"')[0]] : command.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (word != "env" && !word.Contains('=')) return word;
        }
        return string.Empty;
    }

    /// <summary>A picture file for an icon name, or null. Only PNG, which every version of Motewell can show.</summary>
    public static string? FindIcon(string icon)
    {
        if (icon.Length == 0) return null;
        if (icon.StartsWith('/')) return icon.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && File.Exists(icon) ? icon : null;
        return DataFolders()
            .SelectMany(f => new[] { "48x48", "64x64", "96x96", "128x128", "256x256", "512x512", "32x32" }.Select(size => $"{f}/icons/hicolor/{size}/apps/{icon}.png").Append($"{f}/pixmaps/{icon}.png"))
            .FirstOrDefault(File.Exists);
    }

    /// <summary>Puts a program into the app menu of this user.</summary>
    public static bool AddToMenu(string program, byte[] icon, out string? error)
    {
        try
        {
            var data = LinuxNative.Variable("XDG_DATA_HOME")!;
            var picture = Directory.CreateDirectory(data + "/icons/hicolor/256x256/apps").FullName + "/motewell.png";
            File.WriteAllBytes(picture, icon);
            var quoted = program.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("`", "\\`").Replace("$", "\\$").Replace("%", "%%");
            File.WriteAllText(Directory.CreateDirectory(data + "/applications").FullName + "/motewell.desktop",
                $"[Desktop Entry]\nType=Application\nName=Motewell\nComment=Cleans storage, calms the CPU and frees RAM\nExec=\"{quoted}\"\nIcon={picture}\nCategories=System;Utility;\nStartupWMClass=motewell\n");
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }
}
