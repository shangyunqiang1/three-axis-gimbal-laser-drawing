using LaserDrawing.Application;
using LaserDrawing.Device.Simulator;
using LaserDrawing.Domain;
using LaserDrawing.Import;

namespace LaserDrawing.Application.Tests;

public sealed class BatchDemoRunnerTests
{
    private static readonly PaperSetup Setup = new(new Millimeters(1000), new Millimeters(0), new Millimeters(800),
        new Millimeters(600), new Millimeters(0), new Millimeters(0), "demo-dh-v1");

    // These tests isolate batch sequencing; dense subdivision has separate planner coverage.
    private static readonly Recipe Recipe = new("demo-v1", 120, 0.2, MaxSegmentLengthMm: 2000);

    [Fact]
    public async Task Plays_every_image_in_order_and_stops_after_the_last_one()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        await using var advances = new JobExecutionRunner(coordinator, TimeSpan.FromMilliseconds(5));
        advances.Start();
        await using var runner = new BatchDemoRunner(Preparation(coordinator), coordinator, TimeSpan.FromMilliseconds(5));
        var played = new List<string>();
        var statuses = new List<string>();
        runner.Progress += (_, progress) =>
        {
            if (!progress.Status.StartsWith("正在绘制：")) return;
            lock (played) played.Add(progress.CurrentName);
            lock (statuses) statuses.Add(progress.Status);
            _ = controller.CompleteCurrentBlockForTestAsync(CancellationToken.None);
        };

        var result = await runner.RunAsync([Item("甲"), Item("乙")], Settings(loop: false, dwell: TimeSpan.Zero), CancellationToken.None);

