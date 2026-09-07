using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows;
using System.Windows.Media;
using LaserDrawing.Application;
using LaserDrawing.Device;
using LaserDrawing.Domain;
using LaserDrawing.Diagnostics;
using LaserDrawing.Import;
using LaserDrawing.Persistence;
using LaserDrawing.Device.ZMotion;

namespace LaserDrawing.App;

public sealed record PatternCard(string Id, string Name, string Icon, string Size, string Duration, string Recipe, IReadOnlyList<PaperPoint> Points);
public sealed record RecipeCard(string Name, string Version, string DrawingSpeed, string SegmentTolerance);
public sealed record EngineerDetailRow(string Label, string Value, string Hint);
public sealed record AdministratorDetailRow(string Label, string Value, string Hint);

public sealed class MainWindowViewModel : INotifyPropertyChanged
{
    private readonly JobCoordinator _coordinator;
    private readonly IArtworkImporter _artworkImporter;
    private readonly IRunHistoryStore? _runHistory;
    private readonly DiagnosticBundleWriter? _diagnosticBundleWriter;
    private readonly string? _dataDirectory;
    private readonly IKinematicsModel? _kinematics;
    private readonly ZMotionOptions? _machineOptions;
    private readonly SynchronizationContext? _uiContext;
    private string _paperDistance = "1000.00", _width = "800.00", _height = "600.00", _centerX = "0.00", _verticalOffset = "0.00";
    private string _selectedRecipeName = "演示", _drawingSpeed = "120.00", _segmentTolerance = "0.20";
    private string _currentRole = "演示操作员", _patternSource = "内置图案", _engineerTab = "轴状态", _adminTab = "运行记录", _message = "";
    private int _currentStep = 1;
    private bool _operatorConfirmed, _canStart, _hasPrechecked;
    private long _precheckVersion;
    private CancellationTokenSource? _precheckCancellation;
    private CancellationTokenSource? _importCancellation;
    private PatternCard? _selectedPattern;
    private IReadOnlyList<string> _failures = [];
    private PlanSnapshot? _plan;
    private ArtworkLayoutResult? _preparedLayout;
    private ArtworkDocument? _customArtwork;
    private PointCollection _previewPoints = [];
    private Geometry _previewGeometry = Geometry.Empty;
    private IReadOnlyList<RunRecord> _runRecords = [];

