using LaserDrawing.Device;
using LaserDrawing.Device.ZMotion;
using LaserDrawing.Domain;

namespace LaserDrawing.Application.Tests;

public sealed class ZMotionControllerTests
{
    [Fact]
    public void Connection_configuration_requires_both_real_ip_and_vendor_library()
    {
        Assert.False(new ZMotionOptions().IsConnectionConfigured);
        Assert.False(new ZMotionOptions { ControllerIp = "192.168.10.20" }.IsConnectionConfigured);
        Assert.True(VerifiedOptions() with { NativeLibraryPath = "C:\\Vendor\\zauxdll.dll" } is { IsConnectionConfigured: true });
    }

    [Fact]
    public async Task Connect_and_snapshot_use_real_sdk_boundary_without_simulator_fallback()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);

        var identity = await controller.ConnectAsync(CancellationToken.None);
        var snapshot = await controller.ReadSnapshotAsync(CancellationToken.None);

        Assert.Equal("ECI3428", identity.ControllerModel);
        Assert.Equal("10.2.1", identity.Firmware);
        Assert.Equal("192.168.10.20", native.OpenedIp);
        Assert.Equal(0u, native.LastSetOutputValue);
        Assert.Equal(ConnectionState.Connected, snapshot.Connection);
        Assert.Equal(124.5, snapshot.X.Position.X.Value, 3);
        Assert.Equal(2.25, snapshot.A.Position.A.Value, 3);
        Assert.Equal(-1.5, snapshot.B.Position.B.Value, 3);
        Assert.True(snapshot.X.Homed && snapshot.A.Homed && snapshot.B.Homed);
        Assert.False(snapshot.X.Alarm || snapshot.A.Alarm || snapshot.B.Alarm);
        Assert.Equal(OutputState.Off, snapshot.Laser);
        Assert.True(snapshot.Buffer.IsEmpty);
    }

    [Fact]
    public async Task Approved_motion_compiles_gate_transitions_and_resumes_preloaded_block()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        var block = new BufferBlock(
            7,
            [
                new MotionCommand(new AxisPoint(new(0), new(0), new(0)), LaserGate.Off),
                new MotionCommand(new AxisPoint(new(10), new(1), new(-1)), LaserGate.On),
                new MotionCommand(new AxisPoint(new(12), new(1.2), new(-1.2)), LaserGate.Off, true)
            ],
            "test");

        var accepted = await controller.PreloadAsync(block, CancellationToken.None);
        await controller.StartPreloadedAsync(block.Index, CancellationToken.None);
        await controller.CancelAndClearAsync(CancellationToken.None);

        Assert.Equal(3, accepted.AcceptedItems);
        Assert.Equal(3, native.MoveAbsCalls);
        Assert.Equal([1, 0], native.MoveOpValues);
        Assert.Equal(0, native.MoveResumeAxis);
        Assert.Equal([0, 1, 2], native.CancelledAxes.OrderBy(x => x));
    }

    private static ZMotionOptions VerifiedOptions() => new()
    {
        ControllerIp = "192.168.10.20",
        Firmware = "10.2.1",
        HomedStatusMask = 1,
        BufferStateVerified = true,
        ReportedLineBufferIsFreeSlots = false,
        BufferedMoveAbsRequiresResume = true,
        MotionCommandsApproved = true,
        Kinematics = new KinematicCalibration("p0-test", 1, 0, 0, 0, 1, 0, 1, 0, 0, true)
    };

    private sealed class FakeZMotionNative : IZMotionNative
    {
        public string? OpenedIp { get; private set; }
        public uint LastSetOutputValue { get; private set; } = uint.MaxValue;
        public List<int> MoveOpValues { get; } = [];
        public int MoveAbsCalls { get; private set; }
        public int MoveResumeAxis { get; private set; } = -1;
        public List<int> CancelledAxes { get; } = [];

        public int OpenEth(string ipAddress, out IntPtr handle) { OpenedIp = ipAddress; handle = new IntPtr(42); return 0; }
        public int Close(IntPtr handle) => 0;
        public int GetMpos(IntPtr handle, int axis, ref float value) { value = axis switch { 0 => 124.5f, 1 => 2.25f, _ => -1.5f }; return 0; }
        public int GetIfIdle(IntPtr handle, int axis, ref int value) { value = -1; return 0; }
        public int GetAxisStatus(IntPtr handle, int axis, ref int value) { value = 1; return 0; }
        public int GetOp(IntPtr handle, int output, ref uint value) { value = 0; return 0; }
        public int SetOp(IntPtr handle, int output, uint value) { LastSetOutputValue = value; return 0; }
        public int GetRemainLineBuffer(IntPtr handle, int axis, ref int value) { value = MoveAbsCalls + MoveOpValues.Count; return 0; }
        public int MoveOp(IntPtr handle, int axis, int output, int value) { MoveOpValues.Add(value); return 0; }
        public int MoveAbs(IntPtr handle, int axisCount, int[] axes, float[] positions) { MoveAbsCalls++; return 0; }
        public int MoveResume(IntPtr handle, int axis) { MoveResumeAxis = axis; return 0; }
        public int SingleCancel(IntPtr handle, int axis, int mode) { CancelledAxes.Add(axis); return 0; }
    }
}
