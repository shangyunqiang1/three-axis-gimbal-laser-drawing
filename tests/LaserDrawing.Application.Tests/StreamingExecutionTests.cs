using LaserDrawing.Application;
using LaserDrawing.Device;
using LaserDrawing.Domain;

namespace LaserDrawing.Application.Tests;

public sealed class StreamingExecutionTests
{
    [Fact]
    public async Task Running_execution_appends_a_new_block_without_a_second_resume()
    {
        await using var controller = new StreamingController { AppendAllowed = false };
        var coordinator = await StartAsync(controller, Plan(3));

        controller.AppendAllowed = true;
        await coordinator.AdvanceExecutionAsync(CancellationToken.None);

        Assert.Equal([0], controller.ResumedBlocks);
        Assert.Equal([1, 1, 2], controller.AppendAttempts);
        Assert.Equal([1, 2], controller.AcceptedAppends);
        Assert.Equal(3, coordinator.SubmittedBlockCount);
        Assert.Equal(JobState.Running, coordinator.State);
    }

    [Fact]
    public async Task Insufficient_capacity_retries_the_same_block_without_duplicate_submission()
    {
        await using var controller = new StreamingController { AppendAllowed = false };
        var coordinator = await StartAsync(controller, Plan(3));

        await coordinator.AdvanceExecutionAsync(CancellationToken.None);
        Assert.Equal(1, coordinator.SubmittedBlockCount);
        Assert.Equal([1, 1], controller.AppendAttempts);
        Assert.Empty(controller.AcceptedAppends);

        controller.AppendAllowed = true;
        await coordinator.AdvanceExecutionAsync(CancellationToken.None);

        Assert.Equal([1, 1, 1, 2], controller.AppendAttempts);
        Assert.Equal([1, 2], controller.AcceptedAppends);
        Assert.Equal(3, coordinator.SubmittedBlockCount);
        Assert.Equal([0], controller.ResumedBlocks);
    }

    [Fact]
    public async Task Start_prefills_available_blocks_in_order_and_completes_only_after_the_queue_drains()
    {
        await using var controller = new StreamingController { AppendAllowed = true };
        var coordinator = await StartAsync(controller, Plan(4));

        Assert.Equal([1, 2, 3], controller.AppendAttempts);
        Assert.Equal([1, 2, 3], controller.AcceptedAppends);
        Assert.Equal([0], controller.ResumedBlocks);
        Assert.Equal(4, coordinator.SubmittedBlockCount);

        await coordinator.AdvanceExecutionAsync(CancellationToken.None);
        Assert.Equal(JobState.Running, coordinator.State);
        Assert.Equal(0, coordinator.CompletedBlockCount);

        controller.Drain();
        await coordinator.AdvanceExecutionAsync(CancellationToken.None);

        Assert.Equal(JobState.Completed, coordinator.State);
        Assert.Equal(4, coordinator.CompletedBlockCount);
    }

    [Fact]
    public async Task A_streaming_underflow_faults_and_never_automatically_resumes()
    {
        await using var controller = new StreamingController { AppendAllowed = false };
        var coordinator = await StartAsync(controller, Plan(2));

        controller.Drain();
        await coordinator.AdvanceExecutionAsync(CancellationToken.None);

        Assert.Equal(JobState.FaultLocked, coordinator.State);
        Assert.Contains("缓冲已耗尽", coordinator.LastExecutionError);
        Assert.True(controller.LaserOffRequests > 0);
        Assert.True(controller.QueueCleared);
        Assert.Equal([0], controller.ResumedBlocks);
        var appendAttemptsAtFault = controller.AppendAttempts.Count;

        controller.AppendAllowed = true;
        await coordinator.AdvanceExecutionAsync(CancellationToken.None);

        Assert.Equal(appendAttemptsAtFault, controller.AppendAttempts.Count);
        Assert.Empty(controller.AcceptedAppends);
    }

    [Fact]
    public async Task Stop_clears_streaming_execution_and_prevents_later_appends()
    {
        await using var controller = new StreamingController { AppendAllowed = false };
        var coordinator = await StartAsync(controller, Plan(2));
        var appendAttemptsBeforeStop = controller.AppendAttempts.Count;

        await coordinator.StopAsync(CancellationToken.None);
        controller.AppendAllowed = true;
        await coordinator.AdvanceExecutionAsync(CancellationToken.None);

        Assert.Equal(JobState.Ready, coordinator.State);
        Assert.True(controller.QueueCleared);
        Assert.Equal(appendAttemptsBeforeStop, controller.AppendAttempts.Count);
    }

