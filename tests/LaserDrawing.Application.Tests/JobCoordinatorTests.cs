using LaserDrawing.Application;
using LaserDrawing.Device;
using LaserDrawing.Device.Simulator;
using LaserDrawing.Domain;

namespace LaserDrawing.Application.Tests;

public class JobCoordinatorTests
{
    [Fact]
    public async Task X_dynamic_limits_remain_available_when_ab_profiles_are_missing()
    {
        await using var controller = new SequencedController { XDynamicProfile = new(575, 1000) };
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var limits = coordinator.TryGetAxisDynamicLimits();
        Assert.NotNull(limits);
        Assert.True(limits.IsXUsable);
        Assert.Equal(575, limits.XSpeedMmPerSecond);
        Assert.Equal(0, limits.ASpeedDegreesPerSecond);
        controller.XDynamicProfile = new(0, 1000);
        Assert.Null(coordinator.TryGetAxisDynamicLimits());
    }

    [Fact]
    public async Task Dynamic_limits_come_from_the_controller_or_are_absent_without_one()
    {
        // 仿真控制器报告各轴驱动参数：当前往返规划只核验 X 速度/加速度。
        await using var simulator = new SimulatedMotionController();
        var withSimulator = new JobCoordinator(simulator, new PreflightService());
        await withSimulator.ConnectAsync(CancellationToken.None);
        var limits = withSimulator.TryGetAxisDynamicLimits();
        Assert.NotNull(limits);
        Assert.Equal(575, limits!.XSpeedMmPerSecond, 6);
        Assert.Equal(180, limits.ASpeedDegreesPerSecond, 6);

        // 控制器无法报告时不虚构：返回 null，规划跳过动态核验。
        await using var controller = new FlakyMotionController();
        var without = new JobCoordinator(controller, new PreflightService());
        Assert.Null(without.TryGetAxisDynamicLimits());
    }

    [Fact]
    public async Task A4_plan_at_x75_passes_positive_travel_limits_with_centered_standby()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        controller.SoftLimits[EngineeringAxis.X] = (150, 0);
        var setup = new PaperSetup(new(1000), new(0), new(210), new(297), new(75), new(0), "test");
        var recipe = new Recipe("test", 120, .2) { RapidApproachDistanceMm = 0 };
        var model = new CalibratedKinematicsModel(new("test", SchemaVersion: 2, LaserOffsetZ: 55),
            () => coordinator.AxisSoftLimits);
        var plan = new TrajectoryPlanner(model).Plan(
            [new(new(-30), new(-148.5)), new(new(180), new(-148.5)),
             new(new(180), new(148.5)), new(new(-30), new(148.5)), new(new(-30), new(-148.5))], setup, recipe);
        var commands = plan.Blocks.SelectMany(block => block.Commands).ToArray();
        var firstPaper = model.Forward(commands[0].Target, setup).Value!;
        Assert.Equal(-30, firstPaper.U.Value, 4);
        Assert.Equal(-148.5, firstPaper.V.Value, 4);
        Assert.Equal(new AxisPoint(new(75), new(0), new(0)), commands[^1].Target);
        Assert.Equal(LaserGate.Off, commands[0].Laser);
        Assert.Equal(LaserGate.Off, commands[^1].Laser);
        Assert.All(commands, command => Assert.True(coordinator.AxisSoftLimits.Contains(command.Target)));

        var result = await coordinator.CheckAsync(setup, recipe, plan, CancellationToken.None);
        Assert.True(result.Passed, string.Join(" ", result.Failures));
        Assert.Empty(controller.PreloadedBlocks);

