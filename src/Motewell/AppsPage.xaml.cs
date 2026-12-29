using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Motewell.Core;

namespace Motewell;

/// <summary>The open apps, by CPU or by memory use.</summary>
public partial class AppsPage : UserControl
{
    private readonly ObservableCollection<AppRowVm> _rows = [];
    private PerformanceModel _model = new();
    private UserSettings _settings = new();
    private bool _isCpu;
    private bool _isAdmin;

    public AppsPage()
    {
        InitializeComponent();
        AppsList.ItemsSource = _rows;
    }

    public event Action<string>? Status;
    public event Action? SettingsChanged;
    /// <summary>The page's main button, which does the same as the one on the home screen.</summary>
    public event Action? Acted;

    public Button Action => ActionButton;

    public void Use(PerformanceModel model, UserSettings settings, bool isCpu, bool isAdmin)
    {
        (_model, _settings, _isCpu, _isAdmin) = (model, settings, isCpu, isAdmin);
        CacheItem.Visibility = isCpu ? Visibility.Collapsed : Visibility.Visible;
        NormalItem.Visibility = isCpu ? Visibility.Visible : Visibility.Collapsed;
        CacheItem.IsEnabled = isAdmin;
        CacheItem.IsChecked = isAdmin && settings.ClearFileCache;
        CacheItem.ToolTip = isAdmin ? "Files open slower for a while afterwards" : "Run as administrator first";
        model.Updated += () =>
        {
            if (IsVisible) Refresh();
        };
    }

    public void Refresh(bool sort = false)
    {
        if (_model.Snapshot is not { } snapshot) return;
        var apps = snapshot.Apps.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
        // Windows is left out of the comparison: next to it every app would look tiny.
        double largest = snapshot.Apps.Where(a => !a.IsWindows).Select(a => _isCpu ? a.CpuPercent : a.MemoryBytes).DefaultIfEmpty().Max();

        for (int i = _rows.Count - 1; i >= 0; i--)
        {
            if (apps.Remove(_rows[i].App.Id, out var app)) _rows[i].Update(app, largest, _model.Priorities.IsLowered(app.Id));
            else _rows.RemoveAt(i);
        }
        foreach (var app in apps.Values)
        {
            var row = new AppRowVm(app, _isCpu);
            row.Update(app, largest, _model.Priorities.IsLowered(app.Id));
            _rows.Add(row);
        }
        NormalItem.IsEnabled = _model.Priorities.LoweredApps.Count > 0;

        // Rows must not move away under the pointer, or a click on Close would hit another app.
        if (!sort && (AppsList.IsMouseOver || AppsList.IsKeyboardFocusWithin)) return;
        var sorted = _rows.OrderByDescending(r => Math.Round(r.Amount, 1)).ThenByDescending(r => r.App.MemoryBytes).ToList();
        for (int i = 0; i < sorted.Count; i++)
        {
            int now = _rows.IndexOf(sorted[i]);
            if (now != i) _rows.Move(now, i);
        }
    }

    private void Action_Click(object sender, RoutedEventArgs e) => Acted?.Invoke();

    private void More_Click(object sender, RoutedEventArgs e) => MainWindow.OpenMenu(MoreButton);

    private void Normal_Click(object sender, RoutedEventArgs e)
    {
        _model.Priorities.RestoreAll(_model.Snapshot?.Apps ?? []);
        Status?.Invoke("Back to normal speed");
        Refresh();
    }

    private void Speed_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AppRowVm row }) return;
        if (row.IsSlowed)
        {
            _model.Priorities.Restore(row.App.Id, row.App);
            Status?.Invoke($"{row.Name} is back to normal speed");
        }
        else
        {
            Status?.Invoke(_model.Priorities.Lower(row.App) ? $"{row.Name} slowed down" : $"Windows does not allow changing {row.Name}");
        }
        Refresh();
    }

    private async void Close_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AppRowVm row } || row.IsClosing) return;
        var name = row.Name;
        if (row.MustEnd)
        {
            if (Window.GetWindow(this) is not MainWindow window || !window.Ask($"End {name}?", "Unsaved work in it is lost.", "End")) return;
            row.IsClosing = true;
            bool ended = await Task.Run(() => AppCloser.End(row.App));
            row.IsClosing = false;
            Status?.Invoke(ended ? $"{name} ended" : $"{name} could not be ended");
        }
        else
        {
            row.IsClosing = true;
            Status?.Invoke($"Closing {name}");
            bool closed = await AppCloser.CloseAsync(row.App);
            row.IsClosing = false;
            row.StayedOpen = !closed;
            Status?.Invoke(closed ? $"{name} closed" : $"{name} is still open");
        }
        await _model.RefreshAsync();
    }

    private void Cache_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isAdmin || _settings.ClearFileCache == CacheItem.IsChecked) return;
        _settings.ClearFileCache = CacheItem.IsChecked;
        SettingsChanged?.Invoke();
    }
}
