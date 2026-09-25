using System.Security.Cryptography;
using System.Text;

namespace LaserDrawing.Domain;

public enum LaserGate { Off, On }

/// <summary>Per-segment ZMotion SP speeds in the controller's three-axis interpolation-vector units.</summary>
public sealed record SegmentSpeedProfile(double CruiseSpeed, double StartSpeed, double EndSpeed)
{
    public bool IsValid => double.IsFinite(CruiseSpeed) && double.IsFinite(StartSpeed) && double.IsFinite(EndSpeed) &&
        CruiseSpeed > 0 && StartSpeed >= 0 && EndSpeed >= 0 && StartSpeed <= CruiseSpeed && EndSpeed <= CruiseSpeed;
}

public sealed record MotionCommand(
    AxisPoint Target,
    LaserGate Laser,
    bool IsContourBoundary = false,
    SegmentSpeedProfile? SpeedProfile = null);
public sealed record BufferBlock(int Index, IReadOnlyList<MotionCommand> Commands, string Sha256)
{
    /// <summary>Number of controller queue instructions: every move plus each queued MOVE_OP transition.</summary>
    public int ControllerInstructionCount
    {
        get
        {
            var currentGate = LaserGate.Off;
            var count = 0;
            foreach (var command in Commands)
            {
                if (command.Laser != currentGate) count++;
                count++;
                currentGate = command.Laser;
            }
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

public sealed record PlanSnapshot(string Id, string Hash, IReadOnlyList<BufferBlock> Blocks, TimeSpan EstimatedDuration)
{
    public ArtworkPlanProvenance? ArtworkProvenance { get; init; }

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

public sealed class CalibratedKinematicsModel(KinematicCalibration calibration, Func<SoftLimits> limitsProvider) : IPaperSetupKinematicsModel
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

    public KinematicsResult<AxisPoint> Inverse(PaperPoint point, PaperSetup setup, AxisPoint? previous)
    {
        try
        {
            calibration.Validate();
            if (setup.Validate().Count != 0) return KinematicsResult<AxisPoint>.Failure("纸面参数无效，无法执行结构逆解。" );
            var x = setup.CenterX.Value;
            var distance = setup.CorrectedDistance.Value;
            var du = point.U.Value - setup.CenterX.Value;
            var dv = point.V.Value - setup.VerticalOffsetZ.Value;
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
                if (Math.Sqrt(eu * eu + ev * ev) <= 1e-5)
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
        return KinematicsResult<PaperPoint>.Success(new(
            new(setup.CenterX.Value + Dot(delta, paperU)),
            new(setup.VerticalOffsetZ.Value + Dot(delta, paperV))));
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

public sealed class TrajectoryPlanner(IKinematicsModel kinematics)
{
    /// <summary>
    /// A cancellation-aware upper bound for the inverse-kinematic points in one plan.  This prevents a bad
    /// tolerance or segment-length setting from allocating an unbounded command list while still allowing a
    /// plan to span many controller buffer blocks.
    /// </summary>
    private const int MaximumExecutionPointCount = 100_000;

    public PlanSnapshot Plan(IReadOnlyList<PaperPoint> contour, PaperSetup setup, Recipe recipe, CancellationToken cancellationToken = default)
        => PlanContours([contour], setup, recipe, cancellationToken);

    /// <summary>Plans each imported contour independently so laser-on motion never bridges separate CAD entities.</summary>
    public PlanSnapshot PlanContours(IReadOnlyList<IReadOnlyList<PaperPoint>> contours, PaperSetup setup, Recipe recipe, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var errors = setup.Validate().Concat(recipe.Validate()).ToArray();
        if (errors.Length > 0) throw new InvalidOperationException(string.Join(" ", errors));
        if (contours.Count == 0 || contours.Any(contour => contour.Count < 2))
            throw new InvalidOperationException("每个轨迹轮廓至少需要两个点。");

        var commands = new List<MotionCommand>();
        var executionContours = new List<IReadOnlyList<PaperPoint>>(contours.Count);
        var executionPointCount = 0;
        // 演示动作序列：先关激光（本命令为 TTL 关闭状态）并回到待机位，再开始绘制；绘制结束后按同一规则回到待机位。
        // 空移腿与绘制命令同属一份计划，所以预检会按控制器软限位一并校验待机点，而不是只在演示中途才发现不可达。
        var standby = new AxisPoint(setup.CenterX, new(0), new(0));
        commands.Add(new MotionCommand(standby, LaserGate.Off));
        AxisPoint? previous = null;
        var drawingSeconds = 0.0;
        foreach (var contour in contours)
        {
            var contourStart = commands.Count;
            var contourSegments = new List<PlannedSegment>();
            var executionContour = new List<PaperPoint> { contour[0] };
            EnsureExecutionPointCapacity(ref executionPointCount, cancellationToken);
            for (var index = 0; index < contour.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var point = contour[index];
                if (!double.IsFinite(point.U.Value) || !double.IsFinite(point.V.Value))
                    throw new InvalidOperationException("轨迹坐标必须为有限数值。");
                if (Math.Abs(point.U.Value - setup.CenterX.Value) > setup.Width.Value / 2 + 1e-9 ||
                    Math.Abs(point.V.Value - setup.VerticalOffsetZ.Value) > setup.Height.Value / 2 + 1e-9)
                    throw new InvalidOperationException("轨迹点超出本次纸面打印区域。");
                var result = Inverse(point, setup, previous);
                if (!result.IsSuccess) throw new InvalidOperationException(result.Error);
                if (index == 0) commands.Add(new(result.Value!, LaserGate.Off));
                else AppendSegment(contour[index - 1], point, previous!, result.Value!, 0);
                previous = commands[^1].Target;
            }
            commands.Add(new(commands[^1].Target, LaserGate.Off, true));
            drawingSeconds += ApplySpeedProfiles(commands, contourSegments, recipe);

            void AppendSegment(PaperPoint start, PaperPoint end, AxisPoint startAxes, AxisPoint endAxes, int depth)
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
                    if (!projected.IsSuccess) throw new InvalidOperationException(projected.Error);
                    var du = projected.Value!.U.Value - (start.U.Value * (1 - t) + end.U.Value * t);
                    var dv = projected.Value.V.Value - (start.V.Value * (1 - t) + end.V.Value * t);
                    if (!double.IsFinite(du) || !double.IsFinite(dv))
                        throw new InvalidOperationException("机构反投影包含无效数值。");
                    if (Math.Sqrt(du * du + dv * dv) > recipe.SegmentToleranceMm) acceptable = false;
                }
                if (acceptable)
                {
                    // The buffer compiler later divides this continuous, laser-on contour into independently
                    // safe streaming blocks.  Do not apply a per-block limit here: it would reject valid dense
                    // paths before the streaming coordinator has a chance to replenish the controller queue.
                    EnsureExecutionPointCapacity(ref executionPointCount, cancellationToken);
                    commands.Add(new(endAxes, LaserGate.On));
                    contourSegments.Add(new PlannedSegment(commands.Count - 1, start, end, startAxes, endAxes));
                    executionContour.Add(end);
                    return;
                }
                if (depth >= 16) throw new InvalidOperationException("轨迹细分达到上限，仍无法满足纸面投影容差。");
                var middle = new PaperPoint(new(start.U.Value / 2 + end.U.Value / 2), new(start.V.Value / 2 + end.V.Value / 2));
                var inverse = Inverse(middle, setup, startAxes);
                if (!inverse.IsSuccess) throw new InvalidOperationException(inverse.Error);
                AppendSegment(start, middle, startAxes, inverse.Value!, depth + 1);
                // Recompute the endpoint using the chosen midpoint branch for continuous IK models.
                var final = Inverse(end, setup, commands[^1].Target);
                if (!final.IsSuccess) throw new InvalidOperationException(final.Error);
                AppendSegment(middle, end, commands[^1].Target, final.Value!, depth + 1);
            }
            executionContours.Add(executionContour.ToArray());
        }
        // 收尾空移并入最后一块：保留轮廓的关闭命令，再补一条回待机的空移，由它承担块边界。缓冲块必须以
        // TTL 关闭开始和结束，且不允许只剩一个命令的尾块，所以边界标记随空移腿一起后移。
        commands[^1] = commands[^1] with { IsContourBoundary = false };
        commands.Add(new MotionCommand(standby, LaserGate.Off, IsContourBoundary: true));
        cancellationToken.ThrowIfCancellationRequested();
        var compiler = new BufferCompiler();
        var blocks = compiler.Compile(commands, recipe.EffectiveBufferCapacity);
        // Include the planning inputs: identical points with a different recipe are a different plan.
        var material = System.Text.Json.JsonSerializer.Serialize(new { setup, recipe, kinematics.ModelVersion, Blocks = blocks.Select(x => x.Sha256).ToArray() });
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
        if (!double.IsFinite(drawingSeconds) || drawingSeconds <= 0 || drawingSeconds >= TimeSpan.MaxValue.TotalSeconds)
            throw new InvalidOperationException("轨迹长度或理论绘制时长超出有效范围。");
        cancellationToken.ThrowIfCancellationRequested();
        return new PlanSnapshot(Guid.NewGuid().ToString("N"), hash, blocks, TimeSpan.FromSeconds(drawingSeconds))
        {
            ExecutionContours = executionContours.ToArray()
        };
    }

    private static void EnsureExecutionPointCapacity(ref int pointCount, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (pointCount >= MaximumExecutionPointCount)
            throw new InvalidOperationException($"轨迹规划点数超过 {MaximumExecutionPointCount:N0} 点上限；请增大最大线段长度或放宽容差后重新预检。");
        pointCount++;
    }

    private static double ApplySpeedProfiles(List<MotionCommand> commands, IReadOnlyList<PlannedSegment> segments, Recipe recipe)
    {
        if (segments.Count == 0) throw new InvalidOperationException("轮廓不包含有效绘制段。");

        var lengths = segments.Select(segment => segment.PaperLength).ToArray();
        if (lengths.Any(length => !double.IsFinite(length) || length <= 1e-9))
            throw new InvalidOperationException("轨迹不能包含零长度或无效的绘制段。");

        // A straight junction retains the requested speed; sharp turns progressively reduce it,
        // and a reversal stops.  Backward then forward passes make every short segment obey the
        // configured paper-space deceleration and acceleration constraints.
        var junctionSpeeds = new double[segments.Count + 1];
        for (var index = 1; index < junctionSpeeds.Length - 1; index++)
            junctionSpeeds[index] = recipe.DrawingSpeedMmPerSecond * CornerSpeedFactor(segments[index - 1], segments[index]);

        for (var index = segments.Count - 1; index >= 0; index--)
            junctionSpeeds[index] = Math.Min(junctionSpeeds[index], ReachableSpeed(junctionSpeeds[index + 1], lengths[index], recipe.CornerAccelerationMmPerSecondSquared));
        for (var index = 0; index < segments.Count; index++)
            junctionSpeeds[index + 1] = Math.Min(junctionSpeeds[index + 1], ReachableSpeed(junctionSpeeds[index], lengths[index], recipe.CornerAccelerationMmPerSecondSquared));

        var seconds = 0.0;
        for (var index = 0; index < segments.Count; index++)
        {
            var segment = segments[index];
            var scale = segment.AxisLength / lengths[index];
            if (!double.IsFinite(scale) || scale <= 0)
                throw new InvalidOperationException("纸面轨迹无法映射为有效的三轴插补向量。");

            seconds += SegmentDuration(lengths[index], junctionSpeeds[index], junctionSpeeds[index + 1],
                recipe.DrawingSpeedMmPerSecond, recipe.CornerAccelerationMmPerSecondSquared);
            commands[segment.CommandIndex] = commands[segment.CommandIndex] with
            {
                SpeedProfile = new SegmentSpeedProfile(
                    recipe.DrawingSpeedMmPerSecond * scale,
                    junctionSpeeds[index] * scale,
                    junctionSpeeds[index + 1] * scale)
            };
        }
        return seconds;
    }

    private static double CornerSpeedFactor(PlannedSegment previous, PlannedSegment next)
    {
        var previousU = (previous.End.U.Value - previous.Start.U.Value) / previous.PaperLength;
        var previousV = (previous.End.V.Value - previous.Start.V.Value) / previous.PaperLength;
        var nextU = (next.End.U.Value - next.Start.U.Value) / next.PaperLength;
        var nextV = (next.End.V.Value - next.Start.V.Value) / next.PaperLength;
        var dot = Math.Clamp(previousU * nextU + previousV * nextV, -1, 1);
        return Math.Sqrt((1 + dot) / 2);
    }

    private static double ReachableSpeed(double terminalSpeed, double length, double acceleration) =>
        Math.Sqrt(Math.Max(0, terminalSpeed * terminalSpeed + 2 * acceleration * length));

    private static double SegmentDuration(double length, double startSpeed, double endSpeed, double cruiseSpeed, double acceleration)
    {
        var peakSpeed = Math.Min(cruiseSpeed,
            Math.Sqrt(Math.Max(0, (2 * acceleration * length + startSpeed * startSpeed + endSpeed * endSpeed) / 2)));
        var accelerationTime = (peakSpeed - startSpeed) / acceleration;
        var decelerationTime = (peakSpeed - endSpeed) / acceleration;
        var cruiseDistance = length - (peakSpeed * peakSpeed - startSpeed * startSpeed) / (2 * acceleration) -
            (peakSpeed * peakSpeed - endSpeed * endSpeed) / (2 * acceleration);
        var seconds = accelerationTime + Math.Max(0, cruiseDistance) / peakSpeed + decelerationTime;
        if (!double.IsFinite(seconds) || seconds <= 0) throw new InvalidOperationException("速度规划产生了无效的理论绘制时长。");
        return seconds;
    }

    private sealed record PlannedSegment(int CommandIndex, PaperPoint Start, PaperPoint End, AxisPoint StartAxes, AxisPoint EndAxes)
    {
        public double PaperLength => Math.Sqrt(Math.Pow(End.U.Value - Start.U.Value, 2) + Math.Pow(End.V.Value - Start.V.Value, 2));
        public double AxisLength => Math.Sqrt(Math.Pow(EndAxes.X.Value - StartAxes.X.Value, 2) + Math.Pow(EndAxes.A.Value - StartAxes.A.Value, 2) + Math.Pow(EndAxes.B.Value - StartAxes.B.Value, 2));
    }

    private KinematicsResult<AxisPoint> Inverse(PaperPoint point, PaperSetup setup, AxisPoint? previous) =>
        kinematics is IPaperSetupKinematicsModel structural ? structural.Inverse(point, setup, previous) : kinematics.Inverse(point, previous);

    private KinematicsResult<PaperPoint> Forward(AxisPoint axes, PaperSetup setup) =>
        kinematics is IPaperSetupKinematicsModel structural ? structural.Forward(axes, setup) : kinematics.Forward(axes);
}

public sealed class BufferCompiler
{
    public IReadOnlyList<BufferBlock> Compile(IReadOnlyList<MotionCommand> commands, int capacity)
    {
        if (capacity is < 2 or > 512) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (commands.Count < 2 || commands[0].Laser != LaserGate.Off || commands[^1].Laser != LaserGate.Off)
            throw new InvalidOperationException("完整缓冲块必须以 TTL 关闭开始和结束。");
        var blockCapacity = Math.Min(capacity, 128);
        if (commands.Any(command => command.Laser == LaserGate.On) && blockCapacity < 5)
            throw new InvalidOperationException("有效缓冲容量不足：至少需要 5 条控制器指令才能封装一段亮光 MOVE 和块尾关激光命令。");

        var contours = SplitAtContourBoundaries(commands);
        var blocks = new List<IReadOnlyList<MotionCommand>>();
        var pending = new List<MotionCommand>();
        foreach (var contour in contours)
        {
            foreach (var chunk in SplitContourIntoSafeChunks(contour, blockCapacity))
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
    /// their speed profiles) are never changed into travel moves.
    /// </summary>
    private static IReadOnlyList<IReadOnlyList<MotionCommand>> SplitContourIntoSafeChunks(
        IReadOnlyList<MotionCommand> contour, int capacity)
    {
        if (new BufferBlock(0, contour, "").IsValid(capacity)) return [contour];

        var chunks = new List<IReadOnlyList<MotionCommand>>();
        var current = new List<MotionCommand>();
        foreach (var command in contour)
        {
            // A bright move reserves room for the safety close.  Ordinary off moves are also checked: the
            // final contour-off plus the return-to-standby leg can otherwise overflow a block that was exactly
            // full after its last bright move.
            var wouldOverflow = command.Laser == LaserGate.On
                ? WouldNotFitWithClosingOff(current, command, capacity)
                : WouldNotFit(current, command, capacity);
            if (wouldOverflow)
            {
                if (current.Any(existing => existing.Laser == LaserGate.On))
                {
                    if (current[^1].Laser == LaserGate.On)
                        current.Add(new MotionCommand(current[^1].Target, LaserGate.Off));
                    var endpoint = current[^1];
                    chunks.Add(current.ToArray());
                    current = [new MotionCommand(endpoint.Target, LaserGate.Off)];
                }
                else
                {
                    // The first physical block can contain two TTL-off travel commands (standby then contour
                    // start).  On a very small valid queue, send that travel leg first and start the bright
                    // block at the contour start.  A single off command cannot be emitted as a BufferBlock.
                    if (current.Count < 2)
                        throw new InvalidOperationException("有效缓冲容量无法在亮光段前保留必要的 TTL 关闭起点。");
                    chunks.Add(current.ToArray());
                    current = [new MotionCommand(current[^1].Target, LaserGate.Off)];
                }
            }
            current.Add(command);
        }
        if (current.Count > 0) chunks.Add(current.ToArray());

        if (chunks.Any(chunk => !new BufferBlock(0, chunk, "").IsValid(capacity)))
            throw new InvalidOperationException("轨迹无法拆分为满足控制器容量且首尾激光关闭的缓冲块。");
        return chunks;
    }

    private static bool WouldNotFitWithClosingOff(IReadOnlyList<MotionCommand> current, MotionCommand nextOn, int capacity)
    {
        var candidate = current.Concat([nextOn, new MotionCommand(nextOn.Target, LaserGate.Off)]).ToArray();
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
        var canonical = string.Join(";", commands.Select(command => FormattableString.Invariant($"{command.Target.X.Value:R},{command.Target.A.Value:R},{command.Target.B.Value:R},{command.Laser},{command.IsContourBoundary},{(command.SpeedProfile is null ? "none" : "sp")},{command.SpeedProfile?.CruiseSpeed:R},{command.SpeedProfile?.StartSpeed:R},{command.SpeedProfile?.EndSpeed:R}")));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        return new(index, commands, hash);
    }
}
