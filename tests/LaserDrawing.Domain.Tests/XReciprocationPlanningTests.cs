using LaserDrawing.Domain;

namespace LaserDrawing.Domain.Tests;

/// <summary>
/// X 往返绘图规划：余弦位置分配、换向端点、多轮廓累计进度、指定 X 逆解、计划哈希与同步降速。
/// 全部使用结构模型（ray-plane-v2）与显式测试行程，不冒充真实机器配置。
/// </summary>
public class XReciprocationPlanningTests
{
    private static readonly PaperSetup Setup = new(new(1000), new(0), new(800), new(600), new(75), new(0), "structure-v1");
    private static readonly KinematicCalibration Calibration = new("recip-test-v1", SchemaVersion: 2, LaserOffsetZ: 55);
    private static readonly SoftLimits Travel = new(new(-100), new(200), new(-60), new(60), new(-40), new(40));
    private static readonly Recipe Recipe = new("test", 100, .2, EffectiveBufferCapacity: 512, MaxSegmentLengthMm: 50);

    private static XReciprocationSettings Settings(int roundTrips = 1, double minX = 50, double maxX = 100) =>
        new(true, new(minX), new(maxX), roundTrips);

    private static (TrajectoryPlanner Planner, CalibratedKinematicsModel Model) CreatePlanner() =>
        (new TrajectoryPlanner(new CalibratedKinematicsModel(Calibration, Travel)),
         new CalibratedKinematicsModel(Calibration, Travel));

    /// <summary>计划中全部亮光绘制命令的目标（按执行顺序）。</summary>
    private static IReadOnlyList<AxisPoint> DrawingTargets(PlanSnapshot plan) => plan.Blocks
        .SelectMany(block => block.Commands)
        .Where(command => command.Laser == LaserGate.On)
        .Select(command => command.Target)
        .ToArray();

    private static IReadOnlyList<MotionCommand> AllCommands(PlanSnapshot plan) => plan.Blocks
        .SelectMany(block => block.Commands)
        .ToArray();

    [Fact]
    public void Enabled_plan_draws_x_from_min_to_max_and_back_to_min()
    {
        var (planner, _) = CreatePlanner();
        // 长横线：绘制长度 600 mm，X 的余弦分配在单张图内完成 50→100→50。
        var plan = planner.Plan([new(new(-200), new(0)), new(new(400), new(0))], Setup, Recipe, Settings(1), null);

        // 绘制首点的上一条命令是关光的轮廓起点：它在进度 p=0，X 恰为最小位置。
        var commands = AllCommands(plan);
        Assert.Equal(50, commands[1].Target.X.Value, 6);
        var xs = DrawingTargets(plan).Select(target => target.X.Value).ToArray();
        Assert.Equal(50, xs.Last(), 6);                  // 绘制终点回到最小位置（p=1）
        Assert.Equal(100, xs.Max(), 3);                  // 换向端点到达最大位置（p=0.5）
        Assert.All(xs, x => Assert.InRange(x, 50 - 1e-6, 100 + 1e-6));
        // 前半段单调上升到最大，后半段单调下降回最小。
        var peak = Array.IndexOf(xs, xs.Max());
        for (var index = 1; index < peak; index++) Assert.True(xs[index] >= xs[index - 1] - 1e-9);
        for (var index = peak + 1; index < xs.Length; index++) Assert.True(xs[index] <= xs[index - 1] + 1e-9);
    }

    [Fact]
    public void Round_trip_count_produces_the_matching_number_of_full_cycles()
    {
        var (planner, _) = CreatePlanner();
        var plan = planner.Plan([new(new(-200), new(0)), new(new(400), new(0))], Setup, Recipe, Settings(2), null);

        var xs = DrawingTargets(plan).Select(target => target.X.Value).ToArray();
        // N=2：换向端点 p=k/4 全部显式存在：X=100 两次、绘制段内 X=50 两次（p=0 起点为关光命令）。
        Assert.Equal(50, xs.Last(), 6);
        Assert.InRange(xs.Count(x => Math.Abs(x - 100) <= 0.05), 2, 3);
        Assert.InRange(xs.Count(x => Math.Abs(x - 50) <= 0.05), 2, 3);
        Assert.All(xs, x => Assert.InRange(x, 50 - 1e-6, 100 + 1e-6));
    }

    [Fact]
    public void A_long_straight_line_still_reciprocates_and_keeps_reversal_points()
    {
        var (planner, _) = CreatePlanner();
        var plan = planner.Plan([new(new(-200), new(0)), new(new(400), new(0))], Setup, Recipe, Settings(1), null);

        // 长直线不能被简化成固定 X：绘制命令的 X 连续覆盖整个往返区间。
        var xs = DrawingTargets(plan).Select(target => target.X.Value).ToArray();
        Assert.True(xs.Length > 10);
        Assert.Equal(100, xs.Max(), 3);
        Assert.True(xs.Max() - xs.Min() > 49);
    }

