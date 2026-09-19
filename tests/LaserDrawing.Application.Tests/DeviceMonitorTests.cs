using System;
using LaserDrawing.Application;
using LaserDrawing.Device.Simulator;

namespace LaserDrawing.Application.Tests;

public sealed class DeviceMonitorTests
{
    [Fact]
    public async Task Publishes_real_controller_snapshots_after_connection()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        await using var monitor = new DeviceMonitor(coordinator, TimeSpan.FromMilliseconds(10));
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.SnapshotReceived += (_, snapshot) =>
        {
            if (snapshot.Connection == LaserDrawing.Device.ConnectionState.Connected) received.TrySetResult();
        };

        monitor.Start();
        await received.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.NotNull(coordinator.LatestSnapshot);
    }

    [Fact]
    public async Task Stops_polling_once_the_connection_is_lost()
    {
        var controller = new FlakyMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        controller.FailRead = true;
        await using var monitor = new DeviceMonitor(coordinator, TimeSpan.FromMilliseconds(10));

        monitor.Start();
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (coordinator.State != JobState.Unknown && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.Equal(JobState.Unknown, coordinator.State);

        // A lost session cannot be recovered by polling, so further reads would only fire StateChanged
        // (and the whole UI refresh) on every tick without changing anything.
        var reads = controller.Reads;
        await Task.Delay(150);
        Assert.Equal(reads, controller.Reads);
    }
}
