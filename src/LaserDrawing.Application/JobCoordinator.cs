using LaserDrawing.Device;
using LaserDrawing.Domain;

namespace LaserDrawing.Application;

public enum JobState { Offline, ConnectedUnverified, Ready, Prechecking, Preloading, Running, Stopping, Paused, Unknown, FaultLocked, Completed }

public sealed record PreflightResult(bool Passed, IReadOnlyList<string> Failures)
{
    public static PreflightResult Success { get; } = new(true, []);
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
        else if (plan.Blocks.Count > 1)
            failures.Add("轨迹计划包含多个缓冲块；当前控制器协调器尚不支持完整顺序执行。");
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

public sealed class JobCoordinator(IMotionController controller, PreflightService preflight)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private BufferBlock? _pendingBlock;
    public JobState State { get; private set; } = JobState.Offline;
    public DeviceIdentity? Identity { get; private set; }
    public DeviceSnapshot? LatestSnapshot { get; private set; }
    public event EventHandler<JobState>? StateChanged;

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_pendingBlock is not null || State is JobState.Prechecking or JobState.Preloading or JobState.Running or JobState.Stopping)
                throw new InvalidOperationException("作业运行或切换状态中，拒绝重新连接控制器。");

            Identity = await controller.ConnectAsync(cancellationToken);
            Transition(JobState.ConnectedUnverified);
            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            Transition(snapshot.Connection == ConnectionState.Connected ? JobState.Ready : JobState.Unknown);
        }
        finally { _gate.Release(); }
    }

    public async Task<PreflightResult> StartAsync(PaperSetup setup, Recipe recipe, PlanSnapshot plan, bool operatorConfirmed, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_pendingBlock is not null || State is JobState.Prechecking or JobState.Preloading or JobState.Running or JobState.Stopping)
                return new(false, ["已有作业正在运行或切换状态，拒绝重复启动。"]);

            Transition(JobState.Prechecking);
            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            var result = preflight.Validate(snapshot, setup, recipe, plan, operatorConfirmed, Identity?.BufferCapacity);
            if (!result.Passed)
            {
                ClearPendingBlock();
                Transition(JobState.FaultLocked);
                return result;
            }
            var block = plan.Blocks[0];
            Transition(JobState.Preloading);
            _pendingBlock = block;
            var accepted = await controller.PreloadAsync(block, cancellationToken);
            if (accepted.BlockIndex != block.Index || accepted.AcceptedItems != block.Commands.Count)
            {
                await controller.RequestImmediateLaserOffAsync(cancellationToken);
                await controller.CancelAndClearAsync(cancellationToken);
                ClearPendingBlock();
                Transition(JobState.FaultLocked);
                return new(false, ["控制器未完整接受缓冲块。"]);
            }
            await controller.StartPreloadedAsync(block.Index, cancellationToken);
            Transition(JobState.Running);
            return PreflightResult.Success;
        }
        catch
        {
            if (_pendingBlock is not null)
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
            ClearPendingBlock();
            Transition(JobState.Unknown);
            throw;
        }
        finally { _gate.Release(); }
    }

    public async Task<PreflightResult> CheckAsync(PaperSetup setup, Recipe recipe, PlanSnapshot plan, bool operatorConfirmed, CancellationToken cancellationToken)
    {
        var snapshot = await RefreshAsync(cancellationToken);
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
            if (snapshot.Connection != ConnectionState.Connected)
            {
                ClearPendingBlock();
                Transition(JobState.Unknown);
            }
            else if (State == JobState.Running)
            {
                if (snapshot.X.Alarm || snapshot.A.Alarm || snapshot.B.Alarm)
                {
                    ClearPendingBlock();
                    Transition(JobState.FaultLocked);
                }
                else if (!snapshot.X.Moving && !snapshot.A.Moving && !snapshot.B.Moving && snapshot.Buffer.IsEmpty && snapshot.Laser == OutputState.Off)
                {
                    ClearPendingBlock();
                    Transition(JobState.Completed);
                }
            }
            else if (State is JobState.ConnectedUnverified or JobState.Unknown)
                Transition(JobState.Ready);
            if (State == stateBeforeRefresh)
                StateChanged?.Invoke(this, State);
            return snapshot;
        }
        catch
        {
            Transition(JobState.Unknown);
            throw;
        }
        finally { _gate.Release(); }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (State is JobState.Offline or JobState.Completed) return;
            Transition(JobState.Stopping);
            ClearPendingBlock();
            await controller.RequestImmediateLaserOffAsync(cancellationToken);
            await controller.CancelAndClearAsync(cancellationToken);
            await controller.RequestImmediateLaserOffAsync(cancellationToken);
            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            Transition(snapshot.Connection == ConnectionState.Connected &&
                !snapshot.X.Moving && !snapshot.A.Moving && !snapshot.B.Moving &&
                snapshot.Laser == OutputState.Off && snapshot.Buffer.IsEmpty
                ? JobState.Ready
                : JobState.Unknown);
        }
        catch { Transition(JobState.Unknown); throw; }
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
            ClearPendingBlock();
            await controller.RequestImmediateLaserOffAsync(cancellationToken);
            await controller.CancelAndClearAsync(cancellationToken);
            await controller.RequestImmediateLaserOffAsync(cancellationToken);
            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            Transition(snapshot.Connection == ConnectionState.Connected && !snapshot.X.Moving && !snapshot.A.Moving && !snapshot.B.Moving && snapshot.Laser == OutputState.Off && snapshot.Buffer.IsEmpty
                ? JobState.Paused
                : JobState.Unknown);
        }
        catch { Transition(JobState.Unknown); throw; }
        finally { _gate.Release(); }
    }

    public async Task StartHomingAsync(EngineeringAxis axis, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (State == JobState.Running) throw new InvalidOperationException("作业运行中，拒绝执行单轴回零。请先停止作业。" );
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
            if (State == JobState.Running) throw new InvalidOperationException("作业运行中，拒绝写入轴参数。请先停止作业。" );
            await controller.ApplyAxisProfileAsync(axis, cancellationToken);
            LatestSnapshot = await controller.ReadSnapshotAsync(cancellationToken);
        }
        finally { _gate.Release(); }
    }

    public async Task StartJogAsync(EngineeringAxis axis, int direction, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (State == JobState.Running) throw new InvalidOperationException("作业运行中，拒绝执行单轴点动。请先停止作业。" );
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

    private void ClearPendingBlock() => _pendingBlock = null;
}
