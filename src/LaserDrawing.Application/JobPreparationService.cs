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

    public void UpdateKinematics(KinematicCalibration? calibration)
    {
        if (calibration is null)
        {
            _kinematics = null;
            return;
        }
        calibration.Validate();
        _kinematics = new CalibratedKinematicsModel(calibration, SoftLimits.Default);
    }

    public async Task<JobPreparationResult> PrepareAndCheckAsync(
        ArtworkDocument artwork,
        PaperSetup setup,
        Recipe recipe,
        bool operatorConfirmed,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var model = _kinematics ?? throw new InvalidOperationException(
            "未加载有效的机构标定；请在 machine.json 中填写并保存后再进行规划或真实运动。");
        var prepared = await Task.Run(
            () => planner.Prepare(artwork, setup, recipe, model, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        // Let an issued device read finish: cancelling RefreshAsync would mark the connection
        // uncertain. User edits cancel preparation and discard its result, not device communication.
        var preflight = await coordinator.CheckAsync(setup, recipe, prepared.Plan, operatorConfirmed, CancellationToken.None)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return new(prepared, preflight);
    }
}
