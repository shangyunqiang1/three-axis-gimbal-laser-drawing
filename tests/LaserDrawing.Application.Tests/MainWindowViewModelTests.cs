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

        viewModel.SelectPatternCommand.Execute(viewModel.Patterns[3]);
        Assert.Equal("爱心", viewModel.SelectedPattern?.Name);
        Assert.Equal("内置图案", viewModel.PatternSource);
        Assert.NotEmpty(viewModel.PreviewPoints);

        viewModel.SelectRoleCommand.Execute("设备工程师");
        viewModel.SelectEngineerTabCommand.Execute("机构标定");
        Assert.True(viewModel.IsEngineer);
        Assert.Equal("机构标定", viewModel.EngineerTab);

        viewModel.SelectRoleCommand.Execute("维护管理员");
        viewModel.SelectAdministratorTabCommand.Execute("通信统计");
        Assert.True(viewModel.IsAdministrator);
        Assert.Equal("通信统计", viewModel.AdministratorTab);
    }
}
