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
        { RapidSpeedMmPerSecond = 300, StandbySpeedMmPerSecond = 150, RapidApproachDistanceMm = 0 };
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
        { RapidSpeedMmPerSecond = 300, RapidApproachDistanceMm = 0 };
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
        { PreserveCorners = preserveCorners, CurveSpeedMmPerSecond = 40, RapidApproachDistanceMm = 0 };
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
        { PreserveCorners = true, CurveSpeedMmPerSecond = 40, CurveCentripetalAccelerationMmPerSecondSquared = 0.1, RapidApproachDistanceMm = 0 };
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
            CurveCentripetalAccelerationMmPerSecondSquared = 1e4, RapidApproachDistanceMm = 0 };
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

    /// <summary>
    /// 直线与圆两种后续几何的关光引入：过渡点在反向延长线上、按纸面弧长取距，全程关光，
    /// 到达绘制起点时速度非零且与首段亮光连续；定位到 Q 的腿仍用空走速度。
    /// </summary>
    [Theory]
    [InlineData(false, false, 5)]
    [InlineData(true, false, 5)]
    [InlineData(false, true, 5)]
    [InlineData(true, true, 5)]
    [InlineData(false, false, 100)]
    public void Lead_in_approaches_the_start_along_the_source_geometry(bool reciprocate, bool curve, double distance)
    {
        var model = new CalibratedKinematicsModel(new("rapid-curve", SchemaVersion: 2, LaserOffsetZ: 55),
            new SoftLimits(new(-100), new(200), new(-60), new(60), new(-40), new(40)));
        var planner = new TrajectoryPlanner(model);
        var next = curve ? CircleWithSource() : new PaperPoint[] { new(new(81), new(30)), new(new(110), new(30)) };
        // 长引入需要更大的线段长度，否则引入段本身的指令数会超过控制器缓冲块容量（那是独立的预检失败）。
        var recipe = new Recipe("approach", 100, .2, MaxSegmentLengthMm: distance > 50 ? 20 : 2, LaserOffDelayMs: 11)
        {
            RapidSpeedMmPerSecond = 300, StandbySpeedMmPerSecond = 150, CurveSpeedMmPerSecond = 40,
            RapidApproachDistanceMm = distance, PreserveCorners = true,
            CurveCentripetalAccelerationMmPerSecondSquared = 100
        };
        var plan = planner.PlanContours([Line, next], Setup, recipe,
            reciprocate ? new(true, new(50), new(100), 1) : null, null);
        var commands = plan.Blocks.SelectMany(block => block.Commands).ToArray();
        var boundary = Array.FindIndex(commands, command => command.IsContourBoundary);

        // 轮廓间定位到 Q：仍是空走速度的关光腿，且不是引入段。
        var transition = commands[boundary + 1];
        Assert.Equal(LaserGate.Off, transition.Laser);
        Assert.False(transition.IsLeadIn);
        Assert.Equal(300, PaperCruise(transition, commands[boundary].Target, transition.Target, Line[^1],
            model.Forward(transition.Target, Setup).Value!), 3);
        var transitionPaper = model.Forward(transition.Target, Setup).Value!;

        // Q 到 P0 是引入段：全部关光，点数按容差细分，纸面弧长等于配置的过渡距离。
        var leadIn = commands.Skip(boundary + 2).TakeWhile(command => command.IsLeadIn).ToArray();
        Assert.NotEmpty(leadIn);
        Assert.All(leadIn, command => Assert.Equal(LaserGate.Off, command.Laser));
        Assert.Equal(2, plan.LeadIn!.StrokeCount);
        Assert.Equal(distance, plan.LeadIn.DistanceMm, 6);
        Assert.True(plan.LeadIn.Seconds > 0);
        var arcLength = 0.0;
        var previousPaper = transitionPaper;
        foreach (var command in leadIn)
        {
            var paper = model.Forward(command.Target, Setup).Value!;
            arcLength += PaperLength(previousPaper, paper);
            previousPaper = paper;
        }
        Assert.Equal(next[0].U.Value, previousPaper.U.Value, 4);
        Assert.Equal(next[0].V.Value, previousPaper.V.Value, 4);
        // 直线引入是精确的单段直线距离；圆弧引入的折线弧长略小于真实弧长，按离散容差核对。
        if (curve) Assert.InRange(arcLength, distance * .98, distance + 1e-6);
        else Assert.Equal(distance, arcLength, 4);

        // 引入段沿首段真实几何：圆弧引入的中间点仍在同一个圆上。
        if (curve)
        {
            foreach (var command in leadIn)
            {
                var paper = model.Forward(command.Target, Setup).Value!;
                var radius = Math.Sqrt(Math.Pow(paper.U.Value - 75, 2) + Math.Pow(paper.V.Value - 30, 2));
                Assert.Equal(6, radius, 4);
            }
        }

        // 经过 P0 时连续开光：最后一段关光运动与首段亮光在纸面上速度相同且非零。
        // 两段的轴/纸面映射比例不同，因此按各自比例换算后比较，不要求轴向量速度数值相等。
        var firstBright = commands[boundary + 2 + leadIn.Length];
        Assert.Equal(LaserGate.On, firstBright.Laser);
        Assert.True(firstBright.SpeedProfile!.StartSpeed > 0);
        var lastLeadInStart = leadIn.Length > 1 ? leadIn[^2].Target : commands[boundary + 1].Target;
        var lastLeadInPaper = model.Forward(lastLeadInStart, Setup).Value!;
        var leadInScale = AxisLength(lastLeadInStart, leadIn[^1].Target) / PaperLength(lastLeadInPaper, next[0]);
        var brightPaper = model.Forward(firstBright.Target, Setup).Value!;
        var brightScale = AxisLength(leadIn[^1].Target, firstBright.Target) / PaperLength(next[0], brightPaper);
        Assert.Equal(firstBright.SpeedProfile!.StartSpeed / brightScale,
            leadIn[^1].SpeedProfile!.EndSpeed / leadInScale, 6);
        Assert.Equal(0, firstBright.GateDelayMs);
        Assert.Equal(11, commands[boundary].GateDelayMs);
        Assert.All(plan.Blocks, block => Assert.True(block.IsValid(recipe.EffectiveBufferCapacity)));
    }

    /// <summary>
    /// 引入段的末段与起点开光、首段绘制必须留在同一个缓冲块内：超长引入段自身可以提前拆块，
    /// 但 P0 单元内不得插入安全收尾或重新定位命令；容量小到连该单元都放不下时明确预检失败。
    /// </summary>
    [Fact]
    public void Lead_in_unit_stays_intact_and_only_fails_when_the_block_cannot_hold_it()
    {
        var model = new CalibratedKinematicsModel(new("rapid-curve", SchemaVersion: 2, LaserOffsetZ: 55),
            new SoftLimits(new(-100), new(200), new(-60), new(60), new(-40), new(40)));
        var planner = new TrajectoryPlanner(model);
        var recipe = new Recipe("approach", 100, .2, EffectiveBufferCapacity: 64, MaxSegmentLengthMm: 1)
        {
            RapidSpeedMmPerSecond = 300, CurveSpeedMmPerSecond = 40, RapidApproachDistanceMm = 40,
            PreserveCorners = true, CurveCentripetalAccelerationMmPerSecondSquared = 100
        };
        var plan = planner.PlanContours([CircleWithSource()], Setup, recipe);
        Assert.All(plan.Blocks, block => Assert.True(block.IsValid(64)));
        Assert.True(plan.Blocks.Count > 2);
        var block = plan.Blocks.First(candidate => candidate.Commands.Any(command => command.Laser == LaserGate.On));
        var firstBright = block.Commands.Select((command, index) => (command, index))
            .First(item => item.command.Laser == LaserGate.On).index;
        Assert.True(firstBright > 0);
        Assert.True(block.Commands[firstBright - 1].IsLeadIn);

        // 容量小到连「末段引入 + 开光事件 + 首段绘制」都放不下时，预检失败而不是拆开这个单元。
        PaperPoint[] line = [new(new(40), new(-30)), new(new(110), new(-30))];
        var tiny = Assert.Throws<PlanningException>(() => planner.PlanContours([line, CircleWithSource()], Setup,
            recipe with { EffectiveBufferCapacity = 8 }));
        Assert.Contains("缓冲容量", tiny.Message);
        Assert.Equal(PlanningFailureCategory.InvalidInput, tiny.Category);
    }

    private static readonly CalibratedKinematicsModel DefaultModel = new(
        new("rapid-curve", SchemaVersion: 2, LaserOffsetZ: 55),
        new SoftLimits(new(-100), new(200), new(-60), new(60), new(-40), new(40)));

    private static PaperPoint Forward(AxisPoint axes) => DefaultModel.Forward(axes, Setup).Value!;

    /// <summary>同一个圆，但采样点携带真实的圆来源（导入层就是这样附加几何的）。</summary>
    private static PaperPoint[] CircleWithSource()
    {
        var curve = new ArcCurve(new(75, 30), 6);
        return Enumerable.Range(0, 65).Select(i => new PaperPoint(
            new(75 + 6 * Math.Cos(i * Math.PI / 32)), new(30 + 6 * Math.Sin(i * Math.PI / 32)))
        {
            IsCurveSample = i > 0 && i < 64,
            IncomingCurveRadiusMm = i > 0 ? 6 : null,
            OutgoingSourceCurve = i < 64 ? curve : null,
            IncomingSourceCurve = i > 0 ? curve : null
        }).ToArray();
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
