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
public enum EngineeringAxis { X, A, B }

public interface IMotionController : IAsyncDisposable
{
    Task<DeviceIdentity> ConnectAsync(CancellationToken cancellationToken);
    Task<DeviceSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken);
    Task<AcceptedBlock> PreloadAsync(BufferBlock block, CancellationToken cancellationToken);
    Task StartPreloadedAsync(int blockIndex, CancellationToken cancellationToken);
    Task RequestImmediateLaserOffAsync(CancellationToken cancellationToken);
    Task CancelAndClearAsync(CancellationToken cancellationToken);
    Task StartHomingAsync(EngineeringAxis axis, CancellationToken cancellationToken);
    Task ApplyAxisProfileAsync(EngineeringAxis axis, CancellationToken cancellationToken);
    Task StartJogAsync(EngineeringAxis axis, int direction, CancellationToken cancellationToken);
    Task StopAxisAsync(EngineeringAxis axis, CancellationToken cancellationToken);
}