    [Fact]
    public async Task A_bad_dynamic_append_acknowledgement_turns_laser_off_and_clears_the_queue()
    {
        await using var controller = new StreamingController { AppendAllowed = false };
        var coordinator = await StartAsync(controller, Plan(2));
        controller.AppendAllowed = true;
        controller.ReturnPartialAck = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.AdvanceExecutionAsync(CancellationToken.None));

        Assert.Equal(JobState.Unknown, coordinator.State);
        Assert.Contains("动态补给确认", coordinator.LastExecutionError);
        Assert.True(controller.LaserOffRequests > 0);
        Assert.True(controller.QueueCleared);
    }

    [Fact]
    public async Task A_read_failure_during_streaming_clears_the_plan_and_cannot_append_afterward()
    {
        await using var controller = new StreamingController { AppendAllowed = false };
        var coordinator = await StartAsync(controller, Plan(2));
        var appendAttemptsBeforeFailure = controller.AppendAttempts.Count;
        controller.ThrowOnRead = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.AdvanceExecutionAsync(CancellationToken.None));

        controller.ThrowOnRead = false;
        controller.AppendAllowed = true;
        await coordinator.AdvanceExecutionAsync(CancellationToken.None);

        Assert.Equal(JobState.Unknown, coordinator.State);
        Assert.True(controller.QueueCleared);
        Assert.True(controller.LaserOffRequests > 0);
        Assert.Equal(appendAttemptsBeforeFailure, controller.AppendAttempts.Count);
    }

    [Fact]
    public async Task Completion_tolerates_the_controllers_held_line_slot()
    {
        // 现场 ECI3428：队列排空后控制器仍保留最后一段的一个直线槽位（MERGE 保持），
        // 占用读回 1 而不是 0；队列排空信号（运动数 0）才是完成判据。
        await using var controller = new StreamingController { AppendAllowed = true, HeldSlotsAfterDrain = 1 };
        var coordinator = await StartAsync(controller, Plan(2));

        controller.Drain();
        await coordinator.AdvanceExecutionAsync(CancellationToken.None);

        Assert.Equal(JobState.Completed, coordinator.State);
        Assert.Equal(1, coordinator.LatestSnapshot!.Buffer.AcceptedItems);
    }

    [Fact]
    public async Task Start_rejects_a_plan_whose_laser_gate_delays_no_longer_match_the_recipe()
    {
        // 预检之后修改等待参数时，旧计划必须整体过期，不能在半个作业中混用新旧参数。
        await using var controller = new StreamingController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var plan = Plan(2) with { LaserTiming = new LaserGateTiming(10, 20) };

        var result = await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2), plan, CancellationToken.None);

        Assert.False(result.Passed);
        Assert.Contains("激光等待参数与当前配方不一致", result.Failures.Single());
    }

    [Fact]
    public async Task Start_rejects_stale_corner_fidelity_configuration()
    {
        await using var controller = new StreamingController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var plan = Plan(2) with { PreserveCorners = true };
        var result = await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2), plan, CancellationToken.None);
        Assert.False(result.Passed);
        Assert.Contains("尖角保真选项与当前配方不一致", result.Failures.Single());
    }

    [Fact]
    public async Task Start_rejects_a_plan_whose_corner_fidelity_min_line_length_no_longer_matches()
    {
        // 预检之后改动最小直线长度会改变哪些转角停车，旧计划不能带着旧转角速度继续执行。
        await using var controller = new StreamingController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var plan = Plan(2) with { PreserveCorners = true, CornerFidelityMinLineLengthMm = 5 };
        var recipe = new Recipe("test", 120, .2) { PreserveCorners = true, CornerFidelityMinLineLengthMm = 2 };

        var result = await coordinator.StartAsync(Setup(), recipe, plan, CancellationToken.None);

        Assert.False(result.Passed);
        Assert.Contains("尖角保真最小直线长度与当前配方不一致", result.Failures.Single());
    }

    [Fact]
    public async Task Stop_confirms_when_only_the_controllers_held_slot_remains()
    {
        await using var controller = new StreamingController { AppendAllowed = false, HeldSlotsAfterDrain = 1 };
        var coordinator = await StartAsync(controller, Plan(2));

        controller.Drain();
        await coordinator.StopAsync(CancellationToken.None);

        Assert.Equal(JobState.Ready, coordinator.State);
    }

    private static async Task<JobCoordinator> StartAsync(StreamingController controller, PlanSnapshot plan)
    {
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var result = await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2), plan, CancellationToken.None);
        Assert.True(result.Passed, string.Join(" ", result.Failures));
        return coordinator;
    }

    private static PaperSetup Setup() => new(new(1000), new(0), new(210), new(297), new(0), new(0), "test");

    private static PlanSnapshot Plan(int count) => new("stream", "hash", Enumerable.Range(0, count).Select(Block).ToArray(), TimeSpan.Zero);

    private static BufferBlock Block(int index) => new(index,
    [
        new MotionCommand(new AxisPoint(new(75 + index), new(0), new(0)), LaserGate.Off),
        new MotionCommand(new AxisPoint(new(75 + index + .25), new(0), new(0)), LaserGate.On),
        new MotionCommand(new AxisPoint(new(75 + index + .5), new(0), new(0)), LaserGate.Off, true)
    ], $"stream-{index}");

    private sealed class StreamingController : IMotionController, IStreamingMotionController
    {
        private bool _moving;
        private int _occupied;
        private OutputState _laser = OutputState.Off;

        public bool AppendAllowed { get; set; }
        public bool ReturnPartialAck { get; set; }
        public bool ThrowOnRead { get; set; }
        /// <summary>Line slots the controller keeps allocated after a full drain (field ECI3428 keeps one).</summary>
        public int HeldSlotsAfterDrain { get; set; }
        public bool QueueCleared { get; private set; }
        public int LaserOffRequests { get; private set; }
        public List<int> ResumedBlocks { get; } = [];
        public List<int> AppendAttempts { get; } = [];
        public List<int> AcceptedAppends { get; } = [];

        public Task<DeviceIdentity> ConnectAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new DeviceIdentity("stream", "test", 512));

        public Task<DeviceSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken)
        {
            if (ThrowOnRead) throw new InvalidOperationException("read failed");
            var point = new AxisPoint(new(0), new(0), new(0));
            var axis = new AxisSnapshot(point, Homed: true, Alarm: false, Moving: _moving);
            return Task.FromResult(new DeviceSnapshot(DateTimeOffset.UtcNow, ConnectionState.Connected, axis, axis, axis,
                _laser, new BufferSnapshot(512, _occupied, _occupied <= HeldSlotsAfterDrain)));
        }

        public Task<AcceptedBlock> PreloadAsync(BufferBlock block, CancellationToken cancellationToken)
        {
            _occupied += block.ControllerInstructionCount;
            return Task.FromResult(new AcceptedBlock(block.Index, block.Commands.Count));
        }

        public Task<AcceptedBlock?> TryAppendAsync(BufferBlock block, CancellationToken cancellationToken)
        {
            AppendAttempts.Add(block.Index);
            if (!AppendAllowed) return Task.FromResult<AcceptedBlock?>(null);
            _occupied += block.ControllerInstructionCount;
            AcceptedAppends.Add(block.Index);
            var acceptedItems = ReturnPartialAck ? block.Commands.Count - 1 : block.Commands.Count;
            return Task.FromResult<AcceptedBlock?>(new AcceptedBlock(block.Index, acceptedItems));
        }

        public Task StartPreloadedAsync(int blockIndex, CancellationToken cancellationToken)
        {
            _moving = true;
            ResumedBlocks.Add(blockIndex);
            return Task.CompletedTask;
        }

        public Task RequestImmediateLaserOffAsync(CancellationToken cancellationToken)
        {
            LaserOffRequests++;
            _laser = OutputState.Off;
            return Task.CompletedTask;
        }

        public Task CancelAndClearAsync(CancellationToken cancellationToken)
        {
            QueueCleared = true;
            _occupied = 0;
            _moving = false;
            _laser = OutputState.Off;
            return Task.CompletedTask;
        }

        public Task StartHomingAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ApplyAxisProfileAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StartJogAsync(EngineeringAxis axis, double distance, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAxisAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
        public void Drain()
        {
            _moving = false;
            _occupied = HeldSlotsAfterDrain;
            _laser = OutputState.Off;
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
