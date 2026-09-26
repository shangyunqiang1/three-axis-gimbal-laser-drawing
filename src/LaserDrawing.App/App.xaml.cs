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
    private AutoConnectRunner? _autoConnect;
    private AxisAutoEnableRunner? _axisAutoEnable;
    private JobCoordinator? _coordinator;
    private IMotionController? _controller;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var startupFileStore = new FileTextStore();
        var debugSettingsPath = Path.Combine(AppContext.BaseDirectory, DebugSettings.FileName);
        var debugSettings = startupFileStore.Exists(debugSettingsPath)
            ? DebugSettings.Parse(startupFileStore.ReadAllText(debugSettingsPath))
            : new DebugSettings();
        var recipeConfigurationStore = new RecipeConfigurationStore(Path.Combine(AppContext.BaseDirectory, "recipes.json"), startupFileStore);
        var machineConfiguration = ZMotionOptions.LoadDefaultWithStatus();
        var machineOptions = machineConfiguration.Options;
        _controller = new ZMotionController(machineOptions);
        var coordinator = _coordinator = new JobCoordinator(_controller, new PreflightService());
        var dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LaserDrawing");
        var accessControl = new AccessControlService(Path.Combine(dataDirectory, "access-control.json"));
        // Saved artwork is user content, so it lives with the per-user account and history files rather
        // than beside the machine configuration, which may sit in a read-only install directory.
        var customPatternStore = new CustomPatternStore(Path.Combine(dataDirectory, "custom-patterns.json"), startupFileStore);
        var batchPlaylistStore = new BatchPlaylistStore(Path.Combine(dataDirectory, "batch-playlist.json"), startupFileStore);
        // The paper setup is operator input for this machine, so it is remembered with the other per-user files
        // rather than beside the machine configuration, which may sit in a read-only install directory.
        var paperSetupStore = new PaperSetupStore(Path.Combine(dataDirectory, "paper-setup.json"), startupFileStore);
        var importer = new ArtworkImportService();
        var preparation = new JobPreparationService(new ArtworkPlanningService(importer), coordinator,
            CreateKinematics(machineOptions.Kinematics, coordinator));
        var maintenance = new MaintenanceService(
            new SqliteRunHistoryStore(Path.Combine(dataDirectory, "laser-drawing.db")),
            new DiagnosticBundleWriter(), dataDirectory);
        var configuration = new MachineConfigurationSummary(
            machineOptions.ControllerModel, machineOptions.Firmware,
            machineOptions.XAxis, machineOptions.AAxis, machineOptions.BAxis,
            machineOptions.LaserOutput, machineOptions.LaserActiveHigh,
            machineOptions.BufferCapacity, machineOptions.HomedStatusMask,
            machineOptions.IsConnectionConfigured,
            machineOptions.Kinematics,
            machineOptions.LaserOnDelayMs, machineOptions.LaserOffDelayMs,
            machineOptions.PackingPositionX, machineOptions.PackingPositionA, machineOptions.PackingPositionB);
        var autoConnect = new AutoConnectRunner(coordinator);
        var viewModel = new MainWindowViewModel(coordinator, importer, preparation, maintenance, configuration, accessControl, machineConfiguration.Path, startupFileStore, new ZMotionConfigurationValidator(), debugSettings.IsRestrictedWorkspaceNavigationAllowed, recipeConfigurationStore, customPatternStore, autoConnect, batchPlaylistStore, paperSetupStore);
        var mainWindow = new MainWindow(viewModel);
        mainWindow.Show();
        if (machineConfiguration.CreatedTemplate)
        {
            MessageBox.Show(mainWindow,
                $"已创建机器配置模板：\n{machineConfiguration.Path}\n\n请根据实机探测结果填写控制器 IP、轴/I/O 映射和标定参数。应用随发布包提供所需的 x64 控制器 DLL。配置通过验证前，真实连接和运动将保持锁定。",
                "已创建 machine.json",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        else if (machineConfiguration.TemplateCreationError is { } templateCreationError)
        {
            MessageBox.Show(mainWindow,
                templateCreationError,
                "未能创建 machine.json",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        if (accessControl.CreatedInitialAccounts)
        {
            MessageBox.Show(mainWindow,
                "已建立设备工程师和维护管理员的本地登录账户。初始密码仅用于首次部署，请在首次登录后立即修改。",
                "已启用角色登录",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        _ = viewModel.InitializeAsync();
        _deviceMonitor = new DeviceMonitor(coordinator);
        _deviceMonitor.Start();
        _jobRunner = new JobExecutionRunner(coordinator);
        _jobRunner.Start();
        // Started only after the window is up: the operator never connects by hand, but a failed attempt
        // must not delay startup or block the UI thread (ZAux_OpenEth is a blocking, uncancellable call).
        _autoConnect = autoConnect;
        _autoConnect.Start();
        _axisAutoEnable = new AxisAutoEnableRunner(coordinator);
        _axisAutoEnable.Start();
    }

    private static IKinematicsModel? CreateKinematics(KinematicCalibration? calibration, JobCoordinator coordinator)
    {
        if (calibration is null) return null;
        try
        {
            calibration.Validate();
            return new CalibratedKinematicsModel(calibration, () => coordinator.AxisSoftLimits);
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
            // Stop automatic attempts first so nothing reopens the session while we are shutting down.
            if (_autoConnect is not null) await _autoConnect.DisposeAsync();
            if (_axisAutoEnable is not null) await _axisAutoEnable.DisposeAsync();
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
