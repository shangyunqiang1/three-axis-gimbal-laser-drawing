using LaserDrawing.Device;
using LaserDrawing.Domain;

namespace LaserDrawing.Application.Tests;

/// <summary>
/// Controller double whose connect and read outcomes can be switched per test. Reads succeed with a
/// healthy snapshot so the coordinator reaches Ready, and fail on demand so it reaches Unknown.
/// </summary>
internal sealed class FlakyMotionController : IMotionController, IJogDirectionConfigurationApplier, IStandbyPositioningController
{
    private bool _connected;
    private readonly Dictionary<EngineeringAxis, double> _positions = new()
    {
        [EngineeringAxis.X] = 0,
        [EngineeringAxis.A] = 0,
        [EngineeringAxis.B] = 0
    };
    private readonly HashSet<EngineeringAxis> _moving = [];

    public bool FailConnect { get; set; }
    /// <summary>Mirrors a machine.json whose buffer semantics are still unconfirmed.</summary>
    public bool BufferUnverified { get; set; }
    public bool FailRead { get; set; }
    /// <summary>Mirrors machine.json engineering.<axis>.jog.maxDistance; 0 models an unconfigured limit.</summary>
    public double MaxJogDistance { get; set; } = 20;
    /// <summary>False models a controller that cannot report travel limits at all.</summary>
    public bool ReportMotionLimits { get; set; } = true;
    /// <summary>Axes whose JOG+ was mapped to the decreasing coordinate direction in machine.json.</summary>
    public HashSet<EngineeringAxis> InvertedJogAxes { get; } = [];
    public double? ForwardSoftLimit { get; set; } = 75;
    public double? ReverseSoftLimit { get; set; } = -75;
    public bool Homed { get; set; } = true;
    /// <summary>Signed offsets a press asked the controller to travel, in press order.</summary>
    public List<(EngineeringAxis Axis, double Distance)> Jogs { get; } = [];
    public List<(EngineeringAxis Axis, double Target)> Moves { get; } = [];
    /// <summary>Rapid positioning requests with the requested speed and laser-preservation flag.</summary>
    public List<(EngineeringAxis Axis, double Target, double? Speed, bool KeepLaser)> RapidMoves { get; } = [];
    public List<EngineeringAxis> AxisStops { get; } = [];
    public OutputState LaserState { get; set; } = OutputState.Off;
    public int LaserOffCalls { get; private set; }
    public bool ManualLaserOnRequested { get; private set; }

    /// <summary>Simulates the axis travelling while a press is down.</summary>
    public void Advance(EngineeringAxis axis, double delta, bool moving = true)
    {
        _positions[axis] += delta;
        if (moving) _moving.Add(axis);
        else _moving.Remove(axis);
    }
    public int Connects { get; private set; }
    public int Reads { get; private set; }

    public Task<DeviceIdentity> ConnectAsync(CancellationToken cancellationToken)
    {
        Connects++;
        if (FailConnect) throw new InvalidOperationException("控制器未应答。");
        _connected = true;
        return Task.FromResult(new DeviceIdentity("ECI3428", "test", 512));
    }

    public Task<DeviceSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken)
    {
        Reads++;
        if (FailRead || !_connected) throw new InvalidOperationException("控制器读取失败。");
        var axis = new AxisSnapshot(new AxisPoint(new(_positions[EngineeringAxis.X]), new(_positions[EngineeringAxis.A]), new(_positions[EngineeringAxis.B])),
            Homed: Homed, Alarm: false, Moving: false);
        var x = axis with { Homed = Homed, Moving = _moving.Contains(EngineeringAxis.X) };
        var a = axis with { Homed = Homed, Moving = _moving.Contains(EngineeringAxis.A) };
        var b = axis with { Homed = Homed, Moving = _moving.Contains(EngineeringAxis.B) };
        var buffer = BufferUnverified
            ? new BufferSnapshot(512, 0, false, Verified: false)
            : new BufferSnapshot(512, 0, true);
        return Task.FromResult(new DeviceSnapshot(DateTimeOffset.UtcNow, ConnectionState.Connected, x, a, b,
            LaserState, buffer));
    }

    public Task RequestManualLaserOnAsync(CancellationToken cancellationToken)
    {
        ManualLaserOnRequested = true;
        LaserState = OutputState.On;
        return Task.CompletedTask;
    }
    public Task RequestImmediateLaserOffAsync(CancellationToken cancellationToken)
    {
        LaserOffCalls++;
        LaserState = OutputState.Off;
        return Task.CompletedTask;
    }

    public Task ApplyLaserConfigurationAsync(int output, bool activeHigh, int laserOnDelayMs, int laserOffDelayMs, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task<AcceptedBlock> PreloadAsync(BufferBlock block, CancellationToken cancellationToken) =>
        Task.FromResult(new AcceptedBlock(block.Index, block.Commands.Count));
    public Task StartPreloadedAsync(int blockIndex, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task CancelAndClearAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartHomingAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
    public int ConfirmHomingCalls { get; private set; }
    public Task ConfirmHomingAsync(CancellationToken cancellationToken)
    {
        ConfirmHomingCalls++;
        return Task.CompletedTask;
    }
    public Task ApplyAxisProfileAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartJogAsync(EngineeringAxis axis, double distance, CancellationToken cancellationToken)
    {
        Jogs.Add((axis, distance));
        _moving.Add(axis);
        return Task.CompletedTask;
    }

    public Task StopAxisAsync(EngineeringAxis axis, CancellationToken cancellationToken)
    {
        AxisStops.Add(axis);
        _moving.Remove(axis);
        return Task.CompletedTask;
    }

    public Task MoveAxisToAsync(EngineeringAxis axis, double position, CancellationToken cancellationToken)
    {
        Moves.Add((axis, position));
        _moving.Add(axis);
        return Task.CompletedTask;
    }

    public Task MoveAxisToAsync(EngineeringAxis axis, double position, double? speed, bool keepLaserState, CancellationToken cancellationToken)
    {
        RapidMoves.Add((axis, position, speed, keepLaserState));
        Moves.Add((axis, position));
        _moving.Add(axis);
        return Task.CompletedTask;
    }

    public AxisMotionLimits? TryGetAxisMotionLimits(EngineeringAxis axis) => ReportMotionLimits
        ? new AxisMotionLimits(MaxJogDistance, ForwardSoftLimit, ReverseSoftLimit)
        {
            JogDirectionInverted = InvertedJogAxes.Contains(axis)
        }
        : null;
    public Task ApplyJogDirectionsAsync(IReadOnlyDictionary<EngineeringAxis, bool> inverted, CancellationToken cancellationToken)
    {
        InvertedJogAxes.Clear();
        foreach (var (axis, flip) in inverted)
            if (flip) InvertedJogAxes.Add(axis);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
