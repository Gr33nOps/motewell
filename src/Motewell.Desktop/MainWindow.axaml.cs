using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Motewell.Core;

namespace Motewell;

public partial class MainWindow : ChromeWindow
{
    private const int MaxDrives = 6;
    private static readonly TimeSpan ShortestSweep = TimeSpan.FromSeconds(1.1);

    private readonly RuleRepository _repo;
    private const string Checking = "Checking";
    private readonly CleaningEngine _engine;
    private readonly PerformanceModel _performance = new();
    private readonly bool _isAdmin = Machine.IsAdministrator();
    private readonly DispatcherTimer _saveTimer;
    private readonly DispatcherTimer _readTimer;
    private readonly DispatcherTimer _toastTimer;
    private readonly UserSettings _settings;
    private List<CleaningRule> _rules = [];
    private List<RuleRowVm> _rows = [];
    private List<CategoryVm> _categories = [];
    private List<DriveSpaceInfo> _drives = [];
    private List<string> _calmed = [];
    private CancellationTokenSource? _work;
    private Control _page;
    private bool _isCleaning;
    private bool _isFreeing;
    private bool _isShown;

    public MainWindow() : this(new RuleRepository(), new CleaningEngine()) { }

    internal MainWindow(RuleRepository repo, CleaningEngine engine)
    {
        (_repo, _engine) = (repo, engine);
        // Before anything is drawn, so the window does not open in one look and jump to another.
        _settings = _repo.LoadSettings();
        Skin.Use(_settings.Look);
        InitializeComponent();
        foreach (var button in new[] { CleanButton, PageCleanButton, EaseButton, CpuPage.Action, FreeButton, RamPage.Action }) SetAction(button, Checking, false, false, busy: true);
        ApplyLook();
        LookPage.Changed += () =>
        {
            Skin.Use(_settings.Look);
            ApplyLook();
            _saveTimer!.Stop();
            _saveTimer.Start();
        };
        _page = HomePage;

        // Ticking ten boxes should write the settings once.
        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _saveTimer.Tick += (_, _) => SaveNow();
        _readTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _readTimer.Tick += async (_, _) =>
        {
            if (WindowState != WindowState.Minimized) await _performance.RefreshAsync();
        };
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _toastTimer.Tick += (_, _) => HideStatus();
        _performance.Updated += ShowPerformance;

        // Windows' own things. Linux gives memory back by itself, and windows run by root are a bad idea there.
        ImportItem.IsVisible = FreeMemoryItem.IsVisible = ElevateItem.IsVisible = OperatingSystem.IsWindows();
        if (!OperatingSystem.IsWindows())
        {
            ShortcutItem.Header = "Add to app menu";
            ToolTip.SetTip(FreeButton, "Linux frees unused RAM by itself. End apps to free more.");
        }
        OnToggled(FreeMemoryItem, FreeMemory_Changed);
        OnToggled(ShowEmptyItem, Refilter);
        ElevateItem.Header = _isAdmin ? "Running as administrator" : "Run as administrator";
        ElevateItem.IsEnabled = !_isAdmin;

        Activated += Window_Activated;
        Loaded += async (_, _) =>
        {
            if (_isShown) return;
            _isShown = true;
            FreeMemoryItem.IsChecked = _settings.FreeMemoryWithClean;
            foreach (var (page, isCpu) in new[] { (CpuPage, true), (RamPage, false) })
            {
                page.Use(_performance, _settings, isCpu, _isAdmin);
                page.Status += message => ShowStatus(message);
                page.SettingsChanged += SelectionChanged;
            }
            CpuPage.Acted += Ease;
            RamPage.Acted += Free;
            ShowDrives();
            ShowLifetime();
            CpuVessel.IsMeasuring = RamVessel.IsMeasuring = true;
            await Task.WhenAll(ScanAsync(), StartReadingAsync());
        };
    }

    private double _scale;

