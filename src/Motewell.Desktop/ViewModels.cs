using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia.Media;
using Motewell.Core;

namespace Motewell;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class DriveVm(DriveSpaceInfo drive)
{
    public string Name { get; } = drive.Name;
    public string FreeText { get; } = $"{ByteFormatter.Format(drive.FreeBytes)} free";
    public string ToolTip { get; } = $"{drive.Label} {drive.Name}, {ByteFormatter.Format(drive.FreeBytes)} free of {ByteFormatter.Format(drive.TotalBytes)}";
    public double UsedPercent { get; } = drive.UsedPercent;
    public bool IsCritical { get; } = drive.IsCritical;
    public bool IsWarning { get; } = drive.IsWarning;
}

/// <summary>An app on the CPU or RAM page.</summary>
public sealed class AppRowVm(AppUsage app, bool isCpu) : Observable
{
    private bool _isClosing;
    private bool _stayedOpen;

    public AppUsage App { get; private set; } = app;
    public double Share { get; private set; }
    public bool IsSlowed { get; private set; }

    public void Update(AppUsage app, double largest, bool isSlowed)
    {
        App = app;
        Share = largest > 0 ? 100.0 * Amount / largest : 0;
        IsSlowed = isSlowed;
        Raise(string.Empty);
    }

    public bool IsClosing
    {
        get => _isClosing;
        set { _isClosing = value; Raise(string.Empty); }
    }

    /// <summary>It was asked to close and did not, so the next step is to end it.</summary>
    public bool StayedOpen
    {
        get => _stayedOpen;
        set { _stayedOpen = value; Raise(string.Empty); }
    }

    public double Amount => isCpu ? App.CpuPercent : App.MemoryBytes;
    public string AmountText => !isCpu ? ByteFormatter.Format(App.MemoryBytes) : App.CpuPercent < 0.05 ? "0%" : $"{App.CpuPercent.ToString(App.CpuPercent < 10 ? "0.0" : "0", CultureInfo.CurrentCulture)}%";
    public string Name => App.Name;
    public IImage? Icon => App.IsWindows ? null : AppIcons.Get(App.Id); // already read by PerformanceModel
    public bool HasIcon => Icon is not null;
    public bool IsWindows => App.IsWindows;
    public bool ShowsLetter => !IsWindows && !HasIcon;
    public string Initial => Name.Length > 0 ? Name[..1].ToUpper(CultureInfo.CurrentCulture) : "?";
    public bool IsCpu => isCpu;
    public bool CanClose => !_isClosing;
    /// <summary>Linux has no way to ask an app to close its windows that works everywhere.</summary>
    public bool MustEnd => !OperatingSystem.IsWindows() || !App.HasWindow || _stayedOpen;
    public string CloseLabel => $"{(MustEnd ? "End" : "Close")} {Name}";
    public string SpeedAction => IsSlowed ? "Slowed" : "Slow down";
    public string SpeedLabel => IsSlowed ? $"Return {Name} to normal speed" : $"Slow down {Name}";

    public string ToolTip => App.IsWindows ? $"{(OperatingSystem.IsWindows() ? "Windows itself" : "The system and the desktop")}. Motewell leaves it alone."
        : _stayedOpen ? $"{Name} is still open. It may be asking to save."
        : $"{Name}{(App.HasWindow || !OperatingSystem.IsWindows() ? "" : ", in the background")}";
}

public sealed class LocationVm(string target, string path, string sizeText)
{
    public string Target { get; } = target;
    public string Path { get; } = path;
    public string SizeText { get; } = sizeText;
    public string OpenLabel => $"Open {Path}";
}

/// <summary>A heading in the list. Its checkbox acts on the rows shown below it, not on rows hidden by the filter.</summary>
public sealed class CategoryVm(string name, IReadOnlyList<RuleRowVm> rows, Action<IReadOnlyList<RuleRowVm>, bool> select) : Observable
{
    public string Name { get; } = name;
    public IReadOnlyList<RuleRowVm> Rows { get; } = rows;
    public string SizeText { get; } = ByteFormatter.Format(rows.Sum(r => r.TotalBytes));

    public bool? IsChecked
    {
        get
        {
            int selected = Rows.Count(r => r.IsSelected);
            return selected == 0 ? false : selected == Rows.Count ? true : null;
        }
        // From the mixed state a CheckBox proposes "off"; completing the selection is the less surprising step.
        set => select(Rows, IsChecked != true);
    }

