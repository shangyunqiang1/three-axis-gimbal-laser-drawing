using LaserDrawing.App;
using LaserDrawing.Application;
using LaserDrawing.Device;
using LaserDrawing.Device.Simulator;
using LaserDrawing.Domain;
using LaserDrawing.Import;

namespace LaserDrawing.Application.Tests;

public sealed class RoleViewModelTests
{
    [Fact]
    public async Task Role_tabs_are_owned_by_their_independent_view_models()
    {
        await using var controller = new SimulatedMotionController();
        var owner = Create(new JobCoordinator(controller, new PreflightService()), new DemoKinematicsModel(TestLimits.Wide));

        Assert.Equal(8, owner.Engineer.EngineerTabs.Count);
        Assert.Equal("控制器连接", owner.Engineer.EngineerTabs[0]);
        Assert.Contains("轴参数", owner.Engineer.EngineerTabs);
        Assert.DoesNotContain("轴设置", owner.Engineer.EngineerTabs);
        Assert.Equal(4, owner.Maintenance.AdministratorTabs.Count);

        owner.Engineer.SelectEngineerTabCommand.Execute("机构标定");
        owner.Maintenance.SelectAdministratorTabCommand.Execute("配置备份");

        Assert.Equal("机构标定", owner.Engineer.EngineerTab);
        Assert.Equal("配置备份", owner.Maintenance.AdministratorTab);
        Assert.True(owner.Maintenance.IsAdministratorBackupTab);
        Assert.False(owner.Maintenance.IsAdministratorRunRecords);
        Assert.Contains("保存", owner.Engineer.EngineerTabDescription);
        Assert.Equal(9, owner.Engineer.EngineerDetailRows.Count);
        Assert.Equal(4, owner.Maintenance.AdministratorDetailRows.Count);
    }

    [Fact]
    public async Task Read_only_axis_parameters_show_the_limits_used_by_inverse_kinematics_and_their_source()
    {
        await using var controller = new SimulatedMotionController();
        controller.SoftLimits[EngineeringAxis.X] = (61.25, -59.5);
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var configuration = MachineConfigurationSummary.Unconfigured with { XAxis = 4, AAxis = 5, BAxis = 6 };
        var owner = Create(coordinator, new DemoKinematicsModel(TestLimits.Wide), configuration: configuration);

        owner.Engineer.EngineerTab = "轴参数";

        var x = Assert.Single(owner.Engineer.AxisParameterRows, row => row.Axis == "X 轴（4）");
        Assert.Contains("-59.500", x.ControllerReverse);
        Assert.Contains("61.250", x.ControllerForward);
        Assert.Contains("-59.500", x.EffectiveRange);
        Assert.Contains("61.250", x.EffectiveRange);
        Assert.Contains("本次成功", x.ReadStatus);
        Assert.Contains("已用于逆解与预检", owner.Engineer.EngineerConfigurationText);
    }

    [Fact]
    public async Task Recipe_and_paper_changes_refresh_engineering_detail_rows()
    {
        await using var controller = new SimulatedMotionController();
        var owner = Create(new JobCoordinator(controller, new PreflightService()), new DemoKinematicsModel(TestLimits.Wide));
        owner.Engineer.EngineerTab = "机构标定";
        var changes = 0;
        owner.Engineer.PropertyChanged += (_, eventArgs) =>
        {
            if (eventArgs.PropertyName == nameof(EngineerViewModel.EngineerDetailRows)) changes++;
        };

        // 配方数值与纸面参数都会刷新工程详情行；本版本只有「演示」一种配方，改数值即改配方。
        owner.Operator.DrawingSpeed = "95.50";
        owner.Operator.PaperDistance = "1200";

        Assert.True(changes >= 2);
        Assert.Contains(owner.Engineer.EngineerDetailRows, row => row.Label == "纸面" && row.Value.Contains("Dp 1200 mm"));
        Assert.Equal("演示", owner.Operator.SelectedRecipeName);
    }

    [Fact]
    public async Task History_refresh_failure_does_not_overwrite_a_confirmed_software_stop_message()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var history = new RefreshFailingHistoryStore();
        var owner = Create(coordinator, new DemoKinematicsModel(TestLimits.Wide), new MaintenanceService(history));

        await ((AsyncCommand)owner.Operator.StopCommand).ExecuteAsync();

