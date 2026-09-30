using System.Globalization;
using LaserDrawing.Domain;

namespace LaserDrawing.Domain.Tests;

public class ContourRegionOrderingTests
{
    private static PaperPoint Point(double u, double v) => new(new(u), new(v));

    [Fact]
    public void Regions_are_drawn_left_to_right_and_units_top_down()
    {
        // 左区：方形（嵌套范围内的竖直线顶部更高，先画）；右区：独立横线最后。
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours =
        [
            [Point(0, 0), Point(10, 0), Point(10, 10), Point(0, 10), Point(0, 0)],
            [Point(5, 12), Point(5, 20)],
            [Point(30, 0), Point(50, 0)],
        ];

        var ordered = ContourRegionOrdering.Order(contours);

        Assert.Equal(3, ordered.Count);
        Assert.Equal(new[] { Point(5, 20), Point(5, 12) }, ordered[0]);
        Assert.Equal(new[] { Point(0, 10), Point(10, 10), Point(10, 0), Point(0, 0), Point(0, 10) }, ordered[1]);
        Assert.Equal(new[] { Point(30, 0), Point(50, 0) }, ordered[2]);
    }

    [Fact]
    public void Interleaved_units_share_one_region_while_a_clear_gap_starts_a_new_one()
    {
        // 两条横向交错线（交叠 10 mm ≥ 阈值）同区，右侧留白 ≥ 阈值的横线独立成区。
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours =
        [
            [Point(5, 0), Point(15, 5)],
            [Point(0, 10), Point(20, 10)],
            [Point(40, 0), Point(41, 3)],
        ];

        var ordered = ContourRegionOrdering.Order(contours);

        Assert.Equal(3, ordered.Count);
        Assert.Equal(new[] { Point(0, 10), Point(20, 10) }, ordered[0]);
        Assert.Equal(new[] { Point(5, 0), Point(15, 5) }, ordered[1]);
        Assert.Equal(new[] { Point(40, 0), Point(41, 3) }, ordered[2]);
    }

    [Fact]
    public void Overlap_below_the_threshold_keeps_units_in_separate_regions()
    {
        // 交叠 0.5 mm < 1 mm 阈值且不嵌套：不归同区，仍按从左到右分两区。
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours =
        [
            [Point(10.5, 0), Point(20, 0)],
            [Point(0, 0), Point(10, 0)],
        ];

        var ordered = ContourRegionOrdering.Order(contours);

        Assert.Equal(new[] { Point(0, 0), Point(10, 0) }, ordered[0]);
        Assert.Equal(new[] { Point(10.5, 0), Point(20, 0) }, ordered[1]);
    }

    [Fact]
    public void Transitive_overlap_forms_one_region_ordered_top_down()
    {
        // A–B、B–C 各自交叠恰好达到阈值，传递闭包把三者并为一个区域，区域内自上而下。
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours =
        [
            [Point(19, -20), Point(30, -20)],
            [Point(0, 0), Point(10, 0)],
            [Point(20, -10), Point(9, -10)],
        ];

        var ordered = ContourRegionOrdering.Order(contours);

        Assert.Equal(new[]
        {
            new[] { Point(0, 0), Point(10, 0) },
            new[] { Point(9, -10), Point(20, -10) },
            new[] { Point(19, -20), Point(30, -20) },
        }, ordered);
    }

    [Fact]
    public void Open_strokes_start_from_their_left_endpoint()
    {
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours =
        [
            [Point(20, 5), Point(0, 5)],
            [Point(5, 0), Point(5, 10)],
        ];

        var ordered = ContourRegionOrdering.Order(contours);

        // 两条线横向区间嵌套同区，从上到下后各自从顶端/左端起笔。
        Assert.Equal(new[] { Point(5, 10), Point(5, 0) }, ordered[0]);
        Assert.Equal(new[] { Point(0, 5), Point(20, 5) }, ordered[1]);
    }

