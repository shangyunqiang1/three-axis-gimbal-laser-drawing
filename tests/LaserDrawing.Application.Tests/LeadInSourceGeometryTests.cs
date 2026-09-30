using System;
using System.IO;
using LaserDrawing.Domain;
using LaserDrawing.Import;

namespace LaserDrawing.Application.Tests;

/// <summary>
/// 导入到规划之间的源几何链路：采样点携带圆/椭圆/样条的几何来源，随布局缩放平移，
/// 关光引入据此沿真实几何反向延长；只有采样点而没有来源时在 L &gt; 0 下明确失败。
/// </summary>
public sealed class LeadInSourceGeometryTests
{
    private static readonly PaperSetup Setup = new(new(1000), new(0), new(210), new(297), new(75), new(0), "lead-in");
    private static readonly KinematicCalibration Calibration = new("lead-in", SchemaVersion: 2, LaserOffsetZ: 55);

    private static Recipe Recipe(double distance) => new("lead-in", 120, .2, MaxSegmentLengthMm: 1,
        CornerAccelerationMmPerSecondSquared: 700)
    {
        RapidSpeedMmPerSecond = 300, RapidApproachDistanceMm = distance, PreserveCorners = true,
        CurveCentripetalAccelerationMmPerSecondSquared = 700, CurveSpeedMmPerSecond = 120
    };

