using System.Windows;
using LaserDrawing.Application;
using LaserDrawing.Device.Simulator;

namespace LaserDrawing.App;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var coordinator = new JobCoordinator(new SimulatedMotionController(), new PreflightService());
        new MainWindow(new MainWindowViewModel(coordinator)).Show();
    }
}
