using System.Security.Cryptography;
using System.Text;

namespace LaserDrawing.Domain;

public enum LaserGate { Off, On }

/// <summary>规划失败的类别：供自动次数选择区分"与次数无关的输入错误"与"候选可行性失败"。</summary>
public enum PlanningFailureCategory
{
    /// <summary>参数非法、几何/容量约束与次数无关等输入错误；不应随候选次数重试。</summary>
    InvalidInput,
    /// <summary>与轨迹分配相关的可达性、细分、点数上限或缓冲拆分失败。</summary>
    TrajectoryInfeasible,
    /// <summary>即使同步降速也无法满足 X 轴动态参数。</summary>
    DynamicInfeasible
}

/// <summary>
/// 带类别的规划失败。继承 <see cref="InvalidOperationException"/> 以保持既有 catch 与测试兼容；
/// 自动次数选择按类别决定重试较少次数还是直接失败，不依据异常消息文本判断。
/// </summary>
public sealed class PlanningException(string? message, PlanningFailureCategory category) : InvalidOperationException(message)
{
    public PlanningFailureCategory Category { get; } = category;
}

/// <summary>Per-segment ZMotion SP speeds in the controller's three-axis interpolation-vector units.</summary>
public sealed record SegmentSpeedProfile(double CruiseSpeed, double StartSpeed, double EndSpeed, double? Acceleration = null)
{
    public bool IsValid => double.IsFinite(CruiseSpeed) && double.IsFinite(StartSpeed) && double.IsFinite(EndSpeed) &&
        CruiseSpeed > 0 && StartSpeed >= 0 && EndSpeed >= 0 && StartSpeed <= CruiseSpeed && EndSpeed <= CruiseSpeed &&
        (Acceleration is null || double.IsFinite(Acceleration.Value) && Acceleration.Value > 0);
}

public sealed record MotionCommand(
    AxisPoint Target,
    LaserGate Laser,
    bool IsContourBoundary = false,
    SegmentSpeedProfile? SpeedProfile = null)
{
    /// <summary>
    /// 本条命令引发门控转换时（仅上传层在它前面补发 MOVE_OP 的那次转换），随后插入控制器运动队列的
    /// MOVE_DELAY 毫秒数；0 表示不插入。它只属于"实际开关状态转换"：计划与分块层保证只有门控真正
    /// 变化的命令携带该值，上传层仅在补发 MOVE_OP 的同一判断里下发它。
    /// </summary>
    public int GateDelayMs { get; init; }

    /// <summary>
    /// 关光引入段（Q → P0）的运动命令。引入段与起点的开光事件、首段亮光绘制是同一个连续衔接单元，
    /// 缓冲拆分不得在该单元内插入安全收尾或重新定位命令（见 <see cref="BufferCompiler"/>）。
    /// </summary>
    public bool IsLeadIn { get; init; }
}

/// <summary>本次计划的激光开关等待时间快照（毫秒），规划输入的一部分；0 与无等待行为一致。</summary>
public sealed record LaserGateTiming(int OnDelayMs, int OffDelayMs)
{
    public static LaserGateTiming Zero { get; } = new(0, 0);
    public static LaserGateTiming From(Recipe recipe) => new(recipe.LaserOnDelayMs, recipe.LaserOffDelayMs);
    public bool IsZero => OnDelayMs is 0 && OffDelayMs is 0;
}
public sealed record BufferBlock(int Index, IReadOnlyList<MotionCommand> Commands, string Sha256)
{
    /// <summary>
    /// Number of controller queue instructions: every move plus each queued MOVE_OP transition, plus one
    /// MOVE_DELAY for every transition that carries a non-zero gate delay.  The count must match exactly
    /// what the upload layer issues for the same block.
    /// </summary>
    public int ControllerInstructionCount
    {
        get
        {
            var currentGate = LaserGate.Off;
            float? activeAcceleration = null;
            var count = 0;
            foreach (var command in Commands)
            {
                if (command.Laser != currentGate)
                {
                    count++;
                    if (command.GateDelayMs > 0) count++;
                    currentGate = command.Laser;
                }
                // Keep a local acceleration across adjacent moves that request the same value. Restore the
                // controller profile before an ordinary move and at the end of each independently queued block.
                var requestedAcceleration = command.SpeedProfile?.Acceleration is { } acceleration
                    ? (float?)acceleration : null;
                if (requestedAcceleration != activeAcceleration)
                {
                    count += 2; // queued ACCEL and DECEL changes (or their restoration)
                    activeAcceleration = requestedAcceleration;
                }
                // FORCE_SPEED, STARTMOVE_SPEED and ENDMOVE_SPEED are carried into the motion queue
                // with an SP move. Reserve slots for all three, not only the MOVEABS_SP itself.
                if (command.SpeedProfile is not null) count += 3;
                count++;
            }
            if (activeAcceleration is not null) count += 2;
            return count;
        }
    }

    public bool IsValid(int capacity) =>
        Commands.Count > 1 && ControllerInstructionCount <= capacity &&
        Commands[0].Laser == LaserGate.Off && Commands[^1].Laser == LaserGate.Off &&
        Commands.All(command => command.Laser is LaserGate.Off or LaserGate.On &&
            double.IsFinite(command.Target.X.Value) && double.IsFinite(command.Target.A.Value) && double.IsFinite(command.Target.B.Value) &&
            (command.SpeedProfile is null || command.SpeedProfile.IsValid));
}

public sealed record ArtworkPlanProvenance(string? SourceSha256, double LayoutScale,
    double CadErrorBoundMm, double ProjectionToleranceMm, double RequestedToleranceMm);

/// <summary>
/// 计划中 X 往返的可追溯摘要：实际计划 X 范围、往返次数、整图累计绘制长度，以及曲线起点/终点所在的
/// 纸面中心 Xc（绘图自 Xc 出发并回到 Xc，极值才是 MinX/MaxX）。
/// SpeedScale 保留为旧快照兼容字段，新的规划始终为 1；局部动态限速记录在逐段速度配置中。
/// </summary>
public sealed record XReciprocationPlanInfo(
    double MinX, double MaxX, int RoundTrips, double TotalDrawingLengthMm, double SpeedScale = 1.0,
    XRoundTripCountMode Mode = XRoundTripCountMode.Manual, double CenterX = 0)
{
    public static XReciprocationPlanInfo From(XReciprocationSettings settings, double centerX, double totalDrawingLengthMm,
        double speedScale) =>
        new(settings.MinX.Value, settings.MaxX.Value, settings.RoundTrips, totalDrawingLengthMm, speedScale,
            settings.CountMode, centerX);
}

/// <summary>局部动态限速的可追溯摘要；null 表示本计划没有任何亮光段被局部收紧。</summary>
public sealed record LocalDynamicSlowdownInfo(int LimitedSegmentCount, string Reason);

/// <summary>
/// 关光引入摘要：过渡距离、笔划数、引入段自身耗时与几何身份。引入时间不计入有效绘图时长，
/// 但必须反映到用户可见的本次预计耗时；几何身份与算法版本进入计划哈希。
/// </summary>
public sealed record LeadInPlanInfo(
    int AlgorithmVersion, double DistanceMm, int StrokeCount, int SegmentCount, double Seconds,
    string GeometryIdentity)
{
    /// <summary>无引入（过渡距离为 0 或未启用）时的空摘要。</summary>
    public static LeadInPlanInfo None { get; } = new(SourceCurve.AlgorithmVersion, 0, 0, 0, 0, "leadin-disabled");
}

public sealed record PlanSnapshot(string Id, string Hash, IReadOnlyList<BufferBlock> Blocks, TimeSpan EstimatedDuration)
{
    public DrawingSpeedPriorityInfo? DrawingSpeedPriority { get; init; }
    public LocalDynamicSlowdownInfo? LocalDynamicSlowdown { get; init; }
    public ArtworkPlanProvenance? ArtworkProvenance { get; init; }

    /// <summary>规划本计划时使用的激光开关等待时间；预检用它拒绝与当前配方不一致的过期计划。</summary>
    public LaserGateTiming LaserTiming { get; init; } = LaserGateTiming.Zero;
    public bool PreserveCorners { get; init; }

    /// <summary>规划本计划时生效的尖角保真最小直线长度；预检用它拒绝与当前配方不一致的过期计划。</summary>
    public double CornerFidelityMinLineLengthMm { get; init; }

    /// <summary>规划本计划时生效的曲线保真开关；预检用它拒绝与当前配方不一致的过期计划。</summary>
    public bool PreserveCurves { get; init; }

    /// <summary>规划本计划时生效的「直线／曲线切换零速」开关；预检用它拒绝与当前配方不一致的过期计划。</summary>
    public bool StopAtLineCurveTransition { get; init; }

    /// <summary>规划本计划时生效的两直线转角范围（°）；边界或开关变化必须让旧预检失效。</summary>
    public double CornerStopMinAngleDegrees { get; init; } = Recipe.DefaultCornerStopMinAngleDegrees;
    public double CornerStopMaxAngleDegrees { get; init; } = Recipe.DefaultCornerStopMaxAngleDegrees;

    /// <summary>规划本计划时生效的两曲线接缝切向转角范围（°）。</summary>
    public double CurveJoinStopMinAngleDegrees { get; init; } = Recipe.DefaultCurveJoinStopMinAngleDegrees;
    public double CurveJoinStopMaxAngleDegrees { get; init; } = Recipe.DefaultCurveJoinStopMaxAngleDegrees;

    /// <summary>
    /// 曲线保真诊断：开关有效值、覆盖的曲线类型、未知来源段数、曲率限速段数、接缝/切换/转角零速结点数
    /// 与纸面计划速度范围。<see cref="Planning.CurveFidelityPlanInfo.Note"/> 明确「规划零速」不等于
    /// 轴已实际到位，也不构成光斑精度保证。
    /// </summary>
    public CurveFidelityPlanInfo? CurveFidelity { get; init; }

    /// <summary>
    /// 最终计划中按源几何曲率限速的绘制段数。用于验收与诊断区分「曲率限速」与「按直线速度通过」。
    /// </summary>
    public int CurvatureLimitedSegmentCount => CurveFidelity?.CurvatureLimitedSegmentCount ?? 0;

    /// <summary>X 往返摘要；null 表示本次计划未启用往返（X 固定为 Xc 的兼容路径）。</summary>
    public XReciprocationPlanInfo? XReciprocation { get; init; }

    /// <summary>
    /// 有效绘图时长（秒）：只累计实际绘制段的加减速、转角影响与闭合边，不含准备/收尾空移、
    /// 轮廓间关光空移与开关光等待。自动次数选择用它作为 T0/TN；与 <see cref="EstimatedDuration"/>
    /// （另含门控等待）明确区分。结点速度指令不变，只有梯形加减速的成形来源不同：
    /// <see cref="EstimatedWithControllerDynamics"/> 为真时按控制器基准轴 ACCEL 估计，否则按配方加速度。
    /// </summary>
    public double EffectiveDrawingSeconds { get; init; }

    /// <summary>
    /// 有效绘图时长是否按控制器轴动态参数（插补基准轴 X 的 ACCEL 与 SRAMP）估计。为假表示当时没有
    /// 可用的控制器动态参数，估时沿用了配方转角加速度的纯梯形模型（偏保守，SP 段内实际峰值速度会更高）。
    /// </summary>
    public bool EstimatedWithControllerDynamics { get; init; }

    /// <summary>自动次数选择结果；null 表示手动次数或往返关闭。</summary>
    public XRoundTripAutoSelection? AutoSelection { get; init; }

    /// <summary>关光引入摘要；null 表示本次计划未启用引入（过渡距离为 0）。</summary>
    public LeadInPlanInfo? LeadIn { get; init; }

    /// <summary>
    /// Final paper-space points whose inverse-kinematic axis targets are executed.  Each contour includes its
    /// first point and every accepted segment endpoint, so a closed contour includes the repeated closing point.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<PaperPoint>> ExecutionContours { get; init; } = [];

    public int ExecutionPointCount => ExecutionContours.Sum(contour => contour.Count);
}

public interface IKinematicsModel
{
    string ModelVersion { get; }
    KinematicsResult<AxisPoint> Inverse(PaperPoint point, AxisPoint? previous);
    KinematicsResult<PaperPoint> Forward(AxisPoint axes);
}

/// <summary>Kinematics whose projection depends on the current calibrated paper plane.</summary>
public interface IPaperSetupKinematicsModel : IKinematicsModel
{
    KinematicsResult<AxisPoint> Inverse(PaperPoint point, PaperSetup setup, AxisPoint? previous);
    KinematicsResult<PaperPoint> Forward(AxisPoint axes, PaperSetup setup);
}

/// <summary>
/// 逆解入口的 X 扩展：为纸面点在“指定 X 轴坐标”下求 A、B。纸面中心的几何定义仍使用 Xc，
/// 不得以当前 X 替代 Xc；previous 只作为 A、B 连续解的初值。X 往返绘图依赖该入口；
/// 不支持的模型（如演示映射）在开启往返时必须显式报错，而不是静默退回固定 X。
/// </summary>
public interface IXSpecifiedKinematicsModel
{
    KinematicsResult<AxisPoint> InverseAtX(PaperPoint point, PaperSetup setup, double xMillimeters, AxisPoint? previous);
}

public sealed record KinematicsResult<T>(T? Value, string? Error)
{
    public bool IsSuccess => Error is null && Value is not null;
    public static KinematicsResult<T> Success(T value) => new(value, null);
    public static KinematicsResult<T> Failure(string error) => new(default, error);
}

/// <summary>Test-only deterministic mapping. Production composition must use <see cref="CalibratedKinematicsModel"/>.</summary>
public sealed class DemoKinematicsModel(SoftLimits limits) : IKinematicsModel
{
    public string ModelVersion => "demo-dh-v1";

    public KinematicsResult<AxisPoint> Inverse(PaperPoint point, AxisPoint? previous)
    {
        var axes = new AxisPoint(new Millimeters(point.U.Value * .15), new Degrees(point.V.Value / 10), new Degrees(0));
        return limits.Contains(axes) ? KinematicsResult<AxisPoint>.Success(axes) : KinematicsResult<AxisPoint>.Failure("纸面点不可达或超出软限位。");
    }

    public KinematicsResult<PaperPoint> Forward(AxisPoint axes) =>
        limits.Contains(axes)
            ? KinematicsResult<PaperPoint>.Success(new(new Millimeters(axes.X.Value / .15), new Millimeters(axes.A.Value * 10)))
            : KinematicsResult<PaperPoint>.Failure("轴坐标超出软限位。");
}

