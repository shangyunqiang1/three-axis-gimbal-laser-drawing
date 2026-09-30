using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Media;
using LaserDrawing.Application;
using LaserDrawing.Device;
using LaserDrawing.Domain;

namespace LaserDrawing.App;

public sealed class EngineerViewModel : ObservableViewModel
{
    /// <summary>
    /// 工程页签顺序，与界面 TabControl 的标签顺序一一对应（渲染测试锁定这一对应关系）。
    /// 进入工程页总是落在第一项「控制器连接」：现场要先能核对/修正控制器地址，再看轴状态。
    /// </summary>
    private static readonly string[] EngineerTabHeaders =
        ["控制器连接", "轴状态", "轴参数", "伺服回零", "手动动作", "机构标定", "工艺配方", "激光控制"];

    private static string FirstEngineerTab => EngineerTabHeaders[0];

    private readonly MainWindowViewModel _owner;
    private readonly JobCoordinator _coordinator;
    private MachineConfigurationSummary? _configuration;
    private string _engineerTab = FirstEngineerTab;
    private bool _manualLaserOn;
    private bool _manualLaserFaultLocked;
    private bool _manualLaserStopInProgress;
    private long _manualLaserStartedTimestamp;
    private string _manualLaserLastResult = "尚未手动控制激光输出。";
    private string _jogMaxStepX = "1.00";
    private string _jogMaxStepA = "1.00";
    private string _jogMaxStepB = "1.00";
    // X 定位默认目标取随包行程 0～150 的中心（与 Xc 一致）；旧 ±75 行程机器按现场实际改写。
    private string _positionTargetX = "75.00";
    private string _positionTargetA = "0.00";
    private string _positionTargetB = "0.00";
    private string _lastHoldMessage = "尚未执行按住动作。";
    private long _holdToken;
    private int _reportedHoldStopSequence;

    public EngineerViewModel(
        MainWindowViewModel owner,
        JobCoordinator coordinator,
        MachineConfigurationSummary? configuration = null)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _configuration = configuration;

