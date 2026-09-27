using LaserDrawing.Domain;

namespace LaserDrawing.Domain.Tests;

/// <summary>
/// 回归：五角星细分不会异常降速；尖角沿用原有的非零结点速度；同步降速只由 X 动态参数决定。
/// </summary>
public class TimingRegressionTests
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

    [Fact]
    public void Five_point_star_duration_stays_near_four_point_eight_seconds_across_sampling_density()
    {
        var planner = CreatePlanner();
        var star = Star();
        var coarse = BaseRecipe with { MaxSegmentLengthMm = 5 };
        var fine = BaseRecipe with { MaxSegmentLengthMm = 1 };

        var fixedCoarse = planner.Plan(star, Setup, coarse);
        var fixedFine = planner.Plan(star, Setup, fine);
        var manualCoarse = planner.Plan(star, Setup, coarse, ManualSettings(), DynamicLimits);
        var manualFine = planner.Plan(star, Setup, fine, ManualSettings(), DynamicLimits);
        var autoCoarse = planner.Plan(star, Setup, coarse, AutoSettings(), DynamicLimits);
        var autoFine = planner.Plan(star, Setup, fine, AutoSettings(), DynamicLimits);

        // 10 条约 75 mm 的边在 5/1 mm 上限下分别二分为 16/128 段。
        Assert.Equal(161, manualCoarse.ExecutionPointCount);
        Assert.Equal(1281, manualFine.ExecutionPointCount);

        // 固定 X（无动态参数）沿用配方包络估时：对细分密度不敏感。
        Assert.InRange(fixedCoarse.EstimatedDuration.TotalSeconds, 4.5, 5.2);
        Assert.InRange(fixedFine.EstimatedDuration.TotalSeconds, 4.5, 5.2);
        Assert.InRange(fixedFine.EstimatedDuration.TotalSeconds / fixedCoarse.EstimatedDuration.TotalSeconds, .95, 1.05);
        // 往返计划带控制器动态参数：估时按基准轴 X 的 ACCEL（1000，高于配方 700）成形，略快于固定 X
        // 基准；细分密度经"命令阶梯"单向微增（细分的结点速度更贴近配方包络），不允许异常降速回归。
        foreach (var (coarsePlan, finePlan) in new[] { (manualCoarse, manualFine), (autoCoarse, autoFine) })
        {
            Assert.InRange(coarsePlan.EstimatedDuration.TotalSeconds, 3.9, 4.7);
            Assert.InRange(finePlan.EstimatedDuration.TotalSeconds, 3.9, 4.7);
            Assert.InRange(finePlan.EstimatedDuration.TotalSeconds / coarsePlan.EstimatedDuration.TotalSeconds, 1, 1.12);
        }
        Assert.Equal(1, autoCoarse.XReciprocation!.RoundTrips);
        Assert.Equal(1, autoFine.XReciprocation!.RoundTrips);
    }

    [Fact]
    public void Five_point_star_keeps_nonzero_speed_at_sharp_corners_and_continuous_collinear_subdivisions()
    {
        var plan = CreatePlanner().Plan(Star(), Setup, BaseRecipe, ManualSettings(), DynamicLimits);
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
                // 恢复原有拐角模型：非反向的尖角按方向夹角减速，不强制停车。
                Assert.True(left.EndSpeed > 0);
                Assert.True(right.StartSpeed > 0);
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
        // 计划边界仍从静止起步、结束，内部尖角不因此被强制停车。
        Assert.Equal(9, corners);
        Assert.Equal(0, drawing[0].StartSpeed, 8);
        Assert.Equal(0, drawing[^1].EndSpeed, 8);
        Assert.True(continuousSubdivisions > 100);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.0001)]
    [InlineData(double.NaN)]
    public void A_and_b_limits_do_not_change_commands_or_estimation_when_options_are_off(double abLimit)
    {
        var planner = CreateLongPlanner();
        var line = new[] { new PaperPoint(new(-200), new(0)), new PaperPoint(new(400), new(0)) };
        var settings = new XReciprocationSettings(true, new(50), new(100), 10);
        var xOnly = new AxisDynamicLimits(100, 5000, 180, 360, 180, 360);
        var unusableAb = new AxisDynamicLimits(100, 5000, abLimit, abLimit, abLimit, abLimit);

        var expected = planner.Plan(line, LongSetup, BaseRecipe, settings, xOnly);
        var withUnusableAb = planner.Plan(line, LongSetup, BaseRecipe, settings, unusableAb);

        Assert.Equal(1, expected.XReciprocation!.SpeedScale);
        Assert.Equal(expected.XReciprocation.SpeedScale, withUnusableAb.XReciprocation!.SpeedScale, 8);
        Assert.Equal(expected.EffectiveDrawingSeconds, withUnusableAb.EffectiveDrawingSeconds, 8);
        Assert.Equal(expected.EstimatedDuration, withUnusableAb.EstimatedDuration);
        Assert.Equal(expected.Hash, withUnusableAb.Hash);
    }

}
