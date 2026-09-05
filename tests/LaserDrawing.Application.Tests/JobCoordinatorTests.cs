using LaserDrawing.Application;
using LaserDrawing.Device;
using LaserDrawing.Device.Simulator;
using LaserDrawing.Domain;

namespace LaserDrawing.Application.Tests;

public class JobCoordinatorTests
{
    [Fact]
    public async Task Start_requires_connection_and_then_preloads_a_valid_block()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var setup = new PaperSetup(new(1000), new(1000), new(800), new(600), new(0), new(0), "dh-v1");
        var recipe = new Recipe("test", 120, .2);
        var plan = new TrajectoryPlanner(new DemoKinematicsModel(SoftLimits.Default)).Plan([new(new(-10), new(0)), new(new(10), new(0))], setup, recipe);
        var offline = await coordinator.StartAsync(setup, recipe, plan, true, CancellationToken.None);
        Assert.False(offline.Passed);
        await coordinator.ConnectAsync(CancellationToken.None);
        var started = await coordinator.StartAsync(setup, recipe, plan, true, CancellationToken.None);
        Assert.True(started.Passed);
        Assert.Equal(JobState.Running, coordinator.State);
    }

    [Fact]
    public async Task Start_rejects_a_multi_block_plan_before_preloading_any_motion()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);

        var result = await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2, 2), Plan(Block(0), Block(1)), true, CancellationToken.None);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, failure => failure.Contains("多个缓冲块"));
        Assert.Equal(JobState.FaultLocked, coordinator.State);
        Assert.True((await controller.ReadSnapshotAsync(CancellationToken.None)).Buffer.IsEmpty);
    }

    [Fact]
    public async Task Start_rejects_a_duplicate_request_without_replacing_the_running_job()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var plan = Plan(Block(0));

        Assert.True((await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2, 2), plan, true, CancellationToken.None)).Passed);
        var duplicate = await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2, 2), plan, true, CancellationToken.None);

        Assert.False(duplicate.Passed);
        Assert.Contains(duplicate.Failures, failure => failure.Contains("重复启动"));
        Assert.Equal(JobState.Running, coordinator.State);
    }

    [Fact]
    public async Task Connect_rejects_a_running_job_without_resetting_its_state()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var plan = Plan(Block(0));
        Assert.True((await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2, 2), plan, true, CancellationToken.None)).Passed);

        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.ConnectAsync(CancellationToken.None));

        Assert.Equal(JobState.Running, coordinator.State);
    }

    [Fact]
    public async Task Start_fault_locks_and_clears_the_queue_when_the_controller_acknowledges_the_wrong_block()
    {
        await using var controller = new MismatchedAcceptedBlockController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);

        var result = await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2, 2), Plan(Block(0)), true, CancellationToken.None);

        Assert.False(result.Passed);
        Assert.Equal(JobState.FaultLocked, coordinator.State);
        Assert.True(controller.LaserOffRequested);
        Assert.True(controller.QueueCleared);
    }

    [Fact]
    public void Preflight_rejects_motion_and_a_recipe_larger_than_the_actual_controller_buffer()
    {
        var service = new PreflightService();

        var moving = service.Validate(Snapshot(moving: true), Setup(), new Recipe("test", 120, .2, 2), Plan(Block(0)), true);
        var oversized = service.Validate(Snapshot(capacity: 2), Setup(), new Recipe("test", 120, .2, 3), Plan(Block(0)), true, identifiedControllerBufferCapacity: 2);
        var invalidReportedCapacity = service.Validate(Snapshot(capacity: 0), Setup(), new Recipe("test", 120, .2, 2), Plan(Block(0)), true, identifiedControllerBufferCapacity: 512);

        Assert.Contains(moving.Failures, failure => failure.Contains("轴正在运动"));
        Assert.Contains(oversized.Failures, failure => failure.Contains("超过实际控制器容量"));
        Assert.Contains(invalidReportedCapacity.Failures, failure => failure.Contains("控制器报告的缓冲容量无效"));
    }

    [Fact]
    public async Task Software_stop_is_idempotent()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        await coordinator.StopAsync(CancellationToken.None);
        await coordinator.StopAsync(CancellationToken.None);
        Assert.Equal(JobState.Ready, coordinator.State);
    }

    [Fact]
    public async Task Refresh_reads_and_publishes_the_controller_snapshot_without_motion()
    {
        await using var controller = new SimulatedMotionController();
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
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var setup = new PaperSetup(new(1000), new(1000), new(800), new(600), new(0), new(0), "dh-v1");
        var recipe = new Recipe("test", 120, .2);
        var plan = new TrajectoryPlanner(new DemoKinematicsModel(SoftLimits.Default)).Plan([new(new(-10), new(0)), new(new(10), new(0))], setup, recipe);
        await coordinator.ConnectAsync(CancellationToken.None);
        await coordinator.StartAsync(setup, recipe, plan, true, CancellationToken.None);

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
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var setup = new PaperSetup(new(1000), new(1000), new(800), new(600), new(0), new(0), "dh-v1");
        var recipe = new Recipe("test", 120, .2);
        var plan = new TrajectoryPlanner(new DemoKinematicsModel(SoftLimits.Default)).Plan([new(new(-10), new(0)), new(new(10), new(0))], setup, recipe);
        await coordinator.ConnectAsync(CancellationToken.None);
        await coordinator.StartAsync(setup, recipe, plan, true, CancellationToken.None);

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
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);

        var rejected = await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2), new PlanSnapshot("empty", "hash", [], TimeSpan.Zero), true, CancellationToken.None);
        Assert.False(rejected.Passed);
        Assert.Equal(JobState.FaultLocked, coordinator.State);

        await coordinator.RefreshAsync(CancellationToken.None);

        Assert.Equal(JobState.FaultLocked, coordinator.State);
    }

    [Fact]
    public async Task Stop_requires_a_connected_idle_readback_before_reporting_ready()
    {
        await using var controller = new MovingReadbackController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);

        await coordinator.StopAsync(CancellationToken.None);

        Assert.Equal(JobState.Unknown, coordinator.State);
    }

    private static PaperSetup Setup() => new(new(1000), new(1000), new(800), new(600), new(0), new(0), "dh-v1");

    private static PlanSnapshot Plan(params BufferBlock[] blocks) => new("test", "hash", blocks, TimeSpan.Zero);

    private static BufferBlock Block(int index) => new(
        index,
        [
            new MotionCommand(new AxisPoint(new(0), new(0), new(0)), LaserGate.Off),
            new MotionCommand(new AxisPoint(new(1), new(0), new(0)), LaserGate.Off, true)
        ],
        "hash");

    private static DeviceSnapshot Snapshot(bool moving = false, int capacity = 512)
    {
        var axis = new AxisSnapshot(new AxisPoint(new(0), new(0), new(0)), Homed: true, Alarm: false, Moving: moving);
        return new DeviceSnapshot(DateTimeOffset.UtcNow, ConnectionState.Connected, axis, axis, axis, OutputState.Off, new BufferSnapshot(capacity, 0, true));
    }

    private sealed class MovingReadbackController : IMotionController
    {
        public Task<DeviceIdentity> ConnectAsync(CancellationToken cancellationToken) => Task.FromResult(new DeviceIdentity("test", "test", 512));
        public Task<DeviceSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken) => Task.FromResult(Snapshot(moving: true));
        public Task<AcceptedBlock> PreloadAsync(BufferBlock block, CancellationToken cancellationToken) => Task.FromException<AcceptedBlock>(new NotSupportedException());
        public Task StartPreloadedAsync(int blockIndex, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task RequestImmediateLaserOffAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task CancelAndClearAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StartHomingAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ApplyAxisProfileAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StartJogAsync(EngineeringAxis axis, int direction, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAxisAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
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
        public Task StartJogAsync(EngineeringAxis axis, int direction, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAxisAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
