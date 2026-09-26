using LaserDrawing.Device;
using LaserDrawing.Domain;

namespace LaserDrawing.Device.Simulator;

public sealed class SimulatedMotionController : IMotionController
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ConnectionState _connection = ConnectionState.Offline;
    private OutputState _laser = OutputState.Off;
    private BufferBlock? _block;
    private bool _moving;
    private DateTimeOffset? _softLimitsReadAt;

    /// <summary>
    /// The soft limits this simulated controller reports, as the real one would after RTSys wrote them.
    /// Defaults mirror the shipped machine configuration (<see cref="SoftLimits.Default"/>: X 0～150 mm);
    /// the app must follow these values rather than its own configuration. Tests emulating a machine whose
    /// controller still carries the older ±75 travel set this dictionary explicitly.
    /// </summary>
    public Dictionary<EngineeringAxis, (double Forward, double Reverse)> SoftLimits { get; } = new()
    {
        [EngineeringAxis.X] = (150, 0),
        [EngineeringAxis.A] = (38, -38),
        [EngineeringAxis.B] = (25, -25)
    };

    /// <summary>
    /// The drive profiles this simulated machine reports (matching the shipped machine.sample.json:
    /// X 575 mm/s · 1000 mm/s², A/B 180 °/s · 360 °/s²), so planning verifies the same dynamic
    /// constraints it would on the real controller.
    /// </summary>
    public AxisDynamicProfile? TryGetDynamicProfile(EngineeringAxis axis) => axis switch
    {
        EngineeringAxis.X => DynamicProfile(575, 1000),
        EngineeringAxis.A => DynamicProfile(180, 360),
        EngineeringAxis.B => DynamicProfile(180, 360),
        _ => null
    };

    private AxisDynamicProfile DynamicProfile(double speed, double accel) => new(speed, accel, FromController: true)
    {
        ControllerReadAt = _softLimitsReadAt,
        ControllerReadAttemptedAt = _softLimitsReadAt,
        LastControllerReadSucceeded = _softLimitsReadAt is null ? null : true
    };

    /// <summary>How often the app re-read the limits from this controller; used to prove the read happens.</summary>
    public int SoftLimitReads { get; private set; }

    /// <summary>Preloaded blocks in order, so tests can inspect what was actually sent to the controller.</summary>
    public List<BufferBlock> PreloadedBlocks { get; } = [];

    public AxisMotionLimits? TryGetAxisMotionLimits(EngineeringAxis axis) =>
        SoftLimits.TryGetValue(axis, out var limits)
            ? new AxisMotionLimits(MaxJogDistance: 1.0, limits.Forward, limits.Reverse, SoftLimitsFromController: true)
            {
                ControllerReadAt = _softLimitsReadAt,
                ControllerReadAttemptedAt = _softLimitsReadAt,
                LastControllerReadSucceeded = _softLimitsReadAt is null ? null : true
            }
            : null;

    public Task<bool> RefreshSoftLimitsAsync(CancellationToken cancellationToken)
    {
        SoftLimitReads++;
        _softLimitsReadAt = DateTimeOffset.Now;
        return Task.FromResult(true);
    }

    public async Task<DeviceIdentity> ConnectAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            _connection = ConnectionState.Connected;
            await RefreshSoftLimitsAsync(cancellationToken);
            return new DeviceIdentity("ECI3428 (simulated)", "simulation-1.0", 512);
        }
        finally { _gate.Release(); }
    }

    public async Task<DeviceSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var point = new AxisPoint(new Millimeters(0), new Degrees(0), new Degrees(0));
            var axis = new AxisSnapshot(point, Homed: _connection == ConnectionState.Connected, Alarm: false, Moving: _moving);
            return new DeviceSnapshot(DateTimeOffset.UtcNow, _connection, axis, axis, axis, _laser, new BufferSnapshot(512, _block?.Commands.Count ?? 0, _block is null));
        }
        finally { _gate.Release(); }
    }

    public async Task<AcceptedBlock> PreloadAsync(BufferBlock block, CancellationToken cancellationToken)
    {
        PreloadedBlocks.Add(block);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_connection != ConnectionState.Connected) throw new InvalidOperationException("控制器未连接。");
            if (_moving || _block is not null || !block.IsValid(512)) throw new InvalidOperationException("缓冲块不满足启动条件。");
            _block = block;
            return new AcceptedBlock(block.Index, block.Commands.Count);
        }
        finally { _gate.Release(); }
    }

    public async Task StartPreloadedAsync(int blockIndex, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_block?.Index != blockIndex) throw new InvalidOperationException("未找到已核验的缓冲块。");
            _moving = true;
            _laser = OutputState.Off; // Simulation never energizes a physical output.
        }
        finally { _gate.Release(); }
    }

    public async Task RequestImmediateLaserOffAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try { _laser = OutputState.Off; }
        finally { _gate.Release(); }
    }

    public Task RequestManualLaserOnAsync(CancellationToken cancellationToken) =>
        Task.FromException(new InvalidOperationException("模拟控制器不支持手动真实激光开光；不会伪造物理输出。"));

    public async Task ApplyLaserConfigurationAsync(int output, bool activeHigh, int laserOnDelayMs, int laserOffDelayMs, CancellationToken cancellationToken)
    {
        if (output < 0) throw new InvalidOperationException("TTL 输出号必须为非负整数。");
        await _gate.WaitAsync(cancellationToken);
        try { _laser = OutputState.Off; }
        finally { _gate.Release(); }
    }

    public async Task CancelAndClearAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try { _moving = false; _block = null; _laser = OutputState.Off; }
        finally { _gate.Release(); }
    }

    public Task StartHomingAsync(EngineeringAxis axis, CancellationToken cancellationToken) =>
        Task.FromException(new InvalidOperationException("模拟控制器不支持工程动作；请使用真实 ECI3428 控制器。"));

    public Task ConfirmHomingAsync(CancellationToken cancellationToken) =>
        Task.FromException(new InvalidOperationException("模拟控制器不支持工程动作；请使用真实 ECI3428 控制器。"));

    public Task ApplyAxisProfileAsync(EngineeringAxis axis, CancellationToken cancellationToken) =>
        Task.FromException(new InvalidOperationException("模拟控制器不支持工程动作；请使用真实 ECI3428 控制器。"));

    public Task StartJogAsync(EngineeringAxis axis, double distance, CancellationToken cancellationToken) =>
        Task.FromException(new InvalidOperationException("模拟控制器不支持工程动作；请使用真实 ECI3428 控制器。"));

    public Task StopAxisAsync(EngineeringAxis axis, CancellationToken cancellationToken) =>
        Task.FromException(new InvalidOperationException("模拟控制器不支持工程动作；请使用真实 ECI3428 控制器。"));

    public Task MoveAxisToAsync(EngineeringAxis axis, double position, CancellationToken cancellationToken) =>
        Task.FromException(new InvalidOperationException("模拟控制器不支持工程动作；请使用真实 ECI3428 控制器。"));

    /// <summary>Test seam that models a controller-completed preloaded block; the production app never invokes it.</summary>
    public async Task CompleteCurrentBlockForTestAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try { _moving = false; _block = null; _laser = OutputState.Off; }
        finally { _gate.Release(); }
    }

    public ValueTask DisposeAsync()
    {
        _gate.Dispose();
        return ValueTask.CompletedTask;
    }
}
