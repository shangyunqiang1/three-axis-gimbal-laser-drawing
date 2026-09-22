namespace LaserDrawing.Application;

/// <summary>
/// Waits for each newly established controller session to pass its startup delay, then keeps checking
/// until the axes are alarm-free and stopped. The coordinator always uses a fresh device snapshot.
/// </summary>
public sealed class AxisAutoEnableRunner : IAsyncDisposable
{
    private readonly JobCoordinator _coordinator;
    private readonly TimeSpan _delay;
    private readonly TimeSpan _pollInterval;
    private readonly CancellationTokenSource _stopping = new();
    private readonly object _sync = new();
    private Task? _loop;

    public AxisAutoEnableRunner(JobCoordinator coordinator, TimeSpan? delay = null, TimeSpan? pollInterval = null)
    {
        _coordinator = coordinator;
        _delay = delay ?? TimeSpan.FromSeconds(5);
        _pollInterval = pollInterval ?? TimeSpan.FromMilliseconds(100);
        if (_delay < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(delay));
        if (_pollInterval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(pollInterval));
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
        using var timer = new PeriodicTimer(_pollInterval);
        long observedSequence = 0;
        long enabledSequence = 0;
        DateTimeOffset eligibleAt = DateTimeOffset.MaxValue;
        try
        {
            while (await timer.WaitForNextTickAsync(_stopping.Token))
            {
                var sequence = _coordinator.ConnectionSequence;
                if (sequence != observedSequence)
                {
                    observedSequence = sequence;
                    eligibleAt = DateTimeOffset.UtcNow + _delay;
                }

                if (sequence <= 0 || sequence == enabledSequence || DateTimeOffset.UtcNow < eligibleAt) continue;
                try
                {
                    if (await _coordinator.TryAutoEnableAxesAsync(sequence, _stopping.Token).ConfigureAwait(false))
                        enabledSequence = sequence;
                }
                catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { break; }
                catch (Exception error)
                {
                    // SDK/configuration failures are not transient alarm waits. Avoid hammering the controller
                    // until a new connection session is established.
                    enabledSequence = sequence;
                    System.Diagnostics.Trace.TraceError("Axis auto-enable failed: {0}", error.Message);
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
            try { await loop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        _stopping.Dispose();
    }
}
