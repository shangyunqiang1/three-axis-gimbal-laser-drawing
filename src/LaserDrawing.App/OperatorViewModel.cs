using System.Windows.Input;
using System.Windows;
using System.Windows.Media;
using LaserDrawing.Application;
using LaserDrawing.Device;
using LaserDrawing.Domain;

namespace LaserDrawing.App;

public sealed record PatternCard(string Id, string Name, string Recipe, IReadOnlyList<PaperPoint> Points)
{
    public Geometry ThumbnailGeometry { get; } = ArtworkPreview.Create([Points], 46, 50, 5).Geometry;

    public override string ToString() => $"{Name}，{Points.Count} 个轨迹点，推荐：{Recipe}";
}
public sealed record RecipeCard(string Name, string Version, string DrawingSpeed, string SegmentTolerance, string CornerAcceleration);

internal readonly record struct ArtworkPreviewResult(PointCollection Points, Geometry Geometry);

internal static class ArtworkPreview
{
    public static ArtworkPreviewResult Create(IReadOnlyList<IReadOnlyList<PaperPoint>> contours, double canvasWidth, double canvasHeight, double padding)
    {
        var artwork = contours.SelectMany(contour => contour).ToArray();
        if (artwork.Length == 0) return new([], Geometry.Empty);

        var minX = artwork.Min(point => point.U.Value);
        var maxX = artwork.Max(point => point.U.Value);
        var minY = artwork.Min(point => point.V.Value);
        var maxY = artwork.Max(point => point.V.Value);
        var width = Math.Max(maxX - minX, 1);
        var height = Math.Max(maxY - minY, 1);
        var scale = Math.Min((canvasWidth - 2 * padding) / width, (canvasHeight - 2 * padding) / height);
        var offsetX = (canvasWidth - width * scale) / 2;
        var offsetY = (canvasHeight - height * scale) / 2;
        Point Transform(PaperPoint point) => new(offsetX + (point.U.Value - minX) * scale, canvasHeight - offsetY - (point.V.Value - minY) * scale);

        return new(new(artwork.Select(Transform)), new PathGeometry(contours.Where(contour => contour.Count >= 2).Select(contour =>
            new PathFigure(Transform(contour[0]), new[] { new PolyLineSegment(new PointCollection(contour.Skip(1).Select(Transform)), true) }, false))));
    }
}

public sealed class OperatorViewModel : ObservableViewModel
{
    private readonly JobCoordinator _coordinator;
    private readonly IArtworkImporter _artworkImporter;
    private readonly JobPreparationService _preparation;
    private readonly Func<string, string, Task> _recordAsync;
    private readonly MachineConfigurationSummary? _machineOptions;
    private readonly SynchronizationContext? _uiContext;
    private string _paperDistance = "1000.00", _width = "800.00", _height = "600.00", _centerX = "0.00", _verticalOffset = "0.00";
    private double _paperDistanceCorrectionMm;
    private string _selectedRecipeName = "演示", _drawingSpeed = "120.00", _segmentTolerance = "0.20", _cornerAcceleration = "700.00";
    private string _patternSource = "内置图案", _message = "";
    private int _currentStep = 1;
    private bool _operatorConfirmed, _canStart, _hasPrechecked;
    private long _precheckVersion;
    private CancellationTokenSource? _precheckCancellation;
    private CancellationTokenSource? _importCancellation;
    private PatternCard? _selectedPattern;
    private IReadOnlyList<RecipeCard> _recipes = [];
    private IReadOnlyList<string> _failures = [];
    private PlanSnapshot? _plan;
    private ArtworkLayoutResult? _preparedLayout;
    private ArtworkDocument? _customArtwork;
    private PointCollection _previewPoints = [];
    private Geometry _previewGeometry = Geometry.Empty;

