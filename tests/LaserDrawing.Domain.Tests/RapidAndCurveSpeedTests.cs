using LaserDrawing.Domain;

namespace LaserDrawing.Domain.Tests;

public class RapidAndCurveSpeedTests
{
    private static readonly PaperSetup Setup = new(new(1000), new(0), new(210), new(297), new(75), new(0), "rapid-curve");
    private static TrajectoryPlanner Planner() => new(new CalibratedKinematicsModel(
        new("rapid-curve", SchemaVersion: 2, LaserOffsetZ: 55),
        new SoftLimits(new(-100), new(200), new(-60), new(60), new(-40), new(40))));
    private static readonly PaperPoint[] Circle = Enumerable.Range(0, 65).Select(i => new PaperPoint(
        new(75 + 6 * Math.Cos(i * Math.PI / 32)), new(30 + 6 * Math.Sin(i * Math.PI / 32)))
    { IsCurveSample = i > 0 && i < 64, IncomingCurveRadiusMm = i > 0 ? 6 : null }).ToArray();
    private static readonly PaperPoint[] Line = [new(new(40), new(-30)), new(new(110), new(-30))];

    [Fact]
    public void Initial_positioning_and_return_use_standby_speed_and_drawing_uses_line_speed()
    {
        var planner = Planner();
        var recipe = new Recipe("rapid-curve", 100, .2, CornerAccelerationMmPerSecondSquared: 3000, MaxSegmentLengthMm: 2)
        { RapidSpeedMmPerSecond = 300, StandbySpeedMmPerSecond = 150 };
        var plan = planner.Plan(Line, Setup, recipe);
        var commands = plan.Blocks.SelectMany(block => block.Commands).ToArray();

        // 开场直达首点按 X 平移与纸面 1:1 的映射：向量速度就是待机动作速度本身。
        Assert.Equal(LaserGate.Off, commands[0].Laser);
        Assert.Equal(150, commands[0].SpeedProfile!.CruiseSpeed, 6);

        Assert.Equal(LaserGate.On, commands[1].Laser);
        // 收尾回待机腿换算回纸面是待机动作速度。
        Assert.Equal(150, PaperCruise(commands[^1], commands[^2].Target, commands[^1].Target, Line[^1],
            new PaperPoint(Setup.CenterX, Setup.VerticalOffsetZ)), 6);

        // 绘制段保持画直线速度，不随空走/待机速度变化。
        var contour = Assert.Single(plan.ExecutionContours);
        var index = 0;
        for (var i = 1; i < commands.Length; i++)
        {
            if (commands[i].Laser != LaserGate.On) continue;
            var paperSpeed = commands[i].SpeedProfile!.CruiseSpeed * PaperLength(contour[index], contour[++index]) /
                AxisLength(commands[i - 1].Target, commands[i].Target);
            Assert.Equal(100, paperSpeed, 6);
        }
        Assert.Equal(contour.Count - 1, index);
    }

