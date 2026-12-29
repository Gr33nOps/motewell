using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Motewell.Core;

public sealed class RuleRepository
{
    private static readonly JsonTypes Json = new(new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    });

    public string AppDataDir { get; }
    public string SettingsPath { get; }
    public string Winapp2Path { get; }

    /// <summary>Optional rules.json next to the program. It replaces the rules compiled into it.</summary>
    public string BuiltInRulesPath { get; }

    /// <summary>Problems found while loading, in words for the user.</summary>
    public List<string> Warnings { get; } = [];

    public RuleRepository(string? builtInRulesPath = null, string? appDataDir = null)
    {
        AppDataDir = appDataDir ?? (OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Motewell")
            : Path.Combine(LinuxNative.Variable("XDG_CONFIG_HOME")!, "motewell"));
        SettingsPath = Path.Combine(AppDataDir, "settings.json");
        Winapp2Path = Path.Combine(AppDataDir, "Winapp2.ini");
        BuiltInRulesPath = builtInRulesPath ?? Path.Combine(AppContext.BaseDirectory, "rules.json");
    }

    public UserSettings LoadSettings()
    {
        if (!File.Exists(SettingsPath)) return new UserSettings();
        try
        {
            var settings = JsonSerializer.Deserialize(File.ReadAllText(SettingsPath), Json.UserSettings) ?? new UserSettings();
            settings.RuleSelections ??= [];
            (settings.Look ??= new()).Repair();
            settings.CustomRules = Repair(settings.CustomRules);
            return settings;
        }
        catch (JsonException)
        {
            // Keep the damaged file: it may hold custom folders, and the next save would overwrite it.
            var backup = Path.Combine(AppDataDir, $"settings.damaged-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            try { File.Copy(SettingsPath, backup, overwrite: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Warnings.Add($"Settings could not be read, so defaults are used. The old file was kept as {backup}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Warnings.Add($"Settings could not be opened: {ex.Message}");
        }
        return new UserSettings();
    }

    public bool SaveSettings(UserSettings settings)
    {
        try
        {
            Directory.CreateDirectory(AppDataDir);
            // Write beside, then swap: a crash or a full disk cannot leave half a file.
            var temporary = SettingsPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, Json.UserSettings));
            File.Move(temporary, SettingsPath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public List<CleaningRule> LoadAllRules(UserSettings settings)
    {
        var rules = LoadBuiltInRules();
        foreach (var custom in settings.CustomRules)
        {
            custom.Source = "Custom";
            rules.Add(custom);
        }

        if (OperatingSystem.IsWindows() && settings.Winapp2Enabled && File.Exists(Winapp2Path))
        {
            try
            {
                rules.AddRange(Winapp2Importer.ParseFile(Winapp2Path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Warnings.Add($"Winapp2.ini could not be read: {ex.Message}");
            }
        }
        return rules.DistinctBy(r => r.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private List<CleaningRule> LoadBuiltInRules()
    {
        if (File.Exists(BuiltInRulesPath))
        {
            try
            {
                var rules = Repair(JsonSerializer.Deserialize(File.ReadAllText(BuiltInRulesPath), Json.ListCleaningRule));
                if (rules.Count > 0) return rules;
                Warnings.Add("rules.json has no usable rules. The built-in rules are used instead.");
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                Warnings.Add($"rules.json could not be read, so the built-in rules are used instead. {ex.Message}");
            }
        }

        using var stream = typeof(RuleRepository).Assembly.GetManifestResourceStream(OperatingSystem.IsWindows() ? "Motewell.rules.json" : "Motewell.rules.linux.json")
            ?? throw new InvalidOperationException("The built-in rules are missing from this build.");
        return Repair(JsonSerializer.Deserialize(stream, Json.ListCleaningRule));
    }

    /// <summary>JSON can put null where the model promises a value. Drops unusable rules and fills the gaps in the rest.</summary>
    private static List<CleaningRule> Repair(List<CleaningRule>? rules)
    {
        var usable = (rules ?? []).Where(r => r is not null && !string.IsNullOrWhiteSpace(r.Id) && r.Targets is not null).ToList();
        foreach (var r in usable)
        {
            r.Name = string.IsNullOrWhiteSpace(r.Name) ? r.Id : r.Name;
            r.Category ??= "General";
            r.Description ??= string.Empty;
            r.ProtectedNote ??= string.Empty;
            r.Targets.RemoveAll(t => t is null || t.Path is null);
            r.ExcludeNames ??= [];
            r.Exclusions ??= [];
            r.Apps ??= [];
        }
        return usable;
    }

    public bool ImportWinapp2File(string sourceIniPath, out int importedCount, out string? error)
    {
        importedCount = 0;
        try
        {
            if (!File.Exists(sourceIniPath))
            {
                error = "The file does not exist.";
                return false;
            }
            // Check first, so a wrong choice does not replace a working file.
            if (!Winapp2Importer.LooksLikeWinapp2(sourceIniPath))
            {
                error = "This file has no Winapp2 cleaning entries.";
                return false;
            }

            Directory.CreateDirectory(AppDataDir);
            if (!Path.GetFullPath(sourceIniPath).Equals(Path.GetFullPath(Winapp2Path), StringComparison.OrdinalIgnoreCase))
                File.Copy(sourceIniPath, Winapp2Path, overwrite: true);
            importedCount = Winapp2Importer.ParseFile(Winapp2Path).Count;
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Forgets the imported community rules and their selections.</summary>
    public void RemoveWinapp2(UserSettings settings)
    {
        settings.Winapp2Enabled = false;
        foreach (var id in settings.RuleSelections.Keys.Where(k => k.StartsWith("winapp2_", StringComparison.OrdinalIgnoreCase)).ToList())
            settings.RuleSelections.Remove(id);
        try { File.Delete(Winapp2Path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        SaveSettings(settings);
    }
}

/// <summary>Reading and writing written out at compile time, because the native build cannot do it at run time.</summary>
[JsonSerializable(typeof(UserSettings))]
[JsonSerializable(typeof(List<CleaningRule>))]
internal sealed partial class JsonTypes : JsonSerializerContext;