    /// <summary>The parts of the look that belong to the window itself. Colours and shapes reach it through the resources.</summary>
    private void ApplyLook()
    {
        var look = _settings.Look;
        Topmost = look.AlwaysOnTop;
        if (_scale != look.Scale)
        {
            double width = _scale > 0 ? ClientSize.Width / _scale : 392, height = _scale > 0 ? ClientSize.Height / _scale : 548;
            _scale = look.Scale;
            var screen = (_isShown ? Screens.ScreenFromWindow(this) : null) ?? Screens.Primary;
            var most = screen is null ? new Size(double.PositiveInfinity, double.PositiveInfinity) : screen.WorkingArea.Size.ToSize(screen.Scaling);
            var least = new Size(Math.Min(360 * _scale, most.Width), Math.Min(420 * _scale, most.Height));
            // The new limit must neither stop the window from shrinking nor push it before it grows.
            (MinWidth, MinHeight) = (Math.Min(MinWidth, least.Width), Math.Min(MinHeight, least.Height));
            if (WindowState == WindowState.Normal) SetSize(Math.Min(width * _scale, most.Width), Math.Min(height * _scale, most.Height));
            (MinWidth, MinHeight) = (least.Width, least.Height);
        }

        var columns = new Dictionary<string, Control> { ["Storage"] = StorageColumn, ["CPU"] = CpuColumn, ["RAM"] = RamColumn };
        var order = look.Gauges.Concat(Look.AllGauges.Except(look.Gauges)).Select(name => columns[name]).ToList();
        if (!Columns.Children.SequenceEqual(order))
        {
            Columns.Children.Clear();
            foreach (var column in order) Columns.Children.Add(column);
        }
        foreach (var (name, column) in columns) column.IsVisible = look.Gauges.Contains(name);
    }

    private async Task StartReadingAsync()
    {
        await _performance.RefreshAsync();
        await Task.Delay(700);
        await _performance.RefreshAsync();
        _readTimer.Start();
    }

    // ---- CPU and RAM

    private void ShowPerformance()
    {
        if (_performance.Snapshot is not { } snapshot) return;
        var memory = snapshot.Memory;
        RamNumber.Text = $"{memory.UsedPercent:0}%";
        RamVessel.Show([new Level(memory.UsedPercent / 100, Part(_performance.IdleBytes, memory.TotalBytes), "", Level.Of(memory.UsedPercent))]);
        if (_performance.IsReady)
        {
            CpuNumber.Text = $"{snapshot.CpuPercent:0}%";
            CpuVessel.Show([new Level(snapshot.CpuPercent / 100, _performance.BusyBackgroundPercent / 100, "", Level.Of(snapshot.CpuPercent))]);
        }
        CpuVessel.IsMeasuring = RamVessel.IsMeasuring = !_performance.IsReady;
        SetAccessibleName(CpuTile, $"CPU, {CpuNumber.Text} used");
        SetAccessibleName(RamTile, $"RAM, {RamNumber.Text} used");
        ToolTip.SetTip(RamTile, $"{ByteFormatter.Format(memory.UsedBytes)} of {ByteFormatter.Format(memory.TotalBytes)}");

        bool ready = _performance.IsReady;
        var free = _isFreeing ? "Freeing" : !ready ? Checking : _performance.IdleBytes > 0 ? $"Free {ByteFormatter.Format(_performance.IdleBytes)}" : "Free";
        if (OperatingSystem.IsWindows()) SetAction(FreeButton, free, ready && !_isFreeing, ready && _performance.IdleBytes > 0, busy: !ready || _isFreeing);
        else SetAction(FreeButton, "Apps", true, false);
        SetAction(RamPage.Action, free, ready && !_isFreeing, ready && _performance.IdleBytes > 0, busy: !ready || _isFreeing);
        foreach (var button in new[] { EaseButton, CpuPage.Action }) SetAction(button, ready ? "Calm" : Checking, ready, ready && _performance.BusyBackgroundPercent > 0, busy: !ready);
    }

    private static double Part(long part, long whole) => whole > 0 ? (double)part / whole : 0;

    /// <summary>A button is coloured only while pressing it would achieve something.</summary>
    /// <param name="busy">What the button needs is still being worked out, or it is at work.</param>
    private static void SetAction(Button button, string text, bool enabled, bool worthwhile, bool busy = false)
    {
        button.Classes.Set("busy", busy);
        button.Content = text;
        button.IsEnabled = enabled;
        button.Classes.Set("primary", worthwhile && !busy);
    }

    private static void SetAccessibleName(Control element, string name) => AutomationProperties.SetName(element, name);

