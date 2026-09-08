using LaserDrawing.Domain;

namespace LaserDrawing.Application;

public sealed record PreparedArtworkPlan(ArtworkDocument Artwork, ArtworkLayoutResult Layout, PlanSnapshot Plan);

public interface IArtworkPlanner
{
    PreparedArtworkPlan Prepare(
        ArtworkDocument artwork,
        PaperSetup setup,
        Recipe recipe,
        IKinematicsModel kinematics,
        CancellationToken cancellationToken = default);
}
