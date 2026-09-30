using System.Globalization;
using LaserDrawing.Domain;
using LaserDrawing.Import;

namespace LaserDrawing.Application.Tests;

/// <summary>
/// 从左往右分区绘制的规划级验收（doc/软件设计/从左往右分区绘制_规则与验收_2026-09-30.md）：
/// 区域顺序、区域完整性、空走关光、顺序稳定、图形完整与连续轮廓，全部在真实规划链路上核对。
/// </summary>
public class RegionOrderingPlanningTests
{
    private static readonly PaperSetup Setup = new(new(1000), new(1000), new(400), new(400), new(0), new(0), "test");
    private static readonly IKinematicsModel Model = new DemoKinematicsModel(TestLimits.Wide);

    // 最大线段长度取大写值：这些样例不需要细分，执行点列因此与排序后的布局逐点对应。
    private static Recipe Recipe => new("regions", 100, .2, MaxSegmentLengthMm: 500) { RapidApproachDistanceMm = 0 };

    /// <summary>左区方形 + 左区内部竖直线（嵌套同区）+ 右区独立横线；竖直线顶部最高、先画。</summary>
    private static ArtworkDocument ThreeRegionArtwork() => new("regions",
    [
        new PaperPoint[] { new(new(0), new(0)), new(new(10), new(0)), new(new(10), new(10)), new(new(0), new(10)), new(new(0), new(0)) },
        new PaperPoint[] { new(new(5), new(12)), new(new(5), new(20)) },
        new PaperPoint[] { new(new(30), new(0)), new(new(50), new(0)) },
    ], []);

    [Fact]
    public void Plan_draws_regions_left_to_right_and_units_top_down()
    {
        var artwork = ThreeRegionArtwork();
        var prepared = new ArtworkPlanningService().Prepare(artwork, Setup, Recipe, Model);

        // 计划执行的纸面点列与排序后的布局逐点一致：规划严格按排序结果执行，无重排、无新增笔划。
        Assert.Equal(prepared.Layout.Contours.Count, prepared.Plan.ExecutionContours.Count);
        for (var index = 0; index < prepared.Layout.Contours.Count; index++)
            Assert.Equal(prepared.Layout.Contours[index], prepared.Plan.ExecutionContours[index]);

        // 布局与“从左往右分区”规则对图案坐标的直接输出一致（Fit 只做等比缩放加平移）：
        // 左区竖直线（顶部最高）→ 左区方形 → 右区横线。
        var expected = ContourRegionOrdering.Order(artwork.Contours);
        var scale = prepared.Layout.Scale;
        var points = artwork.Contours.SelectMany(contour => contour).ToArray();
        var offsetU = -scale * (points.Min(point => point.U.Value) + points.Max(point => point.U.Value)) / 2;
        var offsetV = -scale * (points.Min(point => point.V.Value) + points.Max(point => point.V.Value)) / 2;
        Assert.Equal(expected.Count, prepared.Layout.Contours.Count);
        for (var index = 0; index < expected.Count; index++)
        {
            Assert.Equal(expected[index].Count, prepared.Layout.Contours[index].Count);
            for (var pointIndex = 0; pointIndex < expected[index].Count; pointIndex++)
            {
                Assert.Equal(expected[index][pointIndex].U.Value * scale + offsetU,
                    prepared.Layout.Contours[index][pointIndex].U.Value, 6);
                Assert.Equal(expected[index][pointIndex].V.Value * scale + offsetV,
                    prepared.Layout.Contours[index][pointIndex].V.Value, 6);
            }
        }

        // 亮光运行与笔划一一对应：跨笔划（跨区域）移动全程关光，不桥接。
        // 开光命令的 Target 是线段终点，笔划起点是它前面那条命令（定位腿或最后一段引入）的终点。
        var commands = prepared.Plan.Blocks.SelectMany(block => block.Commands).ToArray();
        var runs = new List<List<PaperPoint>>();
        for (var index = 0; index < commands.Length; index++)
        {
            if (commands[index].Laser != LaserGate.On) continue;
            if (index > 0 && commands[index - 1].Laser != LaserGate.On)
                runs.Add([Model.Forward(commands[index - 1].Target).Value!]);
            runs[^1].Add(Model.Forward(commands[index].Target).Value!);
        }
        Assert.Equal(prepared.Layout.Contours.Count, runs.Count);
        for (var index = 0; index < runs.Count; index++)
        {
            Assert.Equal(prepared.Layout.Contours[index][0].U.Value, runs[index][0].U.Value, 6);
            Assert.Equal(prepared.Layout.Contours[index][0].V.Value, runs[index][0].V.Value, 6);
        }

        // 区域单调：右区最左点在左区（竖直线 + 方形）最右点右侧，执行序列不出现“左→右→左”。
        var leftMaxU = prepared.Plan.ExecutionContours.Take(2)
            .SelectMany(stroke => stroke).Max(point => point.U.Value);
        Assert.True(prepared.Plan.ExecutionContours[2].Min(point => point.U.Value) > leftMaxU + 1e-6);
    }

