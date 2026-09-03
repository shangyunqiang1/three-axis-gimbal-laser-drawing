using LaserDrawing.Device;
using LaserDrawing.Domain;

namespace LaserDrawing.Device.ZMotion;

/// <summary>Native-controller boundary. It intentionally refuses live use until a signed P0 hardware probe approves the DLL and firmware pair.</summary>
public sealed class ZMotionController : IMotionController
{
    private static InvalidOperationException NotApproved() => new("ZMotion 实机适配器未通过 P0 DLL/固件/TTL 硬件在环验证，已拒绝连接。请使用模拟器或批准的设备宿主进程。");
    public Task<DeviceIdentity> ConnectAsync(CancellationToken cancellationToken) => Task.FromException<DeviceIdentity>(NotApproved());
    public Task<DeviceSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken) => Task.FromException<DeviceSnapshot>(NotApproved());
    public Task<AcceptedBlock> PreloadAsync(BufferBlock block, CancellationToken cancellationToken) => Task.FromException<AcceptedBlock>(NotApproved());
    public Task StartPreloadedAsync(int blockIndex, CancellationToken cancellationToken) => Task.FromException(NotApproved());
    public Task RequestImmediateLaserOffAsync(CancellationToken cancellationToken) => Task.FromException(NotApproved());
    public Task CancelAndClearAsync(CancellationToken cancellationToken) => Task.FromException(NotApproved());
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
