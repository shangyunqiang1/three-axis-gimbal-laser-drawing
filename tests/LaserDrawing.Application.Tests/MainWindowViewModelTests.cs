using LaserDrawing.Import;
using System.IO;
using System.Text.Json;
using LaserDrawing.App;
using LaserDrawing.Application;
using LaserDrawing.Device;
using LaserDrawing.Device.Simulator;
using LaserDrawing.Device.ZMotion;
using LaserDrawing.Domain;
using LaserDrawing.Persistence;

namespace LaserDrawing.Application.Tests;

public sealed class MainWindowViewModelTests
{    /// <summary>关闭往返开关：这些测试固定 X 绘图路径（X=Xc），不走指定 X 的逆解。</summary>
    private static OperatorViewModel WithFixedX(OperatorViewModel oper)
    {
        oper.XReciprocationEnabled = false;
        return oper;
    }

    [Fact]
    public async Task Configured_controller_is_shown_as_waiting_for_connection_before_the_first_connect()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var configuration = new MachineConfigurationSummary(
            "ECI3428", "unverified", 0, 1, 2, 0, true, 512, 0, true);
        var viewModel = new MainWindowViewModel(
            coordinator,
            new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null),
            machineOptions: configuration);

        Assert.Equal("ECI3428 已配置，等待连接", viewModel.Operator.ControllerText);
    }
    [Fact]
    public async Task Password_change_requires_the_current_logged_in_password()
    {
        var path = Path.Combine(Path.GetTempPath(), "LaserDrawingTests", Guid.NewGuid().ToString("N"), "access-control.json");
        try
        {
            await using var controller = new SimulatedMotionController();
            var coordinator = new JobCoordinator(controller, new PreflightService());
            await coordinator.ConnectAsync(CancellationToken.None);
            var access = new AccessControlService(path);
            var viewModel = new MainWindowViewModel(
                coordinator,
                new ArtworkImportService(),
                new JobPreparationService(new ArtworkPlanningService(), coordinator, new DemoKinematicsModel(TestLimits.Wide)),
                accessControl: access);

            Assert.Null(viewModel.CompleteRoleLogin(UserRoles.Engineer, "admin123"));
            Assert.Equal("当前登录账户密码不正确。", viewModel.CompletePasswordChange(UserRoles.Engineer, "wrong", "new-engineer-password"));
            Assert.True(access.Verify(UserRoles.Engineer, "admin123"));

            Assert.Null(viewModel.CompletePasswordChange(UserRoles.Engineer, "admin123", "new-engineer-password"));
            Assert.True(access.Verify(UserRoles.Engineer, "new-engineer-password"));
        }
        finally
        {
            var directory = Path.GetDirectoryName(path)!;
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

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
            new JobPreparationService(new ArtworkPlanningService(), coordinator, new DemoKinematicsModel(TestLimits.Wide)));

        typeof(OperatorViewModel).GetProperty(property)!.SetValue(viewModel.Operator, "1,2");

        Assert.Equal("纸面参数无效", viewModel.Operator.DrawingSize);
        await ((AsyncCommand)viewModel.Operator.PrecheckCommand).ExecuteAsync();
        Assert.False(viewModel.Operator.CanStart);
        Assert.NotEmpty(viewModel.Operator.Failures);
    }

    [Fact]
    public async Task Custom_precheck_refines_captured_curve_and_displays_prepared_dimensions()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, new DemoKinematicsModel(TestLimits.Wide)),
            recipeConfigurationStore: TestLimits.PlanningBaselineStore())
        { Operator = { Width = "400", Height = "400", CenterX = "0", SegmentTolerance = "0.2" } };
        WithFixedX(viewModel.Operator);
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
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        using var model = new BlockingModel();
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, model),
            recipeConfigurationStore: TestLimits.PlanningBaselineStore());
        WithFixedX(viewModel.Operator);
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
        private readonly DemoKinematicsModel _inner = new(TestLimits.Wide);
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
            new JobPreparationService(new ArtworkPlanningService(), coordinator, new DemoKinematicsModel(TestLimits.Wide))) { Operator = { DrawingSpeed = value } };
        Assert.Contains("参数有效", viewModel.Operator.TheoreticalDrawingDuration);
        Assert.NotEmpty(viewModel.Operator.CurrentRecipe.Validate());
        await ((AsyncCommand)viewModel.Operator.PrecheckCommand).ExecuteAsync();
        Assert.False(viewModel.Operator.CanStart);
    }

    [Fact]
    public async Task Successful_precheck_builds_the_plan_and_source_change_revokes_it()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, new DemoKinematicsModel(TestLimits.Wide)),
            recipeConfigurationStore: TestLimits.PlanningBaselineStore());
        WithFixedX(viewModel.Operator);
        viewModel.Operator.CenterX = "0"; // Inside the simulator's -73..73 safe travel.
        var notifications = 0;
        viewModel.Operator.StartCommand.CanExecuteChanged += (_, _) => notifications++;
        await ((AsyncCommand)viewModel.Operator.PrecheckCommand).ExecuteAsync();
        Assert.True(viewModel.Operator.CanStart);
        Assert.Contains("SP 前瞻", viewModel.Operator.MotionPlanText);
        Assert.Contains("MERGE 开启", viewModel.Operator.MotionPlanText);
        // 估时依据如实展示：模拟器提供可用动态参数时按控制器轴动态参数估计。
        Assert.Contains("按控制器轴动态参数估计", viewModel.Operator.TheoreticalDrawingDuration);
        // 预检已并入演示按钮：按钮常可用，点击后会自动重新预检，因此不再由预检结果决定可用性。
        Assert.True(viewModel.Operator.StartCommand.CanExecute(null));
        Assert.True(notifications > 0);
        viewModel.Operator.PatternSource = "自定义图案";
        Assert.False(viewModel.Operator.CanStart);
        Assert.False(viewModel.Operator.HasPrechecked);
        await ((AsyncCommand)viewModel.Operator.StartCommand).ExecuteAsync();
        // 撤销后的预检结果让自动预检失败（自定义图案源没有可用图稿），所以不会真正启动。
        Assert.Equal(JobState.Ready, coordinator.State);
        Assert.False(viewModel.Operator.CanStart);
    }

    [Fact]
    public async Task Star_precheck_displays_the_final_subdivided_execution_trajectory()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var kinematics = new CalibratedKinematicsModel(
            new KinematicCalibration("SET_AFTER_P0_CALIBRATION", SchemaVersion: 2, LaserOffsetZ: 55),
            SoftLimits.Default);
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, kinematics),
            recipeConfigurationStore: TestLimits.PlanningBaselineStore())
        // Paper pinned: this test pins the subdivided execution trajectory for a known setup, not the shipped default.
        { Operator = { PaperDistance = "1000", Width = "210", Height = "297", CenterX = "0" } };
        WithFixedX(viewModel.Operator);

        Assert.Equal(11, viewModel.Operator.PreviewPoints.Count);
        Assert.Contains("轮廓顶点 10", viewModel.Operator.DrawingSize);
        Assert.Contains("实际轨迹点待预检", viewModel.Operator.DrawingSize);

        await ((AsyncCommand)viewModel.Operator.PrecheckCommand).ExecuteAsync();

        Assert.True(viewModel.Operator.CanStart, string.Join(" ", viewModel.Operator.Failures));
        Assert.Equal(161, viewModel.Operator.ActualTrajectoryPointCount);
        Assert.Contains("轮廓顶点 10", viewModel.Operator.DrawingSize);
        Assert.Contains("实际轨迹点 161", viewModel.Operator.DrawingSize);
        // 160 个绘制段加上开场定位到过渡点、收尾回待机两条空移腿，再加上五角星首段的关光引入段；
        // 关光引入不计入亮光点数，实际轨迹点仍是 161。引入段自身按最大线段长度（基线配方 5.00 mm）细分，
        // 随包空走过渡距离 10 mm 因此为 5 mm + 2.5 mm + 2.5 mm 三段：五角星按从左往右分区规则
        // 自最左顶点起笔，引入方向随之改为向上，第二段 5 mm 落在上限的浮点边界外被再分一次，
        // 前瞻段数因此为 165（自上方顶点起笔的旧顺序为 5 + 5 两段、164 段）。
        Assert.Contains("SP 前瞻 165 段 · 实际轨迹点 161", viewModel.Operator.MotionPlanText);

        viewModel.Operator.Width = "700";

        Assert.Null(viewModel.Operator.ActualTrajectoryPointCount);
        Assert.Equal(11, viewModel.Operator.PreviewPoints.Count);
    }

    [Fact]
    public async Task Desktop_navigation_exposes_demo_roles_patterns_and_engineer_tabs()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null));

        Assert.True(viewModel.IsOperator);
        // 内置图案集合：五角星／爱心／雪花（程序内生成）＋ 甲方 Logo（随程序集的内置 CAD 图纸），共 4 张。
        Assert.Equal(4, viewModel.Operator.Patterns.Count);
        // 页签顺序与界面 TabControl 一致：第一项是「控制器连接」，也是打开工程页的落点。
        Assert.Equal(8, viewModel.Engineer.EngineerTabs.Count);
        Assert.Equal("控制器连接", viewModel.Engineer.EngineerTabs[0]);
        Assert.Equal("控制器连接", viewModel.Engineer.EngineerTab);
        Assert.Contains("轴参数", viewModel.Engineer.EngineerTabs);
        Assert.DoesNotContain("轴设置", viewModel.Engineer.EngineerTabs);
        Assert.Equal(1, viewModel.Operator.Recipes.Count);
        Assert.Equal(11, viewModel.Operator.Patterns[0].Points.Count);
        Assert.Equal(10, viewModel.Operator.Patterns[0].ContourVertexCount);
        Assert.True(viewModel.Operator.Patterns[0].IsClosed);
        Assert.Equal(viewModel.Operator.Patterns[0].Points[0], viewModel.Operator.Patterns[0].Points[^1]);
        Assert.Equal(viewModel.Operator.Patterns[0].Points.Max(point => point.V.Value), viewModel.Operator.Patterns[0].Points[0].V.Value);
        Assert.Contains("理论绘制时长", viewModel.Operator.TheoreticalDrawingDuration);

        viewModel.Operator.SelectPatternCommand.Execute(
            viewModel.Operator.Patterns.Single(pattern => pattern.Id == "heart"));
        Assert.Equal("爱心", viewModel.Operator.SelectedPattern?.Name);
        Assert.Equal("内置图案", viewModel.Operator.PatternSource);
        Assert.NotEmpty(viewModel.Operator.PreviewPoints);

        await coordinator.ConnectAsync(CancellationToken.None);
        viewModel.SelectRoleCommand.Execute("设备工程师");
        viewModel.Engineer.SelectEngineerTabCommand.Execute("机构标定");
        Assert.True(viewModel.IsEngineer);
        Assert.Equal("机构标定", viewModel.Engineer.EngineerTab);
        Assert.Contains("保存", viewModel.Engineer.EngineerTabDescription);
        Assert.Equal(9, viewModel.Engineer.EngineerDetailRows.Count);
        foreach (var tab in viewModel.Engineer.EngineerTabs)
        {
            viewModel.Engineer.SelectEngineerTabCommand.Execute(tab);
            // 机构标定 carries nine rows, the manual page shows its state in the axis columns and carries none,
            // 控制器连接 keeps its address form and guidance column and carries none,
            // 激光控制 lists TTL output, polarity, gate delays, readback and manual output,
            // 工艺配方 lists the recipe values, the corner-fidelity minimum line length, the two angle ranges
            // (直线转角范围、曲线接缝切向转角范围) and the 直线／曲线切换零速 state.
            var expected = tab switch { "机构标定" => 9, "轴参数" or "手动动作" or "控制器连接" => 0, "激光控制" => 5, "工艺配方" => 14, _ => 4 };
            Assert.Equal(expected, viewModel.Engineer.EngineerDetailRows.Count);
        }

        // 内置配方只有「演示」一种，其数值即当前现场设定。
        Assert.Equal("演示", viewModel.Operator.SelectedRecipeName);
        Assert.Equal(200, viewModel.Operator.CurrentRecipe.DrawingSpeedMmPerSecond);
        Assert.Equal(.20, viewModel.Operator.CurrentRecipe.SegmentToleranceMm);
        Assert.Equal(1000, viewModel.Operator.CurrentRecipe.CornerAccelerationMmPerSecondSquared);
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
    public async Task Opening_the_engineer_workspace_always_lands_on_the_controller_connection_tab()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null));

        // 未进入工程页时落点已是第一页签；进入后不再是上一次停留的页（曾经的默认「轴状态」）。
        Assert.Equal("控制器连接", viewModel.Engineer.EngineerTab);
        viewModel.SelectRoleCommand.Execute("设备工程师");
        Assert.True(viewModel.IsEngineer);
        Assert.Equal("控制器连接", viewModel.Engineer.EngineerTab);

        // 停留在别的页面后切走再回来：重新从第一个页签进入工程页。
        viewModel.Engineer.SelectEngineerTabCommand.Execute("工艺配方");
        Assert.Equal("工艺配方", viewModel.Engineer.EngineerTab);
        viewModel.SelectRoleCommand.Execute("演示操作员");
        viewModel.SelectRoleCommand.Execute("设备工程师");
        Assert.Equal("控制器连接", viewModel.Engineer.EngineerTab);

        // 选页命令的空参数回退同样落在第一页签。
        viewModel.Engineer.SelectEngineerTabCommand.Execute(null);
        Assert.Equal("控制器连接", viewModel.Engineer.EngineerTab);
    }

    [Fact]
    public async Task Hold_buttons_need_a_connected_engineer_and_positioning_needs_homing()
    {
        var controller = new FlakyMotionController { Homed = false };
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null)) { CurrentRole = "设备工程师" };

        // Jog is available without homing; positioning is not, and the reason is readable.
        Assert.True(viewModel.Engineer.CanJogX);
        Assert.False(viewModel.Engineer.CanPositionX);
        Assert.Contains("未回零", viewModel.Engineer.PositionBlockerX);
        Assert.Equal("未回零", viewModel.Engineer.XAxisHomingText);
        // The budget input starts from the configuration value, and the target from the travel centre, both with two decimals.
        Assert.Equal("20.00", viewModel.Engineer.JogMaxStepX);
        Assert.Equal("75.00", viewModel.Engineer.PositionTargetX);

        controller.Homed = true;
        await coordinator.RefreshAsync(CancellationToken.None);
        viewModel.Engineer.PositionTargetX = "12.5";
        Assert.True(viewModel.Engineer.CanPositionX);
        Assert.Equal("", viewModel.Engineer.PositionBlockerX);
        Assert.Equal("已回零", viewModel.Engineer.XAxisHomingText);

        viewModel.Engineer.JogMaxStepX = "0";
        Assert.False(viewModel.Engineer.CanJogX);
        Assert.True(viewModel.Engineer.CanPositionX);
        viewModel.Engineer.PositionTargetX = "74";
        Assert.False(viewModel.Engineer.CanPositionX);
        Assert.Contains("软限位", viewModel.Engineer.PositionBlockerX);
        viewModel.Engineer.PositionTargetX = "73";
        Assert.True(viewModel.Engineer.CanPositionX);

        // An unusable target keeps the button disabled with an actionable reason.
        viewModel.Engineer.PositionTargetX = "1,5";
        Assert.False(viewModel.Engineer.CanPositionX);
        Assert.Contains("目标坐标", viewModel.Engineer.PositionBlockerX);

        // Leaving the engineer role takes the whole manual page away.
        viewModel.CurrentRole = "演示操作员";
        Assert.False(viewModel.Engineer.CanJogX);
        Assert.Contains("设备工程师", viewModel.Engineer.HoldMotionBlocker);
    }

    [Fact]
    public async Task Pressing_and_releasing_a_jog_button_moves_and_stops_the_axis()
    {
        var controller = new FlakyMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null)) { CurrentRole = "设备工程师" };

        await viewModel.Engineer.PressHoldMotionAsync("X+");

        // The press asks the controller for exactly the step the input shows — here the configured 20.00.
        Assert.Equal([(EngineeringAxis.X, 20d)], controller.Jogs);
        Assert.True(viewModel.Engineer.IsHoldMotionActive);
        Assert.Contains("按住动作", viewModel.Operator.Message);
        Assert.Contains("本次目标移动 20.00 mm", viewModel.Operator.Message);
        // The held axis keeps its own button usable so its release is never swallowed; the others lock out.
        Assert.True(viewModel.Engineer.CanJogX);
        Assert.False(viewModel.Engineer.CanJogA);
        Assert.Contains("已有按住动作未结束", viewModel.Engineer.HoldMotionBlocker);

        controller.Advance(EngineeringAxis.X, 3);
        await coordinator.RefreshAsync(CancellationToken.None);
        viewModel.Engineer.Refresh();
        Assert.Contains("已移动 3.000 mm", viewModel.Engineer.HoldMotionText);

        await viewModel.Engineer.ReleaseHoldMotionAsync("已松开按钮");

        Assert.False(viewModel.Engineer.IsHoldMotionActive);
        Assert.Equal([EngineeringAxis.X], controller.AxisStops);
        await WaitUntilAsync(() => viewModel.Engineer.HoldMotionLastResult.Contains("点动已停止"), "hold stop must be reported");
        Assert.True(viewModel.Engineer.CanJogA);
    }

    [Fact]
    public async Task A_zero_or_missing_budget_keeps_the_press_disabled_or_refused()
    {
        var controller = new FlakyMotionController { MaxJogDistance = 0 };
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null)) { CurrentRole = "设备工程师" };

        // No configured value: the input offers the default 1.00 rather than refusing the press.
        Assert.Equal("1.00", viewModel.Engineer.JogMaxStepX);

        viewModel.Engineer.JogMaxStepX = "0";
        Assert.False(viewModel.Engineer.CanJogX);
        Assert.Contains("不会移动", viewModel.Engineer.JogBlockerX);

        await viewModel.Engineer.PressHoldMotionAsync("X+");

        Assert.Empty(controller.Jogs);
        Assert.False(viewModel.Engineer.IsHoldMotionActive);
        await WaitUntilAsync(() => viewModel.Operator.Message.Contains("不会移动"), "the zero budget must be reported");

        // A budget the operator types replaces the configuration value for this press.
        viewModel.Engineer.JogMaxStepX = "2.5";
        await viewModel.Engineer.PressHoldMotionAsync("X+");
        Assert.Single(controller.Jogs);
        Assert.Equal(2.5, coordinator.HoldMotion.MaxDistance, 3);
    }

    [Fact]
    public async Task Reaching_the_max_step_distance_stops_the_press_and_reports_it()
    {
        var controller = new FlakyMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null)) { CurrentRole = "设备工程师" };

        await viewModel.Engineer.PressHoldMotionAsync("X+");
        // The controller runs the axis to the offset the press was given and stops there by itself.
        controller.Advance(EngineeringAxis.X, 20, moving: false);
        await coordinator.RefreshAsync(CancellationToken.None);

        // The step is used up: the press is over, the axis is stopped, and the operator is told why.
        Assert.False(viewModel.Engineer.IsHoldMotionActive);
        Assert.Equal([EngineeringAxis.X], controller.AxisStops);
        await WaitUntilAsync(() => viewModel.Engineer.HoldMotionLastResult.Contains("已达点动最大步进距离"), "limit stop must be reported");
        Assert.Contains("松开按钮后可重新按住继续", viewModel.Engineer.HoldMotionLastResult);
    }

    [Fact]
    public async Task Positioning_press_is_refused_on_an_unhomed_axis_and_accepted_once_homed()
    {
        var controller = new FlakyMotionController { Homed = false };
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null)) { CurrentRole = "设备工程师" };

        await viewModel.Engineer.PressHoldMotionAsync("X");

        Assert.Empty(controller.Moves);
        await WaitUntilAsync(() => viewModel.Operator.Message.Contains("未回零，拒绝定位"), "unhomed positioning must be refused");

        controller.Homed = true;
        await coordinator.RefreshAsync(CancellationToken.None);

        // The target is set to the axis's current position (0.00): the press reports at-target instead of moving.
        viewModel.Engineer.PositionTargetX = "0.00";
        await viewModel.Engineer.PressHoldMotionAsync("X");
        Assert.Empty(controller.Moves);
        await WaitUntilAsync(() => viewModel.Engineer.HoldMotionLastResult.Contains("已在目标位置"), "an at-target press must be reported");

        // An unusable target keeps the button disabled with an actionable reason.
        viewModel.Engineer.PositionTargetX = "abc";
        Assert.False(viewModel.Engineer.CanPositionX);
        Assert.Contains("目标坐标", viewModel.Engineer.PositionBlockerX);

        viewModel.Engineer.PositionTargetX = "12.5";
        await viewModel.Engineer.PressHoldMotionAsync("X");

        Assert.Equal([(EngineeringAxis.X, 12.5d)], controller.Moves);
        Assert.True(viewModel.Engineer.IsHoldMotionActive);
        Assert.Contains("定位 → 12.50 mm", viewModel.Operator.Message);

        controller.Advance(EngineeringAxis.X, 12.5);
        await coordinator.RefreshAsync(CancellationToken.None);

        Assert.False(viewModel.Engineer.IsHoldMotionActive);
        await WaitUntilAsync(() => viewModel.Engineer.HoldMotionLastResult.Contains("已到达目标"), "arrival must be reported");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string because)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(10);
        }
        Assert.True(condition(), because);
    }

    [Fact]
    public async Task Engineering_and_maintenance_workspaces_allow_offline_configuration_but_block_connected_motion()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null));

        viewModel.SelectRoleCommand.Execute("设备工程师");

        Assert.True(viewModel.IsEngineer);
        Assert.True(viewModel.CanEnterRestrictedWorkspace);

        await coordinator.ConnectAsync(CancellationToken.None);
        Assert.True(viewModel.CanEnterRestrictedWorkspace);

        viewModel.CurrentRole = "演示操作员";
        var block = new BufferBlock(0,
        [
            new MotionCommand(new AxisPoint(new Millimeters(0), new Degrees(0), new Degrees(0)), LaserGate.Off),
            new MotionCommand(new AxisPoint(new Millimeters(1), new Degrees(0), new Degrees(0)), LaserGate.Off, true)
        ], "role-switch");
        await controller.PreloadAsync(block, CancellationToken.None);
        await coordinator.RefreshAsync(CancellationToken.None);

        // A queued block must not lock the pages out: the engineer has to get in to clear it, and every
        // engineering action stays gated by the coordinator instead.
        Assert.True(viewModel.CanEnterRestrictedWorkspace);
        viewModel.SelectRoleCommand.Execute("维护管理员");
        Assert.True(viewModel.IsAdministrator);

        // Moving axes still block navigation.
        await controller.StartPreloadedAsync(0, CancellationToken.None);
        await coordinator.RefreshAsync(CancellationToken.None);
        Assert.False(viewModel.CanEnterRestrictedWorkspace);
        Assert.Contains("正在运动", viewModel.RestrictedWorkspaceSwitchBlocker);
    }

    [Fact]
    public async Task Saving_controller_endpoint_offline_persists_it_without_hardware_writes()
    {
        var controller = new FlakyMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var store = new InMemoryTextFileStore("machine.json",
            JsonSerializer.Serialize(new ZMotionOptions { ControllerIp = "192.168.0.9" }));
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null),
            machineConfigurationPath: "machine.json", textFileStore: store,
            machineConfigurationCodec: new ZMotionConfigurationValidator()) { CurrentRole = UserRoles.Engineer };
        viewModel.ConfigurationEditor.Draft.ControllerIp = "10.0.0.88";

        await ((AsyncCommand)viewModel.ConfigurationEditor.SaveControllerEndpointCommand).ExecuteAsync(null);

        Assert.Equal("10.0.0.88", ZMotionOptions.Parse(store.Contents).ControllerIp);
        Assert.Contains("未向控制器写入任何参数", viewModel.ConfigurationEditor.Status);
    }

    [Fact]
    public async Task Debug_settings_can_allow_engineering_workspace_navigation_without_device_status()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"laser-drawing-debug-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(settingsPath, "{ \"allowRestrictedWorkspaceNavigation\": true }");
            var settings = DebugSettings.Parse(await File.ReadAllTextAsync(settingsPath));
            await using var controller = new SimulatedMotionController();
            var coordinator = new JobCoordinator(controller, new PreflightService());
            var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
                new JobPreparationService(new ArtworkPlanningService(), coordinator, null),
                allowRestrictedWorkspaceNavigation: settings.AllowRestrictedWorkspaceNavigation);

            viewModel.SelectRoleCommand.Execute("设备工程师");

            Assert.True(viewModel.IsEngineer);
            Assert.Contains("allowRestrictedWorkspaceNavigation 已放行", viewModel.RestrictedWorkspaceSwitchBlocker);
        }
        finally
        {
            if (File.Exists(settingsPath)) File.Delete(settingsPath);
        }
    }

    [Fact]
    public async Task Debug_override_switches_a_restricted_role_without_requesting_a_password()
    {
        var path = Path.Combine(Path.GetTempPath(), "LaserDrawingTests", Guid.NewGuid().ToString("N"), "access-control.json");
        try
        {
            await using var controller = new SimulatedMotionController();
            var coordinator = new JobCoordinator(controller, new PreflightService());
            var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
                new JobPreparationService(new ArtworkPlanningService(), coordinator, null),
                accessControl: new AccessControlService(path),
                allowRestrictedWorkspaceNavigation: true);

            var passwordRequests = 0;
            viewModel.PasswordRequired += _ => passwordRequests++;

            viewModel.SelectRoleCommand.Execute("设备工程师");

            Assert.True(viewModel.IsEngineer);
            Assert.Equal(0, passwordRequests);
            Assert.Contains("配置免登录", viewModel.Operator.Message);
        }
        finally
        {
            var directory = Path.GetDirectoryName(path)!;
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Homing_buttons_require_an_engineer_and_a_connected_controller()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null),
            allowRestrictedWorkspaceNavigation: true);

        viewModel.SelectRoleCommand.Execute("设备工程师");
        Assert.False(viewModel.Engineer.CanHomeAxis);
        Assert.False(viewModel.Engineer.HomeAxisCommand.CanExecute("X"));
        Assert.Contains("未连接控制器", viewModel.Engineer.HomeAxisBlocker);

        await coordinator.ConnectAsync(CancellationToken.None);
        viewModel.Engineer.Refresh();

        Assert.True(viewModel.Engineer.CanHomeAxis);
        Assert.True(viewModel.Engineer.HomeAxisCommand.CanExecute("X"));
    }

    [Fact]
    public async Task Restricted_roles_still_request_a_password_when_the_debug_override_is_off()
    {
        var path = Path.Combine(Path.GetTempPath(), "LaserDrawingTests", Guid.NewGuid().ToString("N"), "access-control.json");
        try
        {
            await using var controller = new SimulatedMotionController();
            var coordinator = new JobCoordinator(controller, new PreflightService());
            await coordinator.ConnectAsync(CancellationToken.None);
            var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
                new JobPreparationService(new ArtworkPlanningService(), coordinator, null),
                accessControl: new AccessControlService(path));

            string? requested = null;
            viewModel.PasswordRequired += role => requested = role;

            viewModel.SelectRoleCommand.Execute("设备工程师");

            Assert.False(viewModel.IsEngineer);
            Assert.Equal(UserRoles.Engineer, requested);
        }
        finally
        {
            var directory = Path.GetDirectoryName(path)!;
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Restricted_workspace_navigation_setting_is_applied_in_every_build()
    {
        var defaults = DebugSettings.Parse("{}");
        var settings = DebugSettings.Parse("{ \"allowRestrictedWorkspaceNavigation\": true }");

        Assert.False(defaults.AllowRestrictedWorkspaceNavigation);
        Assert.False(defaults.IsRestrictedWorkspaceNavigationAllowed);
        Assert.True(settings.AllowRestrictedWorkspaceNavigation);
        Assert.True(settings.IsRestrictedWorkspaceNavigationAllowed);
    }

    [Fact]
    public async Task Saving_kinematics_calibration_persists_the_draft_and_updates_preflight_model()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var source = JsonSerializer.Serialize(new ZMotionOptions
        {
            Kinematics = new KinematicCalibration("initial-v2", SchemaVersion: 2)
        });
        var store = new InMemoryTextFileStore("machine.json", source);
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null),
            machineConfigurationPath: "machine.json", textFileStore: store,
            machineConfigurationCodec: new ZMotionConfigurationValidator()) { CurrentRole = "设备工程师" };
        viewModel.ConfigurationEditor.Draft.Kinematics.Version = "edited-v2";
        viewModel.ConfigurationEditor.Draft.Kinematics.LaserOffsetX = 8.25;

        await ((AsyncCommand)viewModel.ConfigurationEditor.SaveKinematicsCommand).ExecuteAsync(null);

        var saved = ZMotionOptions.Parse(store.Contents).Kinematics;
        Assert.Equal("edited-v2", saved?.Version);
        Assert.Equal(8.25, saved?.LaserOffsetX);
        Assert.Equal("edited-v2", viewModel.Operator.KinematicsModelVersion);
        Assert.Contains("已保存", viewModel.ConfigurationEditor.Status);
    }

    [Fact]
    public async Task Saving_laser_configuration_does_not_change_axis_configuration()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var sourceOptions = new ZMotionOptions
        {
            ControllerIp = "192.168.0.9",
            XAxis = 0,
            AAxis = 1,
            BAxis = 2,
            LaserOutput = 3,
            LaserActiveHigh = true
        };
        var store = new InMemoryTextFileStore("machine.json", JsonSerializer.Serialize(sourceOptions));
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null),
            machineConfigurationPath: "machine.json", textFileStore: store,
            machineConfigurationCodec: new ZMotionConfigurationValidator()) { CurrentRole = "设备工程师" };
        viewModel.ConfigurationEditor.Draft.ControllerIp = "10.0.0.88";
        viewModel.ConfigurationEditor.Draft.XAxis = 2;
        viewModel.ConfigurationEditor.Draft.LaserOutput = 7;
        viewModel.ConfigurationEditor.Draft.LaserActiveHigh = false;
        viewModel.ConfigurationEditor.Draft.LaserOnDelayMs = 250;
        viewModel.ConfigurationEditor.Draft.LaserOffDelayMs = 300;

        await ((AsyncCommand)viewModel.ConfigurationEditor.SaveLaserConfigurationCommand).ExecuteAsync(null);

        var saved = ZMotionOptions.Parse(store.Contents);
        Assert.Equal("192.168.0.9", saved.ControllerIp);
        Assert.Equal(0, saved.XAxis);
        Assert.Equal(1, saved.AAxis);
        Assert.Equal(2, saved.BAxis);
        Assert.Equal(7, saved.LaserOutput);
        Assert.False(saved.LaserActiveHigh);
        // 源配置没有等待字段：读取为 0，保存只覆盖激光字段且写入新值。
        Assert.Equal(250, saved.LaserOnDelayMs);
        Assert.Equal(300, saved.LaserOffDelayMs);
        Assert.Contains("未向控制器写入任何轴参数", viewModel.ConfigurationEditor.Status);
        Assert.Contains("下一次预检", viewModel.ConfigurationEditor.Status);
    }

    [Fact]
    public async Task Saving_laser_configuration_rejects_out_of_range_gate_delays()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var sourceOptions = new ZMotionOptions { ControllerIp = "192.168.0.9", XAxis = 0, AAxis = 1, BAxis = 2 };
        var store = new InMemoryTextFileStore("machine.json", JsonSerializer.Serialize(sourceOptions));
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null),
            machineConfigurationPath: "machine.json", textFileStore: store,
            machineConfigurationCodec: new ZMotionConfigurationValidator()) { CurrentRole = "设备工程师" };
        viewModel.ConfigurationEditor.Draft.LaserOnDelayMs = -1;
        viewModel.ConfigurationEditor.Draft.LaserOffDelayMs = Recipe.MaxLaserDelayMs + 1;

        await ((AsyncCommand)viewModel.ConfigurationEditor.SaveLaserConfigurationCommand).ExecuteAsync(null);

        Assert.Contains("开光等待时间", viewModel.ConfigurationEditor.Status);
        // 校验失败时不写文件：磁盘内容仍是原始配置。
        Assert.Equal(0, ZMotionOptions.Parse(store.Contents).LaserOffDelayMs);
    }

    [Fact]
    public async Task Saving_homing_offsets_persists_only_the_three_axis_offsets()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var sourceOptions = new ZMotionOptions
        {
            ControllerIp = "192.168.0.9",
            Engineering = new EngineeringConfiguration
            {
                X = new EngineeringAxisProfile { Homing = new AxisHomingProfile { Mode = 35, Speed = 10, Creep = 2, Offset = 0, UseDriveHoming = true } },
                A = new EngineeringAxisProfile { Homing = new AxisHomingProfile { Mode = 35, Speed = 11, Creep = 3, Offset = 0, UseDriveHoming = true } },
                B = new EngineeringAxisProfile { Homing = new AxisHomingProfile { Mode = 35, Speed = 12, Creep = 4, Offset = 0, UseDriveHoming = true } }
            }
        };
        var store = new InMemoryTextFileStore("machine.json", JsonSerializer.Serialize(sourceOptions));
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null),
            machineConfigurationPath: "machine.json", textFileStore: store,
            machineConfigurationCodec: new ZMotionConfigurationValidator()) { CurrentRole = "设备工程师" };
        viewModel.ConfigurationEditor.Draft.Axes[0].HomingOffset = 1.25f;
        viewModel.ConfigurationEditor.Draft.Axes[1].HomingOffset = -2.5f;
        viewModel.ConfigurationEditor.Draft.Axes[2].HomingOffset = 3.75f;

        await ((AsyncCommand)viewModel.ConfigurationEditor.SaveHomingOffsetsCommand).ExecuteAsync(null);

        var saved = ZMotionOptions.Parse(store.Contents).Engineering!;
        Assert.Equal(1.25f, saved.X!.Homing!.Offset);
        Assert.Equal(-2.5f, saved.A!.Homing!.Offset);
        Assert.Equal(3.75f, saved.B!.Homing!.Offset);
        Assert.Equal(35, saved.X.Homing.Mode);
        Assert.Equal(10f, saved.X.Homing.Speed);
        Assert.Contains("已保存到 machine.json", viewModel.ConfigurationEditor.Status);
    }

    [Fact]
    public async Task Saving_the_jog_direction_persists_it_and_applies_it_to_the_next_press()
    {
        var controller = new FlakyMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var sourceOptions = new ZMotionOptions
        {
            ControllerIp = "192.168.0.9",
            Engineering = new EngineeringConfiguration
            {
                X = new EngineeringAxisProfile { Jog = new AxisJogProfile { Speed = 10, StopMode = 2, MaxDistance = 1 } },
                A = new EngineeringAxisProfile { Jog = new AxisJogProfile { Speed = 11, StopMode = 2, MaxDistance = 1 } },
                B = new EngineeringAxisProfile { Jog = new AxisJogProfile { Speed = 12, StopMode = 2, MaxDistance = 1 } }
            }
        };
        var store = new InMemoryTextFileStore("machine.json", JsonSerializer.Serialize(sourceOptions));
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null),
            machineConfigurationPath: "machine.json", textFileStore: store,
            machineConfigurationCodec: new ZMotionConfigurationValidator()) { CurrentRole = "设备工程师" };

        // The three axes start on the documented convention: JOG+ travels towards increasing coordinates.
        Assert.Equal("X 轴 坐标增大 · A 轴 坐标增大 · B 轴 坐标增大", JogDirectionsOf(viewModel));

        viewModel.ConfigurationEditor.Draft.Axes[1].JogDirectionInverted = true;
        await ((AsyncCommand)viewModel.ConfigurationEditor.SaveJogDirectionsCommand).ExecuteAsync(null);

        var saved = ZMotionOptions.Parse(store.Contents).Engineering!;
        Assert.False(saved.X!.Jog!.InvertDirection);
        Assert.True(saved.A!.Jog!.InvertDirection);
        Assert.False(saved.B!.Jog!.InvertDirection);
        Assert.Equal(1, saved.A.Jog.MaxDistance, 3);

        // The mapping reaches the running session, so the operator can press the button and read the result.
        Assert.True(coordinator.TryGetMotionLimits(EngineeringAxis.A)!.JogDirectionInverted);
        Assert.False(coordinator.TryGetMotionLimits(EngineeringAxis.X)!.JogDirectionInverted);
        Assert.Contains("已在当前运行中生效", viewModel.ConfigurationEditor.Status);
        Assert.Contains("未向控制器写入任何轴参数", viewModel.ConfigurationEditor.Status);

        await viewModel.Engineer.PressHoldMotionAsync("A-");

        // A− on an inverted axis travels the positive coordinate direction, and the record states why.
        Assert.Equal([(EngineeringAxis.A, 20d)], controller.Jogs);
        Assert.Contains("已设置 JOG+ 取反", viewModel.Operator.Message);
    }

    [Fact]
    public async Task A_jog_direction_that_cannot_be_applied_still_reports_the_saved_file()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var store = new InMemoryTextFileStore("machine.json", JsonSerializer.Serialize(new ZMotionOptions
        {
            ControllerIp = "192.168.0.9",
            Engineering = new EngineeringConfiguration { X = new EngineeringAxisProfile { Jog = new AxisJogProfile { Speed = 10 } } }
        }));
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null),
            machineConfigurationPath: "machine.json", textFileStore: store,
            machineConfigurationCodec: new ZMotionConfigurationValidator()) { CurrentRole = "设备工程师" };
        viewModel.ConfigurationEditor.Draft.Axes[0].JogDirectionInverted = true;

        await ((AsyncCommand)viewModel.ConfigurationEditor.SaveJogDirectionsCommand).ExecuteAsync(null);

        // The file is the durable part; a controller that cannot take the change at runtime must not lose the edit.
        Assert.True(ZMotionOptions.Parse(store.Contents).Engineering!.X!.Jog!.InvertDirection);
        Assert.Contains("已保存到 machine.json", viewModel.ConfigurationEditor.Status);
        Assert.Contains("当前运行未更新", viewModel.ConfigurationEditor.Status);
    }

    private static string JogDirectionsOf(MainWindowViewModel viewModel)
    {
        const string prefix = "点动方向（JOG+）：";
        var text = viewModel.Engineer.JogDirectionText;
        return text[prefix.Length..text.IndexOf('；')];
    }

    [Fact]
    public async Task Saving_laser_configuration_applies_immediately_and_refreshes_the_summary()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var source = JsonSerializer.Serialize(new ZMotionOptions
        {
            ControllerIp = "192.168.0.9",
            LaserOutput = 0,
            LaserActiveHigh = true
        });
        var store = new InMemoryTextFileStore("machine.json", source);
        var configuration = new MachineConfigurationSummary(
            "ECI3428", "test", 0, 1, 2, 0, true, 512, 0, true);
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null),
            machineOptions: configuration,
            machineConfigurationPath: "machine.json", textFileStore: store,
            machineConfigurationCodec: new ZMotionConfigurationValidator()) { CurrentRole = "设备工程师" };
        viewModel.ConfigurationEditor.Draft.LaserOutput = 7;
        viewModel.ConfigurationEditor.Draft.LaserActiveHigh = false;
        viewModel.Engineer.EngineerTab = "激光控制";

        await ((AsyncCommand)viewModel.ConfigurationEditor.SaveLaserConfigurationCommand).ExecuteAsync(null);

        Assert.Contains("即时生效", viewModel.ConfigurationEditor.Status);
        Assert.NotNull(viewModel.MachineConfiguration);
        Assert.Equal(7, viewModel.MachineConfiguration.LaserOutput);
        Assert.False(viewModel.MachineConfiguration.LaserActiveHigh);
        Assert.Contains("输出 7", viewModel.Engineer.EngineerConfigurationText);
        Assert.Equal(7, ZMotionOptions.Parse(store.Contents).LaserOutput);
    }

    [Fact]
    public async Task Ttl_save_never_claims_a_controller_side_effect_without_a_session()
    {
        // Never connected: only the local running configuration can have been updated.
        var offlineController = new FlakyMotionController();
        var offlineCoordinator = new JobCoordinator(offlineController, new PreflightService());
        var offlineStore = new InMemoryTextFileStore("machine.json",
            JsonSerializer.Serialize(new ZMotionOptions { ControllerIp = "192.168.0.9", LaserOutput = 0, LaserActiveHigh = true }));
        var offline = new MainWindowViewModel(offlineCoordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), offlineCoordinator, null),
            machineConfigurationPath: "machine.json", textFileStore: offlineStore,
            machineConfigurationCodec: new ZMotionConfigurationValidator()) { CurrentRole = "设备工程师" };
        offline.ConfigurationEditor.Draft.LaserOutput = 7;

        await ((AsyncCommand)offline.ConfigurationEditor.SaveLaserConfigurationCommand).ExecuteAsync(null);

        Assert.Contains("连接后按新配置输出", offline.ConfigurationEditor.Status);
        Assert.DoesNotContain("已在控制器上即时生效", offline.ConfigurationEditor.Status);
        Assert.Equal(7, ZMotionOptions.Parse(offlineStore.Contents).LaserOutput);

        // Session lost after a successful connection: engineering actions are refused, and the report
        // must say so rather than claim the new mapping reached the controller.
        var lostController = new FlakyMotionController();
        var lostCoordinator = new JobCoordinator(lostController, new PreflightService());
        await lostCoordinator.ConnectAsync(CancellationToken.None);
        lostController.FailRead = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => lostCoordinator.RefreshAsync(CancellationToken.None));
        Assert.Equal(JobState.Unknown, lostCoordinator.State);
        var lostStore = new InMemoryTextFileStore("machine.json",
            JsonSerializer.Serialize(new ZMotionOptions { ControllerIp = "192.168.0.9", LaserOutput = 0, LaserActiveHigh = true }));
        var lost = new MainWindowViewModel(lostCoordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), lostCoordinator, null),
            machineConfigurationPath: "machine.json", textFileStore: lostStore,
            machineConfigurationCodec: new ZMotionConfigurationValidator()) { CurrentRole = "设备工程师" };
        lost.ConfigurationEditor.Draft.LaserOutput = 7;

        await ((AsyncCommand)lost.ConfigurationEditor.SaveLaserConfigurationCommand).ExecuteAsync(null);

        Assert.Contains("即时生效被拒绝", lost.ConfigurationEditor.Status);
        Assert.DoesNotContain("已在控制器上即时生效", lost.ConfigurationEditor.Status);
        Assert.Equal(7, ZMotionOptions.Parse(lostStore.Contents).LaserOutput);
    }

    [Fact]
    public async Task Logo_builtin_pattern_keeps_its_cad_contours_and_fixed_x()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null));
        var logo = Assert.Single(viewModel.Operator.Patterns, pattern => pattern.Id == "logo");

        // 甲方标识由内置 DXF 解析而来：多条独立折线轮廓（原图 16 条），不是一条连起来的线。
        Assert.Equal("Logo", logo.Name);
        Assert.Equal(16, logo.Contours.Count);
        Assert.All(logo.Contours, contour => Assert.True(contour.Count >= 2));
        Assert.Equal(logo.Contours.Sum(contour => contour.Count), logo.Points.Count);
        // 固定 X 是这张图本身的性质：往返设置对它不生效，界面据此显示约束说明。
        Assert.False(logo.AllowsXAxisMotion);
        Assert.True(logo.IsXAxisFixed);
    }

    [Fact]
    public async Task Snowflake_builtin_pattern_has_six_branched_arms_matching_its_thumbnail()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null));
        var snowflake = Assert.Single(viewModel.Operator.Patterns, pattern => pattern.Id == "snowflake");

        Assert.Equal(43, snowflake.Points.Count);
        var radii = snowflake.Points.Select(point => Math.Sqrt(point.U.Value * point.U.Value + point.V.Value * point.V.Value));
        Assert.Equal(6, radii.Count(radius => Math.Abs(radius - 150) < .001));
        Assert.Equal(12, radii.Count(radius => radius is > 100 and < 140));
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
    public async Task Paper_edit_during_the_device_read_cannot_restore_an_outdated_precheck_result()
    {
        await using var controller = new BlockingSnapshotController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        controller.BlockReads = true;
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, new DemoKinematicsModel(TestLimits.Wide)),
            recipeConfigurationStore: TestLimits.PlanningBaselineStore());
        WithFixedX(viewModel.Operator);

        var precheck = ((AsyncCommand)viewModel.Operator.PrecheckCommand).ExecuteAsync();
        await controller.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        // 任何纸面编辑都必须让在途预检结果作废（设备读回期间同样成立）。
        viewModel.Operator.Width = "300";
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

    [Fact]
    public async Task Builtin_patterns_all_recommend_the_demo_recipe()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null));

        Assert.Equal(4, viewModel.Operator.Patterns.Count);
        Assert.All(viewModel.Operator.Patterns, pattern => Assert.Equal("演示", pattern.Recipe));

        // 内置图案都推荐「演示」，选择图案后当前配方即该推荐配方（本版本只有这一种配方）。
        foreach (var pattern in viewModel.Operator.Patterns)
        {
            viewModel.Operator.SelectPatternCommand.Execute(pattern);
            Assert.Equal("演示", viewModel.Operator.SelectedRecipeName);
        }
    }

    [Fact]
    public async Task Saved_custom_pattern_survives_a_restart_and_still_re_tessellates()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var store = CreateEmptyLibrary();
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        try
        {
            await File.WriteAllTextAsync(path, "0\nSECTION\n2\nENTITIES\n0\nCIRCLE\n10\n0\n20\n0\n40\n0.1\n0\nENDSEC\n0\nEOF\n");
            var first = CreateOperator(coordinator, store, TestLimits.PlanningBaselineStore());
            await first.ImportCadAsync(path);
            var importedPoints = first.PreviewPoints.Count;
            Assert.True(first.CanSaveCustomPattern, first.Message);

            await ((AsyncCommand)first.SaveCustomPatternCommand).ExecuteAsync();

            var card = Assert.Single(first.CustomPatterns);
            Assert.Equal(Path.GetFileName(path), card.Name);

            // The source file is gone; only the stored DXF text can drive planning from here on.
            File.Delete(path);

            var second = CreateOperator(coordinator, store, TestLimits.PlanningBaselineStore());
            WithFixedX(second);
            var restored = Assert.Single(second.CustomPatterns);
            second.SelectCustomPatternCommand.Execute(restored);
            Assert.Equal("自定义图案", second.PatternSource);
            Assert.Equal(Path.GetFileName(path), second.DrawingName);
            Assert.Equal(importedPoints, second.PreviewPoints.Count);

            // 容差减半后，粗分轮的细分必须从保存的文本重新计算：只有文本逐字节往返才成立。
            second.SegmentTolerance = "0.10";
            second.Width = "400";
            second.Height = "400";
            second.CenterX = "0";
            await ((AsyncCommand)second.PrecheckCommand).ExecuteAsync();

            Assert.True(second.CanStart, string.Join(" ", second.Failures));
            Assert.True(second.PreviewPoints.Count > importedPoints);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task Selecting_a_saved_pattern_keeps_the_current_recipe()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var store = CreateEmptyLibrary();
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        try
        {
            await File.WriteAllTextAsync(path, "0\nSECTION\n2\nENTITIES\n0\nLINE\n10\n0\n20\n0\n11\n50\n21\n25\n0\nENDSEC\n0\nEOF\n");
            var viewModel = CreateOperator(coordinator, store);
            await viewModel.ImportCadAsync(path);
            await ((AsyncCommand)viewModel.SaveCustomPatternCommand).ExecuteAsync();

            // 选择自定义图案不改配方：本版本只有「演示」一种，仍须保持当前使用配方不变。
            viewModel.SelectCustomPatternCommand.Execute(Assert.Single(viewModel.CustomPatterns));

            Assert.Equal("演示", viewModel.SelectedRecipeName);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task Saving_the_same_import_twice_adds_one_entry()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var store = CreateEmptyLibrary();
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        try
        {
            await File.WriteAllTextAsync(path, "0\nSECTION\n2\nENTITIES\n0\nLINE\n10\n0\n20\n0\n11\n50\n21\n25\n0\nENDSEC\n0\nEOF\n");
            var viewModel = CreateOperator(coordinator, store);
            await viewModel.ImportCadAsync(path);

            await ((AsyncCommand)viewModel.SaveCustomPatternCommand).ExecuteAsync();
            Assert.Single(viewModel.CustomPatterns);
            // 重复内容不再自动提示：按钮保持可按，按下保存后才出现解释。
            Assert.True(viewModel.CanSaveCustomPattern);
            Assert.Null(viewModel.CustomPatternSaveBlocker);

            // The same content is already stored, so pressing save explains instead of duplicating.
            await ((AsyncCommand)viewModel.SaveCustomPatternCommand).ExecuteAsync();

            Assert.Single(viewModel.CustomPatterns);
            Assert.Contains(Path.GetFileName(path), viewModel.CustomPatternSaveBlocker);
            Assert.Contains("内容相同", viewModel.CustomPatternSaveBlocker);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task Selecting_a_saved_pattern_reports_its_origin_instead_of_a_duplicate()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        using var stream = new MemoryStream();
        const string savedDxf = "0\nSECTION\n2\nENTITIES\n0\nLINE\n10\n0\n20\n0\n11\n50\n21\n25\n0\nENDSEC\n0\nEOF\n";
        var store = CreateLibrary(JsonSerializer.Serialize(new CustomPatternLibrary(CustomPatternLibrary.CurrentSchemaVersion,
        [
            new SavedPattern("saved-1", "saved-cat.dxf", savedDxf, [new SavedContour([0, 0, 50, 25])], [], 0.05, 10_000, DateTimeOffset.UtcNow)
        ])));
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        try
        {
            await File.WriteAllTextAsync(path, "0\nSECTION\n2\nENTITIES\n0\nCIRCLE\n10\n0\n20\n0\n40\n10\n0\nENDSEC\n0\nEOF\n");
            var viewModel = CreateOperator(coordinator, store);
            await viewModel.ImportCadAsync(path);
            Assert.True(viewModel.CanSaveCustomPattern, viewModel.Message);
            Assert.Contains(Path.GetFileName(path), viewModel.ImportStatus);

            viewModel.SelectCustomPatternCommand.Execute(Assert.Single(viewModel.CustomPatterns));

            // Saving a library entry back into the library is pointless, but that is not the operator picking a
            // file that duplicates one: the explanation is withheld until the operator presses save.
            Assert.True(viewModel.CanSaveCustomPattern);
            Assert.Null(viewModel.CustomPatternSaveBlocker);
            await ((AsyncCommand)viewModel.SaveCustomPatternCommand).ExecuteAsync();
            Assert.Single(viewModel.CustomPatterns);
            Assert.Contains("图案库", viewModel.CustomPatternSaveBlocker);
            Assert.Contains("无需重复保存", viewModel.CustomPatternSaveBlocker);
            // The status line describes what is loaded now rather than leaving the previous import on screen.
            Assert.Contains("saved-cat.dxf", viewModel.ImportStatus);
            Assert.DoesNotContain(Path.GetFileName(path), viewModel.ImportStatus);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task Preview_data_stays_readable_from_a_thread_that_did_not_build_it()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var store = CreateEmptyLibrary();
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        try
        {
            await File.WriteAllTextAsync(path, "0\nSECTION\n2\nENTITIES\n0\nLINE\n10\n0\n20\n0\n11\n50\n21\n25\n0\nENDSEC\n0\nEOF\n");
            var viewModel = CreateOperator(coordinator, store);

            // Importing outside any synchronization context resumes the continuation on a pool thread, so the
            // preview geometry is built there. The UI thread and the tests still have to be able to read it.
            await Task.Run(() => viewModel.ImportCadAsync(path));

            Exception? observed = null;
            var reader = new Thread(() =>
            {
                try
                {
                    Assert.Equal(2, viewModel.PreviewPoints.Count);
                    Assert.NotNull(viewModel.PreviewGeometry);
                }
                catch (Exception error) { observed = error; }
            });
            reader.Start();
            reader.Join();

            Assert.Null(observed);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task Deleting_a_saved_pattern_persists_and_clears_the_current_artwork()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var store = CreateEmptyLibrary();
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        try
        {
            await File.WriteAllTextAsync(path, "0\nSECTION\n2\nENTITIES\n0\nLINE\n10\n0\n20\n0\n11\n50\n21\n25\n0\nENDSEC\n0\nEOF\n");
            var viewModel = CreateOperator(coordinator, store);
            await viewModel.ImportCadAsync(path);
            await ((AsyncCommand)viewModel.SaveCustomPatternCommand).ExecuteAsync();
            viewModel.SelectCustomPatternCommand.Execute(Assert.Single(viewModel.CustomPatterns));
            Assert.Equal(Path.GetFileName(path), viewModel.DrawingName);

            await ((AsyncCommand)viewModel.DeleteCustomPatternCommand).ExecuteAsync();

            Assert.Empty(viewModel.CustomPatterns);
            Assert.Null(viewModel.SelectedCustomPattern);
            Assert.Equal("尚未导入", viewModel.DrawingName);
            Assert.Empty(CreateOperator(coordinator, store).CustomPatterns);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task Pattern_library_problems_are_reported_without_disabling_the_operator_page()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());

        var unconfigured = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null)).Operator;
        Assert.Empty(unconfigured.CustomPatterns);
        Assert.False(unconfigured.CanSaveCustomPattern);
        Assert.Contains("未配置图案库", unconfigured.CustomPatternLibraryStatus);

        foreach (var contents in new[] { "{ not json", "{\"SchemaVersion\":99,\"Patterns\":[]}" })
        {
            var viewModel = CreateOperator(coordinator, CreateLibrary(contents));
            Assert.Empty(viewModel.CustomPatterns);
            Assert.Contains("图案库读取失败", viewModel.CustomPatternLibraryStatus);
            Assert.True(viewModel.ImportStatus.Length > 0);
        }
    }

    [Fact]
    public async Task Operator_import_hint_offers_both_cad_formats()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());

        var viewModel = CreateOperator(coordinator, CreateLibrary(JsonSerializer.Serialize(CustomPatternLibrary.Empty)));

        // Both formats import through the same path, so the hint must not still tell the operator that DWG
        // needs an approved adapter.
        Assert.Contains("DXF", viewModel.ImportStatus);
        Assert.Contains("DWG", viewModel.ImportStatus);
        Assert.DoesNotContain("适配器", viewModel.ImportStatus);
    }

    [Fact]
    public async Task Batch_playlist_edits_persist_and_reload()
    {
        var path = Path.Combine(Path.GetTempPath(), $"batch-playlist-{Guid.NewGuid():N}.json");
        var store = new BatchPlaylistStore(path, new InMemoryTextFileStore(path, JsonSerializer.Serialize(BatchPlaylist.Default)));
        var coordinator = new JobCoordinator(new FlakyMotionController(), new PreflightService());
        var first = CreateOperatorWithBatch(coordinator, store);
        Assert.Empty(first.BatchPlaylistCards);
        Assert.False(first.CanStartBatch);

        first.SelectPatternCommand.Execute(first.Patterns[0]);
        first.AddCurrentArtworkToBatchCommand.Execute(null);
        first.SelectPatternCommand.Execute(first.Patterns[3]);
        first.AddCurrentArtworkToBatchCommand.Execute(null);

        Assert.Equal(2, first.BatchPlaylistCards.Count);
        Assert.Equal(1, first.BatchPlaylistCards[0].Position);
        Assert.Equal("内置图案", first.BatchPlaylistCards[0].Kind);
        // A non-empty list is startable again: the batch precheck now runs inside 开始批量演示.
        Assert.True(first.CanStartBatch);
        Assert.Contains("自动预检", first.BatchPrecheckMessage);

        first.BatchLoop = true;
        first.BatchDwellSeconds = "9";
        first.SelectedBatchItem = first.BatchPlaylistCards[1];
        first.MoveBatchItemUpCommand.Execute(null);
        Assert.Equal(first.Patterns[3].Name, first.BatchPlaylistCards[0].Name);

        var second = CreateOperatorWithBatch(coordinator, store);
        Assert.Equal(2, second.BatchPlaylistCards.Count);
        Assert.Equal(first.Patterns[3].Name, second.BatchPlaylistCards[0].Name);
        Assert.True(second.BatchLoop);
        Assert.Equal("9", second.BatchDwellSeconds);

        second.SelectedBatchItem = second.BatchPlaylistCards[0];
        second.RemoveBatchItemCommand.Execute(null);
        Assert.Single(second.BatchPlaylistCards);
        second.ClearBatchCommand.Execute(null);
        Assert.Empty(second.BatchPlaylistCards);
        Assert.False(second.CanStartBatch);

        Assert.Empty(CreateOperatorWithBatch(coordinator, store).BatchPlaylistCards);
    }

    [Fact]
    public async Task Batch_dwell_rejects_values_outside_the_supported_range()
    {
        var path = Path.Combine(Path.GetTempPath(), $"batch-playlist-{Guid.NewGuid():N}.json");
        var store = new BatchPlaylistStore(path, new InMemoryTextFileStore(path, JsonSerializer.Serialize(BatchPlaylist.Default)));
        var coordinator = new JobCoordinator(new FlakyMotionController(), new PreflightService());
        var viewModel = CreateOperatorWithBatch(coordinator, store);
        viewModel.SelectPatternCommand.Execute(viewModel.Patterns[0]);
        viewModel.AddCurrentArtworkToBatchCommand.Execute(null);

        foreach (var invalid in new[] { "abc", "-1", "3601", "" })
        {
            viewModel.BatchDwellSeconds = invalid;
            Assert.Contains("0 到 3600 秒", viewModel.BatchPlaylistStatus);
        }

        viewModel.BatchDwellSeconds = "0";
        Assert.DoesNotContain("0 到 3600 秒", viewModel.BatchPlaylistStatus);
    }

    [Fact]
    public void Paper_setup_starts_on_the_shipped_values_and_remembers_the_edits()
    {
        var store = CreatePaperSetupStore();
        var coordinator = new JobCoordinator(new FlakyMotionController(), new PreflightService());
        var first = CreateOperatorWithPaper(coordinator, store);
        Assert.Equal("1000.00", first.PaperDistance);
        Assert.Equal("180.00", first.Width);
        Assert.Equal("230.00", first.Height);
        Assert.Equal("75.00", first.CenterX);
        Assert.Equal("-100.00", first.VerticalOffset);
        // 随包默认：往返开启，范围 60～90 mm，每张图 1 次往返（手动次数），目标周期 20 秒。
        Assert.True(first.XReciprocationEnabled);
        Assert.Equal("60.00", first.XMinPosition);
        Assert.Equal("90.00", first.XMaxPosition);
        Assert.Equal("1", first.XRoundTrips);
        Assert.Equal("20", first.XRoundTripTargetPeriod);
        Assert.True(first.IsXReciprocationInputEnabled);

        first.PaperDistance = "1200";
        first.Width = "400";
        first.Height = "300";
        first.CenterX = "0";
        first.VerticalOffset = "-5.5";
        first.XReciprocationEnabled = false;
        first.XMinPosition = "40";
        first.XMaxPosition = "90";
        first.XRoundTrips = "3";

        var second = CreateOperatorWithPaper(coordinator, store);
        Assert.Equal("1200", second.PaperDistance);
        Assert.Equal("400", second.Width);
        Assert.Equal("300", second.Height);
        Assert.Equal("0", second.CenterX);
        Assert.Equal("-5.5", second.VerticalOffset);
        // 往返关闭时参数值保留（只是禁用输入），下次开启时恢复这些数值。
        Assert.False(second.XReciprocationEnabled);
        Assert.False(second.IsXReciprocationInputEnabled);
        Assert.Equal("40", second.XMinPosition);
        Assert.Equal("90", second.XMaxPosition);
        Assert.Equal("3", second.XRoundTrips);
    }

    [Fact]
    public void Paper_entry_that_cannot_be_used_keeps_the_stored_default()
    {
        var store = CreatePaperSetupStore();
        var coordinator = new JobCoordinator(new FlakyMotionController(), new PreflightService());
        var first = CreateOperatorWithPaper(coordinator, store);
        first.PaperDistance = "1200";
        first.Width = "400";

        // Half-typed and invalid entry must not become the next start's default: the last usable setup stays.
        // Xc 是否在本机行程内属于预检的机器验证，不再由保存层按 ±75 拒绝，因此 Xc=80 会被记住。
        first.Width = "";
        first.Width = "1,2";
        first.Width = "400"; // 恢复有效值后才能继续保存。
        first.CenterX = "80";
        first.XMaxPosition = "40"; // 范围倒置（最小 60 > 最大 40）：不覆盖最后一次有效保存值。
        first.XRoundTrips = "12";

        var second = CreateOperatorWithPaper(coordinator, store);
        Assert.Equal("400", second.Width);
        Assert.Equal("80", second.CenterX);
        Assert.Equal("90.00", second.XMaxPosition);
        Assert.Equal("1", second.XRoundTrips);
    }

    [Fact]
    public void A_damaged_paper_file_falls_back_to_the_shipped_values_and_tells_the_operator()
    {
        var path = Path.Combine(Path.GetTempPath(), $"paper-setup-{Guid.NewGuid():N}.json");
        var store = new PaperSetupStore(path, new InMemoryTextFileStore(path, "{ not json"));
        var coordinator = new JobCoordinator(new FlakyMotionController(), new PreflightService());

        var viewModel = CreateOperatorWithPaper(coordinator, store);

        Assert.Equal("180.00", viewModel.Width);
        Assert.Contains("纸面参数读取失败", viewModel.Message);
    }

    [Fact]
    public async Task Shipped_default_plans_the_reciprocated_range_on_the_new_travel_and_the_legacy_travel_blocks_it()
    {
        // 新随包机器：X 软限位 0～150（裕量后 2～148）、Xc=75、绘图范围 60～90、往返开启。
        // 结构模型按指定 X 求逆解，默认设置应当通过预检，且计划确实把绘制 X 分配到 60～90。
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var kinematics = new CalibratedKinematicsModel(
            new KinematicCalibration("SET_AFTER_P0_CALIBRATION", SchemaVersion: 2, LaserOffsetZ: 55),
            TestLimits.Wide);
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, kinematics));

        await ((AsyncCommand)viewModel.Operator.PrecheckCommand).ExecuteAsync();

        Assert.True(viewModel.Operator.CanStart, string.Join(" ", viewModel.Operator.Failures));
        Assert.NotNull(viewModel.Operator.ActualTrajectoryPointCount);

        // 旧控制器仍读回 ±75 时：同一默认设置被明确阻断，提示给出实际限位，且不裁剪绘图范围。
        var legacy = await PlanOnLegacyTravelAsync(kinematics);
        Assert.False(legacy.CanStart);
        Assert.Contains("超出软限位", string.Join(" ", legacy.Failures));
        Assert.Contains("73.00", string.Join(" ", legacy.Failures));
    }

    [Fact]
    public async Task Precheck_summary_reports_the_planned_x_range_round_trips_and_duration()
    {
        // 新安装默认手动次数模式（现场 2026-09-30 设定）：预检摘要给出手动次数与时长区分；
        // 切换到自动后给出自动确定的次数与选择原因；关闭往返时明确说明 X 固定为 Xc。
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var kinematics = new CalibratedKinematicsModel(
            new KinematicCalibration("SET_AFTER_P0_CALIBRATION", SchemaVersion: 2, LaserOffsetZ: 55),
            TestLimits.Wide);
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, kinematics));
        viewModel.Operator.SelectPatternCommand.Execute(viewModel.Operator.Patterns[0]);

        viewModel.CurrentRole = UserRoles.Engineer;
        viewModel.Engineer.PrioritizeDrawingSpeed = false;
        viewModel.Engineer.LocalDynamicSlowdown = false;
        await ((AsyncCommand)viewModel.Operator.PrecheckCommand).ExecuteAsync();

        Assert.True(viewModel.Operator.CanStart, string.Join(" ", viewModel.Operator.Failures));
        Assert.False(viewModel.Operator.IsXRoundTripAuto, "新安装默认手动次数模式");
        Assert.Contains("X 将在 60.00–90.00 mm 往返 1 次", viewModel.Operator.Message);
        Assert.Contains("有效绘图预计", viewModel.Operator.Message);
        Assert.Contains("绘图及开关光等待预计", viewModel.Operator.Message);

        viewModel.Operator.XRoundTripModeIndex = 0; // 自动
        viewModel.CurrentRole = UserRoles.Engineer;
        viewModel.Engineer.PrioritizeDrawingSpeed = false;
        viewModel.Engineer.LocalDynamicSlowdown = false;
        await ((AsyncCommand)viewModel.Operator.PrecheckCommand).ExecuteAsync();

        Assert.True(viewModel.Operator.CanStart, string.Join(" ", viewModel.Operator.Failures));
        Assert.True(viewModel.Operator.IsXRoundTripAuto);
        Assert.Contains("本图自动往返", viewModel.Operator.Message);

        viewModel.Operator.XReciprocationEnabled = false;
        viewModel.CurrentRole = UserRoles.Engineer;
        viewModel.Engineer.PrioritizeDrawingSpeed = false;
        viewModel.Engineer.LocalDynamicSlowdown = false;
        await ((AsyncCommand)viewModel.Operator.PrecheckCommand).ExecuteAsync();

        Assert.True(viewModel.Operator.CanStart, string.Join(" ", viewModel.Operator.Failures));
        Assert.Contains("X 固定为 Xc", viewModel.Operator.Message);
    }

    /// <summary>用仍返回 ±75 的控制器对同一默认设置做预检（软件默认值不得覆盖控制器读回）。</summary>
    private async Task<OperatorViewModel> PlanOnLegacyTravelAsync(IKinematicsModel kinematics)
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, kinematics));
        viewModel.CurrentRole = UserRoles.Engineer;
        viewModel.Engineer.PrioritizeDrawingSpeed = false;
        viewModel.Engineer.LocalDynamicSlowdown = false;
        await ((AsyncCommand)viewModel.Operator.PrecheckCommand).ExecuteAsync();
        return viewModel.Operator;
    }

    [Fact]
    public async Task Auto_count_mode_precheck_reports_the_selected_count_without_manual_input()
    {
        // 自动次数模式：预检确定整张图的往返次数并在摘要中给出，不要求操作员输入次数。
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var kinematics = new CalibratedKinematicsModel(
            new KinematicCalibration("SET_AFTER_P0_CALIBRATION", SchemaVersion: 2, LaserOffsetZ: 55),
            TestLimits.Wide);
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, kinematics));
        viewModel.Operator.XRoundTripModeIndex = 0; // 自动
        viewModel.Operator.SelectPatternCommand.Execute(viewModel.Operator.Patterns[0]);

        viewModel.CurrentRole = UserRoles.Engineer;
        viewModel.Engineer.PrioritizeDrawingSpeed = false;
        viewModel.Engineer.LocalDynamicSlowdown = false;
        await ((AsyncCommand)viewModel.Operator.PrecheckCommand).ExecuteAsync();

        Assert.True(viewModel.Operator.CanStart, string.Join(" ", viewModel.Operator.Failures));
        Assert.Contains("本图自动往返", viewModel.Operator.Message);
        Assert.Contains("有效绘图预计", viewModel.Operator.Message);
        Assert.InRange(viewModel.Operator.ActualTrajectoryPointCount ?? 0, 1, int.MaxValue);
    }

    [Fact]
    public async Task Auto_mode_target_period_is_settable_and_drives_the_selected_count()
    {
        // 目标周期是可设置项：尖角保真按实际下发的配方加速度估时，本图按当前随包配方有效绘图约 6 秒，
        // 周期 3 秒时选定 2 次；越界值阻断预检。
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var kinematics = new CalibratedKinematicsModel(
            new KinematicCalibration("SET_AFTER_P0_CALIBRATION", SchemaVersion: 2, LaserOffsetZ: 55),
            TestLimits.Wide);
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, kinematics));
        viewModel.Operator.XRoundTripModeIndex = 0;
        viewModel.Operator.XRoundTripTargetPeriod = "3";
        viewModel.Operator.SelectPatternCommand.Execute(viewModel.Operator.Patterns[0]);

        viewModel.CurrentRole = UserRoles.Engineer;
        viewModel.Engineer.PrioritizeDrawingSpeed = false;
        viewModel.Engineer.LocalDynamicSlowdown = false;
        await ((AsyncCommand)viewModel.Operator.PrecheckCommand).ExecuteAsync();

        Assert.True(viewModel.Operator.CanStart, string.Join(" ", viewModel.Operator.Failures));
        Assert.Contains("本图自动往返 2 次", viewModel.Operator.Message);
        Assert.Contains("目标周期 3 秒", viewModel.Operator.Message);

        // 周期越短次数越多：同一张图把目标周期缩到 1 秒，自动次数必须增加。
        viewModel.Operator.XRoundTripTargetPeriod = "1";
        viewModel.CurrentRole = UserRoles.Engineer;
        viewModel.Engineer.PrioritizeDrawingSpeed = false;
        viewModel.Engineer.LocalDynamicSlowdown = false;
        await ((AsyncCommand)viewModel.Operator.PrecheckCommand).ExecuteAsync();

        Assert.True(viewModel.Operator.CanStart, string.Join(" ", viewModel.Operator.Failures));
        Assert.DoesNotContain("本图自动往返 2 次", viewModel.Operator.Message);
        Assert.Contains("目标周期 1 秒", viewModel.Operator.Message);

        viewModel.Operator.XRoundTripTargetPeriod = "0";
        viewModel.CurrentRole = UserRoles.Engineer;
        viewModel.Engineer.PrioritizeDrawingSpeed = false;
        viewModel.Engineer.LocalDynamicSlowdown = false;
        await ((AsyncCommand)viewModel.Operator.PrecheckCommand).ExecuteAsync();

        Assert.False(viewModel.Operator.CanStart);
        Assert.Contains("目标周期", viewModel.Operator.Message);
    }

    [Fact]
    public async Task Switching_count_modes_keeps_the_manual_value_and_invalidates_the_precheck()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var kinematics = new CalibratedKinematicsModel(
            new KinematicCalibration("SET_AFTER_P0_CALIBRATION", SchemaVersion: 2, LaserOffsetZ: 55),
            TestLimits.Wide);
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, kinematics));
        viewModel.Operator.XRoundTrips = "3";
        viewModel.Operator.XRoundTripModeIndex = 0; // 切到自动

        Assert.True(viewModel.Operator.IsXRoundTripAuto);
        Assert.False(viewModel.Operator.IsXRoundTripsInputEnabled);
        // 切换模式不覆盖手动次数。
        Assert.Equal("3", viewModel.Operator.XRoundTrips);
        Assert.False(viewModel.Operator.HasPrechecked);

        viewModel.Operator.XRoundTripModeIndex = 1; // 切回手动：数值仍在
        Assert.False(viewModel.Operator.IsXRoundTripAuto);
        Assert.True(viewModel.Operator.IsXRoundTripsInputEnabled);
        Assert.Equal("3", viewModel.Operator.XRoundTrips);
    }

    [Fact]
    public async Task Reciprocation_input_availability_follows_the_toggle_in_both_modes()
    {
        // 输入可用性随往返开关（而不仅是模式切换）刷新：关闭后手动次数与目标周期都禁用，
        // 重新开启后按当前模式恢复，通知不得遗漏。
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator,
                new CalibratedKinematicsModel(
                    new KinematicCalibration("SET_AFTER_P0_CALIBRATION", SchemaVersion: 2, LaserOffsetZ: 55),
                    TestLimits.Wide)));
        var oper = viewModel.Operator;
        oper.XRoundTripModeIndex = 1; // 手动
        var raised = new List<string>();
        oper.PropertyChanged += (_, changed) => raised.Add(changed.PropertyName ?? "");

        oper.XReciprocationEnabled = false;

        Assert.False(oper.IsXReciprocationInputEnabled);
        Assert.False(oper.IsXRoundTripsInputEnabled);
        Assert.False(oper.IsXRoundTripTargetPeriodInputEnabled);
        Assert.Contains(nameof(OperatorViewModel.IsXRoundTripsInputEnabled), raised);
        Assert.Contains(nameof(OperatorViewModel.IsXRoundTripTargetPeriodInputEnabled), raised);

        raised.Clear();
        oper.XReciprocationEnabled = true;

        // 手动模式：手动次数恢复可编辑，目标周期保持休眠。
        Assert.True(oper.IsXRoundTripsInputEnabled);
        Assert.False(oper.IsXRoundTripTargetPeriodInputEnabled);
        Assert.Contains(nameof(OperatorViewModel.IsXRoundTripsInputEnabled), raised);
        Assert.Contains(nameof(OperatorViewModel.IsXRoundTripTargetPeriodInputEnabled), raised);
    }

    [Fact]
    public async Task Batch_run_disables_and_reenables_the_reciprocation_inputs()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var kinematics = new CalibratedKinematicsModel(
            new KinematicCalibration("SET_AFTER_P0_CALIBRATION", SchemaVersion: 2, LaserOffsetZ: 55),
            TestLimits.Wide);
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, kinematics));
        viewModel.Operator.CenterX = "55"; // 落在旧控制器的 ±75 行程内，且必须位于下面的往返范围（40～70）内。
        var oper = viewModel.Operator;
        oper.XMinPosition = "40"; // 往返范围落在旧控制器的 ±75 行程内。
        oper.XMaxPosition = "70";
        oper.SelectPatternCommand.Execute(oper.Patterns[0]);
        oper.AddCurrentArtworkToBatchCommand.Execute(null);

        var drawing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.Operator.PropertyChanged += (_, changed) =>
        {
            if (changed.PropertyName == nameof(OperatorViewModel.BatchProgressText) &&
                oper.BatchProgressText.StartsWith("正在绘制")) drawing.TrySetResult();
        };
        var running = ((AsyncCommand)oper.StartBatchCommand).ExecuteAsync();
        await drawing.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(oper.IsBatchRunning);
        // 批量占用设备：往返范围、手动次数与目标周期一并禁用。
        Assert.False(oper.IsXReciprocationInputEnabled);
        Assert.False(oper.IsXRoundTripsInputEnabled);
        Assert.False(oper.IsXRoundTripTargetPeriodInputEnabled);

        await ((AsyncCommand)oper.StopBatchCommand).ExecuteAsync();
        await running;

        Assert.False(oper.IsBatchRunning);
        // 新装默认手动次数模式：批量结束后手动次数恢复可编辑，目标周期在手动模式下保持休眠禁用。
        Assert.True(oper.IsXReciprocationInputEnabled);
        Assert.False(oper.IsXRoundTripTargetPeriodInputEnabled);
        Assert.True(oper.IsXRoundTripsInputEnabled);
    }

    [Fact]
    public async Task Disabled_reciprocation_ignores_stale_inputs_until_reenabled()
    {
        // 关闭往返后执行既有固定 X 行为：停用的参数（含非法周期）不阻断预检；重新开启后按现值校验。
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var kinematics = new CalibratedKinematicsModel(
            new KinematicCalibration("SET_AFTER_P0_CALIBRATION", SchemaVersion: 2, LaserOffsetZ: 55),
            TestLimits.Wide);
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, kinematics),
            recipeConfigurationStore: TestLimits.PlanningBaselineStore());
        var oper = viewModel.Operator;
        oper.XRoundTripModeIndex = 0; // 自动
        oper.XRoundTripTargetPeriod = "0";
        oper.SelectPatternCommand.Execute(oper.Patterns[0]);

        oper.XReciprocationEnabled = false;
        await ((AsyncCommand)oper.PrecheckCommand).ExecuteAsync();

        Assert.True(oper.CanStart, oper.Message);
        Assert.Contains("X 固定为 Xc", oper.Message);

        oper.XReciprocationEnabled = true;
        await ((AsyncCommand)oper.PrecheckCommand).ExecuteAsync();

        Assert.False(oper.CanStart);
        Assert.Contains("目标周期", oper.Message);
    }

    [Fact]
    public async Task Batch_progress_marks_the_playing_playlist_item_and_swaps_the_preview()
    {
        // 批量演示播到哪张，播放清单就选中哪张、中部图纸显示随之切换；批次结束后回到编辑状态。
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var viewModel = WithFixedX(CreateOperatorWithBatch(coordinator, CreateBatchLibrary(), TestLimits.PlanningBaselineStore()));
        viewModel.CenterX = "0"; // Match the simulator's centered X travel.
        var star = viewModel.Patterns[0];
        var snowflake = viewModel.Patterns[2];
        viewModel.SelectPatternCommand.Execute(star);
        viewModel.AddCurrentArtworkToBatchCommand.Execute(null);
        viewModel.SelectPatternCommand.Execute(snowflake);
        viewModel.AddCurrentArtworkToBatchCommand.Execute(null);

        await using var advances = new JobExecutionRunner(coordinator, TimeSpan.FromMilliseconds(5));
        advances.Start();
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, changed) =>
        {
            if (changed.PropertyName != nameof(OperatorViewModel.BatchProgressText)) return;
            if (viewModel.BatchProgressText.StartsWith($"正在绘制：{star.Name}")) firstStarted.TrySetResult();
            if (viewModel.BatchProgressText.StartsWith($"正在绘制：{snowflake.Name}")) secondStarted.TrySetResult();
        };

        var running = ((AsyncCommand)viewModel.StartBatchCommand).ExecuteAsync();
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (viewModel.SelectedBatchItem?.Position != 1 && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.Equal(1, viewModel.SelectedBatchItem!.Position);
        Assert.Equal(star.Name, viewModel.DrawingName);
        Assert.Equal(star.Points.Count, viewModel.PreviewPoints.Count);

        // 仿真器不会自己完成缓冲块：逐块放行，直到批次推进到第二张。
        await Task.Run(async () =>
        {
            while (!secondStarted.Task.IsCompleted)
            {
                await controller.CompleteCurrentBlockForTestAsync(CancellationToken.None);
                await Task.Delay(10);
            }
        }).WaitAsync(TimeSpan.FromSeconds(10));
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (viewModel.SelectedBatchItem?.Position != 2 && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.Equal(2, viewModel.SelectedBatchItem!.Position);
        Assert.Equal(snowflake.Name, viewModel.DrawingName);
        Assert.Equal(snowflake.Points.Count, viewModel.PreviewPoints.Count);

        await ((AsyncCommand)viewModel.StopBatchCommand).ExecuteAsync();
        await running;

        // 批次结束后中部预览与名称恢复为操作员正在编辑的图案（最后一次选中是雪花）。
        Assert.False(viewModel.IsBatchRunning);
        Assert.Equal(snowflake.Name, viewModel.DrawingName);
        Assert.Equal(snowflake.Points.Count, viewModel.PreviewPoints.Count);
    }

    [Fact]
    public async Task Running_a_batch_disables_the_single_job_controls()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var viewModel = WithFixedX(CreateOperatorWithBatch(coordinator, CreateBatchLibrary(), TestLimits.PlanningBaselineStore()));
        viewModel.CenterX = "0"; // Match the simulator's centered X travel.
        viewModel.SelectPatternCommand.Execute(viewModel.Patterns[0]);
        viewModel.AddCurrentArtworkToBatchCommand.Execute(null);
        var drawing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, changed) =>
        {
            if (changed.PropertyName == nameof(OperatorViewModel.BatchProgressText) &&
                viewModel.BatchProgressText.StartsWith("正在绘制")) drawing.TrySetResult();
        };

        // The simulator never finishes a block on its own, so the batch stays inside the image.
        await ((AsyncCommand)viewModel.PrecheckBatchCommand).ExecuteAsync();
        Assert.True(viewModel.CanStartBatch, viewModel.BatchPrecheckMessage);
        var running = ((AsyncCommand)viewModel.StartBatchCommand).ExecuteAsync();
        await drawing.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(viewModel.IsBatchRunning);
        Assert.False(viewModel.IsManualControlEnabled);

        await ((AsyncCommand)viewModel.StopBatchCommand).ExecuteAsync();
        await running;

        Assert.False(viewModel.IsBatchRunning);
        Assert.True(viewModel.IsManualControlEnabled);
        Assert.Contains("已停止", viewModel.BatchProgressText);
    }

    [Fact]
    public async Task Batch_start_prechecks_automatically_then_plays_and_reprechecks_after_edits()
    {
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var viewModel = WithFixedX(CreateOperatorWithBatch(coordinator, CreateBatchLibrary(), TestLimits.PlanningBaselineStore()));
        viewModel.CenterX = "0"; // Match the simulator's centered X travel.
        viewModel.SelectPatternCommand.Execute(viewModel.Patterns[0]);
        viewModel.AddCurrentArtworkToBatchCommand.Execute(null);

        // 演示按钮不再要求先批量预检：预检并入按钮，首次点击即先预检再播放。
        Assert.True(viewModel.CanStartBatch);
        Assert.False(viewModel.HasBatchPrechecked);

        var drawing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, changed) =>
        {
            if (changed.PropertyName == nameof(OperatorViewModel.BatchProgressText) &&
                viewModel.BatchProgressText.StartsWith("正在绘制")) drawing.TrySetResult();
        };
        var running = ((AsyncCommand)viewModel.StartBatchCommand).ExecuteAsync();
        await drawing.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(viewModel.HasBatchPrechecked);
        Assert.Contains("批量预检通过", viewModel.BatchPrecheckMessage);
        Assert.Contains("实际轨迹点", viewModel.BatchPrecheckMessage);
        Assert.True(viewModel.IsBatchRunning);
        Assert.False(viewModel.IsManualControlEnabled);

        // The simulator never finishes a block on its own, so the batch stays inside the image.
        await ((AsyncCommand)viewModel.StopBatchCommand).ExecuteAsync();
        await running;
        Assert.False(viewModel.IsBatchRunning);

        // Editing a frozen input (paper setup or recipe) makes the result stale again, and the next
        // start re-prechecks automatically instead of asking the operator for a separate precheck.
        viewModel.Width = "700";
        Assert.False(viewModel.HasBatchPrechecked);
        Assert.Contains("自动重新预检", viewModel.BatchPrecheckMessage);

        var drawingAgain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.PropertyChanged += (_, changed) =>
        {
            if (changed.PropertyName == nameof(OperatorViewModel.BatchProgressText) &&
                viewModel.BatchProgressText.StartsWith("正在绘制")) drawingAgain.TrySetResult();
        };
        var runningAgain = ((AsyncCommand)viewModel.StartBatchCommand).ExecuteAsync();
        await drawingAgain.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains("批量预检通过", viewModel.BatchPrecheckMessage);
        Assert.True(viewModel.IsBatchRunning);
        await ((AsyncCommand)viewModel.StopBatchCommand).ExecuteAsync();
        await runningAgain;
    }

    [Fact]
    public async Task Batch_start_does_not_run_when_the_automatic_precheck_fails()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var viewModel = CreateOperatorWithBatch(coordinator, CreateBatchLibrary());
        viewModel.SelectPatternCommand.Execute(viewModel.Patterns[0]);
        viewModel.AddCurrentArtworkToBatchCommand.Execute(null);
        viewModel.Width = "0";   // 纸面无效：规划阶段就会失败

        await ((AsyncCommand)viewModel.StartBatchCommand).ExecuteAsync();

        Assert.True(viewModel.HasBatchPrechecked);
        Assert.StartsWith("批量预检未通过", viewModel.BatchPrecheckMessage);
        Assert.Contains("打印区域", viewModel.BatchPrecheckMessage);
        Assert.False(viewModel.IsBatchRunning);
    }

    [Fact]
    public async Task Device_status_compact_line_is_one_short_line_and_keeps_the_long_wording_as_tooltip()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, new DemoKinematicsModel(TestLimits.Wide)));

        Assert.Equal("未连接真实设备，状态未知", viewModel.Operator.DeviceStatusCompact);

        await coordinator.ConnectAsync(CancellationToken.None);
        await coordinator.RefreshAsync(CancellationToken.None);

        var compact = viewModel.Operator.DeviceStatusCompact;
        Assert.StartsWith("X: ", compact);
        Assert.Contains(" mm", compact);
        Assert.Contains("A: ", compact);
        Assert.Contains("B: ", compact);
        Assert.Contains("回零", compact);
        Assert.Contains("激光", compact);
        Assert.Contains("缓冲", compact);
        Assert.DoesNotContain(" · ", compact);          // 精简版不再用长分隔符与「容量 512」这类补充说明
        Assert.DoesNotContain("容量", compact);
        Assert.DoesNotContain("输出已确认关闭", compact);

        // 长文案（含安全措辞）保留在悬停提示里，供需要确认细节的操作员查看。
        var longForm = viewModel.Operator.DeviceStatusSummary;
        Assert.Contains("输出已确认关闭", longForm);
        Assert.Contains("容量", longForm);
    }

    private static IPaperSetupStore CreatePaperSetupStore()
    {
        var path = Path.Combine(Path.GetTempPath(), $"paper-setup-{Guid.NewGuid():N}.json");
        return new PaperSetupStore(path, new InMemoryTextFileStore(path, JsonSerializer.Serialize(PaperSetupConfiguration.Default)));
    }

    private static OperatorViewModel CreateOperatorWithPaper(JobCoordinator coordinator, IPaperSetupStore paperSetupStore) =>
        new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, new DemoKinematicsModel(TestLimits.Wide)),
            paperSetupStore: paperSetupStore).Operator;

    private static OperatorViewModel CreateOperatorWithBatch(JobCoordinator coordinator, IBatchPlaylistStore batchPlaylistStore,
        IRecipeConfigurationStore? recipeStore = null) =>
        new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, new DemoKinematicsModel(TestLimits.Wide)),
            recipeConfigurationStore: recipeStore,
            batchPlaylistStore: batchPlaylistStore).Operator;

    private static IBatchPlaylistStore CreateBatchLibrary()
    {
        var path = Path.Combine(Path.GetTempPath(), $"batch-playlist-{Guid.NewGuid():N}.json");
        return new BatchPlaylistStore(path, new InMemoryTextFileStore(path, JsonSerializer.Serialize(BatchPlaylist.Default)));
    }

    private static OperatorViewModel CreateOperator(JobCoordinator coordinator, ICustomPatternStore customPatternStore,
        IRecipeConfigurationStore? recipeStore = null) =>
        new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, new DemoKinematicsModel(TestLimits.Wide)),
            recipeConfigurationStore: recipeStore,
            customPatternStore: customPatternStore).Operator;

    /// <summary>A store over an in-memory library file; the absolute path is shared so the store's own
    /// full-path resolution matches what the in-memory file store expects.</summary>
    private static ICustomPatternStore CreateLibrary(string contents)
    {
        var path = Path.Combine(Path.GetTempPath(), $"custom-patterns-{Guid.NewGuid():N}.json");
        return new CustomPatternStore(path, new InMemoryTextFileStore(path, contents));
    }

    private static ICustomPatternStore CreateEmptyLibrary() => CreateLibrary(JsonSerializer.Serialize(CustomPatternLibrary.Empty));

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
        public Task StartJogAsync(EngineeringAxis axis, double distance, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task StopAxisAsync(EngineeringAxis axis, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
