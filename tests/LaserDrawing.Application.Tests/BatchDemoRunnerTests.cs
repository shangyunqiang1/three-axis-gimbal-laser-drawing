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
    // 本文件覆盖批量演示的排队与冻结参数语义，统一关闭关光引入（过渡距离 0）保持比对基准不变。
    private static readonly Recipe Recipe = new("demo-v1", 120, 0.2, MaxSegmentLengthMm: 2000)
    { RapidApproachDistanceMm = 0 };

    [Fact]
    public async Task Plays_every_image_in_order_and_stops_after_the_last_one()
    {
        await using var controller = TestLimits.LegacySimulator();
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
    public async Task Progress_carries_the_playing_items_playlist_index()
    {
        // 进度附带正在播放条目的清单下标：操作员页用它选中播放清单卡片并切换中部预览。
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        await using var advances = new JobExecutionRunner(coordinator, TimeSpan.FromMilliseconds(5));
        advances.Start();
        await using var runner = new BatchDemoRunner(Preparation(coordinator), coordinator, TimeSpan.FromMilliseconds(5));
        var indexes = new List<int>();
        runner.Progress += (_, progress) =>
        {
            if (!progress.Status.StartsWith("正在绘制：")) return;
            lock (indexes) indexes.Add(progress.CurrentIndex);
            _ = controller.CompleteCurrentBlockForTestAsync(CancellationToken.None);
        };

        var result = await runner.RunAsync([Item("甲"), Item("乙")], Settings(loop: false, dwell: TimeSpan.Zero), CancellationToken.None);

        Assert.True(result.CompletedAll, result.Status);
        Assert.Equal([0, 1], indexes);
    }

    [Fact]
    public async Task Stops_the_whole_batch_when_an_image_fails_its_preflight()
    {
        await using var controller = TestLimits.LegacySimulator();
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
        await using var controller = TestLimits.LegacySimulator();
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
        await using var controller = TestLimits.LegacySimulator();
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
        await using var controller = TestLimits.LegacySimulator();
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
            () => coordinator.ApplyLaserConfigurationAsync(7, true, 0, 0, CancellationToken.None));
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
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await using var runner = new BatchDemoRunner(Preparation(coordinator), coordinator, TimeSpan.FromMilliseconds(5));

        var result = await runner.RunAsync([], Settings(loop: false, dwell: TimeSpan.Zero), CancellationToken.None);

        Assert.False(result.CompletedAll);
        Assert.Contains("播放清单为空", result.Status);
        Assert.False(coordinator.IsBatchDemoActive);
    }

    [Fact]
    public async Task Batch_plays_each_image_with_the_frozen_reciprocation_settings()
    {
        // 批量与单图使用同一规则：设置随任务冻结，每张图执行完整的 N 次往返（自纸面中心 75 起止的 75→100→50→75）。
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        await using var advances = new JobExecutionRunner(coordinator, TimeSpan.FromMilliseconds(5));
        advances.Start();
        var setup = Setup with { CenterX = new Millimeters(75) };
        var model = new CalibratedKinematicsModel(
            new KinematicCalibration("recip-batch-v1", SchemaVersion: 2, LaserOffsetZ: 55), TestLimits.Wide);
        await using var runner = new BatchDemoRunner(new(new ArtworkPlanningService(), coordinator, model), coordinator,
            TimeSpan.FromMilliseconds(5));
        var started = false;
        runner.Progress += (_, progress) =>
        {
            if (!progress.Status.StartsWith("正在绘制：")) return;
            started = true;
        };
        // Capacity accounting may split the drawing into multiple blocks. Complete each newly started block.
        coordinator.StateChanged += (_, state) =>
        {
            if (state == JobState.Running)
                _ = controller.CompleteCurrentBlockForTestAsync(CancellationToken.None);
        };

        var settings = new BatchDemoSettings(setup, Recipe, false, TimeSpan.Zero,
            new XReciprocationSettings(true, new(50), new(100), 1));
        var result = await runner.RunAsync([Item("甲")], settings, CancellationToken.None);

        Assert.True(result.CompletedAll, result.Status);
        Assert.True(started, result.Status);
        var xs = controller.PreloadedBlocks.SelectMany(block => block.Commands)
            .Where(command => command.Laser == LaserGate.On)
            .Select(command => command.Target.X.Value).ToArray();
        Assert.NotEmpty(xs);
        Assert.All(xs, x => Assert.InRange(x, 50 - 1e-6, 100 + 1e-6));
        Assert.Equal(100, xs.Max(), 3);
        Assert.Equal(50, xs.Min(), 3);
        Assert.Equal(setup.CenterX.Value, xs.Last(), 6);
    }

    [Fact]
    public async Task Batch_demo_plans_every_image_with_the_frozen_laser_gate_delays()
    {
        // 批量演示使用同一份参数快照：每张图的每次开关光转换都携带相同等待，分块新增的转换也不例外。
        // 待机位是 (Xc, 0, 0)：旧 ±75 行程的仿真控制器配合既有测试几何（Xc=0）。
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        await using var advances = new JobExecutionRunner(coordinator, TimeSpan.FromMilliseconds(5));
        advances.Start();
        await using var runner = new BatchDemoRunner(Preparation(coordinator), coordinator, TimeSpan.FromMilliseconds(5));
        var started = false;
        runner.Progress += (_, progress) =>
        {
            if (!progress.Status.StartsWith("正在绘制：")) return;
            started = true;
            _ = controller.CompleteCurrentBlockForTestAsync(CancellationToken.None);
        };

        var settings = new BatchDemoSettings(Setup, Recipe with { LaserOnDelayMs = 15, LaserOffDelayMs = 25 }, false, TimeSpan.Zero);
        var result = await runner.RunAsync([Item("甲"), Item("乙")], settings, CancellationToken.None);

        Assert.True(result.CompletedAll, result.Status);
        Assert.True(started, result.Status);
        // 两张图先后预装：全部块（按块内门控转换顺序）都必须携带快照里的等待值。
        Assert.True(controller.PreloadedBlocks.Count >= 2, "两张图应各自产生至少一个缓冲块");
        foreach (var block in controller.PreloadedBlocks)
        {
            var currentGate = LaserGate.Off;
            foreach (var command in block.Commands)
            {
                if (command.Laser == currentGate) continue;
                Assert.Equal(command.Laser == LaserGate.On ? 15 : 25, command.GateDelayMs);
                currentGate = command.Laser;
            }
        }
    }

    private static JobPreparationService Preparation(JobCoordinator coordinator) =>
        new(new ArtworkPlanningService(), coordinator, new DemoKinematicsModel(TestLimits.Wide));

    private static BatchDemoSettings Settings(bool loop, TimeSpan dwell) => new(Setup, Recipe, loop, dwell);

    private static BatchDemoItem Item(string name) => new(name,
        new ArtworkDocument(name, [[new(new(0), new(0)), new(new(40), new(0)), new(new(40), new(30)), new(new(0), new(0))]], []));
}
