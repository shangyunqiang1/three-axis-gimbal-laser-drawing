using System.Text.Json;
using LaserDrawing.App;
using LaserDrawing.Application;
using LaserDrawing.Device.Simulator;
using LaserDrawing.Domain;
using LaserDrawing.Import;

namespace LaserDrawing.Application.Tests;

public class SegmentLengthTests
{
    [Fact]
    public async Task Length_is_loaded_from_legacy_recipes_saved_switched_and_invalidates_precheck()
    {
        var json = JsonSerializer.Serialize(RecipeConfiguration.Default);
        json = json.Replace(",\"MaxSegmentLength\":\"5.00\"", "");
        var path = System.IO.Path.GetFullPath("recipes-test.json");
        var store = new RecipeConfigurationStore(path, new InMemoryTextFileStore(path, json));
        Assert.All(store.Load().Recipes, recipe => Assert.Equal("5.00", recipe.MaxSegmentLength));
        await using var controller = TestLimits.LegacySimulator();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        var vm = new MainWindowViewModel(coordinator, new ArtworkImportService(),
            new JobPreparationService(new ArtworkPlanningService(), coordinator, new DemoKinematicsModel(TestLimits.Wide)),
            recipeConfigurationStore: store).Operator;
        vm.XReciprocationEnabled = false; // 该测试锁定固定 X 规划路径的既有行为。
        vm.CenterX = "0";
        await ((AsyncCommand)vm.PrecheckCommand).ExecuteAsync();
        Assert.True(vm.CanStart, string.Join(" ", vm.Failures));
        vm.MaxSegmentLength = "4.00";
        Assert.False(vm.CanStart);
        Assert.Null(vm.ActualTrajectoryPointCount);
        vm.SelectRecipeCommand.Execute("精细");
        Assert.Equal("5.00", vm.MaxSegmentLength);
        vm.SelectRecipeCommand.Execute("演示");
        Assert.Equal("4.00", vm.MaxSegmentLength);
        store.Save(vm.CreateRecipeConfiguration());
        Assert.Equal("4.00", store.Load().Recipes.Single(r => r.Name == "演示").MaxSegmentLength);
        vm.MaxSegmentLength = "0";
        Assert.Throws<InvalidOperationException>(() => vm.CreateRecipeConfiguration());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Invalid_length_is_rejected(double length) =>
        Assert.NotEmpty(new Recipe("test", 120, .2, MaxSegmentLengthMm: length).Validate());

    [Fact]
    public void Dense_contour_is_split_without_silently_dropping_points()
    {
        var setup = new PaperSetup(new(1000), new(0), new(210), new(297), new(0), new(0), "test");
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(TestLimits.Wide));
        var plan = planner.Plan(
            [new(new(-100),new(0)), new(new(100),new(0))], setup,
            new("test", 120, .2, MaxSegmentLengthMm: .1));
        Assert.True(plan.ExecutionPointCount > 512);
        Assert.True(plan.Blocks.Count > 1);
        Assert.All(plan.Blocks, block => Assert.True(block.IsValid(128)));
        Assert.Equal(plan.ExecutionPointCount - 1,
            plan.Blocks.SelectMany(block => block.Commands).Count(command => command.Laser == LaserGate.On));
    }
}
