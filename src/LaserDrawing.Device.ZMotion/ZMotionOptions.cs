using System.Text.Json;
using LaserDrawing.Device;
using LaserDrawing.Domain;

namespace LaserDrawing.Device.ZMotion;

/// <summary>
/// Machine-specific settings. These values must be filled from a signed P0 hardware probe;
/// no axis, output, or status bit is inferred from a demo project at runtime.
/// </summary>
public sealed record ZMotionOptions
{
    public string ControllerIp { get; init; } = "";
    public string NativeLibraryPath { get; init; } = "";
    public string ControllerModel { get; init; } = "ECI3428";
    public string Firmware { get; init; } = "unverified";
    public int XAxis { get; init; } = 0;
    public int AAxis { get; init; } = 1;
    public int BAxis { get; init; } = 2;
    public int BufferAnchorAxis { get; init; } = 0;
    public int LaserOutput { get; init; } = 0;
    public bool LaserActiveHigh { get; init; } = true;
    public int BufferCapacity { get; init; } = 512;
    public int AlarmStatusMask { get; init; } = 0x400000;
    public int HomedStatusMask { get; init; }
    public bool BufferStateVerified { get; init; }
    public bool ReportedLineBufferIsFreeSlots { get; init; }
    public bool BufferedMoveAbsRequiresResume { get; init; }
    public bool MotionCommandsApproved { get; init; }
    public int CancelMode { get; init; } = 2;
    public KinematicCalibration? Kinematics { get; init; }
    public EngineeringConfiguration? Engineering { get; init; }
    public bool IsConnectionConfigured => System.Net.IPAddress.TryParse(ControllerIp, out _) && !string.IsNullOrWhiteSpace(NativeLibraryPath);

    public static ZMotionOptions LoadDefault()
    {
        var configuredPath = Environment.GetEnvironmentVariable("LASERDRAWING_MACHINE_CONFIG");
        var path = string.IsNullOrWhiteSpace(configuredPath)
            ? Path.Combine(AppContext.BaseDirectory, "machine.json")
            : configuredPath;

        if (!File.Exists(path)) return new();
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<ZMotionOptions>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException($"机器配置文件为空或无效：{path}");
    }

    public void ValidateForConnection()
    {
        if (!System.Net.IPAddress.TryParse(ControllerIp, out _))
            throw new InvalidOperationException("未配置有效的真实控制器 IP。请从 machine.sample.json 创建 machine.json 并填写 ControllerIp。");
        if (BufferCapacity is < 2 or > 512)
            throw new InvalidOperationException("BufferCapacity 必须在 2 到 512 之间。");
        if (XAxis < 0 || AAxis < 0 || BAxis < 0 || BufferAnchorAxis < 0 || LaserOutput < 0)
            throw new InvalidOperationException("轴号、缓冲锚定轴和 TTL 输出号必须为非负整数。");
        if (XAxis == AAxis || XAxis == BAxis || AAxis == BAxis)
            throw new InvalidOperationException("X、A、B 必须映射到三个不同的物理轴，不能重复配置轴号。");
    }

    public void ValidateForMotion()
    {
        ValidateForConnection();
        if (!MotionCommandsApproved || !BufferStateVerified || !BufferedMoveAbsRequiresResume || HomedStatusMask == 0)
            throw new InvalidOperationException("真实运动未获 P0 批准。需在 machine.json 明确确认缓冲语义、MoveAbs/Resume 启动语义、回零状态位，并将 MotionCommandsApproved 设为 true。");
        if (Kinematics is null) throw new InvalidOperationException("未配置经批准的机构标定，拒绝真实运动。" );
        Kinematics.Validate();
    }

    public AxisHomingProfile RequireHomingProfile(EngineeringAxis axis)
    {
        ValidateForConnection();
        var profile = Engineering?.ForAxis(axis).Homing;
        if (Engineering is not { Approved: true } || profile is not { Approved: true })
            throw new InvalidOperationException($"{axis} 轴真实回零未获 P0 批准。请在 machine.json 中填写并批准 engineering.{AxisPropertyName(axis)}.homing。");
        profile.Validate(axis);
        return profile;
    }

