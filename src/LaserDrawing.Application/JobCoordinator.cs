using LaserDrawing.Device;
using LaserDrawing.Domain;

namespace LaserDrawing.Application;

public enum JobState { Offline, ConnectedUnverified, Ready, Prechecking, Preloading, Running, Stopping, Paused, Unknown, FaultLocked, Completed }

public sealed record PreflightResult(bool Passed, IReadOnlyList<string> Failures)
{
    public static PreflightResult Success { get; } = new(true, []);
}

public enum HoldMotionKind { None, Jog, Positioning }

/// <summary>
/// One hold-to-run session: the axis moves while the operator keeps the button down, towards the endpoint the
/// press asked for — <paramref name="Target"/>, computed from <paramref name="AnchorPosition"/> before the move
/// was dispatched. A press can therefore never exceed <paramref name="MaxDistance"/> no matter how long the button
/// is held: the endpoint belongs to the move, not to whoever watches the readback.
/// </summary>
public sealed record HoldMotionState(
    HoldMotionKind Kind,
    EngineeringAxis Axis,
    int Direction,
    double AnchorPosition,
    double MaxDistance,
    double? Target,
    double? LastPosition,
    string? StopReason)
{
    public const double Tolerance = 0.05;
    public bool SoftLimitClipped { get; init; }

    /// <summary>
    /// How close to the endpoint counts as "there". It can never exceed half the press's step: a step smaller than
    /// the tolerance still has to be travelled, or a 0.01 press would read as "already reached" — and be cancelled
    /// — the moment it started.
    /// </summary>
    public double ArrivalWindow => Math.Min(Tolerance, MaxDistance / 2);

    public static HoldMotionState Idle { get; } = new(HoldMotionKind.None, EngineeringAxis.X, 0, 0, 0, null, null, null);

    public bool IsActive => Kind != HoldMotionKind.None;

    public double Traveled => LastPosition is { } current ? Math.Abs(current - AnchorPosition) : 0;

    public double Remaining => Math.Max(0, MaxDistance - Traveled);

    public bool Reached => Target is { } target && LastPosition is { } current && Math.Abs(target - current) <= ArrivalWindow;

    public string Describe() => Kind switch
    {
        HoldMotionKind.Jog => $"{Axis} 轴 JOG{(Direction > 0 ? "+" : "−")}",
        HoldMotionKind.Positioning => $"{Axis} 轴定位 → {(Target is { } target ? target.ToString("F3") : "?")}",
        _ => "无"
    };
}

/// <summary>How the most recent hold-to-run session ended, for the run records and the operator message.</summary>
public sealed record HoldMotionStop(
    int Sequence,
    EngineeringAxis Axis,
    HoldMotionKind Kind,
    string Reason,
    double Traveled,
    double MaxDistance,
    bool AutoStopped);

public interface IJobClock
{
    DateTimeOffset UtcNow { get; }
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}

public sealed class SystemJobClock : IJobClock
{
    public static SystemJobClock Instance { get; } = new();
    private SystemJobClock() { }
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) => Task.Delay(delay, cancellationToken);
}

public sealed class PreflightService
{
    public PreflightResult Validate(
        DeviceSnapshot snapshot,
        PaperSetup setup,
        Recipe recipe,
        PlanSnapshot? plan,
        int? identifiedControllerBufferCapacity = null,
        SoftLimits? enforcedLimits = null)
    {
        var failures = new List<string>();
        if (snapshot.Connection != ConnectionState.Connected) failures.Add("控制器未连接或状态未知。");
        if (!snapshot.X.Homed || !snapshot.A.Homed || !snapshot.B.Homed) failures.Add("X/A/B 伺服回零未完成。软件重启后若控制器与伺服未断电，可由设备工程师在“伺服回零”页确认已回零。");
        if (snapshot.X.SoftLimitActive || snapshot.A.SoftLimitActive || snapshot.B.SoftLimitActive) failures.Add("存在轴触发软限位，请先排除限位状态。");
        if (snapshot.X.Alarm || snapshot.A.Alarm || snapshot.B.Alarm) failures.Add("存在伺服报警。");
        if (snapshot.X.Moving || snapshot.A.Moving || snapshot.B.Moving) failures.Add("存在轴正在运动。");
        if (!snapshot.Buffer.Verified)
            failures.Add("运动缓冲状态未核验：请在 machine.json 中确认缓冲语义；核验前软件不会假设缓冲为空。");
        else if (!snapshot.Buffer.IsEmpty) failures.Add("运动缓冲不为空。");
        if (snapshot.Laser != OutputState.Off) failures.Add("激光 TTL 未确认关闭。");
        failures.AddRange(setup.Validate());
        failures.AddRange(recipe.Validate());
        var controllerCapacity = EffectiveControllerBufferCapacity(snapshot, identifiedControllerBufferCapacity);
        if (controllerCapacity is < 2 or > 512)
            failures.Add("控制器报告的缓冲容量无效。");
        else if (recipe.EffectiveBufferCapacity > controllerCapacity)
            failures.Add("配方缓冲容量超过实际控制器容量。");

        if (plan is null || plan.Blocks.Count == 0 || plan.Blocks.Any(block =>
                !block.IsValid(recipe.EffectiveBufferCapacity) || !block.IsValid(controllerCapacity)))
            failures.Add("轨迹计划或缓冲块无效。");
        // 等待参数进入计划快照：预检之后激光等待配置发生变化时，旧计划与当前配方不再一致，必须重新预检。
        if (plan is not null && plan.LaserTiming != LaserGateTiming.From(recipe))
            failures.Add($"轨迹计划的激光等待参数与当前配方不一致" +
                $"（计划：开光 {plan.LaserTiming.OnDelayMs} ms / 关光 {plan.LaserTiming.OffDelayMs} ms；" +
                $"当前：开光 {recipe.LaserOnDelayMs} ms / 关光 {recipe.LaserOffDelayMs} ms）。请重新预检后启动。");
        if (plan is not null && plan.PreserveCorners != recipe.PreserveCorners)
            failures.Add("轨迹计划的尖角保真选项与当前配方不一致，请重新预检后启动。");
        // 尖角保真的最小直线长度同样进入计划快照：改大或改小都会改变哪些转角零速，旧计划不能继续用。
        if (plan is not null && Math.Abs(plan.CornerFidelityMinLineLengthMm - recipe.CornerFidelityMinLineLengthMm) > 1e-9)
            failures.Add($"轨迹计划的尖角保真最小直线长度与当前配方不一致" +
                $"（计划：{plan.CornerFidelityMinLineLengthMm:F2} mm；当前：{recipe.CornerFidelityMinLineLengthMm:F2} mm）。请重新预检后启动。");
        // 曲线保真与「直线／曲线切换零速」同样进入计划快照：任一开关变化都会改变曲率限速与零速结点，
        // 旧计划不能继续用。
        if (plan is not null && plan.PreserveCurves != recipe.PreserveCurves)
            failures.Add("轨迹计划的曲线保真选项与当前配方不一致，请重新预检后启动。");
        if (plan is not null && plan.StopAtLineCurveTransition != recipe.StopAtLineCurveTransition)
            failures.Add("轨迹计划的“直线／曲线切换零速”选项与当前配方不一致，请重新预检后启动。");
        // 两类角度范围同属计划输入：任一边界变化都会改变哪些真实连接点零速。
        if (plan is not null && AngleRangeChanged(
                plan.CornerStopMinAngleDegrees, plan.CornerStopMaxAngleDegrees,
                recipe.CornerStopMinAngleDegrees, recipe.CornerStopMaxAngleDegrees))
            failures.Add($"轨迹计划的两直线转角范围与当前配方不一致" +
                $"（计划：{plan.CornerStopMinAngleDegrees:0.###}°～{plan.CornerStopMaxAngleDegrees:0.###}°；" +
                $"当前：{recipe.CornerStopMinAngleDegrees:0.###}°～{recipe.CornerStopMaxAngleDegrees:0.###}°）。请重新预检后启动。");
        if (plan is not null && AngleRangeChanged(
                plan.CurveJoinStopMinAngleDegrees, plan.CurveJoinStopMaxAngleDegrees,
                recipe.CurveJoinStopMinAngleDegrees, recipe.CurveJoinStopMaxAngleDegrees))
            failures.Add($"轨迹计划的两曲线接缝切向转角范围与当前配方不一致" +
                $"（计划：{plan.CurveJoinStopMinAngleDegrees:0.###}°～{plan.CurveJoinStopMaxAngleDegrees:0.###}°；" +
                $"当前：{recipe.CurveJoinStopMinAngleDegrees:0.###}°～{recipe.CurveJoinStopMaxAngleDegrees:0.###}°）。请重新预检后启动。");
        // 绘制点与空移腿（含待机位）都必须落在生效软限位内；限位取自控制器，不是本地默认值。
        if (plan is not null && enforcedLimits is { } limits)
        {
            var outside = plan.Blocks.SelectMany(block => block.Commands)
                .FirstOrDefault(command => !limits.Contains(command.Target));
            if (outside is not null)
                failures.Add($"{(outside.Laser == LaserGate.Off ? "空移" : "绘制")}目标超出软限位：" +
                    $"X={outside.Target.X.Value:F2} mm、A={outside.Target.A.Value:F2}°、B={outside.Target.B.Value:F2}°；" +
                    $"允许范围 X {limits.XMin.Value:F2}~{limits.XMax.Value:F2} mm、" +
                    $"A {limits.AMin.Value:F2}~{limits.AMax.Value:F2}°、B {limits.BMin.Value:F2}~{limits.BMax.Value:F2}°。");
        }
        // 补给密度守卫：流式绘图要求上位机在绘制全程持续补满控制器缓冲。扣除预装与缓冲容量的指令数
        // 除以绘制时长，得出必须持续维持的下发速率；超过预算的图纸会在中途耗尽缓冲并触发
        // 「流式补给耗尽」中止，必须在预检阶段就拦下并提示可调的密度旋钮。
        if (plan is { } feedPlan && feedPlan.EffectiveDrawingSeconds > 0)
        {
            var totalInstructions = feedPlan.Blocks.Sum(block => block.ControllerInstructionCount);
            var sustainedInstructions = Math.Max(0, totalInstructions - recipe.EffectiveBufferCapacity);
            var requiredRate = sustainedInstructions / feedPlan.EffectiveDrawingSeconds;
            if (requiredRate > SustainedFeedInstructionBudgetPerSecond)
                failures.Add($"轨迹补给密度超限：本图需要以上位机持续下发 {requiredRate:F0} 条控制器指令/秒，" +
                    $"超出可保障的 {SustainedFeedInstructionBudgetPerSecond} 条/秒，绘制中途缓冲将耗尽。" +
                    "请增大配方「最大线段长度」、减少 X 往返次数，或关闭「超限处局部降速」后重新预检。");
        }
        return failures.Count == 0 ? PreflightResult.Success : new(false, failures);
    }

