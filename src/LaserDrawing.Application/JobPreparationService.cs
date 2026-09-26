using LaserDrawing.Domain;

namespace LaserDrawing.Application;

public sealed record JobPreparationResult(PreparedArtworkPlan Prepared, PreflightResult Preflight);

/// <summary>Coordinates artwork planning and a read-only controller preflight for one proposed job.</summary>
public sealed class JobPreparationService(
    IArtworkPlanner planner,
    JobCoordinator coordinator,
    IKinematicsModel? kinematics)
{
    private IKinematicsModel? _kinematics = kinematics;

    public string? KinematicsModelVersion => _kinematics?.ModelVersion;

    /// <summary>
    /// 待机位（X=Xc、A=0、B 按纸面 ΔZ 对准纸面中心）。供操作员「到待机位置」动作使用，
    /// 与轨迹规划的首尾空移腿保持同一坐标约定；未加载有效机构模型时返回失败原因。
    /// </summary>
    public KinematicsResult<AxisPoint> ComputeStandbyPose(PaperSetup setup)
    {
        if (_kinematics is not { } model) return KinematicsResult<AxisPoint>.Failure("未加载有效的机构标定，无法计算待机位。");
        return TrajectoryPlanner.ComputeStandbyPose(model, setup);
    }

    public void UpdateKinematics(KinematicCalibration? calibration)
    {
        if (calibration is null)
        {
            _kinematics = null;
            return;
        }
        calibration.Validate();
        // 软限位取自协调器（优先控制器读取值，配置值兜底）；每次求解都重读，所以 RTSys 改限位后无需重建模型。
        _kinematics = new CalibratedKinematicsModel(calibration, () => coordinator.AxisSoftLimits);
    }

    public async Task<JobPreparationResult> PrepareAndCheckAsync(
        ArtworkDocument artwork,
        PaperSetup setup,
        Recipe recipe,
        XReciprocationSettings? xReciprocation = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var model = _kinematics ?? throw new InvalidOperationException(
            "未加载有效的机构标定；请在 machine.json 中填写并保存后再进行规划或真实运动。");
        // 各轴动态参数取自控制器当前生效来源；无法报告时为 null，规划不声称已核验动态约束。
        var dynamicLimits = coordinator.TryGetAxisDynamicLimits();
        var prepared = await Task.Run(
            () => planner.Prepare(artwork, setup, recipe, model, xReciprocation, dynamicLimits, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        // Let an issued device read finish: cancelling RefreshAsync would mark the connection
        // uncertain. User edits cancel preparation and discard its result, not device communication.
        var preflight = await coordinator.CheckAsync(setup, recipe, prepared.Plan, CancellationToken.None)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return new(prepared, preflight);
    }
}
