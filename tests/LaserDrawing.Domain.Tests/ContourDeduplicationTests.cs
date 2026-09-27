using LaserDrawing.Domain;

namespace LaserDrawing.Domain.Tests;

public class ContourDeduplicationTests
{
    private static PaperSetup Setup => new(new(1000), new(1000), new(800), new(600), new(0), new(0), "dh-v1");

    private static PaperPoint Point(double u, double v) => new(new(u), new(v));

    [Fact]
    public void Retraced_snowflake_is_rebuilt_so_each_place_is_drawn_once()
    {
        var strokes = ContourDeduplication.RemoveRepeatedDrawing([SnowflakeContour()]);

        // 每臂 4 条唯一线段 × 6 臂 = 24 段；18 个奇度端点 → 最少 9 笔划；
        // 原始走线全长 2880 mm（处处重描一遍），去重后有效绘图长度 1440 mm。
        Assert.Equal(9, strokes.Count);
        Assert.Equal(24, SegmentCount(strokes));
        Assert.Equal(1440, TotalLength(strokes), 6);
        var keys = strokes.SelectMany(StrokeSegments).Select(CanonicalKey).ToArray();
        Assert.Equal(keys.Length, keys.Distinct().Count());
    }

    [Fact]
    public void Unretraced_closed_contour_is_returned_unchanged()
    {
        IReadOnlyList<PaperPoint> hexagon =
        [
            Point(10, 0), Point(5, 8.660254037844386), Point(-5, 8.660254037844386),
            Point(-10, 0), Point(-5, -8.660254037844386), Point(5, -8.660254037844386), Point(10, 0)
        ];
        var stroke = Assert.Single(ContourDeduplication.RemoveRepeatedDrawing([hexagon]));
        Assert.Equal(hexagon, stroke);
    }

    [Fact]
    public void Unretraced_open_polyline_is_returned_unchanged()
    {
        IReadOnlyList<PaperPoint> polyline = [Point(0, 0), Point(30, 0), Point(30, 20)];
        var strokes = ContourDeduplication.RemoveRepeatedDrawing([polyline]);
        var stroke = Assert.Single(strokes);
        Assert.Equal(polyline, stroke);
    }

    [Fact]
    public void Contours_without_repetition_keep_their_per_point_curve_flags()
    {
        var sample = new PaperPoint(new(60), new(0)) { IsCurveSample = true, IncomingCurveRadiusMm = 30 };
        IReadOnlyList<PaperPoint> contour = [Point(0, 0), sample, Point(60, 40)];
        var stroke = Assert.Single(ContourDeduplication.RemoveRepeatedDrawing([contour]));
        Assert.Same(contour, stroke);
    }

    [Fact]
    public void Fully_retraced_stroke_between_two_contours_is_dropped()
    {
        var strokes = ContourDeduplication.RemoveRepeatedDrawing([[Point(0, 0), Point(60, 0)], [Point(60, 0), Point(0, 0)]]);
        var stroke = Assert.Single(strokes);
        Assert.Equal(Point(0, 0), stroke[0]);
        Assert.Equal(Point(60, 0), stroke[^1]);
        Assert.Equal(60, TotalLength(strokes), 6);
    }

    [Fact]
    public void Partially_shared_segment_is_drawn_once_across_contours()
    {
        var strokes = ContourDeduplication.RemoveRepeatedDrawing(
            [[Point(0, 0), Point(60, 0), Point(60, 40)], [Point(60, 0), Point(60, 40), Point(20, 40)]]);

        Assert.Equal(2, strokes.Count);
        Assert.Equal(3, SegmentCount(strokes));
        Assert.Equal(140, TotalLength(strokes), 6);
    }

    [Fact]
    public void Contained_collinear_overlap_is_split_and_deduplicated()
    {
        var strokes = ContourDeduplication.RemoveRepeatedDrawing([[Point(-50, 0), Point(150, 0)], [Point(0, 0), Point(100, 0)]]);

        var stroke = Assert.Single(strokes);
        Assert.Equal(Point(-50, 0), stroke[0]);
        Assert.Equal(Point(150, 0), stroke[^1]);
        Assert.Equal(200, TotalLength(strokes), 6);
    }

