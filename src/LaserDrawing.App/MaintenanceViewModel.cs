using System.Windows.Input;
using LaserDrawing.Application;

namespace LaserDrawing.App;

public sealed class MaintenanceViewModel : ObservableViewModel
{
    private readonly MainWindowViewModel _owner;
    private readonly MaintenanceService _maintenance;
    private readonly MachineConfigurationSummary? _configuration;
    private string _administratorTab = "运行记录";
    private IReadOnlyList<RunRecord> _runRecords = [];

    public MaintenanceViewModel(
        MainWindowViewModel owner,
        MaintenanceService maintenance,
        MachineConfigurationSummary? configuration = null)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _maintenance = maintenance ?? throw new ArgumentNullException(nameof(maintenance));
        _configuration = configuration;

        AdministratorTabs = ["运行记录", "控制器信息", "通信统计", "配置备份"];
        SelectAdministratorTabCommand = new RelayCommand(value => AdministratorTab = value as string ?? "运行记录");
        ExportDiagnosticsCommand = new AsyncCommand(_ => ExportDiagnosticsAsync());
        BackupHistoryCommand = new AsyncCommand(_ => BackupHistoryAsync());
    }

    public IReadOnlyList<string> AdministratorTabs { get; }

    public ICommand SelectAdministratorTabCommand { get; }
    public ICommand ExportDiagnosticsCommand { get; }
    public ICommand BackupHistoryCommand { get; }

    public string AdministratorTab
    {
        get => _administratorTab;
        set
        {
            if (!Set(ref _administratorTab, value)) return;
            OnPropertyChanged(nameof(AdministratorTabDescription));
            OnPropertyChanged(nameof(AdministratorDetailRows));
            OnPropertyChanged(nameof(IsAdministratorRunRecords));
            OnPropertyChanged(nameof(IsAdministratorBackupTab));
            OnPropertyChanged(nameof(IsAdministratorLiveTab));
        }
    }

    public IReadOnlyList<RunRecord> RunRecords
    {
        get => _runRecords;
        private set
        {
            if (!Set(ref _runRecords, value)) return;
            OnPropertyChanged(nameof(RunRecordDisplays));
            OnPropertyChanged(nameof(AdministratorDetailRows));
        }
    }

    public bool IsAdministratorRunRecords => AdministratorTab == "运行记录";
    public bool IsAdministratorBackupTab => AdministratorTab == "配置备份";
    public bool IsAdministratorLiveTab => !IsAdministratorBackupTab;
    public IReadOnlyList<RunRecordDisplay> RunRecordDisplays => RunRecords.Select(record => new RunRecordDisplay(record)).ToArray();

    public string AdministratorTabDescription => AdministratorTab switch
    {
        "运行记录" => "本机 SQLite 中真实记录的连接、预检、启动、暂停、停止和诊断事件。",
        "控制器信息" => "仅显示从 machine.json 和已连接控制器读回的身份、轴、缓冲与 TTL 信息。",
        "通信统计" => "显示可核验的当前通信/作业状态；不以演示数据伪造心跳、包数或重连次数。",
        "配置备份" => "备份本机 SQLite 运行记录并保留原始日志；诊断摘要仅包含当前状态文本。",
        _ => "维护页面状态未知。"
    };

    public IReadOnlyList<AdministratorDetailRow> AdministratorDetailRows => AdministratorTab switch
    {
        "运行记录" =>
        [
            new("记录条数", $"当前显示 {RunRecords.Count} 条", "本机 SQLite"),
            new("当前作业", _owner.Operator.StateText, "实际协调器状态"),
            new("最新控制器状态", _owner.Operator.ConnectionText, "实际连接结果"),
            new("打开方式", "列表展示最近 20 条", "诊断与备份事件同样可追溯")
        ],
        "控制器信息" =>
        [
            new("控制器", _owner.Operator.ControllerText, "已连接身份或配置等待状态"),
            new("固件", _configuration?.Firmware ?? "未配置", "控制器探测记录"),
            new("轴 / 缓冲", IsConnectedConfiguration ? $"X/A/B={_configuration!.XAxis}/{_configuration.AAxis}/{_configuration.BAxis} · {_owner.Operator.EffectiveBufferCapacity} 项" : "未配置", "machine.json 与实际身份"),
            new("TTL", _owner.Operator.LaserText, "实际输出读回")
        ],
        "通信统计" =>
        [
            new("链路状态", _owner.Operator.ConnectionText, "最后一次实际连接/读取结果"),
            new("运动状态", _owner.Operator.StateText, "协调器状态机"),
            new("缓冲状态", _owner.Operator.BufferText, "实际控制器快照"),
            new("通信计数", "未配置", "控制器 SDK 未提供可核验包数/重连计数，因此不显示模拟指标")
        ],
        "配置备份" =>
        [
            new("运行记录数据库", _maintenance.HistoryAvailable ? "已配置" : "未配置", "SQLite 本地持久化"),
            new("备份操作", "可用", "创建 SQLite 备份，不操作设备"),
            new("诊断包", _maintenance.DiagnosticsAvailable ? "可导出" : "未配置", "脱敏 JSON 摘要"),
            new("真实机器配置", IsConnectedConfiguration ? "已加载（不在备份中导出）" : "未配置", "避免泄露控制器连接信息")
        ],
        _ => []
    };

    public async Task InitializeAsync()
    {
        try { RunRecords = await _maintenance.GetRecentAsync(CancellationToken.None); }
        catch (Exception ex) { _owner.ReportMessage($"运行记录数据库不可用：{ex.Message}"); }
        finally { Refresh(); }
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(AdministratorDetailRows));
        OnPropertyChanged(nameof(AdministratorTabDescription));
    }

    private bool IsConnectedConfiguration => _configuration is { IsConnectionConfigured: true };

    private async Task ExportDiagnosticsAsync()
    {
        if (!_maintenance.DiagnosticsAvailable)
        {
            _owner.ReportMessage("当前部署未配置诊断存储位置。");
            return;
        }

        try
        {
            var path = await _maintenance.ExportDiagnosticsAsync(DiagnosticValues(), _owner.Operator.StateText, CancellationToken.None);
            _owner.ReportMessage($"已导出诊断包：{path}");
            await ReloadHistoryAsync();
        }
        catch (Exception ex) { _owner.ReportMessage($"导出诊断包失败：{ex.Message}"); }
        finally { Refresh(); }
    }

    private async Task BackupHistoryAsync()
    {
        if (!_maintenance.HistoryAvailable)
        {
            _owner.ReportMessage("当前部署未配置运行记录数据库。");
            return;
        }

        try
        {
            var path = await _maintenance.BackupHistoryAsync(_owner.Operator.StateText, CancellationToken.None);
            _owner.ReportMessage($"已创建运行记录备份：{path}");
            await ReloadHistoryAsync();
        }
        catch (Exception ex) { _owner.ReportMessage($"创建运行记录备份失败：{ex.Message}"); }
        finally { Refresh(); }
    }

    private IReadOnlyDictionary<string, string> DiagnosticValues() => new Dictionary<string, string>
    {
        ["controller"] = _owner.Operator.ControllerText,
        ["connection"] = _owner.Operator.ConnectionText,
        ["coordinates"] = _owner.Operator.CoordinateText,
        ["homing"] = _owner.Operator.HomeText,
        ["buffer"] = _owner.Operator.BufferText,
        ["ttl"] = _owner.Operator.LaserText,
        ["jobState"] = _owner.Operator.StateText
    };

    internal async Task ReloadHistoryAsync()
    {
        try { RunRecords = await _maintenance.GetRecentAsync(CancellationToken.None); }
        catch { /* A history refresh must not change the completed maintenance operation. */ }
    }
}