    private async void Ease()
    {
        if (_performance.Snapshot is not { } snapshot || CpuVessel.IsSweeping) return;
        if (!snapshot.KnowsFront)
        {
            // Slowing down the app that is being used would be worse than doing nothing, so the user picks.
            GoTo(CpuPage, "CPU");
            ShowStatus("Choose what to slow down");
            return;
        }
        var heavy = _performance.Priorities.SelectHeavy(snapshot.Apps);
        var calmed = heavy.Where(_performance.Priorities.Lower).ToList();
        if (calmed.Count == 0)
        {
            ShowStatus(heavy.Count > 0 ? App.NotAllowed(heavy[0].Name) : "CPU is already calm");
            return;
        }
        CpuVessel.IsSweeping = true;
        await Task.Delay(ShortestSweep);
        CpuVessel.IsSweeping = false;
        _calmed = calmed.ConvertAll(a => a.Id);
        ShowStatus($"{(calmed.Count == 1 ? calmed[0].Name : $"{calmed.Count} apps")} slowed down", canUndo: true);
        await _performance.RefreshAsync();
    }

    private void Undo_Click(object? sender, RoutedEventArgs e)
    {
        var apps = _performance.Snapshot?.Apps ?? [];
        foreach (var id in _calmed) _performance.Priorities.Restore(id, apps.FirstOrDefault(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase)));
        _calmed = [];
        ShowStatus("Back to normal speed");
        CpuPage.Refresh();
    }

    private async void Free()
    {
        if (!OperatingSystem.IsWindows())
        {
            GoTo(RamPage, "RAM");
            return;
        }
        if (_isFreeing || _performance.Snapshot is not { } snapshot) return;
        await FreeAsync(snapshot, CancellationToken.None);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private async Task FreeAsync(SystemSnapshot snapshot, CancellationToken ct)
    {
        _isFreeing = RamVessel.IsSweeping = true;
        ShowPerformance();
        try
        {
            var report = await MemoryCleaner.FreeAsync(snapshot, _isAdmin && _settings.ClearFileCache, ct);
            Log(MemoryCleaner.Describe(report));
            ShowStatus(MemoryCleaner.DescribeShort(report), log: false);
        }
        catch (OperationCanceledException)
        {
            // Stopping leaves everything as it is.
        }
        finally
        {
            _isFreeing = RamVessel.IsSweeping = false;
        }
        await _performance.RefreshAsync();
    }

    // ---- Storage

    private async Task ScanAsync()
    {
        if (_work is not null) return;
        using var work = Begin();
        try
        {
            _rules = await Task.Run(() => _repo.LoadAllRules(_settings), work.Token);
            var results = await _engine.ScanAllAsync(_rules, null, work.Token);
            var expanded = _rows.Where(r => r.IsExpanded).Select(r => r.Rule.Id).ToHashSet();
            _rows = results.ConvertAll(r => new RuleRowVm(r, _settings.IsSelected(r.Rule), _isAdmin, SelectionChanged) { IsExpanded = expanded.Contains(r.Rule.Id) });
            foreach (var warning in _repo.Warnings) ShowStatus(warning);
            _repo.Warnings.Clear();
            Log($"Scan found {ByteFormatter.Format(_rows.Sum(r => r.TotalBytes))} in {_rows.Count(r => r.FileCount > 0)} items.");
        }
        catch (OperationCanceledException)
        {
            ShowStatus("Scan stopped");
        }
        catch (Exception ex)
        {
            Log(ex.ToString());
            ShowStatus($"Scan failed: {ex.Message}");
        }
        End();
        ShowDrives();
        ShowRows();
    }

    private async Task CleanAsync(bool dryRun)
    {
        if (_work is not null) return;
        // Only what the user saw a size for, so nothing appears in a clean that was not on screen.
        var selected = _rows.Where(r => r.IsSelected && r.FileCount > 0).ToList();
        if (selected.Count == 0)
        {
            ShowStatus(_rows.Any(r => r.FileCount > 0) ? "Nothing selected" : "Storage is already clean");
            return;
        }

        var optional = selected.Where(r => r.Rule.SafetyTier == SafetyTier.Optional).ToList();
        if (!dryRun && optional.Count > 0 && !await AskAsync(
                "Clean these too?",
                string.Join("\n", optional.Select(r => $"{r.Name}, {r.SizeText}")) + "\n\nThis cannot be undone.",
                "Clean"))
            return;

        using var work = Begin(cleaning: true);
        long total = selected.Sum(r => r.TotalBytes);
        var started = DateTime.UtcNow;
        StorageVessel.IsSweeping = !dryRun;
        bool cancelled = false;
        try
        {
            var progress = new Progress<(int Done, int Total, string CurrentName, long FreedSoFar)>(p =>
            {
                if (_work != work) return;
                CancelButton.Content = PageCancelButton.Content = $"Stop  {100 * p.Done / Math.Max(1, p.Total)}%";
                if (!dryRun) ShowStorage(total > 0 ? Math.Max(0, 1 - (double)p.FreedSoFar / total) : 0);
            });
            var report = await _engine.CleanRulesAsync(selected.Select(r => r.Rule), dryRun, progress, work.Token, _rules);
            cancelled = report.WasCancelled;
            LogReport(report);
            if (!dryRun)
            {
                _settings.RecordClean(report);
                SaveNow();
                ShowLifetime();
                // The sweep is the confirmation that something happened, so even a quick clean shows a full stroke.
                var rest = ShortestSweep - (DateTime.UtcNow - started);
                if (rest > TimeSpan.Zero) await Task.Delay(rest);
            }
            ShowStatus(DescribeShort(report), log: false);
        }
        catch (Exception ex)
        {
            Log(ex.ToString());
            ShowStatus($"{(dryRun ? "Preview" : "Clean")} failed: {ex.Message}");
            cancelled = true;
        }
        StorageVessel.IsSweeping = false;
        End();
        if (dryRun)
        {
            GoTo(LogPage, "Preview");
            return;
        }
        await ScanAsync();
        if (OperatingSystem.IsWindows() && _settings.FreeMemoryWithClean && !cancelled && !_isFreeing && _performance is { IsReady: true, Snapshot: { } snapshot }) await FreeAsync(snapshot, CancellationToken.None);
    }

    private static string DescribeShort(CleanReport report)
    {
        var amount = ByteFormatter.Format(report.TotalBytesFreed);
        return (report.WasDryRun, report.WasCancelled) switch
        {
            (true, true) => "Preview stopped",
            (true, false) => $"Would clean {amount}, nothing deleted",
            (false, true) => $"Stopped, {amount} cleaned",
            _ => report.TotalFilesSkippedLocked > 0 ? $"{amount} cleaned, {report.TotalFilesSkippedLocked:N0} files in use" : $"{amount} cleaned"
        };
    }

    private void LogReport(CleanReport report)
    {
        var text = new StringBuilder(DescribeShort(report)).Append($" ({report.TotalFilesDeleted:N0} files)");
        foreach (var item in report.Items.Where(i => i.FilesDeleted > 0 || i.FilesSkippedLocked > 0 || i.Warnings.Count > 0).OrderByDescending(i => i.BytesFreed))
        {
            text.Append($"{Environment.NewLine}{ByteFormatter.Format(item.BytesFreed)}  {item.RuleName}");
            if (item.FilesSkippedLocked > 0) text.Append($" ({item.FilesSkippedLocked:N0} in use)");
            foreach (var warning in item.Warnings) text.Append($"{Environment.NewLine}    {warning}");
        }
        Log(text.ToString());
    }

    private CancellationTokenSource Begin(bool cleaning = false)
    {
        _work = new CancellationTokenSource();
        _isCleaning = cleaning;
        CancelButton.Content = PageCancelButton.Content = "Stop";
        if (!cleaning) Motion.Spin(RescanGlyph, true);
        UpdateButtons();
        return _work;
    }

    private void End()
    {
        _work = null;
        _isCleaning = false;
        Motion.Spin(RescanGlyph, false);
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        bool idle = _work is null;
        long bytes = _rows.Where(r => r.IsSelected).Sum(r => r.TotalBytes);
        bool scanning = !idle && !_isCleaning;
        StorageVessel.IsMeasuring = scanning;
        var text = scanning ? Checking : bytes > 0 ? $"Clean {ByteFormatter.Format(bytes)}" : "Clean";
        foreach (var button in new[] { CleanButton, PageCleanButton })
        {
            SetAction(button, text, idle, bytes > 0, busy: scanning);
            button.IsVisible = !_isCleaning;
        }
        CancelButton.IsVisible = PageCancelButton.IsVisible = _isCleaning;
        CancelButton.IsEnabled = PageCancelButton.IsEnabled = true;
        PreviewButton.IsEnabled = idle && bytes > 0;
        AddFolderItem.IsEnabled = ImportItem.IsEnabled = RemoveImportItem.IsEnabled = idle;
        ElevateItem.IsEnabled = idle && !_isAdmin;
        RemoveImportItem.IsVisible = _settings.Winapp2Enabled && OperatingSystem.IsWindows();
    }

    private void ShowRows()
    {
        var search = (SearchBox.Text ?? string.Empty).Trim();
        bool showEmpty = ShowEmptyItem.IsChecked;
        var visible = _rows.Where(r => (showEmpty || r.FileCount > 0 || r.IsCustom) && r.Matches(search)).ToList();

        // Categories keep the order of the rules file, items inside them are sorted by size.
        _categories = visible.GroupBy(r => r.Rule.Category)
            .Select(g => new CategoryVm(g.Key, g.OrderByDescending(r => r.TotalBytes).ToList(), Select))
            .ToList();
        RulesList.ItemsSource = _categories.SelectMany(c => c.Rows.Cast<object>().Prepend(c)).ToList();
        EmptyText.IsVisible = visible.Count == 0;
        EmptyText.Text = search.Length > 0 ? "No matches" : "All clean";
        ShowTotals();
    }

    private void ShowTotals()
    {
        ShowStorage(1);
        foreach (var category in _categories) category.Refresh();
        UpdateButtons();
    }

    /// <param name="left">Share of the selected files that is still there, for the way down during a clean.</param>
    private void ShowStorage(double left)
    {
        long used = _drives.Sum(d => d.UsedBytes), total = _drives.Sum(d => d.TotalBytes);
        StorageNumber.Text = total > 0 ? $"{100.0 * used / total:0}%" : "–";
        SetAccessibleName(StorageTile, $"Storage, {StorageNumber.Text} used");

        var cleanable = new Dictionary<string, long>();
        foreach (var (path, bytes) in _rows.Where(r => r.IsSelected).SelectMany(r => r.Sizes))
        {
            var drive = DriveOf(path, _drives.Select(d => d.Name));
            cleanable[drive] = cleanable.GetValueOrDefault(drive) + bytes;
        }
        StorageVessel.Show(_drives.Take(MaxDrives).Select(d =>
            new Level(d.UsedPercent / 100, Part((long)(cleanable.GetValueOrDefault(d.Name) * left), d.TotalBytes), DriveLabel(d.Name), d.IsCritical ? Fullness.Full : d.IsWarning ? Fullness.Warning : Fullness.Safe)).ToList());
    }

    /// <summary>The disk a file is on: "C:" on Windows, the longest matching folder disks are attached to on Linux.</summary>
    internal static string DriveOf(string path, IEnumerable<string> drives) =>
        drives.Where(d => path.StartsWith(d, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                          && (d.EndsWith('/') || path.Length == d.Length || path[d.Length] is '/' or '\\'))
            .MaxBy(d => d.Length) ?? string.Empty;

    internal static string DriveLabel(string name) => name.StartsWith('/') ? name.Length > 1 ? Path.GetFileName(name) : name : name.TrimEnd(':');

    private void Select(IReadOnlyList<RuleRowVm> rows, bool selected) => Select(rows, _ => selected);

    private void Select(IReadOnlyList<RuleRowVm> rows, Func<RuleRowVm, bool> isSelected)
    {
        foreach (var row in rows) row.SetSelected(isSelected(row));
        SelectionChanged();
    }

    private void SelectionChanged()
    {
        ShowTotals();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveNow()
    {
        _saveTimer.Stop();
        foreach (var row in _rows)
        {
            // Store only choices that differ from the default, so later changes to a default still reach the user.
            if (row.IsSelected == row.Rule.EnabledByDefault) _settings.RuleSelections.Remove(row.Rule.Id);
            else _settings.RuleSelections[row.Rule.Id] = row.IsSelected;
        }
        if (!_repo.SaveSettings(_settings)) Log($"Settings could not be saved to {_repo.SettingsPath}.");
    }

    private void ShowDrives()
    {
        _drives = Machine.GetFixedDrives();
        DrivesList.ItemsSource = _drives.Take(MaxDrives).Select(d => new DriveVm(d)).ToList();
        ShowStorage(1);
    }

    private void ShowLifetime()
    {
        LifetimeItem.IsVisible = _settings.TotalCleansRun > 0;
        LifetimeItem.Header = $"{ByteFormatter.Format(_settings.LifetimeBytesFreed)} cleaned so far";
    }

    // ---- Messages

    private void Log(string message)
    {
        LogBox.Text = $"{LogBox.Text}{(LogBox.Text?.Length > 0 ? Environment.NewLine : "")}{DateTime.Now:t}  {message}";
        LogBox.CaretIndex = LogBox.Text.Length;
    }

    private void ShowStatus(string message, bool canUndo = false, bool log = true)
    {
        if (log) Log(message);
        StatusText.Text = message;
        UndoButton.IsVisible = canUndo;
        Motion.Rise(Toast, true);
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void HideStatus()
    {
        if (Toast.IsPointerOver || Toast.IsKeyboardFocusWithin) return;
        _toastTimer.Stop();
        Motion.Rise(Toast, false);
    }

    internal async Task<bool> AskAsync(string heading, string body, string confirm)
    {
        Dim(true);
        try { return await MessageDialog.ConfirmAsync(this, heading, body, confirm); }
        finally { Dim(false); }
    }

    private void Dim(bool on) => Motion.Fade(Shade, on ? 0.45 : 0);

    // ---- Pages

    internal void GoTo(Control page, string title)
    {
        PageTitle.Text = title;
        bool home = page == HomePage;
        MenuButton.IsVisible = home;
        BackButton.IsVisible = !home;
        if (page == _page) return;
        var from = _page;
        _page = page;
        foreach (var other in Pages.Children)
        {
            if (other != from && other != page) other.IsVisible = false;
        }
        Motion.Swap(from, page, forward: !home);
        if (page is AppsPage apps) apps.Refresh(sort: true);
        (home ? MenuButton : BackButton).Focus();
    }

    private void StorageTile_Click(object? sender, RoutedEventArgs e) => GoTo(StoragePage, "Storage");
    private void CpuTile_Click(object? sender, RoutedEventArgs e) => GoTo(CpuPage, "CPU");
    private void RamTile_Click(object? sender, RoutedEventArgs e) => GoTo(RamPage, "RAM");
    private void Appearance_Click(object? sender, RoutedEventArgs e)
    {
        LookPage.Show(_settings.Look);
        GoTo(LookPage, "Appearance");
    }

    private void Log_Click(object? sender, RoutedEventArgs e) => GoTo(LogPage, "Log");
    private void Back_Click(object? sender, RoutedEventArgs e) => GoTo(HomePage, string.Empty);

    private void Minimize_Click(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void CloseWindow_Click(object? sender, RoutedEventArgs e) => Close();

    // ---- Events

    private async void Rescan_Click(object? sender, RoutedEventArgs e)
    {
        if (_work is not null && !_isCleaning) _work.Cancel(); // the same button stops a scan
        else await ScanAsync();
    }

    private async void Clean_Click(object? sender, RoutedEventArgs e) => await CleanAsync(dryRun: false);
    private async void Preview_Click(object? sender, RoutedEventArgs e) => await CleanAsync(dryRun: true);
    private void Ease_Click(object? sender, RoutedEventArgs e) => Ease();
    private void Free_Click(object? sender, RoutedEventArgs e) => Free();
    private void SelectRecommended_Click(object? sender, RoutedEventArgs e) => Select(_rows, r => r.Rule.SafetyTier == SafetyTier.Safe && r.Rule.EnabledByDefault);
    private void SelectAll_Click(object? sender, RoutedEventArgs e) => Select(_rows, true);
    private void SelectNone_Click(object? sender, RoutedEventArgs e) => Select(_rows, false);

    private void Search_Changed(object? sender, TextChangedEventArgs e) => Refilter();

    private void Refilter()
    {
        if (IsLoaded && _rows.Count > 0) ShowRows();
    }

    private static void OnToggled(MenuItem item, Action changed) => item.PropertyChanged += (_, e) =>
    {
        if (e.Property == MenuItem.IsCheckedProperty) changed();
    };

    private void FreeMemory_Changed()
    {
        if (OperatingSystem.IsWindows() && _settings.FreeMemoryWithClean == FreeMemoryItem.IsChecked) return;
        _settings.FreeMemoryWithClean = FreeMemoryItem.IsChecked;
        SelectionChanged();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        e.Handled = true;
        if (e is { Key: Key.F5, KeyModifiers: KeyModifiers.None }) Rescan_Click(this, e);
        else if (e is { Key: Key.F, KeyModifiers: KeyModifiers.Control }) Search();
        else if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None }) Escape(e);
        else e.Handled = false;
    }

    private void Search()
    {
        GoTo(StoragePage, "Storage");
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void Escape(RoutedEventArgs e)
    {
        if (_isCleaning) Cancel_Click(this, e);
        else if (_page == StoragePage && SearchBox.Text?.Length > 0) SearchBox.Clear();
        else if (_page != HomePage) Back_Click(this, e);
        else _work?.Cancel();
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e)
    {
        CancelButton.IsEnabled = PageCancelButton.IsEnabled = false;
        _work?.Cancel();
    }

    private async void Window_Activated(object? sender, EventArgs e)
    {
        // The user may just have closed an app because a hint asked for it.
        var rows = _rows;
        if (rows.Count == 0) return;
        var processes = await Task.Run(RunningApps.Snapshot);
        foreach (var row in rows) row.UpdateRunning(processes);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;
        _work?.Cancel();
        _readTimer.Stop();
        // Nothing could undo a lowered priority once Motewell is gone.
        _performance.Priorities.RestoreAll(_performance.Snapshot?.Apps ?? []);
        if (_saveTimer.IsEnabled) SaveNow();
    }

    private void OpenLocation_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: LocationVm location } && !Machine.OpenFolder(location.Target)) ShowStatus("This folder is gone");
    }

    private async void AddFolder_Click(object? sender, RoutedEventArgs e)
    {
        var dialog = new AddCustomRuleDialog(_settings.CustomRules);
        Dim(true);
        bool added = await dialog.ShowDialog<bool>(this);
        Dim(false);
        if (!added || dialog.CreatedRule is not { } rule) return;
        SaveNow();
        _settings.CustomRules.Add(rule);
        _repo.SaveSettings(_settings);
        ShowStatus($"{rule.Name} added");
        await ScanAsync();
    }

    private async void RemoveCustom_Click(object? sender, RoutedEventArgs e)
    {
        if (_work is not null || sender is not Control { DataContext: RuleRowVm row }) return;
        SaveNow();
        _settings.CustomRules.RemoveAll(r => r.Id == row.Rule.Id);
        _settings.RuleSelections.Remove(row.Rule.Id);
        _repo.SaveSettings(_settings);
        ShowStatus($"{row.Name} removed, its files stay");
        await ScanAsync();
    }

    private async void ImportWinapp2_Click(object? sender, RoutedEventArgs e)
    {
        var chosen = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose a Winapp2.ini file", FileTypeFilter = [new FilePickerFileType("Winapp2.ini") { Patterns = ["*.ini"] }, FilePickerFileTypes.All] });
        if (chosen.Count == 0 || chosen[0].TryGetLocalPath() is not { } file) return;

        int count = 0;
        string? error = null;
        bool imported = await Task.Run(() => _repo.ImportWinapp2File(file, out count, out error));
        if (!imported)
        {
            Dim(true);
            await MessageDialog.ShowAsync(this, "This file could not be imported", error ?? string.Empty, "Close");
            Dim(false);
            return;
        }
        _settings.Winapp2Enabled = true;
        SaveNow();
        ShowStatus($"{count:N0} rules added, not selected yet");
        await ScanAsync();
    }

    private async void RemoveWinapp2_Click(object? sender, RoutedEventArgs e)
    {
        SaveNow();
        _repo.RemoveWinapp2(_settings);
        ShowStatus("Imported rules removed");
        await ScanAsync();
    }

    private void Shortcut_Click(object? sender, RoutedEventArgs e)
    {
        string? error;
        if (OperatingSystem.IsWindows())
        {
            ShowStatus(WindowsNative.CreateDesktopShortcut(out _, out error) ? "Shortcut created" : $"No shortcut: {error}");
            return;
        }
        // An AppImage runs from a folder that is gone afterwards, and says where it really is.
        var program = Environment.GetEnvironmentVariable("APPIMAGE") ?? Environment.ProcessPath ?? string.Empty;
        using var icon = AssetLoader.Open(new Uri("avares://motewell/Assets/Motewell.png"));
        using var copy = new MemoryStream();
        icon.CopyTo(copy);
        ShowStatus(LinuxApps.AddToMenu(program, copy.ToArray(), out error) ? "Added to the app menu" : $"Not added: {error}");
    }

    private void Elevate_Click(object? sender, RoutedEventArgs e)
    {
        if (_saveTimer.IsEnabled) SaveNow();
        if (OperatingSystem.IsWindows() && WindowsNative.RestartAsAdministrator()) Close();
        else ShowStatus("Not restarted");
    }
}