    public void Refresh() => Raise(nameof(IsChecked));
}

public sealed class RuleRowVm : Observable
{
    private const int MaxLocations = 40;
    private readonly bool _isAdmin;
    private readonly Action _selectionChanged;
    private bool _isSelected;
    private bool _isExpanded;
    private IReadOnlyList<string> _runningApps;

    public RuleRowVm(RuleScanResult scan, bool isSelected, bool isAdmin, Action selectionChanged)
    {
        Rule = scan.Rule;
        TotalBytes = scan.TotalBytes;
        FileCount = scan.FileCount;
        _runningApps = scan.RunningApps;
        _isSelected = isSelected;
        _isAdmin = isAdmin;
        _selectionChanged = selectionChanged;

        var locations = scan.Locations.Take(MaxLocations).Select(l => new LocationVm(l.Path, Shorten(l.Path), ByteFormatter.Format(l.Bytes))).ToList();
        if (Rule.Targets.Any(t => t.Kind == TargetKind.RecycleBin))
            locations.Add(new LocationVm(OperatingSystem.IsWindows() ? "shell:RecycleBinFolder" : "trash:///", OperatingSystem.IsWindows() ? "Recycle Bin" : "Trash", ByteFormatter.Format(scan.TotalBytes)));
        Locations = locations;
        Sizes = scan.Locations.ConvertAll(l => (l.Path, l.Bytes));

        var notes = scan.Notes.ToList();
        if (scan.Locations.Count > MaxLocations) notes.Add($"and {scan.Locations.Count - MaxLocations} more folders");
        NotesText = string.Join(Environment.NewLine, notes);
    }

    private static readonly string ProfilePrefix = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + Path.DirectorySeparatorChar;

    /// <summary>Leaves off the user's own profile, so the part that tells folders apart stays readable.</summary>
    private static string Shorten(string path) => path.StartsWith(ProfilePrefix, StringComparison.OrdinalIgnoreCase) ? path[ProfilePrefix.Length..] : path;

    public CleaningRule Rule { get; }
    public long TotalBytes { get; }
    public int FileCount { get; }
    public IReadOnlyList<LocationVm> Locations { get; }
    public string NotesText { get; }
    public bool HasNotes => NotesText.Length > 0;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            SetSelected(value);
            _selectionChanged();
        }
    }

    /// <summary>Changes the checkbox without announcing it, for bulk changes that announce themselves once.</summary>
    public void SetSelected(bool value)
    {
        _isSelected = value;
        Raise(nameof(IsSelected));
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set { _isExpanded = value; Raise(); }
    }

    public string Name => Rule.Name;
    public string Description => Rule.Description;
    public string ToolTip => $"{Description}{(Rule.ProtectedNote.Length > 0 ? "\n" + Rule.ProtectedNote : "")}";
    public IEnumerable<(string Path, long Bytes)> Sizes { get; }
    public string DetailsLabel => $"Folders of {Name}";
    public string SizeText => ByteFormatter.Format(TotalBytes);
    public bool IsCustom => Rule.Source == "Custom";
    public bool HasHint => Hint.Length > 0;

    public string Hint
    {
        get
        {
            var hints = new List<string>();
            if (_runningApps.Count == 1) hints.Add($"{_runningApps[0]} is open. Close it to clean all of it.");
            else if (_runningApps.Count > 1) hints.Add($"{string.Join(", ", _runningApps)} are open. Close them to clean all of it.");
            if (Rule.RequiresAdmin && !_isAdmin) hints.Add("Run as administrator to clean this.");
            return string.Join(" ", hints);
        }
    }

    public void UpdateRunning(IReadOnlySet<string> processes)
    {
        var now = RunningApps.Find(Rule, processes);
        if (now.SequenceEqual(_runningApps)) return;
        _runningApps = now;
        Raise(nameof(Hint));
        Raise(nameof(HasHint));
    }

    public bool Matches(string search) =>
        search.Length == 0
        || Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
        || Description.Contains(search, StringComparison.CurrentCultureIgnoreCase)
        || Rule.Category.Contains(search, StringComparison.CurrentCultureIgnoreCase)
        || Locations.Any(l => l.Target.Contains(search, StringComparison.CurrentCultureIgnoreCase));
}
