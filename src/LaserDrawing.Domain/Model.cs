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
    /// <summary>
    /// 本点在「离开该点的线段」源曲线上的参数。曲线保真据此在源几何上求该执行段的曲率上界与接缝切线；
    /// 布局缩放与平移不改变参数，只有源几何身份变化或没有来源时才为 null。
    /// </summary>
    public double? OutgoingSourceParameter { get; init; }
    /// <summary>本点在「到达该点的线段」源曲线上的参数。</summary>
    public double? IncomingSourceParameter { get; init; }
    /// <summary>
    /// 离开该点的线段的参数是否随行进方向增大。周期参数（圆、椭圆）跨 2π 分支时方向无法由两个端点
    /// 参数的大小推断，必须显式记录；普通折线没有来源，保持 false。
    /// </summary>
    public bool OutgoingParameterIncreases { get; init; }
    /// <summary>到达该点的线段的参数是否随行进方向增大。</summary>
    public bool IncomingParameterIncreases { get; init; }

    /// <summary>该点是否由已知源曲线几何定义（曲线保真的识别依据，不依赖半径字段是否恰好存在）。</summary>
    public bool HasCurveSource =>
        OutgoingSourceCurve is not null || IncomingSourceCurve is not null ||
        IncomingCurveRadiusMm is not null;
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
    /// 默认 0.50 mm 的依据：约为默认纸面段容差（0.20 mm）的 2.5 倍，在默认 60～90 mm 行程上每半个
    /// 余弦拱约产生 8 个采样，既保证换向端点明显、又能限制段间 X 速度跳变；第一版不作为操作员可编辑项。
    /// </summary>
    public const double DefaultSamplingToleranceMm = 0.5;

    /// <summary>随包默认范围 = 现场当前设定（2026-09-30 复核：60～90 mm、开启、手动 1 次）。</summary>
    public static XReciprocationSettings Default { get; } = new(true, new(60), new(90), 1);

    /// <summary>
    /// 绘图时 X 轴不动作的往返设置：X 固定在纸面中心 Xc，范围／次数／模式一律成为休眠值（不读原值，
    /// 因此操作员输到一半的范围不会影响本次规划）。操作员关闭往返与「不允许 X 轴动作」的内置图案共用
    /// 这一个构造，两条入口不会各写一份固定 X 的定义；动态选项原样保留，因为局部限速与往返开关无关。
    /// </summary>
    public static XReciprocationSettings FixedX(bool prioritizeDrawingSpeed = false, bool localDynamicSlowdown = false) =>
        new(false, Default.MinX, Default.MaxX, 1)
        {
            PrioritizeDrawingSpeed = prioritizeDrawingSpeed,
            LocalDynamicSlowdown = localDynamicSlowdown
        };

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
    /// 余弦往返曲线：X(p) = M + A × cos(θ(p))，M = (Xmin+Xmax)/2、A = (Xmax−Xmin)/2、
    /// θ(p) = θ0 − 2πN·p、θ0 = arccos((Xc−M)/A)，p 为整张图累计绘制长度的进度。
    /// 相位取 θ0 而不是 [1−cos] 形式，是为了让整张图**从纸面中心 Xc 开始并回到 Xc**：待机位是 (Xc,0,0)，
    /// 准备与收尾腿因此不再需要任何 X 位移；设定的 X 最小/最大位置仍是曲线的极值（θ = kπ 处），
    /// 半径 50～100 与 Xc=75 时即 X(p) = Xc + A·sin(2πNp)：自纸面中心向最大位置摆出，每四分之一周期
    /// 到一个极值，p=1 回纸面中心。极值关于进度的一阶导数为零，所以换向处 X 时间速度自然过零；
    /// 该曲线只是位置分配，时间域 X/A/B 的动态核验和可选局部限速由规划器完成。
    /// </summary>
    public double XAt(double progress, double centerX)
    {
        var amplitude = CosineAmplitude;
        // 零行程候选（绘图速度优先收缩到固定 X）：没有余弦相位，X 常量即该范围本身。
        if (!(amplitude > 0)) return MinX.Value;
        return CosineMiddle + amplitude * Math.Cos(CosinePhase(centerX) - 2 * Math.PI * RoundTrips * progress);
    }

    /// <summary>
    /// 第 k 个换向进度（k=0..2N−1）：相位每经过 π 到一个极值，偶数 k 为最大位置、奇数 k 为最小位置。
    /// 起点与终点取纸面中心 Xc，本身不再是换向点，因此全部 2N 个换向点都严格落在 (0,1) 内部
    /// （Xc 恰为极值时为 2N−1 个）。
    /// </summary>
    public double ReversalProgress(int k, double centerX) =>
        (CosinePhase(centerX) + k * Math.PI) / (2 * Math.PI * RoundTrips);

    private double CosineAmplitude => (MaxX.Value - MinX.Value) / 2;

    private double CosineMiddle => MinX.Value / 2 + MaxX.Value / 2;

    /// <summary>X(0) = Xc 对应的初始相位 θ0∈[0,π]：Xc 越靠最大位置越小，等于最大位置时为 0。
    /// 零行程候选没有相位可言，取范围中点约定，保证换向格点仍有确定值。</summary>
    internal double CosinePhase(double centerX) =>
        CosineAmplitude > 0
            ? Math.Acos(Math.Clamp((centerX - CosineMiddle) / CosineAmplitude, -1, 1))
            : Math.PI / 2;

    /// <summary>
    /// 往返开启且行程非零时，纸面中心必须落在往返范围内：余弦分配自 Xc 起止，Xc 在范围外就无法既从
    /// Xc 出发又覆盖设定的极值。零行程候选没有相位，不受该约束（其 X 常量由候选本身给定）。
    /// </summary>
    public IReadOnlyList<string> ValidateCenterX(double centerX)
    {
        var errors = new List<string>();
        if (MaxX.Value > MinX.Value && (!double.IsFinite(centerX) || centerX < MinX.Value || centerX > MaxX.Value))
            errors.Add($"X 往返自纸面中心开始并回到纸面中心：Xc（{centerX:F2} mm）必须落在 X 往返范围" +
                $"（{MinX.Value:F2}–{MaxX.Value:F2} mm）内，或关闭 X 往返。");
        return errors;
    }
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
    /// <summary>
    /// 曲线保真：对有源几何的圆、圆弧、椭圆与样条按曲率连续限速，并在真实曲线接缝达到切向转角范围时
    /// 零速通过；平滑曲线内部不停点。普通无来源折线不自动拟合为曲线，也不因此得到曲率限速。
    /// </summary>
    public bool PreserveCurves { get; init; }
    /// <summary>
    /// 直线／曲线切换零速：同一连续亮光笔画中，直线与曲线双向切换的真实源几何交界处前后都为零速，
    /// 相切连接也生效。独立于另外两个保真开关，任意组合下可单独开启。默认关闭。
    /// </summary>
    public bool StopAtLineCurveTransition { get; init; }
    /// <summary>
    /// 两直线转角范围下限（°，行进方向转角：直行 0、直角 90、掉头 180）。与上限一起筛选哪些真实
    /// 直线转角零速衔接；仅受 <see cref="PreserveCorners"/> 与既有最小直线长度条件约束。默认 10°。
    /// </summary>
    public double CornerStopMinAngleDegrees { get; init; } = DefaultCornerStopMinAngleDegrees;
    /// <summary>两直线转角范围上限（°）。默认 180°（覆盖大角度转向）。</summary>
    public double CornerStopMaxAngleDegrees { get; init; } = DefaultCornerStopMaxAngleDegrees;
    /// <summary>
    /// 两曲线接缝切向转角范围下限（°，比较上一曲线末端与下一曲线起端沿行进方向的单位切向量）。
    /// 仅受 <see cref="PreserveCurves"/> 约束，不使用直线长度阈值。默认 5°。
    /// </summary>
    public double CurveJoinStopMinAngleDegrees { get; init; } = DefaultCurveJoinStopMinAngleDegrees;
    /// <summary>两曲线接缝切向转角范围上限（°）。默认 180°。</summary>
    public double CurveJoinStopMaxAngleDegrees { get; init; } = DefaultCurveJoinStopMaxAngleDegrees;

    public const double DefaultCornerStopMinAngleDegrees = 10;
    public const double DefaultCornerStopMaxAngleDegrees = 180;
    public const double DefaultCurveJoinStopMinAngleDegrees = 5;
    public const double DefaultCurveJoinStopMaxAngleDegrees = 180;
    /// <summary>角度比较的统一数值容差（°）：与长度阈值、毫米容差严格区分，不扩大为平滑区。</summary>
    public const double AngleToleranceDegrees = 1e-6;

    /// <summary>
    /// 尖角保真的最小直线长度（纸面 mm）：只有转角两侧的直线都超过该长度才在该转角零速衔接。
    /// 导入折线、离散样条弦这类微段组合若逐点停车，现场看到的是接连的中间停顿，这类短直线转角
    /// 按普通转角速度连续通过。长度按同向共线细分段累计的整条直线计算，不按执行细分段计算。
    /// 0 表示不设下限（所有真实转角零速，兼容旧行为）。
    /// </summary>
    public double CornerFidelityMinLineLengthMm { get; init; }
    /// <summary>已知曲线的纸面向心加速度限值。null 表示不做向心限速（兼容旧配方的显式关闭语义）。</summary>
    public double? CurveCentripetalAccelerationMmPerSecondSquared { get; init; }

    /// <summary>
    /// 生效的向心加速度上限：null 沿用原转角加减速度，兼容旧配方（旧代码里缺字段就是走这个兜底）。
    /// </summary>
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

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Version) || !double.IsFinite(DrawingSpeedMmPerSecond) || !double.IsFinite(SegmentToleranceMm) ||
            !double.IsFinite(CornerAccelerationMmPerSecondSquared) || DrawingSpeedMmPerSecond <= 0 || SegmentToleranceMm <= 0 ||
            CornerAccelerationMmPerSecondSquared <= 0 ||
            (CurveCentripetalAccelerationMmPerSecondSquared is double curveAcceleration &&
                (!double.IsFinite(curveAcceleration) || curveAcceleration <= 0)) ||
            (CurveSpeedMmPerSecond is double curveSpeed && (!double.IsFinite(curveSpeed) || curveSpeed <= 0)) ||
            (RapidSpeedMmPerSecond is double rapidSpeed && (!double.IsFinite(rapidSpeed) || rapidSpeed <= 0)) ||
            !double.IsFinite(RapidApproachDistanceMm) || RapidApproachDistanceMm < 0 ||
            !double.IsFinite(CornerFidelityMinLineLengthMm) || CornerFidelityMinLineLengthMm < 0 ||
            (StandbySpeedMmPerSecond is double standbySpeed && (!double.IsFinite(standbySpeed) || standbySpeed <= 0)) ||
            !double.IsFinite(MaxSegmentLengthMm) || MaxSegmentLengthMm <= 0 || EffectiveBufferCapacity is < 2 or > 512 ||
            LaserOnDelayMs is < 0 or > MaxLaserDelayMs || LaserOffDelayMs is < 0 or > MaxLaserDelayMs)
            errors.Add("配方参数无效。");
        ValidateAngleRange(errors, "两直线转角范围", CornerStopMinAngleDegrees, CornerStopMaxAngleDegrees);
        ValidateAngleRange(errors, "两曲线接缝切向转角范围", CurveJoinStopMinAngleDegrees, CurveJoinStopMaxAngleDegrees);
        return errors;
    }

    /// <summary>
    /// 夹角范围必须满足 0 ≤ 下限 ≤ 上限 ≤ 180，且拒绝 NaN、无穷与颠倒范围（不静默交换或截断）。
    /// 下限 = 上限 = 0 是合法的显式「取消该范围停点」：0° 方向连续点始终不因该规则停车。
    /// </summary>
    private static void ValidateAngleRange(List<string> errors, string name, double minimum, double maximum)
    {
        if (!double.IsFinite(minimum) || !double.IsFinite(maximum) || minimum < 0 || maximum > 180)
            errors.Add($"{name}必须是 0–180 的有限数值。");
        else if (minimum > maximum)
            errors.Add($"{name}的下限不能大于上限（{minimum:F4}° > {maximum:F4}°）。");
    }
}
