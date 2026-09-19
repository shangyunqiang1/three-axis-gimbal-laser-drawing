using System.Text.Json;
using LaserDrawing.Device;
using LaserDrawing.Domain;

namespace LaserDrawing.Device.ZMotion;

/// <summary>
/// Machine-specific settings. These values must be filled from verified controller documentation and hardware measurements;
/// no axis, output, or status bit is inferred from a demo project at runtime.
/// </summary>
public sealed record ZMotionOptions
{
    public string ControllerIp { get; init; } = "";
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
    public int CancelMode { get; init; } = 2;
    public KinematicCalibration? Kinematics { get; init; }
    public EngineeringConfiguration? Engineering { get; init; }
    public bool IsConnectionConfigured => System.Net.IPAddress.TryParse(ControllerIp, out _);

    public static ZMotionOptions LoadDefault() => LoadDefaultWithStatus().Options;

    public static ZMotionOptions Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new InvalidOperationException("配置内容不能为空。");
        return JsonSerializer.Deserialize<ZMotionOptions>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("配置 JSON 无效。");
    }

    public static MachineConfigurationLoadResult LoadDefaultWithStatus()
    {
        var configuredPath = Environment.GetEnvironmentVariable("LASERDRAWING_MACHINE_CONFIG");
        var path = string.IsNullOrWhiteSpace(configuredPath)
            ? Path.Combine(AppContext.BaseDirectory, "machine.json")
            : configuredPath;
        var fullPath = Path.GetFullPath(path);

        var createdTemplate = false;
        if (!File.Exists(path))
        {
            var templatePath = Path.Combine(AppContext.BaseDirectory, "machine.sample.json");
            if (!File.Exists(templatePath))
                throw new InvalidOperationException($"未找到机器配置模板：{templatePath}");

            try
            {
                File.Copy(templatePath, path);
                createdTemplate = true;
            }
            catch (UnauthorizedAccessException error)
            {
                return new(new(), fullPath, false,
                    $"无法在以下位置创建 machine.json：{fullPath}。请确认该目录具有写入权限，或设置 LASERDRAWING_MACHINE_CONFIG 指向可写目录。\n{error.Message}");
            }
            catch (IOException error) when (!File.Exists(path))
            {
                return new(new(), fullPath, false,
                    $"无法在以下位置创建 machine.json：{fullPath}。请确认目录存在且可写，或设置 LASERDRAWING_MACHINE_CONFIG 指向可写目录。\n{error.Message}");
            }
        }

        var json = File.ReadAllText(path);
        var options = Parse(json);
        return new(options, fullPath, createdTemplate);
    }

    public void ValidateForConnection()
    {
        if (!System.Net.IPAddress.TryParse(ControllerIp, out _))
            throw new InvalidOperationException("未配置有效的真实控制器 IP。请填写 machine.json 中的 ControllerIp。");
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
        if (!BufferStateVerified || !BufferedMoveAbsRequiresResume || HomedStatusMask == 0)
            throw new InvalidOperationException("真实运动配置不完整。请在 machine.json 中确认缓冲语义、MoveAbs/Resume 启动语义和回零状态位。");
        if (Kinematics is null) throw new InvalidOperationException("未配置机构标定，拒绝真实运动。" );
        Kinematics.Validate();
    }

    public AxisHomingProfile RequireHomingProfile(EngineeringAxis axis)
    {
        ValidateForConnection();
        var profile = Engineering?.ForAxis(axis).Homing;
        if (profile is null)
            throw new InvalidOperationException($"{axis} 轴缺少回零参数。请在 machine.json 中填写 engineering.{AxisPropertyName(axis)}.homing。");
        profile.Validate(axis);
        return profile;
    }

    public AxisDriveProfile RequireDriveProfile(EngineeringAxis axis)
    {
        ValidateForConnection();
        var profile = Engineering?.ForAxis(axis).Drive;
        if (profile is null)
            throw new InvalidOperationException($"{axis} 轴缺少驱动参数。请在 machine.json 中填写 engineering.{AxisPropertyName(axis)}.drive。");
        profile.Validate(axis);
        return profile;
    }

    public AxisJogProfile RequireJogProfile(EngineeringAxis axis)
    {
        ValidateForConnection();
        var profile = Engineering?.ForAxis(axis).Jog;
        if (profile is null)
            throw new InvalidOperationException($"{axis} 轴缺少点动参数。请在 machine.json 中填写 engineering.{AxisPropertyName(axis)}.jog。");
        profile.Validate(axis, AxisPropertyName(axis));
        return profile;
    }

    private static string AxisPropertyName(EngineeringAxis axis) => axis switch { EngineeringAxis.X => "x", EngineeringAxis.A => "a", EngineeringAxis.B => "b", _ => "unknown" };
}

public sealed record MachineConfigurationLoadResult(
    ZMotionOptions Options,
    string Path,
    bool CreatedTemplate,
    string? TemplateCreationError = null);

public sealed record EngineeringConfiguration
{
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
    /// <summary>
    /// Initial travel budget of one hold-to-run press, in the axis's engineering unit (mm for X, degrees for A/B).
    /// It bounds both JOG and positioning and is offered to the operator as the starting value of the per-axis
    /// input; zero or negative means "not configured" and the operator input falls back to its own default.
    /// The value actually enforced always comes from the operator input, so the axis can never run unbounded.
    /// </summary>
    public float MaxDistance { get; init; }

    public void Validate(EngineeringAxis axis, string axisPropertyName = "x")
    {
        if (!float.IsFinite(Speed) || Speed <= 0 || StopMode < 0)
            throw new InvalidOperationException($"{axis} 轴点动参数无效。速度必须为正，停止模式必须非负。" );
        if (!float.IsFinite(MaxDistance) || MaxDistance < 0)
            throw new InvalidOperationException(
                $"{axis} 轴点动最大步进距离无效：machine.json 的 engineering.{axisPropertyName}.jog.maxDistance 不得为负（本轴单位；0 或不配置表示由界面输入决定）。" );
    }
}