    /// <summary>
    /// 角度范围是否发生了变化（作为预检有效性判据）。与 Domain 的角度比较容差同量级：范围进入计划
    /// 快照与哈希，任何边界变化都必须让旧预检失效。
    /// </summary>
    private static bool AngleRangeChanged(double plannedMin, double plannedMax, double currentMin, double currentMax) =>
        Math.Abs(plannedMin - currentMin) > 1e-9 || Math.Abs(plannedMax - currentMax) > 1e-9;

    /// <summary>
    /// 批量上传（一次 DirectCommand 事务携带整段 MOVEABS/参数串）下单次事务只占一次往返：
    /// 128 条指令的块在 2 ms 级往返下约需十余次事务/秒即可喂满，再叠加快照与门控查询的开销，
    /// 2500 条指令/秒的预算留有约一个数量级的余量（现场断流复现图的最高密度约 1130 条/秒）。
    /// </summary>
    public const int SustainedFeedInstructionBudgetPerSecond = 2500;

    private static int EffectiveControllerBufferCapacity(DeviceSnapshot snapshot, int? identifiedControllerBufferCapacity)
    {
        var reportedCapacity = snapshot.Buffer.Capacity;
        if (reportedCapacity <= 0) return reportedCapacity;
        if (identifiedControllerBufferCapacity is <= 0) return identifiedControllerBufferCapacity.Value;
        return identifiedControllerBufferCapacity is { } capacity
            ? Math.Min(capacity, reportedCapacity)
            : reportedCapacity;
    }
}

public sealed class JobCoordinator(IMotionController controller, PreflightService preflight, IJobClock? clock = null, TimeSpan? stopConfirmationTimeout = null, TimeSpan? stopPollInterval = null)
{
    public const double SoftLimitSafetyMargin = 2.0;
    /// <summary>Poll interval while waiting for the controller's own readback to prove the stop.</summary>
    public static readonly TimeSpan DefaultStopPollInterval = TimeSpan.FromMilliseconds(100);
    /// <summary>
    /// How long the stop confirmation may keep polling before the stop is reported unconfirmed. It has to
    /// cover the axes' deceleration (FASTDEC) plus one serial round trip per readback; the defaults are for
    /// the local Ethernet controller and can be tightened per machine after field measurements.
    /// </summary>
    public static readonly TimeSpan DefaultStopConfirmationTimeout = TimeSpan.FromSeconds(5);
    /// <summary>Remaining buffered vector distance at or below this counts as drained.</summary>
    public const double RemainingVectorDistanceTolerance = 0.05;
    /// <summary>Consecutive readbacks that must agree before a stop counts as confirmed.</summary>
    public const int StopConfirmationsRequired = 2;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly IJobClock _clock = clock ?? SystemJobClock.Instance;
    private readonly TimeSpan _stopConfirmationTimeout = stopConfirmationTimeout ?? DefaultStopConfirmationTimeout;
    private readonly TimeSpan _stopPollInterval = stopPollInterval ?? DefaultStopPollInterval;
    private BufferBlock? _pendingBlock;
    private PlanSnapshot? _executionPlan;
    private int _activeBlockPosition = -1;
    private bool _connectionUncertain;
    private bool _abortPending;
    private bool _batchDemoActive;
    private int _holdStopSequence;
    private string? _autoStopReason;
    private long _connectionSequence;
    public JobState State { get; private set; } = JobState.Offline;
    public DeviceIdentity? Identity { get; private set; }
    public DeviceSnapshot? LatestSnapshot { get; private set; }
    public int TotalBlockCount { get; private set; }
    public int CompletedBlockCount { get; private set; }
    public string? LastExecutionError { get; private set; }
    public int SubmittedBlockCount => HasActiveExecution ? _activeBlockPosition + 1 : CompletedBlockCount;
    public bool IsManualLaserTestActive { get; private set; }
    public long ConnectionSequence => Interlocked.Read(ref _connectionSequence);

    /// <summary>
    /// Axis limits in force for planning, jogging and positioning: the controller's own FS_LIMIT / RS_LIMIT when
    /// it reports them (read on connect and before every precheck and hold action), otherwise the configured
    /// values, otherwise the approved defaults. The fallbacks never widen a limit — they only cover an offline
    /// controller.
    /// </summary>
    public SoftLimits AxisSoftLimits => new(
        new(ReverseLimitOf(EngineeringAxis.X, SoftLimits.Default.XMin.Value) + SoftLimitSafetyMargin), new(ForwardLimitOf(EngineeringAxis.X, SoftLimits.Default.XMax.Value) - SoftLimitSafetyMargin),
        new(ReverseLimitOf(EngineeringAxis.A, SoftLimits.Default.AMin.Value) + SoftLimitSafetyMargin), new(ForwardLimitOf(EngineeringAxis.A, SoftLimits.Default.AMax.Value) - SoftLimitSafetyMargin),
        new(ReverseLimitOf(EngineeringAxis.B, SoftLimits.Default.BMin.Value) + SoftLimitSafetyMargin), new(ForwardLimitOf(EngineeringAxis.B, SoftLimits.Default.BMax.Value) - SoftLimitSafetyMargin));

    /// <summary>True when the axis limits in force came from the controller rather than from configuration.</summary>
    public bool AxisSoftLimitsFromController =>
        controller.TryGetAxisMotionLimits(EngineeringAxis.X)?.SoftLimitsFromController == true &&
        controller.TryGetAxisMotionLimits(EngineeringAxis.A)?.SoftLimitsFromController == true &&
        controller.TryGetAxisMotionLimits(EngineeringAxis.B)?.SoftLimitsFromController == true;

    /// <summary>
    /// 读取规划与估时共用的三轴动态参数；X 不可用时返回 null。
    /// A/B 缺失时保留为零，由规划器在启用任一动态处理选项时检查完整性。
    /// </summary>
    public AxisDynamicLimits? TryGetAxisDynamicLimits()
    {
        var x = controller.TryGetDynamicProfile(EngineeringAxis.X);
        var a = controller.TryGetDynamicProfile(EngineeringAxis.A);
        var b = controller.TryGetDynamicProfile(EngineeringAxis.B);
        if (x is null) return null;
        var limits = new AxisDynamicLimits(x.Speed, x.Accel, a?.Speed ?? 0, a?.Accel ?? 0, b?.Speed ?? 0, b?.Accel ?? 0,
            x.SrampMilliseconds);
        return limits.IsXUsable ? limits : null;
    }

