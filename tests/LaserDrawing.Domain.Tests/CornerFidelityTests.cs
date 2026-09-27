using LaserDrawing.Domain;

namespace LaserDrawing.Domain.Tests;

/// <summary>
/// 回归：五角星细分不会异常降速；可选尖角保真使用局部零速，与细分密度和速度优先兼容。
/// </summary>
public class CornerFidelityTests
{
    private static readonly PaperSetup Setup = new(new(1000), new(0), new(210), new(297), new(75), new(0), "timing-regression");
    private static readonly KinematicCalibration Calibration = new("timing-regression-v2", SchemaVersion: 2, LaserOffsetZ: 55);
    private static readonly SoftLimits Travel = new(new(0), new(150), new(-30), new(30), new(-30), new(30));
    private static readonly PaperSetup LongSetup = new(new(1000), new(0), new(800), new(600), new(75), new(0), "timing-regression-long");
    private static readonly SoftLimits LongTravel = new(new(-100), new(200), new(-60), new(60), new(-40), new(40));
    private static readonly AxisDynamicLimits DynamicLimits = new(575, 1000, 180, 360, 180, 360);
    // 本文件的断言针对尖角零速衔接与估时模型本身，统一关闭关光引入（过渡距离 0）保持比对基准不变。
    private static readonly Recipe BaseRecipe = new("timing-regression", 200, .2,
        CornerAccelerationMmPerSecondSquared: 700, MaxSegmentLengthMm: 5)
    { RapidApproachDistanceMm = 0 };

    private static TrajectoryPlanner CreatePlanner() =>
        new(new CalibratedKinematicsModel(Calibration, Travel));

    private static TrajectoryPlanner CreateLongPlanner() =>
        new(new CalibratedKinematicsModel(Calibration, LongTravel));

    private static XReciprocationSettings ManualSettings() => new(true, new(50), new(100), 1);

    private static XReciprocationSettings AutoSettings() => new(true, new(50), new(100), 1,
        CountMode: XRoundTripCountMode.Auto,
        AutoStrategy: new XRoundTripAutoStrategy(TargetPeriodSeconds: 15, AcceptableIncreaseRatio: .2));

