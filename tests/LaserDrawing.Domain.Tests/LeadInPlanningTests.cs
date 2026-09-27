using LaserDrawing.Domain;

namespace LaserDrawing.Domain.Tests;

/// <summary>
/// 关光引入的规划层验收（方案第 7 节）：过渡点位置、起点连续开光、X 往返相位延续、
/// 与引入无关的门控等待、以及失败信息可定位到笔划。
/// </summary>
public sealed class LeadInPlanningTests
{
    private static readonly PaperSetup Setup = new(new(1000), new(0), new(210), new(297), new(75), new(0), "lead-in");
    private static readonly SoftLimits Limits = new(new(-100), new(200), new(-60), new(60), new(-40), new(40));

    private static TrajectoryPlanner Planner(SoftLimits? limits = null) => new(
        new CalibratedKinematicsModel(new("lead-in", SchemaVersion: 2, LaserOffsetZ: 55), limits ?? Limits));

    private static readonly CalibratedKinematicsModel Model = new(
        new("lead-in", SchemaVersion: 2, LaserOffsetZ: 55), Limits);

    private static PaperPoint Forward(AxisPoint axes) => Model.Forward(axes, Setup).Value!;

    /// <summary>带真实圆弧来源的圆：与导入层给出的几何描述一致。</summary>
    private static PaperPoint[] Circle(double centerU = 75, double centerV = 30, double radius = 6, int samples = 64)
    {
        var curve = new ArcCurve(new(centerU, centerV), radius);
        return Enumerable.Range(0, samples + 1).Select(index => new PaperPoint(
            new(centerU + radius * Math.Cos(index * 2 * Math.PI / samples)),
            new(centerV + radius * Math.Sin(index * 2 * Math.PI / samples)))
        {
            IsCurveSample = index > 0 && index < samples,
            IncomingCurveRadiusMm = index > 0 ? radius : null,
            OutgoingSourceCurve = index < samples ? curve : null,
            IncomingSourceCurve = index > 0 ? curve : null
        }).ToArray();
    }

    private static Recipe Recipe(double distance, double drawingSpeed = 120, double acceleration = 700) =>
        new("lead-in", drawingSpeed, .2, MaxSegmentLengthMm: 1, CornerAccelerationMmPerSecondSquared: acceleration)
        {
            RapidSpeedMmPerSecond = 300, RapidApproachDistanceMm = distance,
            PreserveCorners = true, CurveCentripetalAccelerationMmPerSecondSquared = acceleration,
            CurveSpeedMmPerSecond = drawingSpeed
        };

    private static MotionCommand[] Commands(PlanSnapshot plan) =>
        plan.Blocks.SelectMany(block => block.Commands).ToArray();

    /// <summary>
    /// 过渡点 Q 的轴目标：从 startIndex 之后第一条引入命令的前一条命令的终点。它可能是轮廓间定位腿的
    /// 目标（E ≠ Q），也可能是上一笔的关光命令（E = Q，零长度定位被省略）。
    /// </summary>
    private static AxisPoint TransitionTarget(MotionCommand[] commands, int startIndex = 0)
    {
        var first = Array.FindIndex(commands, startIndex, command => command.IsLeadIn);
        Assert.True(first > 0);
        return commands[first - 1].Target;
    }

    /// <summary>把某条命令的轴速度按该段自身的轴/纸面映射比例换算回纸面速度（mm/s）。</summary>
    private static double PaperSpeed(MotionCommand command, AxisPoint from, PaperPoint paperFrom, bool start = false)
    {
        var paperTo = Forward(command.Target);
        var scale = AxisLength(from, command.Target) / Distance(paperFrom, paperTo);
        var speed = start ? command.SpeedProfile!.StartSpeed : command.SpeedProfile!.EndSpeed;
        return speed / scale;
    }

    private static double AxisLength(AxisPoint from, AxisPoint to) => Math.Sqrt(
        Math.Pow(to.X.Value - from.X.Value, 2) + Math.Pow(to.A.Value - from.A.Value, 2) +
        Math.Pow(to.B.Value - from.B.Value, 2));

