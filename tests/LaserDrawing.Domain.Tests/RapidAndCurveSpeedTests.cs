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
    public void Standby_legs_move_at_the_standby_speed_positioning_at_the_rapid_speed_and_drawing_at_the_line_speed()
    {
        var planner = Planner();
        var recipe = new Recipe("rapid-curve", 100, .2, CornerAccelerationMmPerSecondSquared: 3000, MaxSegmentLengthMm: 2)
        { RapidSpeedMmPerSecond = 300, StandbySpeedMmPerSecond = 150 };
        var plan = planner.Plan(Line, Setup, recipe);
        var commands = plan.Blocks.SelectMany(block => block.Commands).ToArray();

        // 开场去待机腿按 X 平移与纸面 1:1 的映射：向量速度就是待机动作速度本身。
        Assert.Equal(LaserGate.Off, commands[0].Laser);
        Assert.Equal(150, commands[0].SpeedProfile!.CruiseSpeed, 6);

        // 轮廓定位腿按纸面几何比例映射，换算回纸面仍是空走速度（只管轮廓间定位）。
        var positioning = commands.Select((command, index) => (command, index)).Skip(1)
            .First(entry => entry.command.Laser == LaserGate.Off && entry.command.SpeedProfile is not null);
        Assert.Equal(300, PaperCruise(positioning.command, commands[positioning.index - 1].Target, positioning.command.Target,
            new PaperPoint(Setup.CenterX, Setup.VerticalOffsetZ), Line[0]), 6);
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
    public void Drawing_speed_priority_scales_curve_rapid_and_standby_speeds_together()
    {
        var planner = Planner();
        var recipe = new Recipe("rapid-curve", 200, .2, CornerAccelerationMmPerSecondSquared: 3000, MaxSegmentLengthMm: 2)
        { PreserveCorners = true, CurveSpeedMmPerSecond = 40, RapidSpeedMmPerSecond = 300, StandbySpeedMmPerSecond = 150,
            CurveCentripetalAccelerationMmPerSecondSquared = 1e4 };
        var settings = new XReciprocationSettings(true, new(50), new(100), 3) { PrioritizeDrawingSpeed = true };
        // 很紧的 A 轴速度上限迫使速度优先在零行程候选之后进入降速搜索。
        var limits = new AxisDynamicLimits(1e6, 1e8, 1, 1e8, 1e6, 1e8);
        var plan = planner.Plan(Circle, Setup, recipe, settings, limits);
        var scale = plan.DrawingSpeedPriority!.SpeedScale;
        Assert.InRange(scale, 0.01, 0.999);

        var commands = plan.Blocks.SelectMany(block => block.Commands).ToArray();
        Assert.Equal(150 * scale, commands[0].SpeedProfile!.CruiseSpeed, 5);
        var contour = Assert.Single(plan.ExecutionContours);
        var index = 0;
        for (var i = 1; i < commands.Length; i++)
        {
            if (commands[i].Laser != LaserGate.On) continue;
            var paperSpeed = commands[i].SpeedProfile!.CruiseSpeed * PaperLength(contour[index], contour[++index]) /
                AxisLength(commands[i - 1].Target, commands[i].Target);
            Assert.Equal(40 * scale, paperSpeed, 4);
        }
        Assert.Equal(contour.Count - 1, index);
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
