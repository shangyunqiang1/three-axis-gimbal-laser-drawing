using LaserDrawing.Device;
using LaserDrawing.Domain;
using System.Globalization;
using System.Text;

namespace LaserDrawing.Device.ZMotion;

/// <summary>
/// Serialized ECI3428 adapter. It connects to a real controller only; it never falls back to a simulator.
/// Motion validates the configured buffer, homing, and controller semantics before execution.
/// </summary>
public sealed class ZMotionController : IMotionController, IStreamingMotionController, IMachineConfigurationApplier, IControllerEndpointConfigurationApplier, IHomingOffsetConfigurationApplier, IJogDirectionConfigurationApplier, IAxisEnableController, IStandbyPositioningController, IMultiAxisPositioningController
{
    private const int SoftLimitStatusMask = 0x200 | 0x400;
    private const int PausedStatusMask = 0x800000;
    private const int StreamingBlockInstructionLimit = 128;
    private const int StreamingReserveLineSlots = 2;
    /// <summary>Remaining buffered vector distance at or below this counts as drained; same value as the
    /// coordinator's stop-confirmation tolerance — the queue holds no executable motion.</summary>
    private const double VectorDrainTolerance = 0.05;
    private ZMotionOptions _options;
    private readonly IZMotionNative _native;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IntPtr _handle;
    private bool _connected;
    private int _preloadedSemanticCommands;
    private int? _preloadedBlockIndex;
    private int _preloadedControllerInstructions;
    private bool _streamingSessionActive;
    private bool _streamingStarted;
    private int _lastSubmittedIndex = -1;
    // A local dynamic segment queues a temporary ACCEL/DECEL pair. Keep the actual controller values until
    // a later idle confirmation restores them: clearing a queue can discard its queued restoration commands.
    private (float Accel, float Decel)? _streamingAccelerationBaseline;
    private bool _accelerationRestorePending;
    private readonly Dictionary<EngineeringAxis, (double Forward, double Reverse)> _controllerSoftLimits = [];
    private readonly Dictionary<EngineeringAxis, (double Speed, double Accel, double SrampMilliseconds)> _controllerDynamicProfiles = [];
    private DateTimeOffset? _lastSoftLimitReadAt;
    private DateTimeOffset? _lastSoftLimitReadAttemptedAt;
    private bool? _lastSoftLimitReadSucceeded;
    private DateTimeOffset? _lastDynamicReadAt;
    private DateTimeOffset? _lastDynamicReadAttemptedAt;
    private bool? _lastDynamicReadSucceeded;
    private readonly HashSet<EngineeringAxis> _confirmedDriveHoming = [];
    /// <summary>多行批量下发能力按连接探测一次：true 表示本连接已确认控制器按序解析多行命令。</summary>
    private bool _bulkUploadProbeDone;
    /// <summary>探测失败或配置关闭时整连接回退到逐指令单发，行为与批量上传引入前完全一致。</summary>
    private bool _bulkUploadAvailable;

    /// <summary>
    /// TABLE(90..92) 记录 X/A/B 的回零确认。TABLE 是控制器掉电即失的易失区：软件重启后标记仍在（控制器
    /// 未断电，坐标基准有效），整机断电后自动清零（强制重新回零）。RTSys 工程如占用这些单元，整体调整此基址。
    /// </summary>
    private const int HomingStateTableBase = 90;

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
            _confirmedDriveHoming.Clear();
            try
            {
                // 配置变更后回零基准的来源不再可信（回零偏移、轴号等都可能变化），同步清掉易失标记，
                // 防止下次连接把旧基准自动恢复成已确认。先清标记再重连，重连内的恢复才不会把旧值带回来。
                WriteHomingMarkersChecked(HomingStateTableBase, [0, 0, 0]);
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

    public async Task ApplyJogDirectionsAsync(IReadOnlyDictionary<EngineeringAxis, bool> inverted, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(inverted);
        foreach (var axis in new[] { EngineeringAxis.X, EngineeringAxis.A, EngineeringAxis.B })
            if (!inverted.ContainsKey(axis))
                throw new InvalidOperationException($"{axis} 轴点动方向必须给出取值。");

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var engineering = _options.Engineering ?? new EngineeringConfiguration();
            _options = _options with
            {
                Engineering = engineering with
                {
                    X = WithJogDirection(engineering.X, inverted[EngineeringAxis.X]),
                    A = WithJogDirection(engineering.A, inverted[EngineeringAxis.A]),
                    B = WithJogDirection(engineering.B, inverted[EngineeringAxis.B])
                }
            };
        }
        finally { _gate.Release(); }
    }