    /// <summary>A02：E 就在 P0 附近甚至与 P0 重合时，Q 与 Q→P0 几何不变，仍执行完整引入。</summary>
    [Fact]
    public void Lead_in_geometry_does_not_depend_on_where_the_previous_stroke_ended()
    {
        // 上一笔终点紧贴下一笔起点，且首段方向为 −x：Q 应在 +x 侧。
        PaperPoint[] previous = [new(new(81.5), new(30)), new(new(84), new(30))];
        PaperPoint[] stroke = [new(new(81), new(30)), new(new(60), new(30))];
        var plan = Planner().PlanContours([previous, stroke], Setup, Recipe(5));
        var commands = Commands(plan);
        var leadIn = commands.Where(command => command.IsLeadIn).ToArray();
        Assert.NotEmpty(leadIn);
        // 引入段全部位于 y=30 且朝 −x 前进：Q 在起点 +x 侧 5 mm 处。
        var boundary = Array.FindIndex(commands, command => command.IsContourBoundary);
        var transition = Forward(TransitionTarget(commands, boundary + 1));
        Assert.Equal(30, transition.V.Value, 4);
        Assert.Equal(86, transition.U.Value, 4);
        var start = Forward(leadIn[^1].Target);
        Assert.Equal(81, start.U.Value, 4);
        Assert.Equal(30, start.V.Value, 4);
    }

    /// <summary>A08/A14：L = 0 完全关闭引入；L &gt; 0 与开光等待冲突时明确拒绝且不修改配置。</summary>
    [Fact]
    public void Laser_on_delay_conflict_is_rejected_without_silently_changing_the_recipe()
    {
        PaperPoint[] stroke = [new(new(40), new(-30)), new(new(110), new(-30))];
        var conflicting = Recipe(5) with { LaserOnDelayMs = 12, LaserOffDelayMs = 8 };
        var error = Assert.Throws<PlanningException>(() => Planner().PlanContours([stroke], Setup, conflicting));
        Assert.Contains("连续引入与起点开光等待冲突", error.Message);
        Assert.Contains("过渡距离设为 0", error.Message);
        Assert.Equal(PlanningFailureCategory.InvalidInput, error.Category);
        Assert.Equal(12, conflicting.LaserOnDelayMs);
        // 把过渡距离设为 0 后按原流程通过，开光等待照常生效。
        var legacy = Planner().PlanContours([stroke], Setup, conflicting with { RapidApproachDistanceMm = 0 });
        Assert.Null(legacy.LeadIn);
        Assert.Equal(12, legacy.LaserTiming.OnDelayMs);
        Assert.Contains(Commands(legacy), command => command.GateDelayMs == 12);
    }

    /// <summary>A11：每个实际笔划都有引入，亮光图形、起点、顺序与去重结果不变。</summary>
    [Fact]
    public void Every_stroke_gets_a_lead_in_and_the_bright_geometry_is_unchanged()
    {
        // 第三个轮廓与第二个完全重复，去重后只剩两个笔划。
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours = [Circle(75, 30, 6), Circle(75, 120, 8), Circle(75, 120, 8)];
        var enabled = Planner().PlanContours(contours, Setup, Recipe(5));
        var disabled = Planner().PlanContours(contours, Setup, Recipe(0));
        Assert.Equal(2, enabled.LeadIn!.StrokeCount);
        Assert.Equal(disabled.ExecutionContours.Count, enabled.ExecutionContours.Count);
        foreach (var (first, second) in enabled.ExecutionContours.Zip(disabled.ExecutionContours))
        {
            Assert.Equal(second.Count, first.Count);
            foreach (var (left, right) in first.Zip(second))
            {
                Assert.Equal(right.U.Value, left.U.Value, 6);
                Assert.Equal(right.V.Value, left.V.Value, 6);
            }
        }
        // 两个笔划的引入都沿各自真实的圆反向延长，Q 都落在对应圆上。
        var leadInStarts = Commands(enabled).Where(command => command.IsLeadIn)
            .Select(command => Forward(command.Target)).ToArray();
        Assert.Contains(leadInStarts, point => Math.Abs(Distance(point, 75, 30) - 6) < 1e-3);
        Assert.Contains(leadInStarts, point => Math.Abs(Distance(point, 75, 120) - 8) < 1e-3);
    }

