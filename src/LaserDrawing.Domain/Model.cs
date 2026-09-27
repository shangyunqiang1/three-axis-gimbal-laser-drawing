namespace LaserDrawing.Domain;

public readonly record struct Millimeters(double Value)
{
    public static Millimeters operator +(Millimeters left, Millimeters right) => new(left.Value + right.Value);
    public override string ToString() => $"{Value:F2} mm";
}

public readonly record struct Degrees(double Value)
{
    public override string ToString() => $"{Value:F2}°";
}

public sealed record PaperPoint(Millimeters U, Millimeters V)
{
    /// <summary>已知圆/圆弧/椭圆内部离散点，不是真实轮廓转角。实体端点不设置。</summary>
    public bool IsCurveSample { get; init; }
    /// <summary>到达该点的曲线段最小曲率半径（纸面 mm）；null 表示非已知圆弧。</summary>
    public double? IncomingCurveRadiusMm { get; init; }
    /// <summary>
    /// 离开该点的线段所属的源曲线几何（圆/椭圆/样条）。null 表示该线段在源定义中就是直线。
    /// 关光引入据此求反向延长线；只有采样点而没有来源时不允许把曲线当成折线。
    /// </summary>
    public SourceCurve? OutgoingSourceCurve { get; init; }
    /// <summary>到达该点的线段所属的源曲线几何；去重反向后的笔划首段可能由该描述定义。null 同上。</summary>
    public SourceCurve? IncomingSourceCurve { get; init; }
}
public sealed record AxisPoint(Millimeters X, Degrees A, Degrees B)
{
    /// <summary>
    /// 零中心纸面（Xc=0、ΔZ=0）的待机位。实际演示的待机位由本次纸面参数逆解纸面中心得出
    /// （X=Xc、A=0、B 按 ΔZ 对准纸面中心，见 <see cref="TrajectoryPlanner.ComputeStandbyPose"/>）；
    /// 空移腿随计划一起下发，预检按生效软限位一并校验。
    /// </summary>
    public static AxisPoint Standby { get; } = new(new(0), new(0), new(0));
}

public sealed record PaperSetup(
    Millimeters PaperDistance,
    Millimeters ReferenceDistance,
    Millimeters Width,
    Millimeters Height,
    Millimeters CenterX,
    Millimeters VerticalOffsetZ,
    string DhCalibrationVersion)
{
    public Millimeters CorrectedDistance => PaperDistance + ReferenceDistance;

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (new[] { PaperDistance.Value, ReferenceDistance.Value, Width.Value, Height.Value, CenterX.Value, VerticalOffsetZ.Value, CorrectedDistance.Value }.Any(value => !double.IsFinite(value)))
            errors.Add("纸面参数必须为有限数值。");
        if (CorrectedDistance.Value <= 0) errors.Add("修正后的纸面距离必须大于 0。");
        if (PaperDistance.Value is < 500 or > 2000) errors.Add("纸面距离必须在 500–2000 mm 范围内。");
        if (Width.Value <= 0 || Height.Value <= 0) errors.Add("打印区域 W/H 必须大于 0。");
        if (string.IsNullOrWhiteSpace(DhCalibrationVersion)) errors.Add("缺少有效的 DH 机构标定版本。");
        // Xc 是否落在本机 X 行程内取决于实际生效软限位（控制器读回优先），属于预检的机器验证，
        // 不是与硬件无关的纸面几何规则，因此这里只校验数值本身的有限性。
        return errors;
    }
}

public sealed record SoftLimits(Millimeters XMin, Millimeters XMax, Degrees AMin, Degrees AMax, Degrees BMin, Degrees BMax)
{
    public bool Contains(AxisPoint point) =>
        point.X.Value >= XMin.Value && point.X.Value <= XMax.Value &&
        point.A.Value >= AMin.Value && point.A.Value <= AMax.Value &&
        point.B.Value >= BMin.Value && point.B.Value <= BMax.Value;

