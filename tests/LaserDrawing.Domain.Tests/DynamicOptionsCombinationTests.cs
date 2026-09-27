using LaserDrawing.Domain;

namespace LaserDrawing.Domain.Tests;

public class DynamicOptionsCombinationTests
{
    // 纸面中心 Xc=75 落在 X 往返范围 50–100 内：余弦分配自 Xc 起止，Xc 在范围外会被规划器明确拒绝。
    private static readonly PaperSetup Setup = new(new(1000), new(0), new(1000), new(1000), new(75), new(0), "options");
    private static readonly Recipe Recipe = new("options", 100, .2, CornerAccelerationMmPerSecondSquared: 100,
        MaxSegmentLengthMm: 5);
    private static readonly AxisDynamicLimits Generous = new(1000, 1000, 1000, 10000, 1000, 10000);
    private static readonly PaperPoint[] Horizontal = [new(new(-200), new(0)), new(new(200), new(0))];
    private static XReciprocationSettings Settings(bool adjust, bool local, bool enabled = true) =>
        new(enabled, new(50), new(100), 3) { PrioritizeDrawingSpeed = adjust, LocalDynamicSlowdown = local };
    private static TrajectoryPlanner Planner() => new(new LinearModel());
    private static MotionCommand[] Drawing(PlanSnapshot plan) => plan.Blocks.SelectMany(b => b.Commands)
        .Where(c => c.Laser == LaserGate.On).ToArray();

    [Fact]
    public void Both_off_ignore_dynamic_limits_for_motion_commands()
    {
        var planner = Planner();
        var original = planner.Plan(Horizontal, Setup, Recipe, Settings(false, false), Generous);
        var constrained = planner.Plan(Horizontal, Setup, Recipe, Settings(false, false), new(.001, .001, .001, .001, .001, .001));
        Assert.Equal(Drawing(original), Drawing(constrained));
        Assert.Equal(3, constrained.XReciprocation!.RoundTrips);
        Assert.Equal(50, constrained.XReciprocation.MinX);
        Assert.Equal(100, constrained.XReciprocation.MaxX);
    }

    [Fact]
    public void Local_only_also_applies_when_x_reciprocation_is_disabled()
    {
        var plan = Planner().Plan(Horizontal, Setup, Recipe, Settings(false, true, false),
            Generous with { ASpeedDegreesPerSecond = 5 });
        Assert.All(Drawing(plan), c =>
        {
            Assert.Equal(75, c.Target.X.Value);
            Assert.InRange(c.SpeedProfile!.CruiseSpeed, .001, 5.000001);
        });
    }

    [Fact]
    public void Disabled_x_keeps_dormant_invalid_automatic_settings_ignored_with_local_option()
    {
        var settings = Settings(false, true, false) with
        {
            MinX = new(double.NaN), MaxX = new(double.NaN), RoundTrips = -1,
            CountMode = XRoundTripCountMode.Auto, AutoStrategy = null
        };
        var plan = Planner().Plan(Horizontal, Setup, Recipe, settings, Generous with { ASpeedDegreesPerSecond = 5 });
        Assert.All(Drawing(plan), c => Assert.Equal(75, c.Target.X.Value));
    }

    [Fact]
    public void Local_only_preserves_remote_unconstrained_contour_speed()
    {
        PaperPoint[] vertical = [new(new(300), new(-200)), new(new(300), new(200))];
        var plan = Planner().PlanContours([Horizontal, vertical], Setup, Recipe, Settings(false, true, false),
            Generous with { ASpeedDegreesPerSecond = 5 });
        var commands = Drawing(plan);
        Assert.All(commands.Where(c => c.Target.A.Value < 250), c => Assert.InRange(c.SpeedProfile!.CruiseSpeed, .001, 5.000001));
        Assert.All(commands.Where(c => c.Target.A.Value > 250), c => Assert.Equal(100, c.SpeedProfile!.CruiseSpeed, 6));
    }

    [Fact]
    public void Adjustment_only_fails_if_fixed_x_still_exceeds_axis_speed()
    {
        var failure = Assert.Throws<PlanningException>(() => Planner().Plan(Horizontal, Setup, Recipe,
            Settings(true, false), Generous with { ASpeedDegreesPerSecond = 5 }));
        Assert.Equal(PlanningFailureCategory.DynamicInfeasible, failure.Category);
    }