    /// <summary>
    /// A12：往返开启时引入段反向延续 X 相位，但跨度受限——不跨越换向点、引入段内 X 位移不超过引入段
    /// 纸面弧长，避免在几毫米过渡段里出现大幅来回；P0 的 X 仍与正式绘制严格一致，且引入不计入亮光进度。
    /// </summary>
    [Fact]
    public void Reciprocated_lead_in_continues_the_x_phase_within_a_bounded_window()
    {
        // 三条互不重叠的直线笔划（30 / 50 / 70 mm）：第二、三条的起点落在相位中途，
        // 必须按相位延续但受跨度限制。
        IReadOnlyList<IReadOnlyList<PaperPoint>> strokes =
        [
            [new(new(40), new(-30)), new(new(70), new(-30))],
            [new(new(40), new(-20)), new(new(90), new(-20))],
            [new(new(40), new(10)), new(new(110), new(10))]
        ];
        var settings = new XReciprocationSettings(true, new(50), new(100), 1);
        var plan = Planner().PlanContours(strokes, Setup, Recipe(5), settings, null);
        var commands = Commands(plan);
        Assert.Equal(3, plan.LeadIn!.StrokeCount);
        var boundary = -1;
        for (var stroke = 0; stroke < 3; stroke++)
        {
            var firstLeadIn = Array.FindIndex(commands, boundary + 1, command => command.IsLeadIn);
            Assert.True(firstLeadIn > boundary + 1);
            var leadIn = commands.Skip(firstLeadIn).TakeWhile(command => command.IsLeadIn).ToArray();
            var startProgress = StrokeStartProgress(plan, stroke);
            var totalLength = plan.XReciprocation!.TotalDrawingLengthMm;
            var full = plan.LeadIn.DistanceMm / totalLength;
            // P0 的 X 与正式绘制严格一致；Q 的 X 位于完整相位窗口之内（允许收紧，不允许越界）。
            Assert.Equal(settings.XAt(startProgress), commands[firstLeadIn + leadIn.Length - 1].Target.X.Value, 6);
            var transitionX = commands[firstLeadIn - 1].Target.X.Value;
            var lower = Math.Min(settings.XAt(startProgress - full), settings.XAt(startProgress));
            var upper = Math.Max(settings.XAt(startProgress - full), settings.XAt(startProgress));
            Assert.InRange(transitionX, lower - 1e-6, upper + 1e-6);
            // 引入段内的 X 位移不超过引入段纸面弧长，且不跨越换向点（窗口内单调）。
            var x = commands[firstLeadIn - 1].Target.X.Value;
            var monotone = true;
            var previousDelta = 0;
            foreach (var command in leadIn)
            {
                var delta = Math.Sign(command.Target.X.Value - x);
                if (previousDelta != 0 && delta != 0 && delta != previousDelta) monotone = false;
                if (delta != 0) previousDelta = delta;
                x = command.Target.X.Value;
            }
            Assert.True(monotone, $"第 {stroke + 1} 个笔划的引入段内 X 出现换向（跨越换向点）。");
            Assert.True(Math.Abs(x - transitionX) <= plan.LeadIn.DistanceMm + 1e-6, "引入段内 X 位移超过引入段长度。");
            boundary = Array.FindIndex(commands, firstLeadIn, command => command.IsContourBoundary);
        }
        // 引入不计入亮光进度：往返摘要仍按整图亮光长度与次数给出。
        Assert.Equal(1, plan.XReciprocation!.RoundTrips);
        Assert.Equal(30 + 50 + 70, plan.XReciprocation.TotalDrawingLengthMm, 6);
    }

    /// <summary>第 index 个笔划起点在整图亮光弧长中的进度。</summary>
    private static double StrokeStartProgress(PlanSnapshot plan, int index)
    {
        var offset = 0.0;
        for (var stroke = 0; stroke < index; stroke++)
            offset += PolylineLength(plan.ExecutionContours[stroke]);
        return offset / plan.XReciprocation!.TotalDrawingLengthMm;
    }

    private static double PolylineLength(IReadOnlyList<PaperPoint> contour)
    {
        var length = 0.0;
        for (var index = 1; index < contour.Count; index++) length += Distance(contour[index - 1], contour[index]);
        return length;
    }

