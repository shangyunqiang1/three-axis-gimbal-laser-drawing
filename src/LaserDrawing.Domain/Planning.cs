using System.Security.Cryptography;
using System.Text;

namespace LaserDrawing.Domain;

public enum LaserGate { Off, On }

public sealed record MotionCommand(AxisPoint Target, LaserGate Laser, bool IsContourBoundary = false);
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
        Commands.All(command => double.IsFinite(command.Target.X.Value) && double.IsFinite(command.Target.A.Value) && double.IsFinite(command.Target.B.Value));
}

public sealed record PlanSnapshot(string Id, string Hash, IReadOnlyList<BufferBlock> Blocks, TimeSpan EstimatedDuration);

public interface IKinematicsModel
{
    string ModelVersion { get; }
    KinematicsResult<AxisPoint> Inverse(PaperPoint point, AxisPoint? previous);
    KinematicsResult<PaperPoint> Forward(AxisPoint axes);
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
        var axes = new AxisPoint(point.U, new Degrees(point.V.Value / 10), new Degrees(-point.V.Value / 20));
        return limits.Contains(axes) ? KinematicsResult<AxisPoint>.Success(axes) : KinematicsResult<AxisPoint>.Failure("纸面点不可达或超出软限位。");
    }

    public KinematicsResult<PaperPoint> Forward(AxisPoint axes) =>
        limits.Contains(axes)
            ? KinematicsResult<PaperPoint>.Success(new(new Millimeters(axes.X.Value), new Millimeters(axes.A.Value * 10)))
            : KinematicsResult<PaperPoint>.Failure("轴坐标超出软限位。");
}

/// <summary>
/// P0-approved two-dimensional calibration of paper U/V to the three directly reported servo coordinates.
/// Coefficients are obtained from the mechanical/DH calibration procedure; the software never adds an implicit zero offset.
/// </summary>
public sealed record KinematicCalibration(
    string Version,
    double XFromU,
    double XFromV,
    double XOffset,
    double AFromU,
    double AFromV,
    double AOffset,
    double BFromU,
    double BFromV,
    double BOffset,
    bool Approved)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Version)) throw new InvalidOperationException("缺少机构标定版本。" );
        if (!Approved) throw new InvalidOperationException("机构标定尚未通过 P0 批准。" );
        var values = new[] { XFromU, XFromV, XOffset, AFromU, AFromV, AOffset, BFromU, BFromV, BOffset };
        if (values.Any(value => !double.IsFinite(value))) throw new InvalidOperationException("机构标定包含无效数值。" );
        var determinant = AFromU * BFromV - AFromV * BFromU;
        if (Math.Abs(determinant) < 1e-9) throw new InvalidOperationException("机构标定的 A/B 映射不可逆，无法验证纸面反投影。" );
    }
}

public sealed class CalibratedKinematicsModel(KinematicCalibration calibration, SoftLimits limits) : IKinematicsModel
{
    public string ModelVersion => calibration.Version;

    public KinematicsResult<AxisPoint> Inverse(PaperPoint point, AxisPoint? previous)
    {
        try
        {
            calibration.Validate();
            var axes = new AxisPoint(
                new Millimeters(calibration.XFromU * point.U.Value + calibration.XFromV * point.V.Value + calibration.XOffset),
                new Degrees(calibration.AFromU * point.U.Value + calibration.AFromV * point.V.Value + calibration.AOffset),
                new Degrees(calibration.BFromU * point.U.Value + calibration.BFromV * point.V.Value + calibration.BOffset));
            return limits.Contains(axes) ? KinematicsResult<AxisPoint>.Success(axes) : KinematicsResult<AxisPoint>.Failure("纸面点映射后超出已批准的 X/A/B 软限位。" );
        }
        catch (InvalidOperationException ex) { return KinematicsResult<AxisPoint>.Failure(ex.Message); }
    }

