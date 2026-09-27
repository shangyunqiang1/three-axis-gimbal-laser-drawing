using System.Text.Json;
using LaserDrawing.App;
using LaserDrawing.Application;
using LaserDrawing.Device.Simulator;
using LaserDrawing.Device;
using LaserDrawing.Domain;
using LaserDrawing.Import;

namespace LaserDrawing.Application.Tests;

public class DrawingSpeedPriorityIntegrationTests
{
    [Fact]
    public async Task Local_only_fixed_x_precheck_reports_local_limit_instead_of_silently_showing_only_fixed_x()
    {
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(default);
        var model = new CalibratedKinematicsModel(new("local-summary", SchemaVersion: 2, LaserOffsetZ: 55), TestLimits.Wide);
        var vm = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, model)) { CurrentRole = UserRoles.Engineer };
        vm.Operator.XReciprocationEnabled = false;
        vm.Operator.DrawingSpeed = "500";
        // 内置配方默认已开启三项绘图选项，本用例要把“仅局部降速”与“X 往返调整”区分开，故显式关掉前者。
        vm.Engineer.PrioritizeDrawingSpeed = false;
        vm.Engineer.LocalDynamicSlowdown = true;

        await ((AsyncCommand)vm.Operator.PrecheckCommand).ExecuteAsync();

        Assert.True(vm.Operator.CanStart, string.Join(" ", vm.Operator.Failures));
        Assert.Contains("局部", vm.Operator.Message);
        Assert.Contains("X 固定", vm.Operator.Message);
        Assert.False(vm.Engineer.PrioritizeDrawingSpeed);
    }

    [Fact]
    public void Legacy_priority_setting_enables_only_x_reciprocation_adjustment()
    {
        var path = System.IO.Path.GetFullPath("legacy-speed-priority-recipes-test.json");
        // 旧文件没有 LocalDynamicSlowdown 字段：缺字段时按 false 载入，只把 X 往返调整当作已开启。
        // 这里显式写入 X 往返调整 = 开启，用例不依赖随包默认值（现场当前把该项关掉了）。
        var legacyJson = JsonSerializer.Serialize(RecipeConfiguration.Default with
            {
                PrioritizeDrawingSpeed = true,
                LocalDynamicSlowdown = false
            })
            .Replace(",\"LocalDynamicSlowdown\":false", "");
        var store = new RecipeConfigurationStore(path, new InMemoryTextFileStore(path, legacyJson));

        var loaded = store.Load();

        Assert.True(loaded.PrioritizeDrawingSpeed);
        Assert.False(loaded.LocalDynamicSlowdown);
    }

    [Theory]
    [InlineData(EngineeringAxis.X)]
    [InlineData(EngineeringAxis.A)]
    [InlineData(EngineeringAxis.B)]
    public async Task Moving_axes_disable_the_option_and_ignore_attempted_changes(EngineeringAxis axis)
    {
        await using var controller = new FlakyMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(default);
        var vm = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, null)) { CurrentRole = UserRoles.Engineer };
        Assert.True(vm.Engineer.CanChangeDrawingSpeedPriority);
        // 内置配方默认三项都开启，先把它们关掉，才能看出运动中的改动被忽略。
        vm.Engineer.PrioritizeDrawingSpeed = false;
        vm.Engineer.LocalDynamicSlowdown = false;
        vm.Engineer.PreserveCorners = false;
        controller.Advance(axis, 1, moving: true);
        await coordinator.RefreshAsync(default);
        Assert.False(vm.Engineer.CanChangeDrawingSpeedPriority);
        vm.Engineer.PrioritizeDrawingSpeed = true;
        Assert.False(vm.Operator.PrioritizeDrawingSpeed);
        vm.Engineer.LocalDynamicSlowdown = true;
        Assert.False(vm.Operator.LocalDynamicSlowdown);
        vm.Engineer.PreserveCorners = true;
        Assert.False(vm.Operator.PreserveCorners);
        controller.Advance(axis, 0, moving: false);
        await coordinator.RefreshAsync(default);
        Assert.True(vm.Engineer.CanChangeDrawingSpeedPriority);
        vm.Engineer.PrioritizeDrawingSpeed = true;
        Assert.True(vm.Operator.PrioritizeDrawingSpeed);
        vm.Engineer.LocalDynamicSlowdown = true;
        Assert.True(vm.Operator.LocalDynamicSlowdown);
    }

    [Fact]
    public async Task Engineer_toggle_invalidates_precheck_flows_into_planning_and_persists_globally()
    {
        var path = System.IO.Path.GetFullPath("speed-priority-recipes-test.json");
        // 旧文件没有这三个绘图选项字段：缺字段时都按 false 载入。
        var oldJson = JsonSerializer.Serialize(RecipeConfiguration.Default with
            {
                PrioritizeDrawingSpeed = false, PreserveCorners = false, LocalDynamicSlowdown = false
            })
            .Replace(",\"PrioritizeDrawingSpeed\":false", "")
            .Replace(",\"PreserveCorners\":false", "")
            .Replace(",\"LocalDynamicSlowdown\":false", "");
        var files = new InMemoryTextFileStore(path, oldJson);
        var store = new RecipeConfigurationStore(path, files);
        Assert.False(store.Load().PrioritizeDrawingSpeed);
        Assert.False(store.Load().LocalDynamicSlowdown);
        Assert.False(store.Load().PreserveCorners);
        await using var controller = new SimulatedMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(default);
        var model = new CalibratedKinematicsModel(new("SET_AFTER_P0_CALIBRATION", SchemaVersion: 2, LaserOffsetZ: 55), TestLimits.Wide);
        var vm = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, model), recipeConfigurationStore: store);
        Assert.False(vm.Engineer.CanChangeDrawingSpeedPriority);
        Assert.Throws<InvalidOperationException>(() => vm.Engineer.PrioritizeDrawingSpeed = true);
        Assert.Throws<InvalidOperationException>(() => vm.Engineer.LocalDynamicSlowdown = true);
        Assert.Throws<InvalidOperationException>(() => vm.Engineer.PreserveCorners = true);
        Assert.False(vm.Operator.PrioritizeDrawingSpeed);
        Assert.False(vm.Operator.LocalDynamicSlowdown);
        vm.CurrentRole = UserRoles.Engineer;
        Assert.True(vm.Engineer.CanChangeDrawingSpeedPriority);
        await ((AsyncCommand)vm.Operator.PrecheckCommand).ExecuteAsync();
        Assert.True(vm.Operator.CanStart, string.Join(" ", vm.Operator.Failures));
        vm.Engineer.PrioritizeDrawingSpeed = true;
        Assert.False(vm.Operator.CanStart);
        Assert.Null(vm.Operator.ActualTrajectoryPointCount);
        await ((AsyncCommand)vm.Operator.PrecheckCommand).ExecuteAsync();
        Assert.False(vm.Operator.CanStart);
        Assert.Contains("动态", string.Join(" ", vm.Operator.Failures));
        vm.Engineer.LocalDynamicSlowdown = true;
        Assert.False(vm.Operator.CanStart);
        await ((AsyncCommand)vm.Operator.PrecheckCommand).ExecuteAsync();
        Assert.True(vm.Operator.CanStart, string.Join(" ", vm.Operator.Failures));
        var manualCount = vm.Operator.XRoundTrips;
        var originalMin = vm.Operator.XMinPosition;
        var originalMax = vm.Operator.XMaxPosition;
        Assert.True(vm.Engineer.PrioritizeDrawingSpeed);
        vm.Operator.CornerAcceleration = "3000";
        vm.Operator.CurveCentripetalAcceleration = "10";
        Assert.Equal(3000, vm.Operator.CurrentRecipe.CornerAccelerationMmPerSecondSquared);
        Assert.Equal(10, vm.Operator.CurrentRecipe.EffectiveCurveCentripetalAccelerationMmPerSecondSquared);
        Assert.False(vm.Operator.CanStart);
        await ((AsyncCommand)vm.ConfigurationEditor.SaveRecipesCommand).ExecuteAsync();
        Assert.True(store.Load().PrioritizeDrawingSpeed);
        Assert.True(store.Load().LocalDynamicSlowdown);
        var savedDemo = store.Load().Recipes.Single(recipe => recipe.Name == "演示");
        Assert.Equal("3000", savedDemo.CornerAcceleration);
        Assert.Equal("10", savedDemo.CurveCentripetalAcceleration);
        vm.Engineer.PreserveCorners = true;
        Assert.False(vm.Operator.CanStart);
        Assert.True(vm.Operator.CurrentRecipe.PreserveCorners);
        await ((AsyncCommand)vm.Operator.PrecheckCommand).ExecuteAsync();
        Assert.True(vm.Operator.CanStart, string.Join(" ", vm.Operator.Failures));
        Assert.Contains("尖角保真", vm.Operator.TheoreticalDrawingDuration);
        await ((AsyncCommand)vm.ConfigurationEditor.SaveRecipesCommand).ExecuteAsync();
        Assert.True(store.Load().PreserveCorners);
        Assert.Equal(manualCount, vm.Operator.XRoundTrips);
        Assert.Equal(originalMin, vm.Operator.XMinPosition);
        Assert.Equal(originalMax, vm.Operator.XMaxPosition);
        var restored = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, model), recipeConfigurationStore: store);
        Assert.True(restored.Operator.PrioritizeDrawingSpeed);
        Assert.True(restored.Operator.LocalDynamicSlowdown);
        Assert.True(restored.Operator.PreserveCorners);
        Assert.Equal("3000", restored.Operator.CornerAcceleration);
        Assert.Equal("10", restored.Operator.CurveCentripetalAcceleration);
        vm.Engineer.PrioritizeDrawingSpeed = false;
        vm.Engineer.LocalDynamicSlowdown = false;
        await ((AsyncCommand)vm.Operator.PrecheckCommand).ExecuteAsync();
        Assert.True(vm.Operator.CanStart, string.Join(" ", vm.Operator.Failures));
        Assert.DoesNotContain("绘图速度优先", vm.Operator.Message);
    }
}
