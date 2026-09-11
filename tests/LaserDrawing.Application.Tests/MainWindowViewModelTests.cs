using LaserDrawing.Import;
using System.IO;
using LaserDrawing.App;
using LaserDrawing.Application;
using LaserDrawing.Device;
using LaserDrawing.Device.Simulator;
using LaserDrawing.Domain;

namespace LaserDrawing.Application.Tests;

public sealed class MainWindowViewModelTests
{
    [Theory]
    [InlineData("PaperDistance")]
    [InlineData("Width")]
    [InlineData("Height")]
    [InlineData("CenterX")]
    [InlineData("VerticalOffset")]
    public async Task Paper_parameters_reject_ambiguous_comma_numbers(string property)
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, new DemoKinematicsModel(SoftLimits.Default)))
        { Operator = { OperatorConfirmed = true } };

        typeof(OperatorViewModel).GetProperty(property)!.SetValue(viewModel.Operator, "1,2");

        Assert.Equal("纸面参数无效", viewModel.Operator.DrawingSize);
        await ((AsyncCommand)viewModel.Operator.PrecheckCommand).ExecuteAsync();
        Assert.False(viewModel.Operator.CanStart);
        Assert.NotEmpty(viewModel.Operator.Failures);
    }

    [Fact]
    public async Task Custom_precheck_refines_captured_curve_and_displays_prepared_dimensions()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, new DemoKinematicsModel(SoftLimits.Default)))
        { Operator = { OperatorConfirmed = true, Width = "400", Height = "400", SegmentTolerance = "0.2" } };
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".dxf");
        try
        {
            await File.WriteAllTextAsync(path, "0\nSECTION\n2\nENTITIES\n0\nCIRCLE\n10\n0\n20\n0\n40\n0.1\n0\nENDSEC\n0\nEOF\n");
            await viewModel.Operator.ImportCadAsync(path);
            var initialCount = viewModel.Operator.PreviewPoints.Count;
            File.Delete(path);
            await ((AsyncCommand)viewModel.Operator.PrecheckCommand).ExecuteAsync();
            Assert.True(viewModel.Operator.CanStart, string.Join(" ", viewModel.Operator.Failures));
            Assert.True(viewModel.Operator.PreviewPoints.Count > initialCount);
            Assert.Contains("399.80", viewModel.Operator.DrawingSize);
            viewModel.Operator.Width = "300";
            Assert.False(viewModel.Operator.CanStart);
            Assert.DoesNotContain("399.80", viewModel.Operator.DrawingSize);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Editing_parameters_during_background_planning_discards_the_result()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        using var model = new BlockingModel();
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, model)) { Operator = { OperatorConfirmed = true } };
        var precheck = ((AsyncCommand)viewModel.Operator.PrecheckCommand).ExecuteAsync();
        try
        {
            await model.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            viewModel.Operator.Width = "300";
        }
        finally { model.Release.Set(); }
        await precheck;
        Assert.False(viewModel.Operator.HasPrechecked);
        Assert.False(viewModel.Operator.CanStart);
    }

    private sealed class BlockingModel : IKinematicsModel, IDisposable
    {
        private readonly DemoKinematicsModel _inner = new(SoftLimits.Default);
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release { get; } = new();
        public string ModelVersion => _inner.ModelVersion;
        public KinematicsResult<AxisPoint> Inverse(PaperPoint point, AxisPoint? previous)
        {
            Entered.TrySetResult();
            if (!Release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return _inner.Inverse(point, previous);
        }
        public KinematicsResult<PaperPoint> Forward(AxisPoint axes) => _inner.Forward(axes);
        public void Dispose() => Release.Dispose();
    }

    [Theory]
    [InlineData("")]
    [InlineData("-")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    public async Task Partially_edited_recipe_is_displayable_but_cannot_pass_precheck(string value)
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, new DemoKinematicsModel(SoftLimits.Default))) { Operator = { DrawingSpeed = value, OperatorConfirmed = true } };
        Assert.Contains("参数有效", viewModel.Operator.TheoreticalDrawingDuration);
        Assert.NotEmpty(viewModel.Operator.CurrentRecipe.Validate());
        await ((AsyncCommand)viewModel.Operator.PrecheckCommand).ExecuteAsync();
        Assert.False(viewModel.Operator.CanStart);
    }

    [Fact]
    public async Task Successful_precheck_enables_command_and_source_change_revokes_it()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, new DemoKinematicsModel(SoftLimits.Default))) { Operator = { OperatorConfirmed = true } };
        var notifications = 0;
        viewModel.Operator.StartCommand.CanExecuteChanged += (_, _) => notifications++;
        await ((AsyncCommand)viewModel.Operator.PrecheckCommand).ExecuteAsync();
        Assert.True(viewModel.Operator.CanStart);
        Assert.Contains("SP 前瞻", viewModel.Operator.MotionPlanText);
        Assert.Contains("MERGE 开启", viewModel.Operator.MotionPlanText);
        Assert.Contains("拐角降速", viewModel.Operator.TheoreticalDrawingDuration);
        Assert.True(viewModel.Operator.StartCommand.CanExecute(null));
        Assert.True(notifications > 0);
        viewModel.Operator.PatternSource = "自定义图案";
        Assert.False(viewModel.Operator.CanStart);
        Assert.False(viewModel.Operator.HasPrechecked);
        Assert.False(viewModel.Operator.StartCommand.CanExecute(null));
        await ((AsyncCommand)viewModel.Operator.StartCommand).ExecuteAsync();
        Assert.Equal(JobState.Ready, coordinator.State);
    }

    [Fact]
    public async Task Desktop_navigation_exposes_demo_roles_patterns_and_engineer_tabs()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null));

        Assert.True(viewModel.IsOperator);
        Assert.Equal(5, viewModel.Operator.Patterns.Count);
        Assert.Equal(8, viewModel.Engineer.EngineerTabs.Count);
        Assert.Equal(3, viewModel.Operator.Recipes.Count);
        Assert.False(viewModel.Operator.OperatorConfirmed);
        Assert.Equal(11, viewModel.Operator.Patterns[0].Points.Count);
        Assert.Equal(viewModel.Operator.Patterns[0].Points.Max(point => point.V.Value), viewModel.Operator.Patterns[0].Points[0].V.Value);
        Assert.Contains("理论绘制时长", viewModel.Operator.TheoreticalDrawingDuration);

        viewModel.Operator.SelectPatternCommand.Execute(viewModel.Operator.Patterns[3]);
        Assert.Equal("爱心", viewModel.Operator.SelectedPattern?.Name);
        Assert.Equal("内置图案", viewModel.Operator.PatternSource);
        Assert.NotEmpty(viewModel.Operator.PreviewPoints);

        viewModel.SelectRoleCommand.Execute("设备工程师");
        viewModel.Engineer.SelectEngineerTabCommand.Execute("机构标定");
        Assert.True(viewModel.IsEngineer);
        Assert.Equal("机构标定", viewModel.Engineer.EngineerTab);
        Assert.Contains("P0", viewModel.Engineer.EngineerTabDescription);
        Assert.Equal(10, viewModel.Engineer.EngineerDetailRows.Count);
        foreach (var tab in viewModel.Engineer.EngineerTabs)
        {
            viewModel.Engineer.SelectEngineerTabCommand.Execute(tab);
            Assert.Equal(tab == "机构标定" ? 10 : 4, viewModel.Engineer.EngineerDetailRows.Count);
        }

        viewModel.Operator.SelectRecipeCommand.Execute("精细");
        Assert.Equal("精细", viewModel.Operator.SelectedRecipeName);
        Assert.Equal(80, viewModel.Operator.CurrentRecipe.DrawingSpeedMmPerSecond);
        Assert.Equal(.10, viewModel.Operator.CurrentRecipe.SegmentToleranceMm);
        Assert.Equal(500, viewModel.Operator.CurrentRecipe.CornerAccelerationMmPerSecondSquared);
        viewModel.Operator.DrawingSpeed = "95.50";
        Assert.Equal(95.5, viewModel.Operator.CurrentRecipe.DrawingSpeedMmPerSecond);

        viewModel.SelectRoleCommand.Execute("维护管理员");
        Assert.True(viewModel.IsAdministrator);
        foreach (var tab in viewModel.Maintenance.AdministratorTabs)
        {
            viewModel.Maintenance.SelectAdministratorTabCommand.Execute(tab);
            Assert.Equal(4, viewModel.Maintenance.AdministratorDetailRows.Count);
        }
        Assert.Equal("配置备份", viewModel.Maintenance.AdministratorTab);
    }

    [Fact]
    public async Task Lotus_builtin_pattern_is_a_closed_multi_petal_contour()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null));
        var lotus = Assert.Single(viewModel.Operator.Patterns, pattern => pattern.Id == "lotus");

        Assert.Equal("✿", lotus.Icon);
        Assert.True(lotus.Points.Count >= 90);
        Assert.Equal(lotus.Points[0], lotus.Points[^1]);

        var radii = lotus.Points.Take(lotus.Points.Count - 1)
            .Select(point => Math.Sqrt(point.U.Value * point.U.Value + point.V.Value * point.V.Value))
            .ToArray();
        var petalTips = Enumerable.Range(0, radii.Length)
            .Count(index => radii[index] > radii[(index + radii.Length - 1) % radii.Length] &&
                            radii[index] > radii[(index + 1) % radii.Length]);
        Assert.Equal(6, petalTips);
    }

    [Fact]
    public async Task Switching_back_to_custom_source_restores_its_preview()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null));
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        await File.WriteAllTextAsync(path, """
            0
            SECTION
            2
            ENTITIES
            0
            LINE
            10
            0
            20
            0
            11
            50
            21
            25
            0
            ENDSEC
            0
            EOF
            """);
        try
        {
            await viewModel.Operator.ImportCadAsync(path);
            Assert.Equal("自定义图案", viewModel.Operator.PatternSource);
            Assert.Equal(2, viewModel.Operator.PreviewPoints.Count);

            viewModel.Operator.SelectPatternCommand.Execute(viewModel.Operator.Patterns[1]);
            Assert.Equal("内置图案", viewModel.Operator.PatternSource);
            Assert.NotEqual(2, viewModel.Operator.PreviewPoints.Count);

            viewModel.Operator.SelectPatternSourceCommand.Execute("自定义图案");
            Assert.Equal(2, viewModel.Operator.PreviewPoints.Count);
            Assert.False(viewModel.Operator.CanStart);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Changed_confirmation_cannot_restore_an_outdated_precheck_result()
    {
        await using var controller = new BlockingSnapshotController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        controller.BlockReads = true;
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, new DemoKinematicsModel(SoftLimits.Default)))
        {
            Operator = { OperatorConfirmed = true }
        };

        var precheck = ((AsyncCommand)viewModel.Operator.PrecheckCommand).ExecuteAsync();
        await controller.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        viewModel.Operator.OperatorConfirmed = false;
        controller.ReleaseRead();
        await precheck;

        Assert.False(viewModel.Operator.CanStart);
        Assert.False(viewModel.Operator.HasPrechecked);
    }

    [Fact]
    public async Task Async_command_rejects_reentry_and_can_be_awaited()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var command = new AsyncCommand(async _ =>
        {
            calls++;
            await release.Task;
        });

        var first = command.ExecuteAsync();
        await Task.Yield();
        var second = command.ExecuteAsync();
        Assert.True(command.IsExecuting);
        Assert.False(command.CanExecute(null));
        release.SetResult();
        await Task.WhenAll(first, second);

        Assert.Equal(1, calls);
        Assert.False(command.IsExecuting);
    }

    private sealed class BlockingSnapshotController : IMotionController
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool BlockReads { get; set; }

        public Task<DeviceIdentity> ConnectAsync(CancellationToken cancellationToken) => Task.FromResult(new DeviceIdentity("test", "1", 512));
        public async Task<DeviceSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken)
        {
            if (BlockReads)
            {
                ReadStarted.TrySetResult();
                await _release.Task.WaitAsync(cancellationToken);
            }
            var point = new AxisPoint(new Millimeters(0), new Degrees(0), new Degrees(0));
            var axis = new AxisSnapshot(point, Homed: true, Alarm: false, Moving: false);
            return new DeviceSnapshot(DateTimeOffset.UtcNow, ConnectionState.Connected, axis, axis, axis, OutputState.Off, new BufferSnapshot(512, 0, true));
        }

        public void ReleaseRead() => _release.TrySetResult();
        public Task<AcceptedBlock> PreloadAsync(BufferBlock block, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task StartPreloadedAsync(int blockIndex, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task RequestImmediateLaserOffAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task CancelAndClearAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task StartHomingAsync(EngineeringAxis axis, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ApplyAxisProfileAsync(EngineeringAxis axis, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task StartJogAsync(EngineeringAxis axis, int direction, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task StopAxisAsync(EngineeringAxis axis, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
