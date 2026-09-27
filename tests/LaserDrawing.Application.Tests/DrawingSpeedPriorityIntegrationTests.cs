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
        var legacyJson = JsonSerializer.Serialize(RecipeConfiguration.Default with { PrioritizeDrawingSpeed = true })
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
        var oldJson = JsonSerializer.Serialize(RecipeConfiguration.Default).Replace(",\"PrioritizeDrawingSpeed\":false", "");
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
        Assert.True(vm.Operator.CanStart, string.Join(" ", vm.Operator.Failures));
        Assert.Contains("绘图速度优先", vm.Operator.Message);
        vm.Engineer.LocalDynamicSlowdown = true;
        Assert.False(vm.Operator.CanStart);
        await ((AsyncCommand)vm.Operator.PrecheckCommand).ExecuteAsync();
        Assert.True(vm.Operator.CanStart, string.Join(" ", vm.Operator.Failures));
        var manualCount = vm.Operator.XRoundTrips;
        var originalMin = vm.Operator.XMinPosition;
        var originalMax = vm.Operator.XMaxPosition;
        vm.Operator.SelectedRecipeName = "精细";
        Assert.True(vm.Engineer.PrioritizeDrawingSpeed);
        vm.Operator.CornerAcceleration = "3000";
        vm.Operator.CurveCentripetalAcceleration = "10";
        Assert.Equal(3000, vm.Operator.CurrentRecipe.CornerAccelerationMmPerSecondSquared);
        Assert.Equal(10, vm.Operator.CurrentRecipe.EffectiveCurveCentripetalAccelerationMmPerSecondSquared);
        Assert.False(vm.Operator.CanStart);
        await ((AsyncCommand)vm.ConfigurationEditor.SaveRecipesCommand).ExecuteAsync();
        Assert.True(store.Load().PrioritizeDrawingSpeed);
        Assert.True(store.Load().LocalDynamicSlowdown);
        var savedFine = store.Load().Recipes.Single(recipe => recipe.Name == "精细");
        Assert.Equal("3000", savedFine.CornerAcceleration);
        Assert.Equal("10", savedFine.CurveCentripetalAcceleration);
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
        restored.Operator.SelectedRecipeName = "快速";
        Assert.Equal(restored.Operator.CornerAcceleration, restored.Operator.CurveCentripetalAcceleration);
        vm.Engineer.PrioritizeDrawingSpeed = false;
        vm.Engineer.LocalDynamicSlowdown = false;
        await ((AsyncCommand)vm.Operator.PrecheckCommand).ExecuteAsync();
        Assert.True(vm.Operator.CanStart, string.Join(" ", vm.Operator.Failures));
        Assert.DoesNotContain("绘图速度优先", vm.Operator.Message);
    }
}
