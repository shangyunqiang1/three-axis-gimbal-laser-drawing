using LaserDrawing.Device;

namespace LaserDrawing.Application;

/// <summary>
/// Keeps the controller session established so the operator never has to connect by hand: it attempts
/// immediately, retries on a fixed interval while the session is down, and raises <see cref="Connected"/>
/// once per successful attempt. It never touches job state — a recovered session still requires an
/// explicit precheck before anything can start.
/// </summary>
public sealed class AutoConnectRunner : IAsyncDisposable
{
    private readonly JobCoordinator _coordinator;
    private readonly TimeSpan _interval;
    private readonly CancellationTokenSource _stopping = new();
    private readonly object _sync = new();
    private Task? _loop;
    private volatile bool _isRetrying;

    public AutoConnectRunner(JobCoordinator coordinator, TimeSpan? interval = null)
    {
        _coordinator = coordinator;
        _interval = interval ?? TimeSpan.FromSeconds(3);
        if (_interval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
    }

    /// <summary>Raised after an automatic attempt establishes the session, so the shell can report and audit it.</summary>
    public event EventHandler<DeviceIdentity>? Connected;

    /// <summary>True while automatic attempts are still failing, for the connection status text.</summary>
    public bool IsRetrying => _isRetrying;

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
            // Try once straight away so a controller that is already reachable is picked up at launch.
            do
            {
                if (!ShouldAttempt()) continue;
                // Set before the attempt so the status text already reflects it when the coordinator's
                // StateChanged notification reaches the UI.
                _isRetrying = true;
                try
                {
                    await _coordinator.ConnectAsync(_stopping.Token).ConfigureAwait(false);
                    _isRetrying = false;
                    if (_coordinator.Identity is { } identity) Connected?.Invoke(this, identity);
                }
                catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { break; }
                catch
                {
                    // Stay quiet and keep retrying: the coordinator already moved to Unknown, and the
                    // connection status text reports the retry state to the operator.
                }
            }
            while (await timer.WaitForNextTickAsync(_stopping.Token));
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { }
    }

    /// <summary>
    /// Only a lost session is worth retrying. FaultLocked is excluded on purpose: a successful connect
    /// transitions to Ready, which would silently clear a fault lock that a person should resolve first.
    /// </summary>
    public static bool ShouldAttemptFrom(JobState state) => state is JobState.Offline or JobState.Unknown;

    private bool ShouldAttempt() => ShouldAttemptFrom(_coordinator.State);

    /// <summary>Stops automatic attempts only. It does not close an established session or touch job state.</summary>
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
