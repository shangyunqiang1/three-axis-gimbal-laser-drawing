using LaserDrawing.Application;
using LaserDrawing.Device;
using LaserDrawing.Domain;
using LaserDrawing.Device.Simulator;
using LaserDrawing.Import;

namespace LaserDrawing.Application.Tests;

public sealed class JobPreparationServiceTests
{
    private static readonly PaperSetup Setup = new(new(1000), new(1000), new(800), new(600), new(0), new(0), "test");
    private static readonly Recipe Recipe = new("test", 120, .2);
    private static readonly IKinematicsModel Model = new DemoKinematicsModel(TestLimits.Wide);

    [Fact]
    public async Task Prepare_and_check_returns_the_planned_artwork_and_successful_preflight()
    {
        await using var controller = new CountingController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var prepared = Prepared();
        var planner = new RecordingPlanner(prepared);
        var service = new JobPreparationService(planner, coordinator, Model);

        var result = await service.PrepareAndCheckAsync(prepared.Artwork, Setup, Recipe, xReciprocation: null, CancellationToken.None);

        Assert.Same(prepared, result.Prepared);
        Assert.True(result.Preflight.Passed);
        Assert.Equal(1, planner.Calls);
        Assert.Equal(Model.ModelVersion, service.KinematicsModelVersion);
        Assert.Equal(2, controller.ReadCount);
    }

    [Fact]
    public async Task Planner_failure_propagates_without_starting_preflight()
    {
        await using var controller = new CountingController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var planner = new RecordingPlanner(Prepared(), new InvalidOperationException("规划失败"));
        var service = new JobPreparationService(planner, coordinator, Model);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.PrepareAndCheckAsync(Prepared().Artwork, Setup, Recipe, xReciprocation: null, CancellationToken.None));