    public MainWindowViewModel(
        JobCoordinator coordinator,
        IArtworkImporter? artworkImporter = null,
        IRunHistoryStore? runHistory = null,
        DiagnosticBundleWriter? diagnosticBundleWriter = null,
        string? dataDirectory = null,
        IKinematicsModel? kinematics = null,
        ZMotionOptions? machineOptions = null)
    {
        _coordinator = coordinator;
        _artworkImporter = artworkImporter ?? new ArtworkImportService();
        _runHistory = runHistory;
        _diagnosticBundleWriter = diagnosticBundleWriter;
        _dataDirectory = dataDirectory;
        _kinematics = kinematics;
        _machineOptions = machineOptions;
        _uiContext = SynchronizationContext.Current;
        _coordinator.StateChanged += (_, _) =>
        {
            OnUiThread(() =>
            {
                OnPropertyChanged(nameof(StateText));
                OnPropertyChanged(nameof(ExecutionProgressText));
                if (_coordinator.State is JobState.Unknown or JobState.FaultLocked) InvalidatePrecheck();
                NotifyDeviceProperties();
            });
        };

        Patterns =
        [
            new("star", "五角星", "☆", "420 × 400 mm", "2 分 40 秒", "演示", Star()),
            new("lotus", "莲花", "✿", "500 × 500 mm", "3 分 10 秒", "精细", Lotus()),
            new("spiral", "旋涡", "◎", "460 × 460 mm", "2 分 55 秒", "演示", Spiral()),
            new("heart", "爱心", "♡", "460 × 420 mm", "2 分 48 秒", "演示", Heart()),
            new("snowflake", "雪花", "❄", "520 × 520 mm", "3 分 25 秒", "精细", Snowflake())
        ];
        Recipes =
        [
            new("演示", "demo-approved-v1", "120.00", "0.20"),
            new("精细", "precision-approved-v1", "80.00", "0.10"),
            new("快速", "fast-approved-v1", "180.00", "0.35")
        ];
        EngineerTabs = ["轴状态", "轴设置", "伺服回零", "手动动作", "软限位", "机构标定", "工艺配方", "激光控制"];
        AdministratorTabs = ["运行记录", "控制器信息", "通信统计", "配置备份"];
        SelectedPattern = Patterns[0];
        UpdatePreview(SelectedPattern.Points);

        ConnectCommand = new AsyncCommand(_ => ConnectAsync());
        SelectRoleCommand = new RelayCommand(value => CurrentRole = value as string ?? "演示操作员");
        SelectPatternCommand = new RelayCommand(value =>
        {
            if (value is not PatternCard pattern) return;
            CancelPendingImport();
            SelectedPattern = pattern;
            PatternSource = "内置图案";
            ApplyRecipe(pattern.Recipe);
            CurrentStep = 1;
        });
        SelectPatternSourceCommand = new RelayCommand(value =>
        {
            CancelPendingImport();
            PatternSource = value as string ?? "内置图案";
        });
        SelectEngineerTabCommand = new RelayCommand(value => EngineerTab = value as string ?? "轴状态");
        SelectRecipeCommand = new RelayCommand(value => ApplyRecipe(value as string ?? "演示"));
        SelectAdministratorTabCommand = new RelayCommand(value => AdministratorTab = value as string ?? "运行记录");
        EngineerCommand = new RelayCommand(_ => CurrentRole = "设备工程师");
        PrecheckCommand = new AsyncCommand(_ => PrecheckAsync());
        StartCommand = new AsyncCommand(_ => StartAsync(), _ => CanStart);
        StopCommand = new AsyncCommand(_ => StopAsync());
        PauseCommand = new AsyncCommand(_ => PauseAsync(), _ => CanPause);
        RefreshCommand = new AsyncCommand(_ => RefreshAsync());
        ExportDiagnosticsCommand = new AsyncCommand(_ => ExportDiagnosticsAsync());
        BackupHistoryCommand = new AsyncCommand(_ => BackupHistoryAsync());
        HomeAxisCommand = new AsyncCommand(value => StartHomingAsync(ParseEngineeringAxis(value)));
        ApplyAxisProfileCommand = new AsyncCommand(value => ApplyAxisProfileAsync(ParseEngineeringAxis(value)));
        JogAxisCommand = new AsyncCommand(value => StartJogAsync(value as string ?? ""));
        StopEngineeringAxisCommand = new AsyncCommand(value => StopEngineeringAxisAsync(ParseEngineeringAxis(value)));
        NotifyCommand = new RelayCommand(value => Message = value as string ?? "操作已完成");
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<PatternCard> Patterns { get; }
    public IReadOnlyList<RecipeCard> Recipes { get; }
    public IReadOnlyList<string> EngineerTabs { get; }
    public IReadOnlyList<string> AdministratorTabs { get; }
    public ICommand ConnectCommand { get; }
    public ICommand SelectRoleCommand { get; }
    public ICommand SelectPatternCommand { get; }
    public ICommand SelectPatternSourceCommand { get; }
    public ICommand SelectEngineerTabCommand { get; }
    public ICommand SelectRecipeCommand { get; }
    public ICommand SelectAdministratorTabCommand { get; }
    public ICommand EngineerCommand { get; }
    public ICommand PrecheckCommand { get; }
    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand PauseCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand ExportDiagnosticsCommand { get; }
    public ICommand BackupHistoryCommand { get; }
    public ICommand HomeAxisCommand { get; }
    public ICommand ApplyAxisProfileCommand { get; }
    public ICommand JogAxisCommand { get; }
    public ICommand StopEngineeringAxisCommand { get; }
    public ICommand NotifyCommand { get; }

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
    public bool IsConnected => _coordinator.State is not (JobState.Unknown or JobState.Offline or JobState.ConnectedUnverified) &&
        _coordinator.LatestSnapshot?.Connection == ConnectionState.Connected;
    public Brush ConnectionBrush => IsConnected ? Brushes.SeaGreen : Brushes.SlateGray;
    public string ConnectionText => IsConnected ? "真实设备已连接" : "未连接真实设备";
    public string ControllerText => _coordinator.Identity?.ControllerModel ?? "等待 machine.json 配置";
    public string CoordinateText => _coordinator.LatestSnapshot is { } snapshot
        ? $"X {snapshot.X.Position.X.Value:F2} mm · A {snapshot.A.Position.A.Value:F2}° · B {snapshot.B.Position.B.Value:F2}°"
        : "状态未知";
    public string HomeText => _coordinator.LatestSnapshot is { } snapshot
        ? snapshot.X.Homed && snapshot.A.Homed && snapshot.B.Homed ? "X / A / B 已确认" : "未确认"
        : "状态未知";
    public string LaserText => _coordinator.LatestSnapshot?.Laser switch
    {
        OutputState.Off => "输出已确认关闭",
        OutputState.On => "输出开启",
        _ => "状态未知"
    };
    public string BufferText => _coordinator.LatestSnapshot is { } snapshot
        ? snapshot.Buffer.IsEmpty ? $"空 · 容量 {snapshot.Buffer.Capacity}" : $"占用 {snapshot.Buffer.AcceptedItems} 项"
        : "状态未知";
    public string XAxisPosition => _coordinator.LatestSnapshot is { } snapshot ? $"{snapshot.X.Position.X.Value:+0.00;-0.00;0.00} mm" : "状态未知";
    public string AAxisPosition => _coordinator.LatestSnapshot is { } snapshot ? $"{snapshot.A.Position.A.Value:+0.00;-0.00;0.00} °" : "状态未知";
    public string BAxisPosition => _coordinator.LatestSnapshot is { } snapshot ? $"{snapshot.B.Position.B.Value:+0.00;-0.00;0.00} °" : "状态未知";
    public string XAxisStatus => AxisStatus(_coordinator.LatestSnapshot?.X);
    public string AAxisStatus => AxisStatus(_coordinator.LatestSnapshot?.A);
    public string BAxisStatus => AxisStatus(_coordinator.LatestSnapshot?.B);
    public string XAxisInputs => AxisInputsText(_coordinator.LatestSnapshot?.X.Inputs);
    public string AAxisInputs => AxisInputsText(_coordinator.LatestSnapshot?.A.Inputs);
    public string BAxisInputs => AxisInputsText(_coordinator.LatestSnapshot?.B.Inputs);
    public string StateText => _coordinator.State switch
    {
        JobState.Offline => "未连接",
        JobState.ConnectedUnverified => "正在连接",
        JobState.Ready => "就绪",
        JobState.Prechecking => "预检中",
        JobState.Preloading => "预加载中",
        JobState.Running => "运行中",
        JobState.Stopping => "停止中",
        JobState.Paused => "已暂停",
        JobState.FaultLocked => "故障锁定",
        JobState.Unknown => "状态未知",
        JobState.Completed => "已完成",
        _ => _coordinator.State.ToString()
    };
    public bool CanPause => _coordinator.State == JobState.Running;
    public string ExecutionProgressText => _coordinator.TotalBlockCount == 0 ? "尚无执行记录" :
        $"缓冲块 {_coordinator.CompletedBlockCount} / {_coordinator.TotalBlockCount} 已完成";

    public string PatternSource
    {
        get => _patternSource;
        set
        {
            if (!Set(ref _patternSource, value)) return;
            CancelPendingImport();
            UpdatePreview(CurrentArtwork());
            NotifyArtworkProperties();
            InvalidatePrecheck();
        }
    }
    public string EngineerTab
    {
        get => _engineerTab;
        set
        {
            if (!Set(ref _engineerTab, value)) return;
            OnPropertyChanged(nameof(EngineerTabDescription));
            OnPropertyChanged(nameof(EngineerConfigurationTitle));
            OnPropertyChanged(nameof(EngineerConfigurationText));
            OnPropertyChanged(nameof(EngineerDetailRows));
        }
    }
    public string AdministratorTab
    {
        get => _adminTab;
        set
        {
            if (!Set(ref _adminTab, value)) return;
            OnPropertyChanged(nameof(AdministratorTabDescription));
            OnPropertyChanged(nameof(AdministratorDetailRows));
            OnPropertyChanged(nameof(IsAdministratorRunRecords));
        }
    }
    public string Message { get => _message; private set => Set(ref _message, value); }
    public int CurrentStep { get => _currentStep; private set => Set(ref _currentStep, value); }
    public bool HasPrechecked { get => _hasPrechecked; private set => Set(ref _hasPrechecked, value); }
    public string PaperDistance { get => _paperDistance; set { if (Set(ref _paperDistance, value)) AdvanceToPaperStep(); } }
    public string Width { get => _width; set { if (Set(ref _width, value)) AdvanceToPaperStep(); } }
    public string Height { get => _height; set { if (Set(ref _height, value)) AdvanceToPaperStep(); } }
    public string CenterX { get => _centerX; set { if (Set(ref _centerX, value)) AdvanceToPaperStep(); } }
    public string VerticalOffset { get => _verticalOffset; set { if (Set(ref _verticalOffset, value)) AdvanceToPaperStep(); } }
    public string SelectedRecipeName { get => _selectedRecipeName; private set => Set(ref _selectedRecipeName, value); }
    public string DrawingSpeed
    {
        get => _drawingSpeed;
        set
        {
            if (!Set(ref _drawingSpeed, value)) return;
            InvalidatePrecheck();
            NotifyArtworkProperties();
            OnPropertyChanged(nameof(CurrentRecipe));
            OnPropertyChanged(nameof(EngineerConfigurationText));
        }
    }
    public string SegmentTolerance
    {
        get => _segmentTolerance;
        set
        {
            if (!Set(ref _segmentTolerance, value)) return;
            InvalidatePrecheck();
            OnPropertyChanged(nameof(CurrentRecipe));
            OnPropertyChanged(nameof(EngineerConfigurationText));
        }
    }
    public bool OperatorConfirmed
    {
        get => _operatorConfirmed;
        set
        {
            if (!Set(ref _operatorConfirmed, value)) return;
            InvalidatePrecheck();
        }
    }
    public bool CanStart
    {
        get => _canStart;
        private set
        {
            if (!Set(ref _canStart, value)) return;
            NotifyCommandState();
        }
    }
    public PatternCard? SelectedPattern
    {
        get => _selectedPattern;
        set
        {
            if (!Set(ref _selectedPattern, value)) return;
            CancelPendingImport();
            if (PatternSource == "内置图案") UpdatePreview(value?.Points ?? []);
            NotifyArtworkProperties();
            InvalidatePrecheck();
        }
    }
    public IReadOnlyList<string> Failures { get => _failures; private set => Set(ref _failures, value); }
    public PointCollection PreviewPoints { get => _previewPoints; private set => Set(ref _previewPoints, value); }
    public Geometry PreviewGeometry { get => _previewGeometry; private set => Set(ref _previewGeometry, value); }
    public string DrawingName => PatternSource == "自定义图案" ? _customArtwork?.SourceName ?? "尚未导入" : SelectedPattern?.Name ?? "未选择";
    public string DrawingSize => TryGetLaidOutArtwork(out var artwork, out _)
        ? DescribeDimensions(artwork)
        : PatternSource == "自定义图案" ? "等待有效 DXF 与纸面参数" : "纸面参数无效";
    public string TheoreticalDrawingDuration => TryGetLaidOutArtwork(out var artwork, out _) && CurrentRecipe.Validate().Count == 0
        ? $"理论绘制时长 {FormatDuration(PathLength(artwork) / CurrentRecipe.DrawingSpeedMmPerSecond)}（按 {CurrentRecipe.DrawingSpeedMmPerSecond:F2} mm/s）"
        : "理论绘制时长待纸面与配方参数有效后计算";
    public bool IsImporting => _importCancellation is not null;
    public string ImportStatus => IsImporting ? "正在读取并解析 CAD 图案…" : _customArtwork is null ? "可导入 ASCII DXF；DWG 需已批准的解析适配器。" :
        _customArtwork.IsUsable ? $"已加载 {_customArtwork.SourceName}，{_customArtwork.Points.Count} 个可规划轨迹点。" :
        string.Join(" ", _customArtwork.Issues.Select(issue => issue.Message));
    public IReadOnlyList<string> ImportIssues => _customArtwork?.Issues.Select(issue => $"[{issue.Code}] {issue.Message}").ToArray() ?? [];
    public IReadOnlyList<RunRecord> RunRecords
    {
        get => _runRecords;
        private set
        {
            if (!Set(ref _runRecords, value)) return;
            OnPropertyChanged(nameof(AdministratorDetailRows));
        }
    }
    public bool IsAdministratorRunRecords => AdministratorTab == "运行记录";
    public string AdministratorTabDescription => AdministratorTab switch
    {
        "运行记录" => "本机 SQLite 中真实记录的连接、预检、启动、暂停、停止和诊断事件。",
        "控制器信息" => "仅显示从 machine.json 和已连接控制器读回的身份、轴、缓冲与 TTL 信息。",
        "通信统计" => "显示可核验的当前通信/作业状态；不以演示数据伪造心跳、包数或重连次数。",
        "配置备份" => "备份本机 SQLite 运行记录；控制器 IP、DLL 路径和密码不会写入诊断摘要。",
        _ => "维护页面状态未知。"
    };
    public IReadOnlyList<AdministratorDetailRow> AdministratorDetailRows => AdministratorTab switch
    {
        "运行记录" =>
        [
            new("记录条数", $"当前显示 {RunRecords.Count} 条", "本机 SQLite"),
            new("当前作业", StateText, "实际协调器状态"),
            new("最新控制器状态", ConnectionText, "实际连接结果"),
            new("打开方式", "列表展示最近 20 条", "诊断与备份事件同样可追溯")
        ],
        "控制器信息" =>
        [
            new("控制器", ControllerText, "已连接身份或配置等待状态"),
            new("固件", _machineOptions?.Firmware ?? "未配置", "P0 探测记录"),
            new("轴 / 缓冲", _machineOptions is { IsConnectionConfigured: true } options ? $"X/A/B={options.XAxis}/{options.AAxis}/{options.BAxis} · {EffectiveBufferCapacity} 项" : "未配置", "machine.json 与实际身份"),
            new("TTL", LaserText, "实际输出读回")
        ],
        "通信统计" =>
        [
            new("链路状态", ConnectionText, "最后一次实际连接/读取结果"),
            new("运动状态", StateText, "协调器状态机"),
            new("缓冲状态", BufferText, "实际控制器快照"),
            new("通信计数", "未配置", "控制器 SDK 未提供可核验包数/重连计数，因此不显示模拟指标")
        ],
        "配置备份" =>
        [
            new("运行记录数据库", _runHistory is null ? "未配置" : "已配置", "SQLite 本地持久化"),
            new("备份操作", "可用", "创建 SQLite 备份，不操作设备"),
            new("诊断包", _diagnosticBundleWriter is null ? "未配置" : "可导出", "脱敏 JSON 摘要"),
            new("真实机器配置", _machineOptions is { IsConnectionConfigured: true } ? "已加载（不在备份中导出）" : "未配置", "避免泄露控制器连接信息")
        ],
        _ => []
    };
    public string EngineerTabDescription => EngineerTab switch
    {
        "轴状态" => "实时读取 X/A/B 伺服位置、回零、报警与运动状态；不从演示数据伪造状态。",
        "轴设置" => "只显示加载的机器配置与实际通信结果；参数写入需经 P0 冻结厂商 API 语义后开放。",
        "伺服回零" => "回零状态由伺服状态位读回；尚未确认回零指令与状态位之前不下发动作。",
        "手动动作" => "点动属于高风险运动。未获设备行程、速度和停止语义批准时保持锁定。",
        "软限位" => "规划使用已批准的软限位；未加载批准标定时不会生成真实运动轨迹。",
        "机构标定" => "纸面 U/V 到 X/A/B 的映射仅接受经 P0 批准且可逆的标定版本。",
        "工艺配方" => "此处修改会进入预检与轨迹规划；重新预检后才可用于真实任务。",
        "激光控制" => "TTL 状态从控制器输出读回；软件停止始终优先请求关闭 TTL。",
        _ => "工程页状态未知。"
    };
    public string EngineerConfigurationTitle => EngineerTab switch
    {
        "工艺配方" => "当前参与规划的配方",
        "激光控制" => "加载的 TTL 配置与读回状态",
        "机构标定" => "加载的机构标定",
        _ => "真实设备与 P0 配置"
    };
    public string EngineerConfigurationText => EngineerTab switch
    {
        "工艺配方" => $"{SelectedRecipeName} · {CurrentRecipe.Version} · {DrawingSpeed} mm/s · 容差 {SegmentTolerance} mm · 缓冲 {EffectiveBufferCapacity} 项",
        "激光控制" => _machineOptions is null ? $"未加载 machine.json；输出读回：{LaserText}" : $"输出 {_machineOptions.LaserOutput} · {(_machineOptions.LaserActiveHigh ? "高电平有效" : "低电平有效")} · 读回：{LaserText}",
        "机构标定" => _kinematics is null ? "未加载经 P0 批准的机构标定；真实轨迹规划保持锁定。" : $"版本 {_kinematics.ModelVersion} · 已加载并用于预检与轨迹规划。",
        _ => _machineOptions is null
            ? "未加载 machine.json；无法连接或下发真实设备动作。"
            : !_machineOptions.IsConnectionConfigured
                ? "machine.json 未提供有效的控制器 IP 和厂商 DLL 路径；真实连接保持锁定。"
                : $"{_machineOptions.ControllerModel} · X/A/B 轴 {_machineOptions.XAxis}/{_machineOptions.AAxis}/{_machineOptions.BAxis} · P0 运动放行：{(_machineOptions.MotionCommandsApproved ? "已配置（仍需全部语义校验）" : "未放行")}"
    };
    public int EffectiveBufferCapacity => _coordinator.Identity?.BufferCapacity ?? _machineOptions?.BufferCapacity ?? 512;
    public Recipe CurrentRecipe => new(Recipes.First(recipe => recipe.Name == SelectedRecipeName).Version, ParseRecipeValue(DrawingSpeed), ParseRecipeValue(SegmentTolerance), EffectiveBufferCapacity);
    public IReadOnlyList<EngineerDetailRow> EngineerDetailRows => EngineerTab switch
    {
        "轴状态" =>
        [
            new("X 轴", $"{XAxisPosition} · {XAxisStatus}", XAxisInputs),
            new("A 轴", $"{AAxisPosition} · {AAxisStatus}", AAxisInputs),
            new("B 轴", $"{BAxisPosition} · {BAxisStatus}", BAxisInputs),
            new("运动缓冲", BufferText, "实际控制器快照")
        ],
        "轴设置" =>
        [
            new("控制器", _machineOptions?.ControllerModel ?? "未加载", "来自 machine.json"),
            new("轴映射", _machineOptions is { IsConnectionConfigured: true } options ? $"X={options.XAxis}，A={options.AAxis}，B={options.BAxis}" : "未配置", "仅展示已加载配置，不伪造驱动参数"),
            new("固件", _machineOptions?.Firmware ?? "未配置", "P0 探测记录"),
            new("参数写入", "锁定", "等待厂商参数读写 API 与 P0 语义确认")
        ],
        "伺服回零" =>
        [
            new("X 轴回零", XAxisStatus, "状态位实时读回"),
            new("A 轴回零", AAxisStatus, "状态位实时读回"),
            new("B 轴回零", BAxisStatus, "状态位实时读回"),
            new("回零状态位", _machineOptions is { HomedStatusMask: not 0 } options ? $"0x{options.HomedStatusMask:X}" : "未配置", "未确认时拒绝下发回零")
        ],
        "手动动作" =>
        [
            new("设备状态", StateText, "实时作业状态"),
            new("点动", "锁定", "需固定安全速度、行程与松手停止语义"),
            new("当前坐标", CoordinateText, "实际控制器快照"),
            new("软件停止", "可用", "关闭 TTL 并取消/清空运动缓冲；不替代急停")
        ],
        "软限位" =>
        [
            new("X 轴规划限位", "-500.00 ~ +500.00 mm", "当前安全规划边界"),
            new("A 轴规划限位", "-90.00 ~ +90.00 °", "当前安全规划边界"),
            new("B 轴规划限位", "-60.00 ~ +60.00 °", "当前安全规划边界"),
            new("设备写入", "锁定", "需 P0 确认厂商软限位参数语义")
        ],
        "机构标定" =>
        [
            new("标定版本", _kinematics?.ModelVersion ?? "未加载", "仅接受 P0 批准的可逆映射"),
            new("规划状态", _kinematics is null ? "锁定" : "可用于预检", "纸面 U/V 映射至 X/A/B"),
            new("纸面距离", $"{PaperDistance} mm", "进入实际预检"),
            new("机构写入", "锁定", "标定文件需经 P0 签署后重新加载")
        ],
        "工艺配方" =>
        [
            new("当前配方", SelectedRecipeName, CurrentRecipe.Version),
            new("绘制速度", $"{DrawingSpeed} mm/s", "实际进入轨迹估时和预检"),
            new("线段容差", $"{SegmentTolerance} mm", "实际进入预检"),
            new("缓冲容量", $"{EffectiveBufferCapacity} 项", "来自已连接控制器或受控配置")
        ],
        "激光控制" =>
        [
            new("TTL 输出", _machineOptions is { IsConnectionConfigured: true } options ? $"输出 {options.LaserOutput}" : "未配置", "来自 machine.json"),
            new("有效电平", _machineOptions is { LaserActiveHigh: true } ? "高电平有效" : "低电平有效", "来自 machine.json"),
            new("实际读回", LaserText, "控制器数字输出读回"),
            new("手动开光", "锁定", "仅作业计划可按轮廓受控切换 TTL")
        ],
        _ => []
    };

    public async Task InitializeAsync()
    {
        if (_runHistory is null) return;
        try { RunRecords = await _runHistory.GetRecentAsync(20, CancellationToken.None); }
        catch (Exception ex) { Message = $"运行记录数据库不可用：{ex.Message}"; }
    }

    public async Task ImportCadAsync(string path, CancellationToken cancellationToken = default)
    {
        CancelPendingImport();
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _importCancellation = operation;
        InvalidatePrecheck();
        OnPropertyChanged(nameof(IsImporting));
        OnPropertyChanged(nameof(ImportStatus));
        Message = "正在读取并解析 CAD 图案…";
        try
        {
            var artwork = await Task.Run(() => _artworkImporter.ImportAsync(path, operation.Token), operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_importCancellation, operation)) return;
            _importCancellation = null;
            _customArtwork = artwork;
            PatternSource = "自定义图案";
            UpdatePreview(CurrentArtwork());
            NotifyArtworkProperties();
            OnPropertyChanged(nameof(ImportIssues));
            InvalidatePrecheck();
            Message = artwork.IsUsable ? $"已导入 {artwork.SourceName}；请进入预检。" : $"导入失败：{ImportStatus}";
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            if (ReferenceEquals(_importCancellation, operation)) Message = "CAD 导入已取消。";
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_importCancellation, operation)) Message = $"导入失败：{ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_importCancellation, operation)) _importCancellation = null;
            OnPropertyChanged(nameof(IsImporting));
            OnPropertyChanged(nameof(ImportStatus));
        }
    }

    private void CancelPendingImport()
    {
        var pending = _importCancellation;
        _importCancellation = null;
        pending?.Cancel();
        if (pending is not null)
        {
            Message = "CAD 导入已取消。";
            OnPropertyChanged(nameof(IsImporting));
            OnPropertyChanged(nameof(ImportStatus));
        }
    }

    private async Task ConnectAsync()
    {
        try
        {
            await _coordinator.ConnectAsync(CancellationToken.None);
            Message = $"真实控制器已连接：{_coordinator.Identity?.ControllerModel}，固件 {_coordinator.Identity?.Firmware}";
            await RecordAsync("Connected", Message);
        }
        catch (Exception ex)
        {
            Message = $"真实设备连接失败：{ex.Message}";
        }
        finally { NotifyDeviceProperties(); }
    }

    private async Task PrecheckAsync()
    {
        var version = _precheckVersion;
        using var operation = new CancellationTokenSource();
        _precheckCancellation = operation;
        HasPrechecked = false;
        CanStart = false;
        Failures = [];
        try
        {
            if (IsImporting) throw new InvalidOperationException("CAD 正在导入，请等待导入完成后再预检。");
            var artwork = CurrentArtwork();
            if (artwork.Count == 0 || artwork.Any(contour => contour.Count < 2))
                throw new InvalidOperationException("请选择内置图案，或导入至少含两个有效轨迹点的 DXF 文件。");
            if (_kinematics is null)
                throw new InvalidOperationException("未加载经 P0 批准的机构标定；machine.json 配置完成前不允许规划或真实运动。" );
            var setup = BuildSetup();
            var recipe = Recipe();
            var source = PatternSource == "自定义图案" ? _customArtwork! : new ArtworkDocument("内置图案", artwork, []);
            var confirmed = OperatorConfirmed;
            var prepared = await Task.Run(() => new ArtworkPlanningService().Prepare(source, setup, recipe, _kinematics, operation.Token), operation.Token);
            if (version != _precheckVersion) return;
            var plan = prepared.Plan;
            var result = await _coordinator.CheckAsync(setup, recipe, plan, confirmed, CancellationToken.None);
            if (version != _precheckVersion) return;
            _plan = plan;
            _preparedLayout = prepared.Layout;
            if (PatternSource == "自定义图案")
            {
                _customArtwork = prepared.Artwork;
                OnPropertyChanged(nameof(ImportStatus));
                OnPropertyChanged(nameof(ImportIssues));
            }
            UpdatePreview(prepared.Layout.Contours);
            NotifyArtworkProperties();
            Failures = result.Failures;
            CanStart = result.Passed;
            HasPrechecked = true;
            CurrentStep = 3;
            Message = result.Passed ? "预检通过：可以开始本次演示" : $"预检未通过：{result.Failures.FirstOrDefault() ?? "请检查参数"}";
        }
        catch (Exception ex)
        {
            if (version != _precheckVersion) return;
            _plan = null;
            Failures = [ex.Message];
            CanStart = false;
            HasPrechecked = true;
            CurrentStep = 3;
            Message = $"预检未通过：{ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_precheckCancellation, operation)) _precheckCancellation = null;
        }
    }

    private async Task RefreshAsync()
    {
        try
        {
            var snapshot = await _coordinator.RefreshAsync(CancellationToken.None);
            Message = $"已读取真实设备快照：{snapshot.CapturedAt:HH:mm:ss}";
        }
        catch (Exception ex) { Message = $"读取真实设备状态失败：{ex.Message}"; }
        finally { NotifyDeviceProperties(); }
    }

    private async Task StartAsync()
    {
        if (!CanStart || _plan is null) return;
        CanStart = false;
        try
        {
            var result = await _coordinator.StartAsync(BuildSetup(), Recipe(), _plan, OperatorConfirmed, CancellationToken.None);
            Failures = result.Failures;
            CanStart = false;
            Message = result.Passed ? "演示已开始：控制器正在执行受控轨迹" : $"无法启动：{result.Failures.FirstOrDefault() ?? "状态不满足"}";
            await RecordAsync(result.Passed ? "Started" : "StartRejected", Message);
        }
        catch (Exception ex)
        {
            Message = $"启动未确认：{ex.Message}";
            await RecordAsync("StartFailed", Message);
        }
    }

    private async Task StopAsync()
    {
        try
        {
            await _coordinator.StopAsync(CancellationToken.None);
            CanStart = false;
            if (_coordinator.State == JobState.Ready && _coordinator.LatestSnapshot is { Connection: ConnectionState.Connected, Laser: OutputState.Off, Buffer.IsEmpty: true })
            {
                Message = "已确认软件停止：TTL 已关闭，运动缓冲已清空。";
                await RecordAsync("Stopped", Message);
            }
            else
            {
                Message = "软件停止状态未知；未能确认 TTL 关闭和运动缓冲清空。";
                await RecordAsync("StopUnconfirmed", Message);
            }
        }
        catch (Exception ex)
        {
            Message = $"软件停止未确认：{ex.Message}";
            await RecordAsync("StopFailed", Message);
        }
        finally { NotifyDeviceProperties(); }
    }

    private async Task PauseAsync()
    {
        try
        {
            await _coordinator.PauseAsync(CancellationToken.None);
            Message = _coordinator.State == JobState.Paused
                ? "已暂停：TTL 已关闭，运动缓冲已清空。恢复前必须重新预检与规划。"
                : "暂停状态未能确认。";
            await RecordAsync(_coordinator.State == JobState.Paused ? "Paused" : "PauseUnconfirmed", Message);
        }
        catch (Exception ex)
        {
            Message = $"暂停未确认：{ex.Message}";
            await RecordAsync("PauseFailed", Message);
        }
        finally { NotifyDeviceProperties(); OnPropertyChanged(nameof(CanPause)); }
    }

    private async Task StartHomingAsync(EngineeringAxis axis)
    {
        try
        {
            await _coordinator.StartHomingAsync(axis, CancellationToken.None);
            Message = $"已向真实控制器下发 {axis} 轴回零命令；请等待状态位确认。";
            await RecordAsync("HomingStarted", Message);
        }
        catch (Exception ex)
        {
            Message = $"{axis} 轴回零被拒绝：{ex.Message}";
            await RecordAsync("HomingRejected", Message);
        }
        finally { NotifyDeviceProperties(); }
    }

    private async Task ApplyAxisProfileAsync(EngineeringAxis axis)
    {
        try
        {
            await _coordinator.ApplyAxisProfileAsync(axis, CancellationToken.None);
            Message = $"已将 {axis} 轴经 P0 批准的驱动参数和软限位写入真实控制器。";
            await RecordAsync("AxisProfileApplied", Message);
        }
        catch (Exception ex)
        {
            Message = $"{axis} 轴参数写入被拒绝：{ex.Message}";
            await RecordAsync("AxisProfileRejected", Message);
        }
        finally { NotifyDeviceProperties(); }
    }

    private async Task StartJogAsync(string parameter)
    {
        try
        {
            if (parameter.Length != 2 || parameter[1] is not ('+' or '-'))
                throw new InvalidOperationException("点动参数无效。");
            var axis = ParseEngineeringAxis(parameter[..1]);
            var direction = parameter[1] == '+' ? 1 : -1;
            await _coordinator.StartJogAsync(axis, direction, CancellationToken.None);
            Message = $"已向真实控制器下发 {axis} 轴 JOG{parameter[1]}；必须使用“停止该轴”结束点动。";
            await RecordAsync("JogStarted", Message);
        }
        catch (Exception ex)
        {
            Message = $"点动被拒绝：{ex.Message}";
            await RecordAsync("JogRejected", Message);
        }
        finally { NotifyDeviceProperties(); }
    }

    private async Task StopEngineeringAxisAsync(EngineeringAxis axis)
    {
        try
        {
            await _coordinator.StopAxisAsync(axis, CancellationToken.None);
            Message = $"已向真实控制器请求停止 {axis} 轴，并强制关闭 TTL。";
            await RecordAsync("EngineeringAxisStopped", Message);
        }
        catch (Exception ex)
        {
            Message = $"停止 {axis} 轴失败：{ex.Message}";
            await RecordAsync("EngineeringAxisStopFailed", Message);
        }
        finally { NotifyDeviceProperties(); }
    }

    private async Task ExportDiagnosticsAsync()
    {
        if (_diagnosticBundleWriter is null || string.IsNullOrWhiteSpace(_dataDirectory))
        {
            Message = "当前部署未配置诊断存储位置。";
            return;
        }
        try
        {
            var directory = Path.Combine(_dataDirectory, "Diagnostics");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"diagnostic-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.json");
            var values = new Dictionary<string, string>
            {
                ["controller"] = ControllerText,
                ["connection"] = ConnectionText,
                ["coordinates"] = CoordinateText,
                ["homing"] = HomeText,
                ["buffer"] = BufferText,
                ["ttl"] = LaserText,
                ["jobState"] = StateText
            };
            await _diagnosticBundleWriter.WriteAsync(path, new DiagnosticSummary("0.1", DateTimeOffset.UtcNow, values), CancellationToken.None);
            Message = $"已导出诊断包：{path}";
            await RecordAsync("DiagnosticExported", "已导出脱敏诊断摘要。");
        }
        catch (Exception ex) { Message = $"导出诊断包失败：{ex.Message}"; }
    }

    private async Task BackupHistoryAsync()
    {
        if (_runHistory is null || string.IsNullOrWhiteSpace(_dataDirectory))
        {
            Message = "当前部署未配置运行记录数据库。";
            return;
        }
        try
        {
            var path = await _runHistory.CreateBackupAsync(Path.Combine(_dataDirectory, "Backups"), CancellationToken.None);
            Message = $"已创建运行记录备份：{path}";
            await RecordAsync("HistoryBackup", "已创建本地 SQLite 运行记录备份。");
        }
        catch (Exception ex) { Message = $"创建运行记录备份失败：{ex.Message}"; }
    }

    private async Task RecordAsync(string eventType, string summary)
    {
        if (_runHistory is null) return;
        try
        {
            await _runHistory.RecordAsync(new(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, eventType, StateText, summary), CancellationToken.None);
            RunRecords = await _runHistory.GetRecentAsync(20, CancellationToken.None);
        }
        catch { /* Logging must never make a safety operation report success or failure differently. */ }
    }

    private void AdvanceToPaperStep()
    {
        CurrentStep = Math.Max(CurrentStep, 2);
        NotifyArtworkProperties();
        InvalidatePrecheck();
    }

    private void InvalidatePrecheck()
    {
        _precheckVersion++;
        _precheckCancellation?.Cancel();
        _plan = null;
        _preparedLayout = null;
        NotifyArtworkProperties();
        HasPrechecked = false;
        CanStart = false;
        Failures = [];
    }

    private void ApplyRecipe(string name)
    {
        var recipe = Recipes.FirstOrDefault(candidate => candidate.Name == name) ?? Recipes[0];
        SelectedRecipeName = recipe.Name;
        DrawingSpeed = recipe.DrawingSpeed;
        SegmentTolerance = recipe.SegmentTolerance;
        OnPropertyChanged(nameof(CurrentRecipe));
        OnPropertyChanged(nameof(EngineerConfigurationText));
        OnPropertyChanged(nameof(EngineerDetailRows));
        OnPropertyChanged(nameof(AdministratorDetailRows));
    }

    private IReadOnlyList<IReadOnlyList<PaperPoint>> CurrentArtwork() => PatternSource == "自定义图案"
        ? _customArtwork?.IsUsable == true ? _customArtwork.Contours : []
        : SelectedPattern is null ? [] : [SelectedPattern.Points];

    private void UpdatePreview(IReadOnlyList<PaperPoint> artwork)
    {
        UpdatePreview([artwork]);
    }

    private void UpdatePreview(IReadOnlyList<IReadOnlyList<PaperPoint>> contours)
    {
        var artwork = contours.SelectMany(contour => contour).ToArray();
        if (artwork.Length == 0) { PreviewPoints = []; PreviewGeometry = Geometry.Empty; return; }
        var minX = artwork.Min(point => point.U.Value);
        var maxX = artwork.Max(point => point.U.Value);
        var minY = artwork.Min(point => point.V.Value);
        var maxY = artwork.Max(point => point.V.Value);
        var width = Math.Max(maxX - minX, 1);
        var height = Math.Max(maxY - minY, 1);
        const double padding = 52;
        var scale = Math.Min((620 - 2 * padding) / width, (500 - 2 * padding) / height);
        var offsetX = (620 - width * scale) / 2;
        var offsetY = (500 - height * scale) / 2;
        Point Transform(PaperPoint point) => new(offsetX + (point.U.Value - minX) * scale, 500 - offsetY - (point.V.Value - minY) * scale);
        PreviewPoints = new PointCollection(artwork.Select(Transform));
        PreviewGeometry = new PathGeometry(contours.Where(contour => contour.Count >= 2).Select(contour =>
            new PathFigure(Transform(contour[0]), new[] { new PolyLineSegment(new PointCollection(contour.Skip(1).Select(Transform)), true) }, false)));
    }

    private static IReadOnlyList<PaperPoint> Star() => Enumerable.Range(0, 11).Select(index =>
    {
        var angle = Math.PI / 2 + index * Math.PI / 5;
        var radius = index % 2 == 0 ? 120 : 48;
        return new PaperPoint(new(radius * Math.Cos(angle)), new(radius * Math.Sin(angle)));
    }).ToArray();
    private static IReadOnlyList<PaperPoint> Lotus() => Points((0, 0), (-110, 80), (0, 160), (110, 80), (0, 0), (-80, -90), (0, -160), (80, -90), (0, 0));
    private static IReadOnlyList<PaperPoint> Spiral() => Enumerable.Range(0, 72).Select(index =>
    {
        var angle = index * Math.PI / 9;
        var radius = 4 + index * 1.7;
        return new PaperPoint(new(radius * Math.Cos(angle)), new(radius * Math.Sin(angle)));
    }).ToArray();
    private static IReadOnlyList<PaperPoint> Heart() => Enumerable.Range(0, 80).Select(index =>
    {
        var t = index * 2 * Math.PI / 79;
        return new PaperPoint(new(9 * Math.Pow(Math.Sin(t), 3)), new(7 * Math.Cos(t) - 3 * Math.Cos(2 * t) - 1.5 * Math.Cos(3 * t) - .7 * Math.Cos(4 * t)));
    }).ToArray();
    private static IReadOnlyList<PaperPoint> Snowflake() => Points((0, 0), (0, 150), (0, 0), (130, 75), (0, 0), (130, -75), (0, 0), (0, -150), (0, 0), (-130, -75), (0, 0), (-130, 75), (0, 0));
    private static IReadOnlyList<PaperPoint> Points(params (double X, double Y)[] coordinates) => coordinates.Select(point => new PaperPoint(new(point.X), new(point.Y))).ToArray();

    private bool TryGetLaidOutArtwork(out IReadOnlyList<IReadOnlyList<PaperPoint>> artwork, out string? error)
    {
        try
        {
            artwork = _preparedLayout?.Contours ?? ArtworkLayout.FitContours(CurrentArtwork(), BuildSetup());
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            artwork = [];
            error = ex.Message;
            return false;
        }
    }

    private static string DescribeDimensions(IReadOnlyList<IReadOnlyList<PaperPoint>> contours)
    {
        var points = contours.SelectMany(contour => contour).ToArray();
        return $"{points.Max(point => point.U.Value) - points.Min(point => point.U.Value):F2} × {points.Max(point => point.V.Value) - points.Min(point => point.V.Value):F2} mm · {points.Length} 个轨迹点";
    }

    private static double PathLength(IReadOnlyList<IReadOnlyList<PaperPoint>> contours) => contours.Sum(contour => contour.Skip(1).Zip(contour, (point, previous) =>
    {
        var du = point.U.Value - previous.U.Value;
        var dv = point.V.Value - previous.V.Value;
        return Math.Sqrt(du * du + dv * dv);
    }).Sum());

    private static string FormatDuration(double seconds) => !double.IsFinite(seconds) || seconds < 0 || seconds >= TimeSpan.MaxValue.TotalSeconds
        ? "不可用"
        : seconds >= 3600 ? $"{TimeSpan.FromSeconds(seconds):h\\:mm\\:ss}"
        : seconds >= 60 ? $"{TimeSpan.FromSeconds(seconds):m\\:ss}"
        : $"{seconds:F1} 秒";

    private void NotifyArtworkProperties()
    {
        OnPropertyChanged(nameof(DrawingName));
        OnPropertyChanged(nameof(DrawingSize));
        OnPropertyChanged(nameof(TheoreticalDrawingDuration));
    }

    private PaperSetup BuildSetup() => new(new(Parse(PaperDistance)), new(1000), new(Parse(Width)), new(Parse(Height)), new(Parse(CenterX)), new(Parse(VerticalOffset)), _kinematics?.ModelVersion ?? "preview");
    private Recipe Recipe() => CurrentRecipe;
    private static EngineeringAxis ParseEngineeringAxis(object? value) => value?.ToString() switch
    {
        "X" => EngineeringAxis.X,
        "A" => EngineeringAxis.A,
        "B" => EngineeringAxis.B,
        _ => throw new InvalidOperationException("工程轴必须是 X、A 或 B。")
    };
    private static double Parse(string value) => double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
    private static double ParseRecipeValue(string value) => double.TryParse(value, System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : double.NaN;
    private static string AxisStatus(AxisSnapshot? axis) => axis is null ? "状态未知" : axis.Alarm ? "报警" : axis.Moving ? "运动中" : axis.Homed ? "停止 · 回零已确认" : "停止 · 未确认回零";
    private static string AxisInputsText(AxisInputs? inputs) => inputs is null
        ? "输入映射未配置"
        : $"原点 {InputState(inputs.Datum)} · 正限位 {InputState(inputs.ForwardLimit)} · 负限位 {InputState(inputs.ReverseLimit)} · 报警 {InputState(inputs.Alarm)}";
    private static string InputState(bool? value) => value switch { true => "有效", false => "无效", _ => "未映射" };

    private void OnUiThread(Action action)
    {
        if (_uiContext is null || SynchronizationContext.Current == _uiContext) action();
        else _uiContext.Post(_ => action(), null);
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private void NotifyDeviceProperties()
    {
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(ConnectionBrush));
        OnPropertyChanged(nameof(ConnectionText));
        OnPropertyChanged(nameof(ControllerText));
        OnPropertyChanged(nameof(CoordinateText));
        OnPropertyChanged(nameof(HomeText));
        OnPropertyChanged(nameof(LaserText));
        OnPropertyChanged(nameof(BufferText));
        OnPropertyChanged(nameof(XAxisPosition));
        OnPropertyChanged(nameof(AAxisPosition));
        OnPropertyChanged(nameof(BAxisPosition));
        OnPropertyChanged(nameof(XAxisStatus));
        OnPropertyChanged(nameof(AAxisStatus));
        OnPropertyChanged(nameof(BAxisStatus));
        OnPropertyChanged(nameof(XAxisInputs));
        OnPropertyChanged(nameof(AAxisInputs));
        OnPropertyChanged(nameof(BAxisInputs));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(EffectiveBufferCapacity));
        OnPropertyChanged(nameof(CurrentRecipe));
        OnPropertyChanged(nameof(EngineerConfigurationText));
        NotifyCommandState();
    }

    private void NotifyCommandState()
    {
        if (StartCommand is AsyncCommand start) start.NotifyCanExecuteChanged();
        if (PauseCommand is AsyncCommand pause) pause.NotifyCanExecuteChanged();
    }
}

public sealed class RelayCommand(Action<object?> execute) : ICommand
{
    public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => execute(parameter);
}

public sealed class AsyncCommand(Func<object?, Task> execute, Func<object?, bool>? canExecute = null) : ICommand
{
    private int _isExecuting;

    public event EventHandler? CanExecuteChanged;
    public bool IsExecuting => Volatile.Read(ref _isExecuting) != 0;
    public bool CanExecute(object? parameter) => !IsExecuting && (canExecute?.Invoke(parameter) ?? true);
    public void Execute(object? parameter) => _ = ExecuteAsync(parameter);
    public void NotifyCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);

    public async Task ExecuteAsync(object? parameter = null)
    {
        if (Interlocked.CompareExchange(ref _isExecuting, 1, 0) != 0) return;
        if (!(canExecute?.Invoke(parameter) ?? true))
        {
            Volatile.Write(ref _isExecuting, 0);
            return;
        }

        NotifyCanExecuteChanged();
        try { await execute(parameter); }
        finally
        {
            Volatile.Write(ref _isExecuting, 0);
            NotifyCanExecuteChanged();
        }
    }
}