/// <summary>Geometry of the X translation, A azimuth, B elevation and laser installation.</summary>
public sealed record KinematicCalibration(
    string Version,
    int SchemaVersion = 0,
    double LaserOffsetX = 0,
    double LaserOffsetY = 0,
    double LaserOffsetZ = 0,
    double LaserYawDegrees = 0,
    double LaserPitchDegrees = 0,
    double LaserRollDegrees = 0,
    double AxisOffsetX = 0,
    double AxisOffsetY = 0,
    double AxisOffsetZ = 0,
    double AxisOrthogonalityErrorDegrees = 0,
    double LaserBaselineOffsetMm = 0,
    double AZeroDegrees = 0,
    double BZeroDegrees = 0,
    double PaperDistanceCorrectionMm = 0)
{
    public const double LaserBaselineToleranceMm = 0.25;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Version)) throw new InvalidOperationException("缺少机构标定版本。" );
        if (SchemaVersion != 2) throw new InvalidOperationException("机构标定必须使用 ray-plane-v2 结构模型；旧仿射标定不能直接用于真实运动。" );
        var values = new[] { LaserOffsetX, LaserOffsetY, LaserOffsetZ, LaserYawDegrees, LaserPitchDegrees, LaserRollDegrees,
            AxisOffsetX, AxisOffsetY, AxisOffsetZ, AxisOrthogonalityErrorDegrees, LaserBaselineOffsetMm,
            AZeroDegrees, BZeroDegrees, PaperDistanceCorrectionMm };
        if (values.Any(value => !double.IsFinite(value))) throw new InvalidOperationException("机构标定包含无效数值。" );
        if (Math.Abs(LaserBaselineOffsetMm) > LaserBaselineToleranceMm)
            throw new InvalidOperationException($"激光中心与 B 轴基准面回差 |δLB| 必须不大于 {LaserBaselineToleranceMm:F2} mm。" );
        if (Math.Abs(AxisOrthogonalityErrorDegrees) >= 5)
            throw new InvalidOperationException("A/B 轴垂直度误差 εAB 必须小于 5°。" );
    }
}

public sealed class CalibratedKinematicsModel(KinematicCalibration calibration, Func<SoftLimits> limitsProvider) :
    IPaperSetupKinematicsModel, IXSpecifiedKinematicsModel
{
    /// <summary>Fixed-limit construction for tests and single-shot tooling.</summary>
    public CalibratedKinematicsModel(KinematicCalibration calibration, SoftLimits limits) : this(calibration, () => limits) { }

    public string ModelVersion => calibration.Version;
    private static readonly PaperSetup NominalSetup = new(new(1000), new(0), new(800), new(600), new(0), new(0), "nominal");

    /// <summary>Limits are read per solve: they come from the controller and may change between plans.</summary>
    private SoftLimits Limits => limitsProvider();

    private static string DescribeLimits(SoftLimits limits) =>
        $"X {limits.XMin.Value:F2}~{limits.XMax.Value:F2} mm、A {limits.AMin.Value:F2}~{limits.AMax.Value:F2}°、B {limits.BMin.Value:F2}~{limits.BMax.Value:F2}°";

    public KinematicsResult<AxisPoint> Inverse(PaperPoint point, AxisPoint? previous) => Inverse(point, NominalSetup, previous);

    public KinematicsResult<AxisPoint> Inverse(PaperPoint point, PaperSetup setup, AxisPoint? previous) =>
        InverseAtX(point, setup, setup.CenterX.Value, previous);

    public KinematicsResult<AxisPoint> InverseAtX(PaperPoint point, PaperSetup setup, double x, AxisPoint? previous)
    {
        try
        {
            calibration.Validate();
            if (setup.Validate().Count != 0) return KinematicsResult<AxisPoint>.Failure("纸面参数无效，无法执行结构逆解。" );
            if (!double.IsFinite(x)) return KinematicsResult<AxisPoint>.Failure("指定的 X 轴坐标必须为有限数值。" );
            var distance = setup.CorrectedDistance.Value;
            // 初值按激光当前 X 世界坐标到目标点的水平偏移估计；纸面平面与法向仍由 Xc 处的基准射线定义。
            // 纸面 V 自零位光斑落点起量，B 初值按 V 相对落点的抬角估计。
            var du = point.U.Value - x;
            var dv = point.V.Value;
            var a = previous?.A.Value ?? RadiansToDegrees(Math.Atan2(du, distance));
            var b = previous?.B.Value ?? RadiansToDegrees(Math.Atan2(dv, Math.Sqrt(distance * distance + du * du)));

            const double derivativeStep = 1e-4;
            for (var iteration = 0; iteration < 30; iteration++)
            {
                var currentAxes = new AxisPoint(new(x), new(a), new(b));
                var projected = Project(currentAxes, setup);
                if (!projected.IsSuccess) return KinematicsResult<AxisPoint>.Failure(projected.Error!);
                var eu = projected.Value!.U.Value - point.U.Value;
                var ev = projected.Value.V.Value - point.V.Value;
                // 规划器保留 >1e-9 mm 的纸面段；逆解必须比该阈值更精确，否则以上一点
                // 为初值时会吞掉微短段，随后产生纸面有长度、三轴位移却为零的插补命令。
                if (Math.Sqrt(eu * eu + ev * ev) <= 1e-10)
                {
                    var limits = Limits;
                    return limits.Contains(currentAxes)
                        ? KinematicsResult<AxisPoint>.Success(currentAxes)
                        : KinematicsResult<AxisPoint>.Failure($"纸面点结构逆解后超出软限位（{DescribeLimits(limits)}）。");
                }

                var pa = Project(new(new(x), new(a + derivativeStep), new(b)), setup);
                var pb = Project(new(new(x), new(a), new(b + derivativeStep)), setup);
                if (!pa.IsSuccess || !pb.IsSuccess) return KinematicsResult<AxisPoint>.Failure("结构逆解在纸面附近失去有效投影。" );
                var j11 = (pa.Value!.U.Value - projected.Value.U.Value) / derivativeStep;
                var j21 = (pa.Value.V.Value - projected.Value.V.Value) / derivativeStep;
                var j12 = (pb.Value!.U.Value - projected.Value.U.Value) / derivativeStep;
                var j22 = (pb.Value.V.Value - projected.Value.V.Value) / derivativeStep;
                var determinant = j11 * j22 - j12 * j21;
                if (Math.Abs(determinant) < 1e-10) return KinematicsResult<AxisPoint>.Failure("结构逆解雅可比矩阵奇异，目标点不可达。" );
                var da = (-eu * j22 + j12 * ev) / determinant;
                var db = (j21 * eu - j11 * ev) / determinant;
                a += Math.Clamp(da, -5, 5);
                b += Math.Clamp(db, -5, 5);
            }
            return KinematicsResult<AxisPoint>.Failure("结构逆解未收敛，目标点不可达。" );
        }
        catch (InvalidOperationException ex) { return KinematicsResult<AxisPoint>.Failure(ex.Message); }
    }

    public KinematicsResult<PaperPoint> Forward(AxisPoint axes) => Forward(axes, NominalSetup);

    public KinematicsResult<PaperPoint> Forward(AxisPoint axes, PaperSetup setup)
    {
        try
        {
            calibration.Validate();
            var limits = Limits;
            if (!limits.Contains(axes)) return KinematicsResult<PaperPoint>.Failure($"轴坐标超出软限位（{DescribeLimits(limits)}）。");
            if (setup.Validate().Count != 0) return KinematicsResult<PaperPoint>.Failure("纸面参数无效，无法执行结构正解。" );
            return Project(axes, setup);
        }
        catch (InvalidOperationException ex) { return KinematicsResult<PaperPoint>.Failure(ex.Message); }
    }

    private KinematicsResult<PaperPoint> Project(AxisPoint axes, PaperSetup setup)
    {
        var ray = Ray(axes);
        var referenceRay = Ray(new(new(setup.CenterX.Value), new(0), new(0)));
        var normal = referenceRay.Direction;
        var paperCenter = referenceRay.Origin + normal * setup.CorrectedDistance.Value;
        var denominator = Dot(ray.Direction, normal);
        if (denominator <= 1e-10) return KinematicsResult<PaperPoint>.Failure("激光方向背离或平行于标定纸面。" );
        var travel = Dot(paperCenter + ray.Origin * -1, normal) / denominator;
        if (!double.IsFinite(travel) || travel <= 0) return KinematicsResult<PaperPoint>.Failure("激光射线无法与前方标定纸面相交。" );
        var hit = ray.Origin + ray.Direction * travel;
        var worldX = new Vector3(1, 0, 0);
        var paperU = Normalize(worldX + normal * -Dot(worldX, normal));
        var paperV = Cross(paperU, normal);
        var delta = hit + paperCenter * -1;
        // 纸面 V 自零位光斑落点起量（落点 V=0）：ΔZ 因此成为打印区域中心的真实高度偏移，
        // 纸面中心 (Xc, ΔZ) 需要俯仰 B≈atan2(ΔZ, Dcorr) 才能照准，而不是固定 B=0。
        return KinematicsResult<PaperPoint>.Success(new(
            new(setup.CenterX.Value + Dot(delta, paperU)),
            new(Dot(delta, paperV))));
    }

    private Ray3 Ray(AxisPoint axes)
    {
        var a = DegreesToRadians(axes.A.Value + calibration.AZeroDegrees);
        var b = DegreesToRadians(axes.B.Value + calibration.BZeroDegrees);
        var epsilon = DegreesToRadians(calibration.AxisOrthogonalityErrorDegrees);
        var bAxis = new Vector3(Math.Cos(epsilon), 0, Math.Sin(epsilon));
        var installationDirection = RotateZ(RotateX(RotateY(new(0, 1, 0), DegreesToRadians(calibration.LaserRollDegrees)),
            DegreesToRadians(calibration.LaserPitchDegrees)), -DegreesToRadians(calibration.LaserYawDegrees));
        var direction = RotateZ(RotateAroundAxis(installationDirection, bAxis, b), -a);
        var laserInB = new Vector3(calibration.LaserOffsetX + calibration.LaserBaselineOffsetMm,
            calibration.LaserOffsetY, calibration.LaserOffsetZ);
        var axisOffset = new Vector3(calibration.AxisOffsetX, calibration.AxisOffsetY, calibration.AxisOffsetZ);
        var origin = new Vector3(axes.X.Value, 0, 0) + RotateZ(axisOffset + RotateAroundAxis(laserInB, bAxis, b), -a);
        return new(origin, Normalize(direction));
    }

    private static double DegreesToRadians(double value) => value * Math.PI / 180;
    private static double RadiansToDegrees(double value) => value * 180 / Math.PI;
    private static Vector3 RotateX(Vector3 value, double angle) => new(value.X, value.Y * Math.Cos(angle) - value.Z * Math.Sin(angle), value.Y * Math.Sin(angle) + value.Z * Math.Cos(angle));
    private static Vector3 RotateY(Vector3 value, double angle) => new(value.X * Math.Cos(angle) + value.Z * Math.Sin(angle), value.Y, -value.X * Math.Sin(angle) + value.Z * Math.Cos(angle));
    private static Vector3 RotateZ(Vector3 value, double angle) => new(value.X * Math.Cos(angle) - value.Y * Math.Sin(angle), value.X * Math.Sin(angle) + value.Y * Math.Cos(angle), value.Z);
    private static Vector3 RotateAroundAxis(Vector3 value, Vector3 axis, double angle) =>
        value * Math.Cos(angle) + Cross(axis, value) * Math.Sin(angle) + axis * (Dot(axis, value) * (1 - Math.Cos(angle)));
    private static double Dot(Vector3 left, Vector3 right) => left.X * right.X + left.Y * right.Y + left.Z * right.Z;
    private static Vector3 Cross(Vector3 left, Vector3 right) => new(left.Y * right.Z - left.Z * right.Y, left.Z * right.X - left.X * right.Z, left.X * right.Y - left.Y * right.X);
    private static Vector3 Normalize(Vector3 value)
    {
        var length = Math.Sqrt(Dot(value, value));
        if (!double.IsFinite(length) || length <= 1e-12) throw new InvalidOperationException("机构标定产生了无效的方向向量。" );
        return value * (1 / length);
    }

    private readonly record struct Ray3(Vector3 Origin, Vector3 Direction);

    private readonly record struct Vector3(double X, double Y, double Z)
    {
        public static Vector3 operator +(Vector3 left, Vector3 right) => new(left.X + right.X, left.Y + right.Y, left.Z + right.Z);
        public static Vector3 operator *(Vector3 value, double scale) => new(value.X * scale, value.Y * scale, value.Z * scale);
    }
}

public sealed partial class TrajectoryPlanner(IKinematicsModel kinematics)
{
    /// <summary>
    /// A cancellation-aware upper bound for the inverse-kinematic points in one plan.  This prevents a bad
    /// tolerance or segment-length setting from allocating an unbounded command list while still allowing a
    /// plan to span many controller buffer blocks.
    /// </summary>
    private const int MaximumExecutionPointCount = 100_000;

    public PlanSnapshot Plan(IReadOnlyList<PaperPoint> contour, PaperSetup setup, Recipe recipe, CancellationToken cancellationToken = default)
        => PlanContours([contour], setup, recipe, cancellationToken);

    public PlanSnapshot Plan(IReadOnlyList<PaperPoint> contour, PaperSetup setup, Recipe recipe,
        XReciprocationSettings? xReciprocation, AxisDynamicLimits? dynamicLimits, CancellationToken cancellationToken = default)
        => PlanContours([contour], setup, recipe, xReciprocation, dynamicLimits, cancellationToken);

    /// <summary>Plans each imported contour independently so laser-on motion never bridges separate CAD entities.</summary>
    public PlanSnapshot PlanContours(IReadOnlyList<IReadOnlyList<PaperPoint>> contours, PaperSetup setup, Recipe recipe, CancellationToken cancellationToken = default)
        => PlanContours(contours, setup, recipe, null, null, cancellationToken);

