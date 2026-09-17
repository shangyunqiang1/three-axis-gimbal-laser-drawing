using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Media;
using LaserDrawing.Application;
using LaserDrawing.Device;
using LaserDrawing.Domain;

namespace LaserDrawing.App;

public sealed class EngineerViewModel : ObservableViewModel
{
    private readonly MainWindowViewModel _owner;
    private readonly JobCoordinator _coordinator;
    private readonly MachineConfigurationSummary? _configuration;
    private string _engineerTab = "轴状态";
    private bool _manualLaserOn;
    private bool _manualLaserFaultLocked;
    private bool _manualLaserStopInProgress;
    private long _manualLaserStartedTimestamp;
    private string _manualLaserLastResult = "尚未手动控制激光输出。";

    public EngineerViewModel(
        MainWindowViewModel owner,
        JobCoordinator coordinator,
        MachineConfigurationSummary? configuration = null)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _configuration = configuration;

        EngineerTabs = ["轴状态", "轴设置", "伺服回零", "手动动作", "机构标定", "工艺配方", "激光控制"];
        SelectEngineerTabCommand = new RelayCommand(value => EngineerTab = value as string ?? "轴状态");
        HomeAxisCommand = new AsyncCommand(value => StartHomingAsync(ParseEngineeringAxis(value)));
        ApplyAxisProfileCommand = new AsyncCommand(value => ApplyAxisProfileAsync(ParseEngineeringAxis(value)));
        JogAxisCommand = new AsyncCommand(value => StartJogAsync(value as string ?? ""));
        StopEngineeringAxisCommand = new AsyncCommand(value => StopEngineeringAxisAsync(ParseEngineeringAxis(value)));
        StartManualLaserCommand = new AsyncCommand(_ => StartManualLaserAsync(), _ => CanTurnManualLaserOn);
        StopManualLaserCommand = new AsyncCommand(_ => StopManualLaserAsync("手动关闭"));
    }

    public IReadOnlyList<string> EngineerTabs { get; }

    public ICommand SelectEngineerTabCommand { get; }
    public ICommand HomeAxisCommand { get; }
    public ICommand ApplyAxisProfileCommand { get; }
    public ICommand JogAxisCommand { get; }
    public ICommand StopEngineeringAxisCommand { get; }
    public ICommand StartManualLaserCommand { get; }
    public ICommand StopManualLaserCommand { get; }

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
            ? "请在“轴设置”中填写真实控制器 IP，校验并安全应用配置。"
            : "请连接控制器并读取真实状态；未连接时不会使用演示数据伪造遥测。";

    public IReadOnlyList<string> GuidanceItems => EngineerTab switch
    {
        "轴状态" => ["• 只显示真实控制器快照。", "• 未配置或读取失败时保持“状态未知”。", "• 软件停止不等同于急停。"],
        "轴设置" => ["• 修改前先重新加载当前配置。", "• 在线应用要求三轴静止、缓存为空。", "• 参数格式和行程会在保存前校验。"],
        "伺服回零" => ["• 回零由伺服本身完成。", "• 程序直接使用伺服返回坐标。", "• 下发后等待状态位确认。"],
        "手动动作" => ["• 当前 JOG 需使用对应“停止轴”结束。", "• 动作前确认行程和软限位。", "• 软件停止不能替代急停。"],
        "机构标定" => ["• 修改后先校验，再保存到 machine.json。", "• 保存后会立即替换后续规划模型。", "• 参数变化会使已有轨迹失效。"],
        "工艺配方" => ["• 配方值实际参与预检和轨迹规划。", "• 修改后必须重新预检。", "• 正式任务仍受控制器容量限制。"],
        "激光控制" => ["• 点击按钮直接打开或关闭输出。", "• 输出状态以控制器读回为准。", "• 软件停止会请求关闭输出。"],
        _ => []
    };

    public string EngineerTabDescription => EngineerTab switch
    {
        "轴状态" => "实时读取 X/A/B 伺服位置、回零、报警与运动状态；不从演示数据伪造状态。",
        "轴设置" => "显示加载的机器配置与实际通信结果；在线写入使用控制器状态和参数校验。",
        "伺服回零" => "回零状态由伺服状态位读回；尚未确认回零指令与状态位之前不下发动作。",
        "手动动作" => "点动属于高风险运动。未获设备行程、速度和停止语义批准时保持锁定。",
        "机构标定" => "按 X 直线轴、A 方位轴、B 俯仰轴和激光安装位姿建立射线模型；保存后的参数用于后续预检，逆解使用当前 Dp/Xc/ΔZ。",
        "工艺配方" => "此处修改会进入预检与轨迹规划；重新预检后才可用于真实任务。",
        "激光控制" => "TTL 状态从控制器输出读回；软件停止始终优先请求关闭 TTL。",
        _ => "工程页状态未知。"
    };

    public string EngineerConfigurationTitle => EngineerTab switch
    {
        "工艺配方" => "当前参与规划的配方",
        "激光控制" => "加载的 TTL 配置与读回状态",
        "机构标定" => "加载的机构标定",
        _ => "真实设备与机器配置"
    };

    public string EngineerConfigurationText => EngineerTab switch
    {
        "工艺配方" => $"{_owner.Operator.SelectedRecipeName} · {_owner.Operator.CurrentRecipe.Version} · {_owner.Operator.DrawingSpeed} mm/s · 容差 {_owner.Operator.SegmentTolerance} mm · 缓冲 {_owner.Operator.EffectiveBufferCapacity} 项",
        "激光控制" => _configuration is null
            ? $"未加载 machine.json；输出读回：{_owner.Operator.LaserText}"
            : $"输出 {_configuration.LaserOutput} · {(_configuration.LaserActiveHigh ? "高电平有效" : "低电平有效")} · 读回：{_owner.Operator.LaserText}",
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
        "轴设置" =>
        [
            new("控制器", _configuration?.ControllerModel ?? "未加载", "来自 machine.json"),
            new("轴映射", IsConnectedConfiguration ? $"X={_configuration!.XAxis}，A={_configuration.AAxis}，B={_configuration.BAxis}" : "未配置", "仅展示已加载配置，不伪造驱动参数"),
            new("固件", _configuration?.Firmware ?? "未配置", "控制器探测记录"),
            new("参数写入", "锁定", "在线应用时校验控制器状态")
        ],
        "伺服回零" =>
        [
            new("X 轴回零", _owner.Operator.XAxisStatus, "状态位实时读回"),
            new("A 轴回零", _owner.Operator.AAxisStatus, "状态位实时读回"),
            new("B 轴回零", _owner.Operator.BAxisStatus, "状态位实时读回"),
            new("回零状态位", _configuration is { HomedStatusMask: not 0 } ? $"0x{_configuration.HomedStatusMask:X}" : "未配置", "未确认时拒绝下发回零")
        ],
        "手动动作" =>
        [
            new("设备状态", _owner.Operator.StateText, "实时作业状态"),
            new("点动", "锁定", "需固定安全速度、行程与松手停止语义"),
            new("当前坐标", _owner.Operator.CoordinateText, "实际控制器快照"),
            new("软件停止", "可用", "关闭 TTL 并取消/清空运动缓冲；不替代急停")
        ],
        "机构标定" =>
        [
            new("标定版本", _owner.Operator.KinematicsModelVersion ?? "未加载", Calibration is null ? "在“机构标定”页填写、校验并保存" : $"ray-plane-v{Calibration.SchemaVersion}"),
            new("轴系 / 零位", "X 直线 · A 方位 · B 俯仰；X=A=B=0", "纸面中心 U=V=0"),
            new("行程", "X ±75 mm · A ±38° · B ±25°", "逆解越界即拒绝"),
            new("传动", Calibration is null ? "未配置" : $"X {Calibration.XLeadMmPerRevolution:F2} mm/rev · A/B {Calibration.AReductionRatio:F0}/{Calibration.BReductionRatio:F0}", "结构图初值 11.5 / 100 / 100"),
            new("纸面", $"Dp {_owner.Operator.PaperDistance} mm · W×H {_owner.Operator.Width}×{_owner.Operator.Height} mm", $"Xc {_owner.Operator.CenterX} mm · ΔZ {_owner.Operator.VerticalOffset} mm · n = −dL"),
            new("激光安装 tL", Calibration is null ? "未配置" : $"[{Calibration.LaserOffsetX:F3}, {Calibration.LaserOffsetY:F3}, {Calibration.LaserOffsetZ:F3}] mm", Calibration is null ? "machine.json" : $"RL yaw/pitch/roll = {Calibration.LaserYawDegrees:F3}/{Calibration.LaserPitchDegrees:F3}/{Calibration.LaserRollDegrees:F3}°"),
            new("轴系误差", Calibration is null ? "未配置" : $"Δp=[{Calibration.AxisOffsetX:F3}, {Calibration.AxisOffsetY:F3}, {Calibration.AxisOffsetZ:F3}] mm · εAB={Calibration.AxisOrthogonalityErrorDegrees:F4}°", "实测后写入受控配置"),
            new("基准面回差 δLB", Calibration is null ? "未配置" : $"{Calibration.LaserBaselineOffsetMm:F3} mm", $"|δLB| ≤ {KinematicCalibration.LaserBaselineToleranceMm:F2} mm"),
            new("规划状态", _owner.Operator.KinematicsModelVersion is null ? "锁定" : "结构正/逆解可用于预检", "激光射线与 Dp 纸面求交并验证回投误差"),
            new("机构写入", "可编辑", "在“机构标定”页校验并保存")
        ],
        "工艺配方" =>
        [
            new("当前配方", _owner.Operator.SelectedRecipeName, _owner.Operator.CurrentRecipe.Version),
            new("绘制速度", $"{_owner.Operator.DrawingSpeed} mm/s", "实际进入轨迹估时和预检"),
            new("线段容差", $"{_owner.Operator.SegmentTolerance} mm", "实际进入预检"),
            new("缓冲容量", $"{_owner.Operator.EffectiveBufferCapacity} 项", "来自已连接控制器或受控配置")
        ],
        "激光控制" =>
        [
            new("TTL 输出", IsConnectedConfiguration ? $"输出 {_configuration!.LaserOutput}" : "未配置", "来自 machine.json"),
            new("有效电平", _configuration is { LaserActiveHigh: true } ? "高电平有效" : "低电平有效", "来自 machine.json"),
            new("实际读回", _owner.Operator.LaserText, "控制器数字输出读回"),
            new("手动输出", _coordinator.IsManualLaserTestActive ? "已开启" : "已关闭", "点击按钮控制，按实际读回确认")
        ],
        _ => []
    };

    public void Refresh()
    {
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
        NotifyManualLaserProperties();
    }

    public bool IsManualLaserFaultLocked => _manualLaserFaultLocked;
    public bool CanTurnManualLaserOn => _owner.IsEngineer && _owner.Operator.IsConnected && !_coordinator.IsManualLaserTestActive;
    public string ManualLaserStatus => _manualLaserFaultLocked
        ? "故障锁定：未确认激光已关闭"
        : _manualLaserOn || _coordinator.IsManualLaserTestActive || _coordinator.LatestSnapshot?.Laser == OutputState.On
        ? "激光输出已开启"
        : _coordinator.LatestSnapshot?.Laser == OutputState.Off ? "激光输出已关闭" : "激光输出状态未知";
    public Brush ManualLaserStatusBrush => _manualLaserFaultLocked || _manualLaserOn || _coordinator.IsManualLaserTestActive
        ? Brushes.Firebrick
        : Brushes.SlateGray;
    public string ManualLaserLastResult => _manualLaserLastResult;
    public void OnRoleChanged()
    {
        if (!_owner.IsEngineer && _coordinator.IsManualLaserTestActive)
            _ = StopManualLaserAsync("退出设备工程师身份");
        Refresh();
    }

    private bool IsConnectedConfiguration => _configuration is { IsConnectionConfigured: true };
    private KinematicCalibration? Calibration => _configuration?.Kinematics;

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

    private async Task ApplyAxisProfileAsync(EngineeringAxis axis)
    {
        try
        {
            _owner.RequireEngineerAccess();
            await _coordinator.ApplyAxisProfileAsync(axis, CancellationToken.None);
            var message = $"已将 {axis} 轴驱动参数和软限位写入真实控制器。";
            _owner.ReportMessage(message);
            await RecordAsync("AxisProfileApplied", message);
        }
        catch (Exception ex)
        {
            var message = $"{axis} 轴参数写入被拒绝：{ex.Message}";
            _owner.ReportMessage(message);
            await RecordAsync("AxisProfileRejected", message);
        }
        finally { _owner.NotifyDeviceProperties(); Refresh(); }
    }

    private async Task StartJogAsync(string parameter)
    {
        try
        {
            _owner.RequireEngineerAccess();
            if (parameter.Length != 2 || parameter[1] is not ('+' or '-'))
                throw new InvalidOperationException("点动参数无效。");

            var axis = ParseEngineeringAxis(parameter[..1]);
            var direction = parameter[1] == '+' ? 1 : -1;
            await _coordinator.StartJogAsync(axis, direction, CancellationToken.None);
            var message = $"已向真实控制器下发 {axis} 轴 JOG{parameter[1]}；必须使用“停止该轴”结束点动。";
            _owner.ReportMessage(message);
            await RecordAsync("JogStarted", message);
        }
        catch (Exception ex)
        {
            var message = $"点动被拒绝：{ex.Message}";
            _owner.ReportMessage(message);
            await RecordAsync("JogRejected", message);
        }
        finally { _owner.NotifyDeviceProperties(); Refresh(); }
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
        OnPropertyChanged(nameof(GuidanceItems));
    }
}