    [Fact]
    public void Closed_contours_execute_as_one_continuous_laser_on_run()
    {
        var prepared = new ArtworkPlanningService().Prepare(ThreeRegionArtwork(), Setup, Recipe, Model);

        // 方形（闭合轮廓）作为一条连续笔划执行：首尾重合、四条边连续覆盖，不因排序被拆碎。
        var square = Assert.Single(prepared.Plan.ExecutionContours,
            stroke => stroke[0].U.Value == stroke[^1].U.Value && stroke[0].V.Value == stroke[^1].V.Value);
        Assert.Equal(5, square.Count);
    }

    [Fact]
    public void Ordering_neither_drops_nor_duplicates_any_drawn_segment()
    {
        var artwork = ThreeRegionArtwork();
        var prepared = new ArtworkPlanningService().Prepare(artwork, Setup, Recipe, Model);
        var scale = prepared.Layout.Scale;
        var points = artwork.Contours.SelectMany(contour => contour).ToArray();
        var offsetU = -scale * (points.Min(point => point.U.Value) + points.Max(point => point.U.Value)) / 2;
        var offsetV = -scale * (points.Min(point => point.V.Value) + points.Max(point => point.V.Value)) / 2;

        // 与图案几何直接比对（纸面坐标、无向段）：不漏线、不重描、无额外连接线。
        var expected = artwork.Contours
            .SelectMany(stroke => StrokeKeys(stroke, point => (point.U.Value * scale + offsetU, point.V.Value * scale + offsetV)))
            .OrderBy(key => key).ToArray();
        var actual = prepared.Plan.ExecutionContours
            .SelectMany(stroke => StrokeKeys(stroke, point => (point.U.Value, point.V.Value)))
            .OrderBy(key => key).ToArray();
        Assert.Equal(expected, actual);
        Assert.Equal(actual.Length, actual.Distinct().Count());
    }

    [Fact]
    public void Repeated_planning_of_the_same_artwork_keeps_the_same_order()
    {
        var artwork = ThreeRegionArtwork();
        var first = new ArtworkPlanningService().Prepare(artwork, Setup, Recipe, Model);
        var second = new ArtworkPlanningService().Prepare(artwork, Setup, Recipe, Model);

        Assert.Equal(first.Plan.Hash, second.Plan.Hash);
        Assert.Equal(first.Layout.Contours, second.Layout.Contours);
        Assert.Equal(first.Plan.ExecutionContours, second.Plan.ExecutionContours);
    }

    private static IEnumerable<string> StrokeKeys(IReadOnlyList<PaperPoint> stroke, Func<PaperPoint, (double U, double V)> map)
    {
        for (var index = 1; index < stroke.Count; index++)
        {
            var a = (U: Math.Round(map(stroke[index - 1]).U * 10000), V: Math.Round(map(stroke[index - 1]).V * 10000));
            var b = (U: Math.Round(map(stroke[index]).U * 10000), V: Math.Round(map(stroke[index]).V * 10000));
            var (first, second) = a.CompareTo(b) <= 0 ? (a, b) : (b, a);
            yield return string.Create(CultureInfo.InvariantCulture, $"{first.U}:{first.V}|{second.U}:{second.V}");
        }
    }
}
