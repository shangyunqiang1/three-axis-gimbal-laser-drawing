using LaserDrawing.Device;

namespace LaserDrawing.Application;

/// <summary>Owns periodic, read-only controller polling. It never emits motion or TTL-on commands.</summary>
public sealed class DeviceMonitor : IAsyncDisposable
{
    private readonly JobCoordinator _coordinator;
    private readonly TimeSpan _interval;
    private readonly CancellationTokenSource _stopping = new();
    private readonly object _sync = new();
    private Task? _loop;

    public DeviceMonitor(JobCoordinator coordinator, TimeSpan? interval = null)
    {
        _coordinator = coordinator;
        _interval = interval ?? TimeSpan.FromMilliseconds(100);
        if (_interval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
    }

    public event EventHandler<DeviceSnapshot>? SnapshotReceived;

    public void Start()
    {
        lock (_sync)
        {
            if (_loop is not null) return;
            _loop = Task.Run(MonitorAsync);
        }
    }

    private async Task MonitorAsync()
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            while (await timer.WaitForNextTickAsync(_stopping.Token))
            {
                // Poll only while the session is believed established. A failed read marks the connection
                // uncertain before it throws, so polling Unknown would fire StateChanged (and the whole UI
                // refresh) on every tick while achieving nothing: only an explicit connect clears that flag.
                if (_coordinator.State is JobState.Offline or JobState.ConnectedUnverified or JobState.Unknown) continue;
                try
                {
                    var snapshot = await _coordinator.RefreshAsync(_stopping.Token);
                    SnapshotReceived?.Invoke(this, snapshot);
                }
                catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { break; }
                catch
                {
                    // RefreshAsync already transitions the coordinator to Unknown. The next tick can recover after reconnection.
                }
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        _stopping.Cancel();
        Task? loop;
        lock (_sync) loop = _loop;
        if (loop is not null)
        {
            try { await loop; }
            catch (OperationCanceledException) { }
        }
        _stopping.Dispose();
    }
}
