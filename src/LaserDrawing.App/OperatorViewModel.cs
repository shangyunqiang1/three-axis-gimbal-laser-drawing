using System.Windows.Input;
using System.Windows;
using System.Windows.Media;
using LaserDrawing.Application;
using LaserDrawing.Device;
using LaserDrawing.Domain;

namespace LaserDrawing.App;

/// <summary>
/// 一张内置图案卡。轮廓是逐条保存的（Logo 由 16 条 CAD 折线组成），缩略图与预览因此不会把彼此独立的轮廓
/// 用一条线连起来；<see cref="Points"/> 只是全部轮廓点的顺序拼接，供单轮廓图案与既有断言读取。
/// </summary>
public sealed record PatternCard(string Id, string Name, string Recipe, IReadOnlyList<IReadOnlyList<PaperPoint>> Contours)
{
    public IReadOnlyList<PaperPoint> Points { get; } = Contours.SelectMany(contour => contour).ToArray();
    public Geometry ThumbnailGeometry { get; } = ArtworkPreview.Create(Contours, 46, 50, 5).Geometry;
    public bool IsClosed { get; } = Contours.Count > 0 && Contours.All(contour => contour.Count > 1 && contour[0] == contour[^1]);
    public int ContourVertexCount { get; } = Contours.Sum(contour => contour.Count > 1 && contour[0] == contour[^1] ? contour.Count - 1 : contour.Count);
    /// <summary>
    /// 该图案是否允许 X 轴动作。false 表示固定 X 图案：绘图时 X 轴不动作（X 固定在纸面中心 Xc），
    /// 往返设置对这张图不生效。约束随卡片声明，规划与界面读取同一处。
    /// </summary>
    public bool AllowsXAxisMotion { get; init; } = true;
    /// <summary>固定 X 图案在卡片上的标记；绑定可见性用（转换器只能取正向布尔）。</summary>
    public bool IsXAxisFixed => !AllowsXAxisMotion;

    public override string ToString() => $"{Name}，{ContourVertexCount} 个轮廓顶点{(IsClosed ? "（闭合）" : "")}，推荐：{Recipe}";
}
public sealed record RecipeCard(string Name, string Version, string DrawingSpeed, string SegmentTolerance, string CornerAcceleration,
    string MaxSegmentLength = "5.00", string? CurveCentripetalAcceleration = null,
    string? CurveSpeed = null, string? RapidSpeed = null, string? StandbySpeed = null,
    string? RapidApproachDistance = null, string? CornerFidelityMinLineLength = null,
    string? CornerStopMinAngle = null, string? CornerStopMaxAngle = null,
    string? CurveJoinStopMinAngle = null, string? CurveJoinStopMaxAngle = null);

/// <summary>
/// One playlist slot as shown to the operator. The geometry object is shared with the source card, and the
/// property is deliberately not named ThumbnailGeometry so the built-in list assertions stay unambiguous.
/// </summary>
public sealed record BatchPlaylistCard(int Position, string Kind, string Id, string Name, Geometry PreviewGeometry)
{
    public override string ToString() => $"{Position}. {Name}";
}

/// <summary>
/// A saved custom pattern rendered next to the built-in cards. Contour structure is kept so the thumbnail
/// never bridges separate contours, and the geometry property is deliberately not named
/// <see cref="PatternCard.ThumbnailGeometry"/> so the two lists stay distinguishable in the visual tree.
/// </summary>
public sealed record SavedPatternCard(string Id, string Name, string Detail, string SourceHash, IReadOnlyList<IReadOnlyList<PaperPoint>> Contours)
{
    public Geometry PreviewGeometry { get; } = ArtworkPreview.Create(Contours, 46, 50, 5).Geometry;
    public int PointCount { get; } = Contours.Sum(contour => contour.Count);

    public override string ToString() => $"{Name}，{Detail}";
}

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
        var width = maxX - minX;
        var height = maxY - minY;
        // A CAD source can be smaller than 1 mm and still fill the paper after layout.
        // Only a truly zero-sized dimension should be ignored when fitting the preview.
        var scale = width == 0 && height == 0 ? 1 : Math.Min(
            width == 0 ? double.PositiveInfinity : (canvasWidth - 2 * padding) / width,
            height == 0 ? double.PositiveInfinity : (canvasHeight - 2 * padding) / height);
        var offsetX = (canvasWidth - width * scale) / 2;
        var offsetY = (canvasHeight - height * scale) / 2;
        Point Transform(PaperPoint point) => new(offsetX + (point.U.Value - minX) * scale, canvasHeight - offsetY - (point.V.Value - minY) * scale);

        var points = new PointCollection(artwork.Select(Transform));
        var geometry = new PathGeometry(contours.Where(contour => contour.Count >= 2).Select(contour =>
            new PathFigure(Transform(contour[0]), new[] { new PolyLineSegment(new PointCollection(contour.Skip(1).Select(Transform)), true) }, false)));
        // Frozen because nothing mutates a preview after it is built: an immutable Freezable belongs to no thread,
        // so the view model's preview stays readable wherever an awaited continuation happens to resume.
        points.Freeze();
        geometry.Freeze();
        return new(points, geometry);
    }
}

public sealed class OperatorViewModel : ObservableViewModel
{
    /// <summary>
    /// 旧 recipes.json 没有尖角保真最小直线长度字段时的回退值（mm）：比导入折线与离散样条弦的微段
    /// 略长、又明显短于图案真实直边，让细碎直线不再逐点停车，同时保留长直线转角的零速保真。
    /// </summary>
    public const string DefaultCornerFidelityMinLineLength = "5.00";

    /// <summary>旧 recipes.json 缺少角度范围字段时的回退值（°），与 Domain 默认值一致。</summary>
    public const string DefaultCornerStopMinAngle = "10.00";
    public const string DefaultCornerStopMaxAngle = "180.00";
    public const string DefaultCurveJoinStopMinAngle = "5.00";
    public const string DefaultCurveJoinStopMaxAngle = "180.00";

    private readonly JobCoordinator _coordinator;
    private readonly IArtworkImporter _artworkImporter;
    private readonly JobPreparationService _preparation;
    private readonly Func<string, string, Task> _recordAsync;
    private MachineConfigurationSummary? _machineOptions;
    private readonly SynchronizationContext? _uiContext;
    private string _paperDistance, _width, _height, _centerX, _verticalOffset;
    private bool _xReciprocationEnabled = XReciprocationSettings.Default.Enabled;
    private string _xMinPosition = "50.00", _xMaxPosition = "100.00", _xRoundTrips = "1";
    private bool _xRoundTripAuto;
    private string _xRoundTripTargetPeriod = "15";
    private double _paperDistanceCorrectionMm;
    private string _selectedRecipeName = "演示", _drawingSpeed = "120.00", _segmentTolerance = "0.20", _cornerAcceleration = "700.00",
        _curveCentripetalAcceleration = "700.00", _curveSpeed = "120.00", _rapidSpeed = "300.00", _standbySpeed = "300.00",
        _rapidApproachDistance = "5.00", _cornerFidelityMinLineLength = DefaultCornerFidelityMinLineLength;
    private bool _prioritizeDrawingSpeed;
    private bool _localDynamicSlowdown;
    private bool _preserveCorners;
    private bool _preserveCurves;
    private bool _stopAtLineCurveTransition;
    private string _cornerStopMinAngle = DefaultCornerStopMinAngle, _cornerStopMaxAngle = DefaultCornerStopMaxAngle,
        _curveJoinStopMinAngle = DefaultCurveJoinStopMinAngle, _curveJoinStopMaxAngle = DefaultCurveJoinStopMaxAngle;
    private string _patternSource = "内置图案", _message = "";
    private int _currentStep = 1;
    private bool _canStart, _hasPrechecked;
    private long _precheckVersion;
    private CancellationTokenSource? _precheckCancellation;
    private CancellationTokenSource? _importCancellation;
    private PatternCard? _selectedPattern;
    private IReadOnlyList<RecipeCard> _recipes = [];
    private IReadOnlyList<string> _failures = [];
    private PlanSnapshot? _plan;
    private ArtworkLayoutResult? _preparedLayout;
    private ArtworkDocument? _customArtwork;
    /// <summary>Whether the loaded artwork came from the pattern library rather than from an imported file.</summary>
    private bool _customArtworkFromLibrary;
    /// <summary>Set only when the operator presses save on an unsaveable pattern; cleared on any pattern switch.</summary>
    private string? _customPatternSaveHint;
    private readonly ICustomPatternStore? _customPatternStore;
    private readonly AutoConnectRunner? _autoConnect;
    private readonly IBatchPlaylistStore? _batchPlaylistStore;
    private readonly IPaperSetupStore? _paperSetupStore;
    private readonly BatchDemoRunner _batchRunner;
    private readonly List<BatchPlaylistEntry> _batchPlaylist = [];
    private IReadOnlyList<BatchPlaylistCard> _batchPlaylistCards = [];
    private BatchPlaylistCard? _selectedBatchItem;
    private bool _batchLoop;
    private string _batchDwellSeconds = "5";
    private bool _isBatchRunning;
    private bool _isStopInProgress;
    private bool _stoppedByOperator;
    private bool _hasBatchPrechecked;
    private bool _batchPrecheckPassed;
    private string _batchPrecheckMessage = "";
    private string _batchProgressText = "";
    private string? _batchPlaylistError;
    private int _reportedBatchImages;
    /// <summary>批量演示进行中正在绘制（或准备）的那张图：驱动播放清单选中与中部预览切换。</summary>
    private int? _batchPlayingIndex;
    private string? _batchDrawingName;
    private IReadOnlyList<IReadOnlyList<PaperPoint>>? _batchDrawingContours;
    private IReadOnlyList<SavedPattern> _savedPatterns = [];
    private IReadOnlyList<SavedPatternCard> _customPatterns = [];
    private SavedPatternCard? _selectedCustomPattern;
    private string? _customPatternLibraryError;
    private PointCollection _previewPoints = [];
    private Geometry _previewGeometry = Geometry.Empty;

