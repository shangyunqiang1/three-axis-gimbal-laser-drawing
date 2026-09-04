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
}
