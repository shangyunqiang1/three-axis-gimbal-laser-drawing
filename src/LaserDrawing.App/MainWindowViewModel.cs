using System.Windows.Input;
using LaserDrawing.Application;
using LaserDrawing.Device;

namespace LaserDrawing.App;

/// <summary>Composes role workspaces and coordinates navigation and shared UI notifications.</summary>
public sealed class MainWindowViewModel : ObservableViewModel
{
    private readonly JobCoordinator _coordinator;
    private readonly MaintenanceService _maintenance;
    private readonly IRoleAccessControl? _accessControl;
    private MachineConfigurationSummary? _machineConfiguration;
    private string _currentRole = "演示操作员";

    public MainWindowViewModel(
        JobCoordinator coordinator,
        IArtworkImporter artworkImporter,
        JobPreparationService preparation,
        MaintenanceService? maintenance = null,
        MachineConfigurationSummary? machineOptions = null,
        IRoleAccessControl? accessControl = null,
        string? machineConfigurationPath = null,
        ITextFileStore? textFileStore = null,
        IMachineConfigurationCodec? machineConfigurationCodec = null,
        bool allowRestrictedWorkspaceNavigation = false,
        IRecipeConfigurationStore? recipeConfigurationStore = null,
        ICustomPatternStore? customPatternStore = null,
        AutoConnectRunner? autoConnectRunner = null,
        IBatchPlaylistStore? batchPlaylistStore = null,
        IPaperSetupStore? paperSetupStore = null)
    {
        _coordinator = coordinator;
        _maintenance = maintenance ?? new MaintenanceService();
        _accessControl = accessControl;
        _machineConfiguration = machineOptions;
        AllowRestrictedWorkspaceNavigation = allowRestrictedWorkspaceNavigation;
        Operator = new OperatorViewModel(coordinator, artworkImporter, preparation, RecordAsync, machineOptions, recipeConfigurationStore?.Load(), customPatternStore, autoConnectRunner, batchPlaylistStore, paperSetupStore);
        if (autoConnectRunner is not null)
            autoConnectRunner.Connected += (_, identity) => Operator.CompleteAutoConnect(identity);
        Engineer = new EngineerViewModel(this, coordinator, machineOptions);
        Maintenance = new MaintenanceViewModel(this, _maintenance, machineOptions);
        ConfigurationEditor = new MachineConfigurationEditorViewModel(this, coordinator, machineConfigurationPath, textFileStore, machineConfigurationCodec, recipeConfigurationStore);
        Operator.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(CanEnterRestrictedWorkspace));
            OnPropertyChanged(nameof(RestrictedWorkspaceSwitchBlocker));
            Engineer.Refresh();
            Maintenance.Refresh();
        };
        SelectRoleCommand = new RelayCommand(value => RequestRole(value as string ?? UserRoles.Operator));
        ChangePasswordCommand = new RelayCommand(value => RequestPasswordChange(value as string ?? ""));
    }

    public OperatorViewModel Operator { get; }
    public EngineerViewModel Engineer { get; }
    public MaintenanceViewModel Maintenance { get; }
    public MachineConfigurationEditorViewModel ConfigurationEditor { get; }
    public MachineConfigurationSummary? MachineConfiguration => _machineConfiguration;

    /// <summary>Publishes an edited machine configuration to the role workspaces without restarting.</summary>
    public void UpdateMachineConfiguration(MachineConfigurationSummary? configuration)
    {
        _machineConfiguration = configuration;
        Engineer.UpdateConfiguration(configuration);
        Operator.UpdateMachineOptions(configuration);
        OnPropertyChanged(nameof(MachineConfiguration));
    }

    public ICommand SelectRoleCommand { get; }
    public ICommand ChangePasswordCommand { get; }

    /// <summary>
    /// 程序版本号（界面显示用）：取程序集信息版本，与 Directory.Build.props 的 Version 同源，
    /// 不含构建元数据（`+&lt;提交&gt;`）后缀。
    /// </summary>
    public string ApplicationVersion => ProductVersion.Short;

    /// <summary>完整版本信息（含构建元数据），用于界面悬停提示与现场报障时对号。</summary>
    public string ApplicationVersionDetail => ProductVersion.Full;

    public event Action<string>? PasswordRequired;
    public event Action<string>? PasswordChangeRequired;

    public string CurrentRole
    {
        get => _currentRole;
        set
        {
            if (!Set(ref _currentRole, value)) return;
            OnPropertyChanged(nameof(IsOperator));
            OnPropertyChanged(nameof(IsEngineer));
            OnPropertyChanged(nameof(IsAdministrator));
            ConfigurationEditor.Refresh();
            Engineer.OnRoleChanged();
        }
    }

    public bool IsOperator => CurrentRole == UserRoles.Operator;
    public bool IsEngineer => CurrentRole == UserRoles.Engineer;
    public bool IsAdministrator => CurrentRole == UserRoles.Administrator;
    public bool AllowRestrictedWorkspaceNavigation { get; }

    /// <summary>
    /// Navigation is not a motion gate. Offline access is required to repair a bad controller endpoint;
    /// device actions and the preflight retain their own connected-controller safety checks.
    /// </summary>
    public bool CanEnterRestrictedWorkspace => AllowRestrictedWorkspaceNavigation || _coordinator.LatestSnapshot is not
    {
        Connection: ConnectionState.Connected,
        X.Moving: true
    } && _coordinator.LatestSnapshot is not
    {
        Connection: ConnectionState.Connected,
        A.Moving: true
    } && _coordinator.LatestSnapshot is not
    {
        Connection: ConnectionState.Connected,
        B.Moving: true
    };
    public string RestrictedWorkspaceSwitchBlocker
    {
        get
        {
            if (AllowRestrictedWorkspaceNavigation)
                return "allowRestrictedWorkspaceNavigation 已放行工程页面导航；设备动作仍使用控制器状态检查。";
            var snapshot = _coordinator.LatestSnapshot;
            if (snapshot is not { Connection: ConnectionState.Connected })
                return "设备未连接也可进入工程页面修改控制器 IP；所有设备动作仍需连接并读取真实状态。";
            if (snapshot.X.Moving || snapshot.A.Moving || snapshot.B.Moving)
                return "三轴正在运动，停止后才能进入工程页面。";
            return "";
        }
    }

    public Task InitializeAsync() => Maintenance.InitializeAsync();

    internal void ReportMessage(string message) => Operator.ReportMessage(message);
    internal void NotifyDeviceProperties() => Operator.NotifyDeviceProperties();
    internal void RunOnUiThread(Action action) => Operator.RunOnUiThread(action);

    public string? CompleteRoleLogin(string role, string password)
    {
        if (_accessControl is null || !_accessControl.Verify(role, password))
        {
            ReportMessage($"{role} 登录失败：密码不正确。");
            return "密码不正确，请重新输入。";
        }

        if (!CanEnterRestrictedWorkspace)
        {
            ReportMessage($"无法登录 {role}：{RestrictedWorkspaceSwitchBlocker}");
            return RestrictedWorkspaceSwitchBlocker;
        }

        CurrentRole = role;
        ReportMessage($"已登录：{role}。");
        _ = RecordAsync("RoleLogin", $"{role} 已完成密码登录。");
        return null;
    }

    public string? CompletePasswordChange(string role, string currentPassword, string newPassword)
    {
        try
        {
            if (_accessControl is null) throw new InvalidOperationException("当前运行未启用本地账户控制。");
            if (!CanChangePassword(role)) throw new InvalidOperationException("当前身份无权修改该角色密码。");
            if (!_accessControl.Verify(CurrentRole, currentPassword))
                throw new InvalidOperationException("当前登录账户密码不正确。");
            _accessControl.ChangePassword(role, newPassword);
            ReportMessage($"{role} 密码已更新。");
            _ = RecordAsync("PasswordChanged", $"{CurrentRole} 已修改 {role} 密码。");
            return null;
        }
        catch (Exception error)
        {
            ReportMessage($"密码未修改：{error.Message}");
            return error.Message;
        }
    }

    internal void RequireEngineerAccess()
    {
        if (!IsEngineer && !IsAdministrator) throw new InvalidOperationException("需要设备工程师或维护管理员登录后才能执行此操作。");
    }

    internal void RequireAdministratorAccess()
    {
        if (!IsAdministrator) throw new InvalidOperationException("需要维护管理员登录后才能执行此操作。");
    }

    private void RequestRole(string role)
    {
        if (role == UserRoles.Operator)
        {
            CurrentRole = role;
            ReportMessage("已切换为演示操作员。");
            return;
        }

        if (role is not (UserRoles.Engineer or UserRoles.Administrator)) return;
        if (!CanEnterRestrictedWorkspace)
        {
            ReportMessage($"无法切换至 {role}：{RestrictedWorkspaceSwitchBlocker}");
            return;
        }
        if (AllowRestrictedWorkspaceNavigation)
        {
            // Explicit local configuration bypasses only the role login dialog. Engineering actions
            // remain behind the coordinator's device-state and motion-safety checks and are still audited.
            CurrentRole = role;
            ReportMessage($"已切换为 {role}（配置免登录）。");
            _ = RecordAsync("RoleLoginBypassed", $"{role} 由 allowRestrictedWorkspaceNavigation 放行，未显示登录页。");
            return;
        }
        if (_accessControl is null)
        {
            // Used only by existing non-UI tests that construct the view model without application services.
            CurrentRole = role;
            return;
        }
        PasswordRequired?.Invoke(role);
    }

    private void RequestPasswordChange(string role)
    {
        if (!CanChangePassword(role))
        {
            ReportMessage("当前身份无权修改该角色密码。");
            return;
        }
        PasswordChangeRequired?.Invoke(role);
    }

    private bool CanChangePassword(string role) =>
        (IsEngineer && role == UserRoles.Engineer) ||
        (IsAdministrator && role is UserRoles.Engineer or UserRoles.Administrator);

    internal async Task RecordAsync(string eventType, string summary)
    {
        await _maintenance.RecordAsync(eventType, Operator.StateText, summary, CancellationToken.None);
        await Maintenance.ReloadHistoryAsync();
    }
}
