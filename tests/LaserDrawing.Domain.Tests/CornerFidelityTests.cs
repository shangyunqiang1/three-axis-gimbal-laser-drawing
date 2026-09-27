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

}