    [Fact]
    public void Multiple_contours_accumulate_progress_and_laser_off_travel_holds_x()
    {
        var (planner, _) = CreatePlanner();
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours =
        [
            [new(new(-200), new(0)), new(new(-100), new(0))],
            [new(new(100), new(0)), new(new(200), new(0))]
        ];
        var settings = Settings(1);
        var plan = planner.PlanContours(contours, Setup, Recipe, settings, null);
        var commands = AllCommands(plan);

        // 绘制命令的 X 分配：第一条轮廓从最小位置（p=0 的关光起点）开始，进度跨轮廓累计。
        var drawing = commands.Where(command => command.Laser == LaserGate.On).ToArray();
        Assert.Equal(50, commands[1].Target.X.Value, 6);
        Assert.Equal(50, drawing[^1].Target.X.Value, 6);

        // 轮廓间的关光空移保持当时 X：关光腿起点与终点的 X 相同。
        for (var index = 1; index < commands.Count; index++)
        {
            if (commands[index].Laser != LaserGate.Off || commands[index - 1].Laser != LaserGate.On) continue;
            Assert.Equal(commands[index - 1].Target.X.Value, commands[index].Target.X.Value, 6);
        }

        // 待机腿仍是 (Xc, 0, 0)：开始与结束。
        Assert.Equal(new AxisPoint(new(75), new(0), new(0)), commands[0].Target);
        Assert.Equal(new AxisPoint(new(75), new(0), new(0)), commands[^1].Target);
        Assert.True(commands[0].Laser == LaserGate.Off && commands[^1].Laser == LaserGate.Off);
    }

    [Fact]
    public void Standby_and_positioning_legs_follow_the_drawing_speed()
    {
        var (planner, _) = CreatePlanner();
        var plan = planner.Plan([new(new(-200), new(0)), new(new(400), new(0))], Setup, Recipe, Settings(1), null);
        var commands = AllCommands(plan);

        // 开场去待机腿按 X 平移与纸面 1:1 取绘制速度，段首段尾零速。
        Assert.Equal(new SegmentSpeedProfile(Recipe.DrawingSpeedMmPerSecond, 0, 0),
            Assert.IsType<SegmentSpeedProfile>(commands[0].SpeedProfile));

        // 定位腿与回待机腿的纸面几何已知：光点始终以绘制速度滑移（巡航速度=绘制速度×轴长/纸面长）。
        var positioning = Assert.IsType<SegmentSpeedProfile>(commands[1].SpeedProfile);
        var positioningAxis = Math.Sqrt(Math.Pow(commands[1].Target.X.Value - commands[0].Target.X.Value, 2) +
            Math.Pow(commands[1].Target.A.Value, 2));
        Assert.Equal(Recipe.DrawingSpeedMmPerSecond, positioning.CruiseSpeed / (positioningAxis / (Setup.CenterX.Value + 200)), 5);
        Assert.Equal(0, positioning.StartSpeed);
        Assert.Equal(0, positioning.EndSpeed);

        var returnLeg = Assert.IsType<SegmentSpeedProfile>(commands[^1].SpeedProfile);
        var returnAxis = Math.Sqrt(Math.Pow(commands[^2].Target.X.Value - Setup.CenterX.Value, 2) +
            Math.Pow(commands[^2].Target.A.Value, 2));
        Assert.Equal(Recipe.DrawingSpeedMmPerSecond, returnLeg.CruiseSpeed / (returnAxis / (400 - Setup.CenterX.Value)), 5);
        Assert.Equal(0, returnLeg.StartSpeed);
        Assert.Equal(0, returnLeg.EndSpeed);
    }

    [Fact]
    public void Specified_x_inverse_round_trips_and_keeps_the_paper_center_at_xc()
    {
        var (_, model) = CreatePlanner();
        foreach (var x in new[] { 50.0, 75.0, 100.0 })
        {
            var point = new PaperPoint(new(30), new(40));
            var axes = model.InverseAtX(point, Setup, x, null);
            Assert.True(axes.IsSuccess, axes.Error);
            Assert.Equal(x, axes.Value!.X.Value, 6);

            var paper = model.Forward(axes.Value!, Setup);
            Assert.True(paper.IsSuccess, paper.Error);
            Assert.Equal(30, paper.Value!.U.Value, 5);
            Assert.Equal(40, paper.Value.V.Value, 5);
        }

        // 纸面中心几何基准始终由 Xc 定义：轴位 (Xc,0,0) 投影到纸面中心 U=Xc（纸面 U 与世界 X 同向对齐）。
        var center = model.Forward(new(new(Setup.CenterX.Value), new(0), new(0)), Setup);
        Assert.True(center.IsSuccess);
        Assert.Equal(Setup.CenterX.Value, center.Value!.U.Value, 6);
        Assert.Equal(0, center.Value.V.Value, 6);
    }

