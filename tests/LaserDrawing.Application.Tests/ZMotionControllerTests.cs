using LaserDrawing.Device;
using LaserDrawing.Device.ZMotion;
using LaserDrawing.Domain;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace LaserDrawing.Application.Tests;

public sealed class ZMotionControllerTests
{
    [Fact]
    public async Task Idle_controller_is_force_paused_before_preload_and_resumed_once()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        Assert.Equal(-1, native.IdleValue);
        // Reproduce the real controller's rejection of the old idle-start sequence.
        Assert.Equal(1011, native.MovePause(IntPtr.Zero, 0, 0));

        await controller.PreloadAsync(SmallBlock(0), CancellationToken.None);
        Assert.Equal(3, native.LastPauseMode);
        Assert.Equal(1 << 23, native.AxisStatusValue & (1 << 23));
        Assert.Equal(2, native.MoveAbsCalls);
        Assert.Equal(0, native.MoveResumeCalls);

        await controller.StartPreloadedAsync(0, CancellationToken.None);
        Assert.Equal(1, native.MoveResumeCalls);
        Assert.Equal(0, native.AxisStatusValue & (1 << 23));
    }

    [Fact]
    public async Task Preload_waits_for_delayed_pause_feedback()
    {
        var native = new FakeZMotionNative { PauseFeedbackReadsRemaining = 3 };
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        await controller.PreloadAsync(SmallBlock(0), CancellationToken.None);
        Assert.Equal(0, native.PauseFeedbackReadsRemaining);
        Assert.Equal(2, native.MoveAbsCalls);
        Assert.Equal(0, native.MoveResumeCalls);
    }

    [Fact]
    public async Task Rejected_force_pause_does_not_upload_or_allow_start()
    {
        var native = new FakeZMotionNative { PauseResult = 1011 };
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => controller.PreloadAsync(SmallBlock(0), CancellationToken.None));
        Assert.Contains("mode=3", error.Message);
        Assert.Contains("1011", error.Message);
        Assert.Equal(0, native.MoveAbsCalls);
        Assert.Equal(0, native.MoveAbsSpCalls);
        Assert.Empty(native.MoveOpValues);
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartPreloadedAsync(0, CancellationToken.None));
        Assert.Equal(0, native.MoveResumeCalls);
    }

    [Fact]
    public async Task Streaming_prefill_and_running_append_do_not_toggle_immediate_output_or_resume_twice()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        await controller.PreloadAsync(SmallBlock(0), CancellationToken.None);
        var offWrites = native.SetOpWrites.Count;
        Assert.NotNull(await controller.TryAppendAsync(SmallBlock(1), CancellationToken.None));
        await controller.StartPreloadedAsync(0, CancellationToken.None);
        native.IdleValue = 0;
        Assert.NotNull(await controller.TryAppendAsync(SmallBlock(2), CancellationToken.None));
        Assert.Equal(offWrites, native.SetOpWrites.Count);
        Assert.Equal(1, native.MovePauseCalls);
        Assert.Equal(1, native.MoveResumeCalls);
        Assert.Equal(6, native.MoveAbsCalls);
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.TryAppendAsync(SmallBlock(2), CancellationToken.None));
        Assert.Equal(6, native.MoveAbsCalls);
    }

    [Fact]
    public async Task Streaming_full_queue_returns_null_without_writes_and_retries_once_space_is_available()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        await controller.PreloadAsync(SmallBlock(0), CancellationToken.None);
        native.ReportedLineBuffer = 508; // Fake reports occupied: two queued moves + 508 = 510.
        Assert.Null(await controller.TryAppendAsync(SmallBlock(1), CancellationToken.None));
        Assert.Equal(2, native.MoveAbsCalls);
        native.ReportedLineBuffer = 0;
        Assert.NotNull(await controller.TryAppendAsync(SmallBlock(1), CancellationToken.None));
        Assert.Equal(4, native.MoveAbsCalls);
        await controller.CancelAndClearAsync(CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.TryAppendAsync(SmallBlock(2), CancellationToken.None));
        Assert.Equal(4, native.MoveAbsCalls);
    }

    [Fact]
    public async Task Preload_refuses_unconfirmed_pause_without_queuing_motion()
    {
        var native = new FakeZMotionNative { ConfirmPause = false };
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => controller.PreloadAsync(SmallBlock(0), CancellationToken.None));
        Assert.Contains("未在 1 秒内确认", error.Message);
        Assert.Equal(0, native.MoveAbsCalls);
        Assert.Equal(0, native.MoveResumeCalls);
    }

    [Fact]
    public async Task Append_native_failure_after_partial_write_clears_and_revokes_the_stream()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        await controller.PreloadAsync(SmallBlock(0), CancellationToken.None);
        native.FailMoveAt = 4;
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.TryAppendAsync(SmallBlock(1), CancellationToken.None));
        Assert.Equal(0u, native.CurrentOutputValue);
        Assert.Contains(0, native.CancelledAxes);
        Assert.Contains(1, native.CancelledAxes);
        Assert.Contains(2, native.CancelledAxes);
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.TryAppendAsync(SmallBlock(1), CancellationToken.None));
        Assert.Equal(4, native.MoveAbsCalls);
    }

    [Fact]
    public async Task Cancel_and_clear_attempts_every_axis_even_when_one_refuses()
    {
        var native = new FakeZMotionNative { CancelFailAxis = 1 };
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => controller.CancelAndClearAsync(CancellationToken.None));

        // 一个轴失败不能跳过其余轴：三条取消指令都必须发出，错误也要保留给上层读回复核。
        Assert.Equal(new[] { 0, 1, 2 }, native.CancelledAxes);
        Assert.Contains("轴 1", error.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.TryAppendAsync(SmallBlock(0), CancellationToken.None));
    }

    [Fact]
    public async Task Fresh_idle_readback_prevents_late_append_from_restarting_an_exhausted_stream()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        await controller.PreloadAsync(SmallBlock(0), CancellationToken.None);
        await controller.StartPreloadedAsync(0, CancellationToken.None);
        native.ReportedLineBuffer = -2; // The two uploaded fake moves have been consumed.
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => controller.TryAppendAsync(SmallBlock(1), CancellationToken.None));
        Assert.Contains("耗尽", error.Message);
        Assert.Equal(2, native.MoveAbsCalls);
    }

    [Fact]
    public void Motion_configuration_uses_runtime_pause_instead_of_legacy_resume_flag()
    {
        var native = new FakeZMotionNative();
        IMotionController controller = new ZMotionController(Options() with { BufferedMoveAbsRequiresResume = false }, native);
        controller.ValidateMotionConfiguration();
        Assert.Empty(native.DirectCommands);
        Assert.Equal(0, native.MoveAbsCalls);
        Assert.Equal(0, native.MoveAbsSpCalls);
        Assert.Equal(0, native.MoveResumeCalls);
    }

    [Theory]
    [InlineData(512, 0, 0f, 0, true)]
    [InlineData(500, 0, 12f, 12, false)]
    [InlineData(512, 1, 0f, 0, false)]
    [InlineData(512, 0, 12.5f, 0, false)]
    public async Task Free_line_slots_are_not_queued_instructions(int freeSlots, int moves, float vectorDistance, int accepted, bool empty)
    {
        Assert.True(new ZMotionOptions().ReportedLineBufferIsFreeSlots);
        var native = new FakeZMotionNative { ReportedLineBuffer = freeSlots, ReportedMovesBuffered = moves, VectorBuffered = vectorDistance };
        await using var controller = new ZMotionController(Options() with { ReportedLineBufferIsFreeSlots = true }, native);
        await controller.ConnectAsync(CancellationToken.None);
        var buffer = (await controller.ReadSnapshotAsync(CancellationToken.None)).Buffer;
        Assert.True(buffer.Verified);
        Assert.Equal(accepted, buffer.AcceptedItems);
        Assert.Equal(empty, buffer.IsEmpty);
        Assert.Equal(moves, buffer.MovesBuffered);
        Assert.Equal(0, native.MoveAbsCalls);
        Assert.Equal(0, native.MoveAbsSpCalls);
    }

    [Fact]
    public async Task Buffer_reads_empty_after_a_drain_even_with_the_controllers_held_slot()
    {
        // 现场 ECI3428 实测：队列排空后（轴静止、MOVES_BUFFERED=0、VECTOR_BUFFERED=0），
        // REMAIN_LINE_BUFFER 只回到 容量-1——最后一段被 MERGE 保留。队列本身已经为空。
        var native = new FakeZMotionNative { ReportedLineBuffer = 511 };
        await using var controller = new ZMotionController(Options() with { ReportedLineBufferIsFreeSlots = true }, native);
        await controller.ConnectAsync(CancellationToken.None);
        var held = (await controller.ReadSnapshotAsync(CancellationToken.None)).Buffer;
        Assert.Equal(1, held.AcceptedItems);
        Assert.True(held.IsEmpty);

        native.ReportedMovesBuffered = 1;
        Assert.False((await controller.ReadSnapshotAsync(CancellationToken.None)).Buffer.IsEmpty);

        native.ReportedMovesBuffered = 0;
        native.VectorBuffered = 12.5f;
        Assert.False((await controller.ReadSnapshotAsync(CancellationToken.None)).Buffer.IsEmpty);

        native.VectorBuffered = 0;
        native.ReportedLineBuffer = 510; // 两个槽位被占：超过控制器排空保留量
        Assert.False((await controller.ReadSnapshotAsync(CancellationToken.None)).Buffer.IsEmpty);
    }

    [Fact]
    public async Task Soft_limits_are_read_from_the_controller_and_outrank_the_configuration()
    {
        var options = Options();
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(options, native);
        await controller.ConnectAsync(CancellationToken.None);

        var limits = controller.TryGetAxisMotionLimits(EngineeringAxis.X);

        Assert.NotNull(limits);
        Assert.True(limits!.SoftLimitsFromController);
        Assert.Equal(60, limits.ForwardSoftLimit);
        Assert.Equal(-60, limits.ReverseSoftLimit);
        Assert.Equal(500, limits.ConfiguredForwardSoftLimit);
        Assert.Equal(-500, limits.ConfiguredReverseSoftLimit);
        Assert.True(limits.LastControllerReadSucceeded);
        Assert.NotNull(limits.ControllerReadAt);
        Assert.Contains(native.DirectCommands, command => command == "?FS_LIMIT(0)");
        Assert.Contains(native.DirectCommands, command => command == "?RS_LIMIT(0)");
    }

    [Fact]
    public async Task A_controller_that_does_not_answer_keeps_the_configured_limits_in_force()
    {
        var options = Options();
        var native = new FakeZMotionNative { FailDirectCommand = true };
        await using var controller = new ZMotionController(options, native);
        await controller.ConnectAsync(CancellationToken.None);

        var limits = controller.TryGetAxisMotionLimits(EngineeringAxis.X);

        Assert.NotNull(limits);
        Assert.False(limits!.SoftLimitsFromController);
        // 读不到就退回配置里的值（本测试的 X 配置是 ±500），不会凭空放宽或收紧。
        Assert.Equal(500, limits.ForwardSoftLimit);
        Assert.Equal(-500, limits.ReverseSoftLimit);
        Assert.False(limits.LastControllerReadSucceeded);
        Assert.NotNull(limits.ControllerReadAttemptedAt);
        Assert.False(await controller.RefreshSoftLimitsAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Failed_refresh_identifies_cached_controller_limits_instead_of_calling_them_current()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(Options(), native);
        await controller.ConnectAsync(CancellationToken.None);
        native.FailDirectCommand = true;

        Assert.False(await controller.RefreshSoftLimitsAsync(CancellationToken.None));
        var limits = controller.TryGetAxisMotionLimits(EngineeringAxis.X);

        Assert.NotNull(limits);
        Assert.True(limits!.SoftLimitsFromController);
        Assert.False(limits.LastControllerReadSucceeded);
        Assert.Equal(60, limits.ForwardSoftLimit);
        Assert.NotNull(limits.ControllerReadAt);
        Assert.True(limits.ControllerReadAttemptedAt >= limits.ControllerReadAt);
    }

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
    public async Task Positioning_requires_a_homed_axis_and_dispatches_a_single_axis_move()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);

        await controller.MoveAxisToAsync(EngineeringAxis.X, 12.5, CancellationToken.None);

        Assert.Equal([(0, 12.5f)], native.SingleMoveAbsRequests);
        Assert.Equal([(0, 10f)], native.SetSpeeds);

        // A status word without the homing bit must refuse the move: positioning has no meaning without a datum.
        native.AxisStatusValue = 0;
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.MoveAxisToAsync(EngineeringAxis.X, 12.5, CancellationToken.None));

        Assert.Contains("未回零", refusal.Message);
        Assert.Single(native.SingleMoveAbsRequests);
    }

    [Fact]
    public async Task Positioning_is_refused_when_the_homing_status_bit_is_not_configured()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions() with { HomedStatusMask = 0 }, native);
        await controller.ConnectAsync(CancellationToken.None);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.MoveAxisToAsync(EngineeringAxis.X, 1, CancellationToken.None));

        Assert.Contains("未配置回零状态位", refusal.Message);
        Assert.Empty(native.SingleMoveAbsRequests);
    }

    [Fact]
    public async Task Standby_positioning_scales_ab_speeds_by_the_jog_ratio_and_caps_at_the_drive_limit()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);

        await controller.MoveAxisToAsync(EngineeringAxis.X, 12.5, 25, keepLaserState: false, CancellationToken.None);
        await controller.MoveAxisToAsync(EngineeringAxis.A, 5, 25, keepLaserState: false, CancellationToken.None);
        await controller.MoveAxisToAsync(EngineeringAxis.B, -5, 12, keepLaserState: false, CancellationToken.None);

        // X 直接用待机动作速度；A/B 按各自点动速度与 X 点动速度的配置比例（8/10）缩放，并以驱动速度上限封顶。
        Assert.Equal([(0, 25f), (1, 20f), (2, 9.6f)], native.SetSpeeds);

        var invalid = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => controller.MoveAxisToAsync(EngineeringAxis.X, 1, 0, keepLaserState: false, CancellationToken.None));
        Assert.Contains("待机动作速度", invalid.Message);
        Assert.Equal(3, native.SetSpeeds.Count);
    }

    [Fact]
    public async Task Multi_axis_positioning_dispatches_all_targets_after_one_idle_check()
    {
        var native = new FakeZMotionNative { MarkMovingAfterSingleMoveAbs = true };
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);

        await controller.MoveAxesToAsync(new Dictionary<EngineeringAxis, double>
        {
            [EngineeringAxis.X] = 12.5,
            [EngineeringAxis.A] = 5,
            [EngineeringAxis.B] = -5
        }, 25, keepLaserState: false, CancellationToken.None);

        Assert.Equal([(0, 12.5f), (1, 5f), (2, -5f)], native.SingleMoveAbsRequests);
        Assert.Equal([(0, 25f), (1, 20f), (2, 20f)], native.SetSpeeds);
    }

    [Fact]
    public async Task Standby_positioning_with_keep_laser_leaves_the_ttl_output_untouched()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);

        var writesBefore = native.SetOpWrites.Count;
        await controller.MoveAxisToAsync(EngineeringAxis.X, 12.5, 25, keepLaserState: true, CancellationToken.None);
        Assert.Equal(writesBefore, native.SetOpWrites.Count);
        Assert.Equal([(0, 12.5f)], native.SingleMoveAbsRequests);

        // 默认定位保持先关光的兜底：keepLaserState=false 时写入 TTL 关闭。
        await controller.MoveAxisToAsync(EngineeringAxis.X, 13.5, 25, keepLaserState: false, CancellationToken.None);
        Assert.True(native.SetOpWrites.Count > writesBefore);
        Assert.Contains(native.SetOpWrites, write => write.Value == 0u);
    }

    [Fact]
    public async Task Jog_uses_the_operator_budget_so_a_missing_configured_one_is_not_a_refusal()
    {
        var baseline = VerifiedOptions();
        var withoutBudget = baseline with
        {
            Engineering = baseline.Engineering! with
            {
                X = baseline.Engineering!.X! with { Jog = new AxisJogProfile { Speed = 10, StopMode = 2 } }
            }
        };
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(withoutBudget, native);
        await controller.ConnectAsync(CancellationToken.None);

        await controller.StartJogAsync(EngineeringAxis.X, 2.5, CancellationToken.None);
        await controller.StartJogAsync(EngineeringAxis.X, -0.4, CancellationToken.None);

        Assert.Equal([(0, 10f), (0, 10f)], native.SetSpeeds);
        Assert.Equal(0, controller.TryGetAxisMotionLimits(EngineeringAxis.X)!.MaxJogDistance, 3);

        // The operator's step is the offset the controller is told to travel, in both directions. It is what bounds
        // one press: the axis decelerates into it, so no readback timing can extend the move past the step.
        Assert.Equal([(0, 2.5f), (0, -0.4f)], native.SingleMoveRequests);
        // The unbounded continuous move is gone: a press that is never noticed by the readback still stops itself.
        Assert.Equal((-1, 0), native.SingleVmoveRequest);
    }

    [Fact]
    public async Task A_negative_configured_max_step_distance_is_refused_before_any_motion()
    {
        var baseline = VerifiedOptions();
        var invalidBudget = baseline with
        {
            Engineering = baseline.Engineering! with
            {
                X = baseline.Engineering!.X! with { Jog = new AxisJogProfile { Speed = 10, StopMode = 2, MaxDistance = -1 } }
            }
        };
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(invalidBudget, native);
        await controller.ConnectAsync(CancellationToken.None);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.StartJogAsync(EngineeringAxis.X, 1.0, CancellationToken.None));

        Assert.Contains("不得为负", refusal.Message);
        Assert.Contains("engineering.x.jog.maxDistance", refusal.Message);
        Assert.Empty(native.SetSpeeds);
    }

    [Fact]
    public async Task Travel_limits_mirror_the_configured_budget_and_treat_zero_soft_limits_as_unconfigured()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);

        var limits = controller.TryGetAxisMotionLimits(EngineeringAxis.X);

        Assert.NotNull(limits);
        Assert.Equal(20, limits!.MaxJogDistance, 3);
        Assert.Equal(500, limits.ForwardSoftLimit);
        Assert.Equal(-500, limits.ReverseSoftLimit);

        var baseline = VerifiedOptions();
        var withoutSoftLimits = baseline with
        {
            Engineering = baseline.Engineering! with
            {
                X = baseline.Engineering!.X! with
                {
                    Drive = baseline.Engineering!.X!.Drive! with { ForwardSoftLimit = 0, ReverseSoftLimit = 0 }
                }
            }
        };
        await using var unconfigured = new ZMotionController(withoutSoftLimits, native);
        var reported = unconfigured.TryGetAxisMotionLimits(EngineeringAxis.X);

        Assert.NotNull(reported);
        Assert.Null(reported!.ForwardSoftLimit);
        Assert.Null(reported.ReverseSoftLimit);
    }

    [Fact]
    public void Editing_the_machine_configuration_keeps_the_jog_travel_budget()
    {
        var codec = new ZMotionConfigurationValidator();
        var json = JsonSerializer.Serialize(VerifiedOptions());

        var edited = codec.ApplyDraft(json, codec.ReadDraft(json));

        // The editor does not expose axis parameters, so a save must not drop the budget it never showed.
        Assert.Equal(20, ZMotionOptions.Parse(edited).Engineering!.X!.Jog!.MaxDistance, 3);
        Assert.Equal(20, ZMotionOptions.Parse(edited).Engineering!.A!.Jog!.MaxDistance, 3);
    }

    [Fact]
    public async Task Homing_and_jog_stay_available_before_the_motion_gates_are_frozen()
    {
        // Product decision (2026-09-19): an unfrozen configuration must not block commissioning moves —
        // homing and jog are how the machine is inspected — while drawing stays refused.
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(Options(bufferStateVerified: false), native);
        await controller.ConnectAsync(CancellationToken.None);

        await controller.StartHomingAsync(EngineeringAxis.X, CancellationToken.None);
        await controller.StartJogAsync(EngineeringAxis.X, -1.0, CancellationToken.None);

        var block = new BufferBlock(0,
        [
            new MotionCommand(new AxisPoint(new Millimeters(0), new Degrees(0), new Degrees(0)), LaserGate.Off),
            new MotionCommand(new AxisPoint(new Millimeters(1), new Degrees(0), new Degrees(0)), LaserGate.Off, true)
        ], "unfrozen");
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => controller.PreloadAsync(block, CancellationToken.None));
        Assert.Contains("真实运动配置不完整", refusal.Message);
    }

    [Fact]
    public async Task Homing_and_jog_are_still_refused_while_an_axis_moves_or_the_queue_is_known_full()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);

        native.ReportedLineBuffer = 3;
        var queued = await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartHomingAsync(EngineeringAxis.X, CancellationToken.None));
        Assert.Contains("运动缓冲不为空", queued.Message);
        Assert.DoesNotContain(native.DirectCommands, command => command.Contains("DATUM_OFFSET"));

        native.ReportedLineBuffer = 0;
        native.IdleValue = 0;
        var moving = await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartJogAsync(EngineeringAxis.X, 1.0, CancellationToken.None));
        Assert.Contains("三轴仍在运动", moving.Message);
        Assert.Empty(native.SetSpeeds);
    }

    [Fact]
    public async Task Unverified_buffer_semantics_are_reported_as_unverified_without_a_fake_item_count()
    {
        var options = Options(bufferStateVerified: false);
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(options, native);
        await controller.ConnectAsync(CancellationToken.None);

        var buffer = (await controller.ReadSnapshotAsync(CancellationToken.None)).Buffer;

        Assert.False(buffer.Verified);
        Assert.False(buffer.IsEmpty);      // conservative: motion gates must not assume an empty queue
        Assert.Equal(0, buffer.AcceptedItems);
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
    public async Task Bulk_upload_is_probed_once_and_batches_moves_and_parameters()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        var block = new BufferBlock(0,
        [
            new(new(new(0), new(0), new(0)), LaserGate.Off),
            ..Enumerable.Range(1, 12).Select(i => new MotionCommand(
                new(new(i), new(i * .5), new(-i * 2)), LaserGate.Off,
                SpeedProfile: new(25, 0, 0, Acceleration: 120))),
            new(new(new(12), new(6), new(-24)), LaserGate.Off, true),
        ], "bulk-batching");

        await controller.PreloadAsync(block, CancellationToken.None);

        // 探测恰好一次：两行 MERGE 写 + 一次读回，且发生在任何轨迹批量之前。
        var probe = Assert.Single(native.DirectCommands, command => command.StartsWith("MERGE(", StringComparison.Ordinal));
        Assert.Equal($"MERGE(0)=0\nMERGE(0)=1", probe);
        Assert.Equal(1, native.DirectCommands.Count(command => command == "?MERGE(0)"));
        // 全部 12 条 SP 亮光空移进入批量串：BASE 开头、参数行在 MOVEABSSP 之前。
        var bulk = native.DirectCommands.Where(command => command.Contains("MOVEABSSP(", StringComparison.Ordinal)).ToList();
        Assert.Equal(12, native.MoveAbsSpCalls);
        Assert.All(bulk, command => Assert.StartsWith("BASE(0,1,2)\n", command));
        Assert.All(bulk, command => Assert.True(command.Length <= 768, $"chunk too large: {command.Length}"));
        Assert.Contains(bulk, command => command.Contains("FORCE_SPEED(0)=25", StringComparison.Ordinal));
        Assert.Contains(bulk, command => command.Contains("MOVE_PARA(ACCEL,0,120) axis(0)", StringComparison.Ordinal));
        // 门控转换不走批量：块内只有首尾关光，没有 MOVE_OP（无亮光段）。
        Assert.Empty(native.MoveOpValues);
    }

    [Fact]
    public async Task Bulk_upload_probe_failure_falls_back_to_single_command_upload_for_the_connection()
    {
        var native = new FakeZMotionNative { FailDirectCommandWhenContains = "MERGE(" };
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        await controller.PreloadAsync(SmallBlock(0), CancellationToken.None);

        Assert.Equal(2, native.MoveAbsCalls); // 回退后与单发路径完全一致
        Assert.DoesNotContain(native.DirectCommands, command => command.Contains("MOVEABS(", StringComparison.Ordinal) && command.Contains('\n'));
    }

    [Fact]
    public async Task Bulk_upload_disabled_by_option_skips_probe_and_batches()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions() with { StreamingBulkUploadEnabled = false }, native);
        await controller.ConnectAsync(CancellationToken.None);
        await controller.PreloadAsync(SmallBlock(0), CancellationToken.None);

        Assert.Equal(2, native.MoveAbsCalls);
        Assert.DoesNotContain(native.DirectCommands, command => command.StartsWith("MERGE(", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Bulk_upload_respects_the_configured_byte_budget_per_transaction()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions() with { StreamingBulkChunkBytes = 128 }, native);
        await controller.ConnectAsync(CancellationToken.None);
        var block = new BufferBlock(0,
        [
            new(new(new(0), new(0), new(0)), LaserGate.Off),
            ..Enumerable.Range(1, 20).Select(i => new MotionCommand(new(new(i), new(i * .5), new(-i * 2)), LaserGate.Off, true)),
        ], "bulk-budget");

        await controller.PreloadAsync(block, CancellationToken.None);

        var bulk = native.DirectCommands.Where(command => command.Contains("MOVEABS(", StringComparison.Ordinal)).ToList();
        Assert.True(bulk.Count > 1, "小字节预算必须切成多个事务");
        Assert.All(bulk, command => Assert.True(command.Length <= 128, $"chunk too large: {command.Length}"));
        Assert.All(bulk, command => Assert.StartsWith("BASE(0,1,2)\n", command));
        Assert.Equal(21, native.MoveAbsCalls); // 引入空移 + 20 条轮廓段
    }

    [Fact]
    public async Task Bulk_upload_failure_mid_chunk_aborts_the_streaming_session()
    {
        var native = new FakeZMotionNative { FailMoveAt = 3 };
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        var block = new BufferBlock(0,
        [
            new(new(new(0), new(0), new(0)), LaserGate.Off),
            ..Enumerable.Range(1, 8).Select(i => new MotionCommand(new(new(i), new(i * .5), new(-i * 2)), LaserGate.Off, true)),
        ], "bulk-failure");

        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.PreloadAsync(block, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.TryAppendAsync(SmallBlock(1), CancellationToken.None));
    }

    [Fact]
    public void Bulk_chunk_byte_budget_is_validated()
    {
        Assert.Throws<InvalidOperationException>(() => (VerifiedOptions() with { StreamingBulkChunkBytes = 100 }).ValidateForConnection());
        Assert.Throws<InvalidOperationException>(() => (VerifiedOptions() with { StreamingBulkChunkBytes = 1001 }).ValidateForConnection());
    }

    [Fact]
    public async Task Preload_streams_move_delay_after_each_gate_transition()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        var point = new AxisPoint(new(0), new(0), new(0));
        var block = new BufferBlock(0,
        [
            new MotionCommand(point, LaserGate.Off),
            new MotionCommand(point, LaserGate.On) { GateDelayMs = 10 },
            new MotionCommand(point, LaserGate.On),
            new MotionCommand(point, LaserGate.Off, true) { GateDelayMs = 20 }
        ], "delay-block");

        await controller.PreloadAsync(block, CancellationToken.None);

        // 顺序严格为：开光 MOVE_OP → MOVE_DELAY 10 → 亮光运动…；关光 MOVE_OP → MOVE_DELAY 20 → 空移。
        // 连续亮光命令之间没有第二次等待。
        Assert.Equal(["move", "op:1", "delay:10", "move", "move", "op:0", "delay:20", "move"], native.StreamingCallOrder);
        Assert.Equal([(0, 10), (0, 20)], native.MoveDelayWrites);
    }

    /// <summary>
    /// 关光引入的终点就是绘制起点：队列里必须是「引入段末段运动 → 位置同步开光(MOVE_OP) → 首段亮光运动」，
    /// 中间不插入零长度停车运动，也不提前开光；开光等待为 0 时不下发 MOVE_DELAY。
    /// </summary>
    [Fact]
    public async Task Lead_in_block_opens_the_laser_at_the_drawing_start_without_a_stop()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        var origin = new AxisPoint(new(0), new(0), new(0));
        var transition = new AxisPoint(new(5), new(0), new(0));
        var start = new AxisPoint(new(6), new(0), new(0));
        var end = new AxisPoint(new(8), new(0), new(0));
        var block = new BufferBlock(0,
        [
            new MotionCommand(transition, LaserGate.Off) { SpeedProfile = new(300, 0, 0) },
            new MotionCommand(start, LaserGate.Off)
            {
                IsLeadIn = true,
                SpeedProfile = new(20, 0, 12)
            },
            new MotionCommand(end, LaserGate.On) { SpeedProfile = new(20, 12, 0) },
            new MotionCommand(end, LaserGate.Off, true) { GateDelayMs = 20 }
        ], "lead-in-block");

        Assert.True(block.IsValid(512));
        await controller.PreloadAsync(block, CancellationToken.None);

        Assert.Equal(["move", "move", "op:1", "move", "op:0", "delay:20", "move"], native.StreamingCallOrder);
        Assert.Equal([(0, 20)], native.MoveDelayWrites);
        // 引入段末段与首段亮光的结点速度一致：纸面连续、无零长度停车指令。
        Assert.Equal(12, native.SpProfiles[1].End, 6);
        Assert.Equal(12, native.SpProfiles[2].Start, 6);
    }

    [Fact]
    public async Task Move_delay_failure_aborts_the_streaming_session_and_forces_the_laser_off()
    {
        var native = new FakeZMotionNative { MoveDelayResult = 7 };
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        var point = new AxisPoint(new(0), new(0), new(0));
        var block = new BufferBlock(0,
        [
            new MotionCommand(point, LaserGate.Off),
            new MotionCommand(point, LaserGate.On) { GateDelayMs = 10 },
            new MotionCommand(point, LaserGate.Off, true) { GateDelayMs = 20 }
        ], "failing-delay");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.PreloadAsync(block, CancellationToken.None));

        // 延时接口失败不能忽略后继续画图：进入现有的中止、关光与清缓冲处理。
        Assert.Contains("ZAux_Direct_MoveDelay", error.Message);
        Assert.Contains(native.SetOpWrites, write => write.Value == 0u);
        Assert.Equal(new[] { 0, 1, 2 }, native.CancelledAxes.Distinct().OrderBy(axis => axis).ToArray());
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.TryAppendAsync(SmallBlock(1), CancellationToken.None));
    }

    [Fact]
    public async Task Streaming_block_rejects_out_of_range_gate_delay()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        var point = new AxisPoint(new(0), new(0), new(0));
        var block = new BufferBlock(0,
        [
            new MotionCommand(point, LaserGate.Off),
            new MotionCommand(point, LaserGate.On) { GateDelayMs = Recipe.MaxLaserDelayMs + 1 },
            new MotionCommand(point, LaserGate.Off, true)
        ], "bad-delay");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.PreloadAsync(block, CancellationToken.None));

        Assert.Contains("整数毫秒", error.Message);
        Assert.Empty(native.MoveDelayWrites);
    }

    [Fact]
    public async Task Apply_laser_configuration_rejects_out_of_range_gate_delays()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);

        var onError = await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.ApplyLaserConfigurationAsync(0, true, -1, 0, CancellationToken.None));
        var offError = await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.ApplyLaserConfigurationAsync(0, true, 0, Recipe.MaxLaserDelayMs + 1, CancellationToken.None));

        Assert.Contains("开光等待时间", onError.Message);
        Assert.Contains("关光等待时间", offError.Message);
    }

    [Fact]
    public async Task Gate_delays_are_identical_for_low_active_level_mapping()
    {
        // 逻辑开关等待与电平映射正交：低电平有效时 MOVE_OP 的输出值翻转，等待的位置和次数不变。
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions() with { LaserActiveHigh = false }, native);
        await controller.ConnectAsync(CancellationToken.None);
        var point = new AxisPoint(new(0), new(0), new(0));
        var block = new BufferBlock(0,
        [
            new MotionCommand(point, LaserGate.Off),
            new MotionCommand(point, LaserGate.On) { GateDelayMs = 10 },
            new MotionCommand(point, LaserGate.Off, true) { GateDelayMs = 20 }
        ], "low-active-delay");

        await controller.PreloadAsync(block, CancellationToken.None);

        Assert.Equal(["move", "op:0", "delay:10", "move", "op:1", "delay:20", "move"], native.StreamingCallOrder);
        Assert.Equal([0, 1], native.MoveOpValues);
    }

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
    public void Configuration_draft_round_trips_the_per_axis_jog_direction()
    {
        var codec = new ZMotionConfigurationValidator();
        var baseline = VerifiedOptions();
        var draft = codec.ReadDraft(JsonSerializer.Serialize(baseline));
        Assert.All(draft.Axes, axis => Assert.False(axis.JogDirectionInverted));

        draft.Axes.Single(axis => axis.AxisName == "B").JogDirectionInverted = true;
        var json = codec.ApplyDraft(JsonSerializer.Serialize(baseline), draft);

        var persisted = ZMotionOptions.Parse(json);
        Assert.False(persisted.Engineering!.X!.Jog!.InvertDirection);
        Assert.False(persisted.Engineering!.A!.Jog!.InvertDirection);
        Assert.True(persisted.Engineering!.B!.Jog!.InvertDirection);
        // The rest of the jog profile survives the edit, so the direction cannot silently drop the budget.
        Assert.Equal(baseline.Engineering!.B!.Jog!.MaxDistance, persisted.Engineering!.B!.Jog!.MaxDistance, 3);
    }

    [Fact]
    public async Task Reported_limits_carry_the_configured_jog_direction_and_an_edit_reaches_the_next_press()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);

        Assert.False(controller.TryGetAxisMotionLimits(EngineeringAxis.B)!.JogDirectionInverted);

        await controller.ApplyJogDirectionsAsync(
            new Dictionary<EngineeringAxis, bool>
            {
                [EngineeringAxis.X] = false,
                [EngineeringAxis.A] = false,
                [EngineeringAxis.B] = true
            },
            CancellationToken.None);

        Assert.True(controller.TryGetAxisMotionLimits(EngineeringAxis.B)!.JogDirectionInverted);
        Assert.False(controller.TryGetAxisMotionLimits(EngineeringAxis.X)!.JogDirectionInverted);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.ApplyJogDirectionsAsync(
                new Dictionary<EngineeringAxis, bool> { [EngineeringAxis.X] = true },
                CancellationToken.None));
        Assert.Contains("A 轴点动方向必须给出取值", refusal.Message);
    }

    [Fact]
    public void Configuration_draft_round_trips_the_packing_position()
    {
        var codec = new ZMotionConfigurationValidator();
        var baseline = VerifiedOptions() with { PackingPositionX = 12.5, PackingPositionA = -3.25, PackingPositionB = 8 };
        var draft = codec.ReadDraft(JsonSerializer.Serialize(baseline));
        Assert.Equal(12.5, draft.PackingPositionX);
        Assert.Equal(-3.25, draft.PackingPositionA);
        Assert.Equal(8, draft.PackingPositionB);

        // 清空一个分量后保存：未配置的分量原样保留为 null，操作员「到打包位置」会明确拒绝。
        draft.PackingPositionB = null;
        var json = codec.ApplyDraft(JsonSerializer.Serialize(baseline), draft);
        var persisted = ZMotionOptions.Parse(json);
        Assert.Equal(12.5, persisted.PackingPositionX);
        Assert.Equal(-3.25, persisted.PackingPositionA);
        Assert.Null(persisted.PackingPositionB);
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
    public async Task Laser_configuration_switches_output_and_polarity_without_restarting()
    {
        var options = VerifiedOptions();
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(options, native);
        await controller.ConnectAsync(CancellationToken.None);

        await controller.ApplyLaserConfigurationAsync(6, activeHigh: false, 0, 0, CancellationToken.None);

        Assert.Contains(native.SetOpWrites, write => write.Output == options.LaserOutput && write.Value == 0u);
        Assert.Contains(native.SetOpWrites, write => write.Output == 6 && write.Value == 1u);
        Assert.Equal(OutputState.Off, (await controller.ReadSnapshotAsync(CancellationToken.None)).Laser);
        Assert.Empty(native.UnitsWrites);
    }

    [Fact]
    public async Task Connect_and_snapshot_use_real_sdk_boundary_without_simulator_fallback()
    {
        var native = new FakeZMotionNative { VectorBuffered = 12.5f };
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
        Assert.False(snapshot.Buffer.IsEmpty); // 剩余矢量 12.5 超出排空容差：队列不能按空处理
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
        Assert.Empty(native.MoveParaWrites);
        Assert.Equal([1], native.MergeWrites);
    }

    [Fact]
    public async Task Local_dynamic_segment_queues_limited_acceleration_then_restores_distinct_controller_values()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        var block = new BufferBlock(3,
        [
            new(new(new(0), new(0), new(0)), LaserGate.Off),
            new(new(new(10), new(2), new(-1)), LaserGate.On, SpeedProfile: new(25, 0, 0, Acceleration: 120)),
            new(new(new(10), new(2), new(-1)), LaserGate.Off, true)
        ], "local-acceleration-test");

        await controller.PreloadAsync(block, CancellationToken.None);

        Assert.Equal(12, block.ControllerInstructionCount); // 3 MOVE + 2 gates + 4 MovePara + 3 SP parameters
        Assert.Equal(
        [
            (0u, "ACCEL", 0u, 120f),
            (0u, "DECEL", 0u, 120f),
            (0u, "ACCEL", 0u, 1000f),
            (0u, "DECEL", 0u, 900f)
        ], native.MoveParaWrites);
        Assert.Equal(
        [
            "move", "op:1", "para:ACCEL:120", "para:DECEL:120", "move",
            "op:0", "para:ACCEL:1000", "para:DECEL:900", "move"
        ], native.StreamingCallOrder);
    }

    [Fact]
    public async Task Adjacent_local_segments_share_acceleration_commands_and_restore_before_ordinary_motion()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        var block = new BufferBlock(3,
        [
            new(new(new(0), new(0), new(0)), LaserGate.Off),
            new(new(new(10), new(2), new(-1)), LaserGate.On, SpeedProfile: new(25, 0, 12, Acceleration: 120)),
            new(new(new(20), new(4), new(-2)), LaserGate.On, SpeedProfile: new(25, 12, 0, Acceleration: 120)),
            new(new(new(20), new(4), new(-2)), LaserGate.Off, true)
        ], "adjacent-local-acceleration-test");

        await controller.PreloadAsync(block, CancellationToken.None);

        Assert.Equal(16, block.ControllerInstructionCount); // 4 MOVE + 2 gates + 4 MovePara + 6 SP parameters
        Assert.Equal(4, native.MoveParaWrites.Count);
        Assert.Equal(
        [
            "move", "op:1", "para:ACCEL:120", "para:DECEL:120", "move", "move",
            "op:0", "para:ACCEL:1000", "para:DECEL:900", "move"
        ], native.StreamingCallOrder);
    }

    [Fact]
    public async Task Changing_local_acceleration_queues_only_the_new_value_before_the_next_segment()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        var block = new BufferBlock(3,
        [
            new(new(new(0), new(0), new(0)), LaserGate.Off),
            new(new(new(10), new(2), new(-1)), LaserGate.On, SpeedProfile: new(25, 0, 12, Acceleration: 120)),
            new(new(new(20), new(4), new(-2)), LaserGate.On, SpeedProfile: new(20, 12, 0, Acceleration: 80)),
            new(new(new(20), new(4), new(-2)), LaserGate.Off, true)
        ], "changing-local-acceleration-test");

        await controller.PreloadAsync(block, CancellationToken.None);

        Assert.Equal(18, block.ControllerInstructionCount);
        Assert.Equal(
        [
            (0u, "ACCEL", 0u, 120f), (0u, "DECEL", 0u, 120f),
            (0u, "ACCEL", 0u, 80f), (0u, "DECEL", 0u, 80f),
            (0u, "ACCEL", 0u, 1000f), (0u, "DECEL", 0u, 900f)
        ], native.MoveParaWrites);
    }

    [Fact]
    public async Task Streaming_capacity_reserves_sp_parameters_before_appending_a_local_slowdown_block()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions() with { BufferCapacity = 24 }, native);
        await controller.ConnectAsync(CancellationToken.None);
        BufferBlock Block(int index) => new(index,
        [
            new(new(new(0), new(0), new(0)), LaserGate.Off),
            new(new(new(10), new(2), new(-1)), LaserGate.On, SpeedProfile: new(25, 0, 0, Acceleration: 120)),
            new(new(new(10), new(2), new(-1)), LaserGate.Off, true)
        ], $"local-capacity-{index}");

        await controller.PreloadAsync(Block(0), CancellationToken.None);
        var appended = await controller.TryAppendAsync(Block(1), CancellationToken.None);

        Assert.Null(appended);
        Assert.Equal(12, native.ReportedLineBuffer + native.MoveAbsCalls + native.MoveAbsSpCalls +
            native.MoveOpValues.Count + native.MoveDelayWrites.Count + native.MoveParaWrites.Count + native.SpParameterWrites);
        Assert.Equal(1, native.MoveAbsSpCalls);
    }

    [Fact]
    public async Task Cancel_after_local_dynamic_segment_restores_controller_baseline_when_axes_are_idle()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        var block = new BufferBlock(3,
        [
            new(new(new(0), new(0), new(0)), LaserGate.Off),
            new(new(new(10), new(2), new(-1)), LaserGate.On, SpeedProfile: new(25, 0, 0, Acceleration: 120)),
            new(new(new(10), new(2), new(-1)), LaserGate.Off, true)
        ], "local-acceleration-cancel-test");
        await controller.PreloadAsync(block, CancellationToken.None);

        await controller.CancelAndClearAsync(CancellationToken.None);

        Assert.Contains((0, 1000f), native.AccelWrites);
        Assert.Contains((0, 900f), native.DecelWrites);
    }

    [Fact]
    public async Task Failed_local_acceleration_restore_blocks_next_preload()
    {
        var native = new FakeZMotionNative { SetDecelResult = 7 };
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        var block = new BufferBlock(3,
        [
            new(new(new(0), new(0), new(0)), LaserGate.Off),
            new(new(new(10), new(2), new(-1)), LaserGate.On, SpeedProfile: new(25, 0, 0, Acceleration: 120)),
            new(new(new(10), new(2), new(-1)), LaserGate.Off, true)
        ], "local-acceleration-restore-fail-test");
        await controller.PreloadAsync(block, CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.CancelAndClearAsync(CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.PreloadAsync(SmallBlock(4), CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartJogAsync(EngineeringAxis.X, 1, CancellationToken.None));
    }

    [Fact]
    public async Task Dynamic_profile_refresh_during_local_segment_keeps_pre_segment_x_acceleration()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        var block = new BufferBlock(3,
        [
            new(new(new(0), new(0), new(0)), LaserGate.Off),
            new(new(new(10), new(2), new(-1)), LaserGate.On, SpeedProfile: new(25, 0, 0, Acceleration: 120)),
            new(new(new(10), new(2), new(-1)), LaserGate.Off, true)
        ], "local-acceleration-refresh-test");
        await controller.PreloadAsync(block, CancellationToken.None);
        native.DynamicProfiles[0] = (575, 120, 120); // model the temporary value visible while the queued segment runs

        Assert.True(await controller.RefreshSoftLimitsAsync(CancellationToken.None));

        Assert.Equal(1000, controller.TryGetDynamicProfile(EngineeringAxis.X)!.Accel);
    }

    [Fact]
    public async Task Local_acceleration_upload_failure_cancels_all_axes_and_preserves_pending_restore_after_cancel_failure()
    {
        var native = new FakeZMotionNative { MoveParaResult = 7, CancelFailAxis = 1 };
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        var block = new BufferBlock(0,
        [
            new(new(new(0), new(0), new(0)), LaserGate.Off),
            new(new(new(10), new(2), new(-1)), LaserGate.On, SpeedProfile: new(25, 0, 0, Acceleration: 120)),
            new(new(new(10), new(2), new(-1)), LaserGate.Off, true)
        ], "failed-local-upload");
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.PreloadAsync(block, CancellationToken.None));
        Assert.Contains(0, native.CancelledAxes);
        Assert.Contains(1, native.CancelledAxes);
        Assert.Contains(2, native.CancelledAxes);
        Assert.Empty(native.AccelWrites);
        Assert.Empty(native.DecelWrites);
        Assert.Equal(0u, native.LastSetOutputValue);
        native.CancelFailAxis = -1;
        await controller.CancelAndClearAsync(CancellationToken.None);
        Assert.Contains((0, 1000f), native.AccelWrites);
        Assert.Contains((0, 900f), native.DecelWrites);
    }

    [Theory]
    [InlineData(1e-100)]
    [InlineData(1e100)]
    public async Task Unrepresentable_local_acceleration_is_rejected_before_buffer_upload(double acceleration)
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        var block = new BufferBlock(0,
        [
            new(new(new(0), new(0), new(0)), LaserGate.Off),
            new(new(new(10), new(2), new(-1)), LaserGate.On, SpeedProfile: new(25, 0, 0, acceleration)),
            new(new(new(10), new(2), new(-1)), LaserGate.Off, true)
        ], "unrepresentable-local-acceleration");
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.PreloadAsync(block, CancellationToken.None));
        Assert.Empty(native.MoveParaWrites);
        Assert.Equal(0, native.MoveAbsCalls + native.MoveAbsSpCalls);
    }

    [Fact]
    public async Task Corner_fidelity_zero_junction_speeds_are_uploaded_to_native_sp_moves()
    {
        var planner = new TrajectoryPlanner(new CalibratedKinematicsModel(
            new("corner-upload", SchemaVersion: 2, LaserOffsetZ: 55),
            new SoftLimits(new(-100), new(200), new(-60), new(60), new(-40), new(40))));
        var plan = planner.Plan([new(new(0), new(0)), new(new(40), new(0)), new(new(40), new(40))],
            new(new(1000), new(0), new(210), new(297), new(75), new(0), "corner-upload"),
            new Recipe("corner-upload", 200, .2) { PreserveCorners = true });
        var block = Assert.Single(plan.Blocks);
        var expected = block.Commands.Where(c => c.SpeedProfile is not null).Select(c => c.SpeedProfile!).ToArray();
        Assert.Contains(expected.SkipLast(1), p => p.EndSpeed == 0);
        Assert.Contains(expected.Skip(1), p => p.StartSpeed == 0);
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        await controller.PreloadAsync(block, CancellationToken.None);
        // 批量路径的速度参数经 %f 六位小数字符串往返（与 zauxdll 的真实下发一致），逐项按 1e-4 容差比较。
        var expectedProfiles = expected.Select(p => ((float)p.CruiseSpeed, (float)p.StartSpeed, (float)p.EndSpeed)).ToArray();
        Assert.Equal(expectedProfiles.Length, native.SpProfiles.Count);
        Assert.All(expectedProfiles.Zip(native.SpProfiles), pair =>
        {
            var (want, got) = pair;
            Assert.True(MathF.Abs(want.Item1 - got.Item1) <= 1e-4, $"cruise {want.Item1:R} vs {got.Item1:R}");
            Assert.True(MathF.Abs(want.Item2 - got.Item2) <= 1e-4, $"start {want.Item2:R} vs {got.Item2:R}");
            Assert.True(MathF.Abs(want.Item3 - got.Item3) <= 1e-4, $"end {want.Item3:R} vs {got.Item3:R}");
        });
        var cornerAcceleration = block.Commands.First(c => c.Laser == LaserGate.On).SpeedProfile!.Acceleration;
        Assert.NotNull(cornerAcceleration);
        Assert.Contains(native.MoveParaWrites, write =>
            write.Parameter == "ACCEL" && write.Value == (float)cornerAcceleration.Value);
        Assert.Contains(native.MoveParaWrites, write =>
            write.Parameter == "DECEL" && write.Value == (float)cornerAcceleration.Value);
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
        await controller.StartJogAsync(EngineeringAxis.A, 1.0, CancellationToken.None);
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
        Assert.Equal([(1, 1f)], native.SingleMoveRequests);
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
        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartJogAsync(EngineeringAxis.X, 1.0, CancellationToken.None));
    }

    [Fact]
    public async Task Drive_homing_writes_and_verifies_the_bus_offset_before_starting_homing()
    {
        var native = new FakeZMotionNative();
        var options = VerifiedOptions();
        options = options with
        {
            Engineering = options.Engineering! with
            {
                X = options.Engineering!.X! with
                {
                    Homing = options.Engineering.X!.Homing! with { UseDriveHoming = true, Mode = 35, Offset = 2.5f }
                }
            }
        };
        await using var controller = new ZMotionController(options, native);
        await controller.ConnectAsync(CancellationToken.None);

        await controller.StartHomingAsync(EngineeringAxis.X, CancellationToken.None);

        Assert.Equal((0u, 2.5f), native.DatumOffsetWrite);
        Assert.Equal((0u, 35u), native.BusDatumRequest);
        Assert.Equal(["set-offset", "get-offset", "bus-datum"], native.BusHomingCalls);
        Assert.DoesNotContain(native.DirectCommands, command => command.Contains("DATUM_OFFSET"));
    }

    [Fact]
    public async Task Drive_homing_uses_bus_completion_for_snapshot_and_positioning_without_a_status_mask()
    {
        var native = new FakeZMotionNative { AxisStatusValue = 0 };
        var options = VerifiedOptions();
        options = options with
        {
            HomedStatusMask = 0,
            Engineering = options.Engineering! with
            {
                X = options.Engineering!.X! with
                {
                    Homing = options.Engineering.X!.Homing! with { UseDriveHoming = true, Mode = 35, Offset = 0 }
                }
            }
        };
        await using var controller = new ZMotionController(options, native);
        await controller.ConnectAsync(CancellationToken.None);

        var beforeHome = await controller.ReadSnapshotAsync(CancellationToken.None);
        Assert.False(beforeHome.X.Homed);

        native.BusHomeStatuses[0] = 1;

        var completed = await controller.ReadSnapshotAsync(CancellationToken.None);
        Assert.True(completed.X.Homed);
        Assert.False(completed.A.Homed);
        Assert.Equal([0u, 0u], native.BusHomeStatus2Reads);

        await controller.MoveAxisToAsync(EngineeringAxis.X, 12.5, CancellationToken.None);
        Assert.Single(native.SingleMoveAbsRequests);

        native.BusHomeStatuses[0] = 0;
        native.AxisStatusValue = 0x400;
        var limited = await controller.ReadSnapshotAsync(CancellationToken.None);
        Assert.True(limited.X.Homed);
        Assert.True(limited.X.SoftLimitActive);
        var rejection = await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.MoveAxisToAsync(EngineeringAxis.X, 12.5, CancellationToken.None));
        Assert.Contains("软限位", rejection.Message);
        Assert.Single(native.SingleMoveAbsRequests);

        native.AxisStatusValue = 0;
        var recovered = await controller.ReadSnapshotAsync(CancellationToken.None);
        Assert.True(recovered.X.Homed);
        Assert.False(recovered.X.SoftLimitActive);

        await controller.StartHomingAsync(EngineeringAxis.X, CancellationToken.None);
        var restarting = await controller.ReadSnapshotAsync(CancellationToken.None);
        Assert.False(restarting.X.Homed);
    }

    [Fact]
    public async Task All_drive_homing_axes_can_validate_motion_without_a_controller_homing_mask()
    {
        var options = VerifiedOptions();
        var engineering = options.Engineering!;
        options = options with
        {
            HomedStatusMask = 0,
            Engineering = engineering with
            {
                X = engineering.X! with { Homing = engineering.X!.Homing! with { UseDriveHoming = true } },
                A = engineering.A! with { Homing = engineering.A!.Homing! with { UseDriveHoming = true } },
                B = engineering.B! with { Homing = engineering.B!.Homing! with { UseDriveHoming = true } }
            }
        };

        options.ValidateForMotion();
        var native = new FakeZMotionNative { AxisStatusValue = 0 };
        native.BusHomeStatuses[0] = 1;
        native.BusHomeStatuses[1] = 1;
        native.BusHomeStatuses[2] = 1;
        await using (var controller = new ZMotionController(options, native))
        {
            await controller.ConnectAsync(CancellationToken.None);
            var snapshot = await controller.ReadSnapshotAsync(CancellationToken.None);
            Assert.True(snapshot.X.Homed && snapshot.A.Homed && snapshot.B.Homed);
            Assert.Equal([0u, 1u, 2u], native.BusHomeStatus2Reads);
        }
        Assert.Throws<InvalidOperationException>(() => (options with
        {
            Engineering = options.Engineering! with
            {
                B = options.Engineering.B! with { Homing = options.Engineering.B!.Homing! with { UseDriveHoming = false } }
            }
        }).ValidateForMotion());
    }

    [Fact]
    public async Task Homing_confirmation_is_restored_across_a_software_restart_but_not_a_controller_reboot()
    {
        var options = DriveHomingOptions();
        options.ValidateForMotion();
        var native = new FakeZMotionNative { AxisStatusValue = 0 };

        // Models the restart the field hit: a fresh connection over a controller that never lost power. The
        // drive reports its one-shot homing outcome as 0, so the earlier homing's datum is intact but unreadable.
        await using (var restarted = new ZMotionController(options, native))
        {
            await restarted.ConnectAsync(CancellationToken.None);
            var before = await restarted.ReadSnapshotAsync(CancellationToken.None);
            Assert.False(before.X.Homed);
            Assert.False(before.A.Homed);
            Assert.False(before.B.Homed);

            await restarted.ConfirmHomingAsync(CancellationToken.None);

            var after = await restarted.ReadSnapshotAsync(CancellationToken.None);
            Assert.True(after.X.Homed && after.A.Homed && after.B.Homed);
            Assert.Equal(1f, native.Table[90]);
            Assert.Equal(1f, native.Table[91]);
            Assert.Equal(1f, native.Table[92]);
            // The controller must read the drive homing state through GetHomeStatus2 only.
            Assert.NotEmpty(native.BusHomeStatus2Reads);
            Assert.Empty(native.BusHomeStatusReads);

            // The positioning gate reopens without any motion having been issued by the confirmation.
            await restarted.MoveAxisToAsync(EngineeringAxis.X, 12.5, CancellationToken.None);
            Assert.Single(native.SingleMoveAbsRequests);
        }

        // 软件重启（控制器未断电）：确认经 TABLE 易失区自动恢复，不再需要人工再确认一次。
        await using (var fresh = new ZMotionController(options, native))
        {
            await fresh.ConnectAsync(CancellationToken.None);
            var snapshot = await fresh.ReadSnapshotAsync(CancellationToken.None);
            Assert.True(snapshot.X.Homed && snapshot.A.Homed && snapshot.B.Homed);
        }

        // 控制器断电重启：TABLE 掉电清零，必须重新回零，不允许凭空恢复。
        native.Table.Clear();
        await using (var rebooted = new ZMotionController(options, native))
        {
            await rebooted.ConnectAsync(CancellationToken.None);
            var snapshot = await rebooted.ReadSnapshotAsync(CancellationToken.None);
            Assert.False(snapshot.X.Homed);
            Assert.False(snapshot.A.Homed);
            Assert.False(snapshot.B.Homed);
        }
    }

    [Fact]
    public async Task Connection_restores_homing_confirmation_from_the_volatile_table()
    {
        var native = new FakeZMotionNative { AxisStatusValue = 0 };
        native.Table[90] = 1; // 上一个软件会话确认过 X 轴；控制器一直没断电。
        await using var controller = new ZMotionController(DriveHomingOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);

        var snapshot = await controller.ReadSnapshotAsync(CancellationToken.None);

        Assert.True(snapshot.X.Homed);
        Assert.False(snapshot.A.Homed);
        Assert.False(snapshot.B.Homed);
    }

    [Fact]
    public async Task StartHoming_clears_the_table_marker_so_a_failed_home_cannot_auto_restore()
    {
        var native = new FakeZMotionNative { AxisStatusValue = 0 };
        native.Table[90] = 1;
        await using var controller = new ZMotionController(DriveHomingOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);
        Assert.True((await controller.ReadSnapshotAsync(CancellationToken.None)).X.Homed);

        await controller.StartHomingAsync(EngineeringAxis.X, CancellationToken.None);

        Assert.Equal(0f, native.Table[90]);
        Assert.False((await controller.ReadSnapshotAsync(CancellationToken.None)).X.Homed);

        // 标记写不进去时拒绝启动回零：残留的旧标记会把失败/中断的回零自动恢复成已确认。
        native.Table[90] = 1;
        native.TableResult = 5;
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.StartHomingAsync(EngineeringAxis.X, CancellationToken.None));
        Assert.Contains("ZAux_Direct_SetTable", refusal.Message);
        Assert.Equal(1f, native.Table[90]);
    }

    [Fact]
    public async Task Applying_machine_configuration_clears_the_table_markers()
    {
        var native = new FakeZMotionNative { AxisStatusValue = 0 };
        native.Table[90] = 1;
        await using var controller = new ZMotionController(DriveHomingOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);

        await controller.ApplyMachineConfigurationAsync(JsonSerializer.Serialize(DriveHomingOptions()), CancellationToken.None);

        Assert.Equal(0f, native.Table[90]);
        Assert.Equal(0f, native.Table[91]);
        Assert.Equal(0f, native.Table[92]);
    }

    [Fact]
    public async Task Manual_homing_confirmation_refuses_motion_alarm_and_soft_limit_and_confirms_nothing()
    {
        var native = new FakeZMotionNative { AxisStatusValue = 0, IdleValue = 0 };
        await using var controller = new ZMotionController(DriveHomingOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);

        var moving = await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.ConfirmHomingAsync(CancellationToken.None));
        Assert.Contains("三轴仍在运动", moving.Message);

        native.IdleValue = -1;
        native.AxisStatusValue = 0x400000;
        var alarm = await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.ConfirmHomingAsync(CancellationToken.None));
        Assert.Contains("伺服报警", alarm.Message);

        native.AxisStatusValue = 0x400;
        var limited = await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.ConfirmHomingAsync(CancellationToken.None));
        Assert.Contains("软限位", limited.Message);

        native.AxisStatusValue = 0;
        await controller.ConfirmHomingAsync(CancellationToken.None);
        var snapshot = await controller.ReadSnapshotAsync(CancellationToken.None);
        Assert.True(snapshot.X.Homed && snapshot.A.Homed && snapshot.B.Homed);
    }

    [Fact]
    public async Task Manual_homing_confirmation_is_refused_when_the_controller_status_bit_owns_homing()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.ConfirmHomingAsync(CancellationToken.None));

        Assert.Contains("无需人工确认", refusal.Message);
    }

    [Fact]
    public async Task Automatic_enable_sets_all_three_axes_and_verifies_readback()
    {
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);

        await controller.EnableAxesAsync(CancellationToken.None);

        Assert.Equal([(0, 1), (1, 1), (2, 1)], native.AxisEnableWrites);
        Assert.All(new[] { 0, 1, 2 }, axis => Assert.Equal(1, native.AxisEnableStates[axis]));
    }

    [Fact]
    public async Task Automatic_enable_refuses_an_axis_alarm_before_any_enable_write()
    {
        var native = new FakeZMotionNative { AxisStatusValue = 0x400000 };
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);

        var error = await Assert.ThrowsAsync<AxisEnableDeferredException>(() => controller.EnableAxesAsync(CancellationToken.None));

        Assert.Contains("存在伺服报警", error.Message);
        Assert.Empty(native.AxisEnableWrites);
    }

    private static ZMotionOptions VerifiedOptions() => Options();
    [Fact]
    public async Task Dynamic_profile_falls_back_to_the_configuration_before_the_controller_is_read()
    {
        // 控制器读回前的兜底是 machine.json 驱动参数：X mm、A/B °；未连接（或读回失败）时以此生效。
        await using var controller = new ZMotionController(VerifiedOptions(), new FakeZMotionNative());
        var x = controller.TryGetDynamicProfile(EngineeringAxis.X);
        var a = controller.TryGetDynamicProfile(EngineeringAxis.A);
        Assert.NotNull(x);
        Assert.Equal(50, x!.Speed, 6);
        Assert.Equal(500, x.Accel, 6);
        Assert.Equal(20, a!.Speed, 6);
        Assert.False(x.FromController);
        Assert.True(x.IsUsable);
    }

    [Fact]
    public async Task Dynamic_profiles_are_read_from_the_controller_and_outrank_the_configuration()
    {
        var options = Options();
        var native = new FakeZMotionNative();
        await using var controller = new ZMotionController(options, native);
        await controller.ConnectAsync(CancellationToken.None);

        var x = controller.TryGetDynamicProfile(EngineeringAxis.X);

        Assert.NotNull(x);
        Assert.True(x!.FromController);
        // 读回值（575/1000）与配置（50/500）不同，证明生效的是控制器寄存器而非配置兜底。
        Assert.Equal(575, x.Speed, 6);
        Assert.Equal(1000, x.Accel, 6);
        Assert.Contains(native.DirectCommands, command => command == "?SPEED(0)");
        Assert.Contains(native.DirectCommands, command => command == "?ACCEL(0)");
    }

    [Fact]
    public async Task A_controller_that_does_not_answer_keeps_the_configured_dynamic_profile()
    {
        var native = new FakeZMotionNative { FailDirectCommand = true };
        await using var controller = new ZMotionController(VerifiedOptions(), native);
        await controller.ConnectAsync(CancellationToken.None);

        var x = controller.TryGetDynamicProfile(EngineeringAxis.X);

        Assert.NotNull(x);
        Assert.False(x!.FromController);
        Assert.Equal(50, x.Speed, 6);
        Assert.Equal(500, x.Accel, 6);
    }

    [Fact]
    public async Task Dynamic_profile_is_null_without_engineering_configuration()
    {
        var options = VerifiedOptions() with { Engineering = null };
        await using var controller = new ZMotionController(options, new FakeZMotionNative());
        Assert.Null(controller.TryGetDynamicProfile(EngineeringAxis.X));
    }



    /// <summary>Mirrors the deployed machine.json: bus drive homing on all three axes, no controller status bit.</summary>
    private static ZMotionOptions DriveHomingOptions()
    {
        var baseline = VerifiedOptions();
        return baseline with
        {
            HomedStatusMask = 0,
            Engineering = baseline.Engineering! with
            {
                X = baseline.Engineering.X! with { Homing = baseline.Engineering.X.Homing! with { UseDriveHoming = true } },
                A = baseline.Engineering.A! with { Homing = baseline.Engineering.A.Homing! with { UseDriveHoming = true } },
                B = baseline.Engineering.B! with { Homing = baseline.Engineering.B.Homing! with { UseDriveHoming = true } }
            }
        };
    }

    private static ZMotionOptions Options(bool bufferStateVerified = true) => new()
    {
        ControllerIp = "192.168.10.20",
        Firmware = "10.2.1",
        HomedStatusMask = 1,
        BufferStateVerified = bufferStateVerified,
        ReportedLineBufferIsFreeSlots = false,
        BufferedMoveAbsRequiresResume = true,
        Engineering = new EngineeringConfiguration
        {
            X = new EngineeringAxisProfile
            {
                Drive = new AxisDriveProfile { Units = 100, Speed = 50, Accel = 500, Decel = 500, Sramp = 1, FastDecel = 600, ReverseSoftLimit = -500, ForwardSoftLimit = 500, DatumInput = 3, ForwardLimitInput = 4, ReverseLimitInput = 5, AlarmInput = 6 },
                Homing = new AxisHomingProfile { Mode = 4, Speed = 50, Creep = 5, Offset = 1.5f },
                Jog = new AxisJogProfile { Speed = 10, StopMode = 2, MaxDistance = 20 }
            },
            A = new EngineeringAxisProfile
            {
                Drive = new AxisDriveProfile { Units = 100, Speed = 20, Accel = 200, Decel = 200, Sramp = 1, FastDecel = 300, ReverseSoftLimit = -90, ForwardSoftLimit = 90 },
                Homing = new AxisHomingProfile { Mode = 4, Speed = 20, Creep = 2 },
                Jog = new AxisJogProfile { Speed = 8, StopMode = 2, MaxDistance = 20 }
            },
            B = new EngineeringAxisProfile
            {
                Drive = new AxisDriveProfile { Units = 100, Speed = 20, Accel = 200, Decel = 200, Sramp = 1, FastDecel = 300, ReverseSoftLimit = -60, ForwardSoftLimit = 60 },
                Homing = new AxisHomingProfile { Mode = 4, Speed = 20, Creep = 2 },
                Jog = new AxisJogProfile { Speed = 8, StopMode = 2, MaxDistance = 20 }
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
        public List<(int Output, uint Value)> SetOpWrites { get; } = [];
        public List<int> MoveOpValues { get; } = [];
        /// <summary>缓冲指令的下发顺序（MoveOp/MoveDelay/MoveAbs[Sp]），用于断言开关光等待的位置。</summary>
        public List<string> StreamingCallOrder { get; } = [];
        public int MoveAbsCalls { get; private set; }
        public int MoveAbsSpCalls { get; private set; }
        public bool QueueCleared { get; private set; }
        public List<(float Cruise, float Start, float End)> SpProfiles { get; } = [];
        public List<(uint BaseAxis, string Parameter, uint Axis, float Value)> MoveParaWrites { get; } = [];
        public int SpParameterWrites { get; private set; }
        public int MoveParaResult { get; set; }
        public List<int> MergeWrites { get; } = [];
        private float _forceSpeed;
        private float _startMoveSpeed;
        private float _endMoveSpeed;
        public int MoveResumeAxis { get; private set; } = -1;
        public int MoveResumeCalls { get; private set; }
        public int ResumeResult { get; set; }
        public List<int> CancelledAxes { get; } = [];
        /// <summary>Axis number whose cancel call fails, to model one axis refusing the stop.</summary>
        public int CancelFailAxis { get; set; } = -1;
        public int CancelResult { get; set; } = 3;
        public List<(int Axis, float Speed)> SetSpeeds { get; } = [];
        public List<(int Axis, float Units)> UnitsWrites { get; } = [];
        public List<(int Axis, float Accel)> AccelWrites { get; } = [];
        public int SetAccelResult { get; set; }
        public List<(int Axis, float Limit)> ForwardLimitWrites { get; } = [];
        public List<(int Axis, float Limit)> ReverseLimitWrites { get; } = [];
        public List<(int Axis, int Input)> DatumInputWrites { get; } = [];
        public List<(int Axis, int Input)> ForwardInputWrites { get; } = [];
        public List<(int Axis, int Input)> ReverseInputWrites { get; } = [];
        public List<(int Axis, int Input)> AlarmInputWrites { get; } = [];
        public List<(int Axis, int Enabled)> AxisEnableWrites { get; } = [];
        public Dictionary<int, int> AxisEnableStates { get; } = new() { [0] = 0, [1] = 0, [2] = 0 };
        public List<(int Axis, float Creep)> SetCreeps { get; } = [];
        public List<string> DirectCommands { get; } = [];
        public (int Axis, int Mode) SingleDatumRequest { get; private set; } = (-1, -1);
        public (uint Axis, float Offset) DatumOffsetWrite { get; private set; }
        public (uint Axis, uint Mode) BusDatumRequest { get; private set; }
        public List<string> BusHomingCalls { get; } = [];
        public Dictionary<uint, uint> BusHomeStatuses { get; } = [];
        public List<uint> BusHomeStatusReads { get; } = [];
        public List<uint> BusHomeStatus2Reads { get; } = [];
        private float _datumOffset;
        public (int Axis, int Direction) SingleVmoveRequest { get; private set; } = (-1, 0);
        public List<(int Axis, float Position)> SingleMoveAbsRequests { get; } = [];
        public List<(int Axis, float Distance)> SingleMoveRequests { get; } = [];
        public int AxisStatusValue { get; set; } = 1;
        public int ReportedLineBuffer { get; set; }
        public int ReportedMovesBuffered { get; set; }
        /// <summary>VECTOR_BUFFERED readback; 0 models a drained queue.</summary>
        public float VectorBuffered { get; set; }
        public int IdleValue { get; set; } = -1;
        public bool MarkMovingAfterSingleMoveAbs { get; set; }

        public int OpenEth(string ipAddress, out IntPtr handle) { ConnectionCalls.Add("open"); OpenedIp = ipAddress; handle = new IntPtr(42); return 0; }
        public int Close(IntPtr handle) { ConnectionCalls.Add("close"); return 0; }
        public int GetMpos(IntPtr handle, int axis, ref float value) { value = axis switch { 0 => 124.5f, 1 => 2.25f, _ => -1.5f }; return 0; }
        public int GetDpos(IntPtr handle, int axis, ref float value) { value = axis switch { 0 => 125f, 1 => 2.5f, _ => -1.25f }; return 0; }
        public int GetVpSpeed(IntPtr handle, int axis, ref float value) { value = axis + .5f; return 0; }
        public int GetIfIdle(IntPtr handle, int axis, ref int value) { value = IdleValue; return 0; }
        public int PauseFeedbackReadsRemaining { get; set; }
        public int GetAxisStatus(IntPtr handle, int axis, ref int value)
        {
            value = AxisStatusValue;
            if ((value & (1 << 23)) != 0 && PauseFeedbackReadsRemaining > 0)
            {
                PauseFeedbackReadsRemaining--;
                value &= ~(1 << 23);
            }
            return StatusResult;
        }
        public int GetIn(IntPtr handle, int input, ref uint value) { value = input switch { 3 => 1u, 4 => 0u, 5 => 1u, _ => 0u }; return 0; }
        public int GetOp(IntPtr handle, int output, ref uint value) { value = CurrentOutputValue; return 0; }
        public int SetOp(IntPtr handle, int output, uint value) { LastSetOutputValue = value; CurrentOutputValue = value; SetOpWrites.Add((output, value)); return 0; }
        public int GetRemainLineBuffer(IntPtr handle, int axis, ref int value) { value = QueueCleared ? ReportedLineBuffer : ReportedLineBuffer + MoveAbsCalls + MoveAbsSpCalls + MoveOpValues.Count + MoveDelayWrites.Count + MoveParaWrites.Count + SpParameterWrites; return 0; }
        public int GetMovesBuffered(IntPtr handle, int axis, ref int value) { value = ReportedMovesBuffered; return 0; }
        public int GetVectorBuffered(IntPtr handle, int axis, ref float value) { value = VectorBuffered; return 0; }
        public int MoveOp(IntPtr handle, int axis, int output, int value)
        {
            QueueCleared = false;
            MoveOpValues.Add(value);
            StreamingCallOrder.Add($"op:{value}");
            return 0;
        }
        public int FailMoveAt { get; set; } = -1;
        public int MoveAbs(IntPtr handle, int axisCount, int[] axes, float[] positions) { QueueCleared = false; MoveAbsCalls++; StreamingCallOrder.Add("move"); return MoveAbsCalls == FailMoveAt ? 1 : 0; }
        public int MoveAbsSp(IntPtr handle, int axisCount, int[] axes, float[] positions) { QueueCleared = false; MoveAbsSpCalls++; StreamingCallOrder.Add("move"); SpProfiles.Add((_forceSpeed, _startMoveSpeed, _endMoveSpeed)); return 0; }
        public int MovePara(IntPtr handle, uint baseAxis, string parameterName, uint axis, float value)
        {
            QueueCleared = false;
            MoveParaWrites.Add((baseAxis, parameterName, axis, value));
            StreamingCallOrder.Add($"para:{parameterName}:{value.ToString("R", CultureInfo.InvariantCulture)}");
            return MoveParaResult;
        }
        public int SetMerge(IntPtr handle, int axis, int value) { MergeWrites.Add(value); return 0; }
        public int SetForceSpeed(IntPtr handle, int axis, float value) { _forceSpeed = value; SpParameterWrites++; return 0; }
        public int SetStartMoveSpeed(IntPtr handle, int axis, float value) { _startMoveSpeed = value; SpParameterWrites++; return 0; }
        public int SetEndMoveSpeed(IntPtr handle, int axis, float value) { _endMoveSpeed = value; SpParameterWrites++; return 0; }
        public int MovePauseCalls { get; private set; }
        public bool ConfirmPause { get; set; } = true;
        public int LastPauseMode { get; private set; } = -1;
        public int PauseResult { get; set; }
        public int MovePause(IntPtr handle, int axis, int mode)
        {
            MovePauseCalls++;
            LastPauseMode = mode;
            if (PauseResult != 0) return PauseResult;
            if (IdleValue == -1 && mode != 3) return 1011;
            if (ConfirmPause) AxisStatusValue |= 1 << 23;
            return 0;
        }
        public int MoveResume(IntPtr handle, int axis) { MoveResumeCalls++; MoveResumeAxis = axis; AxisStatusValue &= ~(1 << 23); return ResumeResult; }
        /// <summary>MOVE_DELAY writes in issue order; failure injection models a controller rejecting the delay.</summary>
        public List<(int Axis, int Ms)> MoveDelayWrites { get; } = [];
        public int MoveDelayResult { get; set; }
        public int MoveDelay(IntPtr handle, int axis, int timeMs)
        {
            MoveDelayWrites.Add((axis, timeMs));
            StreamingCallOrder.Add($"delay:{timeMs}");
            return MoveDelayResult;
        }
        public int SingleCancel(IntPtr handle, int axis, int mode)
        {
            CancelledAxes.Add(axis);
            if (axis != CancelFailAxis) QueueCleared = true;
            return axis == CancelFailAxis ? CancelResult : 0;
        }
        public int SetSpeed(IntPtr handle, int axis, float speed) { SetSpeeds.Add((axis, speed)); return 0; }
        public int SetUnits(IntPtr handle, int axis, float units) { UnitsWrites.Add((axis, units)); return 0; }
        public int SetAccel(IntPtr handle, int axis, float accel) { AccelWrites.Add((axis, accel)); return SetAccelResult; }
        public List<(int Axis, float Decel)> DecelWrites { get; } = [];
        public int SetDecelResult { get; set; }
        public int SetDecel(IntPtr handle, int axis, float decel) { DecelWrites.Add((axis, decel)); return SetDecelResult; }
        public int SetSramp(IntPtr handle, int axis, float sramp) => 0;
        public int SetFastDec(IntPtr handle, int axis, float fastDecel) => 0;
        public int SetFsLimit(IntPtr handle, int axis, float limit) { ForwardLimitWrites.Add((axis, limit)); return 0; }
        public int SetRsLimit(IntPtr handle, int axis, float limit) { ReverseLimitWrites.Add((axis, limit)); return 0; }
        public int SetDatumIn(IntPtr handle, int axis, int input) { DatumInputWrites.Add((axis, input)); return 0; }
        public int SetFwdIn(IntPtr handle, int axis, int input) { ForwardInputWrites.Add((axis, input)); return 0; }
        public int SetRevIn(IntPtr handle, int axis, int input) { ReverseInputWrites.Add((axis, input)); return 0; }
        public int SetAlmIn(IntPtr handle, int axis, int input) { AlarmInputWrites.Add((axis, input)); return 0; }
        public int SetAxisEnable(IntPtr handle, int axis, int enabled) { AxisEnableStates[axis] = enabled; AxisEnableWrites.Add((axis, enabled)); return 0; }
        public int GetAxisEnable(IntPtr handle, int axis, ref int enabled) { enabled = AxisEnableStates.GetValueOrDefault(axis); return 0; }
        public int SetCreep(IntPtr handle, int axis, float creep) { SetCreeps.Add((axis, creep)); return 0; }
        /// <summary>Soft limits the fake controller reports for FS_LIMIT / RS_LIMIT queries, per axis number.</summary>
        public Dictionary<int, (float Forward, float Reverse)> SoftLimits { get; } = new()
        {
            [0] = (60, -60),
            [1] = (30, -30),
            [2] = (20, -20)
        };

        /// <summary>Drive SPEED / ACCEL registers the fake controller reports, per axis number.</summary>
        public Dictionary<int, (double Speed, double Accel, double Decel)> DynamicProfiles { get; } = new()
        {
            [0] = (575, 1000, 900),
            [1] = (180, 360, 350),
            [2] = (180, 360, 350)
        };

        /// <summary>TABLE 易失区内容；测试直接清空它即可建模整机断电。</summary>
        public Dictionary<int, float> Table { get; } = [];
        /// <summary>非 0 时 TABLE 读写返回该错误码，建模控制器拒绝访问。</summary>
        public int TableResult { get; set; }

        public int GetTable(IntPtr handle, int start, int count, float[] values)
        {
            if (TableResult != 0) return TableResult;
            for (var i = 0; i < count; i++) values[i] = Table.GetValueOrDefault(start + i);
            return 0;
        }

        public int SetTable(IntPtr handle, int start, int count, float[] values)
        {
            if (TableResult != 0) return TableResult;
            for (var i = 0; i < count; i++) Table[start + i] = values[i];
            return 0;
        }

        public int DirectCommand(IntPtr handle, string command, StringBuilder response, int responseCapacity)
        {
            DirectCommands.Add(command);
            if (FailDirectCommand || (FailDirectCommandWhenContains is { } needle && command.Contains(needle, StringComparison.Ordinal))) return 1;
            // 批量下发：控制器按 \n 逐行解析；这里把批量行折算进与 ZAux_Direct 单发相同的计数与顺序，
            // 使批量与单发两条路径在断言上等价。
            foreach (var rawLine in command.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith("BASE(", StringComparison.Ordinal)) continue;
                if (line.StartsWith("?MERGE(", StringComparison.Ordinal))
                {
                    response.Append(MergeState.ToString(CultureInfo.InvariantCulture));
                    return 0;
                }
                if (line.StartsWith("MERGE(", StringComparison.Ordinal))
                {
                    MergeState = int.Parse(line[(line.IndexOf('=') + 1)..], CultureInfo.InvariantCulture);
                    continue;
                }
                if (line.StartsWith("MOVE_PARA(", StringComparison.Ordinal))
                {
                    // 行格式：MOVE_PARA(<参数名>,<轴>,<值>) axis(<基准轴>)
                    var open = line.IndexOf('(');
                    var close = line.IndexOf(')');
                    var parts = line[(open + 1)..close].Split(',');
                    var parameter = parts[0];
                    var axis = uint.Parse(parts[1], CultureInfo.InvariantCulture);
                    var value = float.Parse(parts[2], CultureInfo.InvariantCulture);
                    var baseAxis = uint.Parse(line[(line.LastIndexOf('(') + 1)..].TrimEnd(')'), CultureInfo.InvariantCulture);
                    QueueCleared = false;
                    MoveParaWrites.Add((baseAxis, parameter, axis, value));
                    StreamingCallOrder.Add($"para:{parameter}:{value.ToString("R", CultureInfo.InvariantCulture)}");
                    if (MoveParaResult != 0) return MoveParaResult;
                    continue;
                }
                var assigned = AssignSpeedParameter(line);
                if (assigned) continue;
                if (line.StartsWith("MOVEABSSP(", StringComparison.Ordinal))
                {
                    QueueCleared = false;
                    MoveAbsSpCalls++;
                    StreamingCallOrder.Add("move");
                    SpProfiles.Add((_forceSpeed, _startMoveSpeed, _endMoveSpeed));
                    continue;
                }
                if (line.StartsWith("MOVEABS(", StringComparison.Ordinal))
                {
                    QueueCleared = false;
                    MoveAbsCalls++;
                    StreamingCallOrder.Add("move");
                    if (MoveAbsCalls == FailMoveAt) return 1;
                    continue;
                }
            }
            if (command.StartsWith("?FS_LIMIT(", StringComparison.Ordinal) || command.StartsWith("?RS_LIMIT(", StringComparison.Ordinal))
            {
                var forward = command.StartsWith("?FS_LIMIT(", StringComparison.Ordinal);
                var axis = int.Parse(command[(command.IndexOf('(') + 1)..command.IndexOf(')')], CultureInfo.InvariantCulture);
                if (!SoftLimits.TryGetValue(axis, out var limits)) return 1;
                response.Append((forward ? limits.Forward : limits.Reverse).ToString("R", CultureInfo.InvariantCulture));
                return 0;
            }
            if (command.StartsWith("?SPEED(", StringComparison.Ordinal) || command.StartsWith("?ACCEL(", StringComparison.Ordinal) || command.StartsWith("?DECEL(", StringComparison.Ordinal))
            {
                var speed = command.StartsWith("?SPEED(", StringComparison.Ordinal);
                var accel = command.StartsWith("?ACCEL(", StringComparison.Ordinal);
                var axis = int.Parse(command[(command.IndexOf('(') + 1)..command.IndexOf(')')], CultureInfo.InvariantCulture);
                if (!DynamicProfiles.TryGetValue(axis, out var profile)) return 1;
                response.Append((speed ? profile.Speed : accel ? profile.Accel : profile.Decel).ToString("R", CultureInfo.InvariantCulture));
                return 0;
            }
            return 0;
        }

        /// <summary>Simulates a controller that does not answer the limit query at all.</summary>
        public bool FailDirectCommand { get; set; }
        /// <summary>包含该子串的 DirectCommand 一律失败：用于模拟多行探测失败或批量块下发失败。</summary>
        public string? FailDirectCommandWhenContains { get; set; }
        public int MergeState { get; private set; }
        /// <summary>按 \n 分隔的多行批量命令（含探测命令）。</summary>
        public List<string> BulkCommands { get; } = [];
        private bool AssignSpeedParameter(string line)
        {
            var separator = line.IndexOf('=');
            if (separator <= 0) return false;
            var value = float.Parse(line[(separator + 1)..], CultureInfo.InvariantCulture);
            if (line.StartsWith("FORCE_SPEED(", StringComparison.Ordinal)) { _forceSpeed = value; SpParameterWrites++; return true; }
            if (line.StartsWith("STARTMOVE_SPEED(", StringComparison.Ordinal)) { _startMoveSpeed = value; SpParameterWrites++; return true; }
            if (line.StartsWith("ENDMOVE_SPEED(", StringComparison.Ordinal)) { _endMoveSpeed = value; SpParameterWrites++; return true; }
            return false;
        }
        public int SingleDatum(IntPtr handle, int axis, int mode) { SingleDatumRequest = (axis, mode); return 0; }
        public int SetDatumOffpos(IntPtr handle, uint axis, float offset) { DatumOffsetWrite = (axis, offset); _datumOffset = offset; BusHomingCalls.Add("set-offset"); return 0; }
        public int GetDatumOffpos(IntPtr handle, uint axis, ref float offset) { offset = _datumOffset; BusHomingCalls.Add("get-offset"); return 0; }
        public int BusDatum(IntPtr handle, uint axis, uint mode) { BusDatumRequest = (axis, mode); BusHomingCalls.Add("bus-datum"); return 0; }
        public int GetBusHomeStatus(IntPtr handle, uint axis, ref uint status) { BusHomeStatusReads.Add(axis); status = BusHomeStatuses.GetValueOrDefault(axis); return 0; }
        public int GetBusHomeStatus2(IntPtr handle, uint axis, ref uint status) { BusHomeStatus2Reads.Add(axis); status = BusHomeStatuses.GetValueOrDefault(axis); return 0; }
        public int SingleVmove(IntPtr handle, int axis, int direction) { SingleVmoveRequest = (axis, direction); return 0; }
        public int SingleMoveAbs(IntPtr handle, int axis, float position) { SingleMoveAbsRequests.Add((axis, position)); if (MarkMovingAfterSingleMoveAbs) IdleValue = 0; return 0; }
        public int SingleMove(IntPtr handle, int axis, float distance) { SingleMoveRequests.Add((axis, distance)); return 0; }
    }
}