    /// <summary>A13：过渡点可以越出图案包围盒；越出机器可运动范围时明确失败并指出笔划。</summary>
    [Fact]
    public void Transition_point_may_leave_the_pattern_but_must_stay_machine_reachable()
    {
        PaperPoint[] stroke = [new(new(30), new(0)), new(new(40), new(0))];
        // 纸面区域 210×297、中心 75：Q 在 (25,0)，仍在纸面外但机器可达。
        var reachable = Planner().PlanContours([stroke], Setup, Recipe(5));
        Assert.Equal(25, Forward(TransitionTarget(Commands(reachable))).U.Value, 4);

        // 收紧 A 轴软限位使 Q（U=25，需要约 −2.9° 方位）不可达：失败信息必须指出是第几个笔划。
        var tight = new SoftLimits(new(-100), new(200), new(-2.5), new(60), new(-40), new(40));
        var error = Assert.Throws<PlanningException>(() => Planner(tight).PlanContours([stroke], Setup, Recipe(5)));
        Assert.Contains("关光引入", error.Message);
        Assert.Contains("第 1 个笔划", error.Message);
        Assert.Contains("过渡点不可达", error.Message);
        Assert.Equal(PlanningFailureCategory.TrajectoryInfeasible, error.Category);
    }

    /// <summary>A17：直线与圆在 P0 接合时按连续通过规划，真实拐角仍然零速衔接。</summary>
    [Fact]
    public void Start_pass_through_is_continuous_while_real_corners_still_stop()
    {
        // 三角折线 + 圆：P0 是圆的首点（人造门控边界），P1 是三角的尖角。
        PaperPoint[] triangle = [new(new(40), new(-30)), new(new(90), new(60)), new(new(110), new(-30))];
        var plan = Planner().PlanContours([triangle, Circle()], Setup, Recipe(5));
        var commands = Commands(plan);
        // 真实的尖角（triangle 的中间顶点）仍然零速衔接：细分后落在该顶点的命令两侧都是 0。
        var corner = Array.FindIndex(commands, command =>
            Math.Abs(Forward(command.Target).U.Value - 90) < 1e-3 &&
            Math.Abs(Forward(command.Target).V.Value - 60) < 1e-3);
        Assert.True(corner > 0);
        Assert.Equal(0, commands[corner].SpeedProfile!.EndSpeed, 9);
        Assert.Equal(0, commands[corner + 1].SpeedProfile!.StartSpeed, 9);
        // P0（第二个笔划的首点）是人造的门控边界，不是尖角：引入段末段与首段亮光都以非零速度通过。
        var firstBoundary = Array.FindIndex(commands, command => command.IsContourBoundary);
        var start = Array.FindIndex(commands, firstBoundary + 1, command => command.Laser == LaserGate.On);
        Assert.True(start > firstBoundary);
        Assert.True(commands[start - 1].IsLeadIn);
        var circleStart = Forward(commands[start - 1].Target);
        Assert.Equal(81, circleStart.U.Value, 3);
        Assert.Equal(30, circleStart.V.Value, 3);
        Assert.True(commands[start].SpeedProfile!.StartSpeed > 0);
        Assert.Equal(0, commands[start].GateDelayMs);
    }

    /// <summary>
    /// A18：L = 5 mm、目标 120 mm/s、配方加速度 700 mm/s²、Q 处零速时，P0 的通过速度由可达速度约束，
    /// 上界为 √(2×700×5) ≈ 83.666 mm/s，不能强行跳到配方巡航速度。
    /// </summary>
    [Fact]
    public void Pass_through_speed_is_limited_by_reachable_acceleration_from_the_transition_point()
    {
        PaperPoint[] stroke = [new(new(40), new(-30)), new(new(110), new(-30))];
        var plan = Planner().PlanContours([stroke], Setup, Recipe(5));
        var commands = Commands(plan);
        var leadIn = commands.Where(command => command.IsLeadIn).ToArray();
        var firstBright = commands.First(command => command.Laser == LaserGate.On);
        var bound = Math.Sqrt(2 * 700 * 5);
        var previous = leadIn.Length > 1 ? leadIn[^2].Target : TransitionTarget(commands);
        var previousPaper = Forward(previous);
        var passThrough = PaperSpeed(leadIn[^1], previous, previousPaper);
        Assert.InRange(passThrough, 1, bound + 1e-3);
        Assert.Equal(bound, passThrough, 3);
        // 引入段末段的终点速度与首段亮光的起点速度一致（同一结点），且远低于配方巡航速度。
        Assert.Equal(passThrough, PaperSpeed(firstBright, leadIn[^1].Target, Forward(leadIn[^1].Target), start: true), 3);
        Assert.True(passThrough < 120);
    }

