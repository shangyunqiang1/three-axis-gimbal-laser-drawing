using LaserDrawing.Application;
using LaserDrawing.Device.Simulator;
using LaserDrawing.Domain;

namespace LaserDrawing.Application.Tests;

public sealed class JobExecutionRunnerTests
{
    [Fact]
    public async Task Runner_advances_completed_blocks_and_marks_the_final_block_completed()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        Assert.True((await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2), Plan(Block(0), Block(1)), CancellationToken.None)).Passed);
        Assert.Equal(2, coordinator.TotalBlockCount);
        Assert.Equal(0, coordinator.CompletedBlockCount);

        await using var runner = new JobExecutionRunner(coordinator, TimeSpan.FromMilliseconds(5));
        runner.Start();
        await controller.CompleteCurrentBlockForTestAsync(CancellationToken.None);

        await WaitUntilAsync(async () => !(await controller.ReadSnapshotAsync(CancellationToken.None)).Buffer.IsEmpty);
        Assert.Equal(1, coordinator.CompletedBlockCount);
        await controller.CompleteCurrentBlockForTestAsync(CancellationToken.None);
        await WaitUntilAsync(() => Task.FromResult(coordinator.State == JobState.Completed));
        Assert.Equal(2, coordinator.CompletedBlockCount);
    }

    [Fact]
    public async Task Dispose_stops_periodic_advancement_without_cancelling_the_active_job()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        Assert.True((await coordinator.StartAsync(Setup(), new Recipe("test", 120, .2), Plan(Block(0), Block(1)), CancellationToken.None)).Passed);

        var runner = new JobExecutionRunner(coordinator, TimeSpan.FromSeconds(1));
        runner.Start();
        await runner.DisposeAsync();
        await controller.CompleteCurrentBlockForTestAsync(CancellationToken.None);
        await Task.Delay(30);

        Assert.Equal(JobState.Running, coordinator.State);
        Assert.True((await controller.ReadSnapshotAsync(CancellationToken.None)).Buffer.IsEmpty);
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (!timeout.IsCancellationRequested)
        {
            if (await condition()) return;
            await Task.Delay(5, timeout.Token);
        }
        throw new TimeoutException("Timed out waiting for the runner.");
    }

    private static PaperSetup Setup() => new(new(1000), new(1000), new(800), new(600), new(0), new(0), "dh-v1");
    private static PlanSnapshot Plan(params BufferBlock[] blocks) => new("test", "hash", blocks, TimeSpan.Zero);
    private static BufferBlock Block(int index) => new(index,
        [
            new MotionCommand(new AxisPoint(new(75 + index), new(0), new(0)), LaserGate.Off),
            new MotionCommand(new AxisPoint(new(76 + index), new(0), new(0)), LaserGate.Off, true)
        ],
        "hash");
}