    public OperatorViewModel(
        JobCoordinator coordinator,
        IArtworkImporter artworkImporter,
        JobPreparationService preparation,
        Func<string, string, Task> recordAsync,
        MachineConfigurationSummary? machineOptions = null,
        RecipeConfiguration? recipeConfiguration = null,
        ICustomPatternStore? customPatternStore = null,
        AutoConnectRunner? autoConnectRunner = null,
        IBatchPlaylistStore? batchPlaylistStore = null,
        IPaperSetupStore? paperSetupStore = null)
    {
        _coordinator = coordinator;
        _artworkImporter = artworkImporter;
        _preparation = preparation;
        _recordAsync = recordAsync;
        _machineOptions = machineOptions;
        _customPatternStore = customPatternStore;
        _autoConnect = autoConnectRunner;
        _batchPlaylistStore = batchPlaylistStore;
        _paperSetupStore = paperSetupStore;
        _batchRunner = new BatchDemoRunner(preparation, coordinator);
        _batchRunner.Progress += (_, progress) => OnBatchProgress(progress);
        var playlistLoad = batchPlaylistStore?.Load() ?? new BatchPlaylistLoad(BatchPlaylist.Default, null);
        _batchLoop = playlistLoad.Playlist.Loop;
        _batchDwellSeconds = playlistLoad.Playlist.DwellSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _batchPlaylist.AddRange(playlistLoad.Playlist.Entries);
        _batchPlaylistError = playlistLoad.Error;
        var libraryLoad = customPatternStore?.Load() ?? new CustomPatternLibraryLoad(CustomPatternLibrary.Empty, null);
        _savedPatterns = libraryLoad.Library.Patterns;
        _customPatternLibraryError = libraryLoad.Error;
        var paperSetupLoad = paperSetupStore?.Load() ?? new PaperSetupLoad(PaperSetupConfiguration.Default, null);
        _paperDistance = paperSetupLoad.Configuration.PaperDistance;
        _width = paperSetupLoad.Configuration.Width;
        _height = paperSetupLoad.Configuration.Height;
        _centerX = paperSetupLoad.Configuration.CenterX;
        _verticalOffset = paperSetupLoad.Configuration.VerticalOffset;
        _xReciprocationEnabled = paperSetupLoad.Configuration.XReciprocationEnabled ?? XReciprocationSettings.Default.Enabled;
        _xMinPosition = paperSetupLoad.Configuration.XMinPosition ?? "50.00";
        _xMaxPosition = paperSetupLoad.Configuration.XMaxPosition ?? "100.00";
        _xRoundTrips = paperSetupLoad.Configuration.XRoundTrips ?? "1";
        _xRoundTripAuto = paperSetupLoad.Configuration.XRoundTripCountAuto ?? paperSetupLoad.Configuration.XRoundTrips is null;
        _xRoundTripTargetPeriod = paperSetupLoad.Configuration.XRoundTripTargetPeriod ?? "15";
        if (paperSetupLoad.Error is not null) Message = paperSetupLoad.Error;
        _paperDistanceCorrectionMm = machineOptions?.Kinematics?.PaperDistanceCorrectionMm ?? 0;
        _uiContext = SynchronizationContext.Current;
        _coordinator.StateChanged += (_, _) =>
        {
            RunOnUiThread(() =>
            {
                OnPropertyChanged(nameof(StateText));
                OnPropertyChanged(nameof(ExecutionProgressText));
                if (_coordinator.State is JobState.Unknown or JobState.FaultLocked) InvalidatePrecheck();
                if (_coordinator.LastExecutionError is { } executionError)
                {
                    Failures = [executionError];
                    Message = executionError;
                }
                NotifyDeviceProperties();
            });
        };

        // 内置图案 = 程序内生成的图样 + 导入服务提供的内置 CAD 图纸（Logo）。用契约查询而不是新增构造参数：
        // 替换导入器的测试替身不实现 IBuiltinArtworkSource，就只少这张 CAD 来源的卡，其它内置图案照常可用。
        Patterns = BuiltinPatternLibrary.Load(_artworkImporter as IBuiltinArtworkSource);
        var loadedRecipes = recipeConfiguration ?? RecipeConfiguration.Default;
        _prioritizeDrawingSpeed = loadedRecipes.PrioritizeDrawingSpeed;
        _localDynamicSlowdown = loadedRecipes.LocalDynamicSlowdown;
        _preserveCorners = loadedRecipes.PreserveCorners;
        // 旧配置缺 PreserveCurves 时按旧尖角保真推导（保持旧文件向心限速的开关意图）；
        // 「直线／曲线切换零速」缺字段一律 false，避免升级后凭空增加停点。
        _preserveCurves = loadedRecipes.EffectivePreserveCurves;
        _stopAtLineCurveTransition = loadedRecipes.StopAtLineCurveTransition;
        Recipes = loadedRecipes.Recipes.ToArray();
        SelectedPattern = Patterns[0];
        var initialRecipe = Recipes.FirstOrDefault(recipe => recipe.Name == loadedRecipes.SelectedRecipeName) ?? Recipes[0];
        _selectedRecipeName = initialRecipe.Name;
        _drawingSpeed = initialRecipe.DrawingSpeed;
        _segmentTolerance = initialRecipe.SegmentTolerance;
        _maxSegmentLength = initialRecipe.MaxSegmentLength;
        _cornerAcceleration = initialRecipe.CornerAcceleration;
        _curveCentripetalAcceleration = initialRecipe.CurveCentripetalAcceleration ?? initialRecipe.CornerAcceleration;
        _curveSpeed = initialRecipe.CurveSpeed ?? initialRecipe.DrawingSpeed;
        _rapidSpeed = initialRecipe.RapidSpeed ?? initialRecipe.DrawingSpeed;
        _standbySpeed = initialRecipe.StandbySpeed ?? initialRecipe.RapidSpeed ?? initialRecipe.DrawingSpeed;
        _rapidApproachDistance = initialRecipe.RapidApproachDistance ?? "5.00";
        _cornerFidelityMinLineLength = initialRecipe.CornerFidelityMinLineLength ?? DefaultCornerFidelityMinLineLength;
        _cornerStopMinAngle = initialRecipe.CornerStopMinAngle ?? DefaultCornerStopMinAngle;
        _cornerStopMaxAngle = initialRecipe.CornerStopMaxAngle ?? DefaultCornerStopMaxAngle;
        _curveJoinStopMinAngle = initialRecipe.CurveJoinStopMinAngle ?? DefaultCurveJoinStopMinAngle;
        _curveJoinStopMaxAngle = initialRecipe.CurveJoinStopMaxAngle ?? DefaultCurveJoinStopMaxAngle;
        UpdatePreview(SelectedPattern.Contours);
        RefreshCustomPatterns();
        RefreshBatchPlaylist();

        ConnectCommand = new AsyncCommand(_ => ConnectAsync());
        SelectPatternCommand = new RelayCommand(value =>
        {
            if (value is not PatternCard pattern) return;
            CancelPendingImport();
            SelectedPattern = pattern;
            PatternSource = "内置图案";
            SetCustomPatternSaveHint(null);
            ApplyRecipe(pattern.Recipe);
            CurrentStep = 1;
        });
        SelectPatternSourceCommand = new RelayCommand(value =>
        {
            CancelPendingImport();
            PatternSource = value as string ?? "内置图案";
        });
        SelectRecipeCommand = new RelayCommand(value => ApplyRecipe(value as string ?? "演示"));
        SaveCustomPatternCommand = new AsyncCommand(_ => SaveCustomPatternAsync(), _ => CanSaveCustomPattern);
        SelectCustomPatternCommand = new RelayCommand(value => SelectCustomPattern(value as SavedPatternCard));
        DeleteCustomPatternCommand = new AsyncCommand(_ => DeleteCustomPatternAsync(), _ => SelectedCustomPattern is not null);
        AddCurrentArtworkToBatchCommand = new RelayCommand(_ => AddCurrentArtworkToBatch());
        SelectBatchItemCommand = new RelayCommand(value => { if (value is BatchPlaylistCard card) SelectedBatchItem = card; });
        RemoveBatchItemCommand = new RelayCommand(_ => RemoveSelectedBatchItem());
        MoveBatchItemUpCommand = new RelayCommand(_ => MoveSelectedBatchItem(-1));
        MoveBatchItemDownCommand = new RelayCommand(_ => MoveSelectedBatchItem(1));
        ClearBatchCommand = new RelayCommand(_ => ClearBatchPlaylist());
        StartBatchCommand = new AsyncCommand(_ => RunBatchAsync(), _ => CanStartBatch);
        StopBatchCommand = new AsyncCommand(_ => { _batchRunner.RequestStop(); return Task.CompletedTask; }, _ => IsBatchRunning);
        MoveToStandbyCommand = new AsyncCommand(_ => MoveToStandbyAsync(), _ => CanManualPositioning);
        MoveToPackingPositionCommand = new AsyncCommand(_ => MoveToPackingPositionAsync(), _ => CanManualPositioning);
        LaserOnCommand = new AsyncCommand(_ => LaserOnAsync(), _ => CanManualLaserOn);
        LaserOffCommand = new AsyncCommand(_ => LaserOffAsync(), _ => CanManualLaserOff);
        PrecheckBatchCommand = new AsyncCommand(_ => PrecheckBatchAsync(), _ => CanPrecheckBatch);
        PrecheckCommand = new AsyncCommand(_ => PrecheckAsync());
        StartCommand = new AsyncCommand(_ => StartAsync(), _ => CanStartDemo);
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

    /// <summary>
    /// 在线保存激光等待/TTL 参数后刷新本机规划输入。等待参数进入下一次预检的配方快照；已有预检结果
    /// 一并失效，防止旧计划按旧参数启动。
    /// </summary>
    internal void UpdateMachineOptions(MachineConfigurationSummary? options)
    {
        _machineOptions = options;
        InvalidatePrecheck();
        OnPropertyChanged(nameof(EffectiveBufferCapacity));
        OnPropertyChanged(nameof(CurrentRecipe));
        OnPropertyChanged(nameof(MotionPlanText));
    }

    public IReadOnlyList<PatternCard> Patterns { get; }
    public IReadOnlyList<RecipeCard> Recipes { get => _recipes; private set => Set(ref _recipes, value); }
    public ICommand ConnectCommand { get; }
    public ICommand SelectPatternCommand { get; }
    public ICommand SelectPatternSourceCommand { get; }
    public ICommand SelectRecipeCommand { get; }
    public ICommand SaveCustomPatternCommand { get; }
    public ICommand SelectCustomPatternCommand { get; }
    public ICommand DeleteCustomPatternCommand { get; }
    public ICommand AddCurrentArtworkToBatchCommand { get; }
    public ICommand SelectBatchItemCommand { get; }
    public ICommand RemoveBatchItemCommand { get; }
    public ICommand MoveBatchItemUpCommand { get; }
    public ICommand MoveBatchItemDownCommand { get; }
    public ICommand ClearBatchCommand { get; }
    public ICommand StartBatchCommand { get; }
    public ICommand StopBatchCommand { get; }
    public ICommand MoveToStandbyCommand { get; }
    public ICommand MoveToPackingPositionCommand { get; }
    public ICommand LaserOnCommand { get; }
    public ICommand LaserOffCommand { get; }
    public ICommand PrecheckBatchCommand { get; }
    public ICommand PrecheckCommand { get; }
    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand PauseCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand NotifyCommand { get; }

    public bool IsConnected => _coordinator.State is not (JobState.Unknown or JobState.Offline or JobState.ConnectedUnverified) &&
        _coordinator.LatestSnapshot?.Connection == ConnectionState.Connected;
    public Brush ConnectionBrush => IsConnected ? Brushes.SeaGreen : Brushes.SlateGray;
    public string ConnectionText => IsConnected ? "真实设备已连接"
        : _autoConnect?.IsRetrying == true ? "未连接真实设备（正在自动连接）"
        : "未连接真实设备";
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
        ? !snapshot.Buffer.Verified ? $"未核验 · 容量 {snapshot.Buffer.Capacity}" :
          !snapshot.Buffer.IsEmpty ? $"占用 {snapshot.Buffer.AcceptedItems} · 剩余容量 {snapshot.Buffer.Capacity - snapshot.Buffer.AcceptedItems} · 运动 {snapshot.Buffer.MovesBuffered?.ToString() ?? "?"} · 剩余矢量 {snapshot.Buffer.RemainingVectorDistance?.ToString("F2") ?? "?"}" :
          snapshot.Buffer.AcceptedItems == 0 ? $"空 · 占用 0 · 剩余容量 {snapshot.Buffer.Capacity}" :
          $"空 · 控制器保留 {snapshot.Buffer.AcceptedItems} 槽 · 剩余容量 {snapshot.Buffer.Capacity - snapshot.Buffer.AcceptedItems}"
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
    /// <summary>
    /// The former six-cell status band, folded into one compact header line. Short labels keep it on a single
    /// line at both viewports; the long-form wording (0 点未确认 / 输出已确认关闭 / 未核验 · 容量 512) stays in
    /// <see cref="DeviceStatusSummary"/> and is shown as the header tooltip.
    /// </summary>
    public string DeviceStatusCompact => _coordinator.LatestSnapshot is { } snapshot
        ? $"X: {snapshot.X.Position.X.Value:F2} mm　A: {snapshot.A.Position.A.Value:F2}°　B: {snapshot.B.Position.B.Value:F2}°　"
          + $"{HomeCompact(snapshot)}　{LaserCompact(snapshot.Laser)}　{BufferCompact(snapshot)}"
        : "未连接真实设备，状态未知";

    private static string HomeCompact(DeviceSnapshot snapshot) => snapshot.X.Homed && snapshot.A.Homed && snapshot.B.Homed ? "已回零" : "未回零";

    private static string LaserCompact(OutputState? laser) => laser switch
    {
        OutputState.Off => "激光关闭",
        OutputState.On => "激光开启",
        _ => "激光未知"
    };

    private static string BufferCompact(DeviceSnapshot snapshot) => !snapshot.Buffer.Verified ? "缓冲未核验" :
        snapshot.Buffer.IsEmpty ? "缓冲空" :
        $"缓冲占用 {snapshot.Buffer.AcceptedItems}";

    /// <summary>Long-form device state: the header tooltip and the wording the design documents pin.</summary>
    public string DeviceStatusSummary => $"坐标 {CoordinateText} · 零点 {HomeText} · 激光 {LaserText} · 缓冲 {BufferText}";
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
    public bool CanPause => _coordinator.State == JobState.Running && !_isStopInProgress;
    /// <summary>“停止演示”按钮只在单张图演示运行中可点。停止命令本身保持随时可请求（空闲请求即确认
    /// 停机状态），这里限制的是按钮：空闲时点击会为没有执行的作业写出“已确认停止”的运行记录。</summary>
    public bool CanStopDemo => IsManualControlEnabled && _coordinator.State == JobState.Running && !_isStopInProgress;
    /// <summary>“停止演示”不可点的原因；可点时为空，与 JOG/定位按钮一致地由禁用态提示承载。</summary>
    public string StopDemoBlocker
    {
        get
        {
            if (CanStopDemo) return "";
            if (IsBatchRunning) return "批量演示运行中：请使用页面底部的“停止批量演示”。";
            return _isStopInProgress ? "正在停止，等待控制器读回确认。" : "当前没有正在执行的演示。";
        }
    }
    public string ExecutionProgressText => _coordinator.TotalBlockCount == 0 ? "尚无执行记录" :
        $"缓冲块 {_coordinator.CompletedBlockCount} / {_coordinator.TotalBlockCount} 已完成 · 已提交 {_coordinator.SubmittedBlockCount} 块"
        + (_stoppedByOperator ? " · 已停止（保留当前位置，未回待机点）" : "");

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
            NotifyPatternXAxisConstraint();
            NotifyArtworkProperties();
            InvalidatePrecheck();
        }
    }
    public string Message { get => _message; private set => Set(ref _message, value); }
    public int CurrentStep { get => _currentStep; private set => Set(ref _currentStep, value); }
    public bool HasPrechecked { get => _hasPrechecked; private set => Set(ref _hasPrechecked, value); }
    public string PaperDistance { get => _paperDistance; set { if (Set(ref _paperDistance, value)) { AdvanceToPaperStep(); OnPropertyChanged(nameof(CorrectedPaperDistanceText)); SavePaperSetup(); } } }
    public string PaperDistanceCorrectionText => _paperDistanceCorrectionMm.ToString("+0.00;-0.00;0.00", System.Globalization.CultureInfo.InvariantCulture);
    public string CorrectedPaperDistanceText => double.TryParse(PaperDistance, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var distance) && double.IsFinite(distance)
        ? (distance + _paperDistanceCorrectionMm).ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
        : "输入无效";
    public string Width { get => _width; set { if (Set(ref _width, value)) { AdvanceToPaperStep(); SavePaperSetup(); } } }
    public string Height { get => _height; set { if (Set(ref _height, value)) { AdvanceToPaperStep(); SavePaperSetup(); } } }
    public string CenterX { get => _centerX; set { if (Set(ref _centerX, value)) { AdvanceToPaperStep(); SavePaperSetup(); } } }
    public string VerticalOffset { get => _verticalOffset; set { if (Set(ref _verticalOffset, value)) { AdvanceToPaperStep(); SavePaperSetup(); } } }
    // X 往返设置：位于操作员页 Xc 参数下方；范围使用 X 轴伺服绝对坐标（mm），仅约束绘图阶段。
    /// <summary>
    /// 操作员在纸面设置里保存的往返开关（落盘到 paper-setup.json）。它是操作员的偏好，不会因为选中了
    /// 某个不允许 X 轴动作的内置图案而被改写——切回其它图案后按原偏好恢复。界面与规划读的是
    /// <see cref="IsXReciprocationEffective"/>。
    /// </summary>
    public bool XReciprocationEnabled
    {
        get => _xReciprocationEnabled;
        set
        {
            if (!Set(ref _xReciprocationEnabled, value)) return;
            // 生效开关由保存的开关与图案约束共同决定，这里必须一并通知：复选框绑定的是生效值。
            OnPropertyChanged(nameof(IsXReciprocationEffective));
            NotifyXReciprocationInputAvailability();
            AdvanceToPaperStep();
            SavePaperSetup();
        }
    }
    /// <summary>
    /// 本次真正生效的往返开关 = 操作员保存的开关 且 当前图案允许 X 轴动作。复选框绑定这里，因此固定 X
    /// 图案下显示的就是实际会发生的事（X 不动，复选框为未勾选且禁用）；写入只在允许时转交保存的开关，
    /// 锁定期间界面已禁用，这一层是防御而不是正常路径。
    /// </summary>
    public bool IsXReciprocationEffective
    {
        get => XReciprocationEnabled && PatternAllowsXAxisMotion;
        set { if (PatternAllowsXAxisMotion) XReciprocationEnabled = value; }
    }
    /// <summary>当前图案是否允许 X 轴动作；内置固定 X 图案（Logo）为 false，自定义图案不受该约束。</summary>
    public bool PatternAllowsXAxisMotion => PatternSource == "自定义图案" || SelectedPattern?.AllowsXAxisMotion != false;
    /// <summary>固定 X 图案的说明行；允许 X 动作时为空，界面据此整行折叠。</summary>
    public bool HasXAxisMotionConstraint => !PatternAllowsXAxisMotion;
    public string XAxisMotionConstraintText => PatternAllowsXAxisMotion ? "" :
        $"「{SelectedPattern?.Name}」为固定 X 图案：绘图时 X 轴不动作（X 固定在纸面中心 Xc），往返设置本次不生效。";
    public string XMinPosition { get => _xMinPosition; set { if (Set(ref _xMinPosition, value)) { AdvanceToPaperStep(); SavePaperSetup(); } } }
    public string XMaxPosition { get => _xMaxPosition; set { if (Set(ref _xMaxPosition, value)) { AdvanceToPaperStep(); SavePaperSetup(); } } }
    public string XRoundTrips { get => _xRoundTrips; set { if (Set(ref _xRoundTrips, value)) { AdvanceToPaperStep(); SavePaperSetup(); } } }
    /// <summary>往返次数模式（0=自动，1=手动）。切换不覆盖手动次数；模式变化使预检失效并保存。</summary>
    public int XRoundTripModeIndex
    {
        get => _xRoundTripAuto ? 0 : 1;
        set
        {
            var auto = value == 0;
            if (!Set(ref _xRoundTripAuto, auto)) return;
            OnPropertyChanged(nameof(IsXRoundTripAuto));
            NotifyXReciprocationInputAvailability();
            AdvanceToPaperStep();
            SavePaperSetup();
        }
    }
    public bool IsXRoundTripAuto => _xRoundTripAuto;
    /// <summary>自动模式的目标周期（秒）：预检按它初选往返次数；仅自动模式（且往返开启）可编辑。</summary>
    public string XRoundTripTargetPeriod
    {
        get => _xRoundTripTargetPeriod;
        set { if (Set(ref _xRoundTripTargetPeriod, value)) { AdvanceToPaperStep(); SavePaperSetup(); } }
    }
    /// <summary>往返未生效（关闭往返，或当前图案固定 X）时保留参数值并禁用相关输入；批量占用设备时与其它纸面输入一同禁用。</summary>
    public bool IsXReciprocationInputEnabled => IsManualControlEnabled && IsXReciprocationEffective;
    /// <summary>固定 X 图案下连开关本身也禁用：此时勾选它不会有任何效果。</summary>
    public bool IsXReciprocationToggleEnabled => IsManualControlEnabled && PatternAllowsXAxisMotion;
    /// <summary>手动往返次数仅在手动模式（且往返开启）下可编辑；自动模式下次数由预检确定。</summary>
    public bool IsXRoundTripsInputEnabled => IsXReciprocationInputEnabled && !IsXRoundTripAuto;
    /// <summary>目标周期仅在自动模式（且往返开启）下可编辑；手动模式按设定次数执行，周期休眠。</summary>
    public bool IsXRoundTripTargetPeriodInputEnabled => IsXReciprocationInputEnabled && IsXRoundTripAuto;

    /// <summary>
    /// 往返输入可用性由开关、模式与批量占用共同决定：任一来源变化都必须刷新全部派生属性，
    /// 否则输入框会停留在过期的启用状态（关闭往返后仍可编辑，或批量结束后仍被禁用）。
    /// </summary>
    private void NotifyXReciprocationInputAvailability()
    {
        OnPropertyChanged(nameof(IsXReciprocationInputEnabled));
        OnPropertyChanged(nameof(IsXReciprocationToggleEnabled));
        OnPropertyChanged(nameof(IsXRoundTripsInputEnabled));
        OnPropertyChanged(nameof(IsXRoundTripTargetPeriodInputEnabled));
    }

    /// <summary>
    /// 图案切换会改变「本次是否允许 X 轴动作」：生效开关、开关与输入的可用性、以及固定 X 说明行必须一起
    /// 刷新，否则界面会停留在上一个图案的状态（固定 X 图案下仍显示可勾选的往返开关）。
    /// </summary>
    private void NotifyPatternXAxisConstraint()
    {
        OnPropertyChanged(nameof(PatternAllowsXAxisMotion));
        OnPropertyChanged(nameof(IsXReciprocationEffective));
        OnPropertyChanged(nameof(HasXAxisMotionConstraint));
        OnPropertyChanged(nameof(XAxisMotionConstraintText));
        NotifyXReciprocationInputAvailability();
    }

    /// <summary>“停止演示”的可用性与禁用原因同源，成对刷新避免按钮与提示说的不是一回事。</summary>
    private void NotifyStopDemoAvailability()
    {
        OnPropertyChanged(nameof(CanStopDemo));
        OnPropertyChanged(nameof(StopDemoBlocker));
    }
    public string SelectedRecipeName { get => _selectedRecipeName; set => ApplyRecipe(value); }

    public bool PreserveCorners
    {
        get => _preserveCorners;
        internal set
        {
            if (!Set(ref _preserveCorners, value)) return;
            NotifyAngleAvailability();
            InvalidatePrecheck();
        }
    }

    /// <summary>
    /// 曲线保真：对有源几何的圆、圆弧、椭圆与样条按曲率连续限速，并在真实曲线接缝达到切向转角范围时
    /// 零速通过。普通无来源折线不自动拟合为曲线，也不因此得到曲率限速。
    /// </summary>
    public bool PreserveCurves
    {
        get => _preserveCurves;
        internal set
        {
            if (!Set(ref _preserveCurves, value)) return;
            NotifyAngleAvailability();
            InvalidatePrecheck();
        }
    }

    /// <summary>
    /// 生效的曲线保真值：加载旧 recipes.json 时已按旧尖角保真推导过（见构造函数），因此这里与
    /// <see cref="PreserveCurves"/> 同值；单独暴露是为了让「持久化值可能为 null」的兼容路径显式可见。
    /// </summary>
    public bool EffectivePreserveCurves => PreserveCurves;

    /// <summary>
    /// 直线／曲线切换零速：连续亮光笔画中直线与曲线双向切换时前后都为零速，相切连接也生效。
    /// 独立于另外两个保真开关，任意组合下可单独开启；默认关闭。
    /// </summary>
    public bool StopAtLineCurveTransition
    {
        get => _stopAtLineCurveTransition;
        internal set
        {
            if (!Set(ref _stopAtLineCurveTransition, value)) return;
            InvalidatePrecheck();
        }
    }

    /// <summary>
    /// 两直线转角范围（°，行进方向转角：直行 0、直角 90、掉头 180）。保真开关关闭时输入禁用但保存值保留；
    /// 修改任一边界都会让旧预检失效并更新计划哈希。
    /// </summary>
    public string CornerStopMinAngle
    {
        get => _cornerStopMinAngle;
        set
        {
            if (!Set(ref _cornerStopMinAngle, value)) return;
            InvalidatePrecheck();
        }
    }

    public string CornerStopMaxAngle
    {
        get => _cornerStopMaxAngle;
        set
        {
            if (!Set(ref _cornerStopMaxAngle, value)) return;
            InvalidatePrecheck();
        }
    }

    /// <summary>两曲线接缝切向转角范围（°）：比较上一曲线末端与下一曲线起端的单位切向量。</summary>
    public string CurveJoinStopMinAngle
    {
        get => _curveJoinStopMinAngle;
        set
        {
            if (!Set(ref _curveJoinStopMinAngle, value)) return;
            InvalidatePrecheck();
        }
    }

    public string CurveJoinStopMaxAngle
    {
        get => _curveJoinStopMaxAngle;
        set
        {
            if (!Set(ref _curveJoinStopMaxAngle, value)) return;
            InvalidatePrecheck();
        }
    }

    /// <summary>直线转角范围是否可编辑：只在尖角保真开启时有意义（关闭时禁用但保留保存值）。</summary>
    public bool IsCornerAngleRangeEnabled => PreserveCorners;

    /// <summary>曲线接缝范围是否可编辑：只在曲线保真开启时有意义（关闭时禁用但保留保存值）。</summary>
    public bool IsCurveJoinAngleRangeEnabled => PreserveCurves;

    private void NotifyAngleAvailability()
    {
        OnPropertyChanged(nameof(IsCornerAngleRangeEnabled));
        OnPropertyChanged(nameof(IsCurveJoinAngleRangeEnabled));
    }

    public bool PrioritizeDrawingSpeed
    {
        get => _prioritizeDrawingSpeed;
        internal set
        {
            if (!Set(ref _prioritizeDrawingSpeed, value)) return;
            InvalidatePrecheck();
        }
    }

    public bool LocalDynamicSlowdown
    {
        get => _localDynamicSlowdown;
        internal set
        {
            if (!Set(ref _localDynamicSlowdown, value)) return;
            InvalidatePrecheck();
        }
    }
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
    private string _maxSegmentLength = "5.00";
    public string MaxSegmentLength
    {
        get => _maxSegmentLength;
        set
        {
            if (!Set(ref _maxSegmentLength, value)) return;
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
    public string CurveCentripetalAcceleration
    {
        get => _curveCentripetalAcceleration;
        set
        {
            if (!Set(ref _curveCentripetalAcceleration, value)) return;
            InvalidatePrecheck();
            OnPropertyChanged(nameof(CurrentRecipe));
            OnPropertyChanged(nameof(MotionPlanText));
        }
    }
    /// <summary>画曲线速度（mm/s）：已知圆/圆弧/椭圆绘制段的巡航上限；空值或无效值在预检中被拒绝。</summary>
    public string CurveSpeed
    {
        get => _curveSpeed;
        set
        {
            if (!Set(ref _curveSpeed, value)) return;
            InvalidatePrecheck();
            OnPropertyChanged(nameof(CurrentRecipe));
            OnPropertyChanged(nameof(MotionPlanText));
        }
    }
    /// <summary>空走速度（mm/s）：计划内轮廓间关激光定位空移的行驶速度。</summary>
    public string RapidSpeed
    {
        get => _rapidSpeed;
        set
        {
            if (!Set(ref _rapidSpeed, value)) return;
            InvalidatePrecheck();
            OnPropertyChanged(nameof(CurrentRecipe));
        }
    }
    /// <summary>待机动作速度（mm/s）：开场直达首点、收尾回待机空移与到待机/打包位置定位的行驶速度。</summary>
    public string StandbySpeed
    {
        get => _standbySpeed;
        set
        {
            if (!Set(ref _standbySpeed, value)) return;
            InvalidatePrecheck();
            OnPropertyChanged(nameof(CurrentRecipe));
        }
    }
    /// <summary>空走进入绘制前的慢速过渡距离（mm）：0 表示关闭；其余值必须为非负有限数。</summary>
    public string RapidApproachDistance
    {
        get => _rapidApproachDistance;
        set
        {
            if (!Set(ref _rapidApproachDistance, value)) return;
            InvalidatePrecheck();
            OnPropertyChanged(nameof(CurrentRecipe));
        }
    }
    /// <summary>
    /// 尖角保真最小直线长度（mm）：只有转角两侧的直线都长于该值才在转角零速衔接。0 表示不设下限
    /// （所有真实转角零速，等同旧行为）；其余值必须为非负有限数。
    /// </summary>
    public string CornerFidelityMinLineLength
    {
        get => _cornerFidelityMinLineLength;
        set
        {
            if (!Set(ref _cornerFidelityMinLineLength, value)) return;
            InvalidatePrecheck();
            OnPropertyChanged(nameof(CurrentRecipe));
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

    /// <summary>
    /// 预检已并入演示按钮（点击后先预检、通过即自动演示），所以可用性不再要求已有通过的预检结果；
    /// 只在批量占用设备、停止确认中或协调器正在执行/切换作业时禁用。
    /// </summary>
    public bool CanStartDemo => IsManualControlEnabled && !_isStopInProgress &&
        _coordinator.State is not (JobState.Prechecking or JobState.Preloading or JobState.Running or JobState.Stopping);

    /// <summary>
    /// 待机位/打包位定位与手动出光只在设备空闲时可用：已连接、批量未占用设备、停止确认未在进行中。
    /// 批量运行期间这四个按钮整体隐藏（页脚区域），协调器侧另有同口径的设备状态拒绝。
    /// </summary>
    public bool CanManualPositioning => IsConnected && IsManualControlEnabled && !_isStopInProgress;
    public bool CanManualLaserOn => CanManualPositioning && !_coordinator.IsManualLaserTestActive;
    public bool CanManualLaserOff => CanManualPositioning;
    public string ManualActionButtonBlocker => !IsConnected ? "控制器未连接，无法执行设备动作。"
        : _isStopInProgress ? "停止处理中：正在等待控制器读回确认。"
        : "批量演示进行中，手动动作不可用。";
    public PatternCard? SelectedPattern
    {
        get => _selectedPattern;
        set
        {
            if (!Set(ref _selectedPattern, value)) return;
            CancelPendingImport();
            if (PatternSource == "内置图案") UpdatePreview(value?.Contours ?? []);
            NotifyPatternXAxisConstraint();
            NotifyArtworkProperties();
            InvalidatePrecheck();
        }
    }
    public IReadOnlyList<string> Failures { get => _failures; private set => Set(ref _failures, value); }
    public PointCollection PreviewPoints { get => _previewPoints; private set => Set(ref _previewPoints, value); }
    public Geometry PreviewGeometry { get => _previewGeometry; private set => Set(ref _previewGeometry, value); }
    /// <summary>
    /// 批量演示进行中显示正在播放的那张图（清单选中与中部预览随之切换），否则显示操作员正在编辑的图案。
    /// </summary>
    public string DrawingName => _batchDrawingName ?? (PatternSource == "自定义图案" ? _customArtwork?.SourceName ?? "尚未导入" : SelectedPattern?.Name ?? "未选择");
    public string DrawingSize => _batchDrawingContours is { } batchContours ? DescribeContours(batchContours) : TryGetLaidOutArtwork(out var artwork, out _)
        ? DescribeDimensions(artwork, _plan?.ExecutionPointCount)
        : PatternSource == "自定义图案" ? "等待有效 DXF 与纸面参数" : "纸面参数无效";
    public int? ActualTrajectoryPointCount => _plan?.ExecutionPointCount;
    public string TheoreticalDrawingDuration => _plan is not null
        ? $"{(_plan.PreserveCorners ? "尖角保真 · " : "")}有效绘图预计 {FormatDuration(_plan.EffectiveDrawingSeconds)}（{(_plan.EstimatedWithControllerDynamics ? "按控制器轴动态参数估计" : "按配方加速度估计")}）"
            + LeadInText(_plan)
            + $" · 绘图、关光引入与开关光等待预计 {FormatDuration(_plan.EstimatedDuration.TotalSeconds)}"
        : TryGetLaidOutArtwork(out var artwork, out _) && CurrentRecipe.Validate().Count == 0
        ? $"理论绘制时长 {FormatDuration(DeduplicatedDrawingLength(artwork) / CurrentRecipe.DrawingSpeedMmPerSecond)}（按 {CurrentRecipe.DrawingSpeedMmPerSecond:F2} mm/s）"
        : "理论绘制时长待纸面与配方参数有效后计算";
    public bool IsImporting => _importCancellation is not null;
    public string ImportStatus => IsImporting ? "正在读取并解析 CAD 图案…" : _customArtwork is null ? "可导入 DXF 与 DWG 图纸。" :
        _customArtwork.IsUsable ? $"已加载 {_customArtwork.SourceName}，{_customArtwork.Points.Count} 个轮廓采样点；实际轨迹点将在预检后生成。" :
        string.Join(" ", _customArtwork.Issues.Select(issue => issue.Message));
    public IReadOnlyList<string> ImportIssues => _customArtwork?.Issues.Select(issue => $"[{issue.Code}] {issue.Message}").ToArray() ?? [];
    public IReadOnlyList<SavedPatternCard> CustomPatterns => _customPatterns;
    public SavedPatternCard? SelectedCustomPattern { get => _selectedCustomPattern; private set => Set(ref _selectedCustomPattern, value); }
    // 来自图案库或内容重复的图案也保持保存按钮可按：提示只在按下保存后出现，不在选中/导入时自动显示。
    public bool CanSaveCustomPattern
    {
        get
        {
            if (_customPatternStore is null || _customArtwork is not { IsUsable: true } artwork || artwork.Source is null) return false;
            return true;
        }
    }
    /// <summary>Explains a refused save attempt; empty until the operator presses save, cleared when the pattern changes.</summary>
    public string? CustomPatternSaveBlocker => _customPatternStore is null ? "当前运行未配置图案库存储位置。" : _customPatternSaveHint;

    private void SetCustomPatternSaveHint(string? hint)
    {
        if (string.Equals(_customPatternSaveHint, hint, StringComparison.Ordinal)) return;
        _customPatternSaveHint = hint;
        OnPropertyChanged(nameof(CustomPatternSaveBlocker));
        NotifyCommandState();
    }
    public string CustomPatternLibraryStatus => _customPatternStore is null
        ? "当前运行未配置图案库存储位置。"
        : _customPatternLibraryError ?? (_customPatterns.Count == 0 ? "尚未保存任何自定义图案。" : $"图案库已有 {_customPatterns.Count} 个图案。");

    public IReadOnlyList<BatchPlaylistCard> BatchPlaylistCards => _batchPlaylistCards;
    public BatchPlaylistCard? SelectedBatchItem { get => _selectedBatchItem; set => Set(ref _selectedBatchItem, value); }
    public bool IsBatchRunning
    {
        get => _isBatchRunning;
        private set
        {
            if (!Set(ref _isBatchRunning, value)) return;
            OnPropertyChanged(nameof(IsManualControlEnabled));
            NotifyStopDemoAvailability();
            NotifyXReciprocationInputAvailability();
            NotifyCommandState();
        }
    }

    /// <summary>Paper and single-job controls are disabled while a batch owns the device.</summary>
    public bool IsManualControlEnabled => !_isBatchRunning;

    /// <summary>
    /// True while a stop request is being executed and confirmed against the controller's own readback.
    /// Start, pause, batch start and batch precheck stay disabled for the whole window — not just while
    /// the coordinator gate is held — so nothing can slip in between the stop request and its confirmation.
    /// </summary>
    public bool IsStopInProgress
    {
        get => _isStopInProgress;
        private set
        {
            if (!Set(ref _isStopInProgress, value)) return;
            OnPropertyChanged(nameof(StartBatchBlocker));
            OnPropertyChanged(nameof(CanPause));
            NotifyStopDemoAvailability();
            NotifyCommandState();
        }
    }

    public bool BatchLoop
    {
        get => _batchLoop;
        set { if (Set(ref _batchLoop, value)) PersistBatchPlaylist(); }
    }

    public string BatchDwellSeconds
    {
        get => _batchDwellSeconds;
        set { if (Set(ref _batchDwellSeconds, value)) PersistBatchPlaylist(); }
    }

    public string BatchProgressText { get => _batchProgressText; private set => Set(ref _batchProgressText, value); }

    /// <summary>A batch owns the device while it runs, and its own precheck must have passed before it may start.</summary>
    public bool HasBatchPrechecked { get => _hasBatchPrechecked; private set => Set(ref _hasBatchPrechecked, value); }
    public string BatchPrecheckMessage { get => _batchPrecheckMessage; private set => Set(ref _batchPrecheckMessage, value); }
    public bool CanPrecheckBatch => !_isBatchRunning && !_isStopInProgress && _batchPlaylist.Count > 0;
    public bool CanStartBatch => !_isBatchRunning && !_isStopInProgress && _batchPlaylist.Count > 0;

    /// <summary>Why 开始批量演示 is unavailable; a disabled button drops tooltips unless asked not to.</summary>
    public string? StartBatchBlocker
    {
        get
        {
            if (_isStopInProgress) return "停止处理中：正在等待控制器读回确认，暂不能启动。";
            if (_isBatchRunning) return "批量演示进行中；请先停止当前批次。";
            if (_batchPlaylist.Count == 0) return "播放清单为空，请先加入图案。";
            return null;
        }
    }
    public string BatchPlaylistStatus => _batchPlaylistStore is null
        ? "当前运行未配置播放清单存储位置。"
        : _batchPlaylistError ?? (_batchPlaylist.Count == 0 ? "播放清单为空，请先加入图案。" : $"播放清单共 {_batchPlaylist.Count} 张图。");
    public int EffectiveBufferCapacity => _coordinator.Identity?.BufferCapacity ?? _machineOptions?.BufferCapacity ?? 512;
    public Recipe CurrentRecipe => new(Recipes.First(recipe => recipe.Name == SelectedRecipeName).Version,
        ParseRecipeValue(DrawingSpeed), ParseRecipeValue(SegmentTolerance), EffectiveBufferCapacity, ParseRecipeValue(CornerAcceleration), ParseRecipeValue(MaxSegmentLength),
        _machineOptions?.LaserOnDelayMs ?? 0, _machineOptions?.LaserOffDelayMs ?? 0)
        {
            PreserveCorners = PreserveCorners,
            PreserveCurves = PreserveCurves,
            StopAtLineCurveTransition = StopAtLineCurveTransition,
            CornerStopMinAngleDegrees = ParseRecipeValue(CornerStopMinAngle),
            CornerStopMaxAngleDegrees = ParseRecipeValue(CornerStopMaxAngle),
            CurveJoinStopMinAngleDegrees = ParseRecipeValue(CurveJoinStopMinAngle),
            CurveJoinStopMaxAngleDegrees = ParseRecipeValue(CurveJoinStopMaxAngle),
            CurveCentripetalAccelerationMmPerSecondSquared = ParseRecipeValue(CurveCentripetalAcceleration),
            CurveSpeedMmPerSecond = ParseRecipeValue(CurveSpeed),
            RapidSpeedMmPerSecond = ParseRecipeValue(RapidSpeed),
            StandbySpeedMmPerSecond = ParseRecipeValue(StandbySpeed),
            RapidApproachDistanceMm = ParseRecipeValue(RapidApproachDistance),
            CornerFidelityMinLineLengthMm = ParseRecipeValue(CornerFidelityMinLineLength)
        };
    public string MotionPlanText
    {
        get
        {
            var profiles = _plan?.Blocks.SelectMany(block => block.Commands).Select(command => command.SpeedProfile).OfType<SegmentSpeedProfile>().ToArray() ?? [];
            return profiles.Length == 0
                ? $"SP 前瞻待预检 · BASE 轴连续插补 · 直线加减速度 {CornerAcceleration} mm/s² · 曲线向心上限 {CurveCentripetalAcceleration} mm/s²"
                : $"SP 前瞻 {profiles.Length} 段 · 实际轨迹点 {_plan!.ExecutionPointCount} · 段速 {profiles.Min(profile => profile.CruiseSpeed):F2}–{profiles.Max(profile => profile.CruiseSpeed):F2} 控制器单位/s · MERGE 开启";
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
            _customArtworkFromLibrary = false;
            SetCustomPatternSaveHint(null);
            PatternSource = "自定义图案";
            UpdatePreview(CurrentArtwork());
            NotifyArtworkProperties();
            OnPropertyChanged(nameof(ImportIssues));
            OnPropertyChanged(nameof(CanSaveCustomPattern));
            NotifyCommandState();
            InvalidatePrecheck();
            Message = artwork.IsUsable ? $"已导入 {artwork.SourceName}；点击开始演示将先自动预检。" : $"导入失败：{ImportStatus}";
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

    private async Task SaveCustomPatternAsync()
    {
        try
        {
            if (_customPatternStore is null) throw new InvalidOperationException("当前运行未配置图案库存储位置。");
            var artwork = _customArtwork;
            if (artwork is null || !artwork.IsUsable || artwork.Source is null || artwork.TessellationOptions is null)
                throw new InvalidOperationException("请先导入一份可用的 DXF 图案。");
            // The save button stays enabled for these cases; pressing save is what surfaces the explanation.
            if (_customArtworkFromLibrary)
            {
                SetCustomPatternSaveHint("当前图案来自图案库，无需重复保存。");
                return;
            }
            var existing = _customPatterns.FirstOrDefault(card =>
                string.Equals(card.SourceHash, artwork.Source.Sha256, StringComparison.Ordinal));
            if (existing is not null)
            {
                SetCustomPatternSaveHint($"当前文件与已保存的“{existing.Name}”内容相同，已避免重复保存。");
                return;
            }

            var saved = new SavedPattern(
                Guid.NewGuid().ToString("N"),
                artwork.SourceName,
                artwork.Source.Text,
                artwork.Contours.Select(contour => new SavedContour(Flatten(contour))).ToArray(),
                artwork.Issues.ToArray(),
                artwork.TessellationOptions.CurveChordToleranceMm,
                artwork.TessellationOptions.MaxPointsPerCurve,
                DateTimeOffset.UtcNow);
            // Write first, then commit to memory: a failed write must not leave the list ahead of the file.
            _customPatternStore.Save(new CustomPatternLibrary(CustomPatternLibrary.CurrentSchemaVersion, [.. _savedPatterns, saved]));
            _savedPatterns = [.. _savedPatterns, saved];
            RefreshCustomPatterns();
            Message = $"已保存到图案库：{artwork.SourceName}；可在自定义图案列表中选择。";
            await _recordAsync("CustomPatternSaved", $"已保存自定义图案：{artwork.SourceName}。");
        }
        catch (Exception ex) { Message = $"图案未保存：{ex.Message}"; }
    }

    private void SelectCustomPattern(SavedPatternCard? card)
    {
        if (card is null || _savedPatterns.FirstOrDefault(pattern => pattern.Id == card.Id) is not { } saved) return;
        CancelPendingImport();
        // Rebuild the same shape the importer produces: the DXF text drives planning and re-tessellation,
        // the stored contours only avoid re-parsing until then.
        _customArtwork = SavedPatternArtwork(saved);
        _customArtworkFromLibrary = true;
        SetCustomPatternSaveHint(null);
        PatternSource = "自定义图案";
        UpdatePreview(CurrentArtwork());
        NotifyArtworkProperties();
        OnPropertyChanged(nameof(ImportStatus));
        OnPropertyChanged(nameof(ImportIssues));
        SelectedCustomPattern = card;
        OnPropertyChanged(nameof(CanSaveCustomPattern));
        NotifyCommandState();
        InvalidatePrecheck();
        Message = $"已选择图案库中的 {saved.SourceFileName}；点击开始演示将先自动预检。";
    }

    private async Task DeleteCustomPatternAsync()
    {
        try
        {
            if (_customPatternStore is null) throw new InvalidOperationException("当前运行未配置图案库存储位置。");
            if (SelectedCustomPattern is not { } card) throw new InvalidOperationException("请先选择要删除的图案。");
            var updated = _savedPatterns.Where(pattern => pattern.Id != card.Id).ToArray();
            _customPatternStore.Save(new CustomPatternLibrary(CustomPatternLibrary.CurrentSchemaVersion, updated));
            _savedPatterns = updated;
            SelectedCustomPattern = null;
            SetCustomPatternSaveHint(null);
            if (_customArtwork?.Source is { } source && string.Equals(source.Sha256, card.SourceHash, StringComparison.Ordinal))
            {
                _customArtwork = null;
                _customArtworkFromLibrary = false;
                if (IsCustomPatternSource) UpdatePreview(Array.Empty<IReadOnlyList<PaperPoint>>());
                NotifyArtworkProperties();
                OnPropertyChanged(nameof(ImportStatus));
                OnPropertyChanged(nameof(ImportIssues));
                InvalidatePrecheck();
            }
            RefreshCustomPatterns();
            RefreshBatchPlaylist();
            Message = $"已从图案库删除：{card.Name}。";
            await _recordAsync("CustomPatternDeleted", $"已删除自定义图案：{card.Name}。");
        }
        catch (Exception ex) { Message = $"图案未删除：{ex.Message}"; }
    }

    /// <summary>Rebuilds the saved-pattern cards from the loaded library.</summary>
    private void RefreshCustomPatterns()
    {
        _customPatterns = _savedPatterns.Select(pattern => new SavedPatternCard(
            pattern.Id,
            pattern.SourceFileName,
            $"{pattern.Contours.Sum(contour => contour.Coordinates.Length) / 2} 个轮廓采样点 · 保存于 {pattern.SavedAt.ToLocalTime():yyyy-MM-dd HH:mm}",
            SourceHash(pattern.DxfText),
            pattern.Contours.Select(ToContour).ToArray())).ToArray();
        OnPropertyChanged(nameof(CustomPatterns));
        OnPropertyChanged(nameof(CanSaveCustomPattern));
        OnPropertyChanged(nameof(CustomPatternSaveBlocker));
        OnPropertyChanged(nameof(CustomPatternLibraryStatus));
        NotifyCommandState();
    }

    private static double[] Flatten(IReadOnlyList<PaperPoint> contour)
    {
        var coordinates = new double[contour.Count * 2];
        for (var index = 0; index < contour.Count; index++)
        {
            coordinates[index * 2] = contour[index].U.Value;
            coordinates[index * 2 + 1] = contour[index].V.Value;
        }
        return coordinates;
    }

    private static IReadOnlyList<PaperPoint> ToContour(SavedContour contour)
    {
        var points = new PaperPoint[contour.Coordinates.Length / 2];
        for (var index = 0; index < points.Length; index++)
            points[index] = new PaperPoint(new Millimeters(contour.Coordinates[index * 2]), new Millimeters(contour.Coordinates[index * 2 + 1]));
        return points;
    }

    private static string SourceHash(string text) => new DxfSourceSnapshot("source", text).Sha256;

    /// <summary>Rebuilds the same shape the importer produces, so a saved pattern plans like a fresh import.</summary>
    private static ArtworkDocument SavedPatternArtwork(SavedPattern saved) =>
        new(saved.SourceFileName, saved.Contours.Select(ToContour).ToArray(), saved.Issues)
        {
            Source = new DxfSourceSnapshot(saved.SourceFileName, saved.DxfText),
            TessellationOptions = new ImportOptions(saved.CurveChordToleranceMm, saved.MaxPointsPerCurve)
        };

    private void AddCurrentArtworkToBatch()
    {
        try
        {
            if (PatternSource == "内置图案")
            {
                if (SelectedPattern is not { } pattern) throw new InvalidOperationException("请先选择一个内置图案。");
                _batchPlaylist.Add(new BatchPlaylistEntry("内置图案", pattern.Id));
            }
            else
            {
                if (SelectedCustomPattern is not { } card)
                    throw new InvalidOperationException("请先选择已保存的图案；刚导入的自定义图案需先保存到图案库。");
                _batchPlaylist.Add(new BatchPlaylistEntry("自定义图案", card.Id));
            }
            PersistBatchPlaylist();
            RefreshBatchPlaylist();
            SelectedBatchItem = _batchPlaylistCards.LastOrDefault();
            Message = $"已加入播放清单：{DrawingName}（清单共 {_batchPlaylist.Count} 张）。";
        }
        catch (Exception error) { Message = $"未加入播放清单：{error.Message}"; }
    }

    private void RemoveSelectedBatchItem()
    {
        if (SelectedBatchItem is not { } card || card.Position - 1 >= _batchPlaylist.Count) return;
        _batchPlaylist.RemoveAt(card.Position - 1);
        PersistBatchPlaylist();
        RefreshBatchPlaylist();
        SelectedBatchItem = _batchPlaylistCards.ElementAtOrDefault(Math.Min(card.Position - 1, _batchPlaylistCards.Count - 1));
    }

    private void MoveSelectedBatchItem(int offset)
    {
        if (SelectedBatchItem is not { } card) { Message = "请先选择播放清单中的图案。"; return; }
        var from = card.Position - 1;
        var to = from + offset;
        if (from < 0 || from >= _batchPlaylist.Count || to < 0 || to >= _batchPlaylist.Count) return;
        (_batchPlaylist[from], _batchPlaylist[to]) = (_batchPlaylist[to], _batchPlaylist[from]);
        PersistBatchPlaylist();
        RefreshBatchPlaylist();
        SelectedBatchItem = _batchPlaylistCards[to];
    }

    private void ClearBatchPlaylist()
    {
        if (_batchPlaylist.Count == 0) return;
        _batchPlaylist.Clear();
        PersistBatchPlaylist();
        RefreshBatchPlaylist();
        SelectedBatchItem = null;
        Message = "已清空播放清单。";
    }

    /// <summary>Rebuilds the playlist cards, dropping slots whose source pattern no longer exists.</summary>
    private void RefreshBatchPlaylist()
    {
        var cards = new List<BatchPlaylistCard>(_batchPlaylist.Count);
        var unresolved = 0;
        foreach (var entry in _batchPlaylist)
        {
            if (ResolveBatchEntry(entry, out var preview) is { } name && preview is not null)
                cards.Add(new BatchPlaylistCard(cards.Count + 1, entry.Kind, entry.Id, name, preview));
            else
                unresolved++;
        }
        if (unresolved > 0)
        {
            _batchPlaylist.RemoveAll(entry => ResolveBatchEntry(entry, out _) is null);
            _batchPlaylistError = $"播放清单中有 {unresolved} 个条目无法解析（图案可能已删除），已移除。";
            PersistBatchPlaylist();
        }
        _batchPlaylistCards = cards;
        OnPropertyChanged(nameof(BatchPlaylistCards));
        OnPropertyChanged(nameof(BatchPlaylistStatus));
        OnPropertyChanged(nameof(CanStartBatch));
        OnPropertyChanged(nameof(CanPrecheckBatch));
        NotifyCommandState();
        InvalidateBatchPrecheck();
    }

    /// <summary>Resolves a playlist slot to its display name and thumbnail, or null when the source is gone.</summary>
    private string? ResolveBatchEntry(BatchPlaylistEntry entry, out Geometry? preview)
    {
        preview = null;
        if (entry.Kind == "内置图案")
        {
            if (Patterns.FirstOrDefault(pattern => pattern.Id == entry.Id) is not { } pattern) return null;
            preview = pattern.ThumbnailGeometry;
            return pattern.Name;
        }
        preview = _customPatterns.FirstOrDefault(card => card.Id == entry.Id)?.PreviewGeometry;
        return preview is null ? null : _savedPatterns.FirstOrDefault(pattern => pattern.Id == entry.Id)?.SourceFileName;
    }

    private bool TryReadBatchDwell(out TimeSpan dwell)
    {
        dwell = TimeSpan.Zero;
        if (!int.TryParse(_batchDwellSeconds, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var seconds) || seconds < 0 || seconds > 3600)
            return false;
        dwell = TimeSpan.FromSeconds(seconds);
        return true;
    }

    private void PersistBatchPlaylist()
    {
        OnPropertyChanged(nameof(BatchPlaylistStatus));
        OnPropertyChanged(nameof(CanStartBatch));
        OnPropertyChanged(nameof(CanPrecheckBatch));
        NotifyCommandState();
        InvalidateBatchPrecheck();
        if (!TryReadBatchDwell(out var dwell))
        {
            _batchPlaylistError = "图间间隔必须是 0 到 3600 秒之间的整数，该设置未保存。";
            OnPropertyChanged(nameof(BatchPlaylistStatus));
            return;
        }
        if (_batchPlaylistStore is null) return;
        try
        {
            _batchPlaylistStore.Save(new BatchPlaylist(BatchPlaylist.CurrentSchemaVersion, _batchLoop, (int)dwell.TotalSeconds, _batchPlaylist.ToArray()));
            _batchPlaylistError = null;
        }
        catch (Exception error) { _batchPlaylistError = $"播放清单未保存：{error.Message}"; }
        OnPropertyChanged(nameof(BatchPlaylistStatus));
    }

    private async Task RunBatchAsync()
    {
        try
        {
            if (_isBatchRunning) return;
            if (!TryReadBatchDwell(out var dwell)) throw new InvalidOperationException("图间间隔必须是 0 到 3600 秒之间的整数。");
            var items = ResolveBatchItems();
            if (items.Count == 0) throw new InvalidOperationException("播放清单中没有可解析的图案，请重新添加。");

            // 激光开启时也允许开始批量演示：先以读回确认结束手动激光会话，再预检与启动。
            if (!await StopManualLaserBeforeDemoAsync("开始批量演示前自动关闭激光"))
            {
                BatchProgressText = Message;
                return;
            }

            // 批量预检并入演示按钮：清单尚未预检或结果已失效时先逐张预检，未通过则不启动。
            // 已通过的重复播放（同一清单、参数未变）不再重复预检。
            if (!_batchPrecheckPassed)
            {
                await PrecheckBatchAsync();
                if (!_batchPrecheckPassed) return;
            }

            // Freeze the paper setup, recipe and X reciprocation now: the batch plays these values whatever is edited later.
            var setup = BuildSetup();
            var recipe = Recipe();
            var xReciprocation = BuildXReciprocation();
            InvalidateSinglePrecheck();
            _reportedBatchImages = 0;
            _batchPlayingIndex = null;
            IsBatchRunning = true;
            BatchProgressText = $"正在启动批量演示：{items.Count} 张图…";
            await RecordAsync("BatchStarted", $"批量演示开始：{items.Count} 张图，循环 {(BatchLoop ? "开启" : "关闭")}，图间间隔 {dwell.TotalSeconds:F0} 秒。");

            var result = await _batchRunner.RunAsync(items, new BatchDemoSettings(setup, recipe, BatchLoop, dwell, xReciprocation), CancellationToken.None);

            BatchProgressText = result.Status;
            await RecordAsync(result.CompletedAll ? "BatchCompleted" : "BatchStopped", result.Status);
        }
        catch (Exception error)
        {
            BatchProgressText = $"批量演示未启动：{error.Message}";
            await RecordAsync("BatchStopped", BatchProgressText);
        }
        finally
        {
            IsBatchRunning = false;
            EndBatchDisplayTakeover();
        }
    }

    /// <summary>
    /// Plans and preflights every playlist image without moving anything, mirroring the single-job precheck.
    /// 开始批量演示 calls this before playing; the runner repeats the check per image as it draws, so a
    /// passing result is a gate for the auto start, not a substitute for the per-image check.
    /// </summary>
    private async Task PrecheckBatchAsync()
    {
        var version = _precheckVersion;
        _batchPrecheckPassed = false;
        HasBatchPrechecked = false;
        BatchPrecheckMessage = "正在批量预检…";
        NotifyCommandState();
        try
        {
            if (!TryReadBatchDwell(out _)) throw new InvalidOperationException("图间间隔必须是 0 到 3600 秒之间的整数。");
            var items = ResolveBatchItems();
            if (items.Count == 0) throw new InvalidOperationException("播放清单中没有可解析的图案，请先添加图案。");
            var setup = BuildSetup();
            var recipe = Recipe();
            var xReciprocation = BuildXReciprocation();
            var failures = new List<string>();
            var executionPoints = 0;
            // 每张图独立选次数（自动模式下按各自基准估时确定），且固定 X 图案在本张图上强制关闭往返；
            // 摘要逐图给出结果，不互相代表。
            var perImageCounts = new List<string>(items.Count);
            foreach (var item in items)
            {
                var preparation = await _preparation.PrepareAndCheckAsync(item.Artwork, setup, recipe, item.ReciprocationFor(xReciprocation), CancellationToken.None);
                if (version != _precheckVersion)
                {
                    BatchPrecheckMessage = "参数或设备状态在批量预检期间发生变化，请重新开始批量演示。";
                    return;
                }
                if (!preparation.Preflight.Passed)
                    failures.Add($"{item.Name}：{preparation.Preflight.Failures.FirstOrDefault() ?? "预检未通过"}");
                else
                {
                    executionPoints += preparation.Prepared.Plan.ExecutionPointCount;
                    perImageCounts.Add($"{item.Name} {DescribeBatchPlanCount(preparation.Prepared.Plan)}");
                }
            }
            HasBatchPrechecked = true;
            if (failures.Count == 0)
            {
                _batchPrecheckPassed = true;
                BatchPrecheckMessage = $"批量预检通过：{items.Count} 张图（{string.Join("、", perImageCounts)}），" +
                    $"共 {executionPoints} 个实际轨迹点（执行前逐张复核）。";
            }
            else
            {
                BatchPrecheckMessage = $"批量预检未通过：{string.Join("；", failures.Take(3))}{(failures.Count > 3 ? $"；另有 {failures.Count - 3} 张未通过" : "")}";
            }
        }
        catch (Exception error)
        {
            if (version != _precheckVersion)
            {
                BatchPrecheckMessage = "参数或设备状态在批量预检期间发生变化，请重新开始批量演示。";
                return;
            }
            HasBatchPrechecked = true;
            BatchPrecheckMessage = $"批量预检未通过：{error.Message}";
        }
        finally
        {
            NotifyCommandState();
        }
    }

    private IReadOnlyList<BatchDemoItem> ResolveBatchItems()
    {
        var items = new List<BatchDemoItem>(_batchPlaylist.Count);
        foreach (var entry in _batchPlaylist)
        {
            if (entry.Kind == "内置图案")
            {
                if (Patterns.FirstOrDefault(pattern => pattern.Id == entry.Id) is { } pattern)
                    items.Add(new BatchDemoItem(pattern.Name, new ArtworkDocument(pattern.Name, pattern.Contours, []), pattern.AllowsXAxisMotion));
                continue;
            }
            if (_savedPatterns.FirstOrDefault(pattern => pattern.Id == entry.Id) is { } saved)
                items.Add(new BatchDemoItem(saved.SourceFileName, SavedPatternArtwork(saved)));
        }
        return items;
    }

    private void OnBatchProgress(BatchDemoProgress progress)
    {
        RunOnUiThread(() =>
        {
            BatchProgressText = progress.Status;
            // 演示到哪张，播放清单就选中哪张，中部图纸显示同步换成对应图案；循环播放时随轮次继续跟随。
            if (progress.CurrentIndex >= 0 && progress.CurrentIndex < _batchPlaylist.Count &&
                progress.CurrentIndex != _batchPlayingIndex)
            {
                _batchPlayingIndex = progress.CurrentIndex;
                SelectedBatchItem = _batchPlaylistCards.ElementAtOrDefault(progress.CurrentIndex);
                var contours = BatchArtworkAt(progress.CurrentIndex);
                if (contours is not null)
                {
                    _batchDrawingContours = contours;
                    _batchDrawingName = progress.CurrentName;
                    UpdatePreview(contours);
                    NotifyArtworkProperties();
                }
            }
            if (progress.CompletedImages <= _reportedBatchImages) return;
            _reportedBatchImages = progress.CompletedImages;
            _ = RecordAsync("BatchImageCompleted",
                $"批量演示已完成第 {progress.CompletedImages}/{progress.TotalImages} 张：{progress.CurrentName}。");
        });
    }

    /// <summary>Resolves a playlist position back to its paper contours, or null when the entry is gone.</summary>
    private IReadOnlyList<IReadOnlyList<PaperPoint>>? BatchArtworkAt(int index)
    {
        if (index < 0 || index >= _batchPlaylist.Count) return null;
        var entry = _batchPlaylist[index];
        if (entry.Kind == "内置图案")
            return Patterns.FirstOrDefault(pattern => pattern.Id == entry.Id)?.Contours;
        return _savedPatterns.FirstOrDefault(pattern => pattern.Id == entry.Id) is { } saved
            ? saved.Contours.Select(ToContour).ToArray()
            : null;
    }

    /// <summary>
    /// Ends the batch's takeover of the shared display: the playlist selection and the center preview return to
    /// the operator's edited artwork, so a stopped batch never leaves the page showing a list image.
    /// </summary>
    private void EndBatchDisplayTakeover()
    {
        _batchPlayingIndex = null;
        _batchDrawingName = null;
        _batchDrawingContours = null;
        UpdatePreview(CurrentArtwork());
        NotifyArtworkProperties();
    }

    /// <summary>
    /// Reports a session that <see cref="AutoConnectRunner"/> established. Raises the same message as a
    /// manual connect and records a distinct audit event so the record shows who initiated it.
    /// </summary>
    internal void CompleteAutoConnect(DeviceIdentity identity)
    {
        RunOnUiThread(() =>
        {
            Message = $"真实控制器已连接：{identity.ControllerModel}，固件 {identity.Firmware}";
            NotifyDeviceProperties();
        });
        _ = RecordAsync("AutoConnected", $"控制器已自动连接：{identity.ControllerModel}，固件 {identity.Firmware}。");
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
        Message = "正在预检…";
        try
        {
            if (IsImporting) throw new InvalidOperationException("CAD 正在导入，请等待导入完成后再开始演示。");
            var artwork = CurrentArtwork();
            if (artwork.Count == 0 || artwork.Any(contour => contour.Count < 2))
                throw new InvalidOperationException("请选择内置图案，或导入至少含两个有效轨迹点的 DXF 文件。");
            var setup = BuildSetup();
            var recipe = Recipe();
            var xReciprocation = BuildXReciprocation();
            var source = PatternSource == "自定义图案" ? _customArtwork! : new ArtworkDocument("内置图案", artwork, []);
            var preparation = await _preparation.PrepareAndCheckAsync(source, setup, recipe, xReciprocation, operation.Token);
            if (version != _precheckVersion) return;
            var prepared = preparation.Prepared;
            var plan = prepared.Plan;
            var result = preparation.Preflight;
            _plan = plan;
            OnPropertyChanged(nameof(MotionPlanText));
            OnPropertyChanged(nameof(ActualTrajectoryPointCount));
            _preparedLayout = prepared.Layout;
            if (PatternSource == "自定义图案")
            {
                _customArtwork = prepared.Artwork;
                OnPropertyChanged(nameof(ImportStatus));
                OnPropertyChanged(nameof(ImportIssues));
            }
            UpdatePreview(plan.ExecutionContours);
            NotifyArtworkProperties();
            Failures = result.Failures;
            CanStart = result.Passed;
            HasPrechecked = true;
            CurrentStep = 3;
            // 预检摘要给出实际计划的 X 范围、最终次数（自动/手动）、有效绘图时长与绘图+开关光等待
            // 时长（不含准备/收尾空移，故不称"总耗时"）以及阻断原因。
            Message = result.Passed ? $"预检通过：{DescribePlanX(plan)}有效绘图预计 {plan.EffectiveDrawingSeconds:F1} 秒（{(plan.EstimatedWithControllerDynamics ? "按控制器轴动态参数" : "按配方加速度")}估计），"
                + $"绘图及开关光等待预计 {plan.EstimatedDuration.TotalSeconds:F1} 秒，自动开始演示"
                : $"预检未通过：{result.Failures.FirstOrDefault() ?? "请检查参数"}";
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

    /// <summary>
    /// 开始（批量）演示前自动结束手动激光会话：预检要求 TTL 确认关闭，演示中的开关光由控制器缓冲
    /// 中的 MOVE_OP 接管，手动输出不能与它并存。返回 false 表示未能确认关闭（协调器已锁定），不启动。
    /// </summary>
    private async Task<bool> StopManualLaserBeforeDemoAsync(string reason)
    {
        if (!_coordinator.IsManualLaserTestActive) return true;
        try
        {
            await _coordinator.StopManualLaserTestAsync(reason, CancellationToken.None);
        }
        catch (Exception error)
        {
            Message = $"{reason}未确认：{error.Message}";
            await RecordAsync("ManualLaserStopFailed", Message);
            NotifyDeviceProperties();
            return false;
        }
        Message = $"{reason}（控制器读回确认）";
        NotifyDeviceProperties();
        return true;
    }

    private async Task StartAsync()
    {
        if (!CanStartDemo) return;
        // 激光开启时也允许点击演示：先以控制器读回确认结束手动激光会话（预检要求 TTL 关闭，
        // 演示的门控由控制器缓冲接管），再进入预检与启动。无法确认关光时不启动。
        if (!await StopManualLaserBeforeDemoAsync("开始演示前自动关闭激光")) return;
        // 预检并入演示按钮：先规划轨迹并核对参数与设备状态，未通过时给出原因且不启动。
        await PrecheckAsync();
        if (!CanStart || _plan is null) return;
        CanStart = false;
        try
        {
            var result = await _coordinator.StartAsync(BuildSetup(), Recipe(), _plan, CancellationToken.None);
            Failures = result.Failures;
            CanStart = false;
            Message = result.Passed ? "演示已开始：控制器正在执行受控轨迹" : $"无法启动：{result.Failures.FirstOrDefault() ?? "状态不满足"}";
            if (result.Passed)
            {
                _stoppedByOperator = false;
                OnPropertyChanged(nameof(ExecutionProgressText));
            }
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
        if (_isStopInProgress) return;
        // 立即进入停止处理中：禁用开始、暂停与批量启动，并让批量演示退出——动态补给、
        // 下一块上传、批量下一张与循环演示随之取消。确认条件由协调器用控制器读回判定。
        IsStopInProgress = true;
        CanStart = false;
        _batchRunner.RequestStop();
        try
        {
            await _coordinator.StopAsync(CancellationToken.None);
            if (_coordinator.State == JobState.Ready && _coordinator.LatestSnapshot is { Connection: ConnectionState.Connected, Laser: OutputState.Off } snapshot)
            {
                // 逐项给出实际读回值：停止成功不是把界面数字改成 0，而是控制器读回的结论。
                var bufferText = !snapshot.Buffer.Verified
                    ? "运动缓冲状态未核验（请在 machine.json 中确认缓冲语义）"
                    : snapshot.Buffer.IsEmpty
                        ? $"缓冲空（占用 {snapshot.Buffer.AcceptedItems} · 剩余容量 {snapshot.Buffer.Capacity - snapshot.Buffer.AcceptedItems}）"
                        : $"缓冲未排空（占用 {snapshot.Buffer.AcceptedItems}）";
                Message = $"已确认停止：三轴静止，激光已关闭，{bufferText}。"
                    + "剩余轨迹已丢弃，当前位置保留、未回待机点；重新启动需重新预检。";
                if (_coordinator.LastStopIssue is { } issue)
                    Message += $"（注意：{issue}）";
                _stoppedByOperator = true;
                OnPropertyChanged(nameof(ExecutionProgressText));
                await RecordAsync("Stopped", Message);
            }
            else
            {
                // 停止未确认：协调器保留最后一次成功读回并禁止自动续传；读不到则显示未知。
                Message = _coordinator.LastExecutionError ?? "软件停止状态未知；未能确认 TTL 关闭和运动缓冲清空。";
                OnPropertyChanged(nameof(ExecutionProgressText));
                await RecordAsync("StopUnconfirmed", Message);
            }
        }
        catch (Exception ex)
        {
            Message = $"软件停止未确认：{ex.Message}";
            OnPropertyChanged(nameof(ExecutionProgressText));
            await RecordAsync("StopFailed", Message);
        }
        finally
        {
            IsStopInProgress = false;
            NotifyDeviceProperties();
        }
    }

    private async Task PauseAsync()
    {
        try
        {
            await _coordinator.PauseAsync(CancellationToken.None);
            Message = _coordinator.State == JobState.Paused
                ? "已暂停：三轴静止，激光已关闭，运动缓冲已清空（控制器读回确认）。恢复前必须重新预检与规划。"
                : "暂停状态未能确认。";
            await RecordAsync(_coordinator.State == JobState.Paused ? "Paused" : "PauseUnconfirmed", Message);
        }
        catch (Exception ex)
        {
            Message = $"暂停未确认：{ex.Message}";
            await RecordAsync("PauseFailed", Message);
        }
        finally { NotifyDeviceProperties(); OnPropertyChanged(nameof(CanPause)); NotifyStopDemoAvailability(); }
    }

    internal void ReportMessage(string message) => Message = message;

    /// <summary>
    /// 到待机位置：目标位姿由当前纸面参数逆解纸面中心得出（与演示计划的首尾空移腿同一坐标约定），
    /// 由协调器按已连接、已回零与软限位安全范围交给控制器执行，行驶速度取配方待机动作速度。手动激光
    /// 开启时同样可执行且保持出光，便于开光观察待机位光斑；无手动会话时仍先关光再动。
    /// </summary>
    private async Task MoveToStandbyAsync()
    {
        try
        {
            var standby = _preparation.ComputeStandbyPose(BuildSetup());
            if (!standby.IsSuccess) throw new InvalidOperationException(standby.Error ?? "无法计算待机位。");
            var pose = standby.Value!;
            var standbySpeed = RequireStandbySpeed();
            await _coordinator.MoveAxesToAsync(new Dictionary<EngineeringAxis, double>
            {
                [EngineeringAxis.X] = pose.X.Value,
                [EngineeringAxis.A] = pose.A.Value,
                [EngineeringAxis.B] = pose.B.Value
            }, "移动到待机位置", CancellationToken.None, standbySpeed);
            Message = $"已下发待机位定位：X {pose.X.Value:F2} mm · A {pose.A.Value:F2}° · B {pose.B.Value:F2}°；待机动作速度 {standbySpeed:F2} mm/s，光斑对准纸面中心，到位状态以控制器读回为准。";
            await RecordAsync("StandbyPositioning", Message);
        }
        catch (Exception error)
        {
            Message = $"到待机位置被拒绝：{error.Message}";
            await RecordAsync("StandbyPositioningRejected", Message);
        }
        finally { NotifyDeviceProperties(); }
    }

    /// <summary>到打包位置：目标来自设备工程师维护的 machine.json 配置，三个分量缺一不可；行驶速度取配方待机动作速度。</summary>
    private async Task MoveToPackingPositionAsync()
    {
        try
        {
            if (_machineOptions is not { PackingPositionX: { } x, PackingPositionA: { } a, PackingPositionB: { } b })
                throw new InvalidOperationException("打包位置未配置：请由设备工程师在工程页“手动动作”中设置并保存。");
            var standbySpeed = RequireStandbySpeed();
            await _coordinator.MoveAxesToAsync(new Dictionary<EngineeringAxis, double>
            {
                [EngineeringAxis.X] = x,
                [EngineeringAxis.A] = a,
                [EngineeringAxis.B] = b
            }, "移动到打包位置", CancellationToken.None, standbySpeed);
            Message = $"已下发打包位定位：X {x:F2} mm · A {a:F2}° · B {b:F2}°；待机动作速度 {standbySpeed:F2} mm/s，到位状态以控制器读回为准。";
            await RecordAsync("PackingPositioning", Message);
        }
        catch (Exception error)
        {
            Message = $"到打包位置被拒绝：{error.Message}";
            await RecordAsync("PackingPositioningRejected", Message);
        }
        finally { NotifyDeviceProperties(); }
    }

    /// <summary>待机动作速度必须可用：无效输入在动作入口就拒绝，而不是到控制器层才失败。</summary>
    private double RequireStandbySpeed()
    {
        var standby = ParseRecipeValue(StandbySpeed);
        if (!double.IsFinite(standby) || standby <= 0)
            throw new InvalidOperationException("待机动作速度无效：请在工程页“工艺配方”中填写大于 0 的待机动作速度（mm/s）。");
        return standby;
    }

    private async Task LaserOnAsync()
    {
        try
        {
            await _coordinator.StartManualLaserTestAsync(CancellationToken.None);
            Message = "激光输出已开启（控制器读回确认）；到待机位置、到打包位置与开始演示仍可执行（开始演示会先自动关光），回零与按住动轴仍需先关光。请用「关闭激光」恢复。";
            await RecordAsync("ManualLaserStarted", Message);
        }
        catch (Exception error)
        {
            Message = $"打开激光被拒绝：{error.Message}";
            await RecordAsync("ManualLaserRejected", Message);
        }
        finally { NotifyDeviceProperties(); }
    }

    private async Task LaserOffAsync()
    {
        try
        {
            await _coordinator.StopManualLaserTestAsync("操作员关闭激光", CancellationToken.None);
            Message = _coordinator.LatestSnapshot?.Laser == OutputState.Off
                ? "已确认激光输出关闭（控制器读回）。"
                : "关光状态未知：未能由控制器读回确认 TTL 已关闭。";
            await RecordAsync("ManualLaserStopped", Message);
        }
        catch (Exception error)
        {
            Message = $"关闭激光未确认：{error.Message}";
            await RecordAsync("ManualLaserStopFailed", Message);
        }
        finally { NotifyDeviceProperties(); }
    }

    private Task RecordAsync(string eventType, string summary) => _recordAsync(eventType, summary);

    private void AdvanceToPaperStep()
    {
        CurrentStep = Math.Max(CurrentStep, 2);
        NotifyArtworkProperties();
        InvalidatePrecheck();
    }

    /// <summary>
    /// Remembers the operator's paper entry and X reciprocation settings so the next start opens on the same
    /// values. Half-typed or rejected values are not stored, leaving the last usable setup as the default.
    /// Only the paper file is written here: the precheck is still what decides whether a setup may be drawn.
    /// </summary>
    private void SavePaperSetup()
    {
        if (_paperSetupStore is null) return;
        var candidate = new PaperSetupConfiguration(PaperSetupConfiguration.CurrentSchemaVersion, _paperDistance, _width, _height,
            _centerX, _verticalOffset, _xReciprocationEnabled, _xMinPosition, _xMaxPosition, _xRoundTrips, _xRoundTripAuto,
            _xRoundTripTargetPeriod);
        if (!PaperSetupConfiguration.TryParse(candidate, out _, out _)) return;
        try
        {
            _paperSetupStore.Save(candidate);
        }
        catch (Exception error)
        {
            Message = $"纸面参数未保存：{error.Message}";
        }
    }

    /// <summary>
    /// Reads the X reciprocation inputs as a planning-input snapshot. When the toggle is off the plan returns
    /// to the fixed-Xc behaviour and EVERY reciprocation input (范围/模式/次数/周期) is dormant: stale or
    /// invalid values are ignored for motion, must not block the precheck, and stay in the boxes untouched.
    /// 自动模式下手动次数是休眠数值；手动模式下目标周期休眠。Throws with the domain message when an active
    /// value is not usable — the precheck surfaces it like any other rejected parameter and nothing is started
    /// or persisted over the last valid save.
    /// </summary>
    private XReciprocationSettings BuildXReciprocation()
    {
        if (!IsXReciprocationEffective) return XReciprocationSettings.FixedX(PrioritizeDrawingSpeed, LocalDynamicSlowdown);
        var minX = Parse(XMinPosition);
        var maxX = Parse(XMaxPosition);
        var roundTrips = 1;
        if (!IsXRoundTripAuto && !int.TryParse(_xRoundTrips, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out roundTrips))
            throw new InvalidOperationException($"每张图往返次数必须是 1–{XReciprocationSettings.MaxRoundTrips} 的整数。");
        var targetPeriod = XRoundTripAutoStrategy.Default.TargetPeriodSeconds;
        if (IsXRoundTripAuto && (!double.TryParse(_xRoundTripTargetPeriod, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out targetPeriod) ||
                targetPeriod < PaperSetupConfiguration.MinTargetPeriodSeconds ||
                targetPeriod > PaperSetupConfiguration.MaxTargetPeriodSeconds))
            throw new InvalidOperationException(
                $"自动往返的目标周期必须是 {PaperSetupConfiguration.MinTargetPeriodSeconds:0.#}–{PaperSetupConfiguration.MaxTargetPeriodSeconds:0.#} 秒之间的数值。");
        var settings = new XReciprocationSettings(XReciprocationEnabled, new(minX), new(maxX), roundTrips,
            CountMode: IsXRoundTripAuto ? XRoundTripCountMode.Auto : XRoundTripCountMode.Manual,
            AutoStrategy: IsXRoundTripAuto ? new XRoundTripAutoStrategy(targetPeriod) : null)
            { PrioritizeDrawingSpeed = PrioritizeDrawingSpeed, LocalDynamicSlowdown = LocalDynamicSlowdown };
        var errors = settings.Validate();
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(" ", errors));
        return settings;
    }

    /// <summary>
    /// 预检摘要中的 X 描述：自动模式给出最终次数与选择原因；手动模式给出设定次数；都附带局部动态降速
    /// 提示；关闭往返时说明 X 固定。绘图自纸面中心 Xc 起止，极值是往返范围，两者都在摘要里说明，
    /// 便于操作员在预检阶段核对本次实际往返形态。时长在预检消息中与有效绘图/绘图及开关光等待一并给出。
    /// </summary>
    private static string DescribePlanX(PlanSnapshot plan)
    {
        if (plan.DrawingSpeedPriority is { } priority) return priority.Reason;
        var slowdown = plan.LocalDynamicSlowdown is { } local ? $"；局部降速：{local.Reason}" : "";
        if (plan.XReciprocation is not { } reciprocation) return $"X 固定为 Xc{slowdown}，";
        var ends = $"（自纸面中心 Xc={reciprocation.CenterX:F2} mm 起止）";
        if (plan.AutoSelection is { } selection)
            return $"本图自动往返 {reciprocation.RoundTrips} 次，X 将在 {reciprocation.MinX:F2}–{reciprocation.MaxX:F2} mm 往返{ends}{slowdown}；{selection.Reason}";
        return $"X 将在 {reciprocation.MinX:F2}–{reciprocation.MaxX:F2} mm 往返 {reciprocation.RoundTrips} 次{ends}{slowdown}，";
    }

    /// <summary>批量预检中单张图的次数描述：列表与摘要按图对应，不互相代表。</summary>
    private static string DescribeBatchPlanCount(PlanSnapshot plan)
    {
        if (plan.DrawingSpeedPriority is { } priority) return priority.Reason;
        var motion = plan.XReciprocation is { } reciprocation
            ? $"{(reciprocation.Mode == XRoundTripCountMode.Auto ? "自动" : "手动")} {reciprocation.RoundTrips} 次"
            : "X 固定";
        return plan.LocalDynamicSlowdown is { } local ? $"{motion}；局部降速：{local.Reason}" : motion;
    }

    private void InvalidatePrecheck()
    {
        InvalidateSinglePrecheck();
        InvalidateBatchPrecheck();
    }

    /// <summary>
    /// Any paper, recipe, pattern or device-state change makes a batch precheck stale. Starting a batch only
    /// consumes the single-job plan, so it calls <see cref="InvalidateSinglePrecheck"/> and leaves a passing
    /// batch precheck in place — a repeated run of the same list must not need re-prechecking.
    /// </summary>
    private void InvalidateBatchPrecheck()
    {
        _batchPrecheckPassed = false;
        if (HasBatchPrechecked)
        {
            HasBatchPrechecked = false;
            BatchPrecheckMessage = "参数或设备状态已更改，开始批量演示时会自动重新预检。";
        }
        else if (_batchPlaylist.Count > 0)
        {
            BatchPrecheckMessage = "开始批量演示时会先自动预检清单中的全部图案。";
        }
        else
        {
            BatchPrecheckMessage = "";
        }
        OnPropertyChanged(nameof(CanPrecheckBatch));
        OnPropertyChanged(nameof(CanStartBatch));
        NotifyCommandState();
    }

    private void InvalidateSinglePrecheck()
    {
        var hadPrecheckResult = HasPrechecked;
        var hadPlan = _plan is not null;
        _precheckVersion++;
        _precheckCancellation?.Cancel();
        _plan = null;
        _preparedLayout = null;
        if (hadPlan) UpdatePreview(CurrentArtwork());
        OnPropertyChanged(nameof(ActualTrajectoryPointCount));
        NotifyArtworkProperties();
        HasPrechecked = false;
        CanStart = false;
        Failures = [];
        if (hadPrecheckResult) Message = "图案或参数已更改，开始演示时会自动重新预检。";
    }

    public RecipeConfiguration CreateRecipeConfiguration()
    {
        CommitCurrentRecipeEdits();
        foreach (var recipe in Recipes)
        {
            var validation = new Recipe(recipe.Version, ParseRecipeValue(recipe.DrawingSpeed), ParseRecipeValue(recipe.SegmentTolerance),
                EffectiveBufferCapacity, ParseRecipeValue(recipe.CornerAcceleration), ParseRecipeValue(recipe.MaxSegmentLength))
            {
                CurveCentripetalAccelerationMmPerSecondSquared = ParseRecipeValue(recipe.CurveCentripetalAcceleration ?? recipe.CornerAcceleration),
                CurveSpeedMmPerSecond = ParseRecipeValue(recipe.CurveSpeed ?? recipe.DrawingSpeed),
                RapidSpeedMmPerSecond = ParseRecipeValue(recipe.RapidSpeed ?? recipe.DrawingSpeed),
                StandbySpeedMmPerSecond = ParseRecipeValue(recipe.StandbySpeed ?? recipe.RapidSpeed ?? recipe.DrawingSpeed),
                RapidApproachDistanceMm = ParseRecipeValue(recipe.RapidApproachDistance ?? "5.00"),
                CornerFidelityMinLineLengthMm = ParseRecipeValue(recipe.CornerFidelityMinLineLength ?? DefaultCornerFidelityMinLineLength),
                // 持久化的曲线保真值可能为 null（旧文件缺字段）：这里按生效值校验，与预检和规划一致。
                PreserveCurves = EffectivePreserveCurves,
                StopAtLineCurveTransition = StopAtLineCurveTransition,
                CornerStopMinAngleDegrees = ParseRecipeValue(recipe.CornerStopMinAngle ?? DefaultCornerStopMinAngle),
                CornerStopMaxAngleDegrees = ParseRecipeValue(recipe.CornerStopMaxAngle ?? DefaultCornerStopMaxAngle),
                CurveJoinStopMinAngleDegrees = ParseRecipeValue(recipe.CurveJoinStopMinAngle ?? DefaultCurveJoinStopMinAngle),
                CurveJoinStopMaxAngleDegrees = ParseRecipeValue(recipe.CurveJoinStopMaxAngle ?? DefaultCurveJoinStopMaxAngle)
            }.Validate();
            if (validation.Count != 0)
                throw new InvalidOperationException($"配方“{recipe.Name}”无效：{string.Join(" ", validation)}");
        }
        return new RecipeConfiguration(1, SelectedRecipeName, Recipes.ToArray(), PrioritizeDrawingSpeed, PreserveCorners,
            LocalDynamicSlowdown)
        {
            // 首次正常保存写入显式布尔值：此后启动的往返不再依赖「缺字段按尖角保真推导」的兼容路径。
            PreserveCurves = EffectivePreserveCurves,
            StopAtLineCurveTransition = StopAtLineCurveTransition
        };
    }

    private void ApplyRecipe(string name)
    {
        CommitCurrentRecipeEdits();
        var recipe = Recipes.FirstOrDefault(candidate => candidate.Name == name) ?? Recipes[0];
        Set(ref _selectedRecipeName, recipe.Name, nameof(SelectedRecipeName));
        DrawingSpeed = recipe.DrawingSpeed;
        SegmentTolerance = recipe.SegmentTolerance;
        MaxSegmentLength = recipe.MaxSegmentLength;
        CornerAcceleration = recipe.CornerAcceleration;
        CurveCentripetalAcceleration = recipe.CurveCentripetalAcceleration ?? recipe.CornerAcceleration;
        CurveSpeed = recipe.CurveSpeed ?? recipe.DrawingSpeed;
        RapidSpeed = recipe.RapidSpeed ?? recipe.DrawingSpeed;
        StandbySpeed = recipe.StandbySpeed ?? recipe.RapidSpeed ?? recipe.DrawingSpeed;
        RapidApproachDistance = recipe.RapidApproachDistance ?? "5.00";
        CornerFidelityMinLineLength = recipe.CornerFidelityMinLineLength ?? DefaultCornerFidelityMinLineLength;
        CornerStopMinAngle = recipe.CornerStopMinAngle ?? DefaultCornerStopMinAngle;
        CornerStopMaxAngle = recipe.CornerStopMaxAngle ?? DefaultCornerStopMaxAngle;
        CurveJoinStopMinAngle = recipe.CurveJoinStopMinAngle ?? DefaultCurveJoinStopMinAngle;
        CurveJoinStopMaxAngle = recipe.CurveJoinStopMaxAngle ?? DefaultCurveJoinStopMaxAngle;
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
            CornerAcceleration = CornerAcceleration,
            CurveCentripetalAcceleration = CurveCentripetalAcceleration,
            CurveSpeed = CurveSpeed,
            RapidSpeed = RapidSpeed,
            StandbySpeed = StandbySpeed,
            RapidApproachDistance = RapidApproachDistance,
            CornerFidelityMinLineLength = CornerFidelityMinLineLength,
            CornerStopMinAngle = CornerStopMinAngle,
            CornerStopMaxAngle = CornerStopMaxAngle,
            CurveJoinStopMinAngle = CurveJoinStopMinAngle,
            CurveJoinStopMaxAngle = CurveJoinStopMaxAngle,
            MaxSegmentLength = MaxSegmentLength
        };
        if (updated == current) return;
        Recipes = Recipes.Select((recipe, candidateIndex) => candidateIndex == index ? updated : recipe).ToArray();
    }

    private IReadOnlyList<IReadOnlyList<PaperPoint>> CurrentArtwork() => PatternSource == "自定义图案"
        ? _customArtwork?.IsUsable == true ? _customArtwork.Contours : []
        : SelectedPattern?.Contours ?? [];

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

    private static string DescribeDimensions(IReadOnlyList<IReadOnlyList<PaperPoint>> contours, int? executionPointCount)
    {
        var points = contours.SelectMany(contour => contour).ToArray();
        var contourVertices = contours.Sum(ContourVertexCount);
        var execution = executionPointCount is { } count ? $" · 实际轨迹点 {count}" : " · 实际轨迹点待预检";
        return $"{points.Max(point => point.U.Value) - points.Min(point => point.U.Value):F2} × {points.Max(point => point.V.Value) - points.Min(point => point.V.Value):F2} mm · 轮廓顶点 {contourVertices}{execution}";
    }

    /// <summary>批量演示中正在播放的图样的尺寸行：只描述图面本身，不带单张演示的预检状态。</summary>
    private static string DescribeContours(IReadOnlyList<IReadOnlyList<PaperPoint>> contours)
    {
        var points = contours.SelectMany(contour => contour).ToArray();
        if (points.Length == 0) return "空图样";
        return $"{points.Max(point => point.U.Value) - points.Min(point => point.U.Value):F2} × {points.Max(point => point.V.Value) - points.Min(point => point.V.Value):F2} mm · 轮廓顶点 {contours.Sum(ContourVertexCount)}";
    }

    private static int ContourVertexCount(IReadOnlyList<PaperPoint> contour) =>
        contour.Count > 1 && contour[0] == contour[^1] ? contour.Count - 1 : contour.Count;

    private static double PathLength(IReadOnlyList<IReadOnlyList<PaperPoint>> contours) => contours.Sum(contour => contour.Skip(1).Zip(contour, (point, previous) =>
    {
        var du = point.U.Value - previous.U.Value;
        var dv = point.V.Value - previous.V.Value;
        return Math.Sqrt(du * du + dv * dv);
    }).Sum());

    /// <summary>预检前的理论时长按去重后的几何估算，与预检后计划的有效绘图口径一致（雪花等重描图样不再按双倍长度估时）。</summary>
    private static double DeduplicatedDrawingLength(IReadOnlyList<IReadOnlyList<PaperPoint>> contours)
    {
        try
        {
            return PathLength(ContourDeduplication.RemoveRepeatedDrawing(contours));
        }
        catch (PlanningException)
        {
            return PathLength(contours);
        }
    }

    /// <summary>
    /// 关光引入的耗时文案：引入时间不计入有效绘图时长，但必须让操作员在本次预计耗时里看得见。
    /// 只说本计划实际包含的动作，不声称已覆盖开场位姿未知的定位耗时。
    /// </summary>
    private static string LeadInText(PlanSnapshot plan) => plan.LeadIn is { StrokeCount: > 0 } leadIn
        ? $" · 关光引入 {FormatDuration(leadIn.Seconds)}（{leadIn.DistanceMm:F2} mm × {leadIn.StrokeCount} 笔 / {leadIn.SegmentCount} 段，不计入有效绘图）"
        : "";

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
        OnPropertyChanged(nameof(CustomPatternSaveBlocker));
    }

    private PaperSetup BuildSetup() => new(new(Parse(PaperDistance)), new(_paperDistanceCorrectionMm), new(Parse(Width)), new(Parse(Height)), new(Parse(CenterX)), new(Parse(VerticalOffset)), KinematicsModelVersion ?? "preview");
    private Recipe Recipe() => CurrentRecipe;
    private static double Parse(string value) => double.TryParse(value, System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? number
            : throw new FormatException("纸面参数必须是有限数值，请使用小数点（例如 12.5），不要使用逗号。");
    private static double ParseRecipeValue(string value) => double.TryParse(value, System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : double.NaN;
    private static string AxisStatus(AxisSnapshot? axis) => axis is null ? "状态未知" : axis.Alarm ? "报警" : axis.SoftLimitActive ? (axis.Homed ? "软限位 · 回零已确认" : "软限位 · 回零未确认") : axis.Moving ? "运动中" : axis.Homed ? "停止 · 回零已确认" : "停止 · 未确认回零";
    private static string AxisTelemetry(AxisSnapshot? axis, string unit) => axis is null
        ? "DPOS / VP_SPEED 未知"
        : $"DPOS {axis.CommandPosition?.ToString("F2") ?? "?"} {unit} · VP_SPEED {axis.PlannedSpeed?.ToString("F2") ?? "?"} {unit}/s";
    private static string AxisInputsText(AxisInputs? inputs) => inputs is null
        ? "输入映射未配置"
        : $"原点 {InputState(inputs.Datum)} · 正限位 {InputState(inputs.ForwardLimit)} · 负限位 {InputState(inputs.ReverseLimit)} · 报警 {InputState(inputs.Alarm)}";
    private static string InputState(bool? value) => value switch { true => "有效", false => "无效", _ => "未映射" };

    internal void RunOnUiThread(Action action)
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
        OnPropertyChanged(nameof(DeviceStatusSummary));
        OnPropertyChanged(nameof(DeviceStatusCompact));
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
        NotifyStopDemoAvailability();
        OnPropertyChanged(nameof(EffectiveBufferCapacity));
        OnPropertyChanged(nameof(CurrentRecipe));
        NotifyCommandState();
    }

    private void NotifyCommandState()
    {
        OnPropertyChanged(nameof(StartBatchBlocker));
        OnPropertyChanged(nameof(CanManualPositioning));
        OnPropertyChanged(nameof(CanManualLaserOn));
        OnPropertyChanged(nameof(CanManualLaserOff));
        OnPropertyChanged(nameof(ManualActionButtonBlocker));
        if (StartCommand is AsyncCommand start) start.NotifyCanExecuteChanged();
        if (PauseCommand is AsyncCommand pause) pause.NotifyCanExecuteChanged();
        if (StopCommand is AsyncCommand stop) stop.NotifyCanExecuteChanged();
        if (SaveCustomPatternCommand is AsyncCommand save) save.NotifyCanExecuteChanged();
        if (DeleteCustomPatternCommand is AsyncCommand delete) delete.NotifyCanExecuteChanged();
        if (StartBatchCommand is AsyncCommand batchStart) batchStart.NotifyCanExecuteChanged();
        if (StopBatchCommand is AsyncCommand batchStop) batchStop.NotifyCanExecuteChanged();
        if (PrecheckBatchCommand is AsyncCommand batchPrecheck) batchPrecheck.NotifyCanExecuteChanged();
        if (MoveToStandbyCommand is AsyncCommand standby) standby.NotifyCanExecuteChanged();
        if (MoveToPackingPositionCommand is AsyncCommand packing) packing.NotifyCanExecuteChanged();
        if (LaserOnCommand is AsyncCommand laserOn) laserOn.NotifyCanExecuteChanged();
        if (LaserOffCommand is AsyncCommand laserOff) laserOff.NotifyCanExecuteChanged();
    }
}