    public AxisDriveProfile RequireDriveProfile(EngineeringAxis axis)
    {
        ValidateForConnection();
        var profile = Engineering?.ForAxis(axis).Drive;
        if (Engineering is not { Approved: true } || profile is not { Approved: true })
            throw new InvalidOperationException($"{axis} 轴参数/软限位写入未获 P0 批准。请在 machine.json 中填写并批准 engineering.{AxisPropertyName(axis)}.drive。");
        profile.Validate(axis);
        return profile;
    }

    public AxisJogProfile RequireJogProfile(EngineeringAxis axis)
    {
        ValidateForConnection();
        var profile = Engineering?.ForAxis(axis).Jog;
        if (Engineering is not { Approved: true } || profile is not { Approved: true })
            throw new InvalidOperationException($"{axis} 轴真实点动未获 P0 批准。请在 machine.json 中填写并批准 engineering.{AxisPropertyName(axis)}.jog。");
        profile.Validate(axis);
        return profile;
    }

    private static string AxisPropertyName(EngineeringAxis axis) => axis switch { EngineeringAxis.X => "x", EngineeringAxis.A => "a", EngineeringAxis.B => "b", _ => "unknown" };
}

public sealed record EngineeringConfiguration
{
    public bool Approved { get; init; }
    public EngineeringAxisProfile? X { get; init; }
    public EngineeringAxisProfile? A { get; init; }
    public EngineeringAxisProfile? B { get; init; }

    public EngineeringAxisProfile ForAxis(EngineeringAxis axis) => axis switch
    {
        EngineeringAxis.X => X ?? new(),
        EngineeringAxis.A => A ?? new(),
        EngineeringAxis.B => B ?? new(),
        _ => throw new ArgumentOutOfRangeException(nameof(axis))
    };
}

public sealed record EngineeringAxisProfile
{
    public AxisDriveProfile? Drive { get; init; }
    public AxisHomingProfile? Homing { get; init; }
    public AxisJogProfile? Jog { get; init; }
}

public sealed record AxisDriveProfile
{
    public float Units { get; init; }
    public float Speed { get; init; }
    public float Accel { get; init; }
    public float Decel { get; init; }
    public float Sramp { get; init; }
    public float FastDecel { get; init; }
    public float ForwardSoftLimit { get; init; }
    public float ReverseSoftLimit { get; init; }
    public int DatumInput { get; init; } = -1;
    public int ForwardLimitInput { get; init; } = -1;
    public int ReverseLimitInput { get; init; } = -1;
    public int AlarmInput { get; init; } = -1;
    public bool Approved { get; init; }

    public void Validate(EngineeringAxis axis)
    {
        var values = new[] { Units, Speed, Accel, Decel, Sramp, FastDecel, ForwardSoftLimit, ReverseSoftLimit };
        if (values.Any(value => !float.IsFinite(value)) || Units <= 0 || Speed <= 0 || Accel <= 0 || Decel <= 0 || FastDecel <= 0 || Sramp < 0 || ForwardSoftLimit <= ReverseSoftLimit || DatumInput < -1 || ForwardLimitInput < -1 || ReverseLimitInput < -1 || AlarmInput < -1)
            throw new InvalidOperationException($"{axis} 轴驱动参数或软限位无效。请确认单位、速度、加减速和正负限位。" );
    }
}

public sealed record AxisHomingProfile
{
    public int Mode { get; init; }
    public float Speed { get; init; }
    public float Creep { get; init; }
    public float Offset { get; init; }
    public bool UseDriveHoming { get; init; }
    public bool Approved { get; init; }

    public void Validate(EngineeringAxis axis)
    {
        if (Mode < 0 || !float.IsFinite(Speed) || Speed <= 0 || !float.IsFinite(Creep) || Creep <= 0 || !float.IsFinite(Offset))
            throw new InvalidOperationException($"{axis} 轴回零参数无效。模式必须非负，速度与爬行速度必须为正。" );
    }
}

public sealed record AxisJogProfile
{
    public float Speed { get; init; }
    public int StopMode { get; init; } = 2;
    public bool Approved { get; init; }

    public void Validate(EngineeringAxis axis)
    {
        if (!float.IsFinite(Speed) || Speed <= 0 || StopMode < 0)
            throw new InvalidOperationException($"{axis} 轴点动参数无效。速度必须为正，停止模式必须非负。" );
    }
}