    [Fact]
    public void Closed_contours_start_at_the_leftmost_point_going_up()
    {
        // 自左下角向右列出的方形：最左点并列取更高的左上角，旋转后首段向下，整体反转成向右。
        IReadOnlyList<IReadOnlyList<PaperPoint>> clockwise =
            [[Point(0, 0), Point(10, 0), Point(10, 10), Point(0, 10), Point(0, 0)]];
        var ordered = ContourRegionOrdering.Order(clockwise);
        Assert.Equal(new[] { Point(0, 10), Point(10, 10), Point(10, 0), Point(0, 0), Point(0, 10) }, ordered[0]);

        // 已符合起笔与方向的闭合轮廓保持原样。
        IReadOnlyList<IReadOnlyList<PaperPoint>> alreadyOrdered =
            [[Point(0, 10), Point(10, 10), Point(10, 0), Point(0, 0), Point(0, 10)]];
        Assert.Equal(alreadyOrdered[0], ContourRegionOrdering.Order(alreadyOrdered)[0]);
    }

    [Fact]
    public void Reversal_moves_arrival_radii_to_the_reversed_arrival_points()
    {
        // 闭合轮廓反转后，各段的到达半径必须随段迁移：新列表第 j 点的半径是原列表倒数第 j 段的半径。
        var arc = new ArcCurve(new(5, 5), 7.1);
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours =
        [
            new[]
            {
                Point(0, 0) with { OutgoingSourceCurve = arc },
                Point(10, 0) with { IncomingCurveRadiusMm = 100, IncomingSourceCurve = arc, OutgoingSourceCurve = arc },
                Point(10, 10) with { IncomingCurveRadiusMm = 50, IncomingSourceCurve = arc, OutgoingSourceCurve = arc },
                Point(0, 10) with { IncomingCurveRadiusMm = 80, IncomingSourceCurve = arc, OutgoingSourceCurve = arc },
                Point(0, 0) with { IncomingCurveRadiusMm = 70, IncomingSourceCurve = arc },
            },
        ];

        var ordered = ContourRegionOrdering.Order(contours)[0];

        Assert.Equal(
            new[] { Point(0, 10), Point(10, 10), Point(10, 0), Point(0, 0), Point(0, 10) },
            ordered.Select(point => new PaperPoint(point.U, point.V)).ToArray());
        Assert.Null(ordered[0].IncomingCurveRadiusMm);
        Assert.Equal(80, ordered[1].IncomingCurveRadiusMm!.Value, 10);
        Assert.Equal(50, ordered[2].IncomingCurveRadiusMm!.Value, 10);
        Assert.Equal(100, ordered[3].IncomingCurveRadiusMm!.Value, 10);
        Assert.Equal(70, ordered[4].IncomingCurveRadiusMm!.Value, 10);
        // 曲线标记跟随点本身保留（引入段按首段实际几何双向判定来源）。
        Assert.Same(arc, ordered[0].IncomingSourceCurve);
        Assert.Same(arc, ordered[0].OutgoingSourceCurve);
        Assert.Same(arc, ordered[1].OutgoingSourceCurve);
        Assert.Null(ordered[3].OutgoingSourceCurve);
    }

    [Fact]
    public void Ordering_preserves_geometry_and_is_deterministic()
    {
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours =
        [
            [Point(30, 0), Point(50, 0)],
            [Point(0, 0), Point(10, 0), Point(10, 10), Point(0, 10), Point(0, 0)],
            [Point(20, 5), Point(0, 5)],
        ];

        var first = ContourRegionOrdering.Order(contours);
        var second = ContourRegionOrdering.Order(contours);
        Assert.Equal(first, second);

        // 无向基本段多重集不变：排序不丢线、不重描、不新增连接线。
        var expected = contours.SelectMany(StrokeKeys).OrderBy(key => key).ToArray();
        var actual = first.SelectMany(StrokeKeys).OrderBy(key => key).ToArray();
        Assert.Equal(expected, actual);
        Assert.Equal(3, first.Count);
    }

    private static IEnumerable<string> StrokeKeys(IReadOnlyList<PaperPoint> stroke)
    {
        for (var index = 1; index < stroke.Count; index++)
        {
            var a = (U: Math.Round(stroke[index - 1].U.Value * 10000), V: Math.Round(stroke[index - 1].V.Value * 10000));
            var b = (U: Math.Round(stroke[index].U.Value * 10000), V: Math.Round(stroke[index].V.Value * 10000));
            var (first, second) = a.CompareTo(b) <= 0 ? (a, b) : (b, a);
            yield return string.Create(CultureInfo.InvariantCulture, $"{first.U}:{first.V}|{second.U}:{second.V}");
        }
    }
}
