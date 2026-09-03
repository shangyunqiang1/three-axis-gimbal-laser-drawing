using System.Security.Cryptography;
using System.Text;

namespace LaserDrawing.Domain;

public enum LaserGate { Off, On }

public sealed record MotionCommand(AxisPoint Target, LaserGate Laser, bool IsContourBoundary = false);
public sealed record BufferBlock(int Index, IReadOnlyList<MotionCommand> Commands, string Sha256)
{
    public bool IsValid(int capacity) =>
        Commands.Count is > 1 and <= 512 && Commands.Count <= capacity &&
        Commands[0].Laser == LaserGate.Off && Commands[^1].Laser == LaserGate.Off &&
        Commands.Aggregate(0, (depth, command) => depth + (command.Laser == LaserGate.On ? 1 : -1)) <= 0;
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

/// <summary>Deterministic, calibrated-model placeholder for offline planning. Real DH values are supplied after HIL calibration.</summary>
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

public sealed class TrajectoryPlanner(IKinematicsModel kinematics)
{
    public PlanSnapshot Plan(IReadOnlyList<PaperPoint> contour, PaperSetup setup, Recipe recipe)
    {
        var errors = setup.Validate().Concat(recipe.Validate()).ToArray();
        if (errors.Length > 0) throw new InvalidOperationException(string.Join(" ", errors));
        if (contour.Count < 2) throw new InvalidOperationException("至少需要两个轨迹点。");

        var commands = new List<MotionCommand>();
        AxisPoint? previous = null;
        foreach (var point in contour)
        {
            var result = kinematics.Inverse(point, previous);
            if (!result.IsSuccess) throw new InvalidOperationException(result.Error);
            previous = result.Value;
            commands.Add(new(result.Value!, commands.Count == 0 ? LaserGate.Off : LaserGate.On));
        }
        commands.Add(new(commands[^1].Target, LaserGate.Off, true));
        var compiler = new BufferCompiler();
        var blocks = compiler.Compile(commands, recipe.EffectiveBufferCapacity);
        var material = string.Join("|", blocks.Select(x => x.Sha256));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
        return new PlanSnapshot(Guid.NewGuid().ToString("N"), hash, blocks, TimeSpan.FromSeconds(contour.Count / recipe.DrawingSpeedMmPerSecond));
    }
}

public sealed class BufferCompiler
{
    public IReadOnlyList<BufferBlock> Compile(IReadOnlyList<MotionCommand> commands, int capacity)
    {
        if (capacity is < 2 or > 512) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (commands.Count < 2 || commands[0].Laser != LaserGate.Off || commands[^1].Laser != LaserGate.Off)
            throw new InvalidOperationException("完整缓冲块必须以 TTL 关闭开始和结束。");
        if (commands.Count > capacity) throw new InvalidOperationException("单个亮光轮廓超过有效缓冲容量，默认拒绝拆分。");

        var canonical = string.Join(";", commands.Select(x => $"{x.Target.X.Value:R},{x.Target.A.Value:R},{x.Target.B.Value:R},{x.Laser}"));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        return [new BufferBlock(0, commands.ToArray(), hash)];
    }
}