    private static EngineeringAxisProfile WithJogDirection(EngineeringAxisProfile? profile, bool inverted)
    {
        profile ??= new EngineeringAxisProfile();
        return profile with { Jog = (profile.Jog ?? new AxisJogProfile()) with { InvertDirection = inverted } };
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
            var x = ToAxisSnapshot(EngineeringAxis.X, position, xTelemetry, ReadAxisInputs(EngineeringAxis.X));
            var a = ToAxisSnapshot(EngineeringAxis.A, position, aTelemetry, ReadAxisInputs(EngineeringAxis.A));
            var b = ToAxisSnapshot(EngineeringAxis.B, position, bTelemetry, ReadAxisInputs(EngineeringAxis.B));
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
            _confirmedDriveHoming.Clear();
            InvalidateStreamingSession();
            throw;
        }
        finally { _gate.Release(); }
    }

    public void ValidateMotionConfiguration() => _options.ValidateForMotion();

    public async Task<AcceptedBlock> PreloadAsync(BufferBlock block, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            InvalidateStreamingSession();
            EnsureConnected();
            EnsurePendingAccelerationRestoredUnsafe();
            _options.ValidateForMotion();
            ValidateStreamingBlock(block);
            await PauseAndVerifyBeforeBufferedWriteAsync(cancellationToken);
            SetLaserImmediately(false);
            EnsureBulkUploadProbedUnsafe();
            if (ReadFreeLineSlots() < block.ControllerInstructionCount + StreamingReserveLineSlots)
                throw new InvalidOperationException("控制器剩余直线缓冲不足以安全预装首块并保留保护余量。");
            UploadStreamingBlock(block, cancellationToken);
            _preloadedSemanticCommands = block.Commands.Count;
            _preloadedControllerInstructions = block.ControllerInstructionCount;
            _preloadedBlockIndex = block.Index;
            _streamingSessionActive = true;
            _lastSubmittedIndex = block.Index;
            return new AcceptedBlock(block.Index, _preloadedSemanticCommands);
        }
        catch
        {
            InvalidateStreamingSession();
            throw;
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
            EnsureConnected();
            _options.ValidateForMotion();
            if (acceptedCommands == 0 || expectedIndex != blockIndex)
                throw new InvalidOperationException("请求块号与已验证的预装载缓冲块不一致，或该块已启动，拒绝启动真实运动。");
            // Revoke the one-time start permission before the native call: an uncertain Resume is never retried.
            _preloadedBlockIndex = null;
            _preloadedSemanticCommands = 0;
            _preloadedControllerInstructions = 0;
            try
            {
                Check("ZAux_Direct_MoveResume", _native.MoveResume(_handle, _options.BufferAnchorAxis));
                _streamingStarted = true;
            }
            catch
            {
                AbortStreamingUnsafe();
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    public async Task<AcceptedBlock?> TryAppendAsync(BufferBlock block, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureConnected();
            _options.ValidateForMotion();
            if (!_streamingSessionActive)
                throw new InvalidOperationException("当前没有可追加的流式绘图会话；发生部分上传或停止后必须重新预检并从首块开始。");
            ValidateStreamingBlock(block);
            if (block.Index != _lastSubmittedIndex + 1)
                throw new InvalidOperationException("补给块索引不连续或重复，拒绝追加。");
            if (_streamingStarted)
                ThrowIfStreamingSupplyWasExhausted();
            var freeSlots = ReadFreeLineSlots();
            if (freeSlots < block.ControllerInstructionCount + StreamingReserveLineSlots)
                return null;

            UploadStreamingBlock(block, cancellationToken);
            _lastSubmittedIndex = block.Index;
            return new AcceptedBlock(block.Index, block.Commands.Count);
        }
        catch
        {
            InvalidateStreamingSession();
            throw;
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
    /// The laser on/off delays never touch the controller: they only update the local options so the next
    /// plan (precheck) is built with the new values.
    /// </summary>
    public async Task ApplyLaserConfigurationAsync(int output, bool activeHigh, int laserOnDelayMs, int laserOffDelayMs, CancellationToken cancellationToken)
    {
        if (output < 0) throw new InvalidOperationException("TTL 输出号必须为非负整数。");
        ZMotionOptions.ValidateLaserDelay("开光等待时间", laserOnDelayMs);
        ZMotionOptions.ValidateLaserDelay("关光等待时间", laserOffDelayMs);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var previous = _options;
            if (!_connected)
            {
                _options = previous with { LaserOutput = output, LaserActiveHigh = activeHigh, LaserOnDelayMs = laserOnDelayMs, LaserOffDelayMs = laserOffDelayMs };
                return;
            }

            try
            {
                SetLaserImmediately(false);
                _options = previous with { LaserOutput = output, LaserActiveHigh = activeHigh, LaserOnDelayMs = laserOnDelayMs, LaserOffDelayMs = laserOffDelayMs };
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

    /// <summary>
    /// Cancels the current move and clears the buffered moves on every configured axis. Cancel mode 2
    /// (the configured default) is the controller's "cancel current + buffered motion" path; ordinary
    /// Cancel would leave the queue running. One failing axis never skips the others: every axis is
    /// attempted, the streaming session and start tokens are dropped regardless, and the collected
    /// failures are reported so the caller can re-check the readback instead of trusting the cancel.
    /// </summary>
    public async Task CancelAndClearAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            InvalidateStreamingSession();
            EnsureConnected();
            var failures = new List<string>();
            foreach (var axis in new[] { _options.XAxis, _options.AAxis, _options.BAxis }.Distinct())
            {
                try { Check("ZAux_Direct_Single_Cancel", _native.SingleCancel(_handle, axis, _options.CancelMode)); }
                catch (Exception error) { failures.Add($"轴 {axis}：{error.Message}"); }
            }
            if (failures.Count == 0 && TryRestoreAccelerationAfterStoppedUnsafe(out var restoreFailure) is false)
                failures.Add($"恢复局部降速前的加减速度失败：{restoreFailure}");
            _preloadedSemanticCommands = 0;
            _preloadedControllerInstructions = 0;
            if (failures.Count > 0)
                throw new InvalidOperationException(
                    $"取消运动并清空缓冲存在失败（Cancel 模式 {_options.CancelMode}）：{string.Join("；", failures)}。请读回确认缓冲与轴状态。");
        }
        finally { _gate.Release(); }
    }

    private void InvalidatePreloadedBlock()
    {
        _preloadedBlockIndex = null;
        _preloadedSemanticCommands = 0;
        _preloadedControllerInstructions = 0;
    }

    private void InvalidateStreamingSession()
    {
        InvalidatePreloadedBlock();
        _streamingSessionActive = false;
        _streamingStarted = false;
        _lastSubmittedIndex = -1;
    }

    /// <summary>
    /// A queued restoration may have been discarded by an emergency cancel. It is only safe to write the
    /// original values directly after all three axes report idle; otherwise retain the pending state and
    /// refuse a new job rather than raising acceleration during motion.
    /// </summary>
    private void EnsurePendingAccelerationRestoredUnsafe()
    {
        if (!_accelerationRestorePending) return;
        if (!TryRestoreAccelerationAfterStoppedUnsafe(out var failure))
            throw new InvalidOperationException($"上一次局部降速的加减速度尚未恢复：{failure}。请停止并确认 X/A/B 三轴静止后再次取消。" );
    }

    private bool TryRestoreAccelerationAfterStoppedUnsafe(out string failure)
    {
        failure = "";
        if (!_accelerationRestorePending) return true;
        if (_streamingAccelerationBaseline is not { } baseline)
        {
            failure = "缺少控制器原始加减速度快照";
            return false;
        }

        try
        {
            foreach (var axis in new[] { _options.XAxis, _options.AAxis, _options.BAxis }.Distinct())
            {
                var idle = 0;
                Check("ZAux_Direct_GetIfIdle", _native.GetIfIdle(_handle, axis, ref idle));
                if (idle != -1)
                {
                    failure = $"轴 {axis} 仍在运动";
                    return false;
                }
            }
            if (!IsMotionQueueEmptyUnsafe())
            {
                failure = "运动缓冲尚未清空";
                return false;
            }
            var xAxis = _options.XAxis;
            Check("ZAux_Direct_SetAccel", _native.SetAccel(_handle, xAxis, baseline.Accel));
            Check("ZAux_Direct_SetDecel", _native.SetDecel(_handle, xAxis, baseline.Decel));
            _accelerationRestorePending = false;
            _streamingAccelerationBaseline = null;
            return true;
        }
        catch (Exception error)
        {
            failure = error.Message;
            return false;
        }
    }

    private (float Accel, float Decel) CaptureAccelerationBaselineUnsafe()
    {
        if (_streamingAccelerationBaseline is { } existing) return existing;
        var axis = _options.XAxis;
        if (!TryQueryAxisValue($"?ACCEL({axis})", out var accel) ||
            !TryQueryAxisValue($"?DECEL({axis})", out var decel))
            throw new InvalidOperationException("无法从控制器读取局部降速前的 X 轴 ACCEL/DECEL，拒绝下发局部降速轨迹。");
        var baseline = (ToPositiveFiniteFloat(accel, "控制器 X 轴 ACCEL"), ToPositiveFiniteFloat(decel, "控制器 X 轴 DECEL"));
        _streamingAccelerationBaseline = baseline;
        return baseline;
    }

    private static float ToPositiveFiniteFloat(double value, string name)
    {
        var converted = (float)value;
        if (!double.IsFinite(value) || value <= 0 || !float.IsFinite(converted) || converted <= 0)
            throw new InvalidOperationException($"{name}必须是可表示为单精度的正有限数值。");
        return converted;
    }

    private bool IsMotionQueueEmptyUnsafe()
    {
        var lineBuffer = 0;
        var moves = 0;
        var vector = 0f;
        Check("ZAux_Direct_GetRemain_LineBuffer", _native.GetRemainLineBuffer(_handle, _options.BufferAnchorAxis, ref lineBuffer));
        Check("ZAux_Direct_GetMovesBuffered", _native.GetMovesBuffered(_handle, _options.BufferAnchorAxis, ref moves));
        Check("ZAux_Direct_GetVectorBuffered", _native.GetVectorBuffered(_handle, _options.BufferAnchorAxis, ref vector));
        return TranslateBuffer(lineBuffer, moves, vector).IsEmpty;
    }

    private async Task PauseAndVerifyBeforeBufferedWriteAsync(CancellationToken cancellationToken)
    {
        // Mode 0 only pauses an existing move and returns 1011 on an idle axis.
        // ZBasic mode 3 also enters pause from IDLE, allowing safe buffered prefill.
        Check("ZAux_Direct_MovePause(mode=3)", _native.MovePause(_handle, _options.BufferAnchorAxis, 3));
        var status = 0;
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            Check("ZAux_Direct_GetAxisStatus", _native.GetAxisStatus(_handle, _options.BufferAnchorAxis, ref status));
            if ((status & PausedStatusMask) != 0) return;
            await Task.Delay(20, cancellationToken);
        } while (deadline.Elapsed < TimeSpan.FromSeconds(1));
        throw new InvalidOperationException($"控制器未在 1 秒内确认运动缓冲已暂停（轴 {_options.BufferAnchorAxis}，AXISSTATUS=0x{status:X}，需要 bit 23），拒绝写入轨迹。");
    }

    private int ReadFreeLineSlots()
    {
        var freeSlots = 0;
        Check("ZAux_Direct_GetRemain_LineBuffer", _native.GetRemainLineBuffer(_handle, _options.BufferAnchorAxis, ref freeSlots));
        if (freeSlots < 0 || freeSlots > _options.BufferCapacity)
            throw new InvalidOperationException($"控制器返回的剩余直线缓冲 {freeSlots} 超出 0..{_options.BufferCapacity}，拒绝写入轨迹。");
        return _options.ReportedLineBufferIsFreeSlots ? freeSlots : _options.BufferCapacity - freeSlots;
    }

    private void ThrowIfStreamingSupplyWasExhausted()
    {
        var x = ReadAxisTelemetry(_options.XAxis);
        var a = ReadAxisTelemetry(_options.AAxis);
        var b = ReadAxisTelemetry(_options.BAxis);
        uint output = 0;
        Check("ZAux_Direct_GetOp", _native.GetOp(_handle, _options.LaserOutput, ref output));
        var freeSlots = ReadFreeLineSlots();
        if (x.Idle == -1 && a.Idle == -1 && b.Idle == -1 && freeSlots + _options.DrainedLineSlotHold >= _options.BufferCapacity)
            throw new InvalidOperationException("流式补给耗尽：控制器已停顿且缓冲为空，拒绝重新开光续写。请停止作业并重新预检。");
    }

    private void ValidateStreamingBlock(BufferBlock block)
    {
        if (!block.IsValid(_options.BufferCapacity) || block.ControllerInstructionCount > StreamingBlockInstructionLimit)
            throw new InvalidOperationException($"流式缓冲块必须首尾关闭激光、有效且不超过 {StreamingBlockInstructionLimit} 条控制器指令。");
        if (block.Commands.Any(command => command.GateDelayMs is < 0 or > Recipe.MaxLaserDelayMs))
            throw new InvalidOperationException($"缓冲块携带的激光等待时间必须为 0～{Recipe.MaxLaserDelayMs} 的整数毫秒，拒绝加载整个缓冲块。");
        if (block.Commands.Any(command => !float.IsFinite((float)command.Target.X.Value) ||
            !float.IsFinite((float)command.Target.A.Value) || !float.IsFinite((float)command.Target.B.Value)))
            throw new InvalidOperationException("轨迹坐标超出控制器单精度数值范围，拒绝加载整个缓冲块。");
        if (block.Commands.Any(command => command.SpeedProfile is { } speed &&
            (!float.IsFinite((float)speed.CruiseSpeed) || !float.IsFinite((float)speed.StartSpeed) ||
             !float.IsFinite((float)speed.EndSpeed) || speed.CruiseSpeed <= 0 ||
             speed.StartSpeed < 0 || speed.EndSpeed < 0 ||
             speed.StartSpeed > speed.CruiseSpeed || speed.EndSpeed > speed.CruiseSpeed)))
            throw new InvalidOperationException("SP 速度规划包含无效数值，拒绝加载整个缓冲块。");
        if (block.Commands.Any(command => command.SpeedProfile?.Acceleration is double acceleration &&
            (!double.IsFinite(acceleration) || acceleration <= 0 || !float.IsFinite((float)acceleration) || (float)acceleration <= 0)))
            throw new InvalidOperationException("SP 局部加速度包含无效或无法表示为单精度的数值，拒绝加载整个缓冲块。");
    }

    private void UploadStreamingBlock(BufferBlock block, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var axes = new[] { _options.XAxis, _options.AAxis, _options.BAxis };
            Check("ZAux_Direct_SetMerge", _native.SetMerge(_handle, axes[0], 1));
            var currentGate = LaserGate.Off;
            float? activeAcceleration = null;
            // 批量缓冲：把连续的 MOVEABS/MOVEABSSP 与 SP 速度参数拼成多行 RTBasic 一次下发；
            // 门控与局部加速度指令在块内只有寥寥几条，保持 ZAux_Direct 单发并强制先冲刷批量。
            var batch = new System.Text.StringBuilder();
            var batchLines = 0;
            var batchHasBase = false;
            var bulk = _bulkUploadAvailable;

            void AppendBulkLine(string line)
            {
                if (batchLines > 0 && (batchLines >= StreamingBlockEncoding.MaxChunkLines ||
                        StreamingBlockEncoding.ExceedsChunk(batch, line, _options.StreamingBulkChunkBytes)))
                    FlushBulk();
                if (!batchHasBase)
                {
                    batch.Append(StreamingBlockEncoding.BaseLine(axes)).Append(StreamingBlockEncoding.LineSeparator);
                    batchHasBase = true;
                }
                batch.Append(line).Append(StreamingBlockEncoding.LineSeparator);
                batchLines++;
            }

            void FlushBulk()
            {
                if (batchLines == 0) return;
                var response = new System.Text.StringBuilder(256);
                Check("ZAux_DirectCommand", _native.DirectCommand(_handle, batch.ToString(), response, response.Capacity));
                batch.Clear();
                batchLines = 0;
                batchHasBase = false;
            }

            // MOVE_PARA 在两种路径下顺序与语义一致：批量时拼行，回退时单发。
            void AppendMovePara(string parameter, float value)
            {
                if (!bulk)
                {
                    Check($"ZAux_Direct_MovePara({parameter})", _native.MovePara(_handle, (uint)axes[0], parameter, (uint)axes[0], value));
                    return;
                }
                AppendBulkLine(StreamingBlockEncoding.MoveParaLine((uint)axes[0], parameter, (uint)axes[0], value));
            }

            foreach (var command in block.Commands)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (command.Laser != currentGate)
                {
                    FlushBulk();
                    Check("ZAux_Direct_MoveOp", _native.MoveOp(_handle, _options.BufferAnchorAxis, _options.LaserOutput, ToNativeOutput(command.Laser == LaserGate.On)));
                    // 门控转换后的缓冲等待与 MOVE_OP、后续插补进入同一运动队列；值为 0 不下发。
                    if (command.GateDelayMs > 0)
                        Check("ZAux_Direct_MoveDelay", _native.MoveDelay(_handle, _options.BufferAnchorAxis, command.GateDelayMs));
                    currentGate = command.Laser;
                }

                var target = command.Target;
                var positions = new[] { (float)target.X.Value, (float)target.A.Value, (float)target.B.Value };
                var requestedAcceleration = command.SpeedProfile?.Acceleration is { } acceleration
                    ? ToPositiveFiniteFloat(acceleration, "SP 局部加速度") : (float?)null;
                if (requestedAcceleration != activeAcceleration)
                {
                    if (requestedAcceleration is { } limitedAcceleration)
                    {
                        CaptureAccelerationBaselineUnsafe();
                        _accelerationRestorePending = true;
                        AppendMovePara("ACCEL", limitedAcceleration);
                        AppendMovePara("DECEL", limitedAcceleration);
                    }
                    else
                    {
                        var baseline = _streamingAccelerationBaseline!.Value;
                        AppendMovePara("ACCEL", baseline.Accel);
                        AppendMovePara("DECEL", baseline.Decel);
                    }
                    activeAcceleration = requestedAcceleration;
                }
                if (command.SpeedProfile is { } speed)
                {
                    if (bulk)
                    {
                        AppendBulkLine(StreamingBlockEncoding.ForceSpeedLine(axes[0], (float)speed.CruiseSpeed));
                        AppendBulkLine(StreamingBlockEncoding.StartMoveSpeedLine(axes[0], (float)speed.StartSpeed));
                        AppendBulkLine(StreamingBlockEncoding.EndMoveSpeedLine(axes[0], (float)speed.EndSpeed));
                        AppendBulkLine(StreamingBlockEncoding.MoveLine(speedProfile: true, positions));
                    }
                    else
                    {
                        Check("ZAux_Direct_SetForceSpeed", _native.SetForceSpeed(_handle, axes[0], (float)speed.CruiseSpeed));
                        Check("ZAux_Direct_SetStartMoveSpeed", _native.SetStartMoveSpeed(_handle, axes[0], (float)speed.StartSpeed));
                        Check("ZAux_Direct_SetEndMoveSpeed", _native.SetEndMoveSpeed(_handle, axes[0], (float)speed.EndSpeed));
                        Check("ZAux_Direct_MoveAbsSp", _native.MoveAbsSp(_handle, axes.Length, axes, positions));
                    }
                }
                else if (bulk)
                {
                    AppendBulkLine(StreamingBlockEncoding.MoveLine(speedProfile: false, positions));
                }
                else
                {
                    Check("ZAux_Direct_MoveAbs", _native.MoveAbs(_handle, axes.Length, axes, positions));
                }
            }
            FlushBulk();
            if (activeAcceleration is not null)
            {
                var baseline = _streamingAccelerationBaseline!.Value;
                AppendMovePara("ACCEL", baseline.Accel);
                AppendMovePara("DECEL", baseline.Decel);
            }
        }
        catch
        {
            // A failing native acknowledgement may still have accepted the command.
            AbortStreamingUnsafe();
            throw;
        }
    }

    /// <summary>
    /// 连接后的首次预装时探测控制器的多行命令解析能力：一个事务里写 MERGE 0 再写 1，读回必须为 1。
    /// 控制器按序逐行解析时两条都生效；只认单条命令的固件只会留下第一行（MERGE=0），读回为 0 即回退。
    /// 探测点位于缓冲已暂停、轴静止的安全窗口，MERGE 只影响后续混合插补且块上传本身就会重写为 1。
    /// </summary>
    private void EnsureBulkUploadProbedUnsafe()
    {
        if (_bulkUploadProbeDone || !_options.StreamingBulkUploadEnabled) return;
        _bulkUploadProbeDone = true;
        var axis = _options.BufferAnchorAxis;
        var probe = $"MERGE({axis})=0{StreamingBlockEncoding.LineSeparator}MERGE({axis})=1";
        var response = new System.Text.StringBuilder(64);
        _bulkUploadAvailable =
            _native.DirectCommand(_handle, probe, response, response.Capacity) == 0 &&
            TryQueryAxisValue($"?MERGE({axis})", out var merged) &&
            merged >= 0.5;
    }

    private void AbortStreamingUnsafe()
    {
        try { SetLaserImmediately(false); } catch { }
        var cancelled = true;
        foreach (var axis in new[] { _options.XAxis, _options.AAxis, _options.BAxis }.Distinct())
        {
            try { if (_native.SingleCancel(_handle, axis, _options.CancelMode) != 0) cancelled = false; }
            catch { cancelled = false; }
        }
        if (cancelled) TryRestoreAccelerationAfterStoppedUnsafe(out _);
        InvalidateStreamingSession();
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
                _confirmedDriveHoming.Remove(axis);
                // 先清标记再启动回零：回零若失败或被中断，残留的标记会在下次连接把未完成的回零自动恢复成已确认。
                WriteHomingMarkersChecked(HomingMarkerCell(axis), [0]);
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

    /// <summary>
    /// Acknowledges the current coordinates as a valid datum without any motion. The drive's homing outcome is
    /// a one-shot readback that stops being reported after the next stop or mode change, so a machine that kept
    /// power across an application restart reads back unhomed although the datum from the earlier homing holds.
    /// The acknowledgement feeds the same in-connection cache as a real homing and never survives a disconnect,
    /// so a machine power cycle still forces a real re-homing.
    /// </summary>
    public async Task ConfirmHomingAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureConnected();
            var axes = new[] { EngineeringAxis.X, EngineeringAxis.A, EngineeringAxis.B };
            foreach (var axis in axes)
                if (_options.Engineering?.ForAxis(axis).Homing?.UseDriveHoming != true)
                    throw new InvalidOperationException($"{axis} 轴未使用总线驱动器回零，回零状态由控制器状态位实时判定，无需人工确认。");
            EnsureEngineeringIdle();
            foreach (var axis in axes)
            {
                var status = 0;
                Check("ZAux_Direct_GetAxisStatus", _native.GetAxisStatus(_handle, AxisNumber(axis), ref status));
                if (_options.AlarmStatusMask != 0 && (status & _options.AlarmStatusMask) != 0)
                    throw new InvalidOperationException($"{axis} 轴伺服报警，拒绝确认回零。请先排除报警。");
                if ((status & SoftLimitStatusMask) != 0)
                    throw new InvalidOperationException($"{axis} 轴已触发软限位，拒绝确认回零。请先排除限位状态。");
            }
            _confirmedDriveHoming.UnionWith(axes);
            // 人工确认与真实回零同等记录到易失标记，软件重启后自动恢复；整机断电后标记消失。
            WriteHomingMarkersChecked(HomingStateTableBase, [1, 1, 1]);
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
    /// The configured homing path must report completion, so positioning cannot start on an unhomed axis.
    /// </summary>
    public async Task MoveAxisToAsync(EngineeringAxis axis, double position, CancellationToken cancellationToken) =>
        await MoveAxisToAsync(axis, position, null, keepLaserState: false, cancellationToken);

    /// <inheritdoc cref="IStandbyPositioningController"/>
    public async Task MoveAxisToAsync(EngineeringAxis axis, double position, double? speed, bool keepLaserState, CancellationToken cancellationToken)
    {
        var target = (float)position;
        if (!float.IsFinite(target)) throw new ArgumentOutOfRangeException(nameof(position), "目标坐标必须是有效的有限数值。");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureConnected();
            var jog = _options.RequireJogProfile(axis);
            var velocity = ResolvePositioningSpeed(axis, jog, speed);
            EnsureHomedForPositioning(axis);
            EnsureEngineeringIdle(keepLaserState);
            var axisNumber = AxisNumber(axis);
            Check("ZAux_Direct_SetSpeed", _native.SetSpeed(_handle, axisNumber, velocity));
            Check("ZAux_Direct_Single_MoveAbs", _native.SingleMoveAbs(_handle, axisNumber, target));
        }
        finally { _gate.Release(); }
    }

    /// <summary>Validate every target and speed before dispatch, then check idle once and start all requested axes
    /// under the controller gate. Each Single_MoveAbs starts motion immediately, so checking idle between axes
    /// would reject the second axis after the first has begun moving.</summary>
    public async Task MoveAxesToAsync(IReadOnlyDictionary<EngineeringAxis, double> targets, double? speed,
        bool keepLaserState, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(targets);
        if (targets.Count == 0) throw new ArgumentException("定位目标为空。", nameof(targets));
        var moves = targets.Select(pair =>
        {
            var target = (float)pair.Value;
            if (!float.IsFinite(target)) throw new ArgumentOutOfRangeException(nameof(targets), "目标坐标必须是有效的有限数值。");
            var jog = _options.RequireJogProfile(pair.Key);
            return (Axis: pair.Key, Target: target, Velocity: ResolvePositioningSpeed(pair.Key, jog, speed));
        }).ToArray();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureConnected();
            foreach (var move in moves) EnsureHomedForPositioning(move.Axis);
            EnsureEngineeringIdle(keepLaserState);
            foreach (var move in moves)
                Check("ZAux_Direct_SetSpeed", _native.SetSpeed(_handle, AxisNumber(move.Axis), move.Velocity));
            foreach (var move in moves)
                Check("ZAux_Direct_Single_MoveAbs", _native.SingleMoveAbs(_handle, AxisNumber(move.Axis), move.Target));
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// 待机定位速度：X 轴直接采用配方待机动作速度（null 时沿用点动速度）；A/B 轴按各自点动速度与
    /// X 点动速度的配置比例缩放，保持既有定位的轴间节奏，最后都以该轴驱动速度上限封顶，
    /// 避免待机动作速度设得过大时向驱动下发超过整定能力的速度。
    /// </summary>
    private float ResolvePositioningSpeed(EngineeringAxis axis, AxisJogProfile jog, double? speed)
    {
        if (speed is not { } requested) return jog.Speed;
        if (!double.IsFinite(requested) || requested <= 0)
            throw new ArgumentOutOfRangeException(nameof(speed), "待机动作速度必须是大于 0 的有限数值。");
        double scaled = requested;
        if (axis is not EngineeringAxis.X && _options.Engineering?.X?.Jog?.Speed is { } xJog && xJog > 0)
            scaled = requested * jog.Speed / xJog;
        var drive = _options.Engineering?.ForAxis(axis).Drive;
        if (drive is { Speed: > 0 } limit) scaled = Math.Min(scaled, limit.Speed);
        return (float)scaled;
    }

    /// <summary>
    /// Reports the drive speed/acceleration profile currently in force for the axis, in the axis's own
    /// engineering unit. The controller's own SPEED/ACCEL registers are the authority (refreshed on connect
    /// and together with the soft limits); the machine.json configuration is only the offline fallback.
    /// Planning reuses this source to verify per-axis dynamic constraints instead of assuming separate numbers.
    /// </summary>
    public AxisDynamicProfile? TryGetDynamicProfile(EngineeringAxis axis)
    {
        var drive = _options.Engineering?.ForAxis(axis).Drive;
        if (_controllerDynamicProfiles.TryGetValue(axis, out var controller))
            return new(controller.Speed, controller.Accel, FromController: true, controller.SrampMilliseconds)
            {
                ControllerReadAt = _lastDynamicReadAt,
                ControllerReadAttemptedAt = _lastDynamicReadAttemptedAt,
                LastControllerReadSucceeded = _lastDynamicReadSucceeded,
                ConfiguredSpeed = drive?.Speed,
                ConfiguredAccel = drive?.Accel,
                ConfiguredSrampMilliseconds = drive?.Sramp
            };
        return drive is null ? null : new(drive.Speed, drive.Accel, SrampMilliseconds: drive.Sramp)
        {
            ControllerReadAt = _lastDynamicReadAt,
            ControllerReadAttemptedAt = _lastDynamicReadAttemptedAt,
            LastControllerReadSucceeded = _lastDynamicReadSucceeded,
            ConfiguredSpeed = drive.Speed,
            ConfiguredAccel = drive.Accel,
            ConfiguredSrampMilliseconds = drive.Sramp
        };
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
            JogDirectionInverted = jog.InvertDirection,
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
    /// Reads FS_LIMIT / RS_LIMIT and the drive SPEED / ACCEL registers for the three axes. A read that does
    /// not answer leaves the previous values (or the configuration) in force instead of inventing a limit;
    /// the two groups refresh independently and the result is true only when both succeeded.
    /// </summary>
    public async Task<bool> RefreshSoftLimitsAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureConnected();
            return ReadSoftLimitsCore() & ReadDynamicProfilesCore();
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

    /// <summary>
    /// Reads the drive SPEED / ACCEL registers per axis — the values ApplyAxisProfile writes, in the axis's
    /// engineering unit — plus SRAMP best effort (the S-curve smoothing time in ms that the duration estimate
    /// accounts for; an unanswered query keeps 0 instead of failing the whole profile read).
    /// Any unanswered SPEED/ACCEL query keeps the previous controller values — or, before the first
    /// successful read, the configuration — in force instead of inventing a profile.
    /// </summary>
    private bool ReadDynamicProfilesCore()
    {
        var attemptedAt = DateTimeOffset.Now;
        _lastDynamicReadAttemptedAt = attemptedAt;
        var read = new Dictionary<EngineeringAxis, (double Speed, double Accel, double SrampMilliseconds)>();
        foreach (var axis in ConfiguredMotionAxes())
        {
            var number = AxisNumber(axis);
            if (!TryQueryAxisValue($"?SPEED({number})", out var speed) || speed <= 0)
            {
                _lastDynamicReadSucceeded = false;
                return false;
            }
            // ACCEL is temporarily changed inside the streaming queue for locally constrained drawing
            // segments. A telemetry refresh during that window must retain the pre-stream value used by
            // subsequent preflight instead of caching the transient queue value as machine capability.
            double accel;
            if (_accelerationRestorePending && axis is EngineeringAxis.X && _streamingAccelerationBaseline is { } baseline)
                accel = baseline.Accel;
            else if (!TryQueryAxisValue($"?ACCEL({number})", out accel) || accel <= 0)
            {
                _lastDynamicReadSucceeded = false;
                return false;
            }
            // SRAMP 只服务估时，读不到（旧固件/临时失败）按 0 计，不让整组动态参数读回失败。
            var sramp = TryQueryAxisValue($"?SRAMP({number})", out var value) && value >= 0 ? value : 0;
            read[axis] = (speed, accel, sramp);
        }
        _controllerDynamicProfiles.Clear();
        foreach (var (axis, profile) in read) _controllerDynamicProfiles[axis] = profile;
        _lastDynamicReadAt = attemptedAt;
        _lastDynamicReadSucceeded = true;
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
            InvalidateStreamingSession();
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
        InvalidateStreamingSession();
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
        // 每次连接重新探测多行批量下发能力：不同固件/型号的支持情况可能不同。
        _bulkUploadProbeDone = false;
        _bulkUploadAvailable = true;
        try
        {
            SetLaserImmediately(false);
            EnsurePendingAccelerationRestoredUnsafe();
            // Soft limits and drive speed/acceleration are read from the controller on every connect: RTSys
            // owns them there, and the configuration file only carries the offline fallback.
            ReadSoftLimitsCore();
            ReadDynamicProfilesCore();
            RestoreHomingFromTableUnsafe();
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
        _confirmedDriveHoming.Clear();
        InvalidateStreamingSession();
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

    private AxisSnapshot ToAxisSnapshot(EngineeringAxis axis, AxisPoint position, AxisTelemetry telemetry, AxisInputs? inputs)
    {
        var homed = IsAxisHomed(axis, telemetry.Status);
        var alarm = _options.AlarmStatusMask != 0 && (telemetry.Status & _options.AlarmStatusMask) != 0;
        return new AxisSnapshot(position, homed, alarm, telemetry.Idle != -1, inputs, telemetry.CommandPosition, telemetry.PlannedSpeed)
        {
            SoftLimitActive = (telemetry.Status & SoftLimitStatusMask) != 0
        };
    }

    private bool IsAxisHomed(EngineeringAxis axis, int axisStatus)
    {
        if (_options.Engineering?.ForAxis(axis).Homing?.UseDriveHoming == true)
        {
            // 2026-09-25 现场对比:GetHomeStatus 只报 0/1 且演示中的停止会清掉它;GetHomeStatus2 直接读驱动器
            // 回零完成状态,三态 0-未成功 / 1-成功 / 2-回零运动中(仅 1 算完成,2 期间保持未确认)。
            // 若现场固件不支持,此调用会带 "ZAux_BusCmd_GetHomeStatus2" 字样报错;回退只需换回 GetBusHomeStatus。
            uint homeStatus = 0;
            Check("ZAux_BusCmd_GetHomeStatus2", _native.GetBusHomeStatus2(_handle, (uint)AxisNumber(axis), ref homeStatus));
            // The SDK reports the last homing outcome. A subsequent soft-limit stop may clear it
            // without invalidating the coordinate reference established by that successful home.
            if (homeStatus == 1 && _confirmedDriveHoming.Add(axis)) TryWriteHomingMarker(axis, 1);
            return _confirmedDriveHoming.Contains(axis);
        }

        return _options.HomedStatusMask != 0 &&
            (axisStatus & _options.HomedStatusMask) == _options.HomedStatusMask;
    }

    private int HomingMarkerCell(EngineeringAxis axis) => axis switch
    {
        EngineeringAxis.X => HomingStateTableBase,
        EngineeringAxis.A => HomingStateTableBase + 1,
        EngineeringAxis.B => HomingStateTableBase + 2,
        _ => throw new ArgumentOutOfRangeException(nameof(axis))
    };

    /// <summary>
    /// 快照路径上的标记写入是尽力而为：驱动器读回播种时顺带落一笔。写失败不中断读回——本次连接内的
    /// 确认不受影响，只退化为"软件重启后需要人工确认一次"。
    /// </summary>
    private void TryWriteHomingMarker(EngineeringAxis axis, float value)
    {
        try { WriteHomingMarkersChecked(HomingMarkerCell(axis), [value]); }
        catch { /* 保留连接内确认，跨重启恢复退化为人工确认。 */ }
    }

    private void WriteHomingMarkersChecked(int start, float[] values) =>
        Check("ZAux_Direct_SetTable", _native.SetTable(_handle, start, values.Length, values));

    /// <summary>
    /// 连接时从 TABLE 易失区恢复回零确认。控制器没断电时标记仍在：软件重启后即使驱动器的一次性完成位
    /// 已被 CANCEL 停止清掉，也按已确认处理（坐标基准并未被破坏）。整机断电会清零 TABLE，此时必须重新
    /// 回零；读取失败按未确认处理，宁可重新确认也不凭空恢复。
    /// </summary>
    private void RestoreHomingFromTableUnsafe()
    {
        var markers = new float[3];
        Check("ZAux_Direct_GetTable", _native.GetTable(_handle, HomingStateTableBase, markers.Length, markers));
        foreach (var axis in new[] { EngineeringAxis.X, EngineeringAxis.A, EngineeringAxis.B })
        {
            if (_options.Engineering?.ForAxis(axis).Homing?.UseDriveHoming != true) continue;
            if (markers[HomingMarkerCell(axis) - HomingStateTableBase] == 1f) _confirmedDriveHoming.Add(axis);
        }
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

    /// <summary>
    /// Translates the raw readbacks into queue state. "Empty" means the queue holds no executable motion:
    /// zero buffered moves, remaining vector distance inside the tolerance, and line occupancy within the
    /// controller's post-drain reservation (<see cref="ZMotionOptions.DrainedLineSlotHold"/>). Requiring the
    /// line buffer to read exactly full again would deadlock every gate after a completed run, because the
    /// controller keeps the last merged segment's slot allocated.
    /// </summary>
    private BufferSnapshot TranslateBuffer(int reportedValue, int? movesBuffered = null, double? remainingVectorDistance = null)
    {
        if (!_options.BufferStateVerified)
            return new BufferSnapshot(_options.BufferCapacity, 0, false, movesBuffered, remainingVectorDistance, Verified: false);
        var accepted = _options.ReportedLineBufferIsFreeSlots
            ? Math.Clamp(_options.BufferCapacity - reportedValue, 0, _options.BufferCapacity)
            : Math.Clamp(reportedValue, 0, _options.BufferCapacity);
        var drained = movesBuffered.GetValueOrDefault() == 0 &&
            (remainingVectorDistance is not { } vector || Math.Abs(vector) <= VectorDrainTolerance);
        var empty = drained && accepted <= _options.DrainedLineSlotHold;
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
    /// <summary>
    /// 工程动作前的静止确认。默认先强制关光（手动激光绝不能在无人看管的工程动作中保持输出）；
    /// keepLaserState 为 true 时（手动激光开启期间的空走定位）跳过关光，只确认三轴静止与缓冲状态，
    /// TTL 由协调器的手动激光会话继续看护。
    /// </summary>
    private void EnsureEngineeringIdle(bool keepLaserState = false)
    {
        EnsurePendingAccelerationRestoredUnsafe();
        if (!keepLaserState)
            SetLaserImmediately(false);
        var x = ReadAxisTelemetry(_options.XAxis);
        var a = ReadAxisTelemetry(_options.AAxis);
        var b = ReadAxisTelemetry(_options.BAxis);
        var buffer = 0;
        var moves = 0;
        Check("ZAux_Direct_GetRemain_LineBuffer", _native.GetRemainLineBuffer(_handle, _options.BufferAnchorAxis, ref buffer));
        Check("ZAux_Direct_GetMovesBuffered", _native.GetMovesBuffered(_handle, _options.BufferAnchorAxis, ref moves));
        if (x.Idle != -1 || a.Idle != -1 || b.Idle != -1)
            throw new InvalidOperationException("三轴仍在运动，拒绝执行工程回零/点动。请先执行软件停止并确认三轴静止。");
        // Only a queue known to be non-empty may refuse a commissioning move. An unverified buffer must not:
        // this path cannot have queued anything itself (drawing is refused by ValidateForMotion until the
        // semantics are frozen), and treating it as busy would leave the machine impossible to home or jog
        // exactly while it is being commissioned. Drawing keeps the conservative reading.
        var queue = TranslateBuffer(buffer, moves);
        if (queue.Verified && !queue.IsEmpty)
            throw new InvalidOperationException("运动缓冲不为空，拒绝执行工程回零/点动。请先执行软件停止并确认三轴静止。");
    }

    /// <summary>
    /// Positioning is the one commissioning action that needs a reference point, so it is refused unless the
    /// configured homing path reports completion. An unconfigured controller status bit cannot prove homing,
    /// which must fail closed rather than let an absolute move start from an unknown datum.
    /// </summary>
    private void EnsureHomedForPositioning(EngineeringAxis axis)
    {
        var driveHoming = _options.Engineering?.ForAxis(axis).Homing?.UseDriveHoming == true;
        if (!driveHoming && _options.HomedStatusMask == 0)
            throw new InvalidOperationException($"未配置回零状态位，拒绝 {axis} 轴定位。请在 machine.json 中确认 homedStatusMask。");
        var status = 0;
        Check("ZAux_Direct_GetAxisStatus", _native.GetAxisStatus(_handle, AxisNumber(axis), ref status));
        if ((status & SoftLimitStatusMask) != 0)
            throw new InvalidOperationException($"{axis} 轴已触发软限位，拒绝定位。请先排除限位状态。");
        if (!IsAxisHomed(axis, status))
            throw new InvalidOperationException($"{axis} 轴未回零，拒绝定位。请先执行 {axis} 轴回零。");
    }

    private void EnsureConfigurationIdle()
    {
        EnsurePendingAccelerationRestoredUnsafe();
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