    [Fact]
    public void Reciprocated_plan_hash_and_snapshot_reflect_the_settings()
    {
        var (planner, _) = CreatePlanner();
        var points = new PaperPoint[] { new(new(-200), new(0)), new(new(400), new(0)) };
        var first = planner.Plan(points, Setup, Recipe, Settings(1), null);
        var same = planner.Plan(points, Setup, Recipe, Settings(1), null);
        var otherRange = planner.Plan(points, Setup, Recipe, Settings(1, 40, 100), null);
        var otherTrips = planner.Plan(points, Setup, Recipe, Settings(2), null);

        Assert.NotEqual(first.Hash, otherRange.Hash);
        Assert.NotEqual(first.Hash, otherTrips.Hash);
        Assert.Equal(first.Hash, same.Hash);

        Assert.NotNull(first.XReciprocation);
        Assert.Equal(50, first.XReciprocation!.MinX, 6);
        Assert.Equal(100, first.XReciprocation.MaxX, 6);
        Assert.Equal(1, first.XReciprocation.RoundTrips);
        Assert.Equal(1.0, first.XReciprocation.SpeedScale, 6);
        Assert.Equal(600, first.XReciprocation.TotalDrawingLengthMm, 3);
    }

    [Fact]
    public void Dynamic_limit_violation_slows_the_whole_plan_down_and_records_the_scale()
    {
        var (planner, _) = CreatePlanner();
        var points = new PaperPoint[] { new(new(-200), new(0)), new(new(400), new(0)) };
        var unrestricted = planner.Plan(points, Setup, Recipe, Settings(1), null);

        // X 轴速度上限极小：同步整体降速，行程与往返次数不变，降速比例进入计划。
        var limits = new AxisDynamicLimits(1, 1000, 180, 360, 180, 360);
        var slowed = planner.Plan(points, Setup, Recipe, Settings(1), limits);

        Assert.True(slowed.XReciprocation!.SpeedScale < 0.5);
        var xs = DrawingTargets(slowed).Select(target => target.X.Value).ToArray();
        Assert.Equal(100, xs.Max(), 3);
        Assert.Equal(50, xs.Last(), 6);
        Assert.All(xs, x => Assert.InRange(x, 50 - 1e-6, 100 + 1e-6));
        Assert.True(slowed.EstimatedDuration > unrestricted.EstimatedDuration);
    }

    [Fact]
    public void Impossible_dynamic_limits_fail_planning_with_a_named_axis()
    {
        var (planner, _) = CreatePlanner();
        var points = new PaperPoint[] { new(new(-200), new(0)), new(new(400), new(0)) };
        // 加速度上限低到任何同步降速都无法满足换向曲率需求。
        var limits = new AxisDynamicLimits(575, 0.0001, 180, 360, 180, 360);

        var error = Assert.Throws<PlanningException>(() =>
            planner.Plan(points, Setup, Recipe, Settings(3), limits));

        Assert.Equal(PlanningFailureCategory.DynamicInfeasible, error.Category);
        Assert.Contains("X 轴", error.Message);
        Assert.Contains("降速", error.Message);
    }