    /// <summary>
    /// Plans with optional X reciprocation. When the settings are enabled, drawing X follows the cosine
    /// allocation over each image's accumulated drawing length while A/B compensate per sampled point;
    /// the travel legs hold the current X, and the standby pose aims at the paper center (B from ΔZ).
    /// When disabled (or null) the plan is the unchanged fixed-X path.  X/A/B dynamic limits affect the drawing
    /// only when one of the two explicit X-reciprocation options is enabled; otherwise they are not a precheck
    /// constraint. Every laser-off travel leg carries an SP profile: contour positioning moves
    /// at the recipe's rapid/approach speed, initial positioning and return to standby at the standby-action speed,
    /// instead of the axes' default speed.
    /// 规划前统一去除重复绘制：往返重描与共线搭接的线段只画一次（见 <see cref="ContourDeduplication"/>），
    /// 各规划分支共用同一份去重后几何。
    /// </summary>
    public PlanSnapshot PlanContours(IReadOnlyList<IReadOnlyList<PaperPoint>> contours, PaperSetup setup, Recipe recipe,
        XReciprocationSettings? xReciprocation, AxisDynamicLimits? dynamicLimits, CancellationToken cancellationToken = default)
    {
        if (contours.Count == 0 || contours.Any(contour => contour.Count < 2))
            throw new PlanningException("每个轨迹轮廓至少需要两个点。", PlanningFailureCategory.InvalidInput);
        // 连续通过起点开光要求开光等待为 0：引入段末段与首个亮光段之间不允许插入 MOVE_DELAY，
        // 否则控制器会按等待时长停顿。这里明确拒绝并给出两种可选操作，不静默清零配置。
        if (recipe.RapidApproachDistanceMm > 0 && recipe.LaserOnDelayMs > 0)
            throw new PlanningException(
                "连续引入与起点开光等待冲突：请将开光等待设为 0，或将过渡距离设为 0 使用原流程。",
                PlanningFailureCategory.InvalidInput);
        contours = ContourDeduplication.RemoveRepeatedDrawing(contours, cancellationToken);
        if (contours.Count == 0)
            throw new PlanningException("轨迹去除重复绘制后没有剩余可绘制的线段。", PlanningFailureCategory.InvalidInput);
        if (xReciprocation is { PrioritizeDrawingSpeed: true })
            return PlanSpeedPriority(contours, setup, recipe, xReciprocation, dynamicLimits, cancellationToken);
        if (xReciprocation is not { Enabled: true })
        {
            if (xReciprocation is not { LocalDynamicSlowdown: true })
                return PlanFixedX(contours, setup, recipe, dynamicLimits, cancellationToken);
            var fixedX = xReciprocation with
            {
                Enabled = true, MinX = setup.CenterX, MaxX = setup.CenterX, RoundTrips = 1,
                CountMode = XRoundTripCountMode.Manual, AutoStrategy = null, AllowStationaryCandidate = true
            };
            var locallyLimited = PlanReciprocated(contours, setup, recipe, fixedX, dynamicLimits, cancellationToken,
                estimationLimits: dynamicLimits);
            // The X feature remains disabled from the operator's perspective; only its local three-axis limiter ran.
            return locallyLimited with { XReciprocation = null };
        }
        return xReciprocation.CountMode is XRoundTripCountMode.Auto
            ? PlanReciprocatedAuto(contours, setup, recipe, xReciprocation, dynamicLimits, cancellationToken)
            : PlanReciprocated(contours, setup, recipe, xReciprocation, dynamicLimits, cancellationToken,
                estimationLimits: dynamicLimits);
    }

    /// <summary>
    /// 自动次数选择：先规划固定 X=Xc 的基准计划得到基础有效绘图时长 T0，再由
    /// <see cref="XRoundTripAutoSelector"/> 从初选候选向下逐次调用完整往返规划器核验，
    /// 选定的候选计划被原样冻结返回（不重新规划）。动态选项关闭时，候选只按目标周期和几何选择；
    /// 不要求设备动态参数。局部限速开启时，每个候选再按完整三轴参数核验。
    /// </summary>
    private PlanSnapshot PlanReciprocatedAuto(IReadOnlyList<IReadOnlyList<PaperPoint>> contours, PaperSetup setup, Recipe recipe,
        XReciprocationSettings settings, AxisDynamicLimits? dynamicLimits, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var strategy = settings.AutoStrategy
            ?? throw new PlanningException("自动次数模式缺少自动策略配置。", PlanningFailureCategory.InvalidInput);
        var strategyErrors = strategy.Validate();
        if (strategyErrors.Count > 0)
            throw new PlanningException(string.Join(" ", strategyErrors), PlanningFailureCategory.InvalidInput);
        if (settings.LocalDynamicSlowdown && dynamicLimits is not { IsUsable: true })
            throw new PlanningException("局部动态限速需要可用的 X/A/B 速度与加速度参数，请刷新设备参数。",
                PlanningFailureCategory.InvalidInput);

        PlanSnapshot baseline;
        try
        {
            baseline = PlanFixedX(contours, setup, recipe, dynamicLimits, cancellationToken);
        }
        catch (PlanningException error)
        {
            throw new PlanningException($"无法生成自动次数估时基准：{error.Message}", error.Category);
        }
        // 非规划异常（程序缺陷、IO 等）不被基准失败语义掩盖，原样向上传播；取消亦然。

        cancellationToken.ThrowIfCancellationRequested();
        var initial = (int)Math.Clamp(Math.Floor(baseline.EffectiveDrawingSeconds / strategy.TargetPeriodSeconds + .5),
            strategy.MinRoundTrips, strategy.MaxRoundTrips);
        if (!settings.PrioritizeDrawingSpeed)
        {
            // 两个动态选项关闭、或只有选项二时，都不让完整候选估时反向改变目标周期初选次数。
            var selected = PlanReciprocated(contours, setup, recipe, settings with { RoundTrips = initial }, dynamicLimits,
                cancellationToken, estimationLimits: dynamicLimits);
            return selected with
            {
                AutoSelection = new(strategy, initial, baseline.EffectiveDrawingSeconds, selected.EffectiveDrawingSeconds,
                    selected.EffectiveDrawingSeconds / baseline.EffectiveDrawingSeconds - 1, 1,
                    $"按基准有效绘图 {baseline.EffectiveDrawingSeconds:F1} 秒与目标周期 {strategy.TargetPeriodSeconds:0.#} 秒选定 {initial} 次，保持初选次数。", [])
            };
        }
        var (plan, _) = XRoundTripAutoSelector.Select(baseline, strategy,
            (roundTrips, token) => PlanReciprocated(contours, setup, recipe, settings with { RoundTrips = roundTrips },
                dynamicLimits, token, estimationLimits: dynamicLimits),
            cancellationToken);
        return plan;
    }