        Assert.Equal("规划失败", exception.Message);
        Assert.Equal(1, planner.Calls);
        Assert.Equal(0, controller.ReadCount);
    }

    [Fact]
    public async Task Cancellation_after_planning_does_not_start_preflight()
    {
        await using var controller = new CountingController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        var planner = new RecordingPlanner(Prepared(), onPrepare: () => cancellation.Cancel());
        var service = new JobPreparationService(planner, coordinator, Model);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.PrepareAndCheckAsync(Prepared().Artwork, Setup, Recipe, xReciprocation: null, cancellation.Token));

        Assert.Equal(1, planner.Calls);
        Assert.Equal(1, controller.ReadCount);
    }

    [Fact]
    public async Task Blocking_planning_runs_off_the_caller_and_can_be_cancelled_before_preflight()
    {
        await using var controller = new CountingController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        var planner = new BlockingPlanner();
        var service = new JobPreparationService(planner, coordinator, Model);

        var operation = service.PrepareAndCheckAsync(Prepared().Artwork, Setup, Recipe, xReciprocation: null, cancellation.Token);
        await planner.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(operation.IsCompleted);

        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);

        Assert.Equal(1, planner.Calls);
        Assert.Equal(1, controller.ReadCount);
    }

    [Fact]
    public async Task Cancellation_during_readback_discards_the_result_without_marking_the_coordinator_unknown()
    {
        await using var controller = new CountingController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        controller.BlockReads = true;
        using var cancellation = new CancellationTokenSource();
        var service = new JobPreparationService(new RecordingPlanner(Prepared()), coordinator, Model);

        var operation = service.PrepareAndCheckAsync(Prepared().Artwork, Setup, Recipe, xReciprocation: null, cancellation.Token);
        await controller.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(controller.LastReadToken.CanBeCanceled);

        cancellation.Cancel();
        controller.ReleaseRead();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);

        Assert.Equal(JobState.Ready, coordinator.State);
        Assert.Equal(2, controller.ReadCount);
    }

    [Fact]
    public async Task Missing_calibration_rejects_planning_before_invoking_the_planner_or_preflight()
    {
        await using var controller = new CountingController();
        var planner = new RecordingPlanner(Prepared());
        var service = new JobPreparationService(planner, new JobCoordinator(controller, new PreflightService()), null);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.PrepareAndCheckAsync(Prepared().Artwork, Setup, Recipe, xReciprocation: null, CancellationToken.None));

        Assert.Contains("未加载有效的机构标定", exception.Message);
        Assert.Null(service.KinematicsModelVersion);
        Assert.Equal(0, planner.Calls);
        Assert.Equal(0, controller.ReadCount);
    }

    [Fact]
    public async Task Structural_inverse_uses_the_controller_limits()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        // 控制器把 A/B 限位收紧到 ±1°：同一张图在默认限位下可解，现在必须按控制器现值失败，
        // 且失败信息要报出控制器给出的数值，而不是本地默认的 ±38°/±25°。
        controller.SoftLimits[EngineeringAxis.A] = (1, -1);
        controller.SoftLimits[EngineeringAxis.B] = (1, -1);
        var service = new JobPreparationService(new ArtworkPlanningService(), coordinator, null);
        service.UpdateKinematics(new KinematicCalibration("p0-structure-v1", SchemaVersion: 2));
        var setup = new PaperSetup(new(1000), new(0), new(800), new(600), new(0), new(0), "dh-v1");
        var artwork = new ArtworkDocument("test", [[new(new(-100), new(0)), new(new(100), new(0))]], []);

        var error = await Assert.ThrowsAsync<PlanningException>(() =>
            service.PrepareAndCheckAsync(artwork, setup, new Recipe("test", 120, .2), xReciprocation: null, CancellationToken.None));

        Assert.Equal(PlanningFailureCategory.TrajectoryInfeasible, error.Category);
        Assert.Contains("软限位", error.Message);
        Assert.Contains("1.00", error.Message);
        Assert.DoesNotContain("38", error.Message);
    }

    private static PreparedArtworkPlan Prepared()
    {
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours = [[new(new(70), new(0)), new(new(80), new(0))]];
        var artwork = new ArtworkDocument("test", contours, []);
        // 规划用独立纸面（Xc=75）：坐标落在随包默认限位扣除裕量后的有效范围内，预检可完整通过。
        var setup = new PaperSetup(new(1000), new(1000), new(800), new(600), new(75), new(0), "test");
        var plan = new TrajectoryPlanner(Model).PlanContours(contours, setup, Recipe);
        return new(artwork, new(contours, 1), plan);
    }

    private sealed class RecordingPlanner(PreparedArtworkPlan prepared, Exception? exception = null, Action? onPrepare = null) : IArtworkPlanner
    {
        public int Calls { get; private set; }

        public PreparedArtworkPlan Prepare(ArtworkDocument artwork, PaperSetup setup, Recipe recipe,
            IKinematicsModel kinematics, XReciprocationSettings? xReciprocation = null,
            AxisDynamicLimits? dynamicLimits = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            onPrepare?.Invoke();
            if (exception is not null) throw exception;
            return prepared;
        }
    }

    private sealed class BlockingPlanner : IArtworkPlanner
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls { get; private set; }

        public PreparedArtworkPlan Prepare(ArtworkDocument artwork, PaperSetup setup, Recipe recipe,
            IKinematicsModel kinematics, XReciprocationSettings? xReciprocation = null,
            AxisDynamicLimits? dynamicLimits = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            Started.TrySetResult();
            cancellationToken.WaitHandle.WaitOne();
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("受阻规划意外恢复。");
        }
    }

    private sealed class CountingController : IMotionController
    {
        public int ReadCount { get; private set; }
        public bool BlockReads { get; set; }
        public CancellationToken LastReadToken { get; private set; }
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _readRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<DeviceIdentity> ConnectAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new DeviceIdentity("test", "test", 512));

        public async Task<DeviceSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken)
        {
            ReadCount++;
            LastReadToken = cancellationToken;
            if (BlockReads)
            {
                ReadStarted.TrySetResult();
                await _readRelease.Task.WaitAsync(cancellationToken);
            }
            var point = new AxisPoint(new(0), new(0), new(0));
            var axis = new AxisSnapshot(point, Homed: true, Alarm: false, Moving: false);
            return new DeviceSnapshot(DateTimeOffset.UtcNow, ConnectionState.Connected, axis, axis, axis,
                OutputState.Off, new BufferSnapshot(512, 0, true));
        }

        public void ReleaseRead() => _readRelease.TrySetResult();

        public Task<AcceptedBlock> PreloadAsync(BufferBlock block, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task StartPreloadedAsync(int blockIndex, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task RequestImmediateLaserOffAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task CancelAndClearAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task StartHomingAsync(EngineeringAxis axis, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ApplyAxisProfileAsync(EngineeringAxis axis, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task StartJogAsync(EngineeringAxis axis, double distance, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task StopAxisAsync(EngineeringAxis axis, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
