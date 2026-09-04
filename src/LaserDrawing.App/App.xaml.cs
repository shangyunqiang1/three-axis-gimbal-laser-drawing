using System.Windows;
using LaserDrawing.Application;
using LaserDrawing.Device.ZMotion;

namespace LaserDrawing.App;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var coordinator = new JobCoordinator(new ZMotionController(ZMotionOptions.LoadDefault()), new PreflightService());
        new MainWindow(new MainWindowViewModel(coordinator)).Show();
    }
}
