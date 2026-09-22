using LaserDrawing.Device;
using LaserDrawing.Domain;
using System.Globalization;
using System.Text;

namespace LaserDrawing.Device.ZMotion;

/// <summary>
/// Serialized ECI3428 adapter. It connects to a real controller only; it never falls back to a simulator.
/// Motion validates the configured buffer, homing, and controller semantics before execution.
/// </summary>
public sealed class ZMotionController : IMotionController, IMachineConfigurationApplier, IControllerEndpointConfigurationApplier, IHomingOffsetConfigurationApplier, IAxisEnableController
{
    private ZMotionOptions _options;
    private readonly IZMotionNative _native;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IntPtr _handle;
    private bool _connected;
    private int _preloadedSemanticCommands;
    private int? _preloadedBlockIndex;
    private int _preloadedControllerInstructions;
    private readonly Dictionary<EngineeringAxis, (double Forward, double Reverse)> _controllerSoftLimits = [];
    private DateTimeOffset? _lastSoftLimitReadAt;
    private DateTimeOffset? _lastSoftLimitReadAttemptedAt;
    private bool? _lastSoftLimitReadSucceeded;

    public ZMotionController(ZMotionOptions options, IZMotionNative? native = null)
    {
        _options = options;
        _native = native ?? new ZMotionNative();
    }

