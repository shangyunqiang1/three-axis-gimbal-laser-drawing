using LaserDrawing.App;
using LaserDrawing.Application;
using LaserDrawing.Device.Simulator;

namespace LaserDrawing.Application.Tests;

public sealed class MainWindowViewModelTests
{
    [Fact]
    public async Task Desktop_navigation_exposes_demo_roles_patterns_and_engineer_tabs()
    {
        await using var controller = new SimulatedMotionController();
        var viewModel = new MainWindowViewModel(new JobCoordinator(controller, new PreflightService()));

        Assert.True(viewModel.IsOperator);
        Assert.Equal(5, viewModel.Patterns.Count);
        Assert.Equal(8, viewModel.EngineerTabs.Count);
        Assert.Equal(3, viewModel.Recipes.Count);

        viewModel.SelectPatternCommand.Execute(viewModel.Patterns[3]);
        Assert.Equal("爱心", viewModel.SelectedPattern?.Name);
        Assert.Equal("内置图案", viewModel.PatternSource);
        Assert.NotEmpty(viewModel.PreviewPoints);

        viewModel.SelectRoleCommand.Execute("设备工程师");
        viewModel.SelectEngineerTabCommand.Execute("机构标定");
        Assert.True(viewModel.IsEngineer);
        Assert.Equal("机构标定", viewModel.EngineerTab);
        Assert.Contains("P0", viewModel.EngineerTabDescription);
        Assert.Equal(4, viewModel.EngineerDetailRows.Count);
        foreach (var tab in viewModel.EngineerTabs)
        {
            viewModel.SelectEngineerTabCommand.Execute(tab);
            Assert.Equal(4, viewModel.EngineerDetailRows.Count);
        }

        viewModel.SelectRecipeCommand.Execute("精细");
        Assert.Equal("精细", viewModel.SelectedRecipeName);
        Assert.Equal(80, viewModel.CurrentRecipe.DrawingSpeedMmPerSecond);
        Assert.Equal(.10, viewModel.CurrentRecipe.SegmentToleranceMm);
        viewModel.DrawingSpeed = "95.50";
        Assert.Equal(95.5, viewModel.CurrentRecipe.DrawingSpeedMmPerSecond);

        viewModel.SelectRoleCommand.Execute("维护管理员");
        Assert.True(viewModel.IsAdministrator);
        foreach (var tab in viewModel.AdministratorTabs)
        {
            viewModel.SelectAdministratorTabCommand.Execute(tab);
            Assert.Equal(4, viewModel.AdministratorDetailRows.Count);
        }
        Assert.Equal("配置备份", viewModel.AdministratorTab);
    }
}
