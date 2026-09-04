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

        var snapshot = await coordinator.RefreshAsync(CancellationToken.None);

        Assert.Equal(snapshot, coordinator.LatestSnapshot);
        Assert.Equal(JobState.Ready, coordinator.State);
        Assert.Equal(ConnectionState.Connected, snapshot.Connection);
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
    }
}
