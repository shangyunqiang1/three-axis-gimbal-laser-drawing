using LaserDrawing.Application;
using LaserDrawing.Device;
using LaserDrawing.Domain;

namespace LaserDrawing.Application.Tests;

public sealed class AxisAutoEnableRunnerTests
{
    [Fact]
    public async Task Enables_once_after_the_connection_delay_when_no_axis_is_in_alarm()
    {
        var controller = new AutoEnableController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        await using var runner = new AxisAutoEnableRunner(coordinator, TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(10));

        runner.Start();
        await controller.Enabled.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(80);

        Assert.Equal(1, controller.EnableCalls);
    }

    [Fact]
    public async Task Does_not_enable_when_an_axis_reports_an_alarm_after_the_delay()
    {
        var controller = new AutoEnableController { Alarm = true };
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        await using var runner = new AxisAutoEnableRunner(coordinator, TimeSpan.FromMilliseconds(40), TimeSpan.FromMilliseconds(10));

        runner.Start();
        await Task.Delay(180);

        Assert.Equal(0, controller.EnableCalls);
    }

    [Fact]
    public async Task Keeps_waiting_and_enables_after_the_alarm_clears()
    {
        var controller = new AutoEnableController { Alarm = true };
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        await using var runner = new AxisAutoEnableRunner(coordinator, TimeSpan.FromMilliseconds(40), TimeSpan.FromMilliseconds(10));

        runner.Start();
        await Task.Delay(120);
        Assert.Equal(0, controller.EnableCalls);

        controller.Alarm = false;
        await controller.Enabled.Task.WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(1, controller.EnableCalls);
    }

    private sealed class AutoEnableController : IMotionController, IAxisEnableController
    {
        public bool Alarm { get; set; }
        public int EnableCalls { get; private set; }
        public TaskCompletionSource Enabled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<DeviceIdentity> ConnectAsync(CancellationToken cancellationToken) => Task.FromResult(new DeviceIdentity("ECI3428", "test", 512));
        public Task<DeviceSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken)
        {
            var axis = new AxisSnapshot(new AxisPoint(new(0), new(0), new(0)), Homed: false, Alarm: Alarm, Moving: false);
            return Task.FromResult(new DeviceSnapshot(DateTimeOffset.UtcNow, ConnectionState.Connected, axis, axis, axis, OutputState.Off, new BufferSnapshot(512, 0, true)));
        }
        public Task EnableAxesAsync(CancellationToken cancellationToken) { EnableCalls++; Enabled.TrySetResult(); return Task.CompletedTask; }
        public Task<AcceptedBlock> PreloadAsync(BufferBlock block, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task StartPreloadedAsync(int blockIndex, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task RequestImmediateLaserOffAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task CancelAndClearAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StartHomingAsync(EngineeringAxis axis, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ApplyAxisProfileAsync(EngineeringAxis axis, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task StartJogAsync(EngineeringAxis axis, double distance, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task StopAxisAsync(EngineeringAxis axis, CancellationToken cancellationToken) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