    /// <summary>
    /// 固定 X=Xc 的兼容路径。estimationLimits 只影响有效绘图时长的估计基准（有可用的控制器轴动态
    /// 参数时按控制器 ACCEL 成形梯形，否则按配方加速度）；结点速度指令、几何、分块与哈希都不受影响。
    /// </summary>
    private PlanSnapshot PlanFixedX(IReadOnlyList<IReadOnlyList<PaperPoint>> contours, PaperSetup setup, Recipe recipe,
        AxisDynamicLimits? estimationLimits, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var errors = setup.Validate().Concat(recipe.Validate()).ToArray();
        if (errors.Length > 0) throw new PlanningException(string.Join(" ", errors), PlanningFailureCategory.InvalidInput);
        if (contours.Count == 0 || contours.Any(contour => contour.Count < 2))
            throw new PlanningException("每个轨迹轮廓至少需要两个点。", PlanningFailureCategory.InvalidInput);

        var commands = new List<MotionCommand>();
        var executionContours = new List<IReadOnlyList<PaperPoint>>(contours.Count);
        var executionPointCount = 0;
        var laserTiming = LaserGateTiming.From(recipe);
        // 开场从实际当前位置直达首个绘制笔划的过渡点 Q；待机位只用于收尾，仍纳入预检。
        var standby = RequireStandbyPose(setup);
        AxisPoint? previous = null;
        var previousPaper = StandbyPaperPoint(setup);
        var drawingSeconds = 0.0;
        var leadInSeconds = 0.0;
        var leadInSegments = 0;
        var leadInIdentities = new List<string>();
        var curveFidelity = new List<CurveFidelityPlanInfo>();
        var strokeIndex = 0;
        foreach (var contour in contours)
        {
            var contourSegments = new List<PlannedSegment>();
            var executionContour = new List<PaperPoint> { contour[0] };
            EnsureExecutionPointCapacity(ref executionPointCount, cancellationToken);
            var stroke = strokeIndex++;
            var leadIn = BuildLeadIn(contour, recipe, stroke, cancellationToken);
            if (leadIn is not null)
            {
                leadInIdentities.Add(leadIn.Identity);
                // 轮廓间定位到 Q 使用空走速度；开场定位沿用待机动作速度约定。E = Q 时省略零长度定位命令。
                var transitionAxes = Inverse(leadIn.TransitionPoint, setup, previous);
                if (!transitionAxes.IsSuccess)
                    throw new PlanningException($"第 {stroke + 1} 个笔划的关光引入过渡点不可达：{transitionAxes.Error}",
                        PlanningFailureCategory.TrajectoryInfeasible);
                AppendTransitionTo(commands, previousPaper, transitionAxes.Value!, leadIn.TransitionPoint, recipe);
                previous = commands[^1].Target;
                previousPaper = leadIn.TransitionPoint;
                // Q → P0 全程关光，但按正式绘图的采样、逆解、误差与速度规则规划，并与后续亮光段联合前瞻。
                for (var index = 1; index < leadIn.Samples.Count; index++)
                {
                    var sample = leadIn.Samples[index];
                    var result = Inverse(sample.Point, setup, previous);
                    if (!result.IsSuccess)
                        throw new PlanningException($"第 {stroke + 1} 个笔划的关光引入点不可达：{result.Error}",
                            PlanningFailureCategory.TrajectoryInfeasible);
                    AppendSegment(leadIn.Samples[index - 1].Point, sample.Point, previous!, result.Value!, 0, isLeadIn: true);
                    previous = commands[^1].Target;
                    previousPaper = sample.Point;
                }
            }
            for (var index = 0; index < contour.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var point = contour[index];
                if (!double.IsFinite(point.U.Value) || !double.IsFinite(point.V.Value))
                    throw new PlanningException("轨迹坐标必须为有限数值。", PlanningFailureCategory.InvalidInput);
                if (Math.Abs(point.U.Value - setup.CenterX.Value) > setup.Width.Value / 2 + 1e-9 ||
                    Math.Abs(point.V.Value - setup.VerticalOffsetZ.Value) > setup.Height.Value / 2 + 1e-9)
                    throw new PlanningException("轨迹点超出本次纸面打印区域。", PlanningFailureCategory.InvalidInput);
                var result = Inverse(point, setup, previous);
                if (!result.IsSuccess) throw new PlanningException(result.Error, PlanningFailureCategory.TrajectoryInfeasible);
                if (index == 0)
                {
                    // 过渡距离为 0 时保持原行为：直接关光定位到绘制起点。
                    if (leadIn is null)
                        AppendContourApproach(commands, previousPaper, point, result.Value!, contour[1], recipe,
                            (approach, from) => Inverse(approach, setup, from));
                }
                else AppendSegment(contour[index - 1], point, previous!, result.Value!, 0, isLeadIn: false);
                previous = commands[^1].Target;
                previousPaper = point;
            }
            // 轮廓末尾的关光是一次真实门控转换：发出关光信号后先按配置等待，再开始后续空移。
            commands.Add(new(commands[^1].Target, LaserGate.Off, true)
            {
                GateDelayMs = commands[^1].Laser == LaserGate.On ? laserTiming.OffDelayMs : 0
            });
            var strokeSeconds = ApplySpeedProfiles(commands, contourSegments, recipe, estimationLimits);
            drawingSeconds += strokeSeconds.DrawingSeconds;
            leadInSeconds += strokeSeconds.LeadInSeconds;
            curveFidelity.Add(strokeSeconds.CurveFidelity);
            leadInSegments += contourSegments.Count(segment => segment.IsLeadIn);

            void AppendSegment(PaperPoint start, PaperPoint end, AxisPoint startAxes, AxisPoint endAxes, int depth, bool isLeadIn)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Test the controller's axis-space interpolation against the desired paper segment.
                var paperLength = Math.Sqrt(Math.Pow(end.U.Value - start.U.Value, 2) + Math.Pow(end.V.Value - start.V.Value, 2));
                var acceptable = paperLength <= recipe.MaxSegmentLengthMm;
                foreach (var t in new[] { .25, .5, .75 })
                {
                    var axes = new AxisPoint(new(startAxes.X.Value * (1 - t) + endAxes.X.Value * t),
                        new(startAxes.A.Value * (1 - t) + endAxes.A.Value * t),
                        new(startAxes.B.Value * (1 - t) + endAxes.B.Value * t));
                    var projected = Forward(axes, setup);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!projected.IsSuccess) throw new PlanningException(projected.Error, PlanningFailureCategory.TrajectoryInfeasible);
                    var du = projected.Value!.U.Value - (start.U.Value * (1 - t) + end.U.Value * t);
                    var dv = projected.Value.V.Value - (start.V.Value * (1 - t) + end.V.Value * t);
                    if (!double.IsFinite(du) || !double.IsFinite(dv))
                        throw new PlanningException("机构反投影包含无效数值。", PlanningFailureCategory.TrajectoryInfeasible);
                    if (Math.Sqrt(du * du + dv * dv) > recipe.SegmentToleranceMm) acceptable = false;
                }
                if (acceptable)
                {
                    // The buffer compiler later divides this continuous, laser-on contour into independently
                    // safe streaming blocks.  Do not apply a per-block limit here: it would reject valid dense
                    // paths before the streaming coordinator has a chance to replenish the controller queue.
                    EnsureExecutionPointCapacity(ref executionPointCount, cancellationToken);
                    // 只有真正的门控转换（前一条仍是关光）才携带开光等待；连续亮光小线段之间不重复等待。
                    // 引入段全程关光，开光只发生在它的终点 P0 之后的第一条亮光命令上。
                    commands.Add(new(endAxes, isLeadIn ? LaserGate.Off : LaserGate.On)
                    {
                        IsLeadIn = isLeadIn,
                        GateDelayMs = !isLeadIn && commands[^1].Laser == LaserGate.Off ? laserTiming.OnDelayMs : 0
                    });
                    contourSegments.Add(new PlannedSegment(commands.Count - 1, start, end, startAxes, endAxes)
                    {
                        IsLeadIn = isLeadIn
                    });
                    if (!isLeadIn) executionContour.Add(end);
                    return;
                }
                if (depth >= 16) throw new PlanningException("轨迹细分达到上限，仍无法满足纸面投影容差。", PlanningFailureCategory.TrajectoryInfeasible);
                // 细分中点必须完整继承源曲线身份与参数（见 LerpPoint）：只继承半径会让曲线保真
                // 在错误的参数区间上求曲率上界与接缝切线。
                var middle = LerpPoint(start, end, 0.5);
                var inverse = Inverse(middle, setup, startAxes);
                if (!inverse.IsSuccess) throw new PlanningException(inverse.Error, PlanningFailureCategory.TrajectoryInfeasible);
                AppendSegment(start, middle, startAxes, inverse.Value!, depth + 1, isLeadIn);
                // Recompute the endpoint using the chosen midpoint branch for continuous IK models.
                var final = Inverse(end, setup, commands[^1].Target);
                if (!final.IsSuccess) throw new PlanningException(final.Error, PlanningFailureCategory.TrajectoryInfeasible);
                AppendSegment(middle, end, commands[^1].Target, final.Value!, depth + 1, isLeadIn);
            }
            executionContours.Add(executionContour.ToArray());
        }
        // 收尾空移并入最后一块：保留轮廓的关闭命令，再补一条回待机的空移，由它承担块边界。缓冲块必须以
        // TTL 关闭开始和结束，且不允许只剩一个命令的尾块，所以边界标记随空移腿一起后移。
        // 回待机腿的纸面几何已知：光点按待机动作速度从最后一个轨迹点滑回纸面中心。
        commands[^1] = commands[^1] with { IsContourBoundary = false };
        commands.Add(new MotionCommand(standby, LaserGate.Off, IsContourBoundary: true,
            SpeedProfile: TravelProfile(commands[^1].Target, standby, previousPaper, StandbyPaperPoint(setup),
                recipe.EffectiveStandbySpeedMmPerSecond)));
        cancellationToken.ThrowIfCancellationRequested();
        var compiler = new BufferCompiler();
        var blocks = compiler.Compile(commands, recipe.EffectiveBufferCapacity, laserTiming);
        var leadInInfo = BuildLeadInInfo(recipe, contours.Count, leadInSegments, leadInSeconds, leadInIdentities);
        // Include the planning inputs: identical points with a different recipe are a different plan.
        var material = System.Text.Json.JsonSerializer.Serialize(new
        {
            setup, recipe, kinematics.ModelVersion, LeadIn = leadInInfo, Blocks = blocks.Select(x => x.Sha256).ToArray()
        });
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
        if (!double.IsFinite(drawingSeconds) || drawingSeconds <= 0 || drawingSeconds >= TimeSpan.MaxValue.TotalSeconds)
            throw new PlanningException("轨迹长度或理论绘制时长超出有效范围。", PlanningFailureCategory.TrajectoryInfeasible);
        if (!double.IsFinite(leadInSeconds) || leadInSeconds < 0)
            throw new PlanningException("关光引入时长超出有效范围。", PlanningFailureCategory.TrajectoryInfeasible);
        cancellationToken.ThrowIfCancellationRequested();
        return new PlanSnapshot(Guid.NewGuid().ToString("N"), hash, blocks,
            TimeSpan.FromSeconds(drawingSeconds + leadInSeconds + GateDelaySeconds(blocks)))
        {
            ExecutionContours = executionContours.ToArray(),
            EffectiveDrawingSeconds = drawingSeconds,
            EstimatedWithControllerDynamics = estimationLimits is { IsXUsable: true },
            LaserTiming = laserTiming,
            PreserveCorners = recipe.PreserveCorners,
            PreserveCurves = recipe.PreserveCurves,
            StopAtLineCurveTransition = recipe.StopAtLineCurveTransition,
            CornerStopMinAngleDegrees = recipe.CornerStopMinAngleDegrees,
            CornerStopMaxAngleDegrees = recipe.CornerStopMaxAngleDegrees,
            CurveJoinStopMinAngleDegrees = recipe.CurveJoinStopMinAngleDegrees,
            CurveJoinStopMaxAngleDegrees = recipe.CurveJoinStopMaxAngleDegrees,
            CornerFidelityMinLineLengthMm = recipe.CornerFidelityMinLineLengthMm,
            CurveFidelity = CurveFidelityPlanner.Combine(curveFidelity),
            LeadIn = leadInInfo
        };
    }

    /// <summary>
    /// 关光引入摘要：过渡距离为 0 时返回 null（完全关闭新引入）。几何身份由各笔划首段来源的
    /// 几何身份汇总而成，与算法版本一起进入计划哈希，因此改图元方向、参数或缓存都会让旧预检失效。
    /// </summary>
    private static LeadInPlanInfo? BuildLeadInInfo(Recipe recipe, int strokeCount, int segmentCount, double seconds,
        IReadOnlyList<string> identities)
    {
        if (recipe.RapidApproachDistanceMm <= 0) return null;
        var material = string.Join("|", identities);
        var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
        return new(SourceCurve.AlgorithmVersion, recipe.RapidApproachDistanceMm, strokeCount, segmentCount, seconds,
            identity[..Math.Min(32, identity.Length)]);
    }

    /// <summary>
    /// 生成某条笔划的关光引入；过渡距离为 0 时返回 null（保持原有的直接定位到 P0 行为）。
    /// 失败信息带上笔划序号，便于把预检失败定位到具体笔划。
    /// </summary>
    private static LeadInPath? BuildLeadIn(IReadOnlyList<PaperPoint> stroke, Recipe recipe, int strokeIndex,
        CancellationToken cancellationToken)
    {
        if (recipe.RapidApproachDistanceMm <= 0) return null;
        try
        {
            return LeadInBuilder.Build(stroke, recipe.RapidApproachDistanceMm, recipe.SegmentToleranceMm / 2,
                cancellationToken);
        }
        catch (PlanningException error)
        {
            throw new PlanningException($"第 {strokeIndex + 1} 个笔划的关光引入不可用：{error.Message}", error.Category);
        }
    }

    /// <summary>
    /// 定位到过渡点：轮廓间空移使用空走速度，开场（计划尚无命令）沿用待机动作速度约定。
    /// E = Q 时省略无意义的零长度定位命令，但 Q → P0 的引入照常执行。
    /// </summary>
    private static void AppendTransitionTo(List<MotionCommand> commands, PaperPoint fromPaper, AxisPoint toAxes,
        PaperPoint toPaper, Recipe recipe)
    {
        if (commands.Count == 0)
        {
            commands.Add(new(toAxes, LaserGate.Off,
                SpeedProfile: new(recipe.EffectiveStandbySpeedMmPerSecond, 0, 0)));
            return;
        }
        var profile = TravelProfile(commands[^1].Target, toAxes, fromPaper, toPaper,
            recipe.EffectiveRapidSpeedMmPerSecond);
        if (profile is null) return;
        commands.Add(new(toAxes, LaserGate.Off, SpeedProfile: profile));
    }

    private static void EnsureExecutionPointCapacity(ref int pointCount, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (pointCount >= MaximumExecutionPointCount)
            throw new PlanningException($"轨迹规划点数超过 {MaximumExecutionPointCount:N0} 点上限；请增大最大线段长度或放宽容差后重新预检。",
                PlanningFailureCategory.TrajectoryInfeasible);
        pointCount++;
    }

    /// <summary>
    /// X 往返规划：以整张图的累计有效绘制长度驱动余弦位置分配 X(p)，每个纸面采样点用其全局进度求 X，
    /// 再以指定 X 的结构逆解求 A、B（纸面中心始终用 Xc）。曲线自纸面中心 Xc 起止，在全部 2N 个换向
    /// 进度处显式插入采样；递归细分同时受纸面投影容差与 X 采样容差约束。X、A、B 进入同一份命令与缓冲序列。
    /// estimationLimits 只影响估时基准（同 <see cref="PlanFixedX"/>）；dynamicLimits 仍驱动同步降速核验。
    /// </summary>
    private PlanSnapshot PlanReciprocated(IReadOnlyList<IReadOnlyList<PaperPoint>> contours, PaperSetup setup, Recipe recipe,
        XReciprocationSettings settings, AxisDynamicLimits? dynamicLimits, CancellationToken cancellationToken,
        AxisDynamicLimits? estimationLimits = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var errors = setup.Validate().Concat(recipe.Validate()).Concat(settings.Validate())
            .Concat(settings.ValidateCenterX(setup.CenterX.Value)).ToArray();
        if (errors.Length > 0) throw new PlanningException(string.Join(" ", errors), PlanningFailureCategory.InvalidInput);
        if (contours.Count == 0 || contours.Any(contour => contour.Count < 2))
            throw new PlanningException("每个轨迹轮廓至少需要两个点。", PlanningFailureCategory.InvalidInput);
        var specified = kinematics as IXSpecifiedKinematicsModel
            ?? throw new PlanningException("当前机构模型不支持指定 X 的逆解，无法执行 X 往返绘图；请使用结构标定模型。",
                PlanningFailureCategory.InvalidInput);
        // 待机位在降速重规划前求解一次：它只取决于纸面几何，与往返次数无关。
        var standby = RequireStandbyPose(setup);

        // 预算每个轮廓的绘制长度与全局进度基准：进度 p=s/L 只累计绘制长度，不包含关光空移。
        var contourLengths = new double[contours.Count];
        var contourOffsets = new double[contours.Count];
        var totalDrawingLength = 0.0;
        for (var contourIndex = 0; contourIndex < contours.Count; contourIndex++)
        {
            var contour = contours[contourIndex];
            var length = 0.0;
            for (var index = 1; index < contour.Count; index++)
            {
                var deltaU = contour[index].U.Value - contour[index - 1].U.Value;
                var deltaV = contour[index].V.Value - contour[index - 1].V.Value;
                var segment = Math.Sqrt(deltaU * deltaU + deltaV * deltaV);
                if (!double.IsFinite(segment)) throw new InvalidOperationException("轨迹坐标必须为有限数值。");
                length += segment;
            }
            if (!double.IsFinite(length) || length <= 1e-9)
                throw new PlanningException("轨迹不能包含零长度或无效的绘制轮廓。", PlanningFailureCategory.InvalidInput);
            contourOffsets[contourIndex] = totalDrawingLength;
            contourLengths[contourIndex] = length;
            totalDrawingLength += length;
        }

        double ProgressOf(int contourIndex, double lengthWithinContour) =>
            (contourOffsets[contourIndex] + lengthWithinContour) / totalDrawingLength;

        // 换向进度（全部 2N 个都严格落在绘制段内部：曲线的起点与终点是纸面中心，不是换向点）落在
        // 某个绘制段内部时，把该进度对应的纸面点显式插入采样序列（共线插入不改变纸面几何），
        // 保证全部换向端点在计划中真实存在。
        var sampledContours = new List<List<(PaperPoint Point, double Progress)>>(contours.Count);
        for (var contourIndex = 0; contourIndex < contours.Count; contourIndex++)
        {
            var contour = contours[contourIndex];
            var samples = new List<(PaperPoint, double)> { (contour[0], ProgressOf(contourIndex, 0)) };
            var accumulated = 0.0;
            for (var index = 1; index < contour.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var start = contour[index - 1];
                var end = contour[index];
                var deltaU = end.U.Value - start.U.Value;
                var deltaV = end.V.Value - start.V.Value;
                var segmentLength = Math.Sqrt(deltaU * deltaU + deltaV * deltaV);
                var startProgress = ProgressOf(contourIndex, accumulated);
                accumulated += segmentLength;
                var endProgress = ProgressOf(contourIndex, accumulated);
                if (segmentLength > 1e-9)
                {
                    for (var k = 0; k < 2 * settings.RoundTrips; k++)
                    {
                        var reversal = settings.ReversalProgress(k, setup.CenterX.Value);
                        if (reversal <= startProgress + 1e-12 || reversal >= endProgress - 1e-12) continue;
                        var t = (reversal - startProgress) / (endProgress - startProgress);
                        samples.Add((LerpPoint(start, end, t), reversal));
                    }
                }
                samples.Add((end, endProgress));
            }
            sampledContours.Add(samples);
        }

        var (commands, executionContours, drawingSegments, drawingSeconds, leadInSeconds, leadInSegments,
            leadInIdentities, curveFidelity) = BuildReciprocatedDrawing(contours, sampledContours, setup, recipe, settings,
                specified, standby, estimationLimits, totalDrawingLength, cancellationToken);
        LocalDynamicSlowdownInfo? localDynamicSlowdown = null;
        if (settings.LocalDynamicSlowdown)
        {
            if (dynamicLimits is not { IsUsable: true })
                throw new PlanningException("局部动态限速需要可用的 X/A/B 速度与加速度参数，请刷新设备参数。",
                    PlanningFailureCategory.InvalidInput);
            var localResult = ApplyLocalDynamicSlowdown(commands, drawingSegments, recipe, settings,
                totalDrawingLength, setup.CenterX.Value, dynamicLimits, cancellationToken);
            drawingSeconds = localResult.DrawingSeconds;
            leadInSeconds = localResult.LeadInSeconds;
            if (localResult.LimitedSegments > 0)
                localDynamicSlowdown = new(localResult.LimitedSegments,
                    $"X/A/B 动态限制仅收紧了 {localResult.LimitedSegments} 条亮光绘制段；空走、待机和关光引入未降速。");
        }

        // 收尾空移并入最后一块（与固定 X 规划同一规则）：保留轮廓的关闭命令，再补一条回待机的空移。
        // 光点按配方待机动作速度从最后一个轨迹点滑回纸面中心；局部动态限速不影响空走或待机。
        commands[^1] = commands[^1] with { IsContourBoundary = false };
        commands.Add(new MotionCommand(standby, LaserGate.Off, IsContourBoundary: true,
            SpeedProfile: TravelProfile(commands[^1].Target, standby, sampledContours[^1][^1].Point,
                StandbyPaperPoint(setup), recipe.EffectiveStandbySpeedMmPerSecond)));
        cancellationToken.ThrowIfCancellationRequested();
        var laserTiming = LaserGateTiming.From(recipe);
        var blocks = new BufferCompiler().Compile(commands, recipe.EffectiveBufferCapacity, laserTiming);
        var leadInInfo = BuildLeadInInfo(recipe, contours.Count, leadInSegments, leadInSeconds, leadInIdentities);
        // 规划输入全部进入哈希：相同几何在不同往返设置、动态参数或引入几何下是不同的计划。
        var material = System.Text.Json.JsonSerializer.Serialize(new
        {
            setup,
            recipe,
            kinematics.ModelVersion,
            XReciprocation = settings,
            DynamicLimits = settings.LocalDynamicSlowdown ? dynamicLimits : null,
            LeadIn = leadInInfo,
            Blocks = blocks.Select(block => block.Sha256).ToArray()
        });
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
        if (!double.IsFinite(drawingSeconds) || drawingSeconds <= 0 || drawingSeconds >= TimeSpan.MaxValue.TotalSeconds)
            throw new PlanningException("轨迹长度或理论绘制时长超出有效范围。", PlanningFailureCategory.TrajectoryInfeasible);
        if (!double.IsFinite(leadInSeconds) || leadInSeconds < 0)
            throw new PlanningException("关光引入时长超出有效范围。", PlanningFailureCategory.TrajectoryInfeasible);
        cancellationToken.ThrowIfCancellationRequested();
        return new PlanSnapshot(Guid.NewGuid().ToString("N"), hash, blocks,
            TimeSpan.FromSeconds(drawingSeconds + leadInSeconds + GateDelaySeconds(blocks)))
        {
            ExecutionContours = executionContours.ToArray(),
            XReciprocation = XReciprocationPlanInfo.From(settings, setup.CenterX.Value, totalDrawingLength, 1),
            LocalDynamicSlowdown = localDynamicSlowdown,
            EffectiveDrawingSeconds = drawingSeconds,
            EstimatedWithControllerDynamics = estimationLimits is { IsXUsable: true },
            LaserTiming = laserTiming,
            PreserveCorners = recipe.PreserveCorners,
            PreserveCurves = recipe.PreserveCurves,
            StopAtLineCurveTransition = recipe.StopAtLineCurveTransition,
            CornerStopMinAngleDegrees = recipe.CornerStopMinAngleDegrees,
            CornerStopMaxAngleDegrees = recipe.CornerStopMaxAngleDegrees,
            CurveJoinStopMinAngleDegrees = recipe.CurveJoinStopMinAngleDegrees,
            CurveJoinStopMaxAngleDegrees = recipe.CurveJoinStopMaxAngleDegrees,
            CornerFidelityMinLineLengthMm = recipe.CornerFidelityMinLineLengthMm,
            CurveFidelity = CurveFidelityPlanner.Combine(curveFidelity),
            LeadIn = leadInInfo
        };
    }

    /// <summary>
    /// 按最终下发的缓冲块统计门控等待耗时：分块新增的关光/重新开光同样是状态转换，必须计入。
    /// 停顿引起的额外加减速时间不在现有估算能力内，按纯等待时长计。
    /// </summary>
    private static double GateDelaySeconds(IReadOnlyList<BufferBlock> blocks)
    {
        var seconds = 0.0;
        foreach (var block in blocks)
        {
            var currentGate = LaserGate.Off;
            foreach (var command in block.Commands)
            {
                if (command.Laser != currentGate)
                {
                    seconds += command.GateDelayMs / 1000.0;
                    currentGate = command.Laser;
                }
            }
        }
        return seconds;
    }

    private static Recipe ScaleRecipe(Recipe recipe, double speedScale) => speedScale is 1.0
        ? recipe
        : recipe with
        {
            DrawingSpeedMmPerSecond = recipe.DrawingSpeedMmPerSecond * speedScale,
            CurveSpeedMmPerSecond = recipe.CurveSpeedMmPerSecond is { } curveSpeed ? curveSpeed * speedScale : null,
            RapidSpeedMmPerSecond = recipe.RapidSpeedMmPerSecond is { } rapidSpeed ? rapidSpeed * speedScale : null,
            StandbySpeedMmPerSecond = recipe.StandbySpeedMmPerSecond is { } standbySpeed ? standbySpeed * speedScale : null
        };

    private (List<MotionCommand> Commands, List<IReadOnlyList<PaperPoint>> ExecutionContours,
        List<(PlannedSegment Segment, double StartProgress, double EndProgress)> DrawingSegments,
        double DrawingSeconds, double LeadInSeconds, int LeadInSegments, List<string> LeadInIdentities,
        List<CurveFidelityPlanInfo> CurveFidelity)
        BuildReciprocatedDrawing(
            IReadOnlyList<IReadOnlyList<PaperPoint>> contours,
            IReadOnlyList<List<(PaperPoint Point, double Progress)>> sampledContours,
            PaperSetup setup, Recipe recipe, XReciprocationSettings settings,
            IXSpecifiedKinematicsModel specified, AxisPoint standby, AxisDynamicLimits? estimationLimits,
            double totalDrawingLength, CancellationToken cancellationToken)
    {
        var commands = new List<MotionCommand>();
        var executionContours = new List<IReadOnlyList<PaperPoint>>(sampledContours.Count);
        var drawingSegments = new List<(PlannedSegment, double, double)>();
        var executionPointCount = 0;
        var laserTiming = LaserGateTiming.From(recipe);
        // 与固定 X 一致：开场先定位到首个笔划的过渡点，收尾才回待机。
        AxisPoint? previous = null;
        var previousPaper = StandbyPaperPoint(setup);
        var drawingSeconds = 0.0;
        var leadInSeconds = 0.0;
        var leadInSegments = 0;
        var leadInIdentities = new List<string>();
        var curveFidelity = new List<CurveFidelityPlanInfo>();
        var strokeIndex = 0;
        // 余弦分配一律以当前纸面中心 Xc 为相位基准：曲线自 Xc 出发并回到 Xc，引入段与细分点各取自身进度。
        double XAt(double progress) => settings.XAt(progress, setup.CenterX.Value);
        for (var contourIndex = 0; contourIndex < sampledContours.Count; contourIndex++)
        {
            var samples = sampledContours[contourIndex];
            cancellationToken.ThrowIfCancellationRequested();
            var contourSegments = new List<PlannedSegment>();
            var segmentWindows = new List<(double Start, double End)>();
            var executionContour = new List<PaperPoint> { samples[0].Point };
            EnsureExecutionPointCapacity(ref executionPointCount, cancellationToken);
            // 关光引入取自去重后的原始笔划几何（X 相位插入的采样点会改变首段端点，不能用于判定延长方向）。
            var stroke = strokeIndex++;
            var leadIn = BuildLeadIn(contours[contourIndex], recipe, stroke, cancellationToken);
            if (leadIn is not null)
            {
                leadInIdentities.Add(leadIn.Identity);
                var leadInSamples = BuildLeadInSamples(leadIn, samples[0].Progress);
                var transition = leadInSamples[0];
                var transitionAxes = specified.InverseAtX(transition.Point, setup, XAt(transition.Progress), previous);
                if (!transitionAxes.IsSuccess)
                    throw new PlanningException($"第 {stroke + 1} 个笔划的关光引入过渡点不可达：{transitionAxes.Error}",
                        PlanningFailureCategory.TrajectoryInfeasible);
                AppendTransitionTo(commands, previousPaper, transitionAxes.Value!, transition.Point, recipe);
                previous = commands[^1].Target;
                previousPaper = transition.Point;
                for (var index = 1; index < leadInSamples.Count; index++)
                {
                    var sample = leadInSamples[index];
                    var result = specified.InverseAtX(sample.Point, setup, XAt(sample.Progress), previous);
                    if (!result.IsSuccess)
                        throw new PlanningException($"第 {stroke + 1} 个笔划的关光引入点不可达：{result.Error}",
                            PlanningFailureCategory.TrajectoryInfeasible);
                    AppendSegment(leadInSamples[index - 1], sample, previous!, result.Value!, 0, isLeadIn: true);
                    previous = commands[^1].Target;
                    previousPaper = sample.Point;
                }
            }
            for (var index = 0; index < samples.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (point, progress) = samples[index];
                if (!double.IsFinite(point.U.Value) || !double.IsFinite(point.V.Value))
                    throw new PlanningException("轨迹坐标必须为有限数值。", PlanningFailureCategory.InvalidInput);
                if (Math.Abs(point.U.Value - setup.CenterX.Value) > setup.Width.Value / 2 + 1e-9 ||
                    Math.Abs(point.V.Value - setup.VerticalOffsetZ.Value) > setup.Height.Value / 2 + 1e-9)
                    throw new PlanningException("轨迹点超出本次纸面打印区域。", PlanningFailureCategory.InvalidInput);
                var result = specified.InverseAtX(point, setup, XAt(progress), previous);
                if (!result.IsSuccess) throw new PlanningException(result.Error, PlanningFailureCategory.TrajectoryInfeasible);
                if (index == 0)
                {
                    // 过渡距离为 0 时保持原行为：直接关光定位到绘制起点。
                    if (leadIn is null)
                        AppendContourApproach(commands, previousPaper, point, result.Value!, samples[1].Point, recipe,
                            (approach, from) => specified.InverseAtX(approach, setup, XAt(progress), from));
                }
                else AppendSegment(samples[index - 1], samples[index], previous!, result.Value!, 0, isLeadIn: false);
                previous = commands[^1].Target;
                previousPaper = point;
            }
            // 轮廓末尾的关光是一次真实门控转换：发出关光信号后先按配置等待，再开始后续空移。
            commands.Add(new(commands[^1].Target, LaserGate.Off, true)
            {
                GateDelayMs = commands[^1].Laser == LaserGate.On ? laserTiming.OffDelayMs : 0
            });
            var strokeSeconds = ApplySpeedProfiles(commands, contourSegments, recipe, estimationLimits);
            drawingSeconds += strokeSeconds.DrawingSeconds;
            leadInSeconds += strokeSeconds.LeadInSeconds;
            curveFidelity.Add(strokeSeconds.CurveFidelity);
            leadInSegments += contourSegments.Count(segment => segment.IsLeadIn);
            for (var index = 0; index < contourSegments.Count; index++)
                drawingSegments.Add((contourSegments[index], segmentWindows[index].Start, segmentWindows[index].End));
            executionContours.Add(executionContour.ToArray());

            void AppendSegment((PaperPoint Point, double Progress) start, (PaperPoint Point, double Progress) end,
                AxisPoint startAxes, AxisPoint endAxes, int depth, bool isLeadIn)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // 控制器按轴空间直线插补执行：反投影检查段内点（与固定 X 规划相同），同时约束
                // X 位置分配误差——段内 X 直线插补与余弦分配的偏差超过采样容差时必须细分。
                var paperLength = Math.Sqrt(Math.Pow(end.Point.U.Value - start.Point.U.Value, 2) +
                    Math.Pow(end.Point.V.Value - start.Point.V.Value, 2));
                var acceptable = paperLength <= recipe.MaxSegmentLengthMm;
                foreach (var t in new[] { .25, .5, .75 })
                {
                    var axes = LerpAxes(startAxes, endAxes, t);
                    var projected = Forward(axes, setup);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!projected.IsSuccess) throw new PlanningException(projected.Error, PlanningFailureCategory.TrajectoryInfeasible);
                    var du = projected.Value!.U.Value - (start.Point.U.Value * (1 - t) + end.Point.U.Value * t);
                    var dv = projected.Value.V.Value - (start.Point.V.Value * (1 - t) + end.Point.V.Value * t);
                    if (!double.IsFinite(du) || !double.IsFinite(dv))
                        throw new PlanningException("机构反投影包含无效数值。", PlanningFailureCategory.TrajectoryInfeasible);
                    if (Math.Sqrt(du * du + dv * dv) > recipe.SegmentToleranceMm) acceptable = false;
                }
                // 引入段持有绘制起点相位（见 BuildLeadInSamples），亮光段各取自身进度，两段共用同一条曲线。
                var xWithinTolerance = true;
                var startX = XAt(start.Progress);
                var endX = XAt(end.Progress);
                for (var step = 1; step <= 9 && xWithinTolerance; step++)
                {
                    var t = step / 10.0;
                    var progress = start.Progress + (end.Progress - start.Progress) * t;
                    xWithinTolerance = Math.Abs(XAt(progress) - (startX * (1 - t) + endX * t))
                        <= settings.SamplingToleranceMm;
                }
                if (acceptable && xWithinTolerance)
                {
                    // 缓冲块编译器稍后把连续亮光轮廓切成独立安全的流式块，这里不按块限制。
                    EnsureExecutionPointCapacity(ref executionPointCount, cancellationToken);
                    // 只有真正的门控转换（前一条仍是关光）才携带开光等待；连续亮光小线段之间不重复等待。
                    // 引入段全程关光，开光只发生在它的终点 P0 之后的第一条亮光命令上。
                    commands.Add(new(endAxes, isLeadIn ? LaserGate.Off : LaserGate.On)
                    {
                        IsLeadIn = isLeadIn,
                        GateDelayMs = !isLeadIn && commands[^1].Laser == LaserGate.Off ? laserTiming.OnDelayMs : 0
                    });
                    contourSegments.Add(new PlannedSegment(commands.Count - 1, start.Point, end.Point, startAxes, endAxes)
                    {
                        IsLeadIn = isLeadIn
                    });
                    segmentWindows.Add((start.Progress, end.Progress));
                    if (!isLeadIn) executionContour.Add(end.Point);
                    return;
                }
                if (depth >= 16) throw new PlanningException("轨迹细分达到上限，仍无法满足纸面投影容差或 X 采样容差。", PlanningFailureCategory.TrajectoryInfeasible);
                var middleProgress = start.Progress / 2 + end.Progress / 2;
                var middle = LerpPoint(start.Point, end.Point, 0.5);
                var inverse = specified.InverseAtX(middle, setup, XAt(middleProgress), startAxes);
                if (!inverse.IsSuccess) throw new PlanningException(inverse.Error, PlanningFailureCategory.TrajectoryInfeasible);
                AppendSegment(start, (middle, middleProgress), startAxes, inverse.Value!, depth + 1, isLeadIn);
                // 用选定的中点分支重新求终点，保证连续模型下解的连续性。
                var final = specified.InverseAtX(end.Point, setup, XAt(end.Progress), commands[^1].Target);
                if (!final.IsSuccess) throw new PlanningException(final.Error, PlanningFailureCategory.TrajectoryInfeasible);
                AppendSegment((middle, middleProgress), end, commands[^1].Target, final.Value!, depth + 1, isLeadIn);
            }
        }
        return (commands, executionContours, drawingSegments, drawingSeconds, leadInSeconds, leadInSegments,
            leadInIdentities, curveFidelity);
    }

    /// <summary>
    /// 引入段的 X 保持绘制起点的分配值 XAt(c)：过渡点由轮廓间（或开场）定位腿定位，X 在那条腿里已经
    /// 走到位；关光段内再延续相位会把整段相位压进只有 L 毫米的过渡距离，小图或多往返时 X 要在这几毫米
    /// 里来回扫几十毫米，现场看到的就是突然的来回动作。因此引入段 X 保持不动，亮光段从 P0 起仍按各自
    /// 进度取 XAt(progress)，余弦分配本身不变；P0 处的 X 位置与亮光段严格一致。
    /// </summary>
    private static List<(PaperPoint Point, double Progress)> BuildLeadInSamples(LeadInPath path, double startProgress)
    {
        var samples = new List<(PaperPoint, double)>(path.Samples.Count);
        foreach (var sample in path.Samples) samples.Add((sample.Point, startProgress));
        return samples;
    }



    /// <summary>
    /// 仅核验 X 轴速度、切向加速度和余弦换向曲率；A/B 动态参数不参与同步降速。
    /// A/B 仍参与逆解、投影误差与位置软限位检查。尖角曲率误判问题已记录，当前恢复原纸面拐角模型。
    /// </summary>
    private static List<(string Axis, double Demand, double Limit)> FindDynamicViolations(
        IReadOnlyList<MotionCommand> commands,
        IReadOnlyList<(PlannedSegment Segment, double StartProgress, double EndProgress)> drawingSegments,
        Recipe recipe, XReciprocationSettings settings, double totalDrawingLength, double centerX, AxisDynamicLimits limits)
    {
        var worst = new Dictionary<string, (double Demand, double Limit)>();
        var curvatureBase = (settings.MaxX.Value - settings.MinX.Value) / 2 *
            Math.Pow(2 * Math.PI * settings.RoundTrips / totalDrawingLength, 2);
        // 曲率估计必须与控制器执行的曲线同相位：余弦自纸面中心 Xc 起算，相位随进度递减。
        var phase = settings.CosinePhase(centerX);
        var omega = 2 * Math.PI * settings.RoundTrips;
        for (var index = 0; index < drawingSegments.Count; index++)
        {
            var (segment, startProgress, endProgress) = drawingSegments[index];
            if (commands[segment.CommandIndex].SpeedProfile is not { } profile) continue;
            var paperLength = segment.PaperLength;
            if (!double.IsFinite(paperLength) || paperLength <= 1e-9) continue;
            var scale = segment.AxisLength / paperLength;
            if (!double.IsFinite(scale) || scale <= 0) continue;
            var startPaper = profile.StartSpeed / scale;
            var endPaper = profile.EndSpeed / scale;
            var peakPaper = Math.Min(profile.CruiseSpeed / scale, PeakPaper(paperLength, startPaper, endPaper, recipe));
            var deltaX = Math.Abs(segment.EndAxes.X.Value - segment.StartAxes.X.Value);
            Consider("X", peakPaper * deltaX / paperLength, limits.XSpeedMmPerSecond);
            var xCurvature = curvatureBase * MaxCosineMagnitude(phase - omega * startProgress, phase - omega * endProgress);
            Consider("X", recipe.CornerAccelerationMmPerSecondSquared * deltaX / paperLength + peakPaper * peakPaper * xCurvature,
                limits.XAccelMmPerSecondSquared);
        }
        return worst.Select(entry => (entry.Key, entry.Value.Demand, entry.Value.Limit)).ToList();

        static double PeakPaper(double length, double startSpeed, double endSpeed, Recipe recipe) =>
            Math.Min(recipe.DrawingSpeedMmPerSecond,
                Math.Sqrt(Math.Max(0, (2 * recipe.CornerAccelerationMmPerSecondSquared * length +
                    startSpeed * startSpeed + endSpeed * endSpeed) / 2)));

        void Consider(string axis, double demand, double limit)
        {
            if (!double.IsFinite(demand) || demand <= limit) return;
            if (!worst.TryGetValue(axis, out var current) || demand > current.Demand)
                worst[axis] = (demand, limit);
        }
    }

    /// <summary>
    /// 局部动态限速只重写亮光段的 SP 速度包络。每段先按 X/A/B 的线性速度、切向加速度和
    /// X 余弦往返曲率得到纸面速度上限，再以前后向通行计算连续的结点速度。加速度上限被写入
    /// <see cref="SegmentSpeedProfile.Acceleration"/>，由执行层在该 MOVE 前后临时设置/恢复 ACCEL。
    /// 因而空走和待机不受影响，且不会将一段的低上限扩散成配方的整体比例缩放。
    /// </summary>
    private static (double DrawingSeconds, double LeadInSeconds, int LimitedSegments) ApplyLocalDynamicSlowdown(
        List<MotionCommand> commands,
        IReadOnlyList<(PlannedSegment Segment, double StartProgress, double EndProgress)> drawing,
        Recipe recipe, XReciprocationSettings settings, double totalDrawingLength, double centerX, AxisDynamicLimits limits,
        CancellationToken token)
    {
        if (drawing.Count == 0) throw new PlanningException("轨迹不包含有效绘制段。", PlanningFailureCategory.TrajectoryInfeasible);
        var caps = new (double Speed, double Acceleration)[drawing.Count];
        var runStart = new int[drawing.Count];
        var runEnd = new int[drawing.Count];
        var ordered = drawing.Select(entry => entry.Segment).ToArray();
        var currentRunStart = 0;
        for (var index = 0; index < drawing.Count; index++)
        {
            if (index > 0 && (drawing[index - 1].Segment.CommandIndex + 1 != drawing[index].Segment.CommandIndex ||
                CurveFidelityPlanner.Classify(ordered, index, recipe).Stationary))
                currentRunStart = index;
            runStart[index] = currentRunStart;
        }
        var currentRunEnd = drawing.Count - 1;
        for (var index = drawing.Count - 1; index >= 0; index--)
        {
            if (index + 1 < drawing.Count && (drawing[index].Segment.CommandIndex + 1 != drawing[index + 1].Segment.CommandIndex ||
                CurveFidelityPlanner.Classify(ordered, index + 1, recipe).Stationary))
                currentRunEnd = index;
            runEnd[index] = currentRunEnd;
        }
        // A/B 曲率的平滑窗口只能落在同一条几何上：关光引入与后续亮光段属于不同曲线（引入段是反向延长
        // 出来的，A/B 与纸面弧长的关系不同），跨过 P0 求二阶差分会把交界处的换段当成曲率。
        // 速度、切向加速度与 X 曲率仍跨 P0 联合计算，只有曲率估计的运行边界在这里按引入段切开。
        var smoothStart = new int[drawing.Count];
        var smoothEnd = new int[drawing.Count];
        var currentSmoothStart = 0;
        for (var index = 0; index < drawing.Count; index++)
        {
            if (index > 0 && (runStart[index] == index || drawing[index - 1].Segment.IsLeadIn != drawing[index].Segment.IsLeadIn))
                currentSmoothStart = index;
            smoothStart[index] = currentSmoothStart;
        }
        var currentSmoothEnd = drawing.Count - 1;
        for (var index = drawing.Count - 1; index >= 0; index--)
        {
            if (index + 1 < drawing.Count && (runEnd[index] == index || drawing[index].Segment.IsLeadIn != drawing[index + 1].Segment.IsLeadIn))
                currentSmoothEnd = index;
            smoothEnd[index] = currentSmoothEnd;
        }
        var curvatureBase = (settings.MaxX.Value - settings.MinX.Value) / 2 *
            Math.Pow(2 * Math.PI * settings.RoundTrips / totalDrawingLength, 2);
        // 与控制器执行同相位：余弦自纸面中心 Xc 起算。
        var cosinePhase = settings.CosinePhase(centerX);
        var omega = 2 * Math.PI * settings.RoundTrips;
        for (var index = 0; index < drawing.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var segment = drawing[index].Segment;
            var length = segment.PaperLength;
            if (!double.IsFinite(length) || length <= 1e-9)
                throw new PlanningException("局部动态限速遇到无效绘制段。", PlanningFailureCategory.TrajectoryInfeasible);
            var speed = CurveFidelityPlanner.DrawingCruiseSpeed(segment, recipe);
            // The controller's normal BASE acceleration is X ACCEL.  Axis dynamic limits may lower it;
            // corner fidelity additionally enforces the recipe's paper acceleration on straight segments.
            var acceleration = double.PositiveInfinity;
            var xSlope = Math.Abs(segment.EndAxes.X.Value - segment.StartAxes.X.Value) / length;
            var aSlope = Math.Abs(segment.EndAxes.A.Value - segment.StartAxes.A.Value) / length;
            var bSlope = Math.Abs(segment.EndAxes.B.Value - segment.StartAxes.B.Value) / length;
            LimitAxis(xSlope,
                limits.XSpeedMmPerSecond, limits.XAccelMmPerSecondSquared, "X");
            LimitAxis(aSlope,
                limits.ASpeedDegreesPerSecond, limits.AAccelDegreesPerSecondSquared, "A");
            LimitAxis(bSlope,
                limits.BSpeedDegreesPerSecond, limits.BAccelDegreesPerSecondSquared, "B");

            // X(p) 的二阶导数是解析值，不依赖执行细分密度；它限制往返端点附近的局部巡航速度。
            var xCurvature = curvatureBase * MaxCosineMagnitude(cosinePhase - omega * drawing[index].StartProgress,
                cosinePhase - omega * drawing[index].EndProgress);
            if (xCurvature > 1e-12) speed = Math.Min(speed, Math.Sqrt(limits.XAccelMmPerSecondSquared * .5 / xCurvature));

            // A/B curvature uses a fixed 5 mm paper-space window, rather than adjacent execution points.
            // That keeps the local envelope stable when projection tolerance changes the command subdivision.
            var aCurvature = SmoothedAxisCurvature(drawing, index, smoothStart[index], smoothEnd[index], totalDrawingLength, axis => axis.A.Value);
            var bCurvature = SmoothedAxisCurvature(drawing, index, smoothStart[index], smoothEnd[index], totalDrawingLength, axis => axis.B.Value);
            LimitCurvature(aCurvature, limits.AAccelDegreesPerSecondSquared);
            LimitCurvature(bCurvature, limits.BAccelDegreesPerSecondSquared);
            // Tangential and curvature acceleration share the same per-axis budget.
            LimitCombined(xSlope, xCurvature, limits.XAccelMmPerSecondSquared);
            LimitCombined(aSlope, aCurvature, limits.AAccelDegreesPerSecondSquared);
            LimitCombined(bSlope, bCurvature, limits.BAccelDegreesPerSecondSquared);
            if (!double.IsFinite(speed) || !double.IsFinite(acceleration) || speed <= 0 || acceleration <= 0)
                throw new PlanningException("局部动态限速无法生成有效的速度或加速度上限。", PlanningFailureCategory.DynamicInfeasible);
            caps[index] = (speed, acceleration);

            void LimitAxis(double slope, double speedLimit, double accelerationLimit, string axis)
            {
                if (!double.IsFinite(slope) || !double.IsFinite(speedLimit) || !double.IsFinite(accelerationLimit))
                    throw new PlanningException($"{axis} 轴动态参数无效。", PlanningFailureCategory.InvalidInput);
                if (slope <= 1e-12) return;
                speed = Math.Min(speed, speedLimit / slope);
                acceleration = Math.Min(acceleration, accelerationLimit / slope);
            }
            void LimitCurvature(double curvature, double accelerationLimit)
            {
                if (curvature > 1e-12) speed = Math.Min(speed, Math.Sqrt(accelerationLimit * .5 / curvature));
            }
            void LimitCombined(double slope, double curvature, double accelerationLimit)
            {
                if (slope > 1e-12)
                    acceleration = Math.Min(acceleration, Math.Max(0, accelerationLimit - curvature * speed * speed) / slope);
            }
        }

        var drawingSeconds = 0.0;
        var leadInSeconds = 0.0;
        var limitedSegments = 0;
        var start = 0;
        while (start < drawing.Count)
        {
            var end = start + 1;
            while (end < drawing.Count && drawing[end - 1].Segment.CommandIndex + 1 == drawing[end].Segment.CommandIndex) end++;
            var run = ApplyRun(start, end);
            drawingSeconds += run.DrawingSeconds;
            leadInSeconds += run.LeadInSeconds;
            limitedSegments += run.LimitedSegments;
            start = end;
        }
        return (drawingSeconds, leadInSeconds, limitedSegments);

        (double DrawingSeconds, double LeadInSeconds, int LimitedSegments) ApplyRun(int first, int exclusive)
        {
            var count = exclusive - first;
            var junction = new double[count + 1];
            var cruise = new double[count];
            var acceleration = new double[count];
            var axisAccelerationLimited = new bool[count];
            for (var local = 0; local < count; local++)
            {
                var global = first + local;
                var segment = drawing[global].Segment;
                var profile = commands[segment.CommandIndex].SpeedProfile
                    ?? throw new PlanningException("绘制段缺少速度配置。", PlanningFailureCategory.TrajectoryInfeasible);
                var mapping = segment.AxisLength / segment.PaperLength;
                if (!double.IsFinite(mapping) || mapping <= 1e-12)
                    throw new PlanningException("纸面轨迹无法映射为有效的三轴插补向量。", PlanningFailureCategory.TrajectoryInfeasible);
                cruise[local] = Math.Min(profile.CruiseSpeed / mapping, caps[global].Speed);
                // 曲线保真的源几何曲率限速是硬上限：局部轴动态降速只能保留或收紧，不得把速度
                // 重新抬高到曲率上限以上（否则小半径处的向心加速度会超限）。
                if (CurveFidelityPlanner.CurvatureCap(segment, recipe) is { } curvatureCap)
                    cruise[local] = Math.Min(cruise[local], curvatureCap);
                acceleration[local] = Math.Min(caps[global].Acceleration,
                    limits.XAccelMmPerSecondSquared / mapping);
                axisAccelerationLimited[local] = acceleration[local] * mapping <
                    limits.XAccelMmPerSecondSquared * (1 - 1e-9);
                if (recipe.PreserveCorners && segment.Kind is SegmentSourceKind.Line)
                    acceleration[local] = Math.Min(acceleration[local], recipe.CornerAccelerationMmPerSecondSquared);
                var originalStart = profile.StartSpeed / mapping;
                var originalEnd = profile.EndSpeed / mapping;
                if (local == 0) junction[0] = originalStart;
                if (local > 0)
                {
                    var previous = drawing[global - 1].Segment;
                    var previousProfile = commands[previous.CommandIndex].SpeedProfile!;
                    junction[local] = Math.Min(originalStart, previousProfile.EndSpeed /
                        (previous.AxisLength / previous.PaperLength));
                }
                if (local == count - 1) junction[count] = originalEnd;
            }
            for (var local = 0; local < count; local++)
                junction[local] = Math.Min(junction[local], cruise[local]);
            for (var local = 0; local < count; local++)
                junction[local + 1] = Math.Min(junction[local + 1], cruise[local]);
            for (var local = count - 1; local >= 0; local--)
                junction[local] = Math.Min(junction[local], ReachableSpeed(junction[local + 1],
                    drawing[first + local].Segment.PaperLength, acceleration[local]));
            for (var local = 0; local < count; local++)
                junction[local + 1] = Math.Min(junction[local + 1], ReachableSpeed(junction[local],
                    drawing[first + local].Segment.PaperLength, acceleration[local]));

            var duration = 0.0;
            var leadInDuration = 0.0;
            var limited = 0;
            for (var local = 0; local < count; local++)
            {
                var global = first + local;
                var segment = drawing[global].Segment;
                var mapping = segment.AxisLength / segment.PaperLength;
                var originalProfile = commands[segment.CommandIndex].SpeedProfile!;
                // Leaving ACCEL unset uses the restored X baseline.  Estimate against that same effective value;
                // never raise an otherwise safe remote segment's controller acceleration merely for this option.
                var effectiveAcceleration = acceleration[local];
                var segmentDuration = SegmentDuration(segment.PaperLength, junction[local], junction[local + 1],
                    cruise[local], effectiveAcceleration) + limits.XSrampMilliseconds / 1000.0;
                // 引入段与亮光段一起受限速约束，但引入时长单独统计：它不计入有效绘图时长。
                if (segment.IsLeadIn) leadInDuration += segmentDuration;
                else duration += segmentDuration;
                var vectorAcceleration = effectiveAcceleration * mapping;
                if (!segment.IsLeadIn &&
                    (cruise[local] < originalProfile.CruiseSpeed / mapping * (1 - 1e-9) || axisAccelerationLimited[local]))
                    limited++;
                commands[segment.CommandIndex] = commands[segment.CommandIndex] with
                {
                    SpeedProfile = new SegmentSpeedProfile(cruise[local] * mapping, junction[local] * mapping,
                        junction[local + 1] * mapping,
                        vectorAcceleration < limits.XAccelMmPerSecondSquared * (1 - 1e-9) ? vectorAcceleration : null)
                };
            }
            return (duration, leadInDuration, limited);
        }
    }

    /// <summary>在连续亮光 run 内以固定纸面窗口估算轴位置的二阶导数，避免执行细分密度成为动态参数。</summary>
    private static double SmoothedAxisCurvature(
        IReadOnlyList<(PlannedSegment Segment, double StartProgress, double EndProgress)> drawing,
        int index, int runStart, int runEnd, double totalLength, Func<AxisPoint, double> coordinate)
    {
        var current = drawing[index];
        var low = drawing[runStart].StartProgress * totalLength;
        var high = drawing[runEnd].EndProgress * totalLength;
        // Include both junctions: sampling only the midpoint misses a corner whenever a coarse segment's
        // midpoint lies a full window away from it. Both adjacent segments must share the junction limit.
        return Math.Max(At(current.StartProgress * totalLength),
            Math.Max(At((current.StartProgress + current.EndProgress) * totalLength / 2), At(current.EndProgress * totalLength)));

        double At(double arc)
        {
            var halfWindow = Math.Min(5, Math.Min(arc - low, high - arc));
            if (!double.IsFinite(halfWindow) || halfWindow <= 1e-6) return 0;
            return Math.Abs(AxisAt(arc + halfWindow) - 2 * AxisAt(arc) + AxisAt(arc - halfWindow)) /
                (halfWindow * halfWindow);
        }

        double AxisAt(double arc)
        {
            var lowIndex = runStart;
            var highIndex = runEnd;
            while (lowIndex < highIndex)
            {
                var middleIndex = lowIndex + (highIndex - lowIndex) / 2;
                if (arc <= drawing[middleIndex].EndProgress * totalLength) highIndex = middleIndex;
                else lowIndex = middleIndex + 1;
            }
            var item = drawing[lowIndex];
            var start = item.StartProgress * totalLength;
            var end = item.EndProgress * totalLength;
            var t = end <= start + 1e-12 ? 0 : Math.Clamp((arc - start) / (end - start), 0, 1);
            return coordinate(item.Segment.StartAxes) * (1 - t) + coordinate(item.Segment.EndAxes) * t;
        }
    }

    /// <summary>|cos| 在相位窗口内的最大值：窗口含 cos 的极值点（π 的整数倍）时为 1，否则取两端较大者。</summary>
    private static double MaxCosineMagnitude(double first, double second)
    {
        var low = Math.Min(first, second);
        var high = Math.Max(first, second);
        return Math.Ceiling(low / Math.PI) <= Math.Floor(high / Math.PI)
            ? 1
            : Math.Max(Math.Abs(Math.Cos(first)), Math.Abs(Math.Cos(second)));
    }

    /// <summary>
    /// 段内插值点完整继承源曲线身份与参数区间：最大线段长度细分与 X 往返相位插入都不得只继承半径。
    /// 只继承半径会让细分点丢失「属于哪条曲线、位于参数区间哪个位置」，曲线保真随后就无法在源几何上
    /// 求曲率峰与接缝切线。参数区间按 t 线性插值（执行段在源参数上近似线性，细分点因此仍落在真实
    /// 曲线参数区间内）；t = 0/1 时直接返回原始端点，保持端点身份与参数不被重算。
    /// </summary>
    private static PaperPoint LerpPoint(PaperPoint start, PaperPoint end, double t)
    {
        if (t == 0) return start;
        if (t == 1) return end;
        return new(
            new(start.U.Value * (1 - t) + end.U.Value * t),
            new(start.V.Value * (1 - t) + end.V.Value * t))
        {
            IsCurveSample = start.IsCurveSample || end.IsCurveSample,
            IncomingCurveRadiusMm = end.IncomingCurveRadiusMm,
            OutgoingSourceCurve = start.OutgoingSourceCurve,
            IncomingSourceCurve = end.IncomingSourceCurve,
            OutgoingSourceParameter = InterpolateParameter(start.OutgoingSourceParameter, end.OutgoingSourceParameter, t),
            IncomingSourceParameter = InterpolateParameter(start.IncomingSourceParameter, end.IncomingSourceParameter, t),
            OutgoingParameterIncreases = start.OutgoingParameterIncreases,
            IncomingParameterIncreases = end.IncomingParameterIncreases
        };
    }

    private static double? InterpolateParameter(double? from, double? to, double t) =>
        from is { } start && to is { } end ? start + (end - start) * t : from ?? to;

    private static AxisPoint LerpAxes(AxisPoint start, AxisPoint end, double t) => new(
        new(start.X.Value * (1 - t) + end.X.Value * t),
        new(start.A.Value * (1 - t) + end.A.Value * t),
        new(start.B.Value * (1 - t) + end.B.Value * t));

    /// <summary>
    /// 待机位的纸面投影：待机位由纸面中心 (Xc, ΔZ) 逆解得出，光斑落点即纸面中心。
    /// </summary>
    private static PaperPoint StandbyPaperPoint(PaperSetup setup) => new(setup.CenterX, setup.VerticalOffsetZ);

    /// <summary>
    /// 待机位：X=Xc、A=0，B 按纸面 ΔZ 求解，使光斑恰好落在纸面中心 (Xc, ΔZ)。结构模型用「指定 X 的逆解」
    /// 解出 A/B（中心点 du=0，标称标定下 A 解即为 0）；演示模型用其自身逆解，保证待机位与绘制点在同一
    /// 坐标约定下。求解失败（纸面中心不可达或待机位超出软限位）返回失败原因。
    /// </summary>
    public static KinematicsResult<AxisPoint> ComputeStandbyPose(IKinematicsModel kinematics, PaperSetup setup)
    {
        var center = new PaperPoint(setup.CenterX, setup.VerticalOffsetZ);
        return kinematics is IXSpecifiedKinematicsModel specified
            ? specified.InverseAtX(center, setup, setup.CenterX.Value, null)
            : kinematics.Inverse(center, null);
    }

    /// <summary>待机位求解失败即整份计划不可用：演示以「回待机」结束，待机位不可达就无法承诺动作序列。</summary>
    private AxisPoint RequireStandbyPose(PaperSetup setup)
    {
        var result = ComputeStandbyPose(kinematics, setup);
        return result.IsSuccess ? result.Value!
            : throw new PlanningException($"待机位不可达：{result.Error}", PlanningFailureCategory.TrajectoryInfeasible);
    }

    /// <summary>
    /// 空走接近段用的曲线速度上限：只考虑「到达该点的段是否已知曲线」与向心上限是否启用，
    /// 与曲线保真开关无关（空走过渡本身不受曲线保真约束）。
    /// </summary>
    private static double DrawingCruiseSpeed(PaperPoint segmentEnd, Recipe recipe) =>
        segmentEnd.IncomingCurveRadiusMm is { } radius && double.IsFinite(radius) && radius > 0
            ? recipe.EffectiveCurveCentripetalAccelerationMmPerSecondSquared is { } centripetal
                ? Math.Min(recipe.EffectiveCurveSpeedMmPerSecond, Math.Sqrt(centripetal * radius))
                : recipe.EffectiveCurveSpeedMmPerSecond
            : recipe.DrawingSpeedMmPerSecond;
    private static void AppendContourApproach(List<MotionCommand> commands, PaperPoint fromPaper,
        PaperPoint start, AxisPoint startAxes, PaperPoint firstSegmentEnd, Recipe recipe,
        Func<PaperPoint, AxisPoint, KinematicsResult<AxisPoint>> inverse)
    {
        // 开场实际起点在规划期未知，沿用待机动作的 1:1 向量速度约定，直接到首点。
        if (commands.Count == 0)
        {
            commands.Add(new(startAxes, LaserGate.Off,
                SpeedProfile: new(recipe.EffectiveStandbySpeedMmPerSecond, 0, 0)));
            return;
        }

        var fromAxes = commands[^1].Target;
        var distance = Math.Sqrt(Math.Pow(start.U.Value - fromPaper.U.Value, 2) +
            Math.Pow(start.V.Value - fromPaper.V.Value, 2));
        var slowSpeed = Math.Min(recipe.EffectiveRapidSpeedMmPerSecond, DrawingCruiseSpeed(firstSegmentEnd, recipe));
        var approachDistance = recipe.RapidApproachDistanceMm;
        if (approachDistance > 0 && distance > approachDistance && slowSpeed < recipe.EffectiveRapidSpeedMmPerSecond)
        {
            var approach = LerpPoint(fromPaper, start, 1 - approachDistance / distance);
            var solved = inverse(approach, fromAxes);
            if (!solved.IsSuccess)
                throw new PlanningException($"空走过渡点不可达：{solved.Error}", PlanningFailureCategory.TrajectoryInfeasible);
            commands.Add(new(solved.Value!, LaserGate.Off,
                SpeedProfile: TravelProfile(fromAxes, solved.Value!, fromPaper, approach, recipe.EffectiveRapidSpeedMmPerSecond)));
            fromAxes = solved.Value!;
            fromPaper = approach;
        }
        // 快慢两段均零速衔接，确保高速空走先减速完成，再低速关光到达绘制起点。
        commands.Add(new(startAxes, LaserGate.Off,
            SpeedProfile: TravelProfile(fromAxes, startAxes, fromPaper, start,
                approachDistance > 0 ? slowSpeed : recipe.EffectiveRapidSpeedMmPerSecond)));
    }

    /// <summary>
    /// 关激光空移腿的速度规划：轮廓定位腿按空走及过渡速度、开场/回待机腿按待机动作速度行驶。
    /// 已知纸面几何时按纸面速度=设定速度映射为控制器向量速度（上限 1:1，防止退化几何产生超速）；
    /// 几何不可得时按 X 平移与纸面 1:1 取设定速度。段首段尾速度为 0，与轮廓首尾段的零速结点衔接，
    /// 空移不再按轴默认速度突进。零行程空移返回 null，保持无速度指令。
    /// </summary>
    private static SegmentSpeedProfile? TravelProfile(AxisPoint from, AxisPoint to, PaperPoint? paperFrom, PaperPoint? paperTo, double paperSpeed)
    {
        var axisLength = Math.Sqrt(Math.Pow(to.X.Value - from.X.Value, 2) +
            Math.Pow(to.A.Value - from.A.Value, 2) + Math.Pow(to.B.Value - from.B.Value, 2));
        if (axisLength <= 1e-9) return null;
        double scale = 1.0;
        if (paperFrom is { } start && paperTo is { } end)
        {
            var paperLength = Math.Sqrt(Math.Pow(end.U.Value - start.U.Value, 2) + Math.Pow(end.V.Value - start.V.Value, 2));
            if (paperLength > 1e-9)
            {
                var mapped = axisLength / paperLength;
                if (double.IsFinite(mapped)) scale = Math.Min(mapped, 1.0);
            }
        }
        return new SegmentSpeedProfile(paperSpeed * scale, 0, 0);
    }


    /// <summary>
    /// 为绘制段指派结点速度并累计理论绘制时长。引入段与它后面的亮光段在同一次前后向通行里一起求解，
    /// P0 是激光边界而不是运动轮廓边界：引入段从 Q 的零速起步，跨过 P0 的结点速度由两侧可达速度
    /// 联合决定，因此距离不足时只会降低通过速度，不会停车开光。尖角保真开启时，折线绘制段按配方纸面
    /// 加速度换算为控制器 BASE 轴的向量加速度，且不超过已知的 X 轴上限；已知曲线保持原加速度行为。
    /// 预计时间使用实际下发的加速度（否则使用控制器 X 轴加速度），并计入基准轴 SRAMP。
    /// 返回值把引入段时长单独列出：它不计入有效绘图时长，但必须计入用户可见的预计耗时。
    /// </summary>
    private static (double DrawingSeconds, double LeadInSeconds, CurveFidelityPlanInfo CurveFidelity) ApplySpeedProfiles(
        List<MotionCommand> commands, IReadOnlyList<PlannedSegment> segments, Recipe recipe,
        AxisDynamicLimits? estimationLimits = null)
    {
        if (segments.Count == 0) throw new PlanningException("轮廓不包含有效绘制段。", PlanningFailureCategory.TrajectoryInfeasible);

        var lengths = segments.Select(segment => segment.PaperLength).ToArray();
        if (lengths.Any(length => !double.IsFinite(length) || length <= 1e-9))
            throw new PlanningException("轨迹不能包含零长度或无效的绘制段。", PlanningFailureCategory.TrajectoryInfeasible);

        // 结点速度与逐段巡航上限统一由曲线保真判定中心给出：零速只来自明确规则（直线转角范围、
        // 曲线接缝范围、类型切换、掉头等强约束），其余结点按两侧巡航上限与方向变化取较小值；
        // 曲线保真开启时按源几何曲率上界限速，不再依赖是否有半径字段。
        var (junctionSpeeds, fidelity) = CurveFidelityPlanner.ComputeJunctionSpeeds(segments, recipe);
        var cruiseSpeeds = segments.Select(segment => CurveFidelityPlanner.DrawingCruiseSpeed(segment, recipe)).ToArray();

        for (var index = segments.Count - 1; index >= 0; index--)
            junctionSpeeds[index] = Math.Min(junctionSpeeds[index], ReachableSpeed(junctionSpeeds[index + 1], lengths[index], recipe.CornerAccelerationMmPerSecondSquared));
        for (var index = 0; index < segments.Count; index++)
            junctionSpeeds[index + 1] = Math.Min(junctionSpeeds[index + 1], ReachableSpeed(junctionSpeeds[index], lengths[index], recipe.CornerAccelerationMmPerSecondSquared));

        // S 曲线平滑按基准轴配置的 SRAMP 全长对每条绘制段计入一次（固件对短段的确切平滑成本未核验，
        // 这是当前最有依据的近似：本机 SRAMP=20ms、约 1150 条短段的雪花图案，估计值与实测秒表差 <5%）。
        var smoothingSeconds = estimationLimits is { IsXUsable: true } ? estimationLimits.XSrampMilliseconds / 1000.0 : 0;
        var seconds = 0.0;
        var leadInSeconds = 0.0;
        for (var index = 0; index < segments.Count; index++)
        {
            var segment = segments[index];
            var scale = segment.AxisLength / lengths[index];
            if (!double.IsFinite(scale) || scale <= 0)
                throw new PlanningException("纸面轨迹无法映射为有效的三轴插补向量。", PlanningFailureCategory.TrajectoryInfeasible);

            var requestedAcceleration = recipe.PreserveCorners && segment.Kind is SegmentSourceKind.Line
                ? recipe.CornerAccelerationMmPerSecondSquared * scale : (double?)null;
            if (requestedAcceleration is { } requested && estimationLimits is { IsXUsable: true })
                requestedAcceleration = Math.Min(requested, estimationLimits.XAccelMmPerSecondSquared);
            var effectivePaperAcceleration = requestedAcceleration is { } limited
                ? limited / scale : EstimateExecutionAccel(segment, estimationLimits) ?? recipe.CornerAccelerationMmPerSecondSquared;
            var duration = SegmentDuration(lengths[index], junctionSpeeds[index], junctionSpeeds[index + 1],
                cruiseSpeeds[index], effectivePaperAcceleration) + smoothingSeconds;
            if (segment.IsLeadIn) leadInSeconds += duration;
            else seconds += duration;
            commands[segment.CommandIndex] = commands[segment.CommandIndex] with
            {
                SpeedProfile = new SegmentSpeedProfile(
                    cruiseSpeeds[index] * scale,
                    junctionSpeeds[index] * scale,
                    junctionSpeeds[index + 1] * scale,
                    requestedAcceleration is { } axisAcceleration &&
                    (estimationLimits is not { IsXUsable: true } ||
                     axisAcceleration < estimationLimits.XAccelMmPerSecondSquared * (1 - 1e-9))
                        ? axisAcceleration : null)
            };
        }
        return (seconds, leadInSeconds, fidelity);
    }

    /// <summary>
    /// 真尖角才需要零速衔接。分类统一由 <see cref="CurveFidelityPlanner"/&gt; 按源几何类别分派：引入段与它
    /// 后面的亮光段之间是人造的门控边界一律连续通过；同一条平滑曲线／直线的内部采样点不制造停点；
    /// 两直线按尖角保真 + 直线转角范围 + 最小直线长度；真实曲线接缝按曲线保真 + 接缝切向转角范围；
    /// 直线↔曲线按独立的「直线／曲线切换零速」选项。旧的通用「非共线即停」分支已被该分派取代。
    /// </summary>
    private static bool MustStopAtCorner(IReadOnlyList<PlannedSegment> segments, int index, Recipe recipe) =>
        CurveFidelityPlanner.Classify(segments, index, recipe).Stationary;

    /// <summary>
    /// 微段组合不做零速衔接：一条只有零点几毫米甚至更短的直线两侧都停车，现场看到的是接连的中间停顿，
    /// 而这类点大多是导入折线的细分点或离散样条弦，并不是图元真正的转角。下限只约束直线：已知曲线
    /// 不是折线，进入曲线的接合点按各自范围的规则判定（见 <see cref="CurveFidelityPlanner"/>）。
    /// </summary>
    private static bool IsLongEnoughForCornerStop(IReadOnlyList<PlannedSegment> segments, int index, Recipe recipe) =>
        CurveFidelityPlanner.CornerLengthSatisfied(segments, index, recipe);

    private static double ReachableSpeed(double terminalSpeed, double length, double acceleration) =>
        Math.Sqrt(Math.Max(0, terminalSpeed * terminalSpeed + 2 * acceleration * length));

    /// <summary>
    /// 控制器执行侧的等效纸面切向加速度（mm/s²）：SP 段内的梯形由插补基准轴（上传层的 BASE 首轴，
    /// 即 X 轴——FORCE_SPEED/START/END 也都写在它上面）的 ACCEL 参数在向量单位上成形，与配方转角
    /// 加速度无关，也不按各轴 ACCEL 自动取最紧（控制器不做插补逐轴限幅，A/B 需求由规划层自行核验，
    /// 见速度优先的动态校验）。向量加速度按 scale = 轴向量长/纸面弧长 折算回纸面：a_paper = aX/scale。
    /// X 轴参数缺失时返回 null，调用方回退配方加速度。SRAMP 平滑由调用方按段单独计入；合并前瞻与
    /// 队列衔接等固件行为未建模。
    /// </summary>
    private static double? EstimateExecutionAccel(PlannedSegment segment, AxisDynamicLimits? limits)
    {
        if (limits is not { IsXUsable: true }) return null;
        var paperLength = segment.PaperLength;
        var axisLength = segment.AxisLength;
        if (!double.IsFinite(paperLength) || paperLength <= 1e-9 ||
            !double.IsFinite(axisLength) || axisLength <= 1e-9) return null;
        return limits.XAccelMmPerSecondSquared * paperLength / axisLength;
    }

    private static double SegmentDuration(double length, double startSpeed, double endSpeed, double cruiseSpeed, double acceleration)
    {
        var peakSpeed = Math.Min(cruiseSpeed,
            Math.Sqrt(Math.Max(0, (2 * acceleration * length + startSpeed * startSpeed + endSpeed * endSpeed) / 2)));
        var accelerationTime = (peakSpeed - startSpeed) / acceleration;
        var decelerationTime = (peakSpeed - endSpeed) / acceleration;
        var cruiseDistance = length - (peakSpeed * peakSpeed - startSpeed * startSpeed) / (2 * acceleration) -
            (peakSpeed * peakSpeed - endSpeed * endSpeed) / (2 * acceleration);
        var seconds = accelerationTime + Math.Max(0, cruiseDistance) / peakSpeed + decelerationTime;
        if (!double.IsFinite(seconds) || seconds <= 0) throw new PlanningException("速度规划产生了无效的理论绘制时长。", PlanningFailureCategory.TrajectoryInfeasible);
        return seconds;
    }

    private KinematicsResult<AxisPoint> Inverse(PaperPoint point, PaperSetup setup, AxisPoint? previous) =>
        kinematics is IPaperSetupKinematicsModel structural ? structural.Inverse(point, setup, previous) : kinematics.Inverse(point, previous);

    private KinematicsResult<PaperPoint> Forward(AxisPoint axes, PaperSetup setup) =>
        kinematics is IPaperSetupKinematicsModel structural ? structural.Forward(axes, setup) : kinematics.Forward(axes);
}

