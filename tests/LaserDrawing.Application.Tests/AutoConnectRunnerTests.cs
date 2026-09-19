using LaserDrawing.Application;
using LaserDrawing.Device;

namespace LaserDrawing.Application.Tests;

public sealed class AutoConnectRunnerTests
{
    [Theory]
    [InlineData(JobState.Offline, true)]
    [InlineData(JobState.Unknown, true)]
    [InlineData(JobState.FaultLocked, false)]
    [InlineData(JobState.Ready, false)]
    [InlineData(JobState.ConnectedUnverified, false)]
    [InlineData(JobState.Prechecking, false)]
    [InlineData(JobState.Preloading, false)]
    [InlineData(JobState.Running, false)]
    [InlineData(JobState.Stopping, false)]
    [InlineData(JobState.Paused, false)]
    [InlineData(JobState.Completed, false)]
    public void Automatic_attempts_are_limited_to_a_lost_session(JobState state, bool expected) =>
        Assert.Equal(expected, AutoConnectRunner.ShouldAttemptFrom(state));

    [Fact]
    public async Task Connects_without_waiting_for_the_first_interval()
    {
        var controller = new FlakyMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await using var runner = new AutoConnectRunner(coordinator, TimeSpan.FromSeconds(30));

        runner.Start();
        await Task.Delay(150);

        Assert.Equal(1, controller.Connects);
        Assert.Equal(JobState.Ready, coordinator.State);
    }

    [Fact]
    public async Task Retries_until_connected_then_stops_attempting()
    {
        var controller = new FlakyMotionController { FailConnect = true };
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await using var runner = new AutoConnectRunner(coordinator, TimeSpan.FromMilliseconds(20));
        var connected = new TaskCompletionSource<DeviceIdentity>(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.Connected += (_, identity) => connected.TrySetResult(identity);

        runner.Start();
        await Task.Delay(60);
        Assert.True(controller.Connects >= 2, $"expected repeated attempts, saw {controller.Connects}");
        Assert.True(runner.IsRetrying);

        controller.FailConnect = false;
        var identity = await connected.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("ECI3428", identity.ControllerModel);
        Assert.Equal(JobState.Ready, coordinator.State);
        Assert.False(runner.IsRetrying);

        var settled = controller.Connects;
        await Task.Delay(120);
        Assert.Equal(settled, controller.Connects);
    }

    [Fact]
    public async Task Recovers_a_session_lost_after_a_successful_connection()
    {
        var controller = new FlakyMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        Assert.Equal(JobState.Ready, coordinator.State);

        controller.FailRead = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.RefreshAsync(CancellationToken.None));
        Assert.Equal(JobState.Unknown, coordinator.State);
        controller.FailRead = false;

        await using var runner = new AutoConnectRunner(coordinator, TimeSpan.FromMilliseconds(20));
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.Connected += (_, _) => connected.TrySetResult();
        runner.Start();

        await connected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(JobState.Ready, coordinator.State);
    }

    [Fact]
    public async Task Leaves_an_established_session_alone()
    {
        var controller = new FlakyMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var connects = controller.Connects;

        await using var runner = new AutoConnectRunner(coordinator, TimeSpan.FromMilliseconds(20));
        runner.Start();
        await Task.Delay(150);

        Assert.Equal(connects, controller.Connects);
        Assert.False(runner.IsRetrying);
    }

    [Fact]
    public async Task Stopping_the_runner_leaves_the_session_established()
    {
        var controller = new FlakyMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await using (var runner = new AutoConnectRunner(coordinator, TimeSpan.FromMilliseconds(20)))
        {
            runner.Start();
            await Task.Delay(60);
        }

        Assert.Equal(JobState.Ready, coordinator.State);
    }
}
