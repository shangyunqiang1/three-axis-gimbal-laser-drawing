using System;
using System.IO;
using System.Windows;
using LaserDrawing.Application;
using LaserDrawing.Device;
using LaserDrawing.Device.ZMotion;
using LaserDrawing.Diagnostics;
using LaserDrawing.Domain;
using LaserDrawing.Persistence;
using LaserDrawing.Import;

namespace LaserDrawing.App;

public partial class App : System.Windows.Application
{
    private DeviceMonitor? _deviceMonitor;
    private JobExecutionRunner? _jobRunner;
    private JobCoordinator? _coordinator;
    private IMotionController? _controller;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var machineOptions = ZMotionOptions.LoadDefault();
        _controller = new ZMotionController(machineOptions);
        var coordinator = _coordinator = new JobCoordinator(_controller, new PreflightService());
        var dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LaserDrawing");
        var importer = new ArtworkImportService();
        var preparation = new JobPreparationService(new ArtworkPlanningService(importer), coordinator,
            CreateApprovedKinematics(machineOptions.Kinematics));
        var maintenance = new MaintenanceService(
            new SqliteRunHistoryStore(Path.Combine(dataDirectory, "laser-drawing.db")),
            new DiagnosticBundleWriter(), dataDirectory);
        var configuration = new MachineConfigurationSummary(
            machineOptions.ControllerModel, machineOptions.Firmware,
            machineOptions.XAxis, machineOptions.AAxis, machineOptions.BAxis,
            machineOptions.LaserOutput, machineOptions.LaserActiveHigh,
            machineOptions.BufferCapacity, machineOptions.HomedStatusMask,
            machineOptions.IsConnectionConfigured, machineOptions.MotionCommandsApproved,
            machineOptions.Kinematics);
        var viewModel = new MainWindowViewModel(coordinator, importer, preparation, maintenance, configuration);
        new MainWindow(viewModel).Show();
        _ = viewModel.InitializeAsync();
        _deviceMonitor = new DeviceMonitor(coordinator);
        _deviceMonitor.Start();
        _jobRunner = new JobExecutionRunner(coordinator);
        _jobRunner.Start();
    }

    private static IKinematicsModel? CreateApprovedKinematics(KinematicCalibration? calibration)
    {
        if (calibration is not { Approved: true }) return null;
        try
        {
            calibration.Validate();
            return new CalibratedKinematicsModel(calibration, SoftLimits.Default);
        }
        catch (InvalidOperationException error)
        {
            System.Diagnostics.Trace.TraceError("Kinematics calibration rejected: {0}", error.Message);
            return null;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Shutdown runs without the dispatcher synchronization context: no new block may be
        // submitted after the runner stops, and connected devices receive a software stop.
        Task.Run(async () =>
        {
            if (_jobRunner is not null) await _jobRunner.DisposeAsync();
            if (_deviceMonitor is not null) await _deviceMonitor.DisposeAsync();
            try
            {
                if (_coordinator is not null) await _coordinator.StopAsync(CancellationToken.None);
            }
            catch (Exception error) { System.Diagnostics.Trace.TraceError("Shutdown stop was not confirmed: {0}", error.Message); }
            finally
            {
                if (_controller is not null) await _controller.DisposeAsync();
            }
        }).GetAwaiter().GetResult();
        base.OnExit(e);
    }
}
