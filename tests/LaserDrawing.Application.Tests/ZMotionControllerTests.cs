using LaserDrawing.Device;
using LaserDrawing.Device.ZMotion;
using LaserDrawing.Domain;
using System.Text;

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

    [Fact]
    public async Task Approved_engineering_profiles_issue_real_homing_jog_and_stop_commands()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);

        await controller.StartHomingAsync(EngineeringAxis.X, CancellationToken.None);
        await controller.StartJogAsync(EngineeringAxis.A, 1, CancellationToken.None);
        await controller.StopAxisAsync(EngineeringAxis.A, CancellationToken.None);

        Assert.Contains((0, 50f), native.SetSpeeds);
        Assert.Contains((0, 5f), native.SetCreeps);
        Assert.Contains("DATUM_OFFSET(0) = 1.5", native.DirectCommands);
        Assert.Equal((0, 4), native.SingleDatumRequest);
        Assert.Equal((1, 1), native.SingleVmoveRequest);
        Assert.Contains(1, native.CancelledAxes);
    }

    [Fact]
    public async Task Engineering_actions_remain_rejected_without_explicit_p0_approval()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions() with { Engineering = new EngineeringConfiguration() }, native);
        await controller.ConnectAsync(CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartHomingAsync(EngineeringAxis.X, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartJogAsync(EngineeringAxis.X, 1, CancellationToken.None));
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
        Engineering = new EngineeringConfiguration
        {
            Approved = true,
            X = new EngineeringAxisProfile
            {
                Homing = new AxisHomingProfile { Mode = 4, Speed = 50, Creep = 5, Offset = 1.5f, Approved = true },
                Jog = new AxisJogProfile { Speed = 10, StopMode = 2, Approved = true }
            },
            A = new EngineeringAxisProfile
            {
                Homing = new AxisHomingProfile { Mode = 4, Speed = 20, Creep = 2, Approved = true },
                Jog = new AxisJogProfile { Speed = 8, StopMode = 2, Approved = true }
            },
            B = new EngineeringAxisProfile
            {
                Homing = new AxisHomingProfile { Mode = 4, Speed = 20, Creep = 2, Approved = true },
                Jog = new AxisJogProfile { Speed = 8, StopMode = 2, Approved = true }
            }
        },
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
        public List<(int Axis, float Speed)> SetSpeeds { get; } = [];
        public List<(int Axis, float Creep)> SetCreeps { get; } = [];
        public List<string> DirectCommands { get; } = [];
        public (int Axis, int Mode) SingleDatumRequest { get; private set; } = (-1, -1);
        public (int Axis, int Direction) SingleVmoveRequest { get; private set; } = (-1, 0);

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
        public int SetSpeed(IntPtr handle, int axis, float speed) { SetSpeeds.Add((axis, speed)); return 0; }
        public int SetCreep(IntPtr handle, int axis, float creep) { SetCreeps.Add((axis, creep)); return 0; }
        public int DirectCommand(IntPtr handle, string command, StringBuilder response, int responseCapacity) { DirectCommands.Add(command); return 0; }
        public int SingleDatum(IntPtr handle, int axis, int mode) { SingleDatumRequest = (axis, mode); return 0; }
        public int BusDatum(IntPtr handle, uint axis, uint mode) => 0;
        public int SingleVmove(IntPtr handle, int axis, int direction) { SingleVmoveRequest = (axis, direction); return 0; }
    }
}