    [Fact]
    public void Missing_standby_speed_falls_back_to_the_rapid_speed()
    {
        var planner = Planner();
        var recipe = new Recipe("rapid-curve", 100, .2, CornerAccelerationMmPerSecondSquared: 3000, MaxSegmentLengthMm: 2)
        { RapidSpeedMmPerSecond = 300 };
        var plan = planner.Plan(Line, Setup, recipe);
        var commands = plan.Blocks.SelectMany(block => block.Commands).ToArray();

        // 待机动作速度未设置（旧配方/未单独调过）时，待机腿沿用空走速度。
        Assert.Equal(300, commands[0].SpeedProfile!.CruiseSpeed, 6);
        Assert.Equal(300, PaperCruise(commands[^1], commands[^2].Target, commands[^1].Target, Line[^1],
            new PaperPoint(Setup.CenterX, Setup.VerticalOffsetZ)), 6);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Known_curves_cruise_at_the_curve_speed_while_lines_keep_the_line_speed(bool preserveCorners)
    {
        var planner = Planner();
        var recipe = new Recipe("rapid-curve", 200, .2, CornerAccelerationMmPerSecondSquared: 3000, MaxSegmentLengthMm: 2)
        { PreserveCorners = preserveCorners, CurveSpeedMmPerSecond = 40 };
        var plan = planner.Plan(Circle, Setup, recipe);
        var commands = plan.Blocks.SelectMany(block => block.Commands).ToArray();
        var contour = Assert.Single(plan.ExecutionContours);
        var index = 0;
        for (var i = 1; i < commands.Length; i++)
        {
            if (commands[i].Laser != LaserGate.On) continue;
            var paperSpeed = commands[i].SpeedProfile!.CruiseSpeed * PaperLength(contour[index], contour[++index]) /
                AxisLength(commands[i - 1].Target, commands[i].Target);
            Assert.Equal(40, paperSpeed, 5);
        }
        Assert.Equal(contour.Count - 1, index);

        var straight = planner.Plan(Line, Setup, recipe);
        var straightCommands = straight.Blocks.SelectMany(block => block.Commands).ToArray();
        var straightContour = Assert.Single(straight.ExecutionContours);
        var straightIndex = 0;
        for (var i = 1; i < straightCommands.Length; i++)
        {
            if (straightCommands[i].Laser != LaserGate.On) continue;
            var paperSpeed = straightCommands[i].SpeedProfile!.CruiseSpeed *
                PaperLength(straightContour[straightIndex], straightContour[++straightIndex]) /
                AxisLength(straightCommands[i - 1].Target, straightCommands[i].Target);
            Assert.Equal(200, paperSpeed, 5);
        }
        Assert.Equal(straightContour.Count - 1, straightIndex);
    }

    [Fact]
    public void Centripetal_limit_still_wins_when_it_is_below_the_curve_speed()
    {
        var planner = Planner();
        var recipe = new Recipe("rapid-curve", 200, .2, CornerAccelerationMmPerSecondSquared: 3000, MaxSegmentLengthMm: 2)
        { PreserveCorners = true, CurveSpeedMmPerSecond = 40, CurveCentripetalAccelerationMmPerSecondSquared = 0.1 };
        var plan = planner.Plan(Circle, Setup, recipe);
        var commands = plan.Blocks.SelectMany(block => block.Commands).ToArray();
        var contour = Assert.Single(plan.ExecutionContours);
        var index = 0;
        for (var i = 1; i < commands.Length; i++)
        {
            if (commands[i].Laser != LaserGate.On) continue;
            var paperSpeed = commands[i].SpeedProfile!.CruiseSpeed * PaperLength(contour[index], contour[++index]) /
                AxisLength(commands[i - 1].Target, commands[i].Target);
            Assert.InRange(paperSpeed, 0, Math.Sqrt(0.1 * 6) + 1e-6);
        }
        Assert.Equal(contour.Count - 1, index);
    }

    [Fact]
    public void Local_dynamic_slowdown_preserves_travel_speed_and_limits_curve_segments_individually()
    {
        var planner = Planner();
        var recipe = new Recipe("rapid-curve", 200, .2, CornerAccelerationMmPerSecondSquared: 3000, MaxSegmentLengthMm: 2)
        { PreserveCorners = true, CurveSpeedMmPerSecond = 40, RapidSpeedMmPerSecond = 300, StandbySpeedMmPerSecond = 150,
            CurveCentripetalAccelerationMmPerSecondSquared = 1e4 };
        var settings = new XReciprocationSettings(true, new(50), new(100), 3)
            { PrioritizeDrawingSpeed = true, LocalDynamicSlowdown = true };
        // 很紧的 A 轴速度上限迫使速度优先在零行程候选之后进入降速搜索。
        var limits = new AxisDynamicLimits(1e6, 1e8, 1, 1e8, 1e6, 1e8);
        var plan = planner.Plan(Circle, Setup, recipe, settings, limits);
        Assert.Equal(1, plan.DrawingSpeedPriority!.SpeedScale);
        Assert.NotNull(plan.LocalDynamicSlowdown);

        var commands = plan.Blocks.SelectMany(block => block.Commands).ToArray();
        Assert.Equal(150, commands[0].SpeedProfile!.CruiseSpeed, 5);
        var contour = Assert.Single(plan.ExecutionContours);
        var index = 0;
        var paperSpeeds = new List<double>();
        for (var i = 1; i < commands.Length; i++)
        {
            if (commands[i].Laser != LaserGate.On) continue;
            var paperSpeed = commands[i].SpeedProfile!.CruiseSpeed * PaperLength(contour[index], contour[++index]) /
                AxisLength(commands[i - 1].Target, commands[i].Target);
            Assert.InRange(paperSpeed, .00001, 40.00001);
            paperSpeeds.Add(paperSpeed);
            var axisLength = AxisLength(commands[i - 1].Target, commands[i].Target);
            var aSpeed = commands[i].SpeedProfile!.CruiseSpeed * Math.Abs(commands[i].Target.A.Value - commands[i - 1].Target.A.Value) / axisLength;
            Assert.InRange(aSpeed, 0, 1.000001);
        }
        Assert.Equal(contour.Count - 1, index);
        Assert.Contains(paperSpeeds, speed => speed < 39);
        Assert.True(paperSpeeds.Max() > paperSpeeds.Min() * 1.1);
    }

    [Fact]
    public void Invalid_curve_rapid_and_standby_speeds_are_rejected()
    {
        Assert.NotEmpty((new Recipe("x", 100, .2) { CurveSpeedMmPerSecond = 0 }).Validate());
        Assert.NotEmpty((new Recipe("x", 100, .2) { CurveSpeedMmPerSecond = double.NaN }).Validate());
        Assert.NotEmpty((new Recipe("x", 100, .2) { RapidSpeedMmPerSecond = -1 }).Validate());
        Assert.NotEmpty((new Recipe("x", 100, .2) { RapidSpeedMmPerSecond = double.PositiveInfinity }).Validate());
        Assert.NotEmpty((new Recipe("x", 100, .2) { StandbySpeedMmPerSecond = 0 }).Validate());
        Assert.NotEmpty((new Recipe("x", 100, .2) { StandbySpeedMmPerSecond = double.NaN }).Validate());
        Assert.Empty((new Recipe("x", 100, .2) { CurveSpeedMmPerSecond = 40, RapidSpeedMmPerSecond = 300, StandbySpeedMmPerSecond = 150 }).Validate());
        // null 沿用下级速度，仍然有效。
        Assert.Empty(new Recipe("x", 100, .2).Validate());
    }

    [Theory]
    [InlineData(false, false, 5)]
    [InlineData(true, false, 5)]
    [InlineData(false, true, 5)]
    [InlineData(true, true, 5)]
    [InlineData(false, false, 100)]
    [InlineData(true, true, 100)]
    [InlineData(false, false, 0)]
    [InlineData(true, true, 0)]
    public void Contour_approach_uses_paper_distance_and_the_next_drawing_speed(bool reciprocate, bool curve, double distance)
    {
        var model = new CalibratedKinematicsModel(new("rapid-curve", SchemaVersion: 2, LaserOffsetZ: 55),
            new SoftLimits(new(-100), new(200), new(-60), new(60), new(-40), new(40)));
        var planner = new TrajectoryPlanner(model);
        var next = curve ? Circle : new PaperPoint[] { new(new(81), new(30)), new(new(110), new(30)) };
        var recipe = new Recipe("approach", 100, .2, MaxSegmentLengthMm: 2, LaserOnDelayMs: 7, LaserOffDelayMs: 11)
        {
            RapidSpeedMmPerSecond = 300, StandbySpeedMmPerSecond = 150, CurveSpeedMmPerSecond = 40,
            RapidApproachDistanceMm = distance, PreserveCorners = true,
            CurveCentripetalAccelerationMmPerSecondSquared = 100
        };
        var plan = planner.PlanContours([Line, next], Setup, recipe,
            reciprocate ? new(true, new(50), new(100), 1) : null, null);
        var commands = plan.Blocks.SelectMany(block => block.Commands).ToArray();
        var firstStart = model.Forward(commands[0].Target, Setup).Value!;
        Assert.Equal(Line[0].U.Value, firstStart.U.Value, 4);
        Assert.Equal(Line[0].V.Value, firstStart.V.Value, 4);
        Assert.Equal(150, commands[0].SpeedProfile!.CruiseSpeed);
        Assert.Equal(LaserGate.On, commands[1].Laser);
        var boundary = Array.FindIndex(commands, command => command.IsContourBoundary);
        var approach = commands.Skip(boundary + 1).TakeWhile(command => command.Laser == LaserGate.Off).ToArray();
        var split = distance is > 0 and < 60;
        Assert.Equal(split ? 2 : 1, approach.Length);
        var previousAxes = commands[boundary].Target;
        var previousPaper = Line[^1];
        for (var i = 0; i < approach.Length; i++)
        {
            var paper = model.Forward(approach[i].Target, Setup).Value!;
            var expectedSpeed = distance == 0 || split && i == 0 ? 300 : curve ? Math.Sqrt(600) : 100;
            Assert.Equal(expectedSpeed, PaperCruise(approach[i], previousAxes, approach[i].Target, previousPaper, paper), 3);
            Assert.Equal(0, approach[i].SpeedProfile!.StartSpeed);
            Assert.Equal(0, approach[i].SpeedProfile!.EndSpeed);
            Assert.Equal(0, approach[i].GateDelayMs);
            if (split && i == 0) Assert.Equal(distance, PaperLength(paper, next[0]), 4);
            previousAxes = approach[i].Target;
            previousPaper = paper;
        }
        Assert.Equal(next[0].U.Value, previousPaper.U.Value, 4);
        Assert.Equal(next[0].V.Value, previousPaper.V.Value, 4);
        Assert.All(plan.Blocks, block => Assert.True(block.IsValid(recipe.EffectiveBufferCapacity)));
        Assert.Equal(11, commands[boundary].GateDelayMs);
        Assert.Equal(7, commands[boundary + approach.Length + 1].GateDelayMs);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Invalid_approach_distances_are_rejected(double distance) =>
        Assert.NotEmpty((new Recipe("bad", 100, .2) { RapidApproachDistanceMm = distance }).Validate());

    [Theory]
    [InlineData(5, 300)]
    [InlineData(6, 300)]
    [InlineData(5, 50)]
    public void Short_travel_including_exact_threshold_stays_slow_and_small_buffers_remain_valid(double distance, double rapid)
    {
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(new(new(-500), new(500), new(-90), new(90), new(-60), new(60))));
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours =
            [[new(new(0), new(0)), new(new(10), new(0))], [new(new(15), new(0)), new(new(20), new(0))]];
        var setup = Setup with { CenterX = new(0) };
        var recipe = new Recipe("short", 100, .2, EffectiveBufferCapacity: 16, MaxSegmentLengthMm: 100)
            { RapidSpeedMmPerSecond = rapid, RapidApproachDistanceMm = distance, LaserOnDelayMs = 1, LaserOffDelayMs = 1 };
        var plan = planner.PlanContours(contours, setup, recipe);
        Assert.All(plan.Blocks, block => Assert.True(block.IsValid(16)));
        var travel = Assert.Single(plan.Blocks.SelectMany(block => block.Commands),
            command => command.Laser == LaserGate.Off && command.SpeedProfile is not null && command.Target.X.Value == 2.25);
        Assert.Equal(Math.Min(100, rapid) * .15, travel.SpeedProfile!.CruiseSpeed, 6);
    }

    [Fact]
    public void Long_approach_can_split_across_small_buffers_without_changing_drawing_geometry()
    {
        var recipe = new Recipe("small", 100, .2, EffectiveBufferCapacity: 16, MaxSegmentLengthMm: 2,
            LaserOnDelayMs: 1, LaserOffDelayMs: 1) { RapidSpeedMmPerSecond = 300 };
        var enabled = Planner().PlanContours([Line, Circle], Setup, recipe);
        var disabled = Planner().PlanContours([Line, Circle], Setup, recipe with { RapidApproachDistanceMm = 0 });
        Assert.All(enabled.Blocks, block => Assert.True(block.IsValid(16)));
        Assert.NotEqual(enabled.Hash, disabled.Hash);
        Assert.Equal(disabled.ExecutionContours.SelectMany(c => c), enabled.ExecutionContours.SelectMany(c => c));
        Assert.Equal(disabled.EffectiveDrawingSeconds, enabled.EffectiveDrawingSeconds);
        Assert.Equal(disabled.Blocks.SelectMany(b => b.Commands).Where(c => c.Laser == LaserGate.On).Select(c => c.Target),
            enabled.Blocks.SelectMany(b => b.Commands).Where(c => c.Laser == LaserGate.On).Select(c => c.Target));
    }

    private static double PaperCruise(MotionCommand command, AxisPoint from, AxisPoint to, PaperPoint paperFrom, PaperPoint paperTo)
    {
        var scale = Math.Min(AxisLength(from, to) / PaperLength(paperFrom, paperTo), 1.0);
        return command.SpeedProfile!.CruiseSpeed / scale;
    }

    private static double AxisLength(AxisPoint from, AxisPoint to) => Math.Sqrt(
        Math.Pow(to.X.Value - from.X.Value, 2) + Math.Pow(to.A.Value - from.A.Value, 2) + Math.Pow(to.B.Value - from.B.Value, 2));

    private static double PaperLength(PaperPoint from, PaperPoint to) => Math.Sqrt(
        Math.Pow(to.U.Value - from.U.Value, 2) + Math.Pow(to.V.Value - from.V.Value, 2));
}
