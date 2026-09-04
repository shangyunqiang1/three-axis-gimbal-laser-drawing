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
    public PreflightResult Validate(DeviceSnapshot snapshot, PaperSetup setup, Recipe recipe, PlanSnapshot? plan, bool operatorConfirmed)
    {
        var failures = new List<string>();
        if (snapshot.Connection != ConnectionState.Connected) failures.Add("控制器未连接或状态未知。");
        if (!snapshot.X.Homed || !snapshot.A.Homed || !snapshot.B.Homed) failures.Add("X/A/B 伺服回零未完成。");
        if (snapshot.X.Alarm || snapshot.A.Alarm || snapshot.B.Alarm) failures.Add("存在伺服报警。");
        if (!snapshot.Buffer.IsEmpty) failures.Add("运动缓冲不为空。");
        if (snapshot.Laser != OutputState.Off) failures.Add("激光 TTL 未确认关闭。");
        failures.AddRange(setup.Validate());
        failures.AddRange(recipe.Validate());
        if (plan is null || plan.Blocks.Count == 0 || plan.Blocks.Any(x => !x.IsValid(recipe.EffectiveBufferCapacity))) failures.Add("轨迹计划或缓冲块无效。");
        if (!operatorConfirmed) failures.Add("尚未完成现场安全确认。");
        return failures.Count == 0 ? PreflightResult.Success : new(false, failures);
    }
}

public sealed class JobCoordinator(IMotionController controller, PreflightService preflight)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    public JobState State { get; private set; } = JobState.Offline;
    public DeviceIdentity? Identity { get; private set; }
    public DeviceSnapshot? LatestSnapshot { get; private set; }
    public event EventHandler<JobState>? StateChanged;

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        Identity = await controller.ConnectAsync(cancellationToken);
        Transition(JobState.ConnectedUnverified);
        var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
        LatestSnapshot = snapshot;
        Transition(snapshot.Connection == ConnectionState.Connected ? JobState.Ready : JobState.Unknown);
    }

    public async Task<PreflightResult> StartAsync(PaperSetup setup, Recipe recipe, PlanSnapshot plan, bool operatorConfirmed, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            Transition(JobState.Prechecking);
            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            var result = preflight.Validate(snapshot, setup, recipe, plan, operatorConfirmed);
            if (!result.Passed) { Transition(JobState.FaultLocked); return result; }
            var block = plan.Blocks[0];
            Transition(JobState.Preloading);
            var accepted = await controller.PreloadAsync(block, cancellationToken);
            if (accepted.AcceptedItems != block.Commands.Count) { Transition(JobState.FaultLocked); return new(false, ["控制器未完整接受缓冲块。"]); }
            await controller.StartPreloadedAsync(block.Index, cancellationToken);
            Transition(JobState.Running);
            return PreflightResult.Success;
        }
        catch
        {
            Transition(JobState.Unknown);
            throw;
        }
        finally { _gate.Release(); }
    }

    public async Task<PreflightResult> CheckAsync(PaperSetup setup, Recipe recipe, PlanSnapshot plan, bool operatorConfirmed, CancellationToken cancellationToken)
    {
        var snapshot = await RefreshAsync(cancellationToken);
        return preflight.Validate(snapshot, setup, recipe, plan, operatorConfirmed);
    }

    /// <summary>Reads an authoritative device snapshot without issuing a motion or output command.</summary>
    public async Task<DeviceSnapshot> RefreshAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            if (snapshot.Connection != ConnectionState.Connected)
                Transition(JobState.Unknown);
            else if (State == JobState.Running)
            {
                if (snapshot.X.Alarm || snapshot.A.Alarm || snapshot.B.Alarm)
                    Transition(JobState.FaultLocked);
                else if (!snapshot.X.Moving && !snapshot.A.Moving && !snapshot.B.Moving && snapshot.Buffer.IsEmpty && snapshot.Laser == OutputState.Off)
                    Transition(JobState.Completed);
            }
            else if (State is not (JobState.Preloading or JobState.Stopping))
                Transition(JobState.Ready);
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
            await controller.RequestImmediateLaserOffAsync(cancellationToken);
            await controller.CancelAndClearAsync(cancellationToken);
            await controller.RequestImmediateLaserOffAsync(cancellationToken);
            var snapshot = await controller.ReadSnapshotAsync(cancellationToken);
            LatestSnapshot = snapshot;
            Transition(snapshot.Laser == OutputState.Off && snapshot.Buffer.IsEmpty ? JobState.Ready : JobState.Unknown);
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
}