    /// <summary>
    /// A06：去重会拆分、重排或反向笔划。每条最终笔划的引入都必须沿它自己的首段真实方向反向延长，
    /// 而不是沿去重前的起点或错误方向；去重结果本身不受引入影响。
    /// </summary>
    [Fact]
    public void Deduplicated_strokes_extend_their_actual_first_segments()
    {
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours =
        [
            [new(new(40), new(-30)), new(new(80), new(-30)), new(new(80), new(10))],
            [new(new(40), new(-30)), new(new(80), new(-30))],
            [new(new(80), new(-30)), new(new(40), new(-30)), new(new(40), new(-30))]
        ];
        var plan = Planner().PlanContours(contours, Setup, Recipe(5));
        var legacy = Planner().PlanContours(contours, Setup, Recipe(0));
        // 去重后的亮光几何与顺序不受引入影响。
        Assert.Equal(legacy.ExecutionContours.SelectMany(contour => contour),
            plan.ExecutionContours.SelectMany(contour => contour));
        var commands = Commands(plan);
        var strokes = SplitStrokes(commands);
        Assert.NotEmpty(strokes);
        foreach (var stroke in strokes)
        {
            var firstLeadIn = Array.FindIndex(stroke, command => command.IsLeadIn);
            var lastLeadIn = Array.FindLastIndex(stroke, command => command.IsLeadIn);
            Assert.True(firstLeadIn > 0);
            var start = Forward(stroke[lastLeadIn].Target);
            // 过渡点 Q 是第一条引入命令之前那条命令的终点（定位腿目标，或 E = Q 时上一笔的关光命令）。
            var transition = Forward(stroke[firstLeadIn - 1].Target);
            var first = Forward(stroke[lastLeadIn + 1].Target);
            // Q、P0、P1 共线，且 Q 到 P0 的纸面距离等于配置的过渡距离。
            var firstU = first.U.Value - start.U.Value;
            var firstV = first.V.Value - start.V.Value;
            var backU = transition.U.Value - start.U.Value;
            var backV = transition.V.Value - start.V.Value;
            var firstLength = Math.Sqrt(firstU * firstU + firstV * firstV);
            Assert.True(firstLength > 0);
            Assert.Equal(5, Math.Sqrt(backU * backU + backV * backV), 3);
            var cross = Math.Abs(firstU * backV - firstV * backU) / firstLength;
            Assert.True(cross < 1e-3, $"引入点偏离首段延长线 {cross:F6} mm。");
            // 反向延长与首段同向：夹角余弦为 −1。
            Assert.Equal(-1, (firstU * backU + firstV * backV) / (firstLength * Math.Sqrt(backU * backU + backV * backV)), 4);
        }
    }

    /// <summary>按轮廓边界把命令切成笔划（每个笔划含自己的关光命令与下一笔之前的定位腿）。</summary>
    private static List<MotionCommand[]> SplitStrokes(MotionCommand[] commands)
    {
        var strokes = new List<MotionCommand[]>();
        var current = new List<MotionCommand>();
        foreach (var command in commands)
        {
            current.Add(command);
            if (command.IsContourBoundary)
            {
                strokes.Add(current.ToArray());
                current.Clear();
            }
        }
        if (current.Count > 0) strokes.Add(current.ToArray());
        return strokes;
    }

    private static double Distance(PaperPoint point, double u, double v) =>
        Math.Sqrt(Math.Pow(point.U.Value - u, 2) + Math.Pow(point.V.Value - v, 2));

    private static double Distance(PaperPoint first, PaperPoint second) =>
        Math.Sqrt(Math.Pow(second.U.Value - first.U.Value, 2) + Math.Pow(second.V.Value - first.V.Value, 2));
}
