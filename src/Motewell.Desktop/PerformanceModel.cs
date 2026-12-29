using Motewell.Core;

namespace Motewell;

/// <summary>The latest readings, shared by the home screen and the CPU and RAM pages.</summary>
public sealed class PerformanceModel
{
    private readonly SystemMonitor _monitor = new();
    private bool _reading;
    private bool _hasAverage;

    public PriorityManager Priorities { get; } = new();
    public SystemSnapshot? Snapshot { get; private set; }

    /// <summary>What freeing would take back, as far as that can be known beforehand.</summary>
    public long IdleBytes { get; private set; }
    public double BusyBackgroundPercent { get; private set; }
    public event Action? Updated;

    /// <summary>CPU use is an average, so the first reading only starts the measurement.</summary>
    public bool IsReady => _hasAverage;

    public async Task RefreshAsync()
    {
        if (_reading) return;
        _reading = true;
        try
        {
            bool average = Snapshot is not null;
            var (snapshot, idle) = await Task.Run(() =>
            {
                var read = _monitor.Read();
                foreach (var app in read.Apps.Where(a => !a.IsWindows)) AppIcons.Get(app.Id);
                return (read, OperatingSystem.IsWindows() ? MemoryCleaner.Choose(read).Chosen.Sum(a => a.MemoryBytes) : 0);
            });
            Priorities.Forget(snapshot.Apps);
            (Snapshot, _hasAverage) = (snapshot, average);
            IdleBytes = average ? idle : 0;
            BusyBackgroundPercent = average && snapshot.KnowsFront ? Priorities.SelectHeavy(snapshot.Apps).Sum(a => a.CpuPercent) : 0;
        }
        finally
        {
            _reading = false;
        }
        Updated?.Invoke();
    }
}
