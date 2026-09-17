using LaserDrawing.Device;
using LaserDrawing.Device.ZMotion;
using LaserDrawing.Domain;
using System.Text;
using System.Text.Json;

namespace LaserDrawing.Application.Tests;

public sealed class ZMotionControllerTests
{
    [Fact]
    public async Task Snapshot_failure_still_releases_native_handle_on_disposal()
    {
        var native = new FakeZMotionNative();
        var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        native.StatusResult = 1;
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.ReadSnapshotAsync(CancellationToken.None));
        await controller.DisposeAsync();
        Assert.Equal(new[] { "open", "close" }, native.ConnectionCalls);
    }

    [Fact]
    public async Task Reconnect_closes_failed_session_before_opening_replacement()
    {
        var native = new FakeZMotionNative();
        await using (var controller = new ZMotionController(VerifiedOptions(), native))
        {
            await controller.ConnectAsync(CancellationToken.None);
            native.StatusResult = 1;
            await Assert.ThrowsAsync<InvalidOperationException>(() => controller.ReadSnapshotAsync(CancellationToken.None));
            native.StatusResult = 0;
            await controller.ConnectAsync(CancellationToken.None);
            Assert.Equal(new[] { "open", "close", "open" }, native.ConnectionCalls);
            Assert.Equal(ConnectionState.Connected, (await controller.ReadSnapshotAsync(CancellationToken.None)).Connection);
        }
        Assert.Equal(new[] { "open", "close", "open", "close" }, native.ConnectionCalls);
    }

    private static BufferBlock SmallBlock(int index) => new(index,
        [new(new(new(0), new(0), new(0)), LaserGate.Off), new(new(new(1), new(1), new(1)), LaserGate.Off, true)], "test");

    [Fact]
    public async Task Preloaded_block_can_be_resumed_only_once()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        await controller.PreloadAsync(SmallBlock(7), CancellationToken.None);
        await controller.StartPreloadedAsync(7, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartPreloadedAsync(7, CancellationToken.None));
        Assert.Equal(1, native.MoveResumeCalls);
    }

    [Fact]
    public async Task Mismatched_block_index_cannot_resume_preloaded_motion()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        await controller.PreloadAsync(SmallBlock(7), CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartPreloadedAsync(8, CancellationToken.None));
        Assert.Equal(0, native.MoveResumeCalls);
    }

    [Fact]
    public async Task Failed_replacement_load_revokes_old_start_permission()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        await controller.PreloadAsync(SmallBlock(7), CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.PreloadAsync(new(8, [], "invalid"), CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartPreloadedAsync(7, CancellationToken.None));
        Assert.Equal(0, native.MoveResumeCalls);
    }

    [Fact]
    public async Task Uncertain_resume_is_not_retried_without_new_preload()
    {
        var native = new FakeZMotionNative { ResumeResult = 1 };
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        await controller.PreloadAsync(SmallBlock(7), CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartPreloadedAsync(7, CancellationToken.None));
        native.ResumeResult = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartPreloadedAsync(7, CancellationToken.None));
        Assert.Equal(1, native.MoveResumeCalls);
    }

    [Theory]
    [InlineData(0, 0, 2)]
    [InlineData(0, 1, 0)]
    [InlineData(0, 1, 1)]
    public async Task Duplicate_physical_axes_are_rejected_before_opening_device(int x, int a, int b)
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions() with { XAxis = x, AAxis = a, BAxis = b }, native);
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.ConnectAsync(CancellationToken.None));
        Assert.Null(native.OpenedIp);
        Assert.Equal(0, native.MoveAbsCalls);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Float_overflow_in_later_command_rejects_entire_block_before_queue_writes(int axis)
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        var zero = new AxisPoint(new(0), new(0), new(0));
        var invalid = new AxisPoint(new(axis == 0 ? double.MaxValue : 0),
            new(axis == 1 ? double.MaxValue : 0), new(axis == 2 ? -double.MaxValue : 0));
        var block = new BufferBlock(0, [new(zero, LaserGate.Off), new(invalid, LaserGate.On), new(zero, LaserGate.Off, true)], "test");
        Assert.True(block.IsValid(512)); // Domain doubles are finite, but the SDK float conversion is not.
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.PreloadAsync(block, CancellationToken.None));
        Assert.Equal(0, native.MoveAbsCalls);
        Assert.Empty(native.MoveOpValues);
    }

    [Fact]
    public async Task Float_overflow_in_sp_profile_rejects_block_before_merge_or_queue_writes()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        var zero = new AxisPoint(new(0), new(0), new(0));
        var block = new BufferBlock(0,
        [
            new(zero, LaserGate.Off),
            new(new(new(1), new(1), new(1)), LaserGate.On, SpeedProfile: new(double.MaxValue, 0, 0)),
            new(new(new(1), new(1), new(1)), LaserGate.Off, true)
        ], "invalid-sp");

        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.PreloadAsync(block, CancellationToken.None));

        Assert.Empty(native.MergeWrites);
        Assert.Equal(0, native.MoveAbsCalls + native.MoveAbsSpCalls);
        Assert.Empty(native.MoveOpValues);
    }

    [Fact]
    public void Connection_configuration_requires_a_real_ip()
    {
        Assert.False(new ZMotionOptions().IsConnectionConfigured);
        Assert.True(new ZMotionOptions { ControllerIp = "192.168.10.20" }.IsConnectionConfigured);
        Assert.True(VerifiedOptions().IsConnectionConfigured);
    }

    [Fact]
    public void Configuration_draft_round_trips_editable_kinematics()
    {
        var codec = new ZMotionConfigurationValidator();
        var draft = codec.ReadDraft(JsonSerializer.Serialize(VerifiedOptions()));
        draft.Kinematics.Version = "calibration-edit-v2";
        draft.Kinematics.LaserOffsetX = 12.5;
        draft.Kinematics.AxisOrthogonalityErrorDegrees = .75;

        var json = codec.ApplyDraft(JsonSerializer.Serialize(VerifiedOptions()), draft);
        var persisted = ZMotionOptions.Parse(json).Kinematics;

        Assert.NotNull(persisted);
        Assert.Equal("calibration-edit-v2", persisted!.Version);
        Assert.Equal(12.5, persisted.LaserOffsetX);
        Assert.Equal(.75, persisted.AxisOrthogonalityErrorDegrees);
    }

    [Fact]
    public async Task Manual_laser_output_is_available_to_engineer()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);

        await controller.RequestManualLaserOnAsync(CancellationToken.None);

        Assert.Equal(1u, native.CurrentOutputValue);
    }

    [Theory]
    [InlineData(true, 1u)]
    [InlineData(false, 0u)]
    public async Task Manual_laser_test_uses_configured_active_level_and_confirms_readback(bool activeHigh, uint expectedOutput)
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions() with
        {
            LaserActiveHigh = activeHigh
        }, native);
        await controller.ConnectAsync(CancellationToken.None);

        await controller.RequestManualLaserOnAsync(CancellationToken.None);

        Assert.Equal(expectedOutput, native.CurrentOutputValue);
        Assert.Equal(OutputState.On, (await controller.ReadSnapshotAsync(CancellationToken.None)).Laser);
        await controller.RequestImmediateLaserOffAsync(CancellationToken.None);
        Assert.Equal(OutputState.Off, (await controller.ReadSnapshotAsync(CancellationToken.None)).Laser);
    }

    [Fact]
    public async Task Manual_laser_output_can_be_set_with_a_nonempty_motion_buffer()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        await controller.PreloadAsync(SmallBlock(1), CancellationToken.None);

        await controller.RequestManualLaserOnAsync(CancellationToken.None);

        Assert.Equal(1u, native.CurrentOutputValue);
    }

    [Fact]
    public async Task Online_configuration_applies_approved_axis_profiles_without_restarting()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);

        var result = await controller.ApplyMachineConfigurationAsync(JsonSerializer.Serialize(VerifiedOptions()), CancellationToken.None);

        Assert.False(result.Reconnected);
        Assert.Equal(3, result.AppliedAxisProfiles);
        Assert.Equal(3, native.UnitsWrites.Count);
    }

    [Fact]
    public async Task Online_configuration_rejects_nonempty_motion_buffer()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        await controller.PreloadAsync(SmallBlock(1), CancellationToken.None);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            controller.ApplyMachineConfigurationAsync(JsonSerializer.Serialize(VerifiedOptions()), CancellationToken.None));

        Assert.Contains("运动缓冲", error.Message);
        Assert.Empty(native.UnitsWrites);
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
        Assert.Equal(125, snapshot.X.CommandPosition);
        Assert.Equal(.5, snapshot.X.PlannedSpeed);
        Assert.Equal(2.25, snapshot.A.Position.A.Value, 3);
        Assert.Equal(-1.5, snapshot.B.Position.B.Value, 3);
        Assert.True(snapshot.X.Homed && snapshot.A.Homed && snapshot.B.Homed);
        Assert.False(snapshot.X.Alarm || snapshot.A.Alarm || snapshot.B.Alarm);
        Assert.Equal(new AxisInputs(true, false, true, false), snapshot.X.Inputs);
        Assert.Equal(OutputState.Off, snapshot.Laser);
        Assert.True(snapshot.Buffer.IsEmpty);
        Assert.Equal(0, snapshot.Buffer.MovesBuffered);
        Assert.Equal(12.5, snapshot.Buffer.RemainingVectorDistance);
    }

    [Fact]
    public async Task Configured_motion_compiles_gate_transitions_and_resumes_preloaded_block()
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
        Assert.Equal([1], native.MergeWrites);
        Assert.Equal(0, native.MoveResumeAxis);
        Assert.Equal([0, 1, 2], native.CancelledAxes.OrderBy(x => x));
    }

    [Fact]
    public async Task Planned_segments_queue_per_move_sp_speeds_on_the_base_axis()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        var block = new BufferBlock(3,
        [
            new(new(new(0), new(0), new(0)), LaserGate.Off),
            new(new(new(10), new(2), new(-1)), LaserGate.On, SpeedProfile: new(25, 0, 12)),
            new(new(new(20), new(4), new(-2)), LaserGate.On, SpeedProfile: new(30, 12, 0)),
            new(new(new(20), new(4), new(-2)), LaserGate.Off, true)
        ], "sp-test");

        await controller.PreloadAsync(block, CancellationToken.None);

        Assert.Equal(2, native.MoveAbsSpCalls);
        Assert.Equal(2, native.MoveAbsCalls);
        Assert.Equal([(25f, 0f, 12f), (30f, 12f, 0f)], native.SpProfiles);
        Assert.Equal([1], native.MergeWrites);
    }

    [Fact]
    public async Task Configured_engineering_profiles_issue_real_homing_jog_and_stop_commands()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);

        await controller.StartHomingAsync(EngineeringAxis.X, CancellationToken.None);
        await controller.ApplyAxisProfileAsync(EngineeringAxis.X, CancellationToken.None);
        await controller.StartJogAsync(EngineeringAxis.A, 1, CancellationToken.None);
        await controller.StopAxisAsync(EngineeringAxis.A, CancellationToken.None);

        Assert.Contains((0, 50f), native.SetSpeeds);
        Assert.Contains((0, 5f), native.SetCreeps);
        Assert.Contains("DATUM_OFFSET(0) = 1.5", native.DirectCommands);
        Assert.Equal((0, 4), native.SingleDatumRequest);
        Assert.Contains((0, 100f), native.UnitsWrites);
        Assert.Contains((0, 500f), native.AccelWrites);
        Assert.Contains((0, -500f), native.ReverseLimitWrites);
        Assert.Contains((0, 500f), native.ForwardLimitWrites);
        Assert.Contains((0, 3), native.DatumInputWrites);
        Assert.Contains((0, 4), native.ForwardInputWrites);
        Assert.Contains((0, 5), native.ReverseInputWrites);
        Assert.Contains((0, 6), native.AlarmInputWrites);
        Assert.Equal((1, 1), native.SingleVmoveRequest);
        Assert.Contains(1, native.CancelledAxes);
    }

    [Fact]
    public async Task Engineering_actions_remain_rejected_when_profiles_are_missing()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions() with { Engineering = new EngineeringConfiguration() }, native);
        await controller.ConnectAsync(CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartHomingAsync(EngineeringAxis.X, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.ApplyAxisProfileAsync(EngineeringAxis.X, CancellationToken.None));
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
        Engineering = new EngineeringConfiguration
        {
            X = new EngineeringAxisProfile
            {
                Drive = new AxisDriveProfile { Units = 100, Speed = 50, Accel = 500, Decel = 500, Sramp = 1, FastDecel = 600, ReverseSoftLimit = -500, ForwardSoftLimit = 500, DatumInput = 3, ForwardLimitInput = 4, ReverseLimitInput = 5, AlarmInput = 6 },
                Homing = new AxisHomingProfile { Mode = 4, Speed = 50, Creep = 5, Offset = 1.5f },
                Jog = new AxisJogProfile { Speed = 10, StopMode = 2 }
            },
            A = new EngineeringAxisProfile
            {
                Drive = new AxisDriveProfile { Units = 100, Speed = 20, Accel = 200, Decel = 200, Sramp = 1, FastDecel = 300, ReverseSoftLimit = -90, ForwardSoftLimit = 90 },
                Homing = new AxisHomingProfile { Mode = 4, Speed = 20, Creep = 2 },
                Jog = new AxisJogProfile { Speed = 8, StopMode = 2 }
            },
            B = new EngineeringAxisProfile
            {
                Drive = new AxisDriveProfile { Units = 100, Speed = 20, Accel = 200, Decel = 200, Sramp = 1, FastDecel = 300, ReverseSoftLimit = -60, ForwardSoftLimit = 60 },
                Homing = new AxisHomingProfile { Mode = 4, Speed = 20, Creep = 2 },
                Jog = new AxisJogProfile { Speed = 8, StopMode = 2 }
            }
        },
        Kinematics = new KinematicCalibration("p0-test", SchemaVersion: 2)
    };

    private sealed class FakeZMotionNative : IZMotionNative
    {
        public string? OpenedIp { get; private set; }
        public List<string> ConnectionCalls { get; } = [];
        public int StatusResult { get; set; }
        public uint LastSetOutputValue { get; private set; } = uint.MaxValue;
        public uint CurrentOutputValue { get; private set; }
        public List<int> MoveOpValues { get; } = [];
        public int MoveAbsCalls { get; private set; }
        public int MoveAbsSpCalls { get; private set; }
        public List<(float Cruise, float Start, float End)> SpProfiles { get; } = [];
        public List<int> MergeWrites { get; } = [];
        private float _forceSpeed;
        private float _startMoveSpeed;
        private float _endMoveSpeed;
        public int MoveResumeAxis { get; private set; } = -1;
        public int MoveResumeCalls { get; private set; }
        public int ResumeResult { get; set; }
        public List<int> CancelledAxes { get; } = [];
        public List<(int Axis, float Speed)> SetSpeeds { get; } = [];
        public List<(int Axis, float Units)> UnitsWrites { get; } = [];
        public List<(int Axis, float Accel)> AccelWrites { get; } = [];
        public List<(int Axis, float Limit)> ForwardLimitWrites { get; } = [];
        public List<(int Axis, float Limit)> ReverseLimitWrites { get; } = [];
        public List<(int Axis, int Input)> DatumInputWrites { get; } = [];
        public List<(int Axis, int Input)> ForwardInputWrites { get; } = [];
        public List<(int Axis, int Input)> ReverseInputWrites { get; } = [];
        public List<(int Axis, int Input)> AlarmInputWrites { get; } = [];
        public List<(int Axis, float Creep)> SetCreeps { get; } = [];
        public List<string> DirectCommands { get; } = [];
        public (int Axis, int Mode) SingleDatumRequest { get; private set; } = (-1, -1);
        public (int Axis, int Direction) SingleVmoveRequest { get; private set; } = (-1, 0);

        public int OpenEth(string ipAddress, out IntPtr handle) { ConnectionCalls.Add("open"); OpenedIp = ipAddress; handle = new IntPtr(42); return 0; }
        public int Close(IntPtr handle) { ConnectionCalls.Add("close"); return 0; }
        public int GetMpos(IntPtr handle, int axis, ref float value) { value = axis switch { 0 => 124.5f, 1 => 2.25f, _ => -1.5f }; return 0; }
        public int GetDpos(IntPtr handle, int axis, ref float value) { value = axis switch { 0 => 125f, 1 => 2.5f, _ => -1.25f }; return 0; }
        public int GetVpSpeed(IntPtr handle, int axis, ref float value) { value = axis + .5f; return 0; }
        public int GetIfIdle(IntPtr handle, int axis, ref int value) { value = -1; return 0; }
        public int GetAxisStatus(IntPtr handle, int axis, ref int value) { value = 1; return StatusResult; }
        public int GetIn(IntPtr handle, int input, ref uint value) { value = input switch { 3 => 1u, 4 => 0u, 5 => 1u, _ => 0u }; return 0; }
        public int GetOp(IntPtr handle, int output, ref uint value) { value = CurrentOutputValue; return 0; }
        public int SetOp(IntPtr handle, int output, uint value) { LastSetOutputValue = value; CurrentOutputValue = value; return 0; }
        public int GetRemainLineBuffer(IntPtr handle, int axis, ref int value) { value = MoveAbsCalls + MoveAbsSpCalls + MoveOpValues.Count; return 0; }
        public int GetMovesBuffered(IntPtr handle, int axis, ref int value) { value = 0; return 0; }
        public int GetVectorBuffered(IntPtr handle, int axis, ref float value) { value = 12.5f; return 0; }
        public int MoveOp(IntPtr handle, int axis, int output, int value) { MoveOpValues.Add(value); return 0; }
        public int MoveAbs(IntPtr handle, int axisCount, int[] axes, float[] positions) { MoveAbsCalls++; return 0; }
        public int MoveAbsSp(IntPtr handle, int axisCount, int[] axes, float[] positions) { MoveAbsSpCalls++; SpProfiles.Add((_forceSpeed, _startMoveSpeed, _endMoveSpeed)); return 0; }
        public int SetMerge(IntPtr handle, int axis, int value) { MergeWrites.Add(value); return 0; }
        public int SetForceSpeed(IntPtr handle, int axis, float value) { _forceSpeed = value; return 0; }
        public int SetStartMoveSpeed(IntPtr handle, int axis, float value) { _startMoveSpeed = value; return 0; }
        public int SetEndMoveSpeed(IntPtr handle, int axis, float value) { _endMoveSpeed = value; return 0; }
        public int MoveResume(IntPtr handle, int axis) { MoveResumeCalls++; MoveResumeAxis = axis; return ResumeResult; }
        public int SingleCancel(IntPtr handle, int axis, int mode) { CancelledAxes.Add(axis); return 0; }
        public int SetSpeed(IntPtr handle, int axis, float speed) { SetSpeeds.Add((axis, speed)); return 0; }
        public int SetUnits(IntPtr handle, int axis, float units) { UnitsWrites.Add((axis, units)); return 0; }
        public int SetAccel(IntPtr handle, int axis, float accel) { AccelWrites.Add((axis, accel)); return 0; }
        public int SetDecel(IntPtr handle, int axis, float decel) => 0;
        public int SetSramp(IntPtr handle, int axis, float sramp) => 0;
        public int SetFastDec(IntPtr handle, int axis, float fastDecel) => 0;
        public int SetFsLimit(IntPtr handle, int axis, float limit) { ForwardLimitWrites.Add((axis, limit)); return 0; }
        public int SetRsLimit(IntPtr handle, int axis, float limit) { ReverseLimitWrites.Add((axis, limit)); return 0; }
        public int SetDatumIn(IntPtr handle, int axis, int input) { DatumInputWrites.Add((axis, input)); return 0; }
        public int SetFwdIn(IntPtr handle, int axis, int input) { ForwardInputWrites.Add((axis, input)); return 0; }
        public int SetRevIn(IntPtr handle, int axis, int input) { ReverseInputWrites.Add((axis, input)); return 0; }
        public int SetAlmIn(IntPtr handle, int axis, int input) { AlarmInputWrites.Add((axis, input)); return 0; }
        public int SetCreep(IntPtr handle, int axis, float creep) { SetCreeps.Add((axis, creep)); return 0; }
        public int DirectCommand(IntPtr handle, string command, StringBuilder response, int responseCapacity) { DirectCommands.Add(command); return 0; }
        public int SingleDatum(IntPtr handle, int axis, int mode) { SingleDatumRequest = (axis, mode); return 0; }
        public int BusDatum(IntPtr handle, uint axis, uint mode) => 0;
        public int SingleVmove(IntPtr handle, int axis, int direction) { SingleVmoveRequest = (axis, direction); return 0; }
    }
}