    public OperatorViewModel(
        JobCoordinator coordinator,
        IArtworkImporter artworkImporter,
        JobPreparationService preparation,
        Func<string, string, Task> recordAsync,
        MachineConfigurationSummary? machineOptions = null,
        RecipeConfiguration? recipeConfiguration = null)
    {
        _coordinator = coordinator;
        _artworkImporter = artworkImporter;
        _preparation = preparation;
        _recordAsync = recordAsync;
        _machineOptions = machineOptions;
        _paperDistanceCorrectionMm = machineOptions?.Kinematics?.PaperDistanceCorrectionMm ?? 0;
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
            new("star", "五角星", "演示", Star()),
            new("lotus", "莲花", "精细", Lotus()),
            new("spiral", "旋涡", "演示", Spiral()),
            new("heart", "爱心", "演示", Heart()),
            new("snowflake", "雪花", "精细", Snowflake())
        ];
        var loadedRecipes = recipeConfiguration ?? RecipeConfiguration.Default;
        Recipes = loadedRecipes.Recipes.ToArray();
        SelectedPattern = Patterns[0];
        var initialRecipe = Recipes.FirstOrDefault(recipe => recipe.Name == loadedRecipes.SelectedRecipeName) ?? Recipes[0];
        _selectedRecipeName = initialRecipe.Name;
        _drawingSpeed = initialRecipe.DrawingSpeed;
        _segmentTolerance = initialRecipe.SegmentTolerance;
        _cornerAcceleration = initialRecipe.CornerAcceleration;
        UpdatePreview(SelectedPattern.Points);