public sealed class BufferCompiler
{
    public IReadOnlyList<BufferBlock> Compile(IReadOnlyList<MotionCommand> commands, int capacity, LaserGateTiming? laserTiming = null)
    {
        if (capacity is < 2 or > 512) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (commands.Count < 2 || commands[0].Laser != LaserGate.Off || commands[^1].Laser != LaserGate.Off)
            throw new PlanningException("完整缓冲块必须以 TTL 关闭开始和结束。", PlanningFailureCategory.InvalidInput);
        var timing = laserTiming ?? LaserGateTiming.Zero;
        var blockCapacity = Math.Min(capacity, 128);
        // 封装一段亮光至少需要：块首关光空移、开光 MOVE_OP、亮光 MOVE、块尾关光 MOVE_OP 与收尾空移；
        // 非零等待时，开光/关光 MOVE_OP 后各多占一条 MOVE_DELAY。
        var minimumBrightBlockInstructions = 5 + (timing.OnDelayMs > 0 ? 1 : 0) + (timing.OffDelayMs > 0 ? 1 : 0);
        if (commands.Any(command => command.Laser == LaserGate.On) && blockCapacity < minimumBrightBlockInstructions)
            throw new PlanningException($"有效缓冲容量不足：至少需要 {minimumBrightBlockInstructions} 条控制器指令才能封装一段亮光 MOVE、相应的开关光等待和块尾关激光命令。",
                PlanningFailureCategory.InvalidInput);

        var contours = SplitAtContourBoundaries(commands);
        var blocks = new List<IReadOnlyList<MotionCommand>>();
        var pending = new List<MotionCommand>();
        foreach (var contour in contours)
        {
            foreach (var chunk in SplitContourIntoSafeChunks(contour, blockCapacity, timing))
            {
                var combined = pending.Concat(chunk).ToArray();
                if (pending.Count > 0 && new BufferBlock(0, combined, "").ControllerInstructionCount > blockCapacity)
                {
                    blocks.Add(pending.ToArray());
                    pending.Clear();
                }
                pending.AddRange(chunk);
            }
        }
        if (pending.Count > 0) blocks.Add(pending.ToArray());
        return blocks.Select((block, index) => CreateBlock(index, block)).ToArray();
    }

