using LaserDrawing.Domain;

namespace LaserDrawing.Application;

public sealed record PreparedArtworkPlan(ArtworkDocument Artwork, ArtworkLayoutResult Layout, PlanSnapshot Plan);

public interface IArtworkPlanner
{
    /// <summary>
    /// 规划一张图。xReciprocation 为 null 或未启用时按固定 X（=Xc）规划；启用时按 X 往返规划。
    /// dynamicLimits 来自控制器当前生效的各轴驱动参数；按独立开关用于调整 X 往返或绘制局部限速。
    /// </summary>
    PreparedArtworkPlan Prepare(
        ArtworkDocument artwork,
        PaperSetup setup,
        Recipe recipe,
        IKinematicsModel kinematics,
        XReciprocationSettings? xReciprocation = null,
        AxisDynamicLimits? dynamicLimits = null,
        CancellationToken cancellationToken = default);
}
