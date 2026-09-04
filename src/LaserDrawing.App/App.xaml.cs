using System;
using System.IO;
using System.Windows;
using LaserDrawing.Application;
using LaserDrawing.Device.ZMotion;
using LaserDrawing.Diagnostics;
using LaserDrawing.Domain;
using LaserDrawing.Persistence;

namespace LaserDrawing.App;

public partial class App : System.Windows.Application
{
    private DeviceMonitor? _deviceMonitor;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var machineOptions = ZMotionOptions.LoadDefault();
        var coordinator = new JobCoordinator(new ZMotionController(machineOptions), new PreflightService());
        var dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LaserDrawing");
        var viewModel = new MainWindowViewModel(
            coordinator,
            kinematics: machineOptions.Kinematics is { Approved: true } calibration ? new CalibratedKinematicsModel(calibration, SoftLimits.Default) : null,
            runHistory: new SqliteRunHistoryStore(Path.Combine(dataDirectory, "laser-drawing.db")),
            diagnosticBundleWriter: new DiagnosticBundleWriter(),
            dataDirectory: dataDirectory,
            machineOptions: machineOptions);
        new MainWindow(viewModel).Show();
        _ = viewModel.InitializeAsync();
        _deviceMonitor = new DeviceMonitor(coordinator);
        _deviceMonitor.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _deviceMonitor?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        base.OnExit(e);
    }
}