    public async Task<DeviceIdentity> ConnectAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return ConnectCore();
        }
        catch (DllNotFoundException ex)
        {
            throw new InvalidOperationException("无法加载应用目录中的 zauxdll.dll。请确认使用完整的 x64 发布包。", ex);
        }
        catch (EntryPointNotFoundException ex)
        {
            throw new InvalidOperationException("zauxdll.dll 不包含所需的 ECI3428 SDK 入口。请核对 DLL 版本。", ex);
        }
        finally { _gate.Release(); }
    }

    public async Task<MachineConfigurationApplyResult> ApplyMachineConfigurationAsync(string configurationJson, CancellationToken cancellationToken)
    {
        var updated = ZMotionOptions.Parse(configurationJson);
        updated.ValidateForConnection();
        var configuredProfiles = ConfiguredDriveAxes(updated).ToArray();
        foreach (var axis in configuredProfiles) updated.RequireDriveProfile(axis);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureConnected();
            EnsureConfigurationIdle();
            EnsureLaserOutputOff(updated.LaserOutput, updated.LaserActiveHigh);

            var previous = _options;
            var reconnect = !string.Equals(previous.ControllerIp, updated.ControllerIp, StringComparison.OrdinalIgnoreCase);
            _options = updated;
            try
            {
                if (reconnect)
                {
                    CloseHandle();
                    ConnectCore();
                }

                foreach (var axis in configuredProfiles)
                    ApplyAxisProfileUnsafe(axis);
            }
            catch
            {
                if (reconnect)
                {
                    CloseHandle();
                    _options = previous;
                    try { ConnectCore(); } catch { /* retain the original error */ }
                }
                else
                {
                    _options = previous;
                }
                throw;
            }

            return new(reconnect, configuredProfiles.Length);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Changes the endpoint for a subsequent connection attempt without touching the controller.
    /// This is used to recover from a wrong IP while the controller is offline.
    /// </summary>
    public async Task UpdateControllerEndpointAsync(string controllerIp, CancellationToken cancellationToken)
    {
        if (!System.Net.IPAddress.TryParse(controllerIp?.Trim(), out _))
            throw new InvalidOperationException("控制器 IP 必须是有效的 IPv4 或 IPv6 地址。");

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_connected)
                throw new InvalidOperationException("控制器已连接，不能在当前会话中更改连接地址。");
            _options = _options with { ControllerIp = controllerIp.Trim() };
        }
        finally { _gate.Release(); }
    }

    public async Task ApplyHomingOffsetsAsync(IReadOnlyDictionary<EngineeringAxis, float> offsets, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(offsets);
        foreach (var axis in new[] { EngineeringAxis.X, EngineeringAxis.A, EngineeringAxis.B })
            if (!offsets.TryGetValue(axis, out var offset) || !float.IsFinite(offset))
                throw new InvalidOperationException($"{axis} 轴总线回零偏移必须是有效的有限数值。");

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var engineering = _options.Engineering ?? new EngineeringConfiguration();
            _options = _options with
            {
                Engineering = engineering with
                {
                    X = WithHomingOffset(engineering.X, offsets[EngineeringAxis.X]),
                    A = WithHomingOffset(engineering.A, offsets[EngineeringAxis.A]),
                    B = WithHomingOffset(engineering.B, offsets[EngineeringAxis.B])
                }
            };
        }
        finally { _gate.Release(); }
    }

    private static EngineeringAxisProfile WithHomingOffset(EngineeringAxisProfile? profile, float offset)
    {
        profile ??= new EngineeringAxisProfile();
        return profile with { Homing = (profile.Homing ?? new AxisHomingProfile()) with { Offset = offset } };
    }

    public async Task EnableAxesAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureConnected();
            if (_options.AlarmStatusMask == 0)
                throw new InvalidOperationException("未配置有效的伺服报警状态位，拒绝自动使能。");

            var axes = new[] { _options.XAxis, _options.AAxis, _options.BAxis };
            foreach (var axis in axes)
            {
                var telemetry = ReadAxisTelemetry(axis);
                if ((telemetry.Status & _options.AlarmStatusMask) != 0)
                    throw new AxisEnableDeferredException($"控制器轴 {axis} 存在伺服报警，等待报警解除后自动使能。");
                if (telemetry.Idle != -1)
                    throw new AxisEnableDeferredException($"控制器轴 {axis} 未停止，等待停止后自动使能。");
            }

            var enabledByThisCall = new List<int>();
            try
            {
                foreach (var axis in axes)
                {
                    var enabled = 0;
                    Check("ZAux_Direct_GetAxisEnable", _native.GetAxisEnable(_handle, axis, ref enabled));
                    if (enabled != 0) continue;
                    Check("ZAux_Direct_SetAxisEnable", _native.SetAxisEnable(_handle, axis, 1));
                    enabledByThisCall.Add(axis);
                }

                foreach (var axis in axes)
                {
                    var enabled = 0;
                    Check("ZAux_Direct_GetAxisEnable", _native.GetAxisEnable(_handle, axis, ref enabled));
                    if (enabled == 0)
                        throw new InvalidOperationException($"控制器轴 {axis} 自动使能后读回仍为关闭。");
                }
            }
            catch
            {
                foreach (var axis in enabledByThisCall)
                    _native.SetAxisEnable(_handle, axis, 0);
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    public async Task<DeviceSnapshot> ReadSnapshotAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureConnected();
            var xTelemetry = ReadAxisTelemetry(_options.XAxis);
            var aTelemetry = ReadAxisTelemetry(_options.AAxis);
            var bTelemetry = ReadAxisTelemetry(_options.BAxis);
            var position = new AxisPoint(new Millimeters(xTelemetry.Position), new Degrees(aTelemetry.Position), new Degrees(bTelemetry.Position));
            var x = ToAxisSnapshot(position, xTelemetry, ReadAxisInputs(EngineeringAxis.X));
            var a = ToAxisSnapshot(position, aTelemetry, ReadAxisInputs(EngineeringAxis.A));
            var b = ToAxisSnapshot(position, bTelemetry, ReadAxisInputs(EngineeringAxis.B));
            uint output = 0;
            Check("ZAux_Direct_GetOp", _native.GetOp(_handle, _options.LaserOutput, ref output));
            var lineBuffer = 0;
            Check("ZAux_Direct_GetRemain_LineBuffer", _native.GetRemainLineBuffer(_handle, _options.BufferAnchorAxis, ref lineBuffer));
            var movesBuffered = 0;
            Check("ZAux_Direct_GetMovesBuffered", _native.GetMovesBuffered(_handle, _options.BufferAnchorAxis, ref movesBuffered));
            float remainingVectorDistance = 0;
            Check("ZAux_Direct_GetVectorBuffered", _native.GetVectorBuffered(_handle, _options.BufferAnchorAxis, ref remainingVectorDistance));

            var laserOn = _options.LaserActiveHigh ? output != 0 : output == 0;
            return new DeviceSnapshot(
                DateTimeOffset.UtcNow,
                ConnectionState.Connected,
                x,
                a,
                b,
                laserOn ? OutputState.On : OutputState.Off,
                TranslateBuffer(lineBuffer, movesBuffered, remainingVectorDistance));
        }
        catch
        {
            _connected = false;
            InvalidatePreloadedBlock();
            throw;
        }
        finally { _gate.Release(); }
    }

    public async Task<AcceptedBlock> PreloadAsync(BufferBlock block, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            InvalidatePreloadedBlock();
            EnsureConnected();
            _options.ValidateForMotion();
            if (!block.IsValid(_options.BufferCapacity))
                throw new InvalidOperationException("待加载缓冲块不符合已批准的控制器容量或 TTL 配对要求。");
            if (block.Commands.Any(command => !float.IsFinite((float)command.Target.X.Value) ||
                !float.IsFinite((float)command.Target.A.Value) || !float.IsFinite((float)command.Target.B.Value)))
                throw new InvalidOperationException("轨迹坐标超出控制器单精度数值范围，拒绝加载整个缓冲块。");
            if (block.Commands.Any(command => command.SpeedProfile is { } speed &&
                (!float.IsFinite((float)speed.CruiseSpeed) || !float.IsFinite((float)speed.StartSpeed) ||
                 !float.IsFinite((float)speed.EndSpeed) || speed.CruiseSpeed <= 0 ||
                 speed.StartSpeed < 0 || speed.EndSpeed < 0 ||
                 speed.StartSpeed > speed.CruiseSpeed || speed.EndSpeed > speed.CruiseSpeed)))
                throw new InvalidOperationException("SP 速度规划包含无效数值，拒绝加载整个缓冲块。");

            SetLaserImmediately(false);
            var axes = new[] { _options.XAxis, _options.AAxis, _options.BAxis };
            Check("ZAux_Direct_SetMerge", _native.SetMerge(_handle, axes[0], 1));
            var currentGate = LaserGate.Off;
            foreach (var command in block.Commands)
            {
                if (command.Laser != currentGate)
                {
                    Check("ZAux_Direct_MoveOp", _native.MoveOp(_handle, _options.BufferAnchorAxis, _options.LaserOutput, ToNativeOutput(command.Laser == LaserGate.On)));
                    currentGate = command.Laser;
                }

                var target = command.Target;
                var positions = new[] { (float)target.X.Value, (float)target.A.Value, (float)target.B.Value };
                if (command.SpeedProfile is { } speed)
                {
                    Check("ZAux_Direct_SetForceSpeed", _native.SetForceSpeed(_handle, axes[0], (float)speed.CruiseSpeed));
                    Check("ZAux_Direct_SetStartMoveSpeed", _native.SetStartMoveSpeed(_handle, axes[0], (float)speed.StartSpeed));
                    Check("ZAux_Direct_SetEndMoveSpeed", _native.SetEndMoveSpeed(_handle, axes[0], (float)speed.EndSpeed));
                    Check("ZAux_Direct_MoveAbsSp", _native.MoveAbsSp(_handle, axes.Length, axes, positions));
                }
                else
                {
                    Check("ZAux_Direct_MoveAbs", _native.MoveAbs(_handle, axes.Length, axes, positions));
                }
            }

            if (currentGate != LaserGate.Off)
                Check("ZAux_Direct_MoveOp", _native.MoveOp(_handle, _options.BufferAnchorAxis, _options.LaserOutput, ToNativeOutput(false)));

            _preloadedControllerInstructions = block.ControllerInstructionCount;
            var reportedLineBuffer = 0;
            Check("ZAux_Direct_GetRemain_LineBuffer", _native.GetRemainLineBuffer(_handle, _options.BufferAnchorAxis, ref reportedLineBuffer));
            var acceptedInstructions = TranslateBuffer(reportedLineBuffer).AcceptedItems;
            if (acceptedInstructions != _preloadedControllerInstructions)
            {
                var expectedInstructions = _preloadedControllerInstructions;
                _preloadedSemanticCommands = 0;
                _preloadedControllerInstructions = 0;
                throw new InvalidOperationException($"控制器缓冲读回为 {acceptedInstructions} 项，期望 {expectedInstructions} 项；拒绝启动。");
            }
            _preloadedSemanticCommands = block.Commands.Count;
            _preloadedBlockIndex = block.Index;
            return new AcceptedBlock(block.Index, _preloadedSemanticCommands);
        }
        finally { _gate.Release(); }
    }

    public async Task StartPreloadedAsync(int blockIndex, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var expectedIndex = _preloadedBlockIndex;
            var acceptedCommands = _preloadedSemanticCommands;
            InvalidatePreloadedBlock();
            EnsureConnected();
            _options.ValidateForMotion();
            if (acceptedCommands == 0 || expectedIndex != blockIndex)
                throw new InvalidOperationException("请求块号与已验证的预装载缓冲块不一致，或该块已启动，拒绝启动真实运动。");
            Check("ZAux_Direct_MoveResume", _native.MoveResume(_handle, _options.BufferAnchorAxis));
        }
        finally { _gate.Release(); }
    }

    public async Task RequestImmediateLaserOffAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureConnected();
            SetLaserImmediately(false);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Energizes the configured TTL output and verifies its actual state.
    /// </summary>
    public async Task RequestManualLaserOnAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureConnected();
            try
            {
                SetLaserImmediately(true);
                EnsureLaserOutputOn(_options.LaserOutput, _options.LaserActiveHigh);
            }
            catch
            {
                // Never leave an unconfirmed ON request energized. Preserve the original failure.
                try { SetLaserImmediately(false); } catch { }
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Switches the TTL output channel/active level in place. Both the previous and the new output are
    /// forced OFF, and the new mapping is read back, so a stale ON level cannot leak across the change.
    /// </summary>
    public async Task ApplyLaserConfigurationAsync(int output, bool activeHigh, CancellationToken cancellationToken)
    {
        if (output < 0) throw new InvalidOperationException("TTL 输出号必须为非负整数。");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var previous = _options;
            if (!_connected)
            {
                _options = previous with { LaserOutput = output, LaserActiveHigh = activeHigh };
                return;
            }

            try
            {
                SetLaserImmediately(false);
                _options = previous with { LaserOutput = output, LaserActiveHigh = activeHigh };
                SetLaserImmediately(false);
                EnsureLaserOutputOff(output, activeHigh);
            }
            catch
            {
                // Best effort: de-energize the attempted mapping, then the previous one, before rolling back.
                try { SetLaserImmediately(false); } catch { }
                _options = previous;
                try { SetLaserImmediately(false); } catch { }
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    public async Task CancelAndClearAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            InvalidatePreloadedBlock();
            EnsureConnected();
            foreach (var axis in new[] { _options.XAxis, _options.AAxis, _options.BAxis }.Distinct())
                Check("ZAux_Direct_Single_Cancel", _native.SingleCancel(_handle, axis, _options.CancelMode));
            _preloadedSemanticCommands = 0;
            _preloadedControllerInstructions = 0;
        }
        finally { _gate.Release(); }
    }

    private void InvalidatePreloadedBlock()
    {
        _preloadedBlockIndex = null;
        _preloadedSemanticCommands = 0;
        _preloadedControllerInstructions = 0;
    }

    public async Task StartHomingAsync(EngineeringAxis axis, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureConnected();
            var profile = _options.RequireHomingProfile(axis);
            EnsureEngineeringIdle();
            var axisNumber = AxisNumber(axis);
            Check("ZAux_Direct_SetSpeed", _native.SetSpeed(_handle, axisNumber, profile.Speed));
            Check("ZAux_Direct_SetCreep", _native.SetCreep(_handle, axisNumber, profile.Creep));
            if (profile.UseDriveHoming)
            {
                Check("ZAux_BusCmd_SetDatumOffpos", _native.SetDatumOffpos(_handle, (uint)axisNumber, profile.Offset));
                var actualOffset = 0f;
                Check("ZAux_BusCmd_GetDatumOffpos", _native.GetDatumOffpos(_handle, (uint)axisNumber, ref actualOffset));
                var tolerance = Math.Max(0.0001f, Math.Abs(profile.Offset) * 0.00001f);
                if (Math.Abs(actualOffset - profile.Offset) > tolerance)
                    throw new InvalidOperationException($"{axis} 轴总线回零偏移写入后读回不一致：期望 {profile.Offset:R}，实际 {actualOffset:R}。");
                Check("ZAux_BusCmd_Datum", _native.BusDatum(_handle, (uint)axisNumber, (uint)profile.Mode));
            }
            else
            {
                var response = new StringBuilder(256);
                var offset = profile.Offset.ToString("R", CultureInfo.InvariantCulture);
                Check("ZAux_DirectCommand", _native.DirectCommand(_handle, $"DATUM_OFFSET({axisNumber}) = {offset}", response, response.Capacity));
                Check("ZAux_Direct_Single_Datum", _native.SingleDatum(_handle, axisNumber, profile.Mode));
            }
        }
        finally { _gate.Release(); }
    }

    public async Task ApplyAxisProfileAsync(EngineeringAxis axis, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureConnected();
            EnsureEngineeringIdle();
            ApplyAxisProfileUnsafe(axis);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Runs one hold-to-run jog as a relative move: the axis accelerates to the commissioning speed, travels the
    /// commanded offset and decelerates into it, so the travel budget is enforced by the move itself rather than by
    /// whoever watches the position readback. The caller still owns the release, which stops the move through
    /// <see cref="StopAxisAsync"/>.
    /// </summary>
    public async Task StartJogAsync(EngineeringAxis axis, double distance, CancellationToken cancellationToken)
    {
        var offset = (float)distance;
        if (!float.IsFinite(offset)) throw new ArgumentOutOfRangeException(nameof(distance), "点动距离必须是有效的有限数值。");
        if (offset == 0) throw new ArgumentOutOfRangeException(nameof(distance), "点动距离不能为 0：请先在界面上输入大于 0 的点动最大步进。");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureConnected();
            var profile = _options.RequireJogProfile(axis);
            EnsureEngineeringIdle();
            var axisNumber = AxisNumber(axis);
            Check("ZAux_Direct_SetSpeed", _native.SetSpeed(_handle, axisNumber, profile.Speed));
            Check("ZAux_Direct_Single_Move", _native.SingleMove(_handle, axisNumber, offset));
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Moves one axis to an absolute position at the commissioning (jog) speed. This is the positioning half of
    /// hold-to-run: the caller owns the release, so the move must be stopped by <see cref="StopAxisAsync"/>.
    /// A homing status bit is required and must report homed, so positioning can never start on an unhomed axis.
    /// </summary>
    public async Task MoveAxisToAsync(EngineeringAxis axis, double position, CancellationToken cancellationToken)
    {
        var target = (float)position;
        if (!float.IsFinite(target)) throw new ArgumentOutOfRangeException(nameof(position), "目标坐标必须是有效的有限数值。");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureConnected();
            var profile = _options.RequireJogProfile(axis);
            EnsureHomedForPositioning(axis);
            EnsureEngineeringIdle();
            var axisNumber = AxisNumber(axis);
            Check("ZAux_Direct_SetSpeed", _native.SetSpeed(_handle, axisNumber, profile.Speed));
            Check("ZAux_Direct_Single_MoveAbs", _native.SingleMoveAbs(_handle, axisNumber, target));
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Reports the configuration's starting travel budget (0 when it carries none) and the soft limits in force.
    /// The enforced budget always comes from the operator input, and the move itself stops at the offset it was
    /// given, so a missing configuration value cannot turn into unbounded motion.
    /// </summary>
    public AxisMotionLimits? TryGetAxisMotionLimits(EngineeringAxis axis)
    {
        var profile = _options.Engineering?.ForAxis(axis);
        if (profile?.Jog is not { } jog) return null;
        var configuredForward = ValidConfiguredSoftLimits(profile.Drive) ? profile.Drive!.ForwardSoftLimit : (double?)null;
        var configuredReverse = ValidConfiguredSoftLimits(profile.Drive) ? profile.Drive!.ReverseSoftLimit : (double?)null;
        double? forward = null, reverse = null;
        var fromController = false;
        // The controller is the authority for soft limits; the configuration below is only the offline fallback.
        if (_controllerSoftLimits.TryGetValue(axis, out var controller) && controller.Forward > controller.Reverse)
        {
            forward = controller.Forward;
            reverse = controller.Reverse;
            fromController = true;
        }
        else if (profile.Drive is { ForwardSoftLimit: not 0, ReverseSoftLimit: not 0 } drive && drive.ForwardSoftLimit > drive.ReverseSoftLimit)
        {
            forward = drive.ForwardSoftLimit;
            reverse = drive.ReverseSoftLimit;
        }
        return new AxisMotionLimits(jog.MaxDistance, forward, reverse, fromController)
        {
            ConfiguredForwardSoftLimit = configuredForward,
            ConfiguredReverseSoftLimit = configuredReverse,
            ControllerReadAt = _lastSoftLimitReadAt,
            ControllerReadAttemptedAt = _lastSoftLimitReadAttemptedAt,
            LastControllerReadSucceeded = _lastSoftLimitReadSucceeded
        };
    }

    private static bool ValidConfiguredSoftLimits(AxisDriveProfile? drive) =>
        drive is { ForwardSoftLimit: not 0, ReverseSoftLimit: not 0 } && drive.ForwardSoftLimit > drive.ReverseSoftLimit;

    /// <summary>
    /// Reads FS_LIMIT / RS_LIMIT for the three axes. A read that does not answer leaves the previous values
    /// (or the configuration) in force instead of inventing a limit.
    /// </summary>
    public async Task<bool> RefreshSoftLimitsAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureConnected();
            return ReadSoftLimitsCore();
        }
        finally { _gate.Release(); }
    }

    private bool ReadSoftLimitsCore()
    {
        var attemptedAt = DateTimeOffset.Now;
        _lastSoftLimitReadAttemptedAt = attemptedAt;
        var read = new Dictionary<EngineeringAxis, (double Forward, double Reverse)>();
        foreach (var axis in ConfiguredMotionAxes())
        {
            var number = AxisNumber(axis);
            if (!TryQueryAxisValue($"?FS_LIMIT({number})", out var forward) ||
                !TryQueryAxisValue($"?RS_LIMIT({number})", out var reverse) ||
                forward <= reverse)
            {
                _lastSoftLimitReadSucceeded = false;
                return false;
            }
            read[axis] = (forward, reverse);
        }
        _controllerSoftLimits.Clear();
        foreach (var (axis, limits) in read) _controllerSoftLimits[axis] = limits;
        _lastSoftLimitReadAt = attemptedAt;
        _lastSoftLimitReadSucceeded = true;
        return true;
    }

    private bool TryQueryAxisValue(string command, out double value)
    {
        value = 0;
        var response = new StringBuilder(64);
        if (_native.DirectCommand(_handle, command, response, response.Capacity) != 0) return false;
        return double.TryParse(response.ToString().Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }

    private EngineeringAxis[] ConfiguredMotionAxes() => [EngineeringAxis.X, EngineeringAxis.A, EngineeringAxis.B];

    public async Task StopAxisAsync(EngineeringAxis axis, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureConnected();
            SetLaserImmediately(false);
            var stopMode = _options.Engineering?.ForAxis(axis).Jog?.StopMode ?? _options.CancelMode;
            Check("ZAux_Direct_Single_Cancel", _native.SingleCancel(_handle, AxisNumber(axis), stopMode));
        }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            InvalidatePreloadedBlock();
            if (_handle == IntPtr.Zero) return;
            try { SetLaserImmediately(false); } catch { /* disposal must still release the SDK handle */ }
            CloseHandle();
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    private DeviceIdentity Identity() => new(_options.ControllerModel, _options.Firmware, _options.BufferCapacity);

    private DeviceIdentity ConnectCore()
    {
        if (_connected) return Identity();
        InvalidatePreloadedBlock();
        _options.ValidateForConnection();
        if (_native is ZMotionNative)
        {
            var nativeLibraryPath = ZMotionNative.BundledLibraryPath;
            if (!File.Exists(nativeLibraryPath))
                throw new InvalidOperationException($"应用目录缺少经批准的 x64 zauxdll.dll：{nativeLibraryPath}。请重新安装完整发布包。");
            ZMotionNative.ConfigureLibraryPath(nativeLibraryPath);
        }

        CloseHandle();
        var code = _native.OpenEth(_options.ControllerIp, out _handle);
        if (code != 0 || _handle == IntPtr.Zero)
        {
            _handle = IntPtr.Zero;
            ThrowNative("ZAux_OpenEth", code);
        }

        _connected = true;
        try
        {
            SetLaserImmediately(false);
            // Soft limits are read from the controller on every connect: RTSys owns them there, and the
            // configuration file only carries the offline fallback.
            ReadSoftLimitsCore();
            return Identity();
        }
        catch
        {
            CloseHandle();
            throw;
        }
    }

    private void CloseHandle()
    {
        var handle = _handle;
        _handle = IntPtr.Zero;
        _connected = false;
        InvalidatePreloadedBlock();
        if (handle != IntPtr.Zero) _native.Close(handle);
    }

    private AxisTelemetry ReadAxisTelemetry(int axis)
    {
        float position = 0;
        var idle = 0;
        var status = 0;
        Check("ZAux_Direct_GetMpos", _native.GetMpos(_handle, axis, ref position));
        float commandPosition = 0;
        float plannedSpeed = 0;
        Check("ZAux_Direct_GetDpos", _native.GetDpos(_handle, axis, ref commandPosition));
        Check("ZAux_Direct_GetVpSpeed", _native.GetVpSpeed(_handle, axis, ref plannedSpeed));
        Check("ZAux_Direct_GetIfIdle", _native.GetIfIdle(_handle, axis, ref idle));
        Check("ZAux_Direct_GetAxisStatus", _native.GetAxisStatus(_handle, axis, ref status));
        return new AxisTelemetry(position, commandPosition, plannedSpeed, idle, status);
    }

    private AxisSnapshot ToAxisSnapshot(AxisPoint position, AxisTelemetry telemetry, AxisInputs? inputs)
    {
        var homed = _options.HomedStatusMask != 0 && (telemetry.Status & _options.HomedStatusMask) == _options.HomedStatusMask;
        var alarm = _options.AlarmStatusMask != 0 && (telemetry.Status & _options.AlarmStatusMask) != 0;
        return new AxisSnapshot(position, homed, alarm, telemetry.Idle != -1, inputs, telemetry.CommandPosition, telemetry.PlannedSpeed);
    }

    private AxisInputs? ReadAxisInputs(EngineeringAxis axis)
    {
        var profile = _options.Engineering?.ForAxis(axis).Drive;
        if (profile is null) return null;
        return new AxisInputs(
            ReadInput(profile.DatumInput),
            ReadInput(profile.ForwardLimitInput),
            ReadInput(profile.ReverseLimitInput),
            ReadInput(profile.AlarmInput));
    }

    private bool? ReadInput(int input)
    {
        if (input < 0) return null;
        uint value = 0;
        Check("ZAux_Direct_GetIn", _native.GetIn(_handle, input, ref value));
        return value != 0;
    }

    private BufferSnapshot TranslateBuffer(int reportedValue, int? movesBuffered = null, double? remainingVectorDistance = null)
    {
        if (!_options.BufferStateVerified)
            return new BufferSnapshot(_options.BufferCapacity, 0, false, movesBuffered, remainingVectorDistance, Verified: false);
        var accepted = _options.ReportedLineBufferIsFreeSlots
            ? Math.Clamp(_options.BufferCapacity - reportedValue, 0, _options.BufferCapacity)
            : Math.Clamp(reportedValue, 0, _options.BufferCapacity);
        var empty = accepted == 0 && movesBuffered.GetValueOrDefault() == 0;
        return new BufferSnapshot(_options.BufferCapacity, accepted, empty, movesBuffered, remainingVectorDistance);
    }

    private void SetLaserImmediately(bool on) => Check("ZAux_Direct_SetOp", _native.SetOp(_handle, _options.LaserOutput, (uint)ToNativeOutput(on)));
    private int ToNativeOutput(bool logicalOn) => logicalOn == _options.LaserActiveHigh ? 1 : 0;
    private int AxisNumber(EngineeringAxis axis) => axis switch
    {
        EngineeringAxis.X => _options.XAxis,
        EngineeringAxis.A => _options.AAxis,
        EngineeringAxis.B => _options.BAxis,
        _ => throw new ArgumentOutOfRangeException(nameof(axis))
    };
    private void EnsureEngineeringIdle()
    {        SetLaserImmediately(false);
        var x = ReadAxisTelemetry(_options.XAxis);
        var a = ReadAxisTelemetry(_options.AAxis);
        var b = ReadAxisTelemetry(_options.BAxis);
        var buffer = 0;
        Check("ZAux_Direct_GetRemain_LineBuffer", _native.GetRemainLineBuffer(_handle, _options.BufferAnchorAxis, ref buffer));
        if (x.Idle != -1 || a.Idle != -1 || b.Idle != -1)
            throw new InvalidOperationException("三轴仍在运动，拒绝执行工程回零/点动。请先执行软件停止并确认三轴静止。");
        // Only a queue known to be non-empty may refuse a commissioning move. An unverified buffer must not:
        // this path cannot have queued anything itself (drawing is refused by ValidateForMotion until the
        // semantics are frozen), and treating it as busy would leave the machine impossible to home or jog
        // exactly while it is being commissioned. Drawing keeps the conservative reading.
        var queue = TranslateBuffer(buffer);
        if (queue.Verified && !queue.IsEmpty)
            throw new InvalidOperationException("运动缓冲不为空，拒绝执行工程回零/点动。请先执行软件停止并确认三轴静止。");
    }

    /// <summary>
    /// Positioning is the one commissioning action that needs a reference point, so it is refused unless the
    /// configuration can report homed and the axis reports homed. An unconfigured status bit cannot prove homing,
    /// which must fail closed rather than let an absolute move start from an unknown datum.
    /// </summary>
    private void EnsureHomedForPositioning(EngineeringAxis axis)
    {
        if (_options.HomedStatusMask == 0)
            throw new InvalidOperationException($"未配置回零状态位，拒绝 {axis} 轴定位。请在 machine.json 中确认 homedStatusMask。");
        var status = 0;
        Check("ZAux_Direct_GetAxisStatus", _native.GetAxisStatus(_handle, AxisNumber(axis), ref status));
        if ((status & _options.HomedStatusMask) != _options.HomedStatusMask)
            throw new InvalidOperationException($"{axis} 轴未回零，拒绝定位。请先执行 {axis} 轴回零。");
    }

    private void EnsureConfigurationIdle()
    {
        var x = ReadAxisTelemetry(_options.XAxis);
        var a = ReadAxisTelemetry(_options.AAxis);
        var b = ReadAxisTelemetry(_options.BAxis);
        var buffer = 0;
        var moves = 0;
        Check("ZAux_Direct_GetRemain_LineBuffer", _native.GetRemainLineBuffer(_handle, _options.BufferAnchorAxis, ref buffer));
        Check("ZAux_Direct_GetMovesBuffered", _native.GetMovesBuffered(_handle, _options.BufferAnchorAxis, ref moves));
        if (x.Idle != -1 || a.Idle != -1 || b.Idle != -1 || !TranslateBuffer(buffer, moves).IsEmpty)
            throw new InvalidOperationException("三轴未静止或运动缓冲未清空，拒绝在线应用机器参数。请先停止作业并重新读取真实状态。");
        EnsureLaserOutputOff(_options.LaserOutput, _options.LaserActiveHigh);
    }
    private void EnsureLaserOutputOff(int outputNumber, bool activeHigh)
    {
        uint output = 0;
        Check("ZAux_Direct_GetOp", _native.GetOp(_handle, outputNumber, ref output));
        var logicalOn = activeHigh ? output != 0 : output == 0;
        if (logicalOn)
            throw new InvalidOperationException("TTL 激光输出仍为开启状态，拒绝在线应用机器参数。请先关闭激光并重新读取真实状态。");
    }
    private void EnsureLaserOutputOn(int outputNumber, bool activeHigh)
    {
        uint output = 0;
        Check("ZAux_Direct_GetOp", _native.GetOp(_handle, outputNumber, ref output));
        var logicalOn = activeHigh ? output != 0 : output == 0;
        if (!logicalOn)
            throw new InvalidOperationException("TTL 激光输出未确认开启。");
    }
    private static IEnumerable<EngineeringAxis> ConfiguredDriveAxes(ZMotionOptions options)
    {
        if (options.Engineering is null) yield break;
        foreach (var axis in new[] { EngineeringAxis.X, EngineeringAxis.A, EngineeringAxis.B })
        {
            if (options.Engineering.ForAxis(axis).Drive is not null) yield return axis;
        }
    }
    private void ApplyAxisProfileUnsafe(EngineeringAxis axis)
    {
        var profile = _options.RequireDriveProfile(axis);
        var axisNumber = AxisNumber(axis);
        Check("ZAux_Direct_SetUnits", _native.SetUnits(_handle, axisNumber, profile.Units));
        Check("ZAux_Direct_SetSpeed", _native.SetSpeed(_handle, axisNumber, profile.Speed));
        Check("ZAux_Direct_SetAccel", _native.SetAccel(_handle, axisNumber, profile.Accel));
        Check("ZAux_Direct_SetDecel", _native.SetDecel(_handle, axisNumber, profile.Decel));
        Check("ZAux_Direct_SetSramp", _native.SetSramp(_handle, axisNumber, profile.Sramp));
        Check("ZAux_Direct_SetFastDec", _native.SetFastDec(_handle, axisNumber, profile.FastDecel));
        Check("ZAux_Direct_SetFsLimit", _native.SetFsLimit(_handle, axisNumber, profile.ForwardSoftLimit));
        Check("ZAux_Direct_SetRsLimit", _native.SetRsLimit(_handle, axisNumber, profile.ReverseSoftLimit));
        Check("ZAux_Direct_SetDatumIn", _native.SetDatumIn(_handle, axisNumber, profile.DatumInput));
        Check("ZAux_Direct_SetFwdIn", _native.SetFwdIn(_handle, axisNumber, profile.ForwardLimitInput));
        Check("ZAux_Direct_SetRevIn", _native.SetRevIn(_handle, axisNumber, profile.ReverseLimitInput));
        Check("ZAux_Direct_SetAlmIn", _native.SetAlmIn(_handle, axisNumber, profile.AlarmInput));
    }
    private void EnsureConnected()
    {
        if (!_connected || _handle == IntPtr.Zero) throw new InvalidOperationException("真实 ECI3428 控制器未连接。");
    }
    private static void Check(string operation, int code)
    {
        if (code != 0) ThrowNative(operation, code);
    }
    private static void ThrowNative(string operation, int code) => throw new InvalidOperationException($"{operation} 返回设备错误码 {code}。");
    private sealed record AxisTelemetry(float Position, float CommandPosition, float PlannedSpeed, int Idle, int Status);
}
