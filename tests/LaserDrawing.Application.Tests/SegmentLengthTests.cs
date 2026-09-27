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
    public async Task Length_is_loaded_from_legacy_recipes_saved_and_invalidates_precheck()
    {
        // 旧 recipes.json 没有 MaxSegmentLength 字段和三个绘图选项字段：载入时分别按 RecipeCard 的
        // 默认值 5.00 与 false 补齐。本用例只验证最大线段长度的加载、保存与失效，故关掉绘图选项。
        var legacy = RecipeConfiguration.Default with
        {
            Recipes = [RecipeConfiguration.Default.Recipes[0] with { MaxSegmentLength = "5.00" }],
            PrioritizeDrawingSpeed = false,
            PreserveCorners = false,
            LocalDynamicSlowdown = false
        };
        var json = JsonSerializer.Serialize(legacy).Replace(",\"MaxSegmentLength\":\"5.00\"", "");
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