        Assert.Equal("已确认停止：三轴静止，激光已关闭，缓冲空（占用 0 · 剩余容量 512）。剩余轨迹已丢弃，当前位置保留、未回待机点；重新启动需重新预检。", owner.Operator.Message);
        Assert.True(history.RecordAttempted);
    }

    [Fact]
    public async Task Stop_demo_button_is_only_available_while_a_single_demo_runs()
    {
        // 用可停留的控制器替身：模拟器会在一次调用内跑完整个作业，看不到运行中的按钮状态。
        var controller = new FlakyMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var owner = Create(coordinator, new DemoKinematicsModel(TestLimits.Wide), recipeStore: TestLimits.PlanningBaselineStore());
        owner.Operator.XReciprocationEnabled = false; // 与既有单张演示测试一致：锁定固定 X 的规划路径。

        // 空闲时按钮禁用并说明原因，操作员不会为没有执行的作业触发一次“已确认停止”。
        Assert.False(owner.Operator.CanStopDemo);
        Assert.Equal("当前没有正在执行的演示。", owner.Operator.StopDemoBlocker);

        await ((AsyncCommand)owner.Operator.StartCommand).ExecuteAsync();

        Assert.Equal(JobState.Running, coordinator.State);
        Assert.True(owner.Operator.CanStopDemo);
        Assert.Empty(owner.Operator.StopDemoBlocker);

        await ((AsyncCommand)owner.Operator.StopCommand).ExecuteAsync();

        Assert.Equal(JobState.Ready, coordinator.State);
        Assert.Contains("已确认停止", owner.Operator.Message);
        Assert.False(owner.Operator.CanStopDemo);
        Assert.Equal("当前没有正在执行的演示。", owner.Operator.StopDemoBlocker);
    }

    [Fact]
    public async Task Engineering_commands_stay_behind_the_coordinator_and_never_drive_the_simulator()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var owner = Create(coordinator, new DemoKinematicsModel(TestLimits.Wide));
        owner.CurrentRole = "设备工程师";

        await ((AsyncCommand)owner.Engineer.HomeAxisCommand).ExecuteAsync("X");

        Assert.Contains("模拟控制器不支持工程动作", owner.Operator.Message);
        Assert.Equal(JobState.Ready, coordinator.State);
    }

    [Fact]
    public void Run_record_display_uses_readable_event_and_explicit_local_time()
    {
        var occurredAt = new DateTimeOffset(2026, 9, 15, 14, 33, 5, TimeSpan.Zero);
        var display = new RunRecordDisplay(new RunRecord("record-id", occurredAt, "RoleLogin", "未连接", "维护管理员已登录。"));

        Assert.Equal("角色登录", display.EventLabel);
        Assert.Equal($"本地时间 {occurredAt.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}", display.LocalTimeText);
        Assert.Contains("角色登录", display.ToString());
        Assert.DoesNotContain("record-id", display.ToString());
    }

    [Fact]
    public async Task Manual_laser_open_is_available_to_connected_engineer()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var configuration = new MachineConfigurationSummary(
            "ECI3428", "configured", 0, 1, 2, 0, true, 512, 1, true);
        var owner = Create(coordinator, new DemoKinematicsModel(TestLimits.Wide), configuration: configuration);
        owner.CurrentRole = "设备工程师";
        owner.Engineer.EngineerTab = "激光控制";

        Assert.True(owner.Engineer.CanTurnManualLaserOn);
        owner.CurrentRole = "演示操作员";
        Assert.False(owner.Engineer.CanTurnManualLaserOn);
    }

    private static MainWindowViewModel Create(
        JobCoordinator coordinator,
        IKinematicsModel? kinematics = null,
        MaintenanceService? maintenance = null,
        MachineConfigurationSummary? configuration = null,
        IRecipeConfigurationStore? recipeStore = null) =>
        new(
            coordinator,
            new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, kinematics),
            maintenance,
            configuration,
            recipeConfigurationStore: recipeStore);

    private sealed class RefreshFailingHistoryStore : IRunHistoryStore
    {
        public bool RecordAttempted { get; private set; }

        public Task RecordAsync(RunRecord record, CancellationToken cancellationToken)
        {
            RecordAttempted = true;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<RunRecord>> GetRecentAsync(int take, CancellationToken cancellationToken) =>
            Task.FromException<IReadOnlyList<RunRecord>>(new InvalidOperationException("history refresh unavailable"));

        public Task<string> CreateBackupAsync(string backupDirectory, CancellationToken cancellationToken) =>
            Task.FromException<string>(new NotSupportedException());
    }
}