        // Legacy plans with a zero standby must still be rejected, with the offending target identified.
        var legacy = Plan(new BufferBlock(0,
            [new(AxisPoint.Standby, LaserGate.Off), new(commands[0].Target, LaserGate.Off, true)], "legacy"));
        var rejected = await coordinator.CheckAsync(setup, recipe, legacy, CancellationToken.None);
        Assert.False(rejected.Passed);
        Assert.Contains(rejected.Failures, failure => failure.Contains("空移目标") && failure.Contains("X=0.00"));
    }

    [Fact]
    public async Task Soft_limit_fault_keeps_homing_but_blocks_preflight()
    {
        await using var controller = TestLimits.LegacySimulator();
        await controller.ConnectAsync(CancellationToken.None);
        var snapshot = await controller.ReadSnapshotAsync(CancellationToken.None);
        var limited = snapshot with { X = snapshot.X with { SoftLimitActive = true } };
        var setup = new PaperSetup(new(1000), new(1000), new(800), new(600), new(0), new(0), "dh-v1");
        var recipe = new Recipe("test", 120, .2) { RapidApproachDistanceMm = 0 };
        var plan = new TrajectoryPlanner(new DemoKinematicsModel(TestLimits.Wide)).Plan([new(new(-10), new(0)), new(new(10), new(0))], setup, recipe);

        var result = new PreflightService().Validate(limited, setup, recipe, plan);

        Assert.True(limited.X.Homed);
        Assert.False(result.Passed);
        Assert.Contains(result.Failures, failure => failure.Contains("触发软限位"));
        Assert.DoesNotContain(result.Failures, failure => failure.Contains("回零未完成"));
    }

    [Fact]
    public async Task Preflight_rejects_plans_whose_sustained_feed_rate_exceeds_the_budget()
    {
        await using var controller = TestLimits.LegacySimulator();
        await controller.ConnectAsync(CancellationToken.None);
        var snapshot = await controller.ReadSnapshotAsync(CancellationToken.None);
        var setup = new PaperSetup(new(1000), new(1000), new(800), new(600), new(0), new(0), "dh-v1");
        var recipe = new Recipe("test", 120, .2) { RapidApproachDistanceMm = 0 };
        // 40 块 × 100 条指令、1 秒绘完：扣除缓冲容量后约 3500 条/秒，超出 2500 条/秒的保障预算。
        var dense = new PlanSnapshot("dense", "hash",
            Enumerable.Range(0, 40).Select(index => new BufferBlock(index,
                Enumerable.Range(0, 100).Select(point => new MotionCommand(
                    new AxisPoint(new(40 + point), new(0), new(0)), LaserGate.Off,
                    IsContourBoundary: point == 99)).ToArray(), "dense-hash")).ToArray(),
            TimeSpan.Zero) { EffectiveDrawingSeconds = 1 };

        var rejected = new PreflightService().Validate(snapshot, setup, recipe, dense);

        Assert.False(rejected.Passed);
        Assert.Contains(rejected.Failures, failure => failure.Contains("轨迹补给密度超限") && failure.Contains("最大线段长度"));

        // 低密度计划不受影响：同样的输入只有两块指令时正常通过。
        var sparse = Plan(new BufferBlock(0,
            [new(AxisPoint.Standby, LaserGate.Off), new(new AxisPoint(new(40), new(0), new(0)), LaserGate.Off, true)], "hash"));
        var passed = new PreflightService().Validate(snapshot, setup, recipe, sparse);
        Assert.True(passed.Passed, string.Join(" ", passed.Failures));
        Assert.DoesNotContain(passed.Failures, failure => failure.Contains("补给密度"));
    }

    [Fact]
    public async Task Start_requires_connection_and_then_preloads_a_valid_block()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var setup = new PaperSetup(new(1000), new(1000), new(800), new(600), new(0), new(0), "dh-v1");
        var recipe = new Recipe("test", 120, .2) { RapidApproachDistanceMm = 0 };
        var plan = new TrajectoryPlanner(new DemoKinematicsModel(TestLimits.Wide)).Plan([new(new(-10), new(0)), new(new(10), new(0))], setup, recipe);
        var offline = await coordinator.StartAsync(setup, recipe, plan, CancellationToken.None);
        Assert.False(offline.Passed);
        await coordinator.ConnectAsync(CancellationToken.None);
        var started = await coordinator.StartAsync(setup, recipe, plan, CancellationToken.None);
        Assert.True(started.Passed);
        Assert.Equal(JobState.Running, coordinator.State);
    }

    [Fact]
    public async Task A_demo_plan_reaches_the_controller_with_direct_initial_positioning_and_return_to_standby()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var setup = new PaperSetup(new(1000), new(1000), new(800), new(600), new(0), new(0), "dh-v1");
        var recipe = new Recipe("test", 120, .2) { RapidApproachDistanceMm = 0 };
        var plan = new TrajectoryPlanner(new DemoKinematicsModel(TestLimits.Wide)).Plan([new(new(-10), new(0)), new(new(10), new(0))], setup, recipe);

        var started = await coordinator.StartAsync(setup, recipe, plan, CancellationToken.None);

        Assert.True(started.Passed, string.Join(" ", started.Failures));
        var sent = Assert.Single(controller.PreloadedBlocks).Commands;
        // 开场关光直达绘制首点，结束回到待机位。
        Assert.Equal(new AxisPoint(new(-1.5), new(0), new(0)), sent[0].Target);
        Assert.Equal(LaserGate.Off, sent[0].Laser);
        Assert.Equal(AxisPoint.Standby, sent[^1].Target);
        Assert.Equal(LaserGate.Off, sent[^1].Laser);
    }

    [Fact]
    public async Task Soft_limits_come_from_the_controller_and_reject_a_plan_a_wide_config_would_allow()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var setup = new PaperSetup(new(1000), new(1000), new(800), new(600), new(0), new(0), "dh-v1");
        var recipe = new Recipe("test", 120, .2) { RapidApproachDistanceMm = 0 };
        var plan = new TrajectoryPlanner(new DemoKinematicsModel(TestLimits.Wide)).Plan([new(new(-10), new(0)), new(new(10), new(0))], setup, recipe);

        // 控制器把 X 限位收紧到 ±1 mm：计划是按更宽的限位算出来的，启动前必须按控制器现值拒绝。
        controller.SoftLimits[EngineeringAxis.X] = (1, -1);

        var started = await coordinator.StartAsync(setup, recipe, plan, CancellationToken.None);

        Assert.False(started.Passed);
        Assert.Contains(started.Failures, failure => failure.Contains("软限位") && failure.Contains("1.00"));
        Assert.True(coordinator.AxisSoftLimitsFromController);
        Assert.Equal(-1, coordinator.AxisSoftLimits.XMax.Value, 6);
    }

    [Fact]
    public async Task Plan_preflight_uses_the_same_two_unit_margin_as_manual_motion()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        Assert.Equal(73, coordinator.AxisSoftLimits.XMax.Value);
        Assert.Equal(-73, coordinator.AxisSoftLimits.XMin.Value);

        var safe = Plan(new BufferBlock(0,
            [new MotionCommand(AxisPoint.Standby, LaserGate.Off),
             new MotionCommand(new AxisPoint(new(73), new(0), new(0)), LaserGate.Off, true)], "hash"));
        var unsafePlan = Plan(new BufferBlock(0,
            [new MotionCommand(AxisPoint.Standby, LaserGate.Off),
             new MotionCommand(new AxisPoint(new(74), new(0), new(0)), LaserGate.Off, true)], "hash"));

        Assert.True((await coordinator.CheckAsync(Setup(), new Recipe("test", 120, .2), safe, CancellationToken.None)).Passed);
        var refusal = await coordinator.CheckAsync(Setup(), new Recipe("test", 120, .2), unsafePlan, CancellationToken.None);
        Assert.False(refusal.Passed);
        Assert.Contains(refusal.Failures, failure => failure.Contains("软限位") && failure.Contains("73.00"));
    }

    [Fact]
    public async Task Positioning_uses_the_controller_limits_not_the_local_configuration()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);

        // 控制器上报 X ±5 mm，本地没有任何配置可提供这个值：能拒绝 10 mm 就证明限位来自控制器。
        controller.SoftLimits[EngineeringAxis.X] = (5, -5);
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            coordinator.BeginPositioningHoldAsync(EngineeringAxis.X, 10, CancellationToken.None));
        Assert.Contains("软限位", rejected.Message);
        Assert.Contains("3.000", rejected.Message);
        Assert.True(controller.SoftLimitReads > 0);   // 定位前重新读取过控制器限位

        controller.SoftLimits[EngineeringAxis.X] = (75, -75);
        var unsupported = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            coordinator.BeginPositioningHoldAsync(EngineeringAxis.X, 10, CancellationToken.None));
        // 限位放行后才会走到「模拟控制器不支持工程动作」这一步：证明拒绝来自控制器限位本身。
        Assert.DoesNotContain("软限位", unsupported.Message);
    }

    [Fact]
    public async Task Multi_block_plan_runs_each_block_in_order_and_completes_only_after_the_last_readback()
    {
        await using var controller = new SequencedController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);

        var result = await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2), Plan(Block(0), Block(1), Block(2)), CancellationToken.None);

        Assert.True(result.Passed);
        Assert.Equal([0], controller.StartedBlocks);

        controller.CompleteCurrentBlock();
        await coordinator.RefreshAsync(CancellationToken.None);
        Assert.Equal(JobState.Running, coordinator.State);
        Assert.Equal([0], controller.StartedBlocks);

        await coordinator.AdvanceExecutionAsync(CancellationToken.None);
        Assert.Equal([0, 1], controller.StartedBlocks);

        await coordinator.AdvanceExecutionAsync(CancellationToken.None);
        Assert.Equal([0, 1], controller.StartedBlocks);

        controller.CompleteCurrentBlock();
        await coordinator.AdvanceExecutionAsync(CancellationToken.None);
        Assert.Equal([0, 1, 2], controller.StartedBlocks);

        controller.CompleteCurrentBlock();
        await coordinator.RefreshAsync(CancellationToken.None);

        Assert.Equal(JobState.Completed, coordinator.State);
    }

    [Fact]
    public async Task Advance_refuses_a_ttl_on_readback_and_never_starts_the_next_block()
    {
        await using var controller = new SequencedController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        Assert.True((await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2), Plan(Block(0), Block(1)), CancellationToken.None)).Passed);

        controller.CompleteCurrentBlock(laser: OutputState.On);
        await coordinator.AdvanceExecutionAsync(CancellationToken.None);

        Assert.Equal(JobState.FaultLocked, coordinator.State);
        Assert.Equal([0], controller.StartedBlocks);
        Assert.True(controller.LaserOffRequested);
        Assert.True(controller.QueueCleared);
    }

    [Fact]
    public async Task Running_laser_on_is_expected_until_the_controller_reports_an_idle_block_boundary()
    {
        await using var controller = new SequencedController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        Assert.True((await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2), Plan(Block(0), Block(1)), CancellationToken.None)).Passed);

        controller.SetLaser(OutputState.On);
        await coordinator.RefreshAsync(CancellationToken.None);
        await coordinator.AdvanceExecutionAsync(CancellationToken.None);

        Assert.Equal(JobState.Running, coordinator.State);
        Assert.False(controller.QueueCleared);
        Assert.Equal([0], controller.StartedBlocks);

        controller.CompleteCurrentBlock();
        await coordinator.AdvanceExecutionAsync(CancellationToken.None);
        Assert.Equal([0, 1], controller.StartedBlocks);
    }

    [Fact]
    public async Task Refresh_defers_alarm_abort_without_commands_until_the_executor_runs()
    {
        await using var controller = new SequencedController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        Assert.True((await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2), Plan(Block(0), Block(1)), CancellationToken.None)).Passed);

        controller.Alarm = true;
        await coordinator.RefreshAsync(CancellationToken.None);

        Assert.Equal(JobState.FaultLocked, coordinator.State);
        Assert.False(controller.LaserOffRequested);
        Assert.False(controller.QueueCleared);
        Assert.Equal([0], controller.StartedBlocks);

        await coordinator.AdvanceExecutionAsync(CancellationToken.None);

        Assert.Equal(JobState.FaultLocked, coordinator.State);
        Assert.True(controller.LaserOffRequested);
        Assert.True(controller.QueueCleared);
        Assert.Equal([0], controller.StartedBlocks);
    }

    [Fact]
    public async Task Advance_fault_locks_on_a_partial_next_block_acknowledgement()
    {
        await using var controller = new SequencedController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        Assert.True((await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2), Plan(Block(0), Block(1)), CancellationToken.None)).Passed);

        controller.CompleteCurrentBlock();
        controller.AcceptedItemsOverride = 1;
        await coordinator.AdvanceExecutionAsync(CancellationToken.None);

        Assert.Equal(JobState.FaultLocked, coordinator.State);
        Assert.Equal([0], controller.StartedBlocks);
        Assert.True(controller.QueueCleared);
    }

    [Fact]
    public async Task Advance_read_failure_cancels_the_plan_and_cannot_resume_it()
    {
        await using var controller = new SequencedController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        Assert.True((await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2), Plan(Block(0), Block(1)), CancellationToken.None)).Passed);

        controller.ThrowOnRead = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.AdvanceExecutionAsync(CancellationToken.None));
        controller.ThrowOnRead = false;
        controller.CompleteCurrentBlock();

        await coordinator.AdvanceExecutionAsync(CancellationToken.None);
        Assert.Equal(JobState.Unknown, coordinator.State);
        Assert.Equal([0], controller.StartedBlocks);
    }

    [Fact]
    public async Task Read_only_monitor_failure_schedules_abort_without_resuming_the_plan()
    {
        await using var controller = new SequencedController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        Assert.True((await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2), Plan(Block(0), Block(1)), CancellationToken.None)).Passed);
        controller.SetLaser(OutputState.On);
        controller.ThrowOnRead = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.RefreshAsync(CancellationToken.None));
        Assert.False(controller.QueueCleared);
        await coordinator.AdvanceExecutionAsync(CancellationToken.None);
        Assert.True(controller.QueueCleared);
        Assert.True(controller.LaserOffRequested);
        Assert.Equal(JobState.Unknown, coordinator.State);
        Assert.Equal([0], controller.StartedBlocks);
        controller.ThrowOnRead = false;
        Assert.False((await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2), Plan(Block(0)), CancellationToken.None)).Passed);
    }

    [Fact]
    public async Task Refresh_read_failure_clears_stale_snapshot_and_requires_explicit_reconnect()
    {
        await using var controller = new SequencedController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        controller.ThrowOnRead = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.RefreshAsync(CancellationToken.None));
        Assert.Null(coordinator.LatestSnapshot);
        Assert.Equal(JobState.Unknown, coordinator.State);

        controller.ThrowOnRead = false;
        await coordinator.RefreshAsync(CancellationToken.None);
        Assert.Equal(JobState.Unknown, coordinator.State);
        var rejectedStart = await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2), Plan(Block(0)), CancellationToken.None);
        Assert.False(rejectedStart.Passed);
        Assert.Contains(rejectedStart.Failures, failure => failure.Contains("重新连接"));
        var rejectedCheck = await coordinator.CheckAsync(Setup(), new Recipe("test", 120, .2), Plan(Block(0)), CancellationToken.None);
        Assert.False(rejectedCheck.Passed);
        Assert.Contains(rejectedCheck.Failures, failure => failure.Contains("重新连接"));

        await coordinator.ConnectAsync(CancellationToken.None);
        Assert.Equal(JobState.Ready, coordinator.State);
    }

    [Fact]
    public async Task Stop_or_pause_discards_remaining_blocks_so_advance_cannot_resume_them()
    {
        await using var stopController = new SequencedController();
        var stopped = new JobCoordinator(stopController, new PreflightService());
        await stopped.ConnectAsync(CancellationToken.None);
        Assert.True((await stopped.StartAsync(Setup(), new Recipe("test", 120, .2), Plan(Block(0), Block(1)), CancellationToken.None)).Passed);
        await stopped.StopAsync(CancellationToken.None);
        await stopped.AdvanceExecutionAsync(CancellationToken.None);
        Assert.Equal(JobState.Ready, stopped.State);
        Assert.Equal([0], stopController.StartedBlocks);

        await using var pauseController = new SequencedController();
        var paused = new JobCoordinator(pauseController, new PreflightService());
        await paused.ConnectAsync(CancellationToken.None);
        Assert.True((await paused.StartAsync(Setup(), new Recipe("test", 120, .2), Plan(Block(0), Block(1)), CancellationToken.None)).Passed);
        await paused.PauseAsync(CancellationToken.None);
        await paused.AdvanceExecutionAsync(CancellationToken.None);
        Assert.Equal(JobState.Paused, paused.State);
        Assert.Equal([0], pauseController.StartedBlocks);
    }

    [Fact]
    public async Task Start_copies_block_list_and_rejects_nonsequential_indices()
    {
        await using var controller = new SequencedController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var sourceBlocks = new List<BufferBlock> { Block(0), Block(1) };
        var mutablePlan = new PlanSnapshot("test", "hash", sourceBlocks, TimeSpan.Zero);
        Assert.True((await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2), mutablePlan, CancellationToken.None)).Passed);
        sourceBlocks.Clear();

        controller.CompleteCurrentBlock();
        await coordinator.AdvanceExecutionAsync(CancellationToken.None);
        Assert.Equal([0, 1], controller.StartedBlocks);

        await coordinator.StopAsync(CancellationToken.None);
        var invalid = await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2), Plan(Block(0), Block(2)), CancellationToken.None);
        Assert.False(invalid.Passed);
        Assert.Contains(invalid.Failures, failure => failure.Contains("索引"));
    }

    [Fact]
    public async Task Start_rejects_a_duplicate_request_without_replacing_the_running_job()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var plan = Plan(Block(0));

        Assert.True((await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2, 2), plan, CancellationToken.None)).Passed);
        var duplicate = await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2, 2), plan, CancellationToken.None);

        Assert.False(duplicate.Passed);
        Assert.Contains(duplicate.Failures, failure => failure.Contains("重复启动"));
        Assert.Equal(JobState.Running, coordinator.State);
    }

    [Fact]
    public async Task Connect_rejects_a_running_job_without_resetting_its_state()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var plan = Plan(Block(0));
        Assert.True((await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2, 2), plan, CancellationToken.None)).Passed);

        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.ConnectAsync(CancellationToken.None));

        Assert.Equal(JobState.Running, coordinator.State);
    }

    [Fact]
    public async Task Failed_reconnect_clears_the_last_safe_snapshot_and_marks_the_connection_unknown()
    {
        await using var controller = new SequencedController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        Assert.NotNull(coordinator.LatestSnapshot);

        controller.ThrowOnConnect = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.ConnectAsync(CancellationToken.None));

        Assert.Null(coordinator.LatestSnapshot);
        Assert.Equal(JobState.Unknown, coordinator.State);
    }

    [Fact]
    public async Task Start_fault_locks_and_clears_the_queue_when_the_controller_acknowledges_the_wrong_block()
    {
        await using var controller = new MismatchedAcceptedBlockController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);

        var result = await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2, 2), Plan(Block(0)), CancellationToken.None);

        Assert.False(result.Passed);
        Assert.Equal(JobState.FaultLocked, coordinator.State);
        Assert.True(controller.LaserOffRequested);
        Assert.True(controller.QueueCleared);
    }

    [Fact]
    public async Task Stop_reaches_ready_on_an_unverified_buffer_instead_of_declaring_unknown()
    {
        var controller = new FlakyMotionController { BufferUnverified = true };
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        Assert.Equal(JobState.Ready, coordinator.State);

        await coordinator.StopAsync(CancellationToken.None);

        // The laser-off and idle readbacks are the facts a stop can verify; an unverified queue is a
        // configuration gap and must not cost a reconnect.
        Assert.Equal(JobState.Ready, coordinator.State);
        Assert.False(coordinator.LatestSnapshot!.Buffer.Verified);
    }

    [Fact]
    public void Preflight_reports_an_unverified_buffer_instead_of_claiming_it_is_full()
    {
        var service = new PreflightService();
        var axis = new AxisSnapshot(new AxisPoint(new(0), new(0), new(0)), Homed: true, Alarm: false, Moving: false);
        var unverified = new DeviceSnapshot(DateTimeOffset.UtcNow, ConnectionState.Connected, axis, axis, axis,
            OutputState.Off, new BufferSnapshot(512, 0, false, Verified: false));

        var result = service.Validate(unverified, Setup(), new Recipe("test", 120, .2), Plan(Block(0)));

        Assert.Contains(result.Failures, failure => failure.Contains("未核验"));
        Assert.DoesNotContain("运动缓冲不为空。", result.Failures);
    }

    [Fact]
    public void Preflight_rejects_motion_and_a_recipe_larger_than_the_actual_controller_buffer()
    {
        var service = new PreflightService();

        var moving = service.Validate(Snapshot(moving: true), Setup(), new Recipe("test", 120, .2, 2), Plan(Block(0)));
        var oversized = service.Validate(Snapshot(capacity: 2), Setup(), new Recipe("test", 120, .2, 3), Plan(Block(0)), identifiedControllerBufferCapacity: 2);
        var invalidReportedCapacity = service.Validate(Snapshot(capacity: 0), Setup(), new Recipe("test", 120, .2, 2), Plan(Block(0)), identifiedControllerBufferCapacity: 512);

        Assert.Contains(moving.Failures, failure => failure.Contains("轴正在运动"));
        Assert.Contains(oversized.Failures, failure => failure.Contains("超过实际控制器容量"));
        Assert.Contains(invalidReportedCapacity.Failures, failure => failure.Contains("控制器报告的缓冲容量无效"));
    }

    [Fact]
    public async Task Software_stop_is_idempotent()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        await coordinator.StopAsync(CancellationToken.None);
        await coordinator.StopAsync(CancellationToken.None);
        Assert.Equal(JobState.Ready, coordinator.State);
    }

    [Fact]
    public async Task Refresh_reads_and_publishes_the_controller_snapshot_without_motion()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var notifications = 0;
        coordinator.StateChanged += (_, _) => notifications++;

        var snapshot = await coordinator.RefreshAsync(CancellationToken.None);

        Assert.Equal(snapshot, coordinator.LatestSnapshot);
        Assert.Equal(JobState.Ready, coordinator.State);
        Assert.Equal(ConnectionState.Connected, snapshot.Connection);
        Assert.Equal(1, notifications);
    }

    [Fact]
    public async Task Running_job_becomes_completed_only_after_the_controller_reports_idle_empty_and_ttl_off()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var setup = new PaperSetup(new(1000), new(1000), new(800), new(600), new(0), new(0), "dh-v1");
        var recipe = new Recipe("test", 120, .2) { RapidApproachDistanceMm = 0 };
        var plan = new TrajectoryPlanner(new DemoKinematicsModel(TestLimits.Wide)).Plan([new(new(-10), new(0)), new(new(10), new(0))], setup, recipe);
        await coordinator.ConnectAsync(CancellationToken.None);
        await coordinator.StartAsync(setup, recipe, plan, CancellationToken.None);

        await coordinator.RefreshAsync(CancellationToken.None);
        Assert.Equal(JobState.Running, coordinator.State);

        await controller.CompleteCurrentBlockForTestAsync(CancellationToken.None);
        await coordinator.RefreshAsync(CancellationToken.None);
        Assert.Equal(JobState.Completed, coordinator.State);

        await coordinator.RefreshAsync(CancellationToken.None);
        Assert.Equal(JobState.Completed, coordinator.State);
    }

    [Fact]
    public async Task Pause_performs_the_same_ttl_off_clear_and_readback_gate_as_a_controlled_stop()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var setup = new PaperSetup(new(1000), new(1000), new(800), new(600), new(0), new(0), "dh-v1");
        var recipe = new Recipe("test", 120, .2) { RapidApproachDistanceMm = 0 };
        var plan = new TrajectoryPlanner(new DemoKinematicsModel(TestLimits.Wide)).Plan([new(new(-10), new(0)), new(new(10), new(0))], setup, recipe);
        await coordinator.ConnectAsync(CancellationToken.None);
        await coordinator.StartAsync(setup, recipe, plan, CancellationToken.None);

        await coordinator.PauseAsync(CancellationToken.None);

        Assert.Equal(JobState.Paused, coordinator.State);
        Assert.Equal(OutputState.Off, coordinator.LatestSnapshot?.Laser);
        Assert.True(coordinator.LatestSnapshot?.Buffer.IsEmpty);

        await coordinator.RefreshAsync(CancellationToken.None);
        Assert.Equal(JobState.Paused, coordinator.State);
    }

    [Fact]
    public async Task Refresh_preserves_fault_lock_when_the_snapshot_is_otherwise_ready()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);

        var rejected = await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2), new PlanSnapshot("empty", "hash", [], TimeSpan.Zero), CancellationToken.None);
        Assert.False(rejected.Passed);
        Assert.Equal(JobState.FaultLocked, coordinator.State);

        await coordinator.RefreshAsync(CancellationToken.None);

        Assert.Equal(JobState.FaultLocked, coordinator.State);
    }

    [Fact]
    public async Task Stop_requires_a_connected_idle_readback_before_reporting_ready()
    {
        await using var controller = new MovingReadbackController();
        var coordinator = new JobCoordinator(controller, new PreflightService(),
            stopConfirmationTimeout: TimeSpan.FromMilliseconds(150), stopPollInterval: TimeSpan.FromMilliseconds(20));
        await coordinator.ConnectAsync(CancellationToken.None);

        await coordinator.StopAsync(CancellationToken.None);

        Assert.Equal(JobState.Unknown, coordinator.State);
    }

    [Fact]
    public async Task Stop_polls_until_two_consecutive_readbacks_confirm_the_stop()
    {
        await using var controller = new StopReadbackController { MovingReadsRemaining = 1 };
        var coordinator = new JobCoordinator(controller, new PreflightService(), stopPollInterval: TimeSpan.FromMilliseconds(1));
        await coordinator.ConnectAsync(CancellationToken.None);

        await coordinator.StopAsync(CancellationToken.None);

        // 首次读回轴仍在减速，随后连续两次读回满足停止条件才确认；关光发生两次，取消清缓冲一次。
        Assert.Equal(JobState.Ready, coordinator.State);
        Assert.Equal(2, controller.LaserOffRequests);
        Assert.Equal(1, controller.CancelRequests);
        Assert.Equal(3, controller.Reads);
        Assert.True(coordinator.LatestSnapshot!.Buffer.IsEmpty);
    }

    [Fact]
    public async Task Stop_timeout_reports_unconfirmed_and_keeps_the_last_readback()
    {
        await using var controller = new StopReadbackController { MovingReadsRemaining = int.MaxValue };
        var coordinator = new JobCoordinator(controller, new PreflightService(),
            stopConfirmationTimeout: TimeSpan.FromMilliseconds(200), stopPollInterval: TimeSpan.FromMilliseconds(20));
        await coordinator.ConnectAsync(CancellationToken.None);

        await coordinator.StopAsync(CancellationToken.None);

        // 超时不算成功：保留最后一次真实读回（轴仍在运动），禁止自动续传，启动被拒绝直到显式重连。
        Assert.Equal(JobState.Unknown, coordinator.State);
        Assert.NotNull(coordinator.LatestSnapshot);
        Assert.True(coordinator.LatestSnapshot!.X.Moving);
        Assert.Contains("停止未确认", coordinator.LastExecutionError);
        Assert.Contains("运动中", coordinator.LastExecutionError);
        var rejected = await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2), Plan(Block(0)), CancellationToken.None);
        Assert.False(rejected.Passed);
        Assert.Contains(rejected.Failures, failure => failure.Contains("重新连接"));
    }

    [Fact]
    public async Task Stop_reports_confirmed_with_the_cancel_error_when_the_readback_proves_the_stop()
    {
        await using var controller = new StopReadbackController { FailCancelAndClear = true };
        var coordinator = new JobCoordinator(controller, new PreflightService(), stopPollInterval: TimeSpan.FromMilliseconds(1));
        await coordinator.ConnectAsync(CancellationToken.None);

        await coordinator.StopAsync(CancellationToken.None);

        // 取消指令失败仍尽力完成关光-取消-再关光；读回证明停止后报就绪，但错误必须保留给界面。
        Assert.Equal(JobState.Ready, coordinator.State);
        Assert.Equal(2, controller.LaserOffRequests);
        Assert.Equal(1, controller.CancelRequests);
        Assert.NotNull(coordinator.LastStopIssue);
        Assert.Contains("取消运动并清空缓冲未确认", coordinator.LastStopIssue);
    }

    [Fact]
    public async Task Online_machine_configuration_is_rejected_before_controller_write_when_an_axis_is_moving()
    {
        await using var controller = new MovingReadbackController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            coordinator.ApplyMachineConfigurationAsync("{}", CancellationToken.None));

        Assert.Contains("仍在运动", error.Message);
        Assert.Equal(0, controller.ConfigurationApplyCalls);
    }

    [Fact]
    public async Task Online_machine_configuration_allows_ttl_output_when_axes_are_idle_and_buffer_is_empty()
    {
        await using var controller = new MovingReadbackController(moving: false, laser: OutputState.On);
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);

        await coordinator.ApplyMachineConfigurationAsync("{}", CancellationToken.None);

        Assert.Equal(1, controller.ConfigurationApplyCalls);
    }
    [Fact]
    public async Task Manual_laser_output_blocks_conflicting_actions_and_confirms_explicit_off()
    {
        await using var controller = new SequencedController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);

        await coordinator.StartManualLaserTestAsync(CancellationToken.None);

        Assert.True(coordinator.IsManualLaserTestActive);
        Assert.True(controller.ManualLaserOnRequested);
        Assert.Equal(OutputState.On, coordinator.LatestSnapshot?.Laser);
        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.StartHomingAsync(EngineeringAxis.X, CancellationToken.None));
        Assert.False((await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2), Plan(Block(0)), CancellationToken.None)).Passed);

        await coordinator.StopManualLaserTestAsync("手动关闭", CancellationToken.None);

        Assert.False(coordinator.IsManualLaserTestActive);
        Assert.Equal("手动关闭", coordinator.LastManualLaserTestStopReason);
        Assert.Equal(OutputState.Off, coordinator.LatestSnapshot?.Laser);
    }

    [Fact]
    public async Task Manual_laser_output_stays_on_until_explicitly_closed()
    {
        await using var controller = new SequencedController();
        var clock = new ControllableJobClock();
        var coordinator = new JobCoordinator(controller, new PreflightService(), clock);
        await coordinator.ConnectAsync(CancellationToken.None);

        await coordinator.StartManualLaserTestAsync(CancellationToken.None);
        clock.Advance();
        await coordinator.RefreshAsync(CancellationToken.None);
        Assert.Equal(0, clock.DelayCalls);
        Assert.True(coordinator.IsManualLaserTestActive);
        Assert.Equal(OutputState.On, coordinator.LatestSnapshot?.Laser);

        await coordinator.StopManualLaserTestAsync("手动关闭", CancellationToken.None);
        Assert.False(coordinator.IsManualLaserTestActive);
        Assert.Equal(OutputState.Off, coordinator.LatestSnapshot?.Laser);
    }

    [Fact]
    public async Task Manual_laser_stop_fault_locks_when_off_readback_cannot_be_confirmed()
    {
        await using var controller = new SequencedController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        await coordinator.StartManualLaserTestAsync(CancellationToken.None);
        controller.IgnoreLaserOff = true;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            coordinator.StopManualLaserTestAsync("按住释放", CancellationToken.None));

        Assert.Contains("锁定后续动作", error.Message);
        Assert.Equal(JobState.FaultLocked, coordinator.State);
        Assert.False(coordinator.IsManualLaserTestActive);
        Assert.Equal(OutputState.On, coordinator.LatestSnapshot?.Laser);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            coordinator.StartHomingAsync(EngineeringAxis.X, CancellationToken.None));
    }

    [Fact]
    public async Task Manual_laser_test_is_rejected_by_the_simulator_without_faking_physical_output()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.StartManualLaserTestAsync(CancellationToken.None));

        Assert.Contains("不支持手动真实激光", error.Message);
        Assert.False(coordinator.IsManualLaserTestActive);
        Assert.Equal(OutputState.Off, coordinator.LatestSnapshot?.Laser);
    }

    [Fact]
    public async Task Confirm_homing_delegates_to_the_controller_and_refreshes_the_snapshot()
    {
        await using var controller = new FlakyMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);

        await coordinator.ConfirmHomingAsync(CancellationToken.None);

        Assert.Equal(1, controller.ConfirmHomingCalls);
        Assert.NotNull(coordinator.LatestSnapshot);
    }

    [Fact]
    public async Task Confirm_homing_is_rejected_by_the_simulator()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.ConfirmHomingAsync(CancellationToken.None));

        Assert.Contains("模拟控制器不支持", error.Message);
    }

    [Fact]
    public async Task Move_axes_to_position_stays_allowed_with_the_manual_laser_on_and_keeps_the_beam()
    {
        await using var controller = new FlakyMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        await coordinator.StartManualLaserTestAsync(CancellationToken.None);
        Assert.True(coordinator.IsManualLaserTestActive);

        await coordinator.MoveAxesToAsync(new Dictionary<EngineeringAxis, double>
        {
            [EngineeringAxis.X] = 10,
            [EngineeringAxis.A] = -5,
            [EngineeringAxis.B] = 3
        }, "测试定位", CancellationToken.None, standbySpeedMmPerSecond: 300);

        // 手动激光开启期间定位被放行：不强制关光，速度与保持出光标记逐轴下发，会话不被结束。
        Assert.Equal([300d, 300d, 300d], controller.RapidMoves.Select(move => move.Speed));
        Assert.All(controller.RapidMoves, move => Assert.True(move.KeepLaser));
        Assert.Equal(0, controller.LaserOffCalls);
        Assert.True(coordinator.IsManualLaserTestActive);
        Assert.Equal(OutputState.On, coordinator.LatestSnapshot?.Laser);
    }

    [Fact]
    public async Task Move_axes_to_position_without_a_manual_laser_still_forces_the_laser_off_and_forwards_the_speed()
    {
        await using var controller = new FlakyMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);

        await coordinator.MoveAxesToAsync(new Dictionary<EngineeringAxis, double>
        {
            [EngineeringAxis.X] = 10,
            [EngineeringAxis.A] = -5,
            [EngineeringAxis.B] = 3
        }, "测试定位", CancellationToken.None, standbySpeedMmPerSecond: 300);

        Assert.Equal(1, controller.LaserOffCalls);
        Assert.All(controller.RapidMoves, move => Assert.False(move.KeepLaser));
        Assert.All(controller.RapidMoves, move => Assert.Equal(300d, move.Speed));
    }

    [Fact]
    public async Task Manual_laser_still_blocks_homing_while_positioning_is_allowed()
    {
        await using var controller = new FlakyMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        await coordinator.StartManualLaserTestAsync(CancellationToken.None);

        var homing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            coordinator.StartHomingAsync(EngineeringAxis.X, CancellationToken.None));
        Assert.Contains("手动激光输出已开启", homing.Message);
        // 定位放行不代表其余工程动作放行：回零仍然要求先关光。
        Assert.Equal(0, controller.LaserOffCalls);
    }

    private static PaperSetup Setup() => new(new(1000), new(1000), new(800), new(600), new(0), new(0), "dh-v1");

    private static PlanSnapshot Plan(params BufferBlock[] blocks) => new("test", "hash", blocks, TimeSpan.Zero);

    private static BufferBlock Block(int index) => new(
        index,
        // 40 位于旧 ±73 与新 2～148 两种有效范围的交集，两种仿真控制器都能接受。
        [
            new MotionCommand(new AxisPoint(new(40 + index), new(0), new(0)), LaserGate.Off),
            new MotionCommand(new AxisPoint(new(41 + index), new(0), new(0)), LaserGate.Off, true)
        ],
        "hash");

    private static DeviceSnapshot Snapshot(bool moving = false, int capacity = 512, OutputState laser = OutputState.Off)
    {
        var axis = new AxisSnapshot(new AxisPoint(new(0), new(0), new(0)), Homed: true, Alarm: false, Moving: moving);
        return new DeviceSnapshot(DateTimeOffset.UtcNow, ConnectionState.Connected, axis, axis, axis, laser, new BufferSnapshot(capacity, 0, true));
    }

    private sealed class ControllableJobClock : IJobClock
    {
        public int DelayCalls { get; private set; }
        public DateTimeOffset UtcNow { get; } = new(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);

        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            DelayCalls++;
            return Task.CompletedTask;
        }

        public void Advance() { }
    }

    [Fact]
    public async Task Move_axes_to_position_sends_all_three_targets_after_forcing_the_laser_off()
    {
        await using var controller = new FlakyMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);

        await coordinator.MoveAxesToAsync(new Dictionary<EngineeringAxis, double>
        {
            [EngineeringAxis.X] = 10,
            [EngineeringAxis.A] = -5,
            [EngineeringAxis.B] = 3
        }, "测试定位", CancellationToken.None);

        Assert.Equal([(EngineeringAxis.X, 10d), (EngineeringAxis.A, -5d), (EngineeringAxis.B, 3d)], controller.Moves);
    }

    [Fact]
    public async Task Move_axes_to_position_rejects_targets_outside_the_safe_soft_range()
    {
        await using var controller = new FlakyMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            coordinator.MoveAxesToAsync(new Dictionary<EngineeringAxis, double>
            {
                [EngineeringAxis.X] = 74.5,
                [EngineeringAxis.A] = 0,
                [EngineeringAxis.B] = 0
            }, "测试定位", CancellationToken.None));

        // ±75 扣除 2 mm 裕量后为 ±73：74.5 越界，且不能发出任何移动。
        Assert.Contains("软限位安全范围", refusal.Message);
        Assert.Empty(controller.Moves);
    }

    [Fact]
    public async Task Move_axes_to_position_rejects_an_unhomed_or_moving_axis()
    {
        await using var controller = new FlakyMotionController { Homed = false };
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);

        var unhomed = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            coordinator.MoveAxesToAsync(new Dictionary<EngineeringAxis, double>
            {
                [EngineeringAxis.X] = 0,
                [EngineeringAxis.A] = 0,
                [EngineeringAxis.B] = 0
            }, "测试定位", CancellationToken.None));
        Assert.Contains("X 轴未回零", unhomed.Message);
        Assert.Empty(controller.Moves);

        await using var movingController = new FlakyMotionController();
        var movingCoordinator = new JobCoordinator(movingController, new PreflightService());
        await movingCoordinator.ConnectAsync(CancellationToken.None);
        movingController.Advance(EngineeringAxis.B, 2);

        var moving = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            movingCoordinator.MoveAxesToAsync(new Dictionary<EngineeringAxis, double>
            {
                [EngineeringAxis.X] = 0,
                [EngineeringAxis.A] = 0,
                [EngineeringAxis.B] = 0
            }, "测试定位", CancellationToken.None));
        Assert.Contains("三轴仍在运动", moving.Message);
        Assert.Empty(movingController.Moves);
    }

    /// <summary>
    /// Controller double for the stop confirmation: reports a moving axis for the first
    /// <see cref="MovingReadsRemaining"/> reads (the deceleration window) and idle afterwards, and can
    /// refuse the cancel-and-clear command to model one axis failing the stop while others take it.
    /// </summary>
    private sealed class StopReadbackController : IMotionController
    {
        private OutputState _laser = OutputState.Off;
        public int MovingReadsRemaining { get; set; }
        public bool FailCancelAndClear { get; set; }
        public int LaserOffRequests { get; private set; }
        public int CancelRequests { get; private set; }
        public int Reads { get; private set; }

        public Task<DeviceIdentity> ConnectAsync(CancellationToken cancellationToken) => Task.FromResult(new DeviceIdentity("test", "test", 512));

        public Task<DeviceSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken)
        {
            Reads++;
            var moving = MovingReadsRemaining > 0;
            if (moving) MovingReadsRemaining--;
            var axis = new AxisSnapshot(new AxisPoint(new(0), new(0), new(0)), Homed: true, Alarm: false, Moving: moving);
            return Task.FromResult(new DeviceSnapshot(DateTimeOffset.UtcNow, ConnectionState.Connected, axis, axis, axis,
                _laser, new BufferSnapshot(512, 0, true)));
        }

        public Task<AcceptedBlock> PreloadAsync(BufferBlock block, CancellationToken cancellationToken) => Task.FromResult(new AcceptedBlock(block.Index, block.Commands.Count));
        public Task StartPreloadedAsync(int blockIndex, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task RequestImmediateLaserOffAsync(CancellationToken cancellationToken) { LaserOffRequests++; _laser = OutputState.Off; return Task.CompletedTask; }
        public Task CancelAndClearAsync(CancellationToken cancellationToken)
        {
            CancelRequests++;
            if (FailCancelAndClear) throw new InvalidOperationException("cancel failed on one axis");
            return Task.CompletedTask;
        }
        public Task StartHomingAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ApplyAxisProfileAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StartJogAsync(EngineeringAxis axis, double distance, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAxisAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class MovingReadbackController : IMotionController, IMachineConfigurationApplier
    {        private readonly bool _moving;
        private readonly OutputState _laser;

        public MovingReadbackController(bool moving = true, OutputState laser = OutputState.Off)
        {
            _moving = moving;
            _laser = laser;
        }
        public int ConfigurationApplyCalls { get; private set; }
        public Task<DeviceIdentity> ConnectAsync(CancellationToken cancellationToken) => Task.FromResult(new DeviceIdentity("test", "test", 512));
        public Task<DeviceSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken) => Task.FromResult(Snapshot(_moving, laser: _laser));
        public Task<AcceptedBlock> PreloadAsync(BufferBlock block, CancellationToken cancellationToken) => Task.FromException<AcceptedBlock>(new NotSupportedException());
        public Task StartPreloadedAsync(int blockIndex, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task RequestImmediateLaserOffAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task CancelAndClearAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StartHomingAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ApplyAxisProfileAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StartJogAsync(EngineeringAxis axis, double distance, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAxisAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<MachineConfigurationApplyResult> ApplyMachineConfigurationAsync(string configurationJson, CancellationToken cancellationToken)
        {
            ConfigurationApplyCalls++;
            return Task.FromResult(new MachineConfigurationApplyResult(false, 0));
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class MismatchedAcceptedBlockController : IMotionController
    {
        public bool LaserOffRequested { get; private set; }
        public bool QueueCleared { get; private set; }

        public Task<DeviceIdentity> ConnectAsync(CancellationToken cancellationToken) => Task.FromResult(new DeviceIdentity("test", "test", 512));
        public Task<DeviceSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken) => Task.FromResult(Snapshot());
        public Task<AcceptedBlock> PreloadAsync(BufferBlock block, CancellationToken cancellationToken) => Task.FromResult(new AcceptedBlock(block.Index + 1, block.Commands.Count));
        public Task StartPreloadedAsync(int blockIndex, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task RequestImmediateLaserOffAsync(CancellationToken cancellationToken) { LaserOffRequested = true; return Task.CompletedTask; }
        public Task CancelAndClearAsync(CancellationToken cancellationToken) { QueueCleared = true; return Task.CompletedTask; }
        public Task StartHomingAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ApplyAxisProfileAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StartJogAsync(EngineeringAxis axis, double distance, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAxisAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SequencedController : IMotionController
    {
        public AxisDynamicProfile? XDynamicProfile { get; set; }
        public AxisDynamicProfile? TryGetDynamicProfile(EngineeringAxis axis) =>
            axis == EngineeringAxis.X ? XDynamicProfile : null;

        private BufferBlock? _block;
        private bool _moving;
        private OutputState _laser = OutputState.Off;

        public bool ThrowOnRead { get; set; }
        public bool ThrowOnConnect { get; set; }
        public int? AcceptedItemsOverride { get; set; }
        public bool Alarm { get; set; }
        public bool LaserOffRequested { get; private set; }
        public TaskCompletionSource LaserOffObserved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IgnoreLaserOff { get; set; }
        public bool QueueCleared { get; private set; }
        public bool ManualLaserOnRequested { get; private set; }
        public List<int> StartedBlocks { get; } = [];

        public Task<DeviceIdentity> ConnectAsync(CancellationToken cancellationToken)
        {
            if (ThrowOnConnect) throw new InvalidOperationException("connect failed");
            return Task.FromResult(new DeviceIdentity("test", "test", 512));
        }

        public Task<DeviceSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken)
        {
            if (ThrowOnRead) throw new InvalidOperationException("read failed");
            var axis = new AxisSnapshot(new AxisPoint(new(0), new(0), new(0)), Homed: true, Alarm: Alarm, Moving: _moving);
            return Task.FromResult(new DeviceSnapshot(DateTimeOffset.UtcNow, ConnectionState.Connected, axis, axis, axis, _laser, new BufferSnapshot(512, _block?.Commands.Count ?? 0, _block is null)));
        }

        public Task<AcceptedBlock> PreloadAsync(BufferBlock block, CancellationToken cancellationToken)
        {
            if (_block is not null || _moving) throw new InvalidOperationException("controller is busy");
            _block = block;
            return Task.FromResult(new AcceptedBlock(block.Index, AcceptedItemsOverride ?? block.Commands.Count));
        }

        public Task StartPreloadedAsync(int blockIndex, CancellationToken cancellationToken)
        {
            if (_block?.Index != blockIndex) throw new InvalidOperationException("wrong block");
            _moving = true;
            StartedBlocks.Add(blockIndex);
            return Task.CompletedTask;
        }

        public Task RequestImmediateLaserOffAsync(CancellationToken cancellationToken) { LaserOffRequested = true; if (!IgnoreLaserOff) _laser = OutputState.Off; LaserOffObserved.TrySetResult(); return Task.CompletedTask; }
        public Task RequestManualLaserOnAsync(CancellationToken cancellationToken)
        {
            if (_moving || _block is not null || _laser != OutputState.Off)
                return Task.FromException(new InvalidOperationException("controller is not idle"));
            ManualLaserOnRequested = true;
            _laser = OutputState.On;
            return Task.CompletedTask;
        }
        public Task CancelAndClearAsync(CancellationToken cancellationToken) { QueueCleared = true; _block = null; _moving = false; _laser = OutputState.Off; return Task.CompletedTask; }
        public Task StartHomingAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ApplyAxisProfileAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StartJogAsync(EngineeringAxis axis, double distance, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAxisAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
        public void SetLaser(OutputState laser) => _laser = laser;
        public void CompleteCurrentBlock(OutputState laser = OutputState.Off) { _block = null; _moving = false; _laser = laser; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