    /// <summary>
    /// Splits only after completed laser-on moves.  A synthetic TTL-off move at the same endpoint makes the
    /// current block safe if replenishment is late; the following block begins with the same endpoint while
    /// still off, then continues with the next original laser-on move.  The original laser-on commands (and
    /// their speed profiles) are never changed into travel moves.  Both synthetic transitions are real gate
    /// changes in the uploaded stream: the block-end close carries the off delay, and the first bright move
    /// that resumes after a split carries the on delay, exactly like a planned transition.
    /// </summary>
    private static IReadOnlyList<IReadOnlyList<MotionCommand>> SplitContourIntoSafeChunks(
        IReadOnlyList<MotionCommand> contour, int capacity, LaserGateTiming timing)
    {
        if (new BufferBlock(0, contour, "").IsValid(capacity)) return [contour];

        var chunks = new List<IReadOnlyList<MotionCommand>>();
        var current = new List<MotionCommand>();
        // 新块以关光空移开始：其后的第一条亮光命令在实际上传流中是一次重新开光，必须携带开光等待。
        var resumesWithBrightTransition = false;
        foreach (var command in contour)
        {
            // A bright move reserves room for the safety close.  Ordinary off moves are also checked: the
            // final contour-off plus the return-to-standby leg can otherwise overflow a block that was exactly
            // full after its last bright move.
            var wouldOverflow = command.Laser == LaserGate.On
                ? WouldNotFitWithClosingOff(current, command, capacity, timing.OffDelayMs)
                : WouldNotFit(current, command, capacity);
            if (wouldOverflow)
            {
                // 关光引入的末段、起点的开光事件与首段亮光绘制是同一个连续衔接单元：在这里拆块会在 P0 前
                // 插入安全收尾或重新定位命令，破坏连续通过起点开光。容量不足一律预检失败，不静默降级；
                // 只有在引入段更早的位置（尚未到起点）才允许拆分，以免超长引入段被迫塞进一个缓冲块。
                if (current.Count > 0 && current[^1].IsLeadIn && !command.IsLeadIn)
                    throw new PlanningException(
                        "有效缓冲容量不足：关光引入段与起点开光必须在同一个缓冲块内连续执行，请增大有效缓冲容量或缩短过渡距离。",
                        PlanningFailureCategory.InvalidInput);
                if (current.Any(existing => existing.Laser == LaserGate.On))
                {
                    if (current[^1].Laser == LaserGate.On)
                        current.Add(new MotionCommand(current[^1].Target, LaserGate.Off) { GateDelayMs = timing.OffDelayMs });
                    var endpoint = current[^1];
                    chunks.Add(current.ToArray());
                    current = [new MotionCommand(endpoint.Target, LaserGate.Off)];
                    resumesWithBrightTransition = true;
                }
                else
                {
                    // A contour can begin with two TTL-off travel commands (rapid then slow approach).
                    // On a very small valid queue, send that travel leg first and start the bright
                    // block at the contour start.  A single off command cannot be emitted as a BufferBlock.
                    if (current.Count < 2)
                        throw new PlanningException("有效缓冲容量无法在亮光段前保留必要的 TTL 关闭起点。", PlanningFailureCategory.InvalidInput);
                    chunks.Add(current.ToArray());
                    current = [new MotionCommand(current[^1].Target, LaserGate.Off)];
                    resumesWithBrightTransition = true;
                }
            }
            if (command.Laser == LaserGate.On && resumesWithBrightTransition)
            {
                current.Add(command with { GateDelayMs = timing.OnDelayMs });
                resumesWithBrightTransition = false;
                continue;
            }
            current.Add(command);
        }
        if (current.Count > 0) chunks.Add(current.ToArray());

        if (chunks.Any(chunk => !new BufferBlock(0, chunk, "").IsValid(capacity)))
            throw new PlanningException("轨迹无法拆分为满足控制器容量且首尾激光关闭的缓冲块。", PlanningFailureCategory.InvalidInput);
        return chunks;
    }