    /// <summary>
    /// 随包默认软限位：X 0～150 mm（Xc=75 位于行程中心）。仅作为控制器与 machine.json 都没有给出限位时的
    /// 最后兜底；实际生效限位始终以控制器读回为准，旧机器仍读回 ±75 时预检会按读回值阻断并提示。
    /// </summary>
    public static SoftLimits Default { get; } = new(new(0), new(150), new(-38), new(38), new(-25), new(25));
}

/// <summary>
/// 每张图往返次数的确定方式：手动由操作员输入；自动按基础有效绘图时长与目标周期初选，
/// 再用完整往返规划器逐候选核验后确定（见 <see cref="XRoundTripAutoStrategy"/>）。
/// </summary>
public enum XRoundTripCountMode
{
    Manual,
    Auto
}

/// <summary>
/// 自动次数选择的策略参数（第一版基线，现场可在代码配置中调整；未作为操作员输入暴露）。
/// 数值是策略选择而非已完成的实机调优：目标平均往返周期 15 秒、可接受的有效绘图增时 20%。
/// </summary>
public sealed record XRoundTripAutoStrategy(
    double TargetPeriodSeconds = 15,
    double AcceptableIncreaseRatio = 0.20,
    int MinRoundTrips = 1,
    int MaxRoundTrips = XReciprocationSettings.MaxRoundTrips)
{
    /// <summary>
    /// 策略版本：作为实例属性进入计划快照与哈希（常量不会被序列化）；仅版本号不同也是不同的计划。
    /// </summary>
    public int Version { get; init; } = 1;

    public static XRoundTripAutoStrategy Default { get; } = new();

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (!double.IsFinite(TargetPeriodSeconds) || TargetPeriodSeconds <= 0)
            errors.Add("自动往返的目标周期必须为正的有限数值。");
        if (!double.IsFinite(AcceptableIncreaseRatio) || AcceptableIncreaseRatio < 0)
            errors.Add("自动往返的允许增时比例必须为不小于 0 的有限数值。");
        if (MinRoundTrips < 1) errors.Add("自动往返的最小次数必须不小于 1。");
        if (MaxRoundTrips < MinRoundTrips) errors.Add("自动往返的最大次数不能小于最小次数。");
        if (MaxRoundTrips > XReciprocationSettings.MaxRoundTrips)
            errors.Add($"自动往返的最大次数不能超过 {XReciprocationSettings.MaxRoundTrips}。");
        return errors;
    }
}

