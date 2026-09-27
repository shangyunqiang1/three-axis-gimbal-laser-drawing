using LaserDrawing.Domain;

namespace LaserDrawing.Device;

public enum ConnectionState { Offline, Connected, Unknown }
public enum OutputState { Off, On, Unknown }

public sealed record AxisInputs(bool? Datum, bool? ForwardLimit, bool? ReverseLimit, bool? Alarm);
public sealed record AxisSnapshot(
    AxisPoint Position,
    bool Homed,
    bool Alarm,
    bool Moving,
    AxisInputs? Inputs = null,
    double? CommandPosition = null,
    double? PlannedSpeed = null)
{
    public bool SoftLimitActive { get; init; }
}
/// <summary>
/// Controller queue state. When <paramref name="Verified"/> is false the controller's buffer semantics have
/// not been confirmed yet, so <paramref name="AcceptedItems"/> is not meaningful and <paramref name="IsEmpty"/>
/// is conservatively false: motion gates must keep refusing until the semantics are frozen. Messages and
/// navigation may use <paramref name="Verified"/> to say "not confirmed" instead of claiming a full buffer.
/// </summary>
public sealed record BufferSnapshot(
    int Capacity,
    int AcceptedItems,
    bool IsEmpty,
    int? MovesBuffered = null,
    double? RemainingVectorDistance = null,
    bool Verified = true);
public sealed record DeviceSnapshot(
    DateTimeOffset CapturedAt,
    ConnectionState Connection,
    AxisSnapshot X,
    AxisSnapshot A,
    AxisSnapshot B,
    OutputState Laser,
    BufferSnapshot Buffer);

public sealed record DeviceIdentity(string ControllerModel, string Firmware, int BufferCapacity);
public sealed record AcceptedBlock(int BlockIndex, int AcceptedItems);

/// <summary>
/// 一个轴在控制器上当前生效的驱动速度/加速度参数（用该轴自身的工程单位：X 为 mm，A/B 为 °）。
/// 轨迹规划用它核验各轴速度与加减速需求；null 表示控制器无法报告该参数——此时不做该核验，也不假装已核验。
/// FromController 区分控制器读回值与离线兜底的配置值；读回失败时保持上一次读回值（或配置）生效。
/// SrampMilliseconds 是该轴的 S 曲线平滑时间（毫秒）；读不到时为 0（不参与估时），不阻塞速度/加速度读回。
/// Configured* 与读取时间戳供界面展示值来源，与 AxisMotionLimits 的软限位元数据同构。
/// </summary>
public sealed record AxisDynamicProfile(double Speed, double Accel, bool FromController = false,
    double SrampMilliseconds = 0)
{
    public bool IsUsable => double.IsFinite(Speed) && Speed > 0 && double.IsFinite(Accel) && Accel > 0;
    public DateTimeOffset? ControllerReadAt { get; init; }
    public DateTimeOffset? ControllerReadAttemptedAt { get; init; }
    public bool? LastControllerReadSucceeded { get; init; }
    public double? ConfiguredSpeed { get; init; }
    public double? ConfiguredAccel { get; init; }
    public double? ConfiguredSrampMilliseconds { get; init; }
}

/// <summary>Appends complete, laser-off-terminated blocks while motion consumes the queue.
/// Null means insufficient space and guarantees that no instruction was written.</summary>
public interface IStreamingMotionController
{
    Task<AcceptedBlock?> TryAppendAsync(BufferBlock block, CancellationToken cancellationToken);
}
public sealed record MachineConfigurationApplyResult(bool Reconnected, int AppliedAxisProfiles);
public enum EngineeringAxis { X, A, B }

/// <summary>
/// Limits a manual (hold-to-run) move must respect, in the axis's own engineering unit. The jog distance is the
/// travel budget of one press and may be zero when the configuration does not carry one — the operator sets the
/// budget per press; the soft limits are null when the configuration does not carry them, which means "cannot be
/// checked here" — the controller still enforces its own limits.
/// </summary>
public sealed record AxisMotionLimits(
    double MaxJogDistance,
    double? ForwardSoftLimit = null,
    double? ReverseSoftLimit = null,
    bool SoftLimitsFromController = false)
{
    /// <summary>
    /// Whether the configuration maps this axis's JOG+ button to the decreasing coordinate direction. Which way
    /// the mechanism moves for a positive coordinate change is a property of the drive and the mechanics, so a
    /// machine that was found to jog the wrong way is corrected here; the coordinator then flips the relative jog
    /// of that axis only and leaves homing, absolute positioning and drawing on the coordinate convention.
    /// </summary>
    public bool JogDirectionInverted { get; init; }

    /// <summary>The fallback values from machine.json, shown alongside the controller readback for diagnosis.</summary>
    public double? ConfiguredForwardSoftLimit { get; init; }
    public double? ConfiguredReverseSoftLimit { get; init; }
    /// <summary>Most recent successful controller read and most recent attempt.</summary>
    public DateTimeOffset? ControllerReadAt { get; init; }
    public DateTimeOffset? ControllerReadAttemptedAt { get; init; }
    public bool? LastControllerReadSucceeded { get; init; }
}

