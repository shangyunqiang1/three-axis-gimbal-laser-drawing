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

    public async Task<DeviceIdentity> ConnectAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            _connection = ConnectionState.Connected;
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

    public async Task CancelAndClearAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try { _moving = false; _block = null; _laser = OutputState.Off; }
        finally { _gate.Release(); }
    }

    public Task StartHomingAsync(EngineeringAxis axis, CancellationToken cancellationToken) =>
        Task.FromException(new InvalidOperationException("模拟控制器不支持工程动作；请使用真实 ECI3428 控制器。"));

    public Task ApplyAxisProfileAsync(EngineeringAxis axis, CancellationToken cancellationToken) =>
        Task.FromException(new InvalidOperationException("模拟控制器不支持工程动作；请使用真实 ECI3428 控制器。"));

    public Task StartJogAsync(EngineeringAxis axis, int direction, CancellationToken cancellationToken) =>
        Task.FromException(new InvalidOperationException("模拟控制器不支持工程动作；请使用真实 ECI3428 控制器。"));

    public Task StopAxisAsync(EngineeringAxis axis, CancellationToken cancellationToken) =>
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