    /// <summary>把原始 r=120/48 的十点五角星铺入 210 × 297 mm 纸面，得到 210.00 × 199.72 mm 成图。</summary>
    private static IReadOnlyList<PaperPoint> Star()
    {
        var artwork = new List<PaperPoint>();
        for (var index = 0; index < 10; index++)
        {
            var angle = (-90 + index * 36) * Math.PI / 180;
            var radius = index % 2 == 0 ? 120 : 48;
            artwork.Add(new PaperPoint(new(radius * Math.Cos(angle)), new(radius * Math.Sin(angle))));
        }
        artwork.Add(artwork[0]);
        return ArtworkLayout.FitContours([artwork], Setup)[0];
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void Star_stops_only_at_corners(bool reciprocate, bool priority, bool auto = false)
    {
        var settings = (auto ? AutoSettings() : ManualSettings()) with
        {
            Enabled = reciprocate, PrioritizeDrawingSpeed = priority, LocalDynamicSlowdown = priority
        };
        var original = CreatePlanner().Plan(Star(), Setup, BaseRecipe, settings, DynamicLimits);
        var recipe = BaseRecipe with { PreserveCorners = true };
        var plan = CreatePlanner().Plan(Star(), Setup, recipe, settings, DynamicLimits);
        var fine = CreatePlanner().Plan(Star(), Setup, recipe with { MaxSegmentLengthMm = 1 }, settings, DynamicLimits);
        Assert.True(plan.PreserveCorners);
        Assert.NotEqual(original.Hash, plan.Hash);
        // 尖角保真把配方纸面加速度真正映射到控制器，细分密度不应显著改变成图时长。
        Assert.InRange(plan.EffectiveDrawingSeconds, 6, 8);
        Assert.InRange(fine.EffectiveDrawingSeconds, 6, 8);
        Assert.InRange(Math.Abs(fine.EffectiveDrawingSeconds - plan.EffectiveDrawingSeconds), 0, 0.2);
        var contour = Assert.Single(plan.ExecutionContours);
        var drawing = plan.Blocks.SelectMany(block => block.Commands)
            .Where(command => command.Laser == LaserGate.On)
            .Select(command => Assert.IsType<SegmentSpeedProfile>(command.SpeedProfile))
            .ToArray();
        Assert.Equal(contour.Count - 1, drawing.Length);

        var corners = 0;
        var continuousSubdivisions = 0;
        for (var pointIndex = 1; pointIndex < contour.Count - 1; pointIndex++)
        {
            var previous = contour[pointIndex - 1];
            var point = contour[pointIndex];
            var next = contour[pointIndex + 1];
            var leftU = point.U.Value - previous.U.Value;
            var leftV = point.V.Value - previous.V.Value;
            var rightU = next.U.Value - point.U.Value;
            var rightV = next.V.Value - point.V.Value;
            var cross = leftU * rightV - leftV * rightU;
            var dot = leftU * rightU + leftV * rightV;
            var left = drawing[pointIndex - 1];
            var right = drawing[pointIndex];

            if (Math.Abs(cross) > 1e-7)
            {
                corners++;
                // 转角两侧均静止衔接。
                Assert.Equal(0, left.EndSpeed);
                Assert.Equal(0, right.StartSpeed);
                var leftPaperSpeed = left.EndSpeed / (left.CruiseSpeed / BaseRecipe.DrawingSpeedMmPerSecond);
                var rightPaperSpeed = right.StartSpeed / (right.CruiseSpeed / BaseRecipe.DrawingSpeedMmPerSecond);
                Assert.Equal(leftPaperSpeed, rightPaperSpeed, 8);
            }
            else if (dot > 0)
            {
                continuousSubdivisions++;
                Assert.True(left.EndSpeed > 0);
                var leftPaperSpeed = left.EndSpeed / (left.CruiseSpeed / BaseRecipe.DrawingSpeedMmPerSecond);
                var rightPaperSpeed = right.StartSpeed / (right.CruiseSpeed / BaseRecipe.DrawingSpeedMmPerSecond);
                Assert.Equal(leftPaperSpeed, rightPaperSpeed, 8);
            }
        }

        // 闭合轮廓的起点同时是终点，循环中只会看到其余 9 个内部顶点；
        // 闭合起终点也保持零速。
        Assert.Equal(9, corners);
        Assert.Equal(0, drawing[0].StartSpeed, 8);
        Assert.Equal(0, drawing[^1].EndSpeed, 8);
        Assert.True(continuousSubdivisions > 100);
    }

    /// <summary>
    /// 最小直线长度：转角两侧都是短直线的接合点连续通过，只有两侧都长于下限的转角才零速停车，
    /// 因此同一张图的预计时长明显缩短——这正是现场看到的“微段组合逐点停车”。
    /// </summary>
    [Fact]
    public void Micro_line_corners_run_continuously_when_the_min_line_length_exceeds_them()
    {
        // 本组用例按顶点位置取接合点速度，因此把最大线段长度放大到不触发细分，让执行点与图元顶点一一对应。
        var recipe = BaseRecipe with { PreserveCorners = true, MaxSegmentLengthMm = 100 };
        var stopped = CreatePlanner().Plan(Sawtooth(), Setup, recipe);
        var continuous = CreatePlanner().Plan(Sawtooth(), Setup,
            recipe with { CornerFidelityMinLineLengthMm = 5 });

        // 最小直线长度进入计划身份：同一张图用不同下限规划出的不是同一份计划。
        Assert.NotEqual(stopped.Hash, continuous.Hash);
        Assert.Equal(0, stopped.CornerFidelityMinLineLengthMm);
        Assert.Equal(5, continuous.CornerFidelityMinLineLengthMm);

        // 齿距 3 mm 的锯齿顶点：两侧都短于 5 mm，下限生效后不再逐点停车。
        for (var index = 1; index < 12; index++)
        {
            var u = 3.0 * index;
            var v = index % 2 == 0 ? 0.0 : 1.3;
            Assert.Equal((0, 0), Corner(stopped, u, v));
            var (end, start) = Corner(continuous, u, v);
            Assert.True(end > 0, $"锯齿顶点 ({u:F1}, {v:F1}) 应连续通过");
            Assert.Equal(end, start, 8);
        }

        // 短直线与长直线之间的转角按微段侧判定，同样不再停车。
        var microToLong = Corner(continuous, 36, 0);
        Assert.True(microToLong.End > 0);
        Assert.Equal(microToLong.End, microToLong.Start, 8);

        // 长边之间的真实转角（30 mm 直边转 20 mm 直边）仍保持零速保真。
        Assert.Equal((0, 0), Corner(continuous, 66, 0));
        Assert.Equal((0, 0), Corner(continuous, 66, -20));

        // 停顿消失直接体现为时长：锯齿段不再反复加减速到零。
        Assert.True(continuous.EffectiveDrawingSeconds < stopped.EffectiveDrawingSeconds * .7,
            $"期望微段连续通过后明显更短：{continuous.EffectiveDrawingSeconds:F3} s vs {stopped.EffectiveDrawingSeconds:F3} s");
    }

    /// <summary>
    /// 下限按共线细分段累计的整条直线比较，而不是按执行细分段比较：最大线段长度 1 mm 时，
    /// 一条 30 mm 直边在转角前的最后一段只有 1 mm，如果按单段比较就会被误当成微段而失去尖角保真。
    /// </summary>
    [Fact]
    public void Long_edges_keep_corner_fidelity_even_when_the_execution_subdivision_is_shorter_than_the_min_line_length()
    {
        var recipe = BaseRecipe with { PreserveCorners = true, MaxSegmentLengthMm = 1, CornerFidelityMinLineLengthMm = 5 };
        var plan = CreatePlanner().Plan(LShape(), Setup, recipe);
        var points = plan.ExecutionContours.Single();

        var corner = IndexOf(points, 30, 0);
        var lastPiece = Length(points[corner - 1], points[corner]);
        Assert.True(lastPiece <= 1 + 1e-9, $"转角前的最后一段应短于下限（≤ 最大线段长度上限）：{lastPiece:F3} mm");
        Assert.Equal((0, 0), Corner(plan, 30, 0));
    }

    /// <summary>
    /// 0 表示不设下限：所有真实转角仍零速衔接，与未设置该参数的旧配方完全一致（同一份计划哈希）。
    /// </summary>
    [Fact]
    public void Zero_min_line_length_keeps_every_real_corner_at_zero_and_the_legacy_plan_identity()
    {
        var recipe = BaseRecipe with { PreserveCorners = true, MaxSegmentLengthMm = 100 };
        var legacy = CreatePlanner().Plan(Sawtooth(), Setup, recipe);
        var explicitZero = CreatePlanner().Plan(Sawtooth(), Setup,
            recipe with { CornerFidelityMinLineLengthMm = 0 });

        Assert.Equal(legacy.Hash, explicitZero.Hash);
        Assert.Equal(legacy.EffectiveDrawingSeconds, explicitZero.EffectiveDrawingSeconds, 8);
        Assert.Equal((0, 0), Corner(explicitZero, 3, 1.3));
        Assert.Equal((0, 0), Corner(explicitZero, 6, 0));
    }

    /// <summary>
    /// 下限只约束直线：已知曲线的内部采样点照旧连续通过，直线进入曲线的接合点仍按原规则零速衔接，
    /// 不因为下限远大于弦长就把圆弧采样点当成折线转角处理。
    /// </summary>
    [Fact]
    public void Curve_samples_and_the_curve_entry_are_not_governed_by_the_min_line_length()
    {
        var recipe = BaseRecipe with { PreserveCorners = true, MaxSegmentLengthMm = 1, CornerFidelityMinLineLengthMm = 50 };
        var plan = CreatePlanner().Plan(StraightIntoArc(), Setup, recipe);

        // 20 mm 直边接半径 5 mm 圆弧的首段：接合点仍零速（已知曲线不参与下限判断）。
        Assert.Equal((0, 0), Corner(plan, 20, 0));
        // 圆弧内部采样点（含细分出的共线细分点）连续通过。
        foreach (var (u, v) in ArcVertices())
        {
            var (end, start) = Corner(plan, u, v);
            Assert.True(end > 0, $"圆弧采样点 ({u:F3}, {v:F3}) 应连续通过");
            Assert.Equal(end, start, 8);
        }
    }

    private static SegmentSpeedProfile[] Drawing(PlanSnapshot plan) =>
        plan.Blocks.SelectMany(block => block.Commands)
            .Where(command => command.Laser == LaserGate.On)
            .Select(command => Assert.IsType<SegmentSpeedProfile>(command.SpeedProfile))
            .ToArray();

    /// <summary>
    /// 按顶点纸面坐标取接合点两侧的结点速度（折算回纸面 mm/s，不随细分密度变化）：
    /// 转角停车时两侧都为零。
    /// </summary>
    private static (double End, double Start) Corner(PlanSnapshot plan, double u, double v)
    {
        var points = plan.ExecutionContours.Single();
        var profiles = Drawing(plan);
        Assert.Equal(points.Count - 1, profiles.Length);
        var index = IndexOf(points, u, v);
        Assert.InRange(index, 1, points.Count - 2);
        return (Paper(profiles[index - 1].EndSpeed, profiles[index - 1]),
            Paper(profiles[index].StartSpeed, profiles[index]));
    }

    /// <summary>控制器向量速度按该段的轴/纸面映射比例折算回纸面速度。</summary>
    private static double Paper(double speed, SegmentSpeedProfile profile) =>
        speed * BaseRecipe.DrawingSpeedMmPerSecond / profile.CruiseSpeed;

    private static int IndexOf(IReadOnlyList<PaperPoint> points, double u, double v) =>
        points.ToList().FindIndex(point => Math.Abs(point.U.Value - u) < 1e-9 && Math.Abs(point.V.Value - v) < 1e-9);

    private static double Length(PaperPoint start, PaperPoint end) =>
        Math.Sqrt(Math.Pow(end.U.Value - start.U.Value, 2) + Math.Pow(end.V.Value - start.V.Value, 2));

    /// <summary>12 个齿距 3 mm 的锯齿（齿高 1.3 mm），接 30 mm 直边，再转 20 mm 直边。</summary>
    private static IReadOnlyList<PaperPoint> Sawtooth()
    {
        var points = new List<PaperPoint> { new(new(0), new(0)) };
        for (var index = 1; index <= 12; index++)
            points.Add(new(new(3.0 * index), new(index % 2 == 0 ? 0 : 1.3)));
        points.Add(new(new(66), new(0)));
        points.Add(new(new(66), new(-20)));
        points.Add(new(new(36), new(-20)));
        return points;
    }

    /// <summary>(0,0) → (30,0) 的 30 mm 直边在 1 mm 最大线段长度下细分成 30 段，再接 (30,20) 的直角。</summary>
    private static IReadOnlyList<PaperPoint> LShape() => [new(new(0), new(0)), new(new(30), new(0)), new(new(30), new(20))];

    private const int ArcSampleCount = 6;

    /// <summary>20 mm 直边接半径 5 mm 的圆弧：圆弧点带半径来源，是曲线离散采样点而不是折线转角。</summary>
    private static IReadOnlyList<PaperPoint> StraightIntoArc()
    {
        var points = new List<PaperPoint> { new(new(0), new(0)), new(new(20), new(0)) };
        for (var index = 1; index <= ArcSampleCount; index++)
        {
            var angle = -Math.PI / 2 + Math.PI / 2 * index / ArcSampleCount;
            points.Add(new PaperPoint(new(20 + 5 * Math.Cos(angle)), new(5 + 5 * Math.Sin(angle)))
            {
                IsCurveSample = index < ArcSampleCount,
                IncomingCurveRadiusMm = 5
            });
        }
        return points;
    }

    /// <summary>圆弧上的内部采样点（不含接合点本身），用于按位置取接合点速度。</summary>
    private static IReadOnlyList<(double U, double V)> ArcVertices()
    {
        var points = new List<(double, double)>();
        for (var index = 1; index < ArcSampleCount; index++)
        {
            var angle = -Math.PI / 2 + Math.PI / 2 * index / ArcSampleCount;
            points.Add((20 + 5 * Math.Cos(angle), 5 + 5 * Math.Sin(angle)));
        }
        return points;
    }
}
