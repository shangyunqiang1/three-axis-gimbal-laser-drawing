namespace LaserDrawing.Application;

/// <summary>
/// Periodically asks the coordinator to advance a completed buffer block.  DeviceMonitor remains read-only;
/// this is the sole optional background source of sequential job motion.
/// </summary>
public sealed class JobExecutionRunner : IAsyncDisposable
{
    private readonly JobCoordinator _coordinator;
    private readonly TimeSpan _interval;
    private readonly CancellationTokenSource _stopping = new();
    private readonly object _sync = new();
    private Task? _loop;

    public JobExecutionRunner(JobCoordinator coordinator, TimeSpan? interval = null)
    {
        _coordinator = coordinator;
        _interval = interval ?? TimeSpan.FromMilliseconds(100);
        if (_interval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
    }

    public void Start()
    {
        lock (_sync)
        {
            if (_loop is not null) return;
            _loop = Task.Run(RunAsync);
        }
    }

    private async Task RunAsync()
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            while (await timer.WaitForNextTickAsync(_stopping.Token))
            {
                try
                {
                    await _coordinator.AdvanceExecutionAsync(_stopping.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { break; }
                catch
                {
                    // AdvanceExecutionAsync clears a failed execution plan and transitions to Unknown.
                    // Do not retry or resume that plan; a new explicit StartAsync is required.
                }
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { }
    }

    /// <summary>Stops periodic advancement only. It does not cancel or otherwise alter an active controller job.</summary>
    public async ValueTask DisposeAsync()
    {
        _stopping.Cancel();
        Task? loop;
        lock (_sync) loop = _loop;
        if (loop is not null)
        {
            try { await loop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        _stopping.Dispose();
    }
}