/// <summary>Applies a validated machine configuration to an already-connected controller.</summary>
public interface IMachineConfigurationApplier
{
    Task<MachineConfigurationApplyResult> ApplyMachineConfigurationAsync(string configurationJson, CancellationToken cancellationToken);
}

/// <summary>
/// 支持以配方待机动作速度执行单轴绝对定位，并可选地保持激光输出状态不变（操作员在手动激光开启期间
/// 使用「到待机位置 / 到打包位置」观察光斑）。capability interface 的实现契约：
/// <paramref name="speed"/> 是配方待机动作速度（纸面 mm/s 语义）——X 轴直接以该速度行驶；A/B 轴按
/// 各自点动速度与 X 点动速度的配置比例缩放（speed 等于 X 点动速度时与既有定位节奏完全一致），
/// 且都以该轴驱动速度上限封顶；为 null 时沿用该轴点动速度。<paramref name="keepLaserState"/> 为
/// true 时实现不得改变 TTL 输出（也不得先关光再动）；为 false 时与既有定位一致，先确保激光关闭。
/// </summary>
public interface IStandbyPositioningController
{
    Task MoveAxisToAsync(EngineeringAxis axis, double position, double? speed, bool keepLaserState, CancellationToken cancellationToken);
}

/// <summary>Dispatches a validated multi-axis positioning action after one idle check, so the first axis starting
/// does not prevent the remaining targets from being sent.</summary>
public interface IMultiAxisPositioningController
{
    Task MoveAxesToAsync(IReadOnlyDictionary<EngineeringAxis, double> targets, double? speed,
        bool keepLaserState, CancellationToken cancellationToken);
}

/// <summary>
/// Replaces only the in-memory homing offsets used by subsequent homing commands. Persisting the
/// values remains the configuration editor's responsibility; no motion is started by this operation.
/// </summary>
public interface IHomingOffsetConfigurationApplier
{
    Task ApplyHomingOffsetsAsync(IReadOnlyDictionary<EngineeringAxis, float> offsets, CancellationToken cancellationToken);
}

/// <summary>
/// Replaces only the in-memory per-axis JOG direction mapping used by subsequent manual jogs. Like the homing
/// offsets, persisting the values stays the configuration editor's responsibility and no motion starts here.
/// </summary>
public interface IJogDirectionConfigurationApplier
{
    Task ApplyJogDirectionsAsync(IReadOnlyDictionary<EngineeringAxis, bool> inverted, CancellationToken cancellationToken);
}

/// <summary>Enables the configured machine axes and verifies the controller-side enable readback.</summary>
public interface IAxisEnableController
{
    Task EnableAxesAsync(CancellationToken cancellationToken);
}

/// <summary>A transient safety condition (alarm or motion) that requires waiting before auto-enable.</summary>
public sealed class AxisEnableDeferredException(string message) : InvalidOperationException(message);

/// <summary>
/// Updates only the endpoint used for future connection attempts. This is deliberately separate
/// from <see cref="IMachineConfigurationApplier"/>: changing an offline IP must never write axis
/// settings, I/O, or any other value to a controller.
/// </summary>
public interface IControllerEndpointConfigurationApplier
{
    Task UpdateControllerEndpointAsync(string controllerIp, CancellationToken cancellationToken);
}

