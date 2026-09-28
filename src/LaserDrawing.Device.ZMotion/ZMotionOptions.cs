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
    /// <summary>
    /// 发出开光信号后，控制器运动队列在开始绘制前等待的毫秒数（0 与现状一致）。属于规划输入，
    /// 经配方快照进入计划；在线修改只影响下一次预检规划，不向控制器写入任何参数。
    /// </summary>
    public int LaserOnDelayMs { get; init; } = 0;
    /// <summary>发出关光信号后，运动队列在下一条运动前等待的毫秒数（0 与现状一致）。</summary>
    public int LaserOffDelayMs { get; init; } = 0;
    /// <summary>
    /// 打包位置（操作员「到打包位置」动作的目标位姿）：X 为 mm，A/B 为 °。设备工程师在工程页面维护；
    /// 任一分量未配置（null）时该动作明确拒绝，不猜测默认位置。
    /// </summary>
    public double? PackingPositionX { get; init; }
    public double? PackingPositionA { get; init; }
    public double? PackingPositionB { get; init; }
    public int BufferCapacity { get; init; } = 512;
    public int AlarmStatusMask { get; init; } = 0x400000;
    public int HomedStatusMask { get; init; }
    public bool BufferStateVerified { get; init; }
    // ZAux_Direct_GetRemain_LineBuffer reports available line slots, not queued instructions.
    public bool ReportedLineBufferIsFreeSlots { get; init; } = true;
    public bool BufferedMoveAbsRequiresResume { get; init; }
    /// <summary>
    /// Line slots the controller keeps allocated after the queue has fully drained (verified on the field
    /// ECI3428: idle axes, MOVES_BUFFERED=0, VECTOR_BUFFERED=0, yet REMAIN_LINE_BUFFER returns capacity-1 —
    /// the last merged segment stays held for a potential continuation). Gates must not wait for the buffer
    /// to read exactly full again; they prove a drain with the moves/vector readbacks plus this slack.
    /// </summary>
    public int DrainedLineSlotHold { get; init; } = 1;
    public int CancelMode { get; init; } = 2;
    /// <summary>
    /// 流式缓冲块批量下发（默认开启）：把块内 MOVEABS/MOVEABSSP 与 SP 速度参数拼成多行 RTBasic
    /// 字符串，用一次 ZAux_DirectCommand 事务代替逐指令一次往返，消除高密度轨迹的补给吞吐瓶颈。
    /// 连接后的首次预装会用「两行 MERGE 写 + 读回核验」探测控制器的多行解析能力，探测失败自动
    /// 整会话回退到逐指令单发。现场若需回退老行为，把本字段改为 false。
    /// </summary>
    public bool StreamingBulkUploadEnabled { get; init; } = true;
    /// <summary>单条批量串的字节预算（含行分隔符）。官方示例拼接守卫为 1000 字符，默认 768 留出余量。</summary>
    public int StreamingBulkChunkBytes { get; init; } = 768;
    public KinematicCalibration? Kinematics { get; init; }
    public EngineeringConfiguration? Engineering { get; init; }
    public bool IsConnectionConfigured => System.Net.IPAddress.TryParse(ControllerIp, out _);
    public bool CanVerifyHoming => HomedStatusMask != 0 ||
        Engineering is { X.Homing.UseDriveHoming: true, A.Homing.UseDriveHoming: true, B.Homing.UseDriveHoming: true };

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
        ValidateLaserDelay("开光等待时间 laserOnDelayMs", LaserOnDelayMs);
        ValidateLaserDelay("关光等待时间 laserOffDelayMs", LaserOffDelayMs);
        if (DrainedLineSlotHold is < 0 or > 64)
            throw new InvalidOperationException("drainedLineSlotHold 必须在 0 到 64 之间。");
        if (DrainedLineSlotHold >= BufferCapacity)
            throw new InvalidOperationException("drainedLineSlotHold 必须小于 bufferCapacity。");
        if (StreamingBulkChunkBytes is < 128 or > 1000)
            throw new InvalidOperationException("streamingBulkChunkBytes 必须在 128 到 1000 之间。");
        if (XAxis == AAxis || XAxis == BAxis || AAxis == BAxis)
            throw new InvalidOperationException("X、A、B 必须映射到三个不同的物理轴，不能重复配置轴号。");
    }

    public void ValidateForMotion()
    {
        ValidateForConnection();
        if (!BufferStateVerified)
            throw new InvalidOperationException("真实运动配置不完整：bufferStateVerified=false，尚未核验缓冲读数语义。");
        // Kept only for compatibility with existing machine.json files. The streaming protocol explicitly
        // pauses and verifies AXISSTATUS bit 23 before it writes any buffered instruction, then resumes once.
        // It no longer assumes a configuration flag can prove the controller's runtime state.
        if (!CanVerifyHoming)
            throw new InvalidOperationException("真实运动配置不完整：尚未配置可核验的回零状态读取方式。");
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

    /// <summary>界面、配置文件与运行时共用的等待参数校验：非负整数毫秒，上限与配方一致，不静默截断。</summary>
    internal static void ValidateLaserDelay(string fieldName, int milliseconds)
    {
        if (milliseconds is < 0 or > Recipe.MaxLaserDelayMs)
            throw new InvalidOperationException($"{fieldName} 必须为 0～{Recipe.MaxLaserDelayMs} 之间的整数毫秒。");
    }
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

    /// <summary>
    /// Whether this axis's JOG+ button is mapped to the decreasing coordinate direction. Which way the mechanism
    /// physically moves for a positive coordinate change is fixed by the drive and the mechanics, and the app
    /// cannot read it — a machine whose JOG+ was found to run the other way is corrected here instead of by
    /// rewiring or re-commissioning the drive. Only the manual relative jog flips: homing, absolute positioning
    /// and drawing keep the coordinate convention, so the setting cannot push the machine outside the coordinates
    /// a trajectory was planned in.
    /// </summary>
    public bool InvertDirection { get; init; }

    public void Validate(EngineeringAxis axis, string axisPropertyName = "x")
    {
        if (!float.IsFinite(Speed) || Speed <= 0 || StopMode < 0)
            throw new InvalidOperationException($"{axis} 轴点动参数无效。速度必须为正，停止模式必须非负。" );
        if (!float.IsFinite(MaxDistance) || MaxDistance < 0)
            throw new InvalidOperationException(
                $"{axis} 轴点动最大步进距离无效：machine.json 的 engineering.{axisPropertyName}.jog.maxDistance 不得为负（本轴单位；0 或不配置表示由界面输入决定）。" );
    }
}
