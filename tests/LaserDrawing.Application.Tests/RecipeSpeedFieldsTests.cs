using System.Text.Json;
using LaserDrawing.App;
using LaserDrawing.Application;
using LaserDrawing.Device;
using LaserDrawing.Domain;
using LaserDrawing.Import;

namespace LaserDrawing.Application.Tests;

public class RecipeSpeedFieldsTests
{
    private static (JobCoordinator Coordinator, FlakyMotionController Controller, OperatorViewModel Operator) CreateOperator(
        RecipeConfigurationStore? store = null)
    {
        var controller = new FlakyMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        coordinator.ConnectAsync(CancellationToken.None).Wait();
        var viewModel = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, new DemoKinematicsModel(TestLimits.Wide)),
            // 未显式传入配方文件的用例使用规划基线：内置配方现在是现场设定，会改变轨迹点数与时长。
            recipeConfigurationStore: store ?? TestLimits.PlanningBaselineStore()).Operator;
        viewModel.XReciprocationEnabled = false; // 锁定固定 X 规划路径的既有行为。
        return (coordinator, controller, viewModel);
    }

    [Fact]
    public void Speed_fields_and_rapid_approach_distance_fall_back_for_legacy_files_and_persist_once_edited()
    {
        // 旧 recipes.json 没有 CurveSpeed/RapidSpeed/StandbySpeed 字段：加载后按回退链显示，保持旧行为。
        var legacy = new RecipeConfiguration(1, "演示",
        [
            new RecipeCard("演示", "demo-v1", "120.00", "0.20", "700.00")
        ]);
        var path = System.IO.Path.GetFullPath("recipes-speed-test.json");
        var store = new RecipeConfigurationStore(path, new InMemoryTextFileStore(path, JsonSerializer.Serialize(legacy)));
        var (_, _, vm) = CreateOperator(store);

        Assert.Equal("120.00", vm.CurveSpeed);
        Assert.Equal("120.00", vm.RapidSpeed);
        Assert.Equal("120.00", vm.StandbySpeed);
        Assert.Equal("5.00", vm.RapidApproachDistance);
        Assert.Equal(120, vm.CurrentRecipe.CurveSpeedMmPerSecond);
        Assert.Equal(120, vm.CurrentRecipe.RapidSpeedMmPerSecond);
        Assert.Equal(120, vm.CurrentRecipe.StandbySpeedMmPerSecond);
        Assert.Equal(5, vm.CurrentRecipe.RapidApproachDistanceMm);

        vm.CurveSpeed = "40.00";
        vm.RapidSpeed = "300.00";
        vm.StandbySpeed = "150.00";
        vm.RapidApproachDistance = "12.50";
        Assert.Equal(40, vm.CurrentRecipe.CurveSpeedMmPerSecond);
        Assert.Equal(300, vm.CurrentRecipe.RapidSpeedMmPerSecond);
        Assert.Equal(150, vm.CurrentRecipe.StandbySpeedMmPerSecond);
        Assert.Equal(12.5, vm.CurrentRecipe.RapidApproachDistanceMm);

        store.Save(vm.CreateRecipeConfiguration());
        Assert.Equal("40.00", store.Load().Recipes.Single(recipe => recipe.Name == "演示").CurveSpeed);
        Assert.Equal("300.00", store.Load().Recipes.Single(recipe => recipe.Name == "演示").RapidSpeed);
        Assert.Equal("150.00", store.Load().Recipes.Single(recipe => recipe.Name == "演示").StandbySpeed);
        Assert.Equal("12.50", store.Load().Recipes.Single(recipe => recipe.Name == "演示").RapidApproachDistance);

        vm.StandbySpeed = "0";
        Assert.Throws<InvalidOperationException>(() => vm.CreateRecipeConfiguration());

        vm.StandbySpeed = "150.00";
        vm.RapidApproachDistance = "-0.01";
        Assert.Throws<InvalidOperationException>(() => vm.CreateRecipeConfiguration());

        vm.RapidApproachDistance = "0";
        var zeroApproach = vm.CreateRecipeConfiguration();
        Assert.Equal(0, vm.CurrentRecipe.RapidApproachDistanceMm);
        store.Save(zeroApproach);
        Assert.Equal("0", store.Load().Recipes.Single(recipe => recipe.Name == "演示").RapidApproachDistance);

        vm.RapidApproachDistance = "NaN";
        Assert.Throws<InvalidOperationException>(() => vm.CreateRecipeConfiguration());
    }

    [Fact]
    public void Corner_fidelity_min_line_length_falls_back_for_legacy_files_and_persists_once_edited()
    {
        // 旧 recipes.json 没有尖角保真最小直线长度：加载后按内置回退值显示，让微段组合不再逐点停车。
        var legacy = new RecipeConfiguration(1, "演示",
        [
            new RecipeCard("演示", "demo-v1", "120.00", "0.20", "700.00")
        ]);
        var path = System.IO.Path.GetFullPath("recipes-corner-fidelity-test.json");
        var store = new RecipeConfigurationStore(path, new InMemoryTextFileStore(path, JsonSerializer.Serialize(legacy)));
        var (_, _, vm) = CreateOperator(store);

        Assert.Equal(OperatorViewModel.DefaultCornerFidelityMinLineLength, vm.CornerFidelityMinLineLength);
        Assert.Equal(5, vm.CurrentRecipe.CornerFidelityMinLineLengthMm);

        vm.CornerFidelityMinLineLength = "2.50";
        Assert.Equal(2.5, vm.CurrentRecipe.CornerFidelityMinLineLengthMm);
        store.Save(vm.CreateRecipeConfiguration());
        Assert.Equal("2.50", store.Load().Recipes.Single(recipe => recipe.Name == "演示").CornerFidelityMinLineLength);

        // 0 合法：不设下限，所有真实转角仍零速停车。
        vm.CornerFidelityMinLineLength = "0";
        store.Save(vm.CreateRecipeConfiguration());
        Assert.Equal(0, vm.CurrentRecipe.CornerFidelityMinLineLengthMm);
        Assert.Equal("0", store.Load().Recipes.Single(recipe => recipe.Name == "演示").CornerFidelityMinLineLength);

        vm.CornerFidelityMinLineLength = "-0.01";
        Assert.Throws<InvalidOperationException>(() => vm.CreateRecipeConfiguration());
        vm.CornerFidelityMinLineLength = "NaN";
        Assert.Throws<InvalidOperationException>(() => vm.CreateRecipeConfiguration());
    }

    [Fact]
    public async Task Demo_start_turns_the_manual_laser_off_with_readback_and_then_runs()
    {
        var (coordinator, controller, vm) = CreateOperator();

        await coordinator.StartManualLaserTestAsync(CancellationToken.None);
        Assert.True(coordinator.IsManualLaserTestActive);

        await ((AsyncCommand)vm.StartCommand).ExecuteAsync();

        // 激光开启时点击演示：先以读回确认关光并结束手动会话，再预检并进入执行。
        Assert.False(coordinator.IsManualLaserTestActive);
        Assert.Equal(1, controller.LaserOffCalls);
        Assert.Equal(JobState.Running, coordinator.State);
        Assert.Equal("演示已开始：控制器正在执行受控轨迹", vm.Message);
    }

    [Fact]
    public async Task Standby_positioning_runs_at_the_standby_speed_and_keeps_the_manual_laser_on()
    {
        var (coordinator, controller, vm) = CreateOperator();
        vm.StandbySpeed = "220.00";

        await coordinator.StartManualLaserTestAsync(CancellationToken.None);
        await ((AsyncCommand)vm.MoveToStandbyCommand).ExecuteAsync();

        Assert.Equal(0, controller.LaserOffCalls);
        Assert.Equal(3, controller.RapidMoves.Count);
        Assert.All(controller.RapidMoves, move => Assert.True(move.KeepLaser));
        // 定位速度取待机动作速度，而不是空走速度（空走速度只管轮廓间定位空移）。
        Assert.All(controller.RapidMoves, move => Assert.Equal(220d, move.Speed));
        // DemoKinematicsModel：待机位 X = CenterX × 0.15 = 11.25，A/B 为 0。
        Assert.Equal(11.25, controller.RapidMoves[0].Target, 5);
        Assert.True(coordinator.IsManualLaserTestActive);
        Assert.Contains("待机动作速度 220.00", vm.Message);
    }

    [Fact]
    public async Task Standby_positioning_rejects_an_invalid_standby_speed_before_touching_the_device()
    {
        var (coordinator, controller, vm) = CreateOperator();
        vm.StandbySpeed = "0";

        await ((AsyncCommand)vm.MoveToStandbyCommand).ExecuteAsync();

        Assert.Empty(controller.RapidMoves);
        Assert.Empty(controller.Moves);
        Assert.Contains("待机动作速度无效", vm.Message);
    }
}
