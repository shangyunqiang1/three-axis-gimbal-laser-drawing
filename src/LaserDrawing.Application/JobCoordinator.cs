using LaserDrawing.Device;
using LaserDrawing.Domain;

namespace LaserDrawing.Application;

public enum JobState { Offline, ConnectedUnverified, Ready, Prechecking, Preloading, Running, Stopping, Paused, Unknown, FaultLocked, Completed }

public sealed record PreflightResult(bool Passed, IReadOnlyList<string> Failures)
{
    public static PreflightResult Success { get; } = new(true, []);
}

public interface IJobClock
{
    DateTimeOffset UtcNow { get; }
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}

public sealed class SystemJobClock : IJobClock
{
    public static SystemJobClock Instance { get; } = new();
    private SystemJobClock() { }
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) => Task.Delay(delay, cancellationToken);
}

public sealed class PreflightService
{
    public PreflightResult Validate(
        DeviceSnapshot snapshot,
        PaperSetup setup,
        Recipe recipe,
        PlanSnapshot? plan,
        bool operatorConfirmed,
        int? identifiedControllerBufferCapacity = null)
    {
        var failures = new List<string>();
        if (snapshot.Connection != ConnectionState.Connected) failures.Add("控制器未连接或状态未知。");
        if (!snapshot.X.Homed || !snapshot.A.Homed || !snapshot.B.Homed) failures.Add("X/A/B 伺服回零未完成。");
        if (snapshot.X.Alarm || snapshot.A.Alarm || snapshot.B.Alarm) failures.Add("存在伺服报警。");
        if (snapshot.X.Moving || snapshot.A.Moving || snapshot.B.Moving) failures.Add("存在轴正在运动。");
        if (!snapshot.Buffer.IsEmpty) failures.Add("运动缓冲不为空。");
        if (snapshot.Laser != OutputState.Off) failures.Add("激光 TTL 未确认关闭。");
        failures.AddRange(setup.Validate());
        failures.AddRange(recipe.Validate());
        var controllerCapacity = EffectiveControllerBufferCapacity(snapshot, identifiedControllerBufferCapacity);
        if (controllerCapacity is < 2 or > 512)
            failures.Add("控制器报告的缓冲容量无效。");
        else if (recipe.EffectiveBufferCapacity > controllerCapacity)
            failures.Add("配方缓冲容量超过实际控制器容量。");

        if (plan is null || plan.Blocks.Count == 0 || plan.Blocks.Any(block =>
                !block.IsValid(recipe.EffectiveBufferCapacity) || !block.IsValid(controllerCapacity)))
            failures.Add("轨迹计划或缓冲块无效。");
        if (!operatorConfirmed) failures.Add("尚未完成现场安全确认。");
        return failures.Count == 0 ? PreflightResult.Success : new(false, failures);
    }

    private static int EffectiveControllerBufferCapacity(DeviceSnapshot snapshot, int? identifiedControllerBufferCapacity)
    {
        var reportedCapacity = snapshot.Buffer.Capacity;
        if (reportedCapacity <= 0) return reportedCapacity;
        if (identifiedControllerBufferCapacity is <= 0) return identifiedControllerBufferCapacity.Value;
        return identifiedControllerBufferCapacity is { } capacity
            ? Math.Min(capacity, reportedCapacity)
            : reportedCapacity;
    }
}