/// <summary>
/// 绘图阶段 X 轴往返设置，作为任务规划输入（独立于纸面几何参数；不以修改 <see cref="PaperSetup.CenterX"/> 实现）。
/// 范围使用 X 轴伺服绝对坐标（mm），只约束绘图及轮廓间保持的 X；待机位由纸面中心逆解得出（B 按 ΔZ 对准纸面中心）。
/// </summary>
public sealed record XReciprocationSettings(
    bool Enabled,
    Millimeters MinX,
    Millimeters MaxX,
    int RoundTrips,
    double SamplingToleranceMm = 0.5,
    XRoundTripCountMode CountMode = XRoundTripCountMode.Manual,
    XRoundTripAutoStrategy? AutoStrategy = null)
{
    /// <summary>工程师选项：轴动态超限时先减少 X 往返次数，再缩短 X 行程；不会改变配方速度。</summary>
    public bool PrioritizeDrawingSpeed { get; init; }
    /// <summary>
    /// 工程师选项：仅对超出 X/A/B 动态能力的亮光绘制段生成局部速度与加速度上限。
    /// 空走、待机与其它未受限绘制段保持各自配方速度。该选项需要完整的三轴动态参数。
    /// </summary>
    public bool LocalDynamicSlowdown { get; init; }
    // 仅允许规划器生成零行程候选；操作员输入仍要求最小位置小于最大位置。
    internal bool AllowStationaryCandidate { get; init; }

    /// <summary>每次开启往返时建议的上限：在给出实测依据前先限制换向频率。</summary>
    public const int MaxRoundTrips = 10;

    /// <summary>
    /// X 位置分配的采样容差（mm）：控制器按段内直线插补 X，与余弦分配的最大偏差超过该值时细分采样。
    /// 默认 0.50 mm 的依据：约为默认纸面段容差（0.20 mm）的 2.5 倍，在默认 50～100 mm 行程上每半个
    /// 余弦拱约产生 14 个采样，既保证换向端点明显、又能限制段间 X 速度跳变；第一版不作为操作员可编辑项。
    /// </summary>
    public const double DefaultSamplingToleranceMm = 0.5;

    public static XReciprocationSettings Default { get; } = new(true, new(50), new(100), 1);

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (!double.IsFinite(MinX.Value) || !double.IsFinite(MaxX.Value)) errors.Add("X 往返范围必须为有限数值。");
        else if (MinX.Value > MaxX.Value || (MinX.Value == MaxX.Value && !AllowStationaryCandidate))
            errors.Add("X 最小位置必须小于最大位置。");
        // 手动次数始终参与校验（切回手动时必须立即可用）；自动模式下它只是休眠的手动数值，不校验，
        // 也不参与规划——有效次数由自动选择器确定并写进最终计划。
        if (CountMode is XRoundTripCountMode.Manual && RoundTrips is < 1 or > MaxRoundTrips)
            errors.Add($"每张图往返次数必须为 1–{MaxRoundTrips} 的整数。");
        if (CountMode is XRoundTripCountMode.Auto)
        {
            if (AutoStrategy is null) errors.Add("自动次数模式缺少自动策略配置。");
            else errors.AddRange(AutoStrategy.Validate());
        }
        if (!double.IsFinite(SamplingToleranceMm) || SamplingToleranceMm <= 0) errors.Add("X 采样容差必须为正的有限数值。");
        return errors;
    }

    /// <summary>
    /// 余弦往返曲线：X(p) = Xmin + (Xmax−Xmin)/2 × [1−cos(2πN·p)]，p 为整张图累计绘制长度的进度。
    /// 端点关于进度的一阶导数为零，所以换向处 X 时间速度自然过零；该曲线只是位置分配，
    /// 时间域 X/A/B 的动态核验和可选局部限速由规划器完成。
    /// </summary>
    public double XAt(double progress) =>
        MinX.Value + (MaxX.Value - MinX.Value) / 2 * (1 - Math.Cos(2 * Math.PI * RoundTrips * progress));

    /// <summary>第 k 个换向/端点进度（k=0..2N）；偶数为最小位置，奇数为最大位置。</summary>
    public double ReversalProgress(int k) => (double)k / (2 * RoundTrips);
}

/// <summary>
/// 规划时使用的各轴动态参数上限（控制器 SPEED/ACCEL 读回优先，与软限位同一刷新节奏；
/// machine.json 驱动参数为离线兜底）。X 以 mm/s、mm/s² 计，A/B 以 °/s、°/s² 计。
/// XSrampMilliseconds 是基准轴（X）的 S 曲线平滑时间，只用于估时（SP 插补的速度/加速度都以
/// BASE 首轴参数为准）；0 表示未知，估时不计平滑。
/// </summary>
public sealed record AxisDynamicLimits(
    double XSpeedMmPerSecond,
    double XAccelMmPerSecondSquared,
    double ASpeedDegreesPerSecond,
    double AAccelDegreesPerSecondSquared,
    double BSpeedDegreesPerSecond,
    double BAccelDegreesPerSecondSquared,
    double XSrampMilliseconds = 0)
{
    /// <summary>当前往返规划只依赖 X 动态参数；A/B 参数不影响其可用性。</summary>
    public bool IsXUsable => double.IsFinite(XSpeedMmPerSecond) && XSpeedMmPerSecond > 0 &&
        double.IsFinite(XAccelMmPerSecondSquared) && XAccelMmPerSecondSquared > 0;

    public bool IsUsable => new[] { XSpeedMmPerSecond, XAccelMmPerSecondSquared, ASpeedDegreesPerSecond,
        AAccelDegreesPerSecondSquared, BSpeedDegreesPerSecond, BAccelDegreesPerSecondSquared }.All(value => double.IsFinite(value) && value > 0);
}

