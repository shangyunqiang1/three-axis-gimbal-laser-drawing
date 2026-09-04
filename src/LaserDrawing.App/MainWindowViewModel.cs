using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using LaserDrawing.Application;
using LaserDrawing.Device;
using LaserDrawing.Domain;

namespace LaserDrawing.App;

public sealed record PatternCard(string Id, string Name, string Icon, string Size, string Duration, string Recipe);

public sealed class MainWindowViewModel : INotifyPropertyChanged
{
    private readonly JobCoordinator _coordinator;
    private string _paperDistance = "1000.00", _width = "800.00", _height = "600.00", _centerX = "0.00", _verticalOffset = "0.00";
    private string _currentRole = "演示操作员", _patternSource = "内置图案", _engineerTab = "轴状态", _adminTab = "运行记录", _message = "";
    private int _currentStep = 1;
    private bool _operatorConfirmed = true, _canStart, _hasPrechecked;
    private PatternCard? _selectedPattern;
    private IReadOnlyList<string> _failures = [];
    private PlanSnapshot? _plan;

    public MainWindowViewModel(JobCoordinator coordinator)
    {
        _coordinator = coordinator;
        _coordinator.StateChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(StateText));
            NotifyDeviceProperties();
        };

        Patterns =
        [
            new("star", "五角星", "☆", "420 × 400 mm", "2 分 40 秒", "演示"),
            new("lotus", "莲花", "✿", "500 × 500 mm", "3 分 10 秒", "精细"),
            new("spiral", "旋涡", "◎", "460 × 460 mm", "2 分 55 秒", "演示"),
            new("heart", "爱心", "♡", "460 × 420 mm", "2 分 48 秒", "演示"),
            new("snowflake", "雪花", "❄", "520 × 520 mm", "3 分 25 秒", "精细")
        ];
        EngineerTabs = ["轴状态", "轴设置", "伺服回零", "手动动作", "软限位", "机构标定", "工艺配方", "激光控制"];
        AdministratorTabs = ["运行记录", "控制器信息", "通信统计", "配置备份"];
        SelectedPattern = Patterns[0];

        ConnectCommand = new AsyncCommand(_ => ConnectAsync());
        SelectRoleCommand = new RelayCommand(value => CurrentRole = value as string ?? "演示操作员");
        SelectPatternCommand = new RelayCommand(value =>
        {
            if (value is PatternCard pattern) SelectedPattern = pattern;
            PatternSource = "内置图案";
            CurrentStep = 1;
            InvalidatePrecheck();
        });
        SelectPatternSourceCommand = new RelayCommand(value => PatternSource = value as string ?? "内置图案");
        SelectEngineerTabCommand = new RelayCommand(value => EngineerTab = value as string ?? "轴状态");
        SelectAdministratorTabCommand = new RelayCommand(value => AdministratorTab = value as string ?? "运行记录");
        EngineerCommand = new RelayCommand(_ => CurrentRole = "设备工程师");
        PrecheckCommand = new AsyncCommand(_ => PrecheckAsync());
        StartCommand = new AsyncCommand(_ => StartAsync(), _ => CanStart);
        StopCommand = new AsyncCommand(_ => StopAsync());
        NotifyCommand = new RelayCommand(value => Message = value as string ?? "操作已完成");
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<PatternCard> Patterns { get; }
    public IReadOnlyList<string> EngineerTabs { get; }
    public IReadOnlyList<string> AdministratorTabs { get; }
    public ICommand ConnectCommand { get; }
    public ICommand SelectRoleCommand { get; }
    public ICommand SelectPatternCommand { get; }
    public ICommand SelectPatternSourceCommand { get; }
    public ICommand SelectEngineerTabCommand { get; }
    public ICommand SelectAdministratorTabCommand { get; }
    public ICommand EngineerCommand { get; }
    public ICommand PrecheckCommand { get; }
    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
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
    public bool IsConnected => _coordinator.State is not JobState.Offline;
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
    public string StateText => _coordinator.State switch
    {
        JobState.Offline => "未连接",
        JobState.ConnectedUnverified => "正在连接",
        JobState.Ready => "就绪",
        JobState.Prechecking => "预检中",
        JobState.Preloading => "预加载中",
        JobState.Running => "运行中",
        JobState.Stopping => "停止中",
        JobState.Completed => "已完成",
        _ => _coordinator.State.ToString()
    };

    public string PatternSource { get => _patternSource; set => Set(ref _patternSource, value); }
    public string EngineerTab { get => _engineerTab; set => Set(ref _engineerTab, value); }
    public string AdministratorTab { get => _adminTab; set => Set(ref _adminTab, value); }
    public string Message { get => _message; private set => Set(ref _message, value); }
    public int CurrentStep { get => _currentStep; private set => Set(ref _currentStep, value); }
    public bool HasPrechecked { get => _hasPrechecked; private set => Set(ref _hasPrechecked, value); }
    public string PaperDistance { get => _paperDistance; set { if (Set(ref _paperDistance, value)) AdvanceToPaperStep(); } }
    public string Width { get => _width; set { if (Set(ref _width, value)) AdvanceToPaperStep(); } }
    public string Height { get => _height; set { if (Set(ref _height, value)) AdvanceToPaperStep(); } }
    public string CenterX { get => _centerX; set { if (Set(ref _centerX, value)) AdvanceToPaperStep(); } }
    public string VerticalOffset { get => _verticalOffset; set { if (Set(ref _verticalOffset, value)) AdvanceToPaperStep(); } }
    public bool OperatorConfirmed { get => _operatorConfirmed; set => Set(ref _operatorConfirmed, value); }
    public bool CanStart { get => _canStart; private set => Set(ref _canStart, value); }
    public PatternCard? SelectedPattern { get => _selectedPattern; set => Set(ref _selectedPattern, value); }
    public IReadOnlyList<string> Failures { get => _failures; private set => Set(ref _failures, value); }

    private async Task ConnectAsync()
    {
        try
        {
            await _coordinator.ConnectAsync(CancellationToken.None);
            Message = $"真实控制器已连接：{_coordinator.Identity?.ControllerModel}，固件 {_coordinator.Identity?.Firmware}";
        }
        catch (Exception ex)
        {
            Message = $"真实设备连接失败：{ex.Message}";
        }
        finally { NotifyDeviceProperties(); }
    }

    private async Task PrecheckAsync()
    {
        try
        {
            _plan = new TrajectoryPlanner(new DemoKinematicsModel(SoftLimits.Default)).Plan(
                [new(new(-120), new(-80)), new(new(120), new(-80)), new(new(0), new(100)), new(new(-120), new(-80))], BuildSetup(), Recipe());
            var result = await _coordinator.CheckAsync(BuildSetup(), Recipe(), _plan, OperatorConfirmed, CancellationToken.None);
            Failures = result.Failures;
            CanStart = result.Passed;
            HasPrechecked = true;
            CurrentStep = 3;
            Message = result.Passed ? "预检通过：可以开始本次演示" : $"预检未通过：{result.Failures.FirstOrDefault() ?? "请检查参数"}";
        }
        catch (Exception ex)
        {
            Failures = [ex.Message];
            CanStart = false;
            HasPrechecked = true;
            CurrentStep = 3;
            Message = $"预检未通过：{ex.Message}";
        }
    }

    private async Task StartAsync()
    {
        if (_plan is null) return;
        var result = await _coordinator.StartAsync(BuildSetup(), Recipe(), _plan, OperatorConfirmed, CancellationToken.None);
        Failures = result.Failures;
        CanStart = false;
        Message = result.Passed ? "演示已开始：控制器正在执行受控轨迹" : $"无法启动：{result.Failures.FirstOrDefault() ?? "状态不满足"}";
    }

    private async Task StopAsync()
    {
        try
        {
            await _coordinator.StopAsync(CancellationToken.None);
            CanStart = false;
            Message = "已请求软件停止：TTL 已关闭，运动缓冲已清空。";
        }
        catch (Exception ex) { Message = $"软件停止未确认：{ex.Message}"; }
        finally { NotifyDeviceProperties(); }
    }

    private void AdvanceToPaperStep()
    {
        CurrentStep = Math.Max(CurrentStep, 2);
        InvalidatePrecheck();
    }

    private void InvalidatePrecheck()
    {
        HasPrechecked = false;
        CanStart = false;
        Failures = [];
    }

    private PaperSetup BuildSetup() => new(new(Parse(PaperDistance)), new(1000), new(Parse(Width)), new(Parse(Height)), new(Parse(CenterX)), new(Parse(VerticalOffset)), "demo-dh-v1");
    private static Recipe Recipe() => new("demo-approved-v1", 120, .2);
    private static double Parse(string value) => double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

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
        OnPropertyChanged(nameof(ConnectionText));
        OnPropertyChanged(nameof(ControllerText));
        OnPropertyChanged(nameof(CoordinateText));
        OnPropertyChanged(nameof(HomeText));
        OnPropertyChanged(nameof(LaserText));
        OnPropertyChanged(nameof(BufferText));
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
    public event EventHandler? CanExecuteChanged { add => CommandManager.RequerySuggested += value; remove => CommandManager.RequerySuggested -= value; }
    public bool CanExecute(object? parameter) => canExecute?.Invoke(parameter) ?? true;
    public async void Execute(object? parameter) => await execute(parameter);
}