    [Fact]
    public void Both_options_exhaust_x_adjustment_before_local_slowdown()
    {
        var plan = Planner().Plan(Horizontal, Setup, Recipe, Settings(true, true),
            Generous with { ASpeedDegreesPerSecond = 5 });
        Assert.Equal(0, plan.XReciprocation!.RoundTrips);
        Assert.Equal(75, plan.XReciprocation.MinX);
        Assert.Equal(75, plan.XReciprocation.MaxX);
        Assert.All(Drawing(plan), c => Assert.InRange(c.SpeedProfile!.CruiseSpeed, .001, 5.000001));
    }

    [Fact]
    public void Both_options_do_not_apply_local_acceleration_when_initial_candidate_is_feasible()
    {
        var plan = Planner().Plan(Horizontal, Setup, Recipe, Settings(true, true), Generous);
        Assert.Equal(3, plan.XReciprocation!.RoundTrips);
        Assert.All(Drawing(plan), c => Assert.Null(c.SpeedProfile!.Acceleration));
    }

    [Fact]
    public void Local_corner_limit_is_not_missed_when_execution_segments_span_the_curvature_window()
    {
        PaperPoint[] corner = [new(new(-160), new(0)), new(new(0), new(0)), new(new(0), new(160))];
        var limits = Generous with { AAccelDegreesPerSecondSquared = 40, BAccelDegreesPerSecondSquared = 40 };
        var coarse = Planner().Plan(corner, Setup, Recipe with { MaxSegmentLengthMm = 10 }, Settings(false, true, false), limits);
        var fine = Planner().Plan(corner, Setup, Recipe with { MaxSegmentLengthMm = 1 }, Settings(false, true, false), limits);
        var coarseMinimum = Drawing(coarse).Min(c => c.SpeedProfile!.CruiseSpeed);
        var fineMinimum = Drawing(fine).Min(c => c.SpeedProfile!.CruiseSpeed);
        Assert.InRange(coarseMinimum, .001, 50);
        Assert.InRange(coarseMinimum / fineMinimum, .5, 2);
    }

    [Fact]
    public void Local_only_keeps_automatic_initial_count_despite_extra_drawing_time()
    {
        var planner = Planner();
        var limits = Generous with { ASpeedDegreesPerSecond = 5 };
        var strategy = new XRoundTripAutoStrategy(TargetPeriodSeconds: 1, MaxRoundTrips: 10);
        var settings = Settings(false, true) with { CountMode = XRoundTripCountMode.Auto, AutoStrategy = strategy };
        var baseline = planner.Plan(Horizontal, Setup, Recipe, Settings(false, false, false), limits);
        var initial = (int)Math.Clamp(Math.Floor(baseline.EffectiveDrawingSeconds / strategy.TargetPeriodSeconds + .5),
            strategy.MinRoundTrips, strategy.MaxRoundTrips);
        Assert.True(initial > 1);
        var plan = planner.Plan(Horizontal, Setup, Recipe, settings, limits);
        Assert.Equal(initial, plan.XReciprocation!.RoundTrips);
        Assert.Equal(50, plan.XReciprocation.MinX);
        Assert.Equal(100, plan.XReciprocation.MaxX);
    }

    private sealed class LinearModel : IPaperSetupKinematicsModel, IXSpecifiedKinematicsModel
    {
        public string ModelVersion => "linear-options-test";
        public KinematicsResult<AxisPoint> Inverse(PaperPoint point, AxisPoint? previous) =>
            KinematicsResult<AxisPoint>.Success(new(new(0), new(point.U.Value), new(point.V.Value)));
        public KinematicsResult<AxisPoint> Inverse(PaperPoint point, PaperSetup setup, AxisPoint? previous) =>
            InverseAtX(point, setup, setup.CenterX.Value, previous);
        public KinematicsResult<AxisPoint> InverseAtX(PaperPoint point, PaperSetup setup, double xMillimeters, AxisPoint? previous) =>
            KinematicsResult<AxisPoint>.Success(new(new(xMillimeters), new(point.U.Value), new(point.V.Value)));
        public KinematicsResult<PaperPoint> Forward(AxisPoint axes) =>
            KinematicsResult<PaperPoint>.Success(new(new(axes.A.Value), new(axes.B.Value)));
        public KinematicsResult<PaperPoint> Forward(AxisPoint axes, PaperSetup setup) => Forward(axes);
    }
}