    private static bool WouldNotFitWithClosingOff(IReadOnlyList<MotionCommand> current, MotionCommand nextOn, int capacity, int offDelayMs)
    {
        var candidate = current.Concat([nextOn, new MotionCommand(nextOn.Target, LaserGate.Off) { GateDelayMs = offDelayMs }]).ToArray();
        return new BufferBlock(0, candidate, "").ControllerInstructionCount > capacity;
    }

    private static bool WouldNotFit(IReadOnlyList<MotionCommand> current, MotionCommand next, int capacity) =>
        new BufferBlock(0, current.Concat([next]).ToArray(), "").ControllerInstructionCount > capacity;

    private static IReadOnlyList<IReadOnlyList<MotionCommand>> SplitAtContourBoundaries(IReadOnlyList<MotionCommand> commands)
    {
        var contours = new List<IReadOnlyList<MotionCommand>>();
        var current = new List<MotionCommand>();
        foreach (var command in commands)
        {
            current.Add(command);
            if (!command.IsContourBoundary) continue;
            contours.Add(current.ToArray());
            current.Clear();
        }
        if (current.Count > 0) contours.Add(current.ToArray());
        return contours;
    }

    private static BufferBlock CreateBlock(int index, IReadOnlyList<MotionCommand> commands)
    {
        // 非零门控等待是本块真实执行的语义，必须进入块哈希；为 0 时保持既有规范化输入不变。
        var canonical = string.Join(";", commands.Select(command => FormattableString.Invariant(
            $"{command.Target.X.Value:R},{command.Target.A.Value:R},{command.Target.B.Value:R},{command.Laser},{command.IsContourBoundary},{(command.SpeedProfile is null ? "none" : "sp")},{command.SpeedProfile?.CruiseSpeed:R},{command.SpeedProfile?.StartSpeed:R},{command.SpeedProfile?.EndSpeed:R},{command.SpeedProfile?.Acceleration:R}{(command.GateDelayMs is 0 ? "" : $",delay{command.GateDelayMs}")}")));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        return new(index, commands, hash);
    }
}