        ConnectCommand = new AsyncCommand(_ => ConnectAsync());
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
        SelectRecipeCommand = new RelayCommand(value => ApplyRecipe(value as string ?? "演示"));
        PrecheckCommand = new AsyncCommand(_ => PrecheckAsync());
        StartCommand = new AsyncCommand(_ => StartAsync(), _ => CanStart);
        StopCommand = new AsyncCommand(_ => StopAsync());
        PauseCommand = new AsyncCommand(_ => PauseAsync(), _ => CanPause);
        RefreshCommand = new AsyncCommand(_ => RefreshAsync());
        NotifyCommand = new RelayCommand(value => Message = value as string ?? "操作已完成");
    }

    public string? KinematicsModelVersion => _preparation.KinematicsModelVersion;

    internal void UpdateKinematics(KinematicCalibration? calibration)
    {
        _preparation.UpdateKinematics(calibration);
        _paperDistanceCorrectionMm = calibration?.PaperDistanceCorrectionMm ?? 0;
        InvalidatePrecheck();
        OnPropertyChanged(nameof(KinematicsModelVersion));
        OnPropertyChanged(nameof(PaperDistanceCorrectionText));
        OnPropertyChanged(nameof(CorrectedPaperDistanceText));
        OnPropertyChanged(nameof(MotionPlanText));
    }

    public IReadOnlyList<PatternCard> Patterns { get; }
    public IReadOnlyList<RecipeCard> Recipes { get => _recipes; private set => Set(ref _recipes, value); }
    public ICommand ConnectCommand { get; }
    public ICommand SelectPatternCommand { get; }
    public ICommand SelectPatternSourceCommand { get; }
    public ICommand SelectRecipeCommand { get; }
    public ICommand PrecheckCommand { get; }
    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand PauseCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand NotifyCommand { get; }

    public bool IsConnected => _coordinator.State is not (JobState.Unknown or JobState.Offline or JobState.ConnectedUnverified) &&
        _coordinator.LatestSnapshot?.Connection == ConnectionState.Connected;
    public Brush ConnectionBrush => IsConnected ? Brushes.SeaGreen : Brushes.SlateGray;
    public string ConnectionText => IsConnected ? "真实设备已连接" : "未连接真实设备";
    public string ControllerText => _coordinator.Identity?.ControllerModel ?? _machineOptions switch
    {
        { IsConnectionConfigured: true } configuration => $"{configuration.ControllerModel} 已配置，等待连接",
        not null => "machine.json 未配置有效控制器 IP",
        _ => "未加载 machine.json"
    };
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
    public string LaserStatusTitle => _coordinator.LatestSnapshot?.Laser switch
    {
        OutputState.Off => "激光当前关闭（已由控制器确认）",
        OutputState.On => "激光当前开启（已由控制器确认）",
        _ => "未连接，无法读取激光状态"
    };
    public Brush LaserStatusBrush => _coordinator.LatestSnapshot?.Laser switch
    {
        OutputState.Off => Brushes.SeaGreen,
        OutputState.On => Brushes.Firebrick,
        _ => Brushes.DarkOrange
    };
    public string BufferText => _coordinator.LatestSnapshot is { } snapshot
        ? snapshot.Buffer.IsEmpty ? $"空 · 容量 {snapshot.Buffer.Capacity}" :
          $"指令 {snapshot.Buffer.AcceptedItems} · 运动 {snapshot.Buffer.MovesBuffered?.ToString() ?? "?"} · 剩余矢量 {snapshot.Buffer.RemainingVectorDistance?.ToString("F2") ?? "?"}"
        : "状态未知";
    public string XAxisPosition => _coordinator.LatestSnapshot is { } snapshot ? $"{snapshot.X.Position.X.Value:+0.00;-0.00;0.00} mm" : "状态未知";
    public string AAxisPosition => _coordinator.LatestSnapshot is { } snapshot ? $"{snapshot.A.Position.A.Value:+0.00;-0.00;0.00} °" : "状态未知";
    public string BAxisPosition => _coordinator.LatestSnapshot is { } snapshot ? $"{snapshot.B.Position.B.Value:+0.00;-0.00;0.00} °" : "状态未知";
    public string XAxisStatus => AxisStatus(_coordinator.LatestSnapshot?.X);
    public string AAxisStatus => AxisStatus(_coordinator.LatestSnapshot?.A);
    public string BAxisStatus => AxisStatus(_coordinator.LatestSnapshot?.B);
    public string XAxisTelemetry => AxisTelemetry(_coordinator.LatestSnapshot?.X, "mm");
    public string AAxisTelemetry => AxisTelemetry(_coordinator.LatestSnapshot?.A, "°");
    public string BAxisTelemetry => AxisTelemetry(_coordinator.LatestSnapshot?.B, "°");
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
            OnPropertyChanged(nameof(IsBuiltInPatternSource));
            OnPropertyChanged(nameof(IsCustomPatternSource));
            UpdatePreview(CurrentArtwork());
            NotifyArtworkProperties();
            InvalidatePrecheck();
        }
    }
    public string Message { get => _message; private set => Set(ref _message, value); }
    public int CurrentStep { get => _currentStep; private set => Set(ref _currentStep, value); }
    public bool HasPrechecked { get => _hasPrechecked; private set => Set(ref _hasPrechecked, value); }
    public string PaperDistance { get => _paperDistance; set { if (Set(ref _paperDistance, value)) { AdvanceToPaperStep(); OnPropertyChanged(nameof(CorrectedPaperDistanceText)); } } }
    public string PaperDistanceCorrectionText => _paperDistanceCorrectionMm.ToString("+0.00;-0.00;0.00", System.Globalization.CultureInfo.InvariantCulture);
    public string CorrectedPaperDistanceText => double.TryParse(PaperDistance, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var distance) && double.IsFinite(distance)
        ? (distance + _paperDistanceCorrectionMm).ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
        : "输入无效";
    public string Width { get => _width; set { if (Set(ref _width, value)) AdvanceToPaperStep(); } }
    public string Height { get => _height; set { if (Set(ref _height, value)) AdvanceToPaperStep(); } }
    public string CenterX { get => _centerX; set { if (Set(ref _centerX, value)) AdvanceToPaperStep(); } }
    public string VerticalOffset { get => _verticalOffset; set { if (Set(ref _verticalOffset, value)) AdvanceToPaperStep(); } }
    public string SelectedRecipeName { get => _selectedRecipeName; set => ApplyRecipe(value); }
    public string DrawingSpeed
    {
        get => _drawingSpeed;
        set
        {
            if (!Set(ref _drawingSpeed, value)) return;
            InvalidatePrecheck();
            NotifyArtworkProperties();
            OnPropertyChanged(nameof(CurrentRecipe));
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
        }
    }
    public bool IsBuiltInPatternSource => PatternSource == "内置图案";
    public bool IsCustomPatternSource => PatternSource == "自定义图案";
    public string CornerAcceleration
    {
        get => _cornerAcceleration;
        set
        {
            if (!Set(ref _cornerAcceleration, value)) return;
            InvalidatePrecheck();
            OnPropertyChanged(nameof(CurrentRecipe));
            OnPropertyChanged(nameof(MotionPlanText));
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
    public string TheoreticalDrawingDuration => _plan is not null
        ? $"SP 前瞻预计时长 {FormatDuration(_plan.EstimatedDuration.TotalSeconds)}（含拐角降速与加减速）"
        : TryGetLaidOutArtwork(out var artwork, out _) && CurrentRecipe.Validate().Count == 0
        ? $"理论绘制时长 {FormatDuration(PathLength(artwork) / CurrentRecipe.DrawingSpeedMmPerSecond)}（按 {CurrentRecipe.DrawingSpeedMmPerSecond:F2} mm/s）"
        : "理论绘制时长待纸面与配方参数有效后计算";
    public bool IsImporting => _importCancellation is not null;
    public string ImportStatus => IsImporting ? "正在读取并解析 CAD 图案…" : _customArtwork is null ? "可导入 ASCII DXF；DWG 需已批准的解析适配器。" :
        _customArtwork.IsUsable ? $"已加载 {_customArtwork.SourceName}，{_customArtwork.Points.Count} 个可规划轨迹点。" :
        string.Join(" ", _customArtwork.Issues.Select(issue => issue.Message));
    public IReadOnlyList<string> ImportIssues => _customArtwork?.Issues.Select(issue => $"[{issue.Code}] {issue.Message}").ToArray() ?? [];
    public int EffectiveBufferCapacity => _coordinator.Identity?.BufferCapacity ?? _machineOptions?.BufferCapacity ?? 512;
    public Recipe CurrentRecipe => new(Recipes.First(recipe => recipe.Name == SelectedRecipeName).Version,
        ParseRecipeValue(DrawingSpeed), ParseRecipeValue(SegmentTolerance), EffectiveBufferCapacity, ParseRecipeValue(CornerAcceleration));
    public string MotionPlanText
    {
        get
        {
            var profiles = _plan?.Blocks.SelectMany(block => block.Commands).Select(command => command.SpeedProfile).OfType<SegmentSpeedProfile>().ToArray() ?? [];
            return profiles.Length == 0
                ? $"SP 前瞻待预检 · BASE 轴连续插补 · 拐角加速度 {CornerAcceleration} mm/s²"
                : $"SP 前瞻 {profiles.Length} 段 · 段速 {profiles.Min(profile => profile.CruiseSpeed):F2}–{profiles.Max(profile => profile.CruiseSpeed):F2} 控制器单位/s · MERGE 开启";
        }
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
            var setup = BuildSetup();
            var recipe = Recipe();
            var source = PatternSource == "自定义图案" ? _customArtwork! : new ArtworkDocument("内置图案", artwork, []);
            var confirmed = OperatorConfirmed;
            var preparation = await _preparation.PrepareAndCheckAsync(source, setup, recipe, confirmed, operation.Token);
            if (version != _precheckVersion) return;
            var prepared = preparation.Prepared;
            var plan = prepared.Plan;
            var result = preparation.Preflight;
            _plan = plan;
            OnPropertyChanged(nameof(MotionPlanText));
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

    internal void ReportMessage(string message) => Message = message;

    private Task RecordAsync(string eventType, string summary) => _recordAsync(eventType, summary);

    private void AdvanceToPaperStep()
    {
        CurrentStep = Math.Max(CurrentStep, 2);
        NotifyArtworkProperties();
        InvalidatePrecheck();
    }

    private void InvalidatePrecheck()
    {
        var hadPrecheckResult = HasPrechecked;
        _precheckVersion++;
        _precheckCancellation?.Cancel();
        _plan = null;
        _preparedLayout = null;
        NotifyArtworkProperties();
        HasPrechecked = false;
        CanStart = false;
        Failures = [];
        if (hadPrecheckResult) Message = "图案或参数已更改，请重新进入预检。";
    }

    public RecipeConfiguration CreateRecipeConfiguration()
    {
        CommitCurrentRecipeEdits();
        foreach (var recipe in Recipes)
        {
            var validation = new Recipe(recipe.Version, ParseRecipeValue(recipe.DrawingSpeed), ParseRecipeValue(recipe.SegmentTolerance),
                EffectiveBufferCapacity, ParseRecipeValue(recipe.CornerAcceleration)).Validate();
            if (validation.Count != 0)
                throw new InvalidOperationException($"配方“{recipe.Name}”无效：{string.Join(" ", validation)}");
        }
        return new RecipeConfiguration(1, SelectedRecipeName, Recipes.ToArray());
    }

    private void ApplyRecipe(string name)
    {
        CommitCurrentRecipeEdits();
        var recipe = Recipes.FirstOrDefault(candidate => candidate.Name == name) ?? Recipes[0];
        Set(ref _selectedRecipeName, recipe.Name, nameof(SelectedRecipeName));
        DrawingSpeed = recipe.DrawingSpeed;
        SegmentTolerance = recipe.SegmentTolerance;
        CornerAcceleration = recipe.CornerAcceleration;
        OnPropertyChanged(nameof(CurrentRecipe));
    }

    private void CommitCurrentRecipeEdits()
    {
        var index = Recipes.ToList().FindIndex(recipe => recipe.Name == _selectedRecipeName);
        if (index < 0) return;
        var current = Recipes[index];
        var updated = current with
        {
            DrawingSpeed = DrawingSpeed,
            SegmentTolerance = SegmentTolerance,
            CornerAcceleration = CornerAcceleration
        };
        if (updated == current) return;
        Recipes = Recipes.Select((recipe, candidateIndex) => candidateIndex == index ? updated : recipe).ToArray();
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
        var preview = ArtworkPreview.Create(contours, 620, 500, 52);
        PreviewPoints = preview.Points;
        PreviewGeometry = preview.Geometry;
    }

    private static IReadOnlyList<PaperPoint> Star() => Enumerable.Range(0, 11).Select(index =>
    {
        var angle = Math.PI / 2 + index * Math.PI / 5;
        var radius = index % 2 == 0 ? 120 : 48;
        return new PaperPoint(new(radius * Math.Cos(angle)), new(radius * Math.Sin(angle)));
    }).ToArray();
    private static IReadOnlyList<PaperPoint> Lotus()
    {
        var points = Enumerable.Range(0, 96).Select(index =>
        {
            var angle = index * 2 * Math.PI / 96;
            var radius = 92 + 38 * Math.Cos(6 * angle);
            return new PaperPoint(new(radius * Math.Cos(angle)), new(radius * Math.Sin(angle)));
        }).ToArray();
        return [.. points, points[0]];
    }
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
    private static IReadOnlyList<PaperPoint> Snowflake()
    {
        const double armRadius = 150;
        const double branchRadius = 86;
        const double branchLength = 45;
        var points = new List<PaperPoint> { new(new(0), new(0)) };

        for (var arm = 0; arm < 6; arm++)
        {
            var angle = Math.PI / 2 + arm * Math.PI / 3;
            var tip = PolarPoint(angle, armRadius);
            var branchBase = PolarPoint(angle, branchRadius);
            points.Add(tip);
            points.Add(branchBase);
            points.Add(Offset(branchBase, angle + Math.PI / 3, branchLength));
            points.Add(branchBase);
            points.Add(Offset(branchBase, angle - Math.PI / 3, branchLength));
            points.Add(branchBase);
            points.Add(new(new(0), new(0)));
        }

        return points;
    }

    private static PaperPoint PolarPoint(double angle, double radius) => new(new(radius * Math.Cos(angle)), new(radius * Math.Sin(angle)));
    private static PaperPoint Offset(PaperPoint point, double angle, double distance) =>
        new(new(point.U.Value + distance * Math.Cos(angle)), new(point.V.Value + distance * Math.Sin(angle)));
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
        OnPropertyChanged(nameof(MotionPlanText));
    }

    private PaperSetup BuildSetup() => new(new(Parse(PaperDistance)), new(_paperDistanceCorrectionMm), new(Parse(Width)), new(Parse(Height)), new(Parse(CenterX)), new(Parse(VerticalOffset)), KinematicsModelVersion ?? "preview");
    private Recipe Recipe() => CurrentRecipe;
    private static double Parse(string value) => double.TryParse(value, System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? number
            : throw new FormatException("纸面参数必须是有限数值，请使用小数点（例如 12.5），不要使用逗号。");
    private static double ParseRecipeValue(string value) => double.TryParse(value, System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : double.NaN;
    private static string AxisStatus(AxisSnapshot? axis) => axis is null ? "状态未知" : axis.Alarm ? "报警" : axis.Moving ? "运动中" : axis.Homed ? "停止 · 回零已确认" : "停止 · 未确认回零";
    private static string AxisTelemetry(AxisSnapshot? axis, string unit) => axis is null
        ? "DPOS / VP_SPEED 未知"
        : $"DPOS {axis.CommandPosition?.ToString("F2") ?? "?"} {unit} · VP_SPEED {axis.PlannedSpeed?.ToString("F2") ?? "?"} {unit}/s";
    private static string AxisInputsText(AxisInputs? inputs) => inputs is null
        ? "输入映射未配置"
        : $"原点 {InputState(inputs.Datum)} · 正限位 {InputState(inputs.ForwardLimit)} · 负限位 {InputState(inputs.ReverseLimit)} · 报警 {InputState(inputs.Alarm)}";
    private static string InputState(bool? value) => value switch { true => "有效", false => "无效", _ => "未映射" };

    private void OnUiThread(Action action)
    {
        if (_uiContext is null || SynchronizationContext.Current == _uiContext) action();
        else _uiContext.Post(_ => action(), null);
    }

    internal void NotifyDeviceProperties()
    {
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(ConnectionBrush));
        OnPropertyChanged(nameof(ConnectionText));
        OnPropertyChanged(nameof(ControllerText));
        OnPropertyChanged(nameof(CoordinateText));
        OnPropertyChanged(nameof(HomeText));
        OnPropertyChanged(nameof(LaserText));
        OnPropertyChanged(nameof(LaserStatusTitle));
        OnPropertyChanged(nameof(LaserStatusBrush));
        OnPropertyChanged(nameof(BufferText));
        OnPropertyChanged(nameof(XAxisPosition));
        OnPropertyChanged(nameof(AAxisPosition));
        OnPropertyChanged(nameof(BAxisPosition));
        OnPropertyChanged(nameof(XAxisStatus));
        OnPropertyChanged(nameof(AAxisStatus));
        OnPropertyChanged(nameof(BAxisStatus));
        OnPropertyChanged(nameof(XAxisTelemetry));
        OnPropertyChanged(nameof(AAxisTelemetry));
        OnPropertyChanged(nameof(BAxisTelemetry));
        OnPropertyChanged(nameof(XAxisInputs));
        OnPropertyChanged(nameof(AAxisInputs));
        OnPropertyChanged(nameof(BAxisInputs));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(EffectiveBufferCapacity));
        OnPropertyChanged(nameof(CurrentRecipe));
        NotifyCommandState();
    }

    private void NotifyCommandState()
    {
        if (StartCommand is AsyncCommand start) start.NotifyCanExecuteChanged();
        if (PauseCommand is AsyncCommand pause) pause.NotifyCanExecuteChanged();
    }
}
