using LaserDrawing.Domain;

namespace LaserDrawing.Device;

public enum ConnectionState { Offline, Connected, Unknown }
public enum OutputState { Off, On, Unknown }

public sealed record AxisSnapshot(AxisPoint Position, bool Homed, bool Alarm, bool Moving);
public sealed record BufferSnapshot(int Capacity, int AcceptedItems, bool IsEmpty);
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

public interface IMotionController : IAsyncDisposable
{
    Task<DeviceIdentity> ConnectAsync(CancellationToken cancellationToken);
    Task<DeviceSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken);
    Task<AcceptedBlock> PreloadAsync(BufferBlock block, CancellationToken cancellationToken);
    Task StartPreloadedAsync(int blockIndex, CancellationToken cancellationToken);
    Task RequestImmediateLaserOffAsync(CancellationToken cancellationToken);
    Task CancelAndClearAsync(CancellationToken cancellationToken);
}