public interface IMotionController : IAsyncDisposable
{
    /// <summary>Validates local drawing configuration without issuing device commands.</summary>
    void ValidateMotionConfiguration() { }
    Task<DeviceIdentity> ConnectAsync(CancellationToken cancellationToken);
    Task<DeviceSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken);
    Task<AcceptedBlock> PreloadAsync(BufferBlock block, CancellationToken cancellationToken);
    Task StartPreloadedAsync(int blockIndex, CancellationToken cancellationToken);
    /// <summary>
    /// Requests direct manual laser output. Implementations must perform
    /// their own authoritative interlocks and readback; callers must still turn it off explicitly.
    /// </summary>
    Task RequestManualLaserOnAsync(CancellationToken cancellationToken) =>
        Task.FromException(new NotSupportedException("当前控制器不支持手动真实激光测试。"));
    /// <summary>
    /// Updates the TTL output channel, active level and the laser on/off delays at runtime without
    /// restarting the application. The delays never touch the controller: they are planning inputs that
    /// take effect with the next precheck. Implementations must leave the output de-energized and verify
    /// the new mapping before reporting success.
    /// </summary>
    Task ApplyLaserConfigurationAsync(int output, bool activeHigh, int laserOnDelayMs, int laserOffDelayMs, CancellationToken cancellationToken) =>
        Task.FromException(new NotSupportedException("当前控制器不支持在线更新 TTL 配置。"));
    Task RequestImmediateLaserOffAsync(CancellationToken cancellationToken);
    Task CancelAndClearAsync(CancellationToken cancellationToken);
    Task StartHomingAsync(EngineeringAxis axis, CancellationToken cancellationToken);
    /// <summary>
    /// Marks all axes as homing-confirmed without any motion. Bus drives report their homing outcome only
    /// until the next stop or mode change, so after an application restart a still-powered machine reads back
    /// unhomed although the datum from the earlier homing is intact; this lets the operator acknowledge that
    /// state. Implementations must refuse while an axis is moving, alarmed or in a soft limit, and must scope
    /// the acknowledgement to the current connection: after the machine itself loses power the axes must
    /// re-home for real.
    /// </summary>
    Task ConfirmHomingAsync(CancellationToken cancellationToken) =>
        Task.FromException(new NotSupportedException("当前控制器不支持人工确认回零。"));
    Task ApplyAxisProfileAsync(EngineeringAxis axis, CancellationToken cancellationToken);
    /// <summary>
    /// 该轴当前生效的驱动速度/加速度参数（轴自身工程单位），无法报告时返回 null。
    /// 实现应优先读回控制器自身的 SPEED/ACCEL 参数（与软限位同一刷新节奏），
    /// machine.json 驱动参数只作离线兜底；供规划核验动态约束。
    /// </summary>
    AxisDynamicProfile? TryGetDynamicProfile(EngineeringAxis axis) => null;
    /// <summary>
    /// Starts the bounded half of a hold-to-run jog: a relative move of <paramref name="distance"/> (negative
    /// moves the other way) at the commissioning (jog) speed. The controller decelerates into the offset and stops
    /// there by itself, so one press can never travel further than the operator's budget however long the button
    /// is held — the budget does not depend on when the caller notices the axis has arrived. The caller still owns
    /// the early release, which stops the move with <see cref="StopAxisAsync"/>.
    /// </summary>
    Task StartJogAsync(EngineeringAxis axis, double distance, CancellationToken cancellationToken);
    Task StopAxisAsync(EngineeringAxis axis, CancellationToken cancellationToken);
    /// <summary>
    /// Starts a single-axis absolute move at the commissioning (jog) speed. The caller owns the hold-to-run
    /// semantics: it must stop the axis when the operator releases. Implementations refuse the move when the
    /// configuration carries a homing status bit and the axis is not homed.
    /// </summary>
    Task MoveAxisToAsync(EngineeringAxis axis, double position, CancellationToken cancellationToken) =>
        Task.FromException(new NotSupportedException("当前控制器不支持单轴定位。"));
    /// <summary>
    /// Reports the travel limit a hold-to-run move must respect, in the axis's own engineering unit.
    /// Null means the controller cannot report it, and hold-to-run motion must then be refused rather than
    /// run unbounded; the soft limits are null when the configuration does not carry them.
    /// </summary>
    AxisMotionLimits? TryGetAxisMotionLimits(EngineeringAxis axis) => null;

    /// <summary>
    /// Re-reads the axis soft limits and the drive speed/acceleration registers from the controller itself
    /// (RTSys owns them there; the local configuration only carries the last known values for offline
    /// operation). Returns false when the controller does not answer, in which case the configured values
    /// stay in force.
    /// </summary>
    Task<bool> RefreshSoftLimitsAsync(CancellationToken cancellationToken) => Task.FromResult(false);
}
