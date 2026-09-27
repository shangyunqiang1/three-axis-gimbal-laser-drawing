using LaserDrawing.Domain;

namespace LaserDrawing.Domain.Tests;

public class CurveSpeedLimitTests
{
    [Fact]
    public void Independent_curve_limit_preserves_fast_straight_acceleration_and_slow_circle()
    {
        var setup = new PaperSetup(new(1000), new(0), new(210), new(297), new(75), new(0), "independent-accel");
        var model = new CalibratedKinematicsModel(new("independent-accel", SchemaVersion: 2, LaserOffsetZ: 55),
            new SoftLimits(new(-100), new(200), new(-60), new(60), new(-40), new(40)));
        var planner = new TrajectoryPlanner(model);
        PaperPoint[] line = [new(new(10), new(-30)), new(new(140), new(-30))];
        var circle = Enumerable.Range(0, 65).Select(i => new PaperPoint(
            new(75 + 6 * Math.Cos(i * Math.PI / 32)), new(30 + 6 * Math.Sin(i * Math.PI / 32)))
            { IsCurveSample = i > 0 && i < 64, IncomingCurveRadiusMm = i > 0 ? 6 : null }).ToArray();
        var fast = new Recipe("independent-accel", 200, .2, CornerAccelerationMmPerSecondSquared: 3000,
            MaxSegmentLengthMm: 2)
        { PreserveCorners = true, CurveCentripetalAccelerationMmPerSecondSquared = 10, RapidApproachDistanceMm = 0 };
        var allSlow = fast with { CornerAccelerationMmPerSecondSquared = 10 };
        var allFast = fast with { CurveCentripetalAccelerationMmPerSecondSquared = 3000 };
        var straightFast = planner.Plan(line, setup, fast);
        var straightSlow = planner.Plan(line, setup, allSlow);
        Assert.True(straightFast.EffectiveDrawingSeconds < straightSlow.EffectiveDrawingSeconds / 2);
        var circleIndependent = planner.Plan(circle, setup, fast);
        var circleSlow = planner.Plan(circle, setup, allSlow);
        var circleFast = planner.Plan(circle, setup, allFast);
        Assert.True(circleIndependent.EffectiveDrawingSeconds > circleFast.EffectiveDrawingSeconds * 5);
        Assert.True(circleIndependent.EffectiveDrawingSeconds < circleSlow.EffectiveDrawingSeconds);
        Assert.NotEqual(circleIndependent.Hash, circleFast.Hash);
    }

    [Fact]
    public void Invalid_curve_limit_is_rejected()
    {
        Assert.NotEmpty((new Recipe("x", 100, .2) { CurveCentripetalAccelerationMmPerSecondSquared = 0 }).Validate());
        Assert.NotEmpty((new Recipe("x", 100, .2) { CurveCentripetalAccelerationMmPerSecondSquared = double.NaN }).Validate());
    }

    [Fact]
    public void Drawing_speed_priority_preserves_the_separate_curve_limit()
    {
        var setup = new PaperSetup(new(1000), new(0), new(210), new(297), new(75), new(0), "priority-curve");
        var planner = new TrajectoryPlanner(new CalibratedKinematicsModel(
            new("priority-curve", SchemaVersion: 2, LaserOffsetZ: 55),
            new SoftLimits(new(-100), new(200), new(-60), new(60), new(-40), new(40))));
        var circle = Enumerable.Range(0, 65).Select(i => new PaperPoint(
            new(75 + 6 * Math.Cos(i * Math.PI / 32)), new(6 * Math.Sin(i * Math.PI / 32)))
            { IsCurveSample = i > 0 && i < 64, IncomingCurveRadiusMm = i > 0 ? 6 : null }).ToArray();
        var recipe = new Recipe("priority-curve", 200, .2, CornerAccelerationMmPerSecondSquared: 3000,
            MaxSegmentLengthMm: 2)
        { PreserveCorners = true, CurveCentripetalAccelerationMmPerSecondSquared = 10, RapidApproachDistanceMm = 0 };
        var settings = new XReciprocationSettings(false, new(50), new(100), 1) { PrioritizeDrawingSpeed = true };
        var limits = new AxisDynamicLimits(1e6, 1e8, 1e6, 1e8, 1e6, 1e8);
        var plan = planner.Plan(circle, setup, recipe, settings, limits);
        Assert.Equal(1, plan.DrawingSpeedPriority!.SpeedScale);
        Assert.InRange(plan.EffectiveDrawingSeconds, 4, 6);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Small_circle_cruise_is_limited_without_stopping_at_samples(bool reciprocate)
    {
        var setup = new PaperSetup(new(1000), new(0), new(210), new(297), new(75), new(0), "curve");
        var model = new CalibratedKinematicsModel(new("curve", SchemaVersion: 2, LaserOffsetZ: 55),
            new SoftLimits(new(-100), new(200), new(-60), new(60), new(-40), new(40)));
        var planner = new TrajectoryPlanner(model);
        var points = Enumerable.Range(0, 65).Select(i => new PaperPoint(
            new(75 + 6 * Math.Cos(i * Math.PI / 32)), new(6 * Math.Sin(i * Math.PI / 32)))
            { IsCurveSample = i > 0 && i < 64, IncomingCurveRadiusMm = i > 0 ? 6 : null }).ToArray();
        var settings = new XReciprocationSettings(reciprocate, new(50), new(100), 1);
        var recipe = new Recipe("curve", 200, .2, CornerAccelerationMmPerSecondSquared: 3000, MaxSegmentLengthMm: 2)
            { PreserveCorners = true, RapidApproachDistanceMm = 0 };
        var plan = planner.Plan(points, setup, recipe, settings, new(1e6, 1e8, 1e6, 1e8, 1e6, 1e8));
        var fine = planner.Plan(points, setup, recipe with { MaxSegmentLengthMm = .1 }, settings, new(1e6, 1e8, 1e6, 1e8, 1e6, 1e8));
        // 巡航受限的小圆上估时对细分密度不敏感；控制器动力学下逐段求和只剩浮点级微差（<1e-5 s）。
        Assert.Equal(plan.EffectiveDrawingSeconds, fine.EffectiveDrawingSeconds, 3);
        var commands = plan.Blocks.SelectMany(b => b.Commands).ToArray();
        var contour = Assert.Single(plan.ExecutionContours);
        var index = 0;
        for (var i = 1; i < commands.Length; i++)
        {
            if (commands[i].Laser != LaserGate.On) continue;
            var a = commands[i - 1].Target; var b = commands[i].Target;
            var axisLength = Math.Sqrt(Math.Pow(b.X.Value - a.X.Value, 2) + Math.Pow(b.A.Value - a.A.Value, 2) + Math.Pow(b.B.Value - a.B.Value, 2));
            var p = contour[index]; var q = contour[++index];
            var length = Math.Sqrt(Math.Pow(q.U.Value - p.U.Value, 2) + Math.Pow(q.V.Value - p.V.Value, 2));
            var speed = commands[i].SpeedProfile!;
            Assert.InRange(speed.CruiseSpeed * length / axisLength, 1, Math.Sqrt(3000 * 6) + 1e-6);
            if (index < contour.Count - 1) Assert.True(speed.EndSpeed > 0);
        }
        Assert.Equal(contour.Count - 1, index);
    }
}