    private static async System.Threading.Tasks.Task<ArtworkDocument> ImportAsync(string entities)
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        await File.WriteAllTextAsync(path, entities);
        try
        {
            return await new ArtworkImportService().ImportAsync(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>圆、椭圆、bulge 圆弧与样条的采样点都必须带上可反向求值的几何来源。</summary>
    [Fact]
    public async System.Threading.Tasks.Task Imported_curves_carry_their_source_geometry()
    {
        var artwork = await ImportAsync(CurvedEntities());

        Assert.True(artwork.IsUsable, string.Join(" ", artwork.Issues.Select(issue => issue.Message)));
        var circle = artwork.Contours.First(contour => PointDistance(contour[0], 15, 20) < 1e-6);
        var arc = Assert.IsType<ArcCurve>(circle[0].OutgoingSourceCurve);
        Assert.Equal(5, arc.Radius, 6);
        Assert.Equal(10, arc.Center.U, 6);
        Assert.Equal(20, arc.Center.V, 6);
        Assert.All(circle.Skip(1), point => Assert.NotNull(point.IncomingSourceCurve));
        Assert.Null(circle[^1].OutgoingSourceCurve);

        var ellipse = Assert.Single(artwork.Contours, contour => contour.Any(point => point.OutgoingSourceCurve is EllipseCurve));
        var ellipseCurve = Assert.IsType<EllipseCurve>(ellipse.First(point => point.OutgoingSourceCurve is EllipseCurve).OutgoingSourceCurve);
        Assert.Equal(20, ellipseCurve.MajorRadius, 6);
        Assert.Equal(10, ellipseCurve.MinorRadius, 6);

        var bulge = artwork.Contours.First(contour => PointDistance(contour[0], 10, 80) < 1e-6);
        Assert.IsType<ArcCurve>(bulge.First(point => point.OutgoingSourceCurve is ArcCurve).OutgoingSourceCurve);

        var spline = Assert.Single(artwork.Contours,
            contour => contour.Any(point => point.OutgoingSourceCurve is SplineCurve));
        var splineCurve = Assert.IsType<SplineCurve>(spline.First(point => point.OutgoingSourceCurve is SplineCurve).OutgoingSourceCurve);
        Assert.True(splineCurve.Shape.TryEvaluate(0.5, out var onCurve, out var error), error);
        Assert.True(splineCurve.Shape.TryParameterAt(PlanePoint.From(spline[2]), 1e-6, out _, out _));
    }

    /// <summary>布局缩放平移后，圆心、半径与半轴随之变换，关光引入仍与缩放后的几何一致。</summary>
    [Fact]
    public async System.Threading.Tasks.Task Layout_scales_the_source_geometry_and_the_lead_in_follows_it()
    {
        var artwork = await ImportAsync(CurvedEntities());
        var prepared = new ArtworkPlanningService().Prepare(artwork, Setup, Recipe(5),
            new CalibratedKinematicsModel(Calibration, TestLimits.Wide));

        var arc = prepared.Layout.Contours.SelectMany(contour => contour)
            .Select(point => point.OutgoingSourceCurve).OfType<ArcCurve>()
            .First(candidate => Math.Abs(candidate.Radius - 5 * prepared.Layout.Scale) < 1e-6);
        Assert.Equal(5 * prepared.Layout.Scale, arc.Radius, 6);
        // 圆上每个采样点到缩放后圆心的距离仍等于缩放后的半径。
        foreach (var point in prepared.Layout.Contours.SelectMany(contour => contour))
            if (point.OutgoingSourceCurve is ArcCurve same && same.Radius == arc.Radius)
                Assert.Equal(arc.Radius, PointDistance(point, arc.Center.U, arc.Center.V), 4);

        // 引入段的过渡点仍落在同一条缩放后的圆上。绘制顺序按“从左往右分区”重排后，全场第一条
        // 引入不一定属于这个圆，因此按各组引入段末端的绘制起点定位该圆，再取其自己的过渡点；
        // 缓冲分块会把长笔划重新开光，亮光运行数不与笔划一一对应，所以不能按运行序号取。
        var commands = prepared.Plan.Blocks.SelectMany(block => block.Commands).ToArray();
        var model = new CalibratedKinematicsModel(Calibration, TestLimits.Wide);
        PaperPoint? transition = null;
        var groupStart = -1;
        for (var index = 0; index <= commands.Length; index++)
        {
            if (index < commands.Length && commands[index].IsLeadIn)
            {
                if (groupStart < 0) groupStart = index;
                continue;
            }
            if (groupStart < 0) continue;
            // 一组引入段的最后一个命令以绘制起点 P0 收尾，它前面的那条命令终止于过渡点 Q。
            var drawingStart = model.Forward(commands[index - 1].Target, Setup).Value!;
            if (groupStart > 0 && Math.Abs(PointDistance(drawingStart, arc.Center.U, arc.Center.V) - arc.Radius) < 1e-3)
                transition = model.Forward(commands[groupStart - 1].Target, Setup).Value!;
            groupStart = -1;
        }
        Assert.NotNull(transition);
        Assert.Equal(arc.Radius, PointDistance(transition!, arc.Center.U, arc.Center.V), 3);
        Assert.Equal(5, prepared.Plan.LeadIn!.DistanceMm, 6);
    }

    /// <summary>
    /// 只有采样点、缺少 CAD 源快照的旧缓存：L &gt; 0 时阻止预检并说明原因，L = 0 时按原流程直接定位。
    /// </summary>
    [Fact]
    public async System.Threading.Tasks.Task Curve_samples_without_a_source_snapshot_block_the_preflight()
    {
        var artwork = await ImportAsync(CurvedEntities());
        // 旧缓存只保存坐标与既有曲线标记（图案库的 SavedContour 就是这样重建的），几何来源无法恢复。
        var legacy = new ArtworkDocument(artwork.SourceName,
            artwork.Contours.Select(contour => (IReadOnlyList<PaperPoint>)contour.Select(point =>
                new PaperPoint(point.U, point.V)
                {
                    IsCurveSample = point.IsCurveSample,
                    IncomingCurveRadiusMm = point.IncomingCurveRadiusMm
                }).ToArray()).ToArray(),
            artwork.Issues)
        {
            Source = null,
            TessellationOptions = null
        };

        var error = Assert.Throws<LaserDrawing.Domain.PlanningException>(() => new ArtworkPlanningService().Prepare(
            legacy, Setup, Recipe(5), new CalibratedKinematicsModel(Calibration, TestLimits.Wide)));
        Assert.Contains("关光引入", error.Message);
        Assert.Contains("几何来源", error.Message);

        // 过渡距离为 0 时同一份缓存仍可按原流程规划。
        var plan = new ArtworkPlanningService().Prepare(legacy, Setup, Recipe(0),
            new CalibratedKinematicsModel(Calibration, TestLimits.Wide));
        Assert.Null(plan.Plan.LeadIn);
    }

    private static double PointDistance(PaperPoint point, double u, double v) =>
        Math.Sqrt(Math.Pow(point.U.Value - u, 2) + Math.Pow(point.V.Value - v, 2));

    private static double PointDistance(PlanePoint point, double u, double v) =>
        Math.Sqrt(Math.Pow(point.U - u, 2) + Math.Pow(point.V - v, 2));

    /// <summary>一段包含圆、椭圆、bulge 圆弧与样条的 ASCII DXF。</summary>
    private static string CurvedEntities() => """
        0
        SECTION
        2
        ENTITIES
        0
        CIRCLE
        10
        10
        20
        20
        40
        5
        0
        ELLIPSE
        10
        60
        20
        40
        11
        20
        21
        0
        40
        0.5
        0
        LWPOLYLINE
        70
        0
        10
        10
        20
        80
        42
        1
        10
        30
        20
        80
        0
        SPLINE
        70
        8
        71
        3
        40
        0
        40
        0
        40
        0
        40
        0
        40
        1
        40
        1
        40
        1
        40
        1
        10
        40
        20
        120
        10
        50
        20
        135
        10
        70
        20
        135
        10
        80
        20
        120
        0
        ENDSEC
        0
        EOF
        """;
}