public sealed record Recipe(
    string Version,
    double DrawingSpeedMmPerSecond,
    double SegmentToleranceMm,
    int EffectiveBufferCapacity = 512,
    double CornerAccelerationMmPerSecondSquared = 1000,
    double MaxSegmentLengthMm = 5.0,
    int LaserOnDelayMs = 0,
    int LaserOffDelayMs = 0)
{
    /// <summary>轮廓非共线转角零速衔接；共线细分点连续通过。</summary>
    public bool PreserveCorners { get; init; }
    /// <summary>已知曲线的纸面向心加速度限值。null 沿用原加减速度，兼容旧配方。</summary>
    public double? CurveCentripetalAccelerationMmPerSecondSquared { get; init; }
    public double EffectiveCurveCentripetalAccelerationMmPerSecondSquared =>
        CurveCentripetalAccelerationMmPerSecondSquared ?? CornerAccelerationMmPerSecondSquared;
    /// <summary>画曲线速度（纸面 mm/s）：已知圆/圆弧/椭圆的绘制段巡航上限。null 沿用绘制速度，兼容旧配方。</summary>
    public double? CurveSpeedMmPerSecond { get; init; }
    public double EffectiveCurveSpeedMmPerSecond => CurveSpeedMmPerSecond ?? DrawingSpeedMmPerSecond;
    /// <summary>
    /// 空走速度（纸面 mm/s）：计划内轮廓间的关激光定位空移行驶速度。null 沿用绘制速度，兼容旧配方。
    /// </summary>
    public double? RapidSpeedMmPerSecond { get; init; }
    public double EffectiveRapidSpeedMmPerSecond => RapidSpeedMmPerSecond ?? DrawingSpeedMmPerSecond;
    /// <summary>轮廓间空走末段的纸面过渡距离；按后续绘制速度接近起点。0 关闭，旧配方默认 5 mm。</summary>
    public double RapidApproachDistanceMm { get; init; } = 5.0;
    /// <summary>
    /// 待机动作速度（纸面 mm/s）：计划内开场直达首点与收尾回待机的关激光空移腿，以及操作员
    /// 「到待机位置 / 到打包位置」定位的行驶速度。null 沿用空走速度（再回退绘制速度），兼容旧配方。
    /// </summary>
    public double? StandbySpeedMmPerSecond { get; init; }
    public double EffectiveStandbySpeedMmPerSecond => StandbySpeedMmPerSecond ?? EffectiveRapidSpeedMmPerSecond;
    /// <summary>
    /// 激光开关等待时间的产品上限（毫秒）。激光器响应补偿的典型值远小于该值；固件对 MOVE_DELAY 的
    /// 实际取值范围以实机核验为准，这里只拒绝明显无意义的输入，不做静默截断。
    /// </summary>
    public const int MaxLaserDelayMs = 60000;

    public IReadOnlyList<string> Validate() =>
        string.IsNullOrWhiteSpace(Version) || !double.IsFinite(DrawingSpeedMmPerSecond) || !double.IsFinite(SegmentToleranceMm) ||
        !double.IsFinite(CornerAccelerationMmPerSecondSquared) || DrawingSpeedMmPerSecond <= 0 || SegmentToleranceMm <= 0 ||
        CornerAccelerationMmPerSecondSquared <= 0 ||
        (CurveCentripetalAccelerationMmPerSecondSquared is double curveAcceleration &&
            (!double.IsFinite(curveAcceleration) || curveAcceleration <= 0)) ||
        (CurveSpeedMmPerSecond is double curveSpeed && (!double.IsFinite(curveSpeed) || curveSpeed <= 0)) ||
        (RapidSpeedMmPerSecond is double rapidSpeed && (!double.IsFinite(rapidSpeed) || rapidSpeed <= 0)) ||
        !double.IsFinite(RapidApproachDistanceMm) || RapidApproachDistanceMm < 0 ||
        (StandbySpeedMmPerSecond is double standbySpeed && (!double.IsFinite(standbySpeed) || standbySpeed <= 0)) ||
        !double.IsFinite(MaxSegmentLengthMm) || MaxSegmentLengthMm <= 0 || EffectiveBufferCapacity is < 2 or > 512 ||
        LaserOnDelayMs is < 0 or > MaxLaserDelayMs || LaserOffDelayMs is < 0 or > MaxLaserDelayMs
            ? ["配方参数无效。"]
            : [];
}