public sealed class JobCoordinator(IMotionController controller, PreflightService preflight, IJobClock? clock = null)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly IJobClock _clock = clock ?? SystemJobClock.Instance;
    private BufferBlock? _pendingBlock;
    private PlanSnapshot? _executionPlan;
    private int _activeBlockPosition = -1;
    private bool _connectionUncertain;
    private bool _abortPending;
    public JobState State { get; private set; } = JobState.Offline;
    public DeviceIdentity? Identity { get; private set; }
    public DeviceSnapshot? LatestSnapshot { get; private set; }
    public int TotalBlockCount { get; private set; }
    public int CompletedBlockCount { get; private set; }
    public bool IsManualLaserTestActive { get; private set; }
    public string? LastManualLaserTestStopReason { get; private set; }
    public event EventHandler<JobState>? StateChanged;

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        var connectStarted = false;
        try
        {
            if (HasActiveExecution || IsManualLaserTestActive || State is JobState.Prechecking or JobState.Preloading or JobState.Running or JobState.Stopping)
                throw new InvalidOperationException("作业运行或切换状态中，拒绝重新连接控制器。");

            connectStarted = true;
            Identity = await controller.ConnectAsync(cancellationToken);
            Transition(JobState.ConnectedUnverified);
            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            if (snapshot.Connection == ConnectionState.Connected)
            {
                _connectionUncertain = false;
                Transition(JobState.Ready);
            }
            else
                MarkConnectionUncertain();
        }
        catch
        {
            if (connectStarted)
            {
                ClearExecutionPlan();
                LatestSnapshot = null;
                MarkConnectionUncertain();
            }
            throw;
        }
        finally { _gate.Release(); }
    }

    public async Task<PreflightResult> StartAsync(PaperSetup setup, Recipe recipe, PlanSnapshot plan, bool operatorConfirmed, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (HasActiveExecution || IsManualLaserTestActive || State is JobState.Prechecking or JobState.Preloading or JobState.Running or JobState.Stopping)
                return new(false, ["已有作业正在运行或切换状态，拒绝重复启动。"]);
            if (_connectionUncertain)
                return new(false, ["控制器状态不确定；请显式重新连接并完成预检后再启动。"]);

            Transition(JobState.Prechecking);
            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            if (!TryCopyExecutionPlan(plan, out var executionPlan, out var planFailure))
            {
                ClearExecutionPlan();
                Transition(JobState.FaultLocked);
                return new(false, [planFailure]);
            }
            var result = preflight.Validate(snapshot, setup, recipe, executionPlan, operatorConfirmed, Identity?.BufferCapacity);
            if (!result.Passed)
            {
                ClearExecutionPlan();
                Transition(JobState.FaultLocked);
                return result;
            }
            _executionPlan = executionPlan;
            TotalBlockCount = executionPlan.Blocks.Count;
            CompletedBlockCount = 0;
            _activeBlockPosition = 0;
            var block = executionPlan.Blocks[_activeBlockPosition];
            Transition(JobState.Preloading);
            _pendingBlock = block;
            var accepted = await controller.PreloadAsync(block, cancellationToken);
            if (accepted.BlockIndex != block.Index || accepted.AcceptedItems != block.Commands.Count)
            {
                await controller.RequestImmediateLaserOffAsync(cancellationToken);
                await controller.CancelAndClearAsync(cancellationToken);
                ClearExecutionPlan();
                Transition(JobState.FaultLocked);
                return new(false, ["控制器未完整接受缓冲块。"]);
            }
            await controller.StartPreloadedAsync(block.Index, cancellationToken);
            Transition(JobState.Running);
            return PreflightResult.Success;
        }
        catch
        {
            if (HasActiveExecution)
            {
                try
                {
                    await controller.RequestImmediateLaserOffAsync(CancellationToken.None);
                    await controller.CancelAndClearAsync(CancellationToken.None);
                }
                catch
                {
                    // The primary start failure is preserved; state remains Unknown when cleanup cannot be confirmed.
                }
            }
            ClearExecutionPlan();
            MarkConnectionUncertain();
            throw;
        }
        finally { _gate.Release(); }
    }

    public async Task<PreflightResult> CheckAsync(PaperSetup setup, Recipe recipe, PlanSnapshot plan, bool operatorConfirmed, CancellationToken cancellationToken)
    {
        var snapshot = await RefreshAsync(cancellationToken);
        if (_connectionUncertain)
            return new(false, ["控制器状态不确定；请显式重新连接后再执行预检。"]);
        return preflight.Validate(snapshot, setup, recipe, plan, operatorConfirmed, Identity?.BufferCapacity);
    }

    /// <summary>Reads an authoritative device snapshot without issuing a motion or output command.</summary>
    public async Task<DeviceSnapshot> RefreshAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            var stateBeforeRefresh = State;
            if (IsManualLaserTestActive && !IsManualLaserTestHealthy(snapshot))
            {
                await StopManualLaserTestCoreAsync("设备状态变化");
                return LatestSnapshot ?? snapshot;
            }
            if (snapshot.Connection != ConnectionState.Connected)
            {
                _abortPending = HasActiveExecution;
                MarkConnectionUncertain();
            }
            else if (State == JobState.Running)
            {
                if (HasAbortCondition(snapshot))
                {
                    _abortPending = true;
                    Transition(JobState.FaultLocked);
                }
                else if (CanAdvanceFrom(snapshot) && IsLastActiveBlock)
                {
                    CompletedBlockCount = TotalBlockCount;
                    ClearExecutionPlan();
                    Transition(JobState.Completed);
                }
            }
            else if (State == JobState.ConnectedUnverified || (State == JobState.Unknown && !_connectionUncertain))
                Transition(JobState.Ready);
            if (State == stateBeforeRefresh)
                StateChanged?.Invoke(this, State);
            return snapshot;
        }
        catch
        {
            _abortPending = HasActiveExecution;
            LatestSnapshot = null;
            MarkConnectionUncertain();
            throw;
        }
        finally { _gate.Release(); }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!IsManualLaserTestActive && State is JobState.Offline or JobState.Completed) return;
            if (IsManualLaserTestActive)
                await StopManualLaserTestCoreAsync("软件停止");
            Transition(JobState.Stopping);
            ClearExecutionPlan();
            await controller.RequestImmediateLaserOffAsync(cancellationToken);
            await controller.CancelAndClearAsync(cancellationToken);
            await controller.RequestImmediateLaserOffAsync(cancellationToken);
            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            if (snapshot.Connection == ConnectionState.Connected &&
                !snapshot.X.Moving && !snapshot.A.Moving && !snapshot.B.Moving &&
                snapshot.Laser == OutputState.Off && snapshot.Buffer.IsEmpty)
            {
                _connectionUncertain = false;
                Transition(JobState.Ready);
            }
            else
                MarkConnectionUncertain();
        }
        catch { LatestSnapshot = null; MarkConnectionUncertain(); throw; }
        finally { _gate.Release(); }
    }

    public async Task PauseAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (State != JobState.Running)
                throw new InvalidOperationException("仅运行中的作业可以暂停。" );
            Transition(JobState.Stopping);
            ClearExecutionPlan();
            await controller.RequestImmediateLaserOffAsync(cancellationToken);
            await controller.CancelAndClearAsync(cancellationToken);
            await controller.RequestImmediateLaserOffAsync(cancellationToken);
            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            if (snapshot.Connection == ConnectionState.Connected && !snapshot.X.Moving && !snapshot.A.Moving && !snapshot.B.Moving && snapshot.Laser == OutputState.Off && snapshot.Buffer.IsEmpty)
            {
                _connectionUncertain = false;
                Transition(JobState.Paused);
            }
            else
                MarkConnectionUncertain();
        }
        catch { LatestSnapshot = null; MarkConnectionUncertain(); throw; }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Turns on the manual laser output and confirms the controller readback.
    /// </summary>
    public async Task StartManualLaserTestAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (IsManualLaserTestActive)
                throw new InvalidOperationException("激光输出已开启。");
            if (_connectionUncertain || State is JobState.Offline or JobState.Unknown or JobState.FaultLocked)
                throw new InvalidOperationException("控制器状态不确定或未连接，无法打开激光输出。请先重新连接。");
            RejectEngineeringMotionDuringExecution();

            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            if (snapshot.Connection != ConnectionState.Connected)
                throw new InvalidOperationException("真实控制器未连接，无法打开激光输出。");

            try
            {
                await controller.RequestManualLaserOnAsync(cancellationToken);
                snapshot = await controller.ReadSnapshotAsync(cancellationToken);
                LatestSnapshot = snapshot;
                if (snapshot.Connection != ConnectionState.Connected || snapshot.Laser != OutputState.On)
                    throw new InvalidOperationException("TTL 激光输出未能由真实读回确认开启。");
            }
            catch
            {
                var offSnapshot = await ForceManualLaserOffAndReadbackAsync();
                if (!IsConfirmedLaserOff(offSnapshot))
                    MarkManualLaserFault(offSnapshot);
                throw;
            }

            IsManualLaserTestActive = true;
            LastManualLaserTestStopReason = null;
            StateChanged?.Invoke(this, State);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Idempotently de-energizes the manual laser output and requires a fresh OFF readback before the
    /// session is considered complete. A failed or contradictory readback locks the coordinator.
    /// </summary>
    public async Task StopManualLaserTestAsync(string reason, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(reason)) reason = "请求关闭激光输出";
        await _gate.WaitAsync(cancellationToken);
        try { await StopManualLaserTestCoreAsync(reason); }
        finally { _gate.Release(); }
    }

    public async Task StartHomingAsync(EngineeringAxis axis, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RejectEngineeringMotionDuringExecution();
            await controller.StartHomingAsync(axis, cancellationToken);
            LatestSnapshot = await controller.ReadSnapshotAsync(cancellationToken);
        }
        finally { _gate.Release(); }
    }

    public async Task ApplyAxisProfileAsync(EngineeringAxis axis, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RejectEngineeringMotionDuringExecution();
            await controller.ApplyAxisProfileAsync(axis, cancellationToken);
            LatestSnapshot = await controller.ReadSnapshotAsync(cancellationToken);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Applies an edited machine configuration without restarting the application.  The fresh controller
    /// readback is the safety authority: no active work, motion, queued commands, or laser output is allowed.
    /// </summary>
    public async Task<MachineConfigurationApplyResult> ApplyMachineConfigurationAsync(string configurationJson, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RejectEngineeringMotionDuringExecution();
            if (controller is not IMachineConfigurationApplier applier)
                throw new InvalidOperationException("当前控制器不支持在线应用机器参数。");

            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            EnsureMachineConfigurationIdle(snapshot);
            var result = await applier.ApplyMachineConfigurationAsync(configurationJson, cancellationToken);
            LatestSnapshot = await controller.ReadSnapshotAsync(cancellationToken);
            return result;
        }
        finally { _gate.Release(); }
    }

    public async Task StartJogAsync(EngineeringAxis axis, int direction, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RejectEngineeringMotionDuringExecution();
            await controller.StartJogAsync(axis, direction, cancellationToken);
            LatestSnapshot = await controller.ReadSnapshotAsync(cancellationToken);
        }
        finally { _gate.Release(); }
    }

    public async Task StopAxisAsync(EngineeringAxis axis, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            RejectEngineeringMotionDuringExecution();
            await controller.StopAxisAsync(axis, cancellationToken);
            LatestSnapshot = await controller.ReadSnapshotAsync(cancellationToken);
        }
        finally { _gate.Release(); }
    }

    private void Transition(JobState state)
    {
        State = state;
        StateChanged?.Invoke(this, state);
    }

    /// <summary>
    /// Advances a running, multi-block plan after a fresh controller readback proves the previous block has finished safely.
    /// Calls made while a block is still active are intentionally no-ops so periodic callers cannot overlap motion.
    /// </summary>
    public async Task AdvanceExecutionAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!HasActiveExecution) return;
            if (_abortPending)
            {
                await AbortExecutionToFaultAsync(cancellationToken);
                return;
            }
            if (State != JobState.Running) return;

            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            if (!CanAdvanceFrom(snapshot))
            {
                if (snapshot.Connection != ConnectionState.Connected)
                {
                    MarkConnectionUncertain();
                    await AbortExecutionToFaultAsync(cancellationToken);
                }
                else if (HasAbortCondition(snapshot))
                {
                    _abortPending = true;
                    Transition(JobState.FaultLocked);
                    await AbortExecutionToFaultAsync(cancellationToken);
                }
                // Moving axes or a non-empty queue indicate the current block is still in progress.
                return;
            }

            if (IsLastActiveBlock)
            {
                CompletedBlockCount = TotalBlockCount;
                ClearExecutionPlan();
                Transition(JobState.Completed);
                return;
            }

            var nextPosition = _activeBlockPosition + 1;
            CompletedBlockCount = nextPosition;
            var nextBlock = _executionPlan!.Blocks[nextPosition];
            _pendingBlock = nextBlock;
            var accepted = await controller.PreloadAsync(nextBlock, cancellationToken);
            if (accepted.BlockIndex != nextBlock.Index || accepted.AcceptedItems != nextBlock.Commands.Count)
            {
                await AbortExecutionToFaultAsync(cancellationToken);
                return;
            }

            await controller.StartPreloadedAsync(nextBlock.Index, cancellationToken);
            _activeBlockPosition = nextPosition;
            StateChanged?.Invoke(this, State);
        }
        catch
        {
            if (HasActiveExecution)
            {
                try
                {
                    await controller.RequestImmediateLaserOffAsync(CancellationToken.None);
                    await controller.CancelAndClearAsync(CancellationToken.None);
                }
                catch { }
            }
            ClearExecutionPlan();
            LatestSnapshot = null;
            MarkConnectionUncertain();
            throw;
        }
        finally { _gate.Release(); }
    }

    private bool HasActiveExecution => _executionPlan is not null;

    private bool IsLastActiveBlock => _executionPlan is not null && _activeBlockPosition == _executionPlan.Blocks.Count - 1;

    private static bool CanAdvanceFrom(DeviceSnapshot snapshot) =>
        snapshot.Connection == ConnectionState.Connected &&
        snapshot.X.Homed && snapshot.A.Homed && snapshot.B.Homed &&
        !snapshot.X.Alarm && !snapshot.A.Alarm && !snapshot.B.Alarm &&
        !snapshot.X.Moving && !snapshot.A.Moving && !snapshot.B.Moving &&
        snapshot.Laser == OutputState.Off && snapshot.Buffer.IsEmpty;

    private static void EnsureMachineConfigurationIdle(DeviceSnapshot snapshot)
    {
        if (snapshot.Connection != ConnectionState.Connected)
            throw new InvalidOperationException("真实控制器未连接，无法确认安全状态，拒绝在线应用机器参数。");
        if (snapshot.X.Moving || snapshot.A.Moving || snapshot.B.Moving)
            throw new InvalidOperationException("三轴仍在运动，拒绝在线应用机器参数。");
        if (!snapshot.Buffer.IsEmpty)
            throw new InvalidOperationException("控制器仍有运动缓存，拒绝在线应用机器参数。");
    }

    private static bool HasAbortCondition(DeviceSnapshot snapshot) =>
        snapshot.X.Alarm || snapshot.A.Alarm || snapshot.B.Alarm ||
        !snapshot.X.Homed || !snapshot.A.Homed || !snapshot.B.Homed ||
        snapshot.Laser == OutputState.Unknown ||
        (IsAtBlockBoundary(snapshot) && snapshot.Laser != OutputState.Off);

    private static bool IsAtBlockBoundary(DeviceSnapshot snapshot) =>
        !snapshot.X.Moving && !snapshot.A.Moving && !snapshot.B.Moving && snapshot.Buffer.IsEmpty;

    private async Task AbortExecutionToFaultAsync(CancellationToken cancellationToken)
    {
        try
        {
            await controller.RequestImmediateLaserOffAsync(cancellationToken);
            await controller.CancelAndClearAsync(cancellationToken);
            await controller.RequestImmediateLaserOffAsync(cancellationToken);
            ClearExecutionPlan();
            Transition(_connectionUncertain ? JobState.Unknown : JobState.FaultLocked);
        }
        catch
        {
            ClearExecutionPlan();
            LatestSnapshot = null;
            MarkConnectionUncertain();
            throw;
        }
    }

    private static bool TryCopyExecutionPlan(PlanSnapshot plan, out PlanSnapshot copied, out string failure)
    {
        var blocks = plan.Blocks
            .Select(block => new BufferBlock(block.Index, block.Commands.ToArray(), block.Sha256))
            .ToArray();
        if (blocks.Length == 0)
        {
            copied = plan;
            failure = "轨迹计划不包含可执行缓冲块。";
            return false;
        }
        if (blocks.Select(block => block.Index).Distinct().Count() != blocks.Length ||
            blocks.Select((block, position) => block.Index == position).Any(valid => !valid))
        {
            copied = plan;
            failure = "缓冲块索引必须从 0 开始连续且按顺序唯一。";
            return false;
        }
        copied = plan with { Blocks = blocks };
        failure = string.Empty;
        return true;
    }

    private async Task StopManualLaserTestCoreAsync(string reason)
    {
        IsManualLaserTestActive = false;
        LastManualLaserTestStopReason = reason;

        var snapshot = await ForceManualLaserOffAndReadbackAsync();
        if (!IsConfirmedLaserOff(snapshot))
        {
            MarkManualLaserFault(snapshot);
            throw new InvalidOperationException("未能由真实控制器读回确认 TTL 激光已关闭；已锁定后续动作。");
        }

        StateChanged?.Invoke(this, State);
    }

    private async Task<DeviceSnapshot?> ForceManualLaserOffAndReadbackAsync()
    {
        try
        {
            // Cancellation must not prevent a safety-off write after an ON request has happened.
            await controller.RequestImmediateLaserOffAsync(CancellationToken.None);
            var snapshot = await controller.ReadSnapshotAsync(CancellationToken.None);
            LatestSnapshot = snapshot;
            return snapshot;
        }
        catch
        {
            LatestSnapshot = null;
            return null;
        }
    }

    private static bool IsConfirmedLaserOff(DeviceSnapshot? snapshot) =>
        snapshot is { Connection: ConnectionState.Connected, Laser: OutputState.Off };

    private static bool IsManualLaserTestHealthy(DeviceSnapshot snapshot) =>
        snapshot.Connection == ConnectionState.Connected &&
        snapshot.Laser == OutputState.On;

    private void MarkManualLaserFault(DeviceSnapshot? snapshot)
    {
        IsManualLaserTestActive = false;
        _connectionUncertain = true;
        LatestSnapshot = snapshot;
        Transition(JobState.FaultLocked);
    }

    private void RejectEngineeringMotionDuringExecution()
    {
        if (_connectionUncertain || State == JobState.FaultLocked)
            throw new InvalidOperationException("控制器处于故障锁定或状态不确定，拒绝工程动作。请先确认激光关闭并重新连接。");
        if (IsManualLaserTestActive)
            throw new InvalidOperationException("手动激光输出已开启，无法执行工程轴动作。请先关闭激光并确认 TTL 已关闭。");
        if (HasActiveExecution || State is JobState.Prechecking or JobState.Preloading or JobState.Running or JobState.Stopping)
            throw new InvalidOperationException("作业运行或切换中，拒绝工程轴动作。请先停止作业。" );
    }

    private void ClearExecutionPlan()
    {
        _pendingBlock = null;
        _executionPlan = null;
        _activeBlockPosition = -1;
        _abortPending = false;
    }

    private void MarkConnectionUncertain()
    {
        _connectionUncertain = true;
        LatestSnapshot = null;
        Transition(JobState.Unknown);
    }
}
