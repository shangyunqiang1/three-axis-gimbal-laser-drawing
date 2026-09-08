using LaserDrawing.Domain;

namespace LaserDrawing.Application;

public sealed record JobPreparationResult(PreparedArtworkPlan Prepared, PreflightResult Preflight);

/// <summary>Coordinates artwork planning and a read-only controller preflight for one proposed job.</summary>
public sealed class JobPreparationService(
    IArtworkPlanner planner,
    JobCoordinator coordinator,
    IKinematicsModel? kinematics)
{
    public string? KinematicsModelVersion => kinematics?.ModelVersion;

    public async Task<JobPreparationResult> PrepareAndCheckAsync(
        ArtworkDocument artwork,
        PaperSetup setup,
        Recipe recipe,
        bool operatorConfirmed,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var model = kinematics ?? throw new InvalidOperationException(
            "未加载经 P0 批准的机构标定；machine.json 配置完成前不允许规划或真实运动。");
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
