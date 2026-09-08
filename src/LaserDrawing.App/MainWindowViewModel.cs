using System.Windows.Input;
using LaserDrawing.Application;

namespace LaserDrawing.App;

/// <summary>Composes role workspaces and coordinates navigation and shared UI notifications.</summary>
public sealed class MainWindowViewModel : ObservableViewModel
{
    private readonly MaintenanceService _maintenance;
    private string _currentRole = "演示操作员";

    public MainWindowViewModel(
        JobCoordinator coordinator,
        IArtworkImporter artworkImporter,
        JobPreparationService preparation,
        MaintenanceService? maintenance = null,
        MachineConfigurationSummary? machineOptions = null)
    {
        _maintenance = maintenance ?? new MaintenanceService();
        Operator = new OperatorViewModel(coordinator, artworkImporter, preparation, RecordAsync, machineOptions);
        Engineer = new EngineerViewModel(this, coordinator, machineOptions);
        Maintenance = new MaintenanceViewModel(this, _maintenance, machineOptions);
        Operator.PropertyChanged += (_, _) =>
        {
            Engineer.Refresh();
            Maintenance.Refresh();
        };
        SelectRoleCommand = new RelayCommand(value => CurrentRole = value as string ?? "演示操作员");
        EngineerCommand = new RelayCommand(_ => CurrentRole = "设备工程师");
    }

    public OperatorViewModel Operator { get; }
    public EngineerViewModel Engineer { get; }
    public MaintenanceViewModel Maintenance { get; }
    public ICommand SelectRoleCommand { get; }
    public ICommand EngineerCommand { get; }

    public string CurrentRole
    {
        get => _currentRole;
        set
        {
            if (!Set(ref _currentRole, value)) return;
            OnPropertyChanged(nameof(IsOperator));
            OnPropertyChanged(nameof(IsEngineer));
            OnPropertyChanged(nameof(IsAdministrator));
        }
    }

    public bool IsOperator => CurrentRole == "演示操作员";
    public bool IsEngineer => CurrentRole == "设备工程师";
    public bool IsAdministrator => CurrentRole == "维护管理员";
    public Task InitializeAsync() => Maintenance.InitializeAsync();

    internal void ReportMessage(string message) => Operator.ReportMessage(message);
    internal void NotifyDeviceProperties() => Operator.NotifyDeviceProperties();

    internal async Task RecordAsync(string eventType, string summary)
    {
        await _maintenance.RecordAsync(eventType, Operator.StateText, summary, CancellationToken.None);
        await Maintenance.ReloadHistoryAsync();
    }
}