    public KinematicsResult<PaperPoint> Forward(AxisPoint axes)
    {
        try
        {
            calibration.Validate();
            if (!limits.Contains(axes)) return KinematicsResult<PaperPoint>.Failure("轴坐标超出已批准的 X/A/B 软限位。" );
            var a = axes.A.Value - calibration.AOffset;
            var b = axes.B.Value - calibration.BOffset;
            var determinant = calibration.AFromU * calibration.BFromV - calibration.AFromV * calibration.BFromU;
            var u = (a * calibration.BFromV - calibration.AFromV * b) / determinant;
            var v = (calibration.AFromU * b - a * calibration.BFromU) / determinant;
            return KinematicsResult<PaperPoint>.Success(new(new Millimeters(u), new Millimeters(v)));
        }
        catch (InvalidOperationException ex) { return KinematicsResult<PaperPoint>.Failure(ex.Message); }
    }
}

public sealed class TrajectoryPlanner(IKinematicsModel kinematics)
{
    public PlanSnapshot Plan(IReadOnlyList<PaperPoint> contour, PaperSetup setup, Recipe recipe)
        => PlanContours([contour], setup, recipe);

    /// <summary>Plans each imported contour independently so laser-on motion never bridges separate CAD entities.</summary>
    public PlanSnapshot PlanContours(IReadOnlyList<IReadOnlyList<PaperPoint>> contours, PaperSetup setup, Recipe recipe)
    {
        var errors = setup.Validate().Concat(recipe.Validate()).ToArray();
        if (errors.Length > 0) throw new InvalidOperationException(string.Join(" ", errors));
        if (contours.Count == 0 || contours.Any(contour => contour.Count < 2))
            throw new InvalidOperationException("每个轨迹轮廓至少需要两个点。");

        var commands = new List<MotionCommand>();
        foreach (var contour in contours)
        {
            AxisPoint? previous = null;
            for (var index = 0; index < contour.Count; index++)
            {
                var point = contour[index];
                var result = kinematics.Inverse(point, previous);
                if (!result.IsSuccess) throw new InvalidOperationException(result.Error);
                previous = result.Value;
                commands.Add(new(result.Value!, index == 0 ? LaserGate.Off : LaserGate.On));
            }
            commands.Add(new(commands[^1].Target, LaserGate.Off, true));
        }
        var compiler = new BufferCompiler();
        var blocks = compiler.Compile(commands, recipe.EffectiveBufferCapacity);
        var material = string.Join("|", blocks.Select(x => x.Sha256));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
        return new PlanSnapshot(Guid.NewGuid().ToString("N"), hash, blocks, TimeSpan.FromSeconds(contours.Sum(contour => contour.Count) / recipe.DrawingSpeedMmPerSecond));
    }
}

public sealed class BufferCompiler
{
    public IReadOnlyList<BufferBlock> Compile(IReadOnlyList<MotionCommand> commands, int capacity)
    {
        if (capacity is < 2 or > 512) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (commands.Count < 2 || commands[0].Laser != LaserGate.Off || commands[^1].Laser != LaserGate.Off)
            throw new InvalidOperationException("完整缓冲块必须以 TTL 关闭开始和结束。");
        var contours = SplitAtContourBoundaries(commands);
        var blocks = new List<IReadOnlyList<MotionCommand>>();
        var pending = new List<MotionCommand>();
        foreach (var contour in contours)
        {
            if (!new BufferBlock(0, contour, "").IsValid(capacity))
                throw new InvalidOperationException("单个亮光轮廓连同 MOVE_OP TTL 队列指令超过有效缓冲容量，默认拒绝拆分。");
            var combined = pending.Concat(contour).ToArray();
            if (pending.Count > 0 && new BufferBlock(0, combined, "").ControllerInstructionCount > capacity)
            {
                blocks.Add(pending.ToArray());
                pending.Clear();
            }
            pending.AddRange(contour);
        }
        if (pending.Count > 0) blocks.Add(pending.ToArray());
        return blocks.Select((block, index) => CreateBlock(index, block)).ToArray();
    }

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
        var canonical = string.Join(";", commands.Select(command => $"{command.Target.X.Value:R},{command.Target.A.Value:R},{command.Target.B.Value:R},{command.Laser}"));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        return new(index, commands, hash);
    }
}