    [Fact]
    public void Reciprocation_requires_a_specified_x_kinematics_model()
    {
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(Travel));
        var error = Assert.Throws<PlanningException>(() =>
            planner.Plan([new(new(0), new(0)), new(new(100), new(0))], Setup, Recipe, Settings(1), null));
        Assert.Equal(PlanningFailureCategory.InvalidInput, error.Category);
        Assert.Contains("指定 X", error.Message);
    }

    [Fact]
    public void Disabled_or_missing_settings_reproduce_the_fixed_x_plan()
    {
        var (planner, _) = CreatePlanner();
        var points = new PaperPoint[] { new(new(0), new(0)), new(new(200), new(100)), new(new(400), new(0)) };
        var plain = planner.PlanContours([points], Setup, Recipe);
        var disabled = planner.PlanContours([points], Setup, Recipe, Settings(1) with { Enabled = false }, null);
        var off = planner.PlanContours([points], Setup, Recipe, new(false, new(50), new(100), 1), null);

        Assert.Null(plain.XReciprocation);
        Assert.Null(disabled.XReciprocation);
        // 关闭时绘制 X 固定为 Xc（纸面基准不变），且计划哈希与不传参数一致。
        Assert.All(DrawingTargets(disabled), target => Assert.Equal(75, target.X.Value, 6));
        Assert.Equal(disabled.Hash, off.Hash);
        Assert.Equal(
            DrawingTargets(plain).Select(target => $"{target.X.Value:R},{target.A.Value:R},{target.B.Value:R}"),
            DrawingTargets(disabled).Select(target => $"{target.X.Value:R},{target.A.Value:R},{target.B.Value:R}"));
    }

    [Fact]
    public void Invalid_reciprocation_settings_are_rejected_before_planning()
    {
        var (planner, _) = CreatePlanner();
        var points = new PaperPoint[] { new(new(0), new(0)), new(new(100), new(0)) };
        Assert.NotEmpty(Settings(1, 100, 50).Validate());                       // 范围倒置
        Assert.NotEmpty(new XReciprocationSettings(true, new(50), new(50), 1).Validate());  // 相等
        Assert.NotEmpty(Settings(0).Validate());                                 // 次数下界
        Assert.NotEmpty(Settings(XReciprocationSettings.MaxRoundTrips + 1).Validate());  // 次数上界
        Assert.NotEmpty(new XReciprocationSettings(true, new(double.NaN), new(100), 1).Validate());
        Assert.Throws<PlanningException>(() => planner.Plan(points, Setup, Recipe, Settings(0), null));
        Assert.Throws<PlanningException>(() => planner.Plan(points, Setup, Recipe, Settings(1, double.PositiveInfinity, 100), null));
    }

    [Fact]
    public void Same_geometry_keeps_the_same_x_allocation_regardless_of_vertex_density()
    {
        var (planner, _) = CreatePlanner();
        // 同一条 600 mm 直线，顶点数不同（疏/密）：按弧长驱动的 X 分配必须基本一致。
        var sparsePlan = planner.Plan([new(new(-200), new(0)), new(new(400), new(0))], Setup, Recipe, Settings(1), null);
        var densePoints = Enumerable.Range(0, 61).Select(index => new PaperPoint(new(-200 + index * 10), new(0))).ToArray();
        var densePlan = planner.Plan(densePoints, Setup, Recipe, Settings(1), null);

        var sparse = SampledAllocation(sparsePlan);
        var dense = SampledAllocation(densePlan);

        // 疏采样也必须完成完整往返（采样点覆盖整个 X 区间，终点回最小位置）。
        Assert.Equal(50, sparse.Last().X, 6);
        Assert.Equal(100, sparse.Max(sample => sample.X), 3);
        Assert.Equal(100, dense.Max(sample => sample.X), 3);
        Assert.All(dense, sample => Assert.InRange(sample.X, 50 - 1e-6, 100 + 1e-6));

        // 采样点的 X 由其全局进度（累计弧长）唯一决定，与顶点数量无关：两种密度的每个采样点
        // 都必须落在同一条余弦分配曲线上（X = XAt(arc/L)，允许数值计算公差）。
        double XAt(double arc) => Settings(1).XAt(arc / 600);
        foreach (var (arc, x) in sparse.Concat(dense))
            Assert.InRange(x, XAt(arc) - 1e-3, XAt(arc) + 1e-3);
    }

    /// <summary>沿绘制路径的累计弧长（mm）与对应绘制 X 的采样序列（直线轮廓：弧长 = U + 200）。</summary>
    private static IReadOnlyList<(double Arc, double X)> SampledAllocation(PlanSnapshot plan)
    {
        // ExecutionContours[0] 首点是关光进入的轮廓起点，其后各点与亮光绘制命令一一对应。
        var contour = plan.ExecutionContours[0];
        var targets = DrawingTargets(plan);
        Assert.Equal(contour.Count - 1, targets.Count);
        return contour.Skip(1).Zip(targets, (point, target) => (point.U.Value + 200, target.X.Value)).ToArray();
    }

    [Fact]
    public void Reciprocated_plan_carries_gate_delays_without_changing_the_x_allocation()
    {
        var (planner, _) = CreatePlanner();
        var points = new[] { new PaperPoint(new(-200), new(0)), new PaperPoint(new(400), new(0)) };
        var plain = planner.Plan(points, Setup, Recipe, Settings(1), null);
        var delayed = planner.Plan(points, Setup, Recipe with { LaserOnDelayMs = 10, LaserOffDelayMs = 20 }, Settings(1), null);

        Assert.Equal(new LaserGateTiming(10, 20), delayed.LaserTiming);
        // 等待只改变时序，不改变 X 位置分配与几何端点。
        Assert.Equal(DrawingTargets(plain), DrawingTargets(delayed));
        var delayedCommands = AllCommands(delayed);
        Assert.Equal(1, delayedCommands.Count(command => command.Laser == LaserGate.On && command.GateDelayMs == 10));
        Assert.Equal(1, delayedCommands.Count(command => command.Laser == LaserGate.Off && command.GateDelayMs == 20));
        Assert.All(delayedCommands.Where(command => command.GateDelayMs != 0), command =>
            Assert.True((command.Laser == LaserGate.On && command.GateDelayMs == 10) ||
                        (command.Laser == LaserGate.Off && command.GateDelayMs == 20)));
    }
}