    private double ForwardLimitOf(EngineeringAxis axis, double fallback) =>
        controller.TryGetAxisMotionLimits(axis)?.ForwardSoftLimit ?? fallback;

    private double ReverseLimitOf(EngineeringAxis axis, double fallback) =>
        controller.TryGetAxisMotionLimits(axis)?.ReverseSoftLimit ?? fallback;

    private (double Reverse, double Forward) SafeAxisRange(EngineeringAxis axis)
    {
        var limits = AxisSoftLimits;
        return axis switch
        {
            EngineeringAxis.X => (limits.XMin.Value, limits.XMax.Value),
            EngineeringAxis.A => (limits.AMin.Value, limits.AMax.Value),
            EngineeringAxis.B => (limits.BMin.Value, limits.BMax.Value),
            _ => throw new ArgumentOutOfRangeException(nameof(axis))
        };
    }

    private async Task RefreshAxisLimitsBestEffortAsync(CancellationToken cancellationToken)
    {
        try { await controller.RefreshSoftLimitsAsync(cancellationToken); }
        catch { /* best effort: the limits already in force stay in force, nothing is widened */ }
    }
    public string? LastManualLaserTestStopReason { get; private set; }

    /// <summary>
    /// True while a batch demo owns the device. Engineering actions and manual laser output stay rejected
    /// between images as well: the gap has no active plan, but it is not an idle machine — the next image
    /// starts on its own, so nobody may jog an axis or fire the laser in that window.
    /// </summary>
    public bool IsBatchDemoActive => _batchDemoActive;

    internal void EnterBatchDemo() => _batchDemoActive = true;

    internal void ExitBatchDemo() => _batchDemoActive = false;
    public event EventHandler<JobState>? StateChanged;

    /// <summary>
    /// The active hold-to-run session, or <see cref="HoldMotionState.Idle"/>. While it is active the axis is
    /// moving under the operator's finger: other engineering actions are rejected, and the periodic readback
    /// stops the axis as soon as the press has used up its travel budget.
    /// </summary>
    public HoldMotionState HoldMotion { get; private set; } = HoldMotionState.Idle;

    /// <summary>
    /// Read-only view of the configured travel limit, for display. Null means the controller cannot report it,
    /// and hold-to-run motion is then refused rather than run unbounded.
    /// </summary>
    public AxisMotionLimits? TryGetMotionLimits(EngineeringAxis axis) => controller.TryGetAxisMotionLimits(axis);

    /// <summary>轴动态参数（速度/加速度）的只读视图，供界面显示值来源；规划核验共用同一来源。</summary>
    public AxisDynamicProfile? TryGetDynamicProfile(EngineeringAxis axis) => controller.TryGetDynamicProfile(axis);

    /// <summary>The most recent hold-to-run outcome, so the UI can report why it ended (no event payload bookkeeping).</summary>
    public HoldMotionStop? LastHoldStop { get; private set; }

