using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using LaserDrawing.Application;
using LaserDrawing.Domain;

namespace LaserDrawing.App;

public sealed record PatternCard(string Name, string Size, string Recipe);

public sealed class MainWindowViewModel : INotifyPropertyChanged
{
    private readonly JobCoordinator _coordinator;
    private string _paperDistance = "1000", _width = "800", _height = "600", _centerX = "0", _verticalOffset = "0";
    private bool _operatorConfirmed, _canStart;
    private PatternCard? _selectedPattern;
    private IReadOnlyList<string> _failures = [];
    private PlanSnapshot? _plan;

    public MainWindowViewModel(JobCoordinator coordinator)
    {
        _coordinator = coordinator;
        _coordinator.StateChanged += (_, _) => OnPropertyChanged(nameof(StateText));
        Patterns = [new("五角星", "420 × 400 mm", "演示配方"), new("莲花", "500 × 500 mm", "精细配方"), new("旋涡", "460 × 460 mm", "演示配方"), new("爱心", "460 × 420 mm", "演示配方"), new("雪花", "520 × 520 mm", "精细配方")];
        SelectedPattern = Patterns[0];
        ConnectCommand = new AsyncCommand(_ => _coordinator.ConnectAsync(CancellationToken.None));
        EngineerCommand = new RelayCommand(_ => Failures = ["工程模式：轴设置、伺服回零、JOG、软限位、DH 标定和激光服务均经受控设备端口访问。"]);
        PrecheckCommand = new AsyncCommand(_ => PrecheckAsync());
        StartCommand = new AsyncCommand(_ => StartAsync(), _ => CanStart);
        StopCommand = new AsyncCommand(_ => _coordinator.StopAsync(CancellationToken.None));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public IReadOnlyList<PatternCard> Patterns { get; }
    public ICommand ConnectCommand { get; }
    public ICommand EngineerCommand { get; }
    public ICommand PrecheckCommand { get; }
    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public string StateText => _coordinator.State.ToString();
    public string PaperDistance { get => _paperDistance; set => Set(ref _paperDistance, value); }
    public string Width { get => _width; set => Set(ref _width, value); }
    public string Height { get => _height; set => Set(ref _height, value); }
    public string CenterX { get => _centerX; set => Set(ref _centerX, value); }
    public string VerticalOffset { get => _verticalOffset; set => Set(ref _verticalOffset, value); }
    public bool OperatorConfirmed { get => _operatorConfirmed; set => Set(ref _operatorConfirmed, value); }
    public bool CanStart { get => _canStart; private set => Set(ref _canStart, value); }
    public PatternCard? SelectedPattern { get => _selectedPattern; set => Set(ref _selectedPattern, value); }
    public IReadOnlyList<string> Failures { get => _failures; private set => Set(ref _failures, value); }

    private async Task PrecheckAsync()
    {
        try
        {
            _plan = new TrajectoryPlanner(new DemoKinematicsModel(SoftLimits.Default)).Plan(
                [new(new(-120), new(-80)), new(new(120), new(-80)), new(new(0), new(100)), new(new(-120), new(-80))], BuildSetup(), Recipe());
            var result = await _coordinator.CheckAsync(BuildSetup(), Recipe(), _plan, OperatorConfirmed, CancellationToken.None);
            Failures = result.Failures;
            CanStart = result.Passed;
        }
        catch (Exception ex) { Failures = [ex.Message]; CanStart = false; }
    }

    private async Task StartAsync()
    {
        if (_plan is null) return;
        var result = await _coordinator.StartAsync(BuildSetup(), Recipe(), _plan, OperatorConfirmed, CancellationToken.None);
        Failures = result.Failures;
        CanStart = false;
    }

    private PaperSetup BuildSetup() => new(new(Parse(PaperDistance)), new(1000), new(Parse(Width)), new(Parse(Height)), new(Parse(CenterX)), new(Parse(VerticalOffset)), "demo-dh-v1");
    private static Recipe Recipe() => new("demo-approved-v1", 120, .2);
    private static double Parse(string value) => double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null) { if (EqualityComparer<T>.Default.Equals(field, value)) return; field = value; CanStart = false; OnPropertyChanged(name); }
    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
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
