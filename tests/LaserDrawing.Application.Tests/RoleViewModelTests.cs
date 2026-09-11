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
        var owner = Create(new JobCoordinator(controller, new PreflightService()), new DemoKinematicsModel(SoftLimits.Default));

        Assert.Equal(8, owner.Engineer.EngineerTabs.Count);
        Assert.Equal(4, owner.Maintenance.AdministratorTabs.Count);

        owner.Engineer.SelectEngineerTabCommand.Execute("机构标定");
        owner.Maintenance.SelectAdministratorTabCommand.Execute("配置备份");

        Assert.Equal("机构标定", owner.Engineer.EngineerTab);
        Assert.Equal("配置备份", owner.Maintenance.AdministratorTab);
        Assert.Contains("P0", owner.Engineer.EngineerTabDescription);
        Assert.Equal(10, owner.Engineer.EngineerDetailRows.Count);
        Assert.Equal(4, owner.Maintenance.AdministratorDetailRows.Count);
    }

    [Fact]
    public async Task Recipe_and_paper_changes_refresh_engineering_detail_rows()
    {
        await using var controller = new SimulatedMotionController();
        var owner = Create(new JobCoordinator(controller, new PreflightService()), new DemoKinematicsModel(SoftLimits.Default));
        owner.Engineer.EngineerTab = "机构标定";
        var changes = 0;
        owner.Engineer.PropertyChanged += (_, eventArgs) =>
        {
            if (eventArgs.PropertyName == nameof(EngineerViewModel.EngineerDetailRows)) changes++;
        };

        owner.Operator.SelectRecipeCommand.Execute("精细");
        owner.Operator.PaperDistance = "1200";

        Assert.True(changes >= 2);
        Assert.Contains(owner.Engineer.EngineerDetailRows, row => row.Label == "纸面" && row.Value.Contains("Dp 1200 mm"));
        Assert.Equal("精细", owner.Operator.SelectedRecipeName);
    }

    [Fact]
    public async Task History_refresh_failure_does_not_overwrite_a_confirmed_software_stop_message()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var history = new RefreshFailingHistoryStore();
        var owner = Create(coordinator, new DemoKinematicsModel(SoftLimits.Default), new MaintenanceService(history));

        await ((AsyncCommand)owner.Operator.StopCommand).ExecuteAsync();

        Assert.Equal("已确认软件停止：TTL 已关闭，运动缓冲已清空。", owner.Operator.Message);
        Assert.True(history.RecordAttempted);
    }

    [Fact]
    public async Task Engineering_commands_stay_behind_the_coordinator_and_never_drive_the_simulator()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var owner = Create(coordinator, new DemoKinematicsModel(SoftLimits.Default));

        await ((AsyncCommand)owner.Engineer.HomeAxisCommand).ExecuteAsync("X");

        Assert.Contains("模拟控制器不支持工程动作", owner.Operator.Message);
        Assert.Equal(JobState.Ready, coordinator.State);
    }

    private static MainWindowViewModel Create(
        JobCoordinator coordinator,
        IKinematicsModel? kinematics = null,
        MaintenanceService? maintenance = null,
        MachineConfigurationSummary? configuration = null) =>
        new(
            coordinator,
            new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, kinematics),
            maintenance,
            configuration);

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
