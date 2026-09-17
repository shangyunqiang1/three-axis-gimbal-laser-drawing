using LaserDrawing.Domain;

namespace LaserDrawing.Device;

public enum ConnectionState { Offline, Connected, Unknown }
public enum OutputState { Off, On, Unknown }

public sealed record AxisInputs(bool? Datum, bool? ForwardLimit, bool? ReverseLimit, bool? Alarm);
public sealed record AxisSnapshot(
    AxisPoint Position,
    bool Homed,
    bool Alarm,
    bool Moving,
    AxisInputs? Inputs = null,
    double? CommandPosition = null,
    double? PlannedSpeed = null);
public sealed record BufferSnapshot(
    int Capacity,
    int AcceptedItems,
    bool IsEmpty,
    int? MovesBuffered = null,
    double? RemainingVectorDistance = null);
public sealed record DeviceSnapshot(
    DateTimeOffset CapturedAt,
    ConnectionState Connection,
    AxisSnapshot X,
    AxisSnapshot A,
    AxisSnapshot B,
    OutputState Laser,
    BufferSnapshot Buffer);

public sealed record DeviceIdentity(string ControllerModel, string Firmware, int BufferCapacity);
public sealed record AcceptedBlock(int BlockIndex, int AcceptedItems);
public sealed record MachineConfigurationApplyResult(bool Reconnected, int AppliedAxisProfiles);
public enum EngineeringAxis { X, A, B }

/// <summary>Applies a validated machine configuration to an already-connected controller.</summary>
public interface IMachineConfigurationApplier
{
    Task<MachineConfigurationApplyResult> ApplyMachineConfigurationAsync(string configurationJson, CancellationToken cancellationToken);
}

public interface IMotionController : IAsyncDisposable
{
    Task<DeviceIdentity> ConnectAsync(CancellationToken cancellationToken);
    Task<DeviceSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken);
    Task<AcceptedBlock> PreloadAsync(BufferBlock block, CancellationToken cancellationToken);
    Task StartPreloadedAsync(int blockIndex, CancellationToken cancellationToken);
    /// <summary>
    /// Requests direct manual laser output. Implementations must perform
    /// their own authoritative interlocks and readback; callers must still turn it off explicitly.
    /// </summary>
    Task RequestManualLaserOnAsync(CancellationToken cancellationToken) =>
        Task.FromException(new NotSupportedException("当前控制器不支持手动真实激光测试。"));
    Task RequestImmediateLaserOffAsync(CancellationToken cancellationToken);
    Task CancelAndClearAsync(CancellationToken cancellationToken);
    Task StartHomingAsync(EngineeringAxis axis, CancellationToken cancellationToken);
    Task ApplyAxisProfileAsync(EngineeringAxis axis, CancellationToken cancellationToken);
    Task StartJogAsync(EngineeringAxis axis, int direction, CancellationToken cancellationToken);
    Task StopAxisAsync(EngineeringAxis axis, CancellationToken cancellationToken);
}