        EngineerTabs = [.. EngineerTabHeaders];
        _jogMaxStepX = InitialJogMaxStep(EngineeringAxis.X);
        _jogMaxStepA = InitialJogMaxStep(EngineeringAxis.A);
        _jogMaxStepB = InitialJogMaxStep(EngineeringAxis.B);
        SelectEngineerTabCommand = new RelayCommand(value => EngineerTab = value as string ?? FirstEngineerTab);
        HomeAxisCommand = new AsyncCommand(value => StartHomingAsync(ParseEngineeringAxis(value)), _ => CanHomeAxis);
        ConfirmHomingCommand = new AsyncCommand(_ => ConfirmHomingAsync(), _ => CanHomeAxis);
        StopEngineeringAxisCommand = new AsyncCommand(value => StopEngineeringAxisAsync(ParseEngineeringAxis(value)));
        StartManualLaserCommand = new AsyncCommand(_ => StartManualLaserAsync(), _ => CanTurnManualLaserOn);
        StopManualLaserCommand = new AsyncCommand(_ => StopManualLaserAsync("手动关闭"));
        BeginHoldMotionCommand = new RelayCommand(value => BeginHoldMotion(value as string ?? ""));
        EndHoldMotionCommand = new RelayCommand(_ => EndHoldMotion());
        _coordinator.HoldMotionChanged += OnHoldMotionChanged;
    }

    public IReadOnlyList<string> EngineerTabs { get; }

    public bool CanChangeDrawingSpeedPriority => (_owner.IsEngineer || _owner.IsAdministrator) &&
        !_owner.Operator.IsBatchRunning && !_coordinator.IsBatchDemoActive &&
        _coordinator.State is not (JobState.Preloading or JobState.Running or JobState.Stopping or JobState.Paused) &&
        _coordinator.LatestSnapshot is not { X.Moving: true } &&
        _coordinator.LatestSnapshot is not { A.Moving: true } &&
        _coordinator.LatestSnapshot is not { B.Moving: true };

    public bool PreserveCorners
    {
        get => _owner.Operator.PreserveCorners;
        set
        {
            _owner.RequireEngineerAccess();
            if (!CanChangeDrawingSpeedPriority) return;
            _owner.Operator.PreserveCorners = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsCornerAngleRangeEnabled));
        }
    }

    /// <summary>曲线保真：与尖角保真同级的独立开关，打开后按源几何曲率连续限速并处理曲线接缝。</summary>
    public bool PreserveCurves
    {
        get => _owner.Operator.PreserveCurves;
        set
        {
            _owner.RequireEngineerAccess();
            if (!CanChangeDrawingSpeedPriority) return;
            _owner.Operator.PreserveCurves = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsCurveJoinAngleRangeEnabled));
            OnPropertyChanged(nameof(CurveCentripetalAccelerationHint));
        }
    }

    /// <summary>直线／曲线切换零速：独立选项，任意保真组合下都可单独开启。</summary>
    public bool StopAtLineCurveTransition
    {
        get => _owner.Operator.StopAtLineCurveTransition;
        set
        {
            _owner.RequireEngineerAccess();
            if (!CanChangeDrawingSpeedPriority) return;
            _owner.Operator.StopAtLineCurveTransition = value;
            OnPropertyChanged();
        }
    }

    public bool IsCornerAngleRangeEnabled => _owner.Operator.IsCornerAngleRangeEnabled;
    public bool IsCurveJoinAngleRangeEnabled => _owner.Operator.IsCurveJoinAngleRangeEnabled;

    /// <summary>
    /// 曲线向心上限的说明文案随「曲线保真」开关变化：曲线保真关闭时该限制未启用，必须直接说明，
    /// 不能让人误以为它正在生效。
    /// </summary>
    public string CurveCentripetalAccelerationHint => _owner.Operator.PreserveCurves
        ? "曲线保真开启：按源几何曲率上界限速，局部速度不超过 min(画曲线速度, √(此值 ÷ 区间最大曲率))；圆用精确半径，椭圆按解析极值，样条按有界自适应细分。"
        : "曲线保真关闭：该限制未启用（输入值仅保留，不参与规划）。开启「曲线保真」后才按源几何曲率限速。";

    public string CornerStopMinAngle
    {
        get => _owner.Operator.CornerStopMinAngle;
        set
        {
            _owner.RequireEngineerAccess();
            if (!CanChangeDrawingSpeedPriority) return;
            _owner.Operator.CornerStopMinAngle = value;
            OnPropertyChanged();
        }
    }

    public string CornerStopMaxAngle
    {
        get => _owner.Operator.CornerStopMaxAngle;
        set
        {
            _owner.RequireEngineerAccess();
            if (!CanChangeDrawingSpeedPriority) return;
            _owner.Operator.CornerStopMaxAngle = value;
            OnPropertyChanged();
        }
    }

    public string CurveJoinStopMinAngle
    {
        get => _owner.Operator.CurveJoinStopMinAngle;
        set
        {
            _owner.RequireEngineerAccess();
            if (!CanChangeDrawingSpeedPriority) return;
            _owner.Operator.CurveJoinStopMinAngle = value;
            OnPropertyChanged();
        }
    }

    public string CurveJoinStopMaxAngle
    {
        get => _owner.Operator.CurveJoinStopMaxAngle;
        set
        {
            _owner.RequireEngineerAccess();
            if (!CanChangeDrawingSpeedPriority) return;
            _owner.Operator.CurveJoinStopMaxAngle = value;
            OnPropertyChanged();
        }
    }

    public bool PrioritizeDrawingSpeed
    {
        get => _owner.Operator.PrioritizeDrawingSpeed;
        set
        {
            _owner.RequireEngineerAccess();
            if (!CanChangeDrawingSpeedPriority) return;
            _owner.Operator.PrioritizeDrawingSpeed = value;
            OnPropertyChanged();
        }
    }

    public bool LocalDynamicSlowdown
    {
        get => _owner.Operator.LocalDynamicSlowdown;
        set
        {
            _owner.RequireEngineerAccess();
            if (!CanChangeDrawingSpeedPriority) return;
            _owner.Operator.LocalDynamicSlowdown = value;
            OnPropertyChanged();
        }
    }

    public ICommand SelectEngineerTabCommand { get; }
    public ICommand HomeAxisCommand { get; }
    public ICommand ConfirmHomingCommand { get; }
    public ICommand StopEngineeringAxisCommand { get; }
    public ICommand StartManualLaserCommand { get; }
    public ICommand StopManualLaserCommand { get; }
    /// <summary>Press-and-hold: the parameter is "X+"/"X-"/"A+"/"A-"/"B+"/"B-" for jog and "X"/"A"/"B" for positioning.</summary>
    public ICommand BeginHoldMotionCommand { get; }
    /// <summary>Released press. Idempotent: it may arrive after the coordinator already stopped the axis itself.</summary>
    public ICommand EndHoldMotionCommand { get; }

    public string EngineerTab
    {
        get => _engineerTab;
        set
        {
            if (!Set(ref _engineerTab, value)) return;
            if (value != "激光控制" && _coordinator.IsManualLaserTestActive)
                _ = StopManualLaserAsync("离开激光控制页面");
            NotifyTabProperties();
        }
    }

    public bool ShowConnectionBlocker => !_owner.Operator.IsConnected;
    public string ConnectionBlockerTitle => _configuration is null
        ? "未加载机器配置"
        : !_configuration.IsConnectionConfigured ? "控制器 IP 尚未配置" : "真实控制器尚未连接";
    public string ConnectionBlockerMessage => _configuration is null
        ? "未找到有效的 machine.json，真实设备状态和工程动作保持锁定。"
        : !_configuration.IsConnectionConfigured
            ? "请由设备工程师在外部受控配置中填写控制器 IP；轴参数统一使用 RTSys 配置。"
            : "请连接控制器并读取真实状态；未连接时不会使用演示数据伪造遥测。";

    public IReadOnlyList<string> GuidanceItems => EngineerTab switch
    {
        "轴状态" => ["• 只显示真实控制器快照。", "• 未配置或读取失败时保持“状态未知”。", "• 软件停止不等同于急停。"],
        "轴参数" => ["• 页面只读，不会向控制器写入参数。", "• 正负软限位与驱动速度/加速度均以控制器读回优先。", "• 点击“刷新状态与软限位”可重新读取控制器参数。"],
        "伺服回零" => ["• 回零由伺服本身完成。", "• 程序直接使用伺服返回坐标。", "• 下发后等待状态位确认。", "• 软件重启后若整机未断电，可点“确认已回零”。"],
        "手动动作" => ["• 按住 JOG 或定位按钮动作，松开立即停止。", "• 点动最大步进只限制 JOG；定位按软限位安全范围判断。", "• 定位需要该轴已回零；软件停止不能替代急停。"],
        "机构标定" => ["• 修改后先校验，再保存到 machine.json。", "• 保存后会立即替换后续规划模型。", "• 参数变化会使已有轨迹失效。"],
        "工艺配方" => ["• 配方值实际参与预检和轨迹规划。", "• 修改后必须重新预检。", "• X 往返范围/次数/周期在本页配置，总开关在操作员页。", "• 正式任务仍受控制器容量限制。"],
        "激光控制" => ["• 点击按钮直接打开或关闭输出。", "• 输出状态以控制器读回为准。", "• 软件停止会请求关闭输出。"],
        _ => []
    };

    public string EngineerTabDescription => EngineerTab switch
    {
        "轴状态" => "实时读取 X/A/B 伺服位置、回零、报警与运动状态；不从演示数据伪造状态。",
        "轴参数" => "只读显示 X/A/B 的控制器轴号、当前生效的正负软限位与驱动速度/加速度；控制器读回成功时，逆解、预检和规划动态核验均使用同一组值。",
        "伺服回零" => "回零由伺服本身完成，程序只下发指令并读回状态。未回零不阻止回零与点动，但会阻止进入预检与开始绘制。驱动器回零完成位是一次性读回，软件重启后即使整机未断电也会显示未确认；此时可用“确认已回零”恢复，整机断电后必须重新回零。",
        "手动动作" => "点动与定位会真实移动轴：按住按钮动作、松开按钮停止。点动受最大步进限制；定位只检查回零及预留裕量的软限位范围。未回零时可点动，但无法用坐标判断软限位；回零后两种动作都受安全范围约束。",
        "机构标定" => "按 X 直线轴、A 方位轴、B 俯仰轴和激光安装位姿建立射线模型；保存后的参数用于后续预检，逆解使用当前 Dp/Xc/ΔZ。",
        "工艺配方" => "此处修改会进入预检与轨迹规划；重新预检后才可用于真实任务。",
        "激光控制" => "TTL 状态从控制器输出读回；软件停止始终优先请求关闭 TTL。",
        _ => "工程页状态未知。"
    };

    public string EngineerConfigurationTitle => EngineerTab switch
    {
        "轴参数" => "当前生效的只读轴参数",
        "工艺配方" => "当前参与规划的配方",
        "激光控制" => "加载的 TTL 配置与读回状态",
        "机构标定" => "加载的机构标定",
        _ => "真实设备与机器配置"
    };

    public string EngineerConfigurationText => EngineerTab switch
    {
        "轴参数" => AxisParametersSummary(),
        "工艺配方" => $"{_owner.Operator.SelectedRecipeName} · {_owner.Operator.CurrentRecipe.Version} · {_owner.Operator.DrawingSpeed} mm/s · 容差 {_owner.Operator.SegmentTolerance} mm · 缓冲 {_owner.Operator.EffectiveBufferCapacity} 项",
        "激光控制" => _configuration is null
            ? $"未加载 machine.json；输出读回：{_owner.Operator.LaserText}"
            : $"输出 {_configuration.LaserOutput} · {(_configuration.LaserActiveHigh ? "高电平有效" : "低电平有效")} · 等待 开光 {_configuration.LaserOnDelayMs} ms / 关光 {_configuration.LaserOffDelayMs} ms · 读回：{_owner.Operator.LaserText}",
        "机构标定" => _owner.Operator.KinematicsModelVersion is null
            ? "尚未保存用于预检的机构标定；真实轨迹规划保持锁定。"
            : $"版本 {_owner.Operator.KinematicsModelVersion} · 已加载并用于预检与轨迹规划。",
        _ => _configuration is null
            ? "未加载 machine.json；无法连接或下发真实设备动作。"
            : !_configuration.IsConnectionConfigured
                ? "machine.json 未提供有效的控制器 IP；真实连接保持锁定。"
                : $"{_configuration.ControllerModel} · X/A/B 轴 {_configuration.XAxis}/{_configuration.AAxis}/{_configuration.BAxis} · 控制器状态由读取结果确认"
    };

    public IReadOnlyList<EngineerDetailRow> EngineerDetailRows => EngineerTab switch
    {
        "轴状态" =>
        [
            new("X 轴", $"{_owner.Operator.XAxisPosition} · {_owner.Operator.XAxisStatus}", _owner.Operator.XAxisInputs),
            new("A 轴", $"{_owner.Operator.AAxisPosition} · {_owner.Operator.AAxisStatus}", _owner.Operator.AAxisInputs),
            new("B 轴", $"{_owner.Operator.BAxisPosition} · {_owner.Operator.BAxisStatus}", _owner.Operator.BAxisInputs),
            new("运动缓冲", _owner.Operator.BufferText, "实际控制器快照")
        ],
        "轴参数" => [],
        "伺服回零" =>
        [
            new("X 轴回零", _owner.Operator.XAxisStatus, "驱动器回零确认在本次连接中保留；控制器状态位实时读回"),
            new("A 轴回零", _owner.Operator.AAxisStatus, "驱动器回零确认在本次连接中保留；控制器状态位实时读回"),
            new("B 轴回零", _owner.Operator.BAxisStatus, "驱动器回零确认在本次连接中保留；控制器状态位实时读回"),
            new("控制器回零状态位", _configuration is { HomedStatusMask: not 0 } ? $"0x{_configuration.HomedStatusMask:X}" : "未配置", "仅控制器方式回零使用；总线驱动器回零使用驱动器完成状态")
        ],
        // The manual page shows its state in the axis columns (coordinate, homing light, live press travel),
        // so it carries no detail rows of its own.
        "手动动作" => [],
        "机构标定" =>
        [
            new("标定版本", _owner.Operator.KinematicsModelVersion ?? "未加载", Calibration is null ? "在“机构标定”页填写、校验并保存" : $"ray-plane-v{Calibration.SchemaVersion}"),
            new("轴系 / 零位", "X 直线 · A 方位 · B 俯仰；X=A=B=0", "纸面中心 U=V=0"),
            new("行程", "X 0～150 mm · A ±38° · B ±25°", "随包默认；实际生效限位以控制器读回为准"),
            new("纸面", $"Dp {_owner.Operator.PaperDistance} mm · ΔD {_owner.Operator.PaperDistanceCorrectionText} mm · Dcorr {_owner.Operator.CorrectedPaperDistanceText} mm", $"W×H {_owner.Operator.Width}×{_owner.Operator.Height} mm · Xc {_owner.Operator.CenterX} mm · ΔZ {_owner.Operator.VerticalOffset} mm · n = −dL"),
            new("激光安装 tL", Calibration is null ? "未配置" : $"[{Calibration.LaserOffsetX:F3}, {Calibration.LaserOffsetY:F3}, {Calibration.LaserOffsetZ:F3}] mm", Calibration is null ? "machine.json" : $"RL yaw/pitch/roll = {Calibration.LaserYawDegrees:F3}/{Calibration.LaserPitchDegrees:F3}/{Calibration.LaserRollDegrees:F3}°"),
            new("轴系误差", Calibration is null ? "未配置" : $"Δp=[{Calibration.AxisOffsetX:F3}, {Calibration.AxisOffsetY:F3}, {Calibration.AxisOffsetZ:F3}] mm · εAB={Calibration.AxisOrthogonalityErrorDegrees:F4}°", "实测后写入受控配置"),
            new("基准面回差 δLB", Calibration is null ? "未配置" : $"{Calibration.LaserBaselineOffsetMm:F3} mm", $"|δLB| ≤ {KinematicCalibration.LaserBaselineToleranceMm:F2} mm"),
            new("规划状态", _owner.Operator.KinematicsModelVersion is null ? "锁定" : "结构正/逆解可用于预检", "激光射线与 Dp 纸面求交并验证回投误差"),
            new("机构写入", "可编辑", "在“机构标定”页校验并保存")
        ],
        "工艺配方" =>
        [
            new("当前配方", _owner.Operator.SelectedRecipeName, _owner.Operator.CurrentRecipe.Version),
            new("画直线速度", $"{_owner.Operator.DrawingSpeed} mm/s", "直线绘制段巡航；实际进入轨迹估时和预检"),
            new("画曲线速度", $"{_owner.Operator.CurveSpeed} mm/s", "已知圆/圆弧/椭圆绘制段巡航"),
            new("空走速度", $"{_owner.Operator.RapidSpeed} mm/s", "轮廓间关激光定位空移"),
            new("空走过渡距离", $"{_owner.Operator.RapidApproachDistance} mm",
                "沿下一笔轨迹反向延长指定弧长，关光按绘图规范进入起点后开光；0 关闭"),
            new("待机动作速度", $"{_owner.Operator.StandbySpeed} mm/s", "开场直达首点、收尾回待机及手动定位"),
            new("线段容差", $"{_owner.Operator.SegmentTolerance} mm", "实际进入预检"),
            new("直线加减速度", $"{_owner.Operator.CornerAcceleration} mm/s²", "路径切向加减速前瞻"),
            new("尖角保真最小直线", $"{_owner.Operator.CornerFidelityMinLineLength} mm",
                "转角两侧的直线都长于该值才零速停车；0 不设下限"),
            new("两直线转角范围", $"{_owner.Operator.CornerStopMinAngle}° ～ {_owner.Operator.CornerStopMaxAngle}°",
                "行进方向转角：直行 0°、直角 90°、掉头 180°；尖角保真开启时才生效"),
            new("两曲线接缝切向转角范围", $"{_owner.Operator.CurveJoinStopMinAngle}° ～ {_owner.Operator.CurveJoinStopMaxAngle}°",
                "比较上一曲线末端与下一曲线起端的单位切向量；曲线保真开启时才生效，不用半径差或采样弦角"),
            new("曲线向心上限", $"{_owner.Operator.CurveCentripetalAcceleration} mm/s²",
                _owner.Operator.PreserveCurves
                    ? "按源几何曲率限制已知曲线速度（曲线保真开启）"
                    : "曲线保真关闭：该限制未启用，输入值仅保留"),
            new("直线／曲线切换零速", _owner.Operator.StopAtLineCurveTransition ? "开启" : "关闭",
                "开启时直线与曲线双向切换的前后段都为零速，相切也生效；独立于两个保真开关"),
            new("缓冲容量", $"{_owner.Operator.EffectiveBufferCapacity} 项", "来自已连接控制器或受控配置")
        ],
        "激光控制" =>
        [
            new("TTL 输出", IsConnectedConfiguration ? $"输出 {_configuration!.LaserOutput}" : "未配置", "来自 machine.json"),
            new("有效电平", _configuration is { LaserActiveHigh: true } ? "高电平有效" : "低电平有效", "来自 machine.json"),
            new("开关光等待", _configuration is null ? "未配置" : $"开光 {_configuration.LaserOnDelayMs} ms · 关光 {_configuration.LaserOffDelayMs} ms", "0 与现状一致；非零时在控制器运动队列中等待，下一次预检生效"),
            new("实际读回", _owner.Operator.LaserText, "控制器数字输出读回"),
            new("手动输出", _coordinator.IsManualLaserTestActive ? "已开启" : "已关闭", "点击按钮控制，按实际读回确认")
        ],
        _ => []
    };

    public void UpdateConfiguration(MachineConfigurationSummary? configuration)
    {
        _configuration = configuration;
        Refresh();
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(CanChangeDrawingSpeedPriority));
        OnPropertyChanged(nameof(PrioritizeDrawingSpeed));
        OnPropertyChanged(nameof(LocalDynamicSlowdown));
        OnPropertyChanged(nameof(PreserveCorners));
        OnPropertyChanged(nameof(PreserveCurves));
        OnPropertyChanged(nameof(StopAtLineCurveTransition));
        OnPropertyChanged(nameof(IsCornerAngleRangeEnabled));
        OnPropertyChanged(nameof(IsCurveJoinAngleRangeEnabled));
        OnPropertyChanged(nameof(CurveCentripetalAccelerationHint));
        OnPropertyChanged(nameof(CornerStopMinAngle));
        OnPropertyChanged(nameof(CornerStopMaxAngle));
        OnPropertyChanged(nameof(CurveJoinStopMinAngle));
        OnPropertyChanged(nameof(CurveJoinStopMaxAngle));
        if (_coordinator.State == JobState.FaultLocked &&
            _coordinator.LastManualLaserTestStopReason is not null &&
            _coordinator.LatestSnapshot?.Laser != OutputState.Off)
            _manualLaserFaultLocked = true;
        _manualLaserOn = _coordinator.IsManualLaserTestActive;
        OnPropertyChanged(nameof(ShowConnectionBlocker));
        OnPropertyChanged(nameof(ConnectionBlockerTitle));
        OnPropertyChanged(nameof(ConnectionBlockerMessage));
        OnPropertyChanged(nameof(EngineerConfigurationText));
        OnPropertyChanged(nameof(EngineerDetailRows));
        OnPropertyChanged(nameof(AxisParameterRows));
        OnPropertyChanged(nameof(AxisDynamicParameterRows));
        OnPropertyChanged(nameof(AxisDynamicParametersText));
        OnPropertyChanged(nameof(CanHomeAxis));
        OnPropertyChanged(nameof(HomeAxisBlocker));
        if (HomeAxisCommand is AsyncCommand home) home.NotifyCanExecuteChanged();
        NotifyManualLaserProperties();
        NotifyHoldProperties();
    }

    public bool IsManualLaserFaultLocked => _manualLaserFaultLocked;
    public bool CanTurnManualLaserOn => _owner.IsEngineer && _owner.Operator.IsConnected && !_coordinator.IsManualLaserTestActive && !_coordinator.IsBatchDemoActive;
    public string ManualLaserStatus => _manualLaserFaultLocked
        ? "故障锁定：未确认激光已关闭"
        : _manualLaserOn || _coordinator.IsManualLaserTestActive || _coordinator.LatestSnapshot?.Laser == OutputState.On
        ? "激光输出已开启"
        : _coordinator.LatestSnapshot?.Laser == OutputState.Off ? "激光输出已关闭" : "未连接，无法读取激光输出状态";
    public Brush ManualLaserStatusBrush => _manualLaserFaultLocked || _manualLaserOn || _coordinator.IsManualLaserTestActive
        ? Brushes.Firebrick
        : Brushes.SlateGray;
    public string ManualLaserLastResult => _manualLaserLastResult;
    public void OnRoleChanged()
    {
        if (!_owner.IsEngineer && _coordinator.IsManualLaserTestActive)
            _ = StopManualLaserAsync("退出设备工程师身份");
        if (!_owner.IsEngineer && _coordinator.HoldMotion.IsActive)
            _ = ReleaseHoldMotionAsync("退出设备工程师身份");
        // 每次打开工程页都从第一个页签进入：工程页是排查入口，落点固定便于按同一顺序核对现场。
        if (_owner.IsEngineer) EngineerTab = FirstEngineerTab;
        Refresh();
    }

    private bool IsConnectedConfiguration => _configuration is { IsConnectionConfigured: true };
    private KinematicCalibration? Calibration => _configuration?.Kinematics;

    public IReadOnlyList<AxisParameterDisplay> AxisParameterRows =>
    [
        AxisParameterRow(EngineeringAxis.X, _configuration?.XAxis ?? 0, "mm"),
        AxisParameterRow(EngineeringAxis.A, _configuration?.AAxis ?? 1, "°"),
        AxisParameterRow(EngineeringAxis.B, _configuration?.BAxis ?? 2, "°")
    ];

    public IReadOnlyList<AxisDynamicParameterDisplay> AxisDynamicParameterRows =>
    [
        AxisDynamicParameterRow(EngineeringAxis.X, _configuration?.XAxis ?? 0, "mm"),
        AxisDynamicParameterRow(EngineeringAxis.A, _configuration?.AAxis ?? 1, "°"),
        AxisDynamicParameterRow(EngineeringAxis.B, _configuration?.BAxis ?? 2, "°")
    ];

    public bool CanHomeAxis => _owner.IsEngineer && _owner.Operator.IsConnected && !_coordinator.IsBatchDemoActive;
    public string HomeAxisBlocker => CanHomeAxis
        ? "下发真实控制器回零命令"
        : !_owner.Operator.IsConnected ? "未连接控制器，无法执行回零。"
        : _coordinator.IsBatchDemoActive ? "批量演示运行中，无法执行回零。"
        : "需要设备工程师身份。";

    private AxisParameterDisplay AxisParameterRow(EngineeringAxis axis, int axisNumber, string unit)
    {
        var limits = _coordinator.TryGetMotionLimits(axis);
        var controllerReverse = limits?.SoftLimitsFromController == true ? FormatLimit(limits.ReverseSoftLimit, unit) : "—";
        var controllerForward = limits?.SoftLimitsFromController == true ? FormatLimit(limits.ForwardSoftLimit, unit) : "—";
        var configured = FormatRange(limits?.ConfiguredReverseSoftLimit, limits?.ConfiguredForwardSoftLimit, unit);
        var effective = FormatRange(limits?.ReverseSoftLimit, limits?.ForwardSoftLimit, unit);
        var readStatus = limits switch
        {
            { SoftLimitsFromController: true, LastControllerReadSucceeded: true, ControllerReadAt: { } readAt } => $"本次成功 {readAt:HH:mm:ss}",
            { SoftLimitsFromController: true, LastControllerReadSucceeded: false, ControllerReadAttemptedAt: { } attemptedAt } => $"读取失败 {attemptedAt:HH:mm:ss}，使用缓存",
            { SoftLimitsFromController: true } => "控制器缓存值",
            { LastControllerReadSucceeded: false, ControllerReadAttemptedAt: { } attemptedAt } => $"读取失败 {attemptedAt:HH:mm:ss}，使用配置",
            { ForwardSoftLimit: not null, ReverseSoftLimit: not null } => "machine.json 回退值",
            _ => "无可用值"
        };
        return new($"{axis} 轴（{axisNumber}）", controllerReverse, controllerForward, configured, effective, readStatus);
    }

    private AxisDynamicParameterDisplay AxisDynamicParameterRow(EngineeringAxis axis, int axisNumber, string unit)
    {
        var profile = _coordinator.TryGetDynamicProfile(axis);
        var controller = profile is { FromController: true }
            ? FormatDynamic(profile.Speed, profile.Accel, unit)
            : "—";
        var configured = FormatDynamic(profile?.ConfiguredSpeed, profile?.ConfiguredAccel, unit);
        var effective = FormatDynamic(profile?.Speed, profile?.Accel, unit);
        var readStatus = profile switch
        {
            { FromController: true, LastControllerReadSucceeded: true, ControllerReadAt: { } readAt } => $"本次成功 {readAt:HH:mm:ss}",
            { FromController: true, LastControllerReadSucceeded: false, ControllerReadAttemptedAt: { } attemptedAt } => $"读取失败 {attemptedAt:HH:mm:ss}，使用缓存",
            { FromController: true } => "控制器缓存值",
            { LastControllerReadSucceeded: false, ControllerReadAttemptedAt: { } attemptedAt } => $"读取失败 {attemptedAt:HH:mm:ss}，使用配置",
            { IsUsable: true } => "machine.json 回退值",
            _ => "无可用值"
        };
        return new($"{axis} 轴（{axisNumber}）", controller, configured, effective, readStatus);
    }

    private string AxisDynamicParametersSummary()
    {
        var profiles = new[]
        {
            _coordinator.TryGetDynamicProfile(EngineeringAxis.X),
            _coordinator.TryGetDynamicProfile(EngineeringAxis.A),
            _coordinator.TryGetDynamicProfile(EngineeringAxis.B)
        };
        if (profiles.All(value => value is { FromController: true, LastControllerReadSucceeded: true }))
            return "X/A/B 驱动速度与加速度本次均已从控制器读取，规划动态核验使用同一组值。";
        if (profiles.Any(value => value is { FromController: true, LastControllerReadSucceeded: false }))
            return "本次控制器读取失败；当前使用上次成功读取的缓存值，请核对时间后再操作。";
        if (profiles.All(value => value is { FromController: true }))
            return "当前显示控制器缓存值；尚无本次刷新时间，连接后请点击“刷新状态与软限位”。";
        return "至少一轴未取得控制器动态参数；当前按 machine.json 配置回退值生效，规划动态核验以表中“当前生效”列为准。";
    }

    public string AxisDynamicParametersText => AxisDynamicParametersSummary();

    private string AxisParametersSummary()
    {
        var limits = new[]
        {
            _coordinator.TryGetMotionLimits(EngineeringAxis.X),
            _coordinator.TryGetMotionLimits(EngineeringAxis.A),
            _coordinator.TryGetMotionLimits(EngineeringAxis.B)
        };
        if (limits.All(value => value is { SoftLimitsFromController: true, LastControllerReadSucceeded: true }))
            return "X/A/B 软限位本次均已从控制器读取，生效值已用于逆解与预检。";
        if (limits.Any(value => value is { SoftLimitsFromController: true, LastControllerReadSucceeded: false }))
            return "本次控制器读取失败；当前使用上次成功读取的缓存值，请核对时间后再操作。";
        if (limits.All(value => value is { SoftLimitsFromController: true }))
            return "当前显示控制器缓存值；尚无本次刷新时间，连接后请点击“刷新状态与软限位”。";
        return "至少一轴未取得控制器软限位；当前按表中配置回退值生效。";
    }

    private static string FormatLimit(double? value, string unit) => value is null ? "—" : $"{value.Value:F3} {unit}";
    private static string FormatRange(double? reverse, double? forward, string unit) =>
        reverse is null || forward is null ? "—" : $"{reverse.Value:F3} ～ {forward.Value:F3} {unit}";
    private static string FormatDynamic(double? speed, double? accel, string unit) =>
        speed is null || accel is null ? "—" : $"{speed.Value:F1} {unit}/s · {accel.Value:F1} {unit}/s²";

    private async Task StartHomingAsync(EngineeringAxis axis)
    {
        try
        {
            _owner.RequireEngineerAccess();
            await _coordinator.StartHomingAsync(axis, CancellationToken.None);
            var message = $"已向真实控制器下发 {axis} 轴回零命令；请等待状态位确认。";
            _owner.ReportMessage(message);
            await RecordAsync("HomingStarted", message);
        }
        catch (Exception ex)
        {
            var message = $"{axis} 轴回零被拒绝：{ex.Message}";
            _owner.ReportMessage(message);
            await RecordAsync("HomingRejected", message);
        }
        finally { _owner.NotifyDeviceProperties(); Refresh(); }
    }

    private async Task ConfirmHomingAsync()
    {
        try
        {
            _owner.RequireEngineerAccess();
            await _coordinator.ConfirmHomingAsync(CancellationToken.None);
            var message = "已人工确认三轴回零（未产生任何运动）：当前坐标继续作为参考；整机断电后必须重新回零。";
            _owner.ReportMessage(message);
            await RecordAsync("HomingConfirmed", message);
        }
        catch (Exception ex)
        {
            var message = $"确认回零被拒绝：{ex.Message}";
            _owner.ReportMessage(message);
            await RecordAsync("HomingConfirmRejected", message);
        }
        finally { _owner.NotifyDeviceProperties(); Refresh(); }
    }

    /// <summary>
    /// One press may travel at most this far, in the axis's own unit. The operator sets it per axis; the value the
    /// press actually uses is this one, so a missing configuration value can never mean unbounded motion.
    /// </summary>
    public string JogMaxStepX
    {
        get => _jogMaxStepX;
        set { if (Set(ref _jogMaxStepX, value)) NotifyHoldProperties(); }
    }

    public string JogMaxStepA
    {
        get => _jogMaxStepA;
        set { if (Set(ref _jogMaxStepA, value)) NotifyHoldProperties(); }
    }

    public string JogMaxStepB
    {
        get => _jogMaxStepB;
        set { if (Set(ref _jogMaxStepB, value)) NotifyHoldProperties(); }
    }

    public string PositionTargetX
    {
        get => _positionTargetX;
        set { if (Set(ref _positionTargetX, value)) NotifyHoldProperties(); }
    }

    public string PositionTargetA
    {
        get => _positionTargetA;
        set { if (Set(ref _positionTargetA, value)) NotifyHoldProperties(); }
    }

    public string PositionTargetB
    {
        get => _positionTargetB;
        set { if (Set(ref _positionTargetB, value)) NotifyHoldProperties(); }
    }

    public bool IsHoldMotionActive => _coordinator.HoldMotion.IsActive;
    public bool CanJogX => CanHoldAxis(EngineeringAxis.X) && HasUsableBudget(_jogMaxStepX);
    public bool CanJogA => CanHoldAxis(EngineeringAxis.A) && HasUsableBudget(_jogMaxStepA);
    public bool CanJogB => CanHoldAxis(EngineeringAxis.B) && HasUsableBudget(_jogMaxStepB);
    public bool CanPositionX => CanPosition(EngineeringAxis.X, _positionTargetX);
    public bool CanPositionA => CanPosition(EngineeringAxis.A, _positionTargetA);
    public bool CanPositionB => CanPosition(EngineeringAxis.B, _positionTargetB);
    public string HoldMotionBlocker => HoldBlocker(_jogMaxStepX);
    public string JogBlockerX => HoldBlocker(_jogMaxStepX);
    public string JogBlockerA => HoldBlocker(_jogMaxStepA);
    public string JogBlockerB => HoldBlocker(_jogMaxStepB);
    public string PositionBlockerX => PositionBlocker(EngineeringAxis.X, _positionTargetX);
    public string PositionBlockerA => PositionBlocker(EngineeringAxis.A, _positionTargetA);
    public string PositionBlockerB => PositionBlocker(EngineeringAxis.B, _positionTargetB);
    public string HoldMotionLastResult => _lastHoldMessage;

    /// <summary>Live travel of the press that is currently down, so the operator can watch the budget shrink.</summary>
    public string HoldMotionText
    {
        get
        {
            var hold = _coordinator.HoldMotion;
            if (!hold.IsActive) return _lastHoldMessage;
            var unit = hold.Axis == EngineeringAxis.X ? "mm" : "°";
            var travel = $"已移动 {hold.Traveled:F3} {unit} · 剩余 {hold.Remaining:F3} {unit}";
            if (hold.Kind != HoldMotionKind.Positioning) return $"{hold.Describe()} · {travel}";
            var reached = hold.Reached ? " · 已到位" : "";
            return $"{hold.Describe()} · {travel} · 目标 {(hold.Target ?? 0):F3} {unit}{reached}";
        }
    }

    /// <summary>
    /// Which coordinate direction each axis's JOG+ button travels, straight from the configured mapping. The panel
    /// states it because the app cannot read the mechanics: a machine that was found to jog the wrong way is
    /// corrected here, and the operator must be able to see which way a press will go before pressing.
    /// </summary>
    public string JogDirectionText =>
        $"点动方向（JOG+）：{string.Join(" · ", new[] { EngineeringAxis.X, EngineeringAxis.A, EngineeringAxis.B }.Select(AxisJogDirectionText))}；勾选“JOG+ 取反”后该轴朝坐标减小方向运动，只影响手动点动，不回写任何轴参数。";

    private string AxisJogDirectionText(EngineeringAxis axis) =>
        $"{axis} 轴 {(IsJogDirectionInverted(axis) ? "取反（坐标减小）" : "坐标增大")}";

    private bool IsJogDirectionInverted(EngineeringAxis axis) =>
        _coordinator.TryGetMotionLimits(axis)?.JogDirectionInverted ?? false;

    public string XAxisCoordinate => CoordinateText(EngineeringAxis.X);
    public string AAxisCoordinate => CoordinateText(EngineeringAxis.A);
    public string BAxisCoordinate => CoordinateText(EngineeringAxis.B);
    public string XAxisHomingText => HomingText(EngineeringAxis.X);
    public string AAxisHomingText => HomingText(EngineeringAxis.A);
    public string BAxisHomingText => HomingText(EngineeringAxis.B);
    public Brush XAxisHomingBrush => HomingBrush(EngineeringAxis.X);
    public Brush AAxisHomingBrush => HomingBrush(EngineeringAxis.A);
    public Brush BAxisHomingBrush => HomingBrush(EngineeringAxis.B);

    private string CoordinateText(EngineeringAxis axis)
    {
        if (_coordinator.LatestSnapshot is not { } snapshot) return "状态未知";
        var unit = axis == EngineeringAxis.X ? "mm" : "°";
        var value = axis switch
        {
            EngineeringAxis.X => snapshot.X.Position.X.Value,
            EngineeringAxis.A => snapshot.A.Position.A.Value,
            EngineeringAxis.B => snapshot.B.Position.B.Value,
            _ => double.NaN
        };
        return double.IsFinite(value) ? $"{value:F2} {unit}" : "状态未知";
    }

    private string HomingText(EngineeringAxis axis)
    {
        if (_coordinator.LatestSnapshot is not { } snapshot) return "回零未确认";
        var state = axis switch
        {
            EngineeringAxis.X => snapshot.X,
            EngineeringAxis.A => snapshot.A,
            EngineeringAxis.B => snapshot.B,
            _ => null
        };
        if (state is null) return "回零未确认";
        if (state.Alarm) return "报警";
        return state.Homed ? "已回零" : "未回零";
    }

    private Brush HomingBrush(EngineeringAxis axis) => HomingText(axis) switch
    {
        "已回零" => Brushes.SeaGreen,
        "报警" => Brushes.Firebrick,
        _ => Brushes.SlateGray
    };

    private string InitialJogMaxStep(EngineeringAxis axis)
    {
        var configured = _coordinator.TryGetMotionLimits(axis)?.MaxJogDistance ?? 0;
        return configured > 0
            ? configured.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
            : "1.00";
    }

    private bool CanHoldAxis(EngineeringAxis axis) =>
        _owner.IsEngineer && _owner.Operator.IsConnected && !_coordinator.IsBatchDemoActive &&
        (_coordinator.HoldMotion is { IsActive: false } || _coordinator.HoldMotion.Axis == axis);

    private bool CanPosition(EngineeringAxis axis, string targetText) =>
        CanHoldAxis(axis) && AxisHomed(axis) && !AxisSoftLimitActive(axis) &&
        TryParseTarget(targetText, out var target) && TargetWithinSafeRange(axis, target);

    /// <summary>A budget of zero is legal but means the axis may not move, so a press is pointless and stays disabled.</summary>
    private static bool HasUsableBudget(string text) => TryParseBudget(text, out var budget) && budget > 0;

    internal static bool TryParseBudget(string value, out double budget) =>
        double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out budget) &&
        double.IsFinite(budget) &&
        budget >= 0;

    private bool AxisHomed(EngineeringAxis axis) => _coordinator.LatestSnapshot is { } snapshot && (axis switch
    {
        EngineeringAxis.X => snapshot.X.Homed,
        EngineeringAxis.A => snapshot.A.Homed,
        EngineeringAxis.B => snapshot.B.Homed,
        _ => false
    });

    private bool AxisSoftLimitActive(EngineeringAxis axis) => _coordinator.LatestSnapshot is { } snapshot && (axis switch
    {
        EngineeringAxis.X => snapshot.X.SoftLimitActive,
        EngineeringAxis.A => snapshot.A.SoftLimitActive,
        EngineeringAxis.B => snapshot.B.SoftLimitActive,
        _ => true
    });

    private static bool TryParseTarget(string value, out double target) =>
        double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out target) &&
        double.IsFinite(target);

    private bool TargetWithinSafeRange(EngineeringAxis axis, double target)
    {
        var limits = _coordinator.AxisSoftLimits;
        return axis switch
        {
            EngineeringAxis.X => target >= limits.XMin.Value && target <= limits.XMax.Value,
            EngineeringAxis.A => target >= limits.AMin.Value && target <= limits.AMax.Value,
            EngineeringAxis.B => target >= limits.BMin.Value && target <= limits.BMax.Value,
            _ => false
        };
    }

    private string HoldBlocker(string budgetText)
    {
        if (!_owner.IsEngineer) return "需要设备工程师登录后才能执行工程轴动作。";
        if (!_owner.Operator.IsConnected) return "控制器未连接，无法执行工程轴动作。";
        if (_coordinator.IsBatchDemoActive) return "批量演示进行中，拒绝工程动作。请先停止批量演示。";
        if (_coordinator.HoldMotion is { IsActive: true } hold) return $"已有按住动作未结束（{hold.Describe()}）。";
        if (!TryParseBudget(budgetText, out var budget)) return "请先输入点动最大步进（本轴单位，使用小数点，例如 1.00，不得小于 0）。";
        if (budget <= 0) return "点动最大步进为 0，按住动作不会移动。请先输入大于 0 的步进距离。";
        return "";
    }

    private string PositionBlocker(EngineeringAxis axis, string targetText)
    {
        if (!_owner.IsEngineer) return "需要设备工程师登录后才能执行工程轴动作。";
        if (!_owner.Operator.IsConnected) return "控制器未连接，无法执行工程轴动作。";
        if (_coordinator.IsBatchDemoActive) return "批量演示进行中，拒绝工程动作。请先停止批量演示。";
        if (_coordinator.HoldMotion is { IsActive: true } hold) return $"已有按住动作未结束（{hold.Describe()}）。";
        if (!AxisHomed(axis)) return $"{axis} 轴未回零，不允许定位。请先在“伺服回零”页执行 {axis} 轴回零。";
        if (AxisSoftLimitActive(axis)) return $"{axis} 轴已触发软限位，请先排除限位状态。";
        if (!TryParseTarget(targetText, out var target)) return "请先输入有效的目标坐标（本轴单位，使用小数点，例如 12.50）。";
        if (!TargetWithinSafeRange(axis, target)) return $"{axis} 轴目标超出预留 {JobCoordinator.SoftLimitSafetyMargin:F0} 裕量的软限位安全范围。";
        return "";
    }

    private void BeginHoldMotion(string parameter)
    {
        // The press and its release can both arrive before the async begin finishes; the token lets the release
        // invalidate an in-flight begin so a quick tap can never leave an axis running.
        var token = Interlocked.Increment(ref _holdToken);
        _ = PressHoldMotionAsync(parameter, token);
    }

    private void EndHoldMotion()
    {
        Interlocked.Increment(ref _holdToken);
        _ = ReleaseHoldMotionAsync("已松开按钮");
    }

    /// <summary>
    /// Press entry point for the hold buttons. The token ties the press to its release: passing null (tests only)
    /// skips the "was it already released?" check, products always pass the token taken at press time.
    /// </summary>
    public async Task PressHoldMotionAsync(string parameter, long? token = null)
    {
        try
        {
            _owner.RequireEngineerAccess();
            if (!TryParseHoldParameter(parameter, out var axis, out var direction))
                throw new InvalidOperationException("按住动作参数无效。");
            var unit = axis == EngineeringAxis.X ? "mm" : "°";
            string message;
            if (direction is { } sign)
            {
                var budgetText = BudgetFor(axis);
                if (!TryParseBudget(budgetText, out var budget))
                    throw new InvalidOperationException("请先输入点动最大步进（本轴单位，使用小数点，例如 1.00，不得小于 0）。");
                await _coordinator.BeginJogHoldAsync(axis, sign, budget, CancellationToken.None);
                var flipped = IsJogDirectionInverted(axis) ? "；本轴已设置 JOG+ 取反，本次朝坐标减小方向运动" : "";
                message = $"已向真实控制器下发 {axis} 轴 JOG{(sign > 0 ? "+" : "−")}（按住动作）：本次目标移动 {_coordinator.HoldMotion.MaxDistance:F2} {unit}，到位自动停止；中途松开立即停止{flipped}。";
                _owner.ReportMessage(message);
                await RecordAsync("JogStarted", message);
            }
            else
            {
                // Same order as the button's blocker text, so the message the operator reads matches the tooltip
                // that kept the button disabled: homing first, then the target.
                if (!AxisHomed(axis))
                    throw new InvalidOperationException($"{axis} 轴未回零，拒绝定位。请先执行 {axis} 轴回零。");
                if (!TryParseTarget(TargetFor(axis), out var target))
                    throw new InvalidOperationException("请先输入有效的目标坐标（本轴单位，使用小数点，例如 12.50）。");
                await _coordinator.BeginPositioningHoldAsync(axis, target, CancellationToken.None);
                message = $"已向真实控制器下发 {axis} 轴定位 → {target:F2} {unit}（按住动作）：松开按钮立即停止，到达目标自动停止。";
                _owner.ReportMessage(message);
                await RecordAsync("PositioningStarted", message);
            }

            if (token is { } pressed && Volatile.Read(ref _holdToken) != pressed)
                await ReleaseHoldMotionAsync("已松开按钮");
        }
        catch (Exception ex)
        {
            var message = $"按住动作被拒绝：{ex.Message}";
            _lastHoldMessage = message;
            _owner.ReportMessage(message);
            await RecordAsync("HoldMotionRejected", message);
        }
        finally { _owner.NotifyDeviceProperties(); Refresh(); }
    }

    /// <summary>
    /// Ends the press. Deliberately does not require engineer access: leaving the role, a fault or an operator
    /// reaching for the stop must all be able to stop the axis that a press started.
    /// </summary>
    /// <summary>Release entry point; the click-to-stop path and role changes also call it, hence internal.</summary>
    public async Task ReleaseHoldMotionAsync(string reason)
    {
        try
        {
            if (!_coordinator.HoldMotion.IsActive) return;
            await _coordinator.EndHoldMotionAsync(reason, CancellationToken.None);
        }
        catch (Exception ex)
        {
            var message = $"按住动作停止失败：{ex.Message}";
            _lastHoldMessage = message;
            _owner.ReportMessage(message);
            await RecordAsync("HoldMotionStopFailed", message);
        }
        finally { _owner.NotifyDeviceProperties(); Refresh(); }
    }

    private static bool TryParseHoldParameter(string parameter, out EngineeringAxis axis, out int? direction)
    {
        direction = null;
        axis = EngineeringAxis.X;
        if (parameter.Length is not (1 or 2)) return false;
        var parsed = parameter[0] switch
        {
            'X' => EngineeringAxis.X,
            'A' => EngineeringAxis.A,
            'B' => EngineeringAxis.B,
            _ => (EngineeringAxis)(-1)
        };
        if (!Enum.IsDefined(parsed)) return false;
        axis = parsed;
        if (parameter.Length == 1) return true;
        if (parameter[1] is not ('+' or '-')) return false;
        direction = parameter[1] == '+' ? 1 : -1;
        return true;
    }

    private string TargetFor(EngineeringAxis axis) => axis switch
    {
        EngineeringAxis.X => _positionTargetX,
        EngineeringAxis.A => _positionTargetA,
        EngineeringAxis.B => _positionTargetB,
        _ => ""
    };

    private string BudgetFor(EngineeringAxis axis) => axis switch
    {
        EngineeringAxis.X => _jogMaxStepX,
        EngineeringAxis.A => _jogMaxStepA,
        EngineeringAxis.B => _jogMaxStepB,
        _ => ""
    };

    private void OnHoldMotionChanged(object? sender, EventArgs e) => _owner.RunOnUiThread(() =>
    {
        var stop = _coordinator.LastHoldStop;
        if (stop is not null && stop.Sequence != _reportedHoldStopSequence)
        {
            _reportedHoldStopSequence = stop.Sequence;
            var (eventType, message) = DescribeHoldStop(stop);
            _lastHoldMessage = message;
            _owner.ReportMessage(message);
            _ = RecordAsync(eventType, message);
        }
        Refresh();
    });

    private static (string EventType, string Message) DescribeHoldStop(HoldMotionStop stop)
    {
        var unit = stop.Axis == EngineeringAxis.X ? "mm" : "°";
        // A jog that came to rest inside its step stopped for a reason other than using the step up — a soft limit,
        // or a stop from outside the press — and the record must not claim the axis travelled the full step.
        var usedUpTheStep = stop.Traveled >= stop.MaxDistance - HoldMotionState.Tolerance;
        if (stop.AutoStopped && stop.Kind == HoldMotionKind.Jog && stop.Reason.Contains("软限位安全边界"))
            return ("JogLimitReached", $"{stop.Axis} 轴已到软限位安全边界：本次移动 {stop.Traveled:F3} {unit}，按住动作已自动停止。");
        if (stop.AutoStopped && stop.Kind == HoldMotionKind.Jog && usedUpTheStep)
            return ("JogLimitReached",
                $"{stop.Axis} 轴已达点动最大步进距离 {stop.MaxDistance:F3} {unit}（本次实际移动 {stop.Traveled:F3} {unit}）：按住动作已自动停止；松开按钮后可重新按住继续。");
        if (stop.AutoStopped && stop.Kind == HoldMotionKind.Jog)
            return ("JogStopped",
                $"{stop.Axis} 轴点动提前停止：本次实际移动 {stop.Traveled:F3} {unit}，未走满点动最大步进 {stop.MaxDistance:F3} {unit}。请确认该轴软限位与轴状态。");
        if (stop.AutoStopped && stop.Kind == HoldMotionKind.Positioning)
            return ("PositioningReached", $"{stop.Axis} 轴定位结束：{stop.Reason}；本次移动 {stop.Traveled:F3} {unit}。");
        return stop.Kind == HoldMotionKind.Positioning
            ? ("PositioningStopped", $"{stop.Axis} 轴定位已停止（{stop.Reason}）：本次移动 {stop.Traveled:F3} {unit}。")
            : ("JogStopped", $"{stop.Axis} 轴点动已停止（{stop.Reason}）：本次移动 {stop.Traveled:F3} {unit}。");
    }

    private void NotifyHoldProperties()
    {
        OnPropertyChanged(nameof(JogMaxStepX));
        OnPropertyChanged(nameof(JogMaxStepA));
        OnPropertyChanged(nameof(JogMaxStepB));
        OnPropertyChanged(nameof(PositionTargetX));
        OnPropertyChanged(nameof(PositionTargetA));
        OnPropertyChanged(nameof(PositionTargetB));
        OnPropertyChanged(nameof(IsHoldMotionActive));
        OnPropertyChanged(nameof(CanJogX));
        OnPropertyChanged(nameof(CanJogA));
        OnPropertyChanged(nameof(CanJogB));
        OnPropertyChanged(nameof(CanPositionX));
        OnPropertyChanged(nameof(CanPositionA));
        OnPropertyChanged(nameof(CanPositionB));
        OnPropertyChanged(nameof(HoldMotionBlocker));
        OnPropertyChanged(nameof(JogBlockerX));
        OnPropertyChanged(nameof(JogBlockerA));
        OnPropertyChanged(nameof(JogBlockerB));
        OnPropertyChanged(nameof(PositionBlockerX));
        OnPropertyChanged(nameof(PositionBlockerA));
        OnPropertyChanged(nameof(PositionBlockerB));
        OnPropertyChanged(nameof(HoldMotionText));
        OnPropertyChanged(nameof(HoldMotionLastResult));
        OnPropertyChanged(nameof(JogDirectionText));
        OnPropertyChanged(nameof(XAxisCoordinate));
        OnPropertyChanged(nameof(AAxisCoordinate));
        OnPropertyChanged(nameof(BAxisCoordinate));
        OnPropertyChanged(nameof(XAxisHomingText));
        OnPropertyChanged(nameof(AAxisHomingText));
        OnPropertyChanged(nameof(BAxisHomingText));
        OnPropertyChanged(nameof(XAxisHomingBrush));
        OnPropertyChanged(nameof(AAxisHomingBrush));
        OnPropertyChanged(nameof(BAxisHomingBrush));
        OnPropertyChanged(nameof(EngineerDetailRows));
    }

    private async Task StopEngineeringAxisAsync(EngineeringAxis axis)
    {
        try
        {
            _owner.RequireEngineerAccess();
            await _coordinator.StopAxisAsync(axis, CancellationToken.None);
            var message = $"已向真实控制器请求停止 {axis} 轴，并强制关闭 TTL。";
            _owner.ReportMessage(message);
            await RecordAsync("EngineeringAxisStopped", message);
        }
        catch (Exception ex)
        {
            var message = $"停止 {axis} 轴失败：{ex.Message}";
            _owner.ReportMessage(message);
            await RecordAsync("EngineeringAxisStopFailed", message);
        }
        finally { _owner.NotifyDeviceProperties(); Refresh(); }
    }

    private async Task StartManualLaserAsync()
    {
        if (!CanTurnManualLaserOn) return;
        try
        {
            _owner.RequireEngineerAccess();
            await _coordinator.StartManualLaserTestAsync(CancellationToken.None);
            _manualLaserFaultLocked = false;
            _manualLaserOn = _coordinator.LatestSnapshot?.Laser == OutputState.On;
            if (!_manualLaserOn) throw new InvalidOperationException("控制器未确认 TTL 已开启。");
            _manualLaserStartedTimestamp = Stopwatch.GetTimestamp();
            _manualLaserLastResult = "控制器已确认激光输出开启。";
            _owner.ReportMessage(_manualLaserLastResult);
            await RecordAsync("ManualLaserStarted", ManualLaserAuditText("控制器已确认开启"));
        }
        catch (Exception error)
        {
            _manualLaserOn = false;
            _manualLaserLastResult = $"手动开光被拒绝：{error.Message}";
            _owner.ReportMessage(_manualLaserLastResult);
            await RecordAsync("ManualLaserRejected", ManualLaserAuditText(error.Message));
        }
        finally { _owner.NotifyDeviceProperties(); NotifyManualLaserProperties(); }
    }

    private async Task StopManualLaserAsync(string reason)
    {
        if (_manualLaserStopInProgress) return;
        _manualLaserStopInProgress = true;
        try
        {
            await _coordinator.StopManualLaserTestAsync(reason, CancellationToken.None);
            _manualLaserOn = false;
            var confirmedOff = _coordinator.LatestSnapshot?.Laser == OutputState.Off;
            _manualLaserFaultLocked = !confirmedOff;
            _manualLaserLastResult = confirmedOff ? $"已确认关闭：{reason}。" : $"关光状态未知：{reason}。";
            _owner.ReportMessage(_manualLaserLastResult);
            await RecordAsync("ManualLaserStopped", ManualLaserAuditText(_manualLaserLastResult, ManualLaserElapsed()));
        }
        catch (Exception error)
        {
            _manualLaserOn = false;
            _manualLaserFaultLocked = true;
            _manualLaserLastResult = $"关光状态未知：{error.Message}";
            _owner.ReportMessage(_manualLaserLastResult);
            await RecordAsync("ManualLaserStopFailed", ManualLaserAuditText(error.Message, ManualLaserElapsed()));
        }
        finally
        {
            _manualLaserStartedTimestamp = 0;
            _manualLaserStopInProgress = false;
            _owner.NotifyDeviceProperties();
            NotifyManualLaserProperties();
        }
    }

    private TimeSpan? ManualLaserElapsed() => _manualLaserStartedTimestamp == 0
        ? null
        : Stopwatch.GetElapsedTime(_manualLaserStartedTimestamp);

    private string ManualLaserAuditText(string result, TimeSpan? duration = null) =>
        $"操作者 {_owner.CurrentRole} · 输出 {_configuration?.LaserOutput.ToString() ?? "未配置"} · {(_configuration is { LaserActiveHigh: true } ? "高电平有效" : "低电平有效")} · " +
        (duration is null ? "持续时间待结束" : $"实际持续 {duration.Value.TotalSeconds:F3} 秒") + $" · {result}";

    private void NotifyManualLaserProperties()
    {
        OnPropertyChanged(nameof(IsManualLaserFaultLocked));
        OnPropertyChanged(nameof(CanTurnManualLaserOn));
        OnPropertyChanged(nameof(ManualLaserStatus));
        OnPropertyChanged(nameof(ManualLaserStatusBrush));
        OnPropertyChanged(nameof(ManualLaserLastResult));
        if (StartManualLaserCommand is AsyncCommand start) start.NotifyCanExecuteChanged();
    }

    private async Task RecordAsync(string eventType, string summary)
    {
        try { await _owner.RecordAsync(eventType, summary); }
        catch { /* Recording cannot affect a safety action. */ }
    }

    private static EngineeringAxis ParseEngineeringAxis(object? value) => value switch
    {
        "X" => EngineeringAxis.X,
        "A" => EngineeringAxis.A,
        "B" => EngineeringAxis.B,
        _ => throw new InvalidOperationException("工程轴参数无效。")
    };

    private void NotifyTabProperties()
    {
        OnPropertyChanged(nameof(EngineerTabDescription));
        OnPropertyChanged(nameof(EngineerConfigurationTitle));
        OnPropertyChanged(nameof(EngineerConfigurationText));
        OnPropertyChanged(nameof(EngineerDetailRows));
        OnPropertyChanged(nameof(AxisParameterRows));
        OnPropertyChanged(nameof(AxisDynamicParameterRows));
        OnPropertyChanged(nameof(AxisDynamicParametersText));
        OnPropertyChanged(nameof(GuidanceItems));
    }
}