        Assert.True(result.CompletedAll, result.Status);
        Assert.Equal(new[] { "甲", "乙" }, played);
        Assert.All(statuses, status => Assert.Contains("4 个实际轨迹点", status));
        Assert.Equal(JobState.Completed, coordinator.State);
        Assert.False(coordinator.IsBatchDemoActive);
    }

    [Fact]
    public async Task Stops_the_whole_batch_when_an_image_fails_its_preflight()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        await using var advances = new JobExecutionRunner(coordinator, TimeSpan.FromMilliseconds(5));
        advances.Start();
        await using var runner = new BatchDemoRunner(Preparation(coordinator), coordinator, TimeSpan.FromMilliseconds(5));
        var played = new List<string>();
        runner.Progress += (_, progress) =>
        {
            if (!progress.Status.StartsWith("正在绘制：")) return;
            lock (played) played.Add(progress.CurrentName);
            _ = controller.CompleteCurrentBlockForTestAsync(CancellationToken.None);
        };

        var result = await runner.RunAsync(
            [Item("甲"), new BatchDemoItem("坏图", new ArtworkDocument("坏图", [], [new("ART-PARSE", "无法解析")])), Item("丙")],
            Settings(loop: false, dwell: TimeSpan.Zero), CancellationToken.None);

        Assert.False(result.CompletedAll);
        Assert.Contains("坏图", result.Status);
        Assert.Equal(new[] { "甲" }, played);   // an exception stops the batch instead of skipping ahead
    }

    [Fact]
    public async Task Repeats_the_list_until_stopped_when_looping()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        await using var advances = new JobExecutionRunner(coordinator, TimeSpan.FromMilliseconds(5));
        advances.Start();
        await using var runner = new BatchDemoRunner(Preparation(coordinator), coordinator, TimeSpan.FromMilliseconds(5));
        var starts = 0;
        runner.Progress += (_, progress) =>
        {
            if (!progress.Status.StartsWith("正在绘制：")) return;
            if (Interlocked.Increment(ref starts) >= 2)
            {
                runner.RequestStop();
                return;
            }
            _ = controller.CompleteCurrentBlockForTestAsync(CancellationToken.None);
        };

        var result = await runner.RunAsync([Item("甲")], Settings(loop: true, dwell: TimeSpan.Zero), CancellationToken.None);

        Assert.False(result.CompletedAll);
        Assert.Contains("已停止", result.Status);
        Assert.True(starts >= 2, $"expected the list to repeat, saw {starts} start(s)");
    }

    [Fact]
    public async Task Waits_the_configured_dwell_between_images()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        await using var advances = new JobExecutionRunner(coordinator, TimeSpan.FromMilliseconds(5));
        advances.Start();
        await using var runner = new BatchDemoRunner(Preparation(coordinator), coordinator, TimeSpan.FromMilliseconds(5));
        var starts = new List<DateTimeOffset>();
        runner.Progress += (_, progress) =>
        {
            if (!progress.Status.StartsWith("正在绘制：")) return;
            lock (starts) starts.Add(DateTimeOffset.UtcNow);
            _ = controller.CompleteCurrentBlockForTestAsync(CancellationToken.None);
        };

        var result = await runner.RunAsync([Item("甲"), Item("乙")],
            Settings(loop: false, dwell: TimeSpan.FromMilliseconds(400)), CancellationToken.None);

        Assert.True(result.CompletedAll, result.Status);
        Assert.Equal(2, starts.Count);
        Assert.True(starts[1] - starts[0] >= TimeSpan.FromMilliseconds(300),
            $"the second image started after only {(starts[1] - starts[0]).TotalMilliseconds:F0} ms");
    }

    [Fact]
    public async Task Owns_the_device_for_the_whole_batch_and_leaves_it_stopped()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        await using var advances = new JobExecutionRunner(coordinator, TimeSpan.FromMilliseconds(5));
        advances.Start();
        await using var runner = new BatchDemoRunner(Preparation(coordinator), coordinator, TimeSpan.FromMilliseconds(5));
        var ready = new TaskCompletionSource();
        runner.Progress += (_, progress) =>
        {
            if (progress.Status.StartsWith("正在绘制：")) ready.TrySetResult();
        };

        // No completion hook: the image keeps running so the batch stays inside the dwell window.
        var batch = runner.RunAsync([Item("甲")], Settings(loop: false, dwell: TimeSpan.FromSeconds(5)), CancellationToken.None);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(coordinator.IsBatchDemoActive);
        Assert.Equal(JobState.Running, coordinator.State);
        var rejection = await Assert.ThrowsAsync<InvalidOperationException>(
            () => coordinator.ApplyLaserConfigurationAsync(7, true, CancellationToken.None));
        Assert.Contains("批量演示进行中", rejection.Message);

        runner.RequestStop();
        var result = await batch;

        Assert.False(result.CompletedAll);
        Assert.Contains("已停止", result.Status);
        Assert.False(coordinator.IsBatchDemoActive);
        Assert.Equal(JobState.Ready, coordinator.State);
    }

    [Fact]
    public async Task A_finished_batch_leaves_the_session_ready_on_an_unverified_buffer()
    {
        await using var controller = new FlakyMotionController { BufferUnverified = true };
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        await using var runner = new BatchDemoRunner(Preparation(coordinator), coordinator, TimeSpan.FromMilliseconds(5));

        var result = await runner.RunAsync([Item("jia")], Settings(loop: false, dwell: TimeSpan.Zero), CancellationToken.None);

        // The image cannot pass preflight here, so the batch stops early; its stop must still not turn a
        // healthy session into Unknown, which used to force a reconnect after every batch.
        Assert.False(result.CompletedAll);
        Assert.Equal(JobState.Ready, coordinator.State);
        Assert.False(coordinator.IsBatchDemoActive);
    }

    [Fact]
    public async Task Rejects_an_empty_list()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await using var runner = new BatchDemoRunner(Preparation(coordinator), coordinator, TimeSpan.FromMilliseconds(5));

        var result = await runner.RunAsync([], Settings(loop: false, dwell: TimeSpan.Zero), CancellationToken.None);

        Assert.False(result.CompletedAll);
        Assert.Contains("播放清单为空", result.Status);
        Assert.False(coordinator.IsBatchDemoActive);
    }

    private static JobPreparationService Preparation(JobCoordinator coordinator) =>
        new(new ArtworkPlanningService(), coordinator, new DemoKinematicsModel(SoftLimits.Default));

    private static BatchDemoSettings Settings(bool loop, TimeSpan dwell) => new(Setup, Recipe, loop, dwell);

    private static BatchDemoItem Item(string name) => new(name,
        new ArtworkDocument(name, [[new(new(0), new(0)), new(new(40), new(0)), new(new(40), new(30)), new(new(0), new(0))]], []));
}