    [Fact]
    public void Back_and_forth_within_one_contour_draws_once()
    {
        var strokes = ContourDeduplication.RemoveRepeatedDrawing([[Point(0, 0), Point(60, 0), Point(0, 0)]]);
        var stroke = Assert.Single(strokes);
        Assert.Equal(Point(0, 0), stroke[0]);
        Assert.Equal(Point(60, 0), stroke[^1]);

        var withBranch = ContourDeduplication.RemoveRepeatedDrawing(
            [[Point(0, 0), Point(60, 0), Point(60, 40), Point(60, 0), Point(0, 0)]]);
        var branchStroke = Assert.Single(withBranch);
        Assert.Equal(3, branchStroke.Count);
        Assert.Equal(Point(60, 40), branchStroke[^1]);
    }

    [Fact]
    public void Duplicate_points_and_zero_length_segments_are_dropped()
    {
        var strokes = ContourDeduplication.RemoveRepeatedDrawing([[Point(0, 0), Point(0, 0), Point(60, 0)]]);
        var stroke = Assert.Single(strokes);
        Assert.Equal(2, stroke.Count);

        Assert.Empty(ContourDeduplication.RemoveRepeatedDrawing([[Point(0, 0), Point(0, 0)]]));
    }

    [Fact]
    public void Non_finite_coordinates_are_rejected()
    {
        Assert.Throws<PlanningException>(() =>
            ContourDeduplication.RemoveRepeatedDrawing([[Point(0, 0), Point(double.NaN, 0)]]));
    }

    [Fact]
    public void Planner_draws_retraced_snowflake_once_per_place()
    {
        // 演示机构 X=0.15·U（软限位 X∈[0,150]）：整朵雪花右移 150 mm 后 X∈[0,45] 可达。
        var snowflake = SnowflakeContour()
            .Select(point => new PaperPoint(new(point.U.Value + 150), point.V)).ToArray();
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(SoftLimits.Default));
        var plan = planner.Plan(snowflake, Setup, new Recipe("test", 10, .2));

        Assert.Equal(9, plan.ExecutionContours.Count);
        Assert.InRange(TotalLength(plan.ExecutionContours), 1439, 1441);
    }

    private static PaperPoint[] SnowflakeContour()
    {
        const double armRadius = 150;
        const double branchRadius = 86;
        const double branchLength = 45;
        var points = new List<PaperPoint> { new(new(0), new(0)) };
        for (var arm = 0; arm < 6; arm++)
        {
            var angle = Math.PI / 2 + arm * Math.PI / 3;
            var tip = Polar(angle, armRadius);
            var branchBase = Polar(angle, branchRadius);
            points.Add(tip);
            points.Add(branchBase);
            points.Add(Offset(branchBase, angle + Math.PI / 3, branchLength));
            points.Add(branchBase);
            points.Add(Offset(branchBase, angle - Math.PI / 3, branchLength));
            points.Add(branchBase);
            points.Add(new(new(0), new(0)));
        }
        return [.. points];

        static PaperPoint Polar(double angle, double radius) =>
            new(new(radius * Math.Cos(angle)), new(radius * Math.Sin(angle)));

        static PaperPoint Offset(PaperPoint point, double angle, double distance) =>
            new(new(point.U.Value + distance * Math.Cos(angle)), new(point.V.Value + distance * Math.Sin(angle)));
    }

    private static int SegmentCount(IReadOnlyList<IReadOnlyList<PaperPoint>> strokes) =>
        strokes.Sum(stroke => stroke.Count - 1);

    private static double TotalLength(IReadOnlyList<IReadOnlyList<PaperPoint>> strokes) =>
        strokes.Sum(stroke => StrokeSegments(stroke).Sum(segment =>
        {
            var du = segment.End.U.Value - segment.Start.U.Value;
            var dv = segment.End.V.Value - segment.Start.V.Value;
            return Math.Sqrt(du * du + dv * dv);
        }));

    private static IEnumerable<(PaperPoint Start, PaperPoint End)> StrokeSegments(IReadOnlyList<PaperPoint> stroke) =>
        stroke.Skip(1).Zip(stroke, (point, previous) => (previous, point));

    private static (long, long, long, long) CanonicalKey((PaperPoint Start, PaperPoint End) segment)
    {
        long Round(double value) => (long)Math.Round(value * 1e4);
        var (au, av, bu, bv) = (Round(segment.Start.U.Value), Round(segment.Start.V.Value),
            Round(segment.End.U.Value), Round(segment.End.V.Value));
        return au < bu || (au == bu && av <= bv) ? (au, av, bu, bv) : (bu, bv, au, av);
    }
}