    /// <summary>Raised when a hold-to-run session starts, advances or ends; the UI re-reads <see cref="HoldMotion"/>.</summary>
    public event EventHandler? HoldMotionChanged;

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        var connectStarted = false;
        try
        {
            if (HasActiveExecution || IsManualLaserTestActive || State is JobState.Prechecking or JobState.Preloading or JobState.Running or JobState.Stopping)
                throw new InvalidOperationException("作业运行或切换状态中，拒绝重新连接控制器。");

            connectStarted = true;
            Identity = await controller.ConnectAsync(cancellationToken);
            Transition(JobState.ConnectedUnverified);
            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            if (snapshot.Connection == ConnectionState.Connected)
            {
                _connectionUncertain = false;
                Interlocked.Increment(ref _connectionSequence);
                Transition(JobState.Ready);
            }
            else
                MarkConnectionUncertain();
        }
        catch
        {
            if (connectStarted)
            {
                ClearExecutionPlan();
                LatestSnapshot = null;
                MarkConnectionUncertain();
            }
            throw;
        }
        finally { _gate.Release(); }
    }

    public async Task<PreflightResult> StartAsync(PaperSetup setup, Recipe recipe, PlanSnapshot plan, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (HasActiveExecution || IsManualLaserTestActive || State is JobState.Prechecking or JobState.Preloading or JobState.Running or JobState.Stopping)
                return new(false, ["已有作业正在运行或切换状态，拒绝重复启动。"]);
            if (_connectionUncertain)
                return new(false, ["控制器状态不确定；请显式重新连接并完成预检后再启动。"]);
            if (HoldMotion.IsActive)
                return new(false, [$"按住动作未结束（{HoldMotion.Describe()}），拒绝启动。请先松开按钮或按“停止该轴”。"]);

            try { controller.ValidateMotionConfiguration(); }
            catch (InvalidOperationException error) { return new(false, [error.Message]); }
            LastExecutionError = null;
            Transition(JobState.Prechecking);
            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            if (!TryCopyExecutionPlan(plan, out var executionPlan, out var planFailure))
            {
                ClearExecutionPlan();
                Transition(JobState.FaultLocked);
                return new(false, [planFailure]);
            }
            var result = preflight.Validate(snapshot, setup, recipe, executionPlan, Identity?.BufferCapacity, AxisSoftLimits);
            if (!result.Passed)
            {
                ClearExecutionPlan();
                Transition(JobState.FaultLocked);
                return result;
            }
            _executionPlan = executionPlan;
            TotalBlockCount = executionPlan.Blocks.Count;
            CompletedBlockCount = 0;
            _activeBlockPosition = 0;
            var block = executionPlan.Blocks[_activeBlockPosition];
            Transition(JobState.Preloading);
            _pendingBlock = block;
            var accepted = await controller.PreloadAsync(block, cancellationToken);
            if (accepted.BlockIndex != block.Index || accepted.AcceptedItems != block.Commands.Count)
            {
                await controller.RequestImmediateLaserOffAsync(cancellationToken);
                await controller.CancelAndClearAsync(cancellationToken);
                ClearExecutionPlan();
                Transition(JobState.FaultLocked);
                return new(false, ["控制器未完整接受缓冲块。"]);
            }
            if (controller is IStreamingMotionController streaming)
            {
                while (_activeBlockPosition + 1 < executionPlan.Blocks.Count)
                {
                    var next = executionPlan.Blocks[_activeBlockPosition + 1];
                    var appended = await streaming.TryAppendAsync(next, cancellationToken);
                    if (appended is null) break;
                    if (appended.BlockIndex != next.Index || appended.AcceptedItems != next.Commands.Count)
                        throw new InvalidOperationException("预填缓冲确认与发送块不一致。");
                    _activeBlockPosition++;
                }
            }
            await controller.StartPreloadedAsync(block.Index, cancellationToken);
            Transition(JobState.Running);
            return PreflightResult.Success;
        }
        catch (Exception error)
        {
            LastExecutionError = $"启动未确认：{error.Message}。已请求关激光并清空缓冲。";
            if (HasActiveExecution)
            {
                try
                {
                    await controller.RequestImmediateLaserOffAsync(CancellationToken.None);
                    await controller.CancelAndClearAsync(CancellationToken.None);
                }
                catch
                {
                    // The primary start failure is preserved; state remains Unknown when cleanup cannot be confirmed.
                }
            }
            ClearExecutionPlan();
            MarkConnectionUncertain();
            throw;
        }
        finally { _gate.Release(); }
    }

    public async Task<PreflightResult> CheckAsync(PaperSetup setup, Recipe recipe, PlanSnapshot plan, CancellationToken cancellationToken)
    {
        try { controller.ValidateMotionConfiguration(); }
        catch (InvalidOperationException error) { return new(false, [error.Message]); }
        var snapshot = await RefreshAsync(cancellationToken);
        if (_connectionUncertain)
            return new(false, ["控制器状态不确定；请显式重新连接后再执行预检。"]);
        return preflight.Validate(snapshot, setup, recipe, plan, Identity?.BufferCapacity, AxisSoftLimits);
    }

    /// <summary>Reads an authoritative device snapshot without issuing a motion or output command.</summary>
    public async Task<DeviceSnapshot> RefreshAsync(CancellationToken cancellationToken)
    {
        // Keep the read-only engineering page and preflight on the same controller values.
        // A failed read preserves the last safe values instead of widening the travel range.
        await RefreshAxisLimitsBestEffortAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            EvaluateHoldMotion(snapshot);
            await ApplyHoldMotionAutoStopAsync(cancellationToken);
            var stateBeforeRefresh = State;
            if (IsManualLaserTestActive && !IsManualLaserTestHealthy(snapshot))
            {
                await StopManualLaserTestCoreAsync("设备状态变化");
                return LatestSnapshot ?? snapshot;
            }
            if (snapshot.Connection != ConnectionState.Connected)
            {
                _abortPending = HasActiveExecution;
                MarkConnectionUncertain();
            }
            else if (State == JobState.Running)
            {
                if (HasAbortCondition(snapshot))
                {
                    _abortPending = true;
                    Transition(JobState.FaultLocked);
                }
                else if (CanAdvanceFrom(snapshot) && IsLastActiveBlock)
                {
                    CompletedBlockCount = TotalBlockCount;
                    ClearExecutionPlan();
                    Transition(JobState.Completed);
                }
            }
            else if (State == JobState.ConnectedUnverified || (State == JobState.Unknown && !_connectionUncertain))
                Transition(JobState.Ready);
            if (State == stateBeforeRefresh)
                StateChanged?.Invoke(this, State);
            return snapshot;
        }
        catch
        {
            _abortPending = HasActiveExecution;
            LatestSnapshot = null;
            MarkConnectionUncertain();
            throw;
        }
        finally { _gate.Release(); }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (HoldMotion.IsActive)
            {
                await controller.StopAxisAsync(HoldMotion.Axis, cancellationToken);
                FinishHoldMotion("软件停止结束按住动作", autoStopped: true);
            }
            if (!IsManualLaserTestActive && State is JobState.Offline or JobState.Completed) return;
            if (IsManualLaserTestActive)
                await StopManualLaserTestCoreAsync("软件停止");
            Transition(JobState.Stopping);
            await RunControlledStopAsync(reachFinalState: () =>
            {
                _connectionUncertain = false;
                Transition(JobState.Ready);
            }, cancellationToken);
        }
        catch { LatestSnapshot = null; MarkConnectionUncertain(); throw; }
        finally { _gate.Release(); }
    }

    public async Task PauseAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (State != JobState.Running)
                throw new InvalidOperationException("仅运行中的作业可以暂停。" );
            if (HoldMotion.IsActive)
            {
                await controller.StopAxisAsync(HoldMotion.Axis, cancellationToken);
                FinishHoldMotion("暂停结束按住动作", autoStopped: true);
            }
            Transition(JobState.Stopping);
            await RunControlledStopAsync(reachFinalState: () =>
            {
                _connectionUncertain = false;
                Transition(JobState.Paused);
            }, cancellationToken);
        }
        catch { LatestSnapshot = null; MarkConnectionUncertain(); throw; }
        finally { _gate.Release(); }
    }

    /// <summary>Best-effort stop-command failures that the readback nonetheless confirmed; null when none.</summary>
    public string? LastStopIssue { get; private set; }

    /// <summary>
    /// The controlled stop, run under the job gate after <see cref="JobState.Stopping"/>: the execution plan
    /// and every queued supply are dropped first so no late append can reach the buffer, the laser is turned
    /// off, current and buffered motion are cancelled per axis (best effort — one failing axis never skips
    /// the others), the laser is turned off again so a buffered laser-on cannot outlive the first off, and
    /// only then does a bounded poll wait for the controller's own readback to prove the stop on two
    /// consecutive reads. The stop interface returning is never the finish condition.
    /// </summary>
    private async Task RunControlledStopAsync(Action reachFinalState, CancellationToken cancellationToken)
    {
        ClearExecutionPlan();
        LastStopIssue = null;
        var issues = new List<string>();
        await TryStopStepAsync(issues, "关闭激光", () => controller.RequestImmediateLaserOffAsync(cancellationToken));
        await TryStopStepAsync(issues, "取消运动并清空缓冲", () => controller.CancelAndClearAsync(cancellationToken));
        await TryStopStepAsync(issues, "再次关闭激光", () => controller.RequestImmediateLaserOffAsync(cancellationToken));

        bool confirmed;
        DeviceSnapshot lastRead;
        try
        {
            (confirmed, lastRead) = await WaitForStopConfirmationAsync(cancellationToken);
        }
        catch
        {
            // Communication failed during the readback: nothing trustworthy remains to display.
            LatestSnapshot = null;
            MarkConnectionUncertain();
            throw;
        }

        if (confirmed)
        {
            if (issues.Count > 0)
                LastStopIssue = $"{string.Join("；", issues)}；停止条件已由控制器读回确认，请检查设备。";
            reachFinalState();
            return;
        }

        // Unconfirmed: keep the last successful readback visible (the UI shows the actual values, and an
        // unreadable buffer is never forced to "0" nor a laser claimed off), refuse every automatic
        // follow-up, and require an explicit reconnect before anything may start again.
        LastExecutionError = DescribeUnconfirmedStop(lastRead, issues);
        _connectionUncertain = true;
        Transition(JobState.Unknown);
    }

    private static async Task TryStopStepAsync(List<string> issues, string step, Func<Task> action)
    {
        try { await action(); }
        catch (Exception error) { issues.Add($"{step}未确认（{error.Message}）"); }
    }

    /// <summary>
    /// Polls the controller until the stop conditions hold on <see cref="StopConfirmationsRequired"/>
    /// consecutive readbacks or the timeout expires. Every read is stored in <see cref="LatestSnapshot"/>
    /// so the UI always shows the most recent actual values.
    /// </summary>
    private async Task<(bool Confirmed, DeviceSnapshot LastRead)> WaitForStopConfirmationAsync(CancellationToken cancellationToken)
    {
        var consecutive = 0;
        var deadline = _clock.UtcNow + _stopConfirmationTimeout;
        while (true)
        {
            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            consecutive = IsConfirmedStopped(snapshot) ? consecutive + 1 : 0;
            if (consecutive >= StopConfirmationsRequired)
                return (true, snapshot);
            if (_clock.UtcNow + _stopPollInterval >= deadline)
                return (false, snapshot);
            await _clock.DelayAsync(_stopPollInterval, cancellationToken);
        }
    }

    /// <summary>
    /// Whether one readback proves the stop: connected, all three axes idle, TTL read back off, and the queue
    /// provably drained — <see cref="BufferSnapshot.IsEmpty"/> already means zero buffered moves, remaining
    /// vector distance inside the tolerance and occupancy within the controller's post-drain slot reservation,
    /// and the checks below re-verify the reported values. A queue whose semantics were never verified cannot
    /// prove emptiness; the motion gates already treat it as non-empty, so an unverified buffer is not reported
    /// as a failed stop, and the UI says "未核验" instead of claiming a zero it cannot read.
    /// </summary>
    private bool IsConfirmedStopped(DeviceSnapshot snapshot)
    {
        if (snapshot.Connection != ConnectionState.Connected) return false;
        if (snapshot.X.Moving || snapshot.A.Moving || snapshot.B.Moving) return false;
        if (snapshot.Laser != OutputState.Off) return false;
        var buffer = snapshot.Buffer;
        if (!buffer.Verified) return true;
        if (buffer.Capacity != Identity?.BufferCapacity) return false;
        if (!buffer.IsEmpty) return false;
        if (buffer.MovesBuffered is { } moves && moves != 0) return false;
        if (buffer.RemainingVectorDistance is { } distance && Math.Abs(distance) > RemainingVectorDistanceTolerance) return false;
        return true;
    }

    private static string DescribeUnconfirmedStop(DeviceSnapshot snapshot, List<string> issues)
    {
        var axes = $"X {(snapshot.X.Moving ? "运动中" : "静止")} / A {(snapshot.A.Moving ? "运动中" : "静止")} / B {(snapshot.B.Moving ? "运动中" : "静止")}";
        var laser = snapshot.Laser switch
        {
            OutputState.Off => "已关闭",
            OutputState.On => "仍开启",
            _ => "未知"
        };
        var buffer = !snapshot.Buffer.Verified
            ? "缓冲语义未核验"
            : $"缓冲占用 {snapshot.Buffer.AcceptedItems} / 剩余容量 {snapshot.Buffer.Capacity - snapshot.Buffer.AcceptedItems}"
              + (snapshot.Buffer.MovesBuffered is { } moves ? $" / 缓冲运动 {moves}" : "")
              + (snapshot.Buffer.RemainingVectorDistance is { } vector ? $" / 剩余矢量 {vector:F2}" : "");
        return "停止未确认：等待超时后控制器读回仍未全部满足停止条件。"
            + $"最后读回：{axes}；激光{laser}；{buffer}。"
            + (issues.Count > 0 ? $"停止指令错误：{string.Join("；", issues)}。" : "")
            + "已禁止自动续传与自动重启，请确认设备后重新连接。";
    }

    /// <summary>
    /// Turns on the manual laser output and confirms the controller readback.
    /// </summary>
    public async Task StartManualLaserTestAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (IsManualLaserTestActive)
                throw new InvalidOperationException("激光输出已开启。");
            if (_connectionUncertain || State is JobState.Offline or JobState.Unknown or JobState.FaultLocked)
                throw new InvalidOperationException("控制器状态不确定或未连接，无法打开激光输出。请先重新连接。");
            RejectEngineeringMotionDuringExecution();
            RejectWhileHoldMotionActive("打开手动激光输出");

            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            if (snapshot.Connection != ConnectionState.Connected)
                throw new InvalidOperationException("真实控制器未连接，无法打开激光输出。");

            try
            {
                await controller.RequestManualLaserOnAsync(cancellationToken);
                snapshot = await controller.ReadSnapshotAsync(cancellationToken);
                LatestSnapshot = snapshot;
                if (snapshot.Connection != ConnectionState.Connected || snapshot.Laser != OutputState.On)
                    throw new InvalidOperationException("TTL 激光输出未能由真实读回确认开启。");
            }
            catch
            {
                var offSnapshot = await ForceManualLaserOffAndReadbackAsync();
                if (!IsConfirmedLaserOff(offSnapshot))
                    MarkManualLaserFault(offSnapshot);
                throw;
            }

            IsManualLaserTestActive = true;
            LastManualLaserTestStopReason = null;
            StateChanged?.Invoke(this, State);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Idempotently de-energizes the manual laser output and requires a fresh OFF readback before the
    /// session is considered complete. A failed or contradictory readback locks the coordinator.
    /// </summary>
    public async Task StopManualLaserTestAsync(string reason, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(reason)) reason = "请求关闭激光输出";
        await _gate.WaitAsync(cancellationToken);
        try { await StopManualLaserTestCoreAsync(reason); }
        finally { _gate.Release(); }
    }

    public async Task StartHomingAsync(EngineeringAxis axis, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RejectEngineeringMotionDuringExecution();
            RejectWhileHoldMotionActive("回零");
            await controller.StartHomingAsync(axis, cancellationToken);
            LatestSnapshot = await controller.ReadSnapshotAsync(cancellationToken);
        }
        finally { _gate.Release(); }
    }

    public async Task ConfirmHomingAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RejectEngineeringMotionDuringExecution();
            RejectWhileHoldMotionActive("确认回零");
            await controller.ConfirmHomingAsync(cancellationToken);
            LatestSnapshot = await controller.ReadSnapshotAsync(cancellationToken);
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> TryAutoEnableAxesAsync(long expectedConnectionSequence, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (expectedConnectionSequence <= 0 || expectedConnectionSequence != ConnectionSequence || _connectionUncertain)
                return false;
            if (HasActiveExecution || IsManualLaserTestActive || HoldMotion.IsActive ||
                State is JobState.Offline or JobState.ConnectedUnverified or JobState.Unknown or JobState.FaultLocked or JobState.Prechecking or JobState.Preloading or JobState.Running or JobState.Stopping)
                return false;

            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            if (snapshot.Connection != ConnectionState.Connected ||
                snapshot.X.Alarm || snapshot.A.Alarm || snapshot.B.Alarm ||
                snapshot.X.Moving || snapshot.A.Moving || snapshot.B.Moving)
                return false;
            if (controller is not IAxisEnableController enabler)
                throw new NotSupportedException("当前控制器不支持轴自动使能。");

            try
            {
                await enabler.EnableAxesAsync(cancellationToken);
            }
            catch (AxisEnableDeferredException)
            {
                return false;
            }
            LatestSnapshot = await controller.ReadSnapshotAsync(cancellationToken);
            StateChanged?.Invoke(this, State);
            return true;
        }
        finally { _gate.Release(); }
    }

    public async Task ApplyHomingOffsetsAsync(IReadOnlyDictionary<EngineeringAxis, float> offsets, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (controller is not IHomingOffsetConfigurationApplier applier)
                throw new NotSupportedException("当前控制器不支持在运行期间更新总线回零偏移；保存后请重启软件。");
            await applier.ApplyHomingOffsetsAsync(offsets, cancellationToken);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Applies an edited per-axis JOG direction mapping. The mapping only decides which way the relative jog of
    /// one press travels, so it needs no controller state beyond an idle axis; the caller rejects the change while
    /// a hold session is active, because flipping the direction under a pressed button would be ambiguous.
    /// </summary>
    public async Task ApplyJogDirectionsAsync(IReadOnlyDictionary<EngineeringAxis, bool> inverted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(inverted);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RejectWhileHoldMotionActive("更新点动方向");
            if (controller is not IJogDirectionConfigurationApplier applier)
                throw new NotSupportedException("当前控制器不支持在运行期间更新点动方向；保存后请重启软件。");
            await applier.ApplyJogDirectionsAsync(inverted, cancellationToken);
        }
        finally { _gate.Release(); }
    }

    public async Task ApplyAxisProfileAsync(EngineeringAxis axis, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RejectEngineeringMotionDuringExecution();
            RejectWhileHoldMotionActive("应用轴参数");
            await controller.ApplyAxisProfileAsync(axis, cancellationToken);
            LatestSnapshot = await controller.ReadSnapshotAsync(cancellationToken);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Applies a TTL output/polarity change and the laser on/off delays without restarting the application.
    /// The change is rejected while an execution or manual laser test is active, and the adapter verifies the
    /// new mapping OFF. The delays only update the running planning inputs: the next precheck plans with them.
    /// </summary>
    public async Task ApplyLaserConfigurationAsync(int output, bool activeHigh, int laserOnDelayMs, int laserOffDelayMs, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RejectEngineeringMotionDuringExecution();
            RejectWhileHoldMotionActive("在线更新 TTL 配置");
            if (LatestSnapshot is { } snapshot)
            {
                if (snapshot.X.Moving || snapshot.A.Moving || snapshot.B.Moving)
                    throw new InvalidOperationException("三轴仍在运动，拒绝在线更新 TTL 配置。");
                if (!snapshot.Buffer.IsEmpty)
                    throw new InvalidOperationException("控制器仍有运动缓存，拒绝在线更新 TTL 配置。");
                if (snapshot.Laser == OutputState.On)
                    throw new InvalidOperationException("TTL 激光输出仍为开启状态，请先关闭激光并重新读取真实状态。");
            }

            await controller.ApplyLaserConfigurationAsync(output, activeHigh, laserOnDelayMs, laserOffDelayMs, cancellationToken);
            if (LatestSnapshot is not null)
                LatestSnapshot = await controller.ReadSnapshotAsync(cancellationToken);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Applies an edited machine configuration without restarting the application.  The fresh controller
    /// readback is the safety authority: no active work, motion, queued commands, or laser output is allowed.
    /// </summary>
    public async Task<MachineConfigurationApplyResult> ApplyMachineConfigurationAsync(string configurationJson, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RejectEngineeringMotionDuringExecution();
            RejectWhileHoldMotionActive("在线应用机器参数");
            if (controller is not IMachineConfigurationApplier applier)
                throw new InvalidOperationException("当前控制器不支持在线应用机器参数。");

            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            EnsureMachineConfigurationIdle(snapshot);
            var result = await applier.ApplyMachineConfigurationAsync(configurationJson, cancellationToken);
            LatestSnapshot = await controller.ReadSnapshotAsync(cancellationToken);
            return result;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Updates the local endpoint used by future connection attempts; it never writes hardware.</summary>
    public async Task UpdateControllerEndpointAsync(string controllerIp, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (controller is not IControllerEndpointConfigurationApplier applier)
                throw new NotSupportedException("当前控制器不支持在运行时更新连接地址。");
            await applier.UpdateControllerEndpointAsync(controllerIp, cancellationToken);
        }
        finally { _gate.Release(); }
    }

    public async Task StopAxisAsync(EngineeringAxis axis, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RejectEngineeringMotionDuringExecution();
            await controller.StopAxisAsync(axis, cancellationToken);
            LatestSnapshot = await controller.ReadSnapshotAsync(cancellationToken);
            if (HoldMotion.IsActive && HoldMotion.Axis == axis)
                FinishHoldMotion("已按“停止该轴”结束", autoStopped: false);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Starts a hold-to-run jog as a bounded relative move: the axis is sent to the anchor offset by the press
    /// budget, so the budget is enforced by the move itself and not by the readback noticing in time. Releasing
    /// early still stops the axis short of the offset. A configuration that maps this axis's JOG+ to the
    /// decreasing coordinate direction only flips the sign of the offset, so the endpoint the session watches for
    /// is the endpoint the controller was actually given.
    /// </summary>
    public async Task BeginJogHoldAsync(EngineeringAxis axis, int direction, double maxStep, CancellationToken cancellationToken)
    {
        if (direction is not -1 and not 1) throw new ArgumentOutOfRangeException(nameof(direction), "点动方向必须为 -1 或 1。");
        var budget = RequireHoldBudget(axis, maxStep);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RejectEngineeringMotionDuringExecution();
            await RefreshAxisLimitsBestEffortAsync(cancellationToken);
            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            EnsureHoldStartAllowed(snapshot, axis);
            var anchor = PositionOf(snapshot, axis);
            if (!double.IsFinite(anchor))
                throw new InvalidOperationException($"{axis} 轴坐标无效，拒绝点动。");
            var inverted = controller.TryGetAxisMotionLimits(axis)?.JogDirectionInverted ?? false;
            var offset = (inverted ? -direction : direction) * budget;
            if (AxisHomed(snapshot, axis))
            {
                var (reverse, forward) = SafeAxisRange(axis);
                if (reverse >= forward)
                    throw new InvalidOperationException($"{axis} 轴软限位扣除安全裕量后没有可运动范围，拒绝点动。");
                if ((anchor >= forward && offset > 0) || (anchor <= reverse && offset < 0))
                    throw new InvalidOperationException($"{axis} 轴已到软限位安全边界，拒绝继续向限位方向点动。");
                var target = anchor + offset;
                if (anchor >= reverse && anchor <= forward)
                    target = Math.Clamp(target, reverse, forward);
                else if (anchor > forward)
                    target = Math.Max(target, reverse);
                else
                    target = Math.Min(target, forward);
                offset = target - anchor;
                if (Math.Abs(offset) <= 1e-9)
                    throw new InvalidOperationException($"{axis} 轴距软限位安全边界不足，拒绝点动。");
            }
            await controller.StartJogAsync(axis, offset, cancellationToken);
            LatestSnapshot = await controller.ReadSnapshotAsync(cancellationToken);
            SetHoldMotion(new HoldMotionState(HoldMotionKind.Jog, axis, direction, anchor, Math.Abs(offset), anchor + offset, anchor, null)
            {
                SoftLimitClipped = Math.Abs(offset) < budget - 1e-9
            });
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Starts a hold-to-run move towards an absolute target. Positioning needs a datum, so it is refused unless the
    /// axis reports homed; the target must lie inside the soft limits with a safety margin.
    /// </summary>
    public async Task BeginPositioningHoldAsync(EngineeringAxis axis, double target, CancellationToken cancellationToken)
    {
        if (!double.IsFinite(target)) throw new ArgumentOutOfRangeException(nameof(target), "目标坐标必须是有效的有限数值。");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RejectEngineeringMotionDuringExecution();
            await RefreshAxisLimitsBestEffortAsync(cancellationToken);
            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            EnsureHoldStartAllowed(snapshot, axis);
            if (!AxisHomed(snapshot, axis))
                throw new InvalidOperationException($"{axis} 轴未回零，拒绝定位。请先执行 {axis} 轴回零。");
            if (AxisSoftLimitActive(snapshot, axis))
                throw new InvalidOperationException($"{axis} 轴已触发软限位，拒绝定位。请先排除限位状态。");

            var anchor = PositionOf(snapshot, axis);
            if (!double.IsFinite(anchor))
                throw new InvalidOperationException($"{axis} 轴坐标无效，拒绝定位。");
            var distance = target - anchor;
            if (Math.Abs(distance) <= HoldMotionState.Tolerance)
                throw new InvalidOperationException($"已在目标位置附近（{axis} 轴偏差 {Math.Abs(distance):F3}，容差 {HoldMotionState.Tolerance:F3}），无需定位。");
            var (reverse, forward) = SafeAxisRange(axis);
            if (reverse >= forward || target < reverse || target > forward)
                throw new InvalidOperationException($"{axis} 轴目标 {target:F3} 超出软限位安全范围 {reverse:F3}~{forward:F3}（预留 {SoftLimitSafetyMargin:F1} 裕量），拒绝定位。");

            await controller.MoveAxisToAsync(axis, target, cancellationToken);
            LatestSnapshot = await controller.ReadSnapshotAsync(cancellationToken);
            SetHoldMotion(new HoldMotionState(HoldMotionKind.Positioning, axis, Math.Sign(distance), anchor, Math.Abs(distance), target, anchor, null));
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Moves all three axes to one absolute target pose in one action (e.g. the operator's 到待机位置 / 到打包位置).
    /// Same safety premises as hold-to-run positioning — connected, homed, idle, no alarms or soft limits, targets
    /// inside the margin-trimmed soft range — plus the rejections for batch demo, running job and hold press.
    /// A manual laser session does not block this move: the operator may travel to the standby or packing pose with
    /// the beam on, so the laser is forced off only when no manual session is active, and the session keeps owning
    /// the TTL output. <paramref name="standbySpeedMmPerSecond"/> is the recipe standby-action speed; controllers
    /// that implement <see cref="IStandbyPositioningController"/> use it instead of the commissioning jog speed,
    /// with the per-axis mapping defined there. Arrival is proven by the periodic readback, not by this call returning.
    /// </summary>
    public async Task MoveAxesToAsync(IReadOnlyDictionary<EngineeringAxis, double> targets, string actionName,
        CancellationToken cancellationToken, double? standbySpeedMmPerSecond = null)
    {
        ArgumentNullException.ThrowIfNull(targets);
        if (targets.Count == 0) throw new ArgumentException("定位目标为空。", nameof(targets));
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RejectPositioningDuringBusyState();
            RejectWhileHoldMotionActive(actionName);
            await RefreshAxisLimitsBestEffortAsync(cancellationToken);
            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            if (snapshot.Connection != ConnectionState.Connected)
                throw new InvalidOperationException("控制器未连接或状态未知，拒绝定位。");
            if (snapshot.X.Moving || snapshot.A.Moving || snapshot.B.Moving)
                throw new InvalidOperationException("三轴仍在运动，请等待静止后再执行定位。");
            // 手动激光开启时保持出光（这正是该动作的用途：开光观察待机/打包位光斑）；
            // 无手动会话时保持先关光再运动的兜底，手动定位绝不能意外拖着亮着的激光划线。
            var keepLaser = IsManualLaserTestActive;
            if (!keepLaser)
                await controller.RequestImmediateLaserOffAsync(cancellationToken);
            foreach (var (axis, target) in targets)
            {
                if (!double.IsFinite(target))
                    throw new InvalidOperationException($"{axis} 轴定位目标必须是有效的有限数值。");
                if (!AxisHomed(snapshot, axis))
                    throw new InvalidOperationException($"{axis} 轴未回零，拒绝定位。请先在“伺服回零”页执行 {axis} 轴回零。");
                if (AxisSoftLimitActive(snapshot, axis))
                    throw new InvalidOperationException($"{axis} 轴已触发软限位，请先排除限位状态。");
                var (reverse, forward) = SafeAxisRange(axis);
                if (target < reverse || target > forward)
                    throw new InvalidOperationException(
                        $"{axis} 轴定位目标 {target:F3} 超出预留 {SoftLimitSafetyMargin:F0} 裕量的软限位安全范围 {reverse:F3}~{forward:F3}，拒绝定位。");
            }
            if (controller is IMultiAxisPositioningController multiAxisPositioning)
                await multiAxisPositioning.MoveAxesToAsync(targets, standbySpeedMmPerSecond, keepLaser, cancellationToken);
            else
                foreach (var (axis, target) in targets)
                {
                    if (controller is IStandbyPositioningController standbyPositioning)
                        await standbyPositioning.MoveAxisToAsync(axis, target, standbySpeedMmPerSecond, keepLaser, cancellationToken);
                    else
                        await controller.MoveAxisToAsync(axis, target, cancellationToken);
                }
            LatestSnapshot = await controller.ReadSnapshotAsync(cancellationToken);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Ends the active hold-to-run session by stopping its axis. This is the release path and must stay callable
    /// while the machine is moving, so it deliberately skips the engineering-action rejections.
    /// </summary>
    public async Task EndHoldMotionAsync(string reason, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!HoldMotion.IsActive) return;
            var held = HoldMotion;
            await controller.StopAxisAsync(held.Axis, cancellationToken);
            LatestSnapshot = await controller.ReadSnapshotAsync(cancellationToken);
            FinishHoldMotion(string.IsNullOrWhiteSpace(reason) ? "已松开按钮" : reason, autoStopped: false);
        }
        finally { _gate.Release(); }
    }

    private void SetHoldMotion(HoldMotionState state)
    {
        HoldMotion = state;
        HoldMotionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Closes the active session, samples the final position for the audit trail and publishes the outcome.</summary>
    private void FinishHoldMotion(string reason, bool autoStopped)
    {
        if (!HoldMotion.IsActive) return;
        var held = HoldMotion;
        var current = LatestSnapshot is { } snapshot ? PositionOf(snapshot, held.Axis) : held.LastPosition ?? held.AnchorPosition;
        var traveled = Math.Abs(current - held.AnchorPosition);
        LastHoldStop = new HoldMotionStop(++_holdStopSequence, held.Axis, held.Kind, reason, traveled, held.MaxDistance, autoStopped);
        SetHoldMotion(HoldMotionState.Idle with { StopReason = reason, LastPosition = current });
    }

    private void EnsureHoldStartAllowed(DeviceSnapshot snapshot, EngineeringAxis axis)
    {
        if (HoldMotion.IsActive)
            throw new InvalidOperationException($"已有按住动作未结束（{HoldMotion.Describe()}），拒绝开始新的按住动作。请先松开按钮或按“停止该轴”。");
        if (snapshot.Connection != ConnectionState.Connected)
            throw new InvalidOperationException("控制器未连接或状态未知，拒绝按住动作。");
        if (AxisMoving(snapshot, axis))
            throw new InvalidOperationException($"{axis} 轴已在运动，拒绝按住动作。请先停止该轴并确认状态。");
        if (_batchDemoActive)
            throw new InvalidOperationException("批量演示进行中，拒绝工程动作与手动激光输出。请先停止批量演示。");
    }

    /// <summary>
    /// Validates the travel budget the operator set for this press. Zero is legal but means "cannot move", and a
    /// press that cannot move is refused with a readable reason instead of starting an axis that would be stopped
    /// again on the next readback tick.
    /// </summary>
    private static double RequireHoldBudget(EngineeringAxis axis, double maxStep)
    {
        if (!double.IsFinite(maxStep) || maxStep < 0)
            throw new InvalidOperationException($"{axis} 轴的点动最大步进必须是不小于 0 的有限数值。请重新输入。");
        if (maxStep == 0)
            throw new InvalidOperationException($"{axis} 轴的点动最大步进为 0，按住动作不会移动。请先输入大于 0 的步进距离。");
        return maxStep;
    }

    /// <summary>
    /// Runs on every readback tick. Both kinds of press are bounded moves that the controller finishes by itself —
    /// the jog runs to the offset its budget asked for, positioning to its target — so the readback only has to
    /// notice that the move is over: either the axis stands on the endpoint it was given, or it has come to rest
    /// somewhere short of it (a soft limit, or a stop from outside this session). The session then ends even if the
    /// button is still down, because "kept holding" must never mean "kept moving".
    /// </summary>
    private void EvaluateHoldMotion(DeviceSnapshot snapshot)
    {
        if (!HoldMotion.IsActive) return;
        var held = HoldMotion;
        if (snapshot.Connection != ConnectionState.Connected)
        {
            FinishHoldMotion("连接中断，按住动作已结束", autoStopped: true);
            return;
        }

        var position = PositionOf(snapshot, held.Axis);
        held = held with { LastPosition = position };
        var arrived = held.Reached;
        // "It moved and it is no longer moving" is the end of a bounded move that did not arrive. The travelled
        // guard matters: the tick that runs before the axis has pulled away must not end the press that started it.
        var stoppedShort = !arrived && held.Traveled > held.ArrivalWindow && !AxisMoving(snapshot, held.Axis);
        if (!arrived && !stoppedShort)
        {
            SetHoldMotion(held);
            return;
        }

        _autoStopReason = DescribeAutoStop(held, arrived);
        SetHoldMotion(held);
    }

    private static string DescribeAutoStop(HoldMotionState held, bool arrived) => held.Kind switch
    {
        HoldMotionKind.Jog when arrived && held.SoftLimitClipped =>
            $"已达软限位安全边界（本次移动 {held.Traveled:F3}），按住动作自动停止",
        HoldMotionKind.Jog when arrived =>
            $"已达点动最大步进距离 {held.MaxDistance:F3}（已移动 {held.Traveled:F3}），按住动作自动停止",
        HoldMotionKind.Jog =>
            $"点动未走满 {held.MaxDistance:F3}（已移动 {held.Traveled:F3}）：轴已停止，可能是软限位或外部停止",
        _ when arrived => $"已到达目标 {(held.Target ?? 0):F3}，按住动作自动停止",
        _ => $"定位未到达目标 {(held.Target ?? 0):F3}（已移动 {held.Traveled:F3}）：轴已停止"
    };

    /// <summary>
    /// Closes a press whose bounded move is over. The axis is stopped rather than merely forgotten — that also
    /// forces the TTL off — and then the session ends, so the operator never keeps believing an axis is under
    /// their finger. A failed stop propagates so the readback path can mark the connection uncertain.
    /// </summary>
    private async Task ApplyHoldMotionAutoStopAsync(CancellationToken cancellationToken)
    {
        if (_autoStopReason is not { } reason || !HoldMotion.IsActive) return;
        _autoStopReason = null;
        var held = HoldMotion;
        try
        {
            await controller.StopAxisAsync(held.Axis, cancellationToken);
        }
        catch
        {
            FinishHoldMotion($"{reason}（停止请求未确认）", autoStopped: true);
            throw;
        }
        FinishHoldMotion(reason, autoStopped: true);
    }

    private static bool AxisMoving(DeviceSnapshot snapshot, EngineeringAxis axis) => axis switch
    {
        EngineeringAxis.X => snapshot.X.Moving,
        EngineeringAxis.A => snapshot.A.Moving,
        EngineeringAxis.B => snapshot.B.Moving,
        _ => true
    };

    private static bool AxisHomed(DeviceSnapshot snapshot, EngineeringAxis axis) => axis switch
    {
        EngineeringAxis.X => snapshot.X.Homed,
        EngineeringAxis.A => snapshot.A.Homed,
        EngineeringAxis.B => snapshot.B.Homed,
        _ => false
    };

    private static bool AxisSoftLimitActive(DeviceSnapshot snapshot, EngineeringAxis axis) => axis switch
    {
        EngineeringAxis.X => snapshot.X.SoftLimitActive,
        EngineeringAxis.A => snapshot.A.SoftLimitActive,
        EngineeringAxis.B => snapshot.B.SoftLimitActive,
        _ => true
    };

    private static double PositionOf(DeviceSnapshot snapshot, EngineeringAxis axis) => axis switch
    {
        EngineeringAxis.X => snapshot.X.Position.X.Value,
        EngineeringAxis.A => snapshot.A.Position.A.Value,
        EngineeringAxis.B => snapshot.B.Position.B.Value,
        _ => double.NaN
    };

    private void RejectWhileHoldMotionActive(string action)
    {
        if (HoldMotion.IsActive)
            throw new InvalidOperationException($"按住动作未结束（{HoldMotion.Describe()}），拒绝{action}。请先松开按钮或按“停止该轴”。");
    }

    private void Transition(JobState state)
    {
        State = state;
        StateChanged?.Invoke(this, state);
    }

    /// <summary>
    /// Advances a running, multi-block plan after a fresh controller readback proves the previous block has finished safely.
    /// Calls made while a block is still active are intentionally no-ops so periodic callers cannot overlap motion.
    /// </summary>
    public async Task AdvanceExecutionAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!HasActiveExecution) return;
            if (State == JobState.Stopping) return; // A stop is in progress: no late supply may enter the buffer.
            if (_abortPending)
            {
                await AbortExecutionToFaultAsync(cancellationToken);
                return;
            }
            if (State != JobState.Running) return;

            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            if (!CanAdvanceFrom(snapshot))
            {
                if (snapshot.Connection != ConnectionState.Connected)
                {
                    MarkConnectionUncertain();
                    await AbortExecutionToFaultAsync(cancellationToken);
                }
                else if (HasAbortCondition(snapshot))
                {
                    _abortPending = true;
                    Transition(JobState.FaultLocked);
                    await AbortExecutionToFaultAsync(cancellationToken);
                }
                else if (controller is IStreamingMotionController streaming && !IsLastActiveBlock)
                {
                    var appendedAny = false;
                    while (!IsLastActiveBlock)
                    {
                        var appendBlock = _executionPlan!.Blocks[_activeBlockPosition + 1];
                        var appendResult = await streaming.TryAppendAsync(appendBlock, cancellationToken);
                        if (appendResult is null) break;
                        if (appendResult.BlockIndex != appendBlock.Index || appendResult.AcceptedItems != appendBlock.Commands.Count)
                            throw new InvalidOperationException("动态补给确认与发送块不一致，已停止作业。");
                        _activeBlockPosition++;
                        appendedAny = true;
                    }
                    if (appendedAny) StateChanged?.Invoke(this, State);
                }
                // Insufficient free space is a no-op; the next tick reads fresh capacity.
                return;
            }

            if (IsLastActiveBlock)
            {
                CompletedBlockCount = TotalBlockCount;
                ClearExecutionPlan();
                Transition(JobState.Completed);
                return;
            }

            if (controller is IStreamingMotionController)
            {
                LastExecutionError = "轨迹补给不及时，缓冲已耗尽；已请求关闭激光并停止作业。请重新预检后启动，不能自动续接。";
                await AbortExecutionToFaultAsync(CancellationToken.None);
                return;
            }

            var nextPosition = _activeBlockPosition + 1;
            CompletedBlockCount = nextPosition;
            var nextBlock = _executionPlan!.Blocks[nextPosition];
            _pendingBlock = nextBlock;
            var accepted = await controller.PreloadAsync(nextBlock, cancellationToken);
            if (accepted.BlockIndex != nextBlock.Index || accepted.AcceptedItems != nextBlock.Commands.Count)
            {
                await AbortExecutionToFaultAsync(cancellationToken);
                return;
            }

            await controller.StartPreloadedAsync(nextBlock.Index, cancellationToken);
            _activeBlockPosition = nextPosition;
            StateChanged?.Invoke(this, State);
        }
        catch (Exception error)
        {
            LastExecutionError = $"轨迹执行中断：{error.Message}。已请求关激光并清空缓冲；请确认设备状态后重新预检。";
            if (HasActiveExecution)
            {
                try
                {
                    await controller.RequestImmediateLaserOffAsync(CancellationToken.None);
                    await controller.CancelAndClearAsync(CancellationToken.None);
                }
                catch { }
            }
            ClearExecutionPlan();
            LatestSnapshot = null;
            MarkConnectionUncertain();
            throw;
        }
        finally { _gate.Release(); }
    }

    private bool HasActiveExecution => _executionPlan is not null;

    private bool IsLastActiveBlock => _executionPlan is not null && _activeBlockPosition == _executionPlan.Blocks.Count - 1;

    private static bool CanAdvanceFrom(DeviceSnapshot snapshot) =>
        snapshot.Connection == ConnectionState.Connected &&
        snapshot.X.Homed && snapshot.A.Homed && snapshot.B.Homed &&
        !snapshot.X.Alarm && !snapshot.A.Alarm && !snapshot.B.Alarm &&
        !snapshot.X.Moving && !snapshot.A.Moving && !snapshot.B.Moving &&
        snapshot.Laser == OutputState.Off && snapshot.Buffer.IsEmpty;

    private static void EnsureMachineConfigurationIdle(DeviceSnapshot snapshot)
    {
        if (snapshot.Connection != ConnectionState.Connected)
            throw new InvalidOperationException("真实控制器未连接，无法确认安全状态，拒绝在线应用机器参数。");
        if (snapshot.X.Moving || snapshot.A.Moving || snapshot.B.Moving)
            throw new InvalidOperationException("三轴仍在运动，拒绝在线应用机器参数。");
        if (!snapshot.Buffer.IsEmpty)
            throw new InvalidOperationException("控制器仍有运动缓存，拒绝在线应用机器参数。");
    }

    private static bool HasAbortCondition(DeviceSnapshot snapshot) =>
        snapshot.X.Alarm || snapshot.A.Alarm || snapshot.B.Alarm ||
        snapshot.X.SoftLimitActive || snapshot.A.SoftLimitActive || snapshot.B.SoftLimitActive ||
        !snapshot.X.Homed || !snapshot.A.Homed || !snapshot.B.Homed ||
        snapshot.Laser == OutputState.Unknown ||
        (IsAtBlockBoundary(snapshot) && snapshot.Laser != OutputState.Off);

    private static bool IsAtBlockBoundary(DeviceSnapshot snapshot) =>
        !snapshot.X.Moving && !snapshot.A.Moving && !snapshot.B.Moving && snapshot.Buffer.IsEmpty;

    private async Task AbortExecutionToFaultAsync(CancellationToken cancellationToken)
    {
        try
        {
            await controller.RequestImmediateLaserOffAsync(cancellationToken);
            await controller.CancelAndClearAsync(cancellationToken);
            await controller.RequestImmediateLaserOffAsync(cancellationToken);
            ClearExecutionPlan();
            Transition(_connectionUncertain ? JobState.Unknown : JobState.FaultLocked);
        }
        catch
        {
            ClearExecutionPlan();
            LatestSnapshot = null;
            MarkConnectionUncertain();
            throw;
        }
    }

    private static bool TryCopyExecutionPlan(PlanSnapshot plan, out PlanSnapshot copied, out string failure)
    {
        var blocks = plan.Blocks
            .Select(block => new BufferBlock(block.Index, block.Commands.ToArray(), block.Sha256))
            .ToArray();
        if (blocks.Length == 0)
        {
            copied = plan;
            failure = "轨迹计划不包含可执行缓冲块。";
            return false;
        }
        if (blocks.Select(block => block.Index).Distinct().Count() != blocks.Length ||
            blocks.Select((block, position) => block.Index == position).Any(valid => !valid))
        {
            copied = plan;
            failure = "缓冲块索引必须从 0 开始连续且按顺序唯一。";
            return false;
        }
        copied = plan with { Blocks = blocks };
        failure = string.Empty;
        return true;
    }

    private async Task StopManualLaserTestCoreAsync(string reason)
    {
        IsManualLaserTestActive = false;
        LastManualLaserTestStopReason = reason;

        var snapshot = await ForceManualLaserOffAndReadbackAsync();
        if (!IsConfirmedLaserOff(snapshot))
        {
            MarkManualLaserFault(snapshot);
            throw new InvalidOperationException("未能由真实控制器读回确认 TTL 激光已关闭；已锁定后续动作。");
        }

        StateChanged?.Invoke(this, State);
    }

    private async Task<DeviceSnapshot?> ForceManualLaserOffAndReadbackAsync()
    {
        try
        {
            // Cancellation must not prevent a safety-off write after an ON request has happened.
            await controller.RequestImmediateLaserOffAsync(CancellationToken.None);
            var snapshot = await controller.ReadSnapshotAsync(CancellationToken.None);
            LatestSnapshot = snapshot;
            return snapshot;
        }
        catch
        {
            LatestSnapshot = null;
            return null;
        }
    }

    private static bool IsConfirmedLaserOff(DeviceSnapshot? snapshot) =>
        snapshot is { Connection: ConnectionState.Connected, Laser: OutputState.Off };

    private static bool IsManualLaserTestHealthy(DeviceSnapshot snapshot) =>
        snapshot.Connection == ConnectionState.Connected &&
        snapshot.Laser == OutputState.On;

    private void MarkManualLaserFault(DeviceSnapshot? snapshot)
    {
        IsManualLaserTestActive = false;
        _connectionUncertain = true;
        LatestSnapshot = snapshot;
        Transition(JobState.FaultLocked);
    }

    private void RejectEngineeringMotionDuringExecution()
    {
        if (_batchDemoActive)
            throw new InvalidOperationException("批量演示进行中，拒绝工程动作与手动激光输出。请先停止批量演示。");
        if (_connectionUncertain || State == JobState.FaultLocked)
            throw new InvalidOperationException("控制器处于故障锁定或状态不确定，拒绝工程动作。请先确认激光关闭并重新连接。");
        if (IsManualLaserTestActive)
            throw new InvalidOperationException("手动激光输出已开启，无法执行工程轴动作。请先关闭激光并确认 TTL 已关闭。");
        if (HasActiveExecution || State is JobState.Prechecking or JobState.Preloading or JobState.Running or JobState.Stopping)
            throw new InvalidOperationException("作业运行或切换中，拒绝工程轴动作。请先停止作业。" );
    }

    /// <summary>
    /// 待机/打包定位的占用检查：与工程动作相比，手动激光开启是明确允许的（开光观察光斑），
    /// 其余占用状态（批量演示、故障锁定、状态不确定、作业运行或切换中）仍一律拒绝。
    /// 回零、按住动轴等其余工程动作维持原有联锁，不在本放行范围内。
    /// </summary>
    private void RejectPositioningDuringBusyState()
    {
        if (_batchDemoActive)
            throw new InvalidOperationException("批量演示进行中，拒绝手动定位。请先停止批量演示。");
        if (_connectionUncertain || State == JobState.FaultLocked)
            throw new InvalidOperationException("控制器处于故障锁定或状态不确定，拒绝手动定位。请先确认激光关闭并重新连接。");
        if (HasActiveExecution || State is JobState.Prechecking or JobState.Preloading or JobState.Running or JobState.Stopping)
            throw new InvalidOperationException("作业运行或切换中，拒绝手动定位。请先停止作业。" );
    }

    private void ClearExecutionPlan()
    {
        _pendingBlock = null;
        _executionPlan = null;
        _activeBlockPosition = -1;
        _abortPending = false;
    }

    private void MarkConnectionUncertain()
    {
        if (HoldMotion.IsActive) FinishHoldMotion("连接不确定，按住动作已结束", autoStopped: true);
        _connectionUncertain = true;
        LatestSnapshot = null;
        Transition(JobState.Unknown);
    }
}
