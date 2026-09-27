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
    // 本文件覆盖 X 往返的位置分配与空移速度，统一关闭关光引入（过渡距离 0）保持比对基准不变。
    private static readonly Recipe Recipe = new("test", 100, .2, EffectiveBufferCapacity: 512, MaxSegmentLengthMm: 50)
    { RapidApproachDistanceMm = 0 };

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
    public void Enabled_plan_starts_and_ends_at_the_paper_center_and_sweeps_the_configured_range()
    {
        var (planner, _) = CreatePlanner();
        // 长横线：绘制长度 600 mm，X 的余弦分配自纸面中心 Xc=75 起止，单张图内完成 75→100→50→75。
        var plan = planner.Plan([new(new(-200), new(0)), new(new(400), new(0))], Setup, Recipe, Settings(1), null);

        // 绘制首点的上一条命令是关光的轮廓起点：它在进度 p=0，X 恰为纸面中心，准备腿因此没有 X 位移。
        var commands = AllCommands(plan);
        Assert.Equal(Setup.CenterX.Value, commands[0].Target.X.Value, 6);
        var xs = DrawingTargets(plan).Select(target => target.X.Value).ToArray();
        Assert.Equal(Setup.CenterX.Value, xs.Last(), 6);   // 绘制终点回到纸面中心（p=1）
        Assert.Equal(commands[^1].Target.X.Value, xs.Last(), 6);   // 收尾回待机腿同样不再需要 X 位移
        Assert.Equal(100, xs.Max(), 3);                   // 第一个换向端点到达最大位置（p=0.25）
        Assert.Equal(50, xs.Min(), 3);                    // 第二个换向端点到达最小位置（p=0.75）
        Assert.All(xs, x => Assert.InRange(x, 50 - 1e-6, 100 + 1e-6));
        // 自纸面中心先上升到最大、再下降到最小、最后回纸面中心。
        var peak = Array.IndexOf(xs, xs.Max());
        var trough = Array.IndexOf(xs, xs.Min());
        Assert.True(peak < trough);
        for (var index = 1; index <= peak; index++) Assert.True(xs[index] >= xs[index - 1] - 1e-9);
        for (var index = peak + 1; index <= trough; index++) Assert.True(xs[index] <= xs[index - 1] + 1e-9);
        for (var index = trough + 1; index < xs.Length; index++) Assert.True(xs[index] >= xs[index - 1] - 1e-9);
    }

    [Fact]
    public void Round_trip_count_produces_the_matching_number_of_full_cycles()
    {
        var (planner, _) = CreatePlanner();
        var plan = planner.Plan([new(new(-200), new(0)), new(new(400), new(0))], Setup, Recipe, Settings(2), null);

        var xs = DrawingTargets(plan).Select(target => target.X.Value).ToArray();
        // N=2：4 个换向端点全部显式存在（X=100 与 X=50 各两次），起点与终点都是纸面中心。
        Assert.Equal(Setup.CenterX.Value, xs.Last(), 6);
        Assert.InRange(xs.Count(x => Math.Abs(x - 100) <= 0.05), 2, 3);
        Assert.InRange(xs.Count(x => Math.Abs(x - 50) <= 0.05), 2, 3);
        Assert.All(xs, x => Assert.InRange(x, 50 - 1e-6, 100 + 1e-6));
    }

    [Fact]
    public void Cosine_allocation_starts_at_the_paper_center_and_reverses_at_the_range_extremes()
    {
        // 纸面中心严格落在范围内（默认 50–100 与 Xc=75，以及偏离中点的 Xc=70）：起点与终点都是 Xc，
        // 2N 个换向点全部落在绘制段内部，偶数到最大位置、奇数到最小位置。
        foreach (var (centerX, roundTrips) in new[] { (75.0, 1), (75.0, 3), (70.0, 2) })
        {
            var settings = Settings(roundTrips);
            Assert.Equal(centerX, settings.XAt(0, centerX), 6);
            Assert.Equal(centerX, settings.XAt(1, centerX), 6);
            for (var k = 0; k < 2 * roundTrips; k++)
            {
                var progress = settings.ReversalProgress(k, centerX);
                Assert.InRange(progress, 1e-9, 1 - 1e-9);
                Assert.Equal(k % 2 == 0 ? 100 : 50, settings.XAt(progress, centerX), 6);
            }
        }
        // Xc 恰为极值时：曲线自该极值出发（起点本身是换向点），终点仍在同一极值，半个相位后到另一端。
        var atMaximum = Settings(1);
        Assert.Equal(100, atMaximum.XAt(0, 100), 6);
        Assert.Equal(100, atMaximum.XAt(1, 100), 6);
        Assert.Equal(0, atMaximum.ReversalProgress(0, 100), 6);
        Assert.Equal(50, atMaximum.XAt(0.5, 100), 6);
        var atMinimum = Settings(1);
        Assert.Equal(50, atMinimum.XAt(0, 50), 6);
        Assert.Equal(50, atMinimum.XAt(1, 50), 6);
        Assert.Equal(100, atMinimum.XAt(0.5, 50), 6);
    }

    [Fact]
    public void Reciprocation_requires_the_paper_center_inside_the_range()
    {
        var (planner, _) = CreatePlanner();
        var points = new PaperPoint[] { new(new(-200), new(0)), new(new(400), new(0)) };
        // Xc=75 落在范围 100–150 之外：无法既自 Xc 出发又覆盖设定极值，规划前明确拒绝并给出改法。
        var error = Assert.Throws<PlanningException>(() => planner.Plan(points, Setup, Recipe, Settings(1, 100, 150), null));
        Assert.Equal(PlanningFailureCategory.InvalidInput, error.Category);
        Assert.Contains("纸面中心", error.Message);
        Assert.Contains("关闭 X 往返", error.Message);
        // 关闭往返（X 固定为 Xc）不受该约束：待机位与绘图 X 都是 Xc。
        var disabled = planner.Plan(points, Setup, Recipe, Settings(1, 100, 150) with { Enabled = false }, null);
        Assert.All(DrawingTargets(disabled), target => Assert.Equal(Setup.CenterX.Value, target.X.Value, 6));
    }

    [Fact]
    public void Center_off_the_range_midpoint_still_hits_both_extremes_and_returns_to_xc()
    {
        var (planner, _) = CreatePlanner();
        // 纸面中心 Xc=70 不在 50–100 的中点：曲线仍严格覆盖 50 与 100（极值由设定给定），并自 70 起止。
        var setup = Setup with { CenterX = new(70) };
        var plan = planner.Plan([new(new(-200), new(0)), new(new(400), new(0))], setup, Recipe, Settings(1), null);

        var xs = DrawingTargets(plan).Select(target => target.X.Value).ToArray();
        Assert.Equal(70, xs.Last(), 6);
        Assert.Equal(100, xs.Max(), 3);
        Assert.Equal(50, xs.Min(), 3);
        Assert.All(xs, x => Assert.InRange(x, 50 - 1e-6, 100 + 1e-6));
        Assert.Equal(70, AllCommands(plan)[0].Target.X.Value, 6);
        // 采样点仍全部落在同一相位曲线上（X = XAt(arc/L)，相位基准为 Xc=70）。
        foreach (var (arc, x) in SampledAllocation(plan))
            Assert.InRange(x, Settings(1).XAt(arc / 600, 70) - 1e-3, Settings(1).XAt(arc / 600, 70) + 1e-3);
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

        // 绘制命令的 X 分配：第一条轮廓的起点（p=0 的关光起点）即纸面中心，进度跨轮廓累计。
        var drawing = commands.Where(command => command.Laser == LaserGate.On).ToArray();
        Assert.Equal(Setup.CenterX.Value, commands[0].Target.X.Value, 6);
        Assert.Equal(Setup.CenterX.Value, drawing[^1].Target.X.Value, 6);

        // 轮廓间的关光空移保持当时 X：关光腿起点与终点的 X 相同。
        for (var index = 1; index < commands.Count; index++)
        {
            if (commands[index].Laser != LaserGate.Off || commands[index - 1].Laser != LaserGate.On) continue;
            Assert.Equal(commands[index - 1].Target.X.Value, commands[index].Target.X.Value, 6);
        }

        // 开场直接到 X 往返首点（纸面中心），收尾回待机。
        Assert.Equal(Setup.CenterX.Value, commands[0].Target.X.Value, 6);
        Assert.Equal(new AxisPoint(new(75), new(0), new(0)), commands[^1].Target);
        Assert.True(commands[0].Laser == LaserGate.Off && commands[^1].Laser == LaserGate.Off);
    }

    [Fact]
    public void Standby_and_positioning_legs_follow_the_drawing_speed()
    {
        var (planner, _) = CreatePlanner();
        var plan = planner.Plan([new(new(-200), new(0)), new(new(400), new(0))], Setup, Recipe, Settings(1), null);
        var commands = AllCommands(plan);

        // 开场直达首点按 X 平移与纸面 1:1 取待机动作速度，段首段尾零速。
        Assert.Equal(new SegmentSpeedProfile(Recipe.DrawingSpeedMmPerSecond, 0, 0),
            Assert.IsType<SegmentSpeedProfile>(commands[0].SpeedProfile));

        Assert.Equal(LaserGate.On, commands[1].Laser);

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
    public void Dynamic_limits_do_not_change_plan_when_both_dynamic_options_are_off()
    {
        var (planner, _) = CreatePlanner();
        var points = new PaperPoint[] { new(new(-200), new(0)), new(new(400), new(0)) };
        var unrestricted = planner.Plan(points, Setup, Recipe, Settings(1), null);

        // 关闭两个选项时，极小的动态参数不触发旧的整图同步降速。
        var limits = new AxisDynamicLimits(1, 1000, 180, 360, 180, 360);
        var unchanged = planner.Plan(points, Setup, Recipe, Settings(1), limits);

        Assert.Equal(1, unchanged.XReciprocation!.SpeedScale);
        var xs = DrawingTargets(unchanged).Select(target => target.X.Value).ToArray();
        Assert.Equal(100, xs.Max(), 3);
        Assert.Equal(50, xs.Min(), 3);
        Assert.Equal(Setup.CenterX.Value, xs.Last(), 6);
        Assert.All(xs, x => Assert.InRange(x, 50 - 1e-6, 100 + 1e-6));
        Assert.Equal(DrawingTargets(unrestricted), DrawingTargets(unchanged));
    }

    [Fact]
    public void Local_dynamic_slowdown_handles_tight_acceleration_without_global_scale()
    {
        var (planner, _) = CreatePlanner();
        var points = new PaperPoint[] { new(new(-200), new(0)), new(new(400), new(0)) };
        // 局部选项把受限亮光段的速度和 ACCEL 收紧，而不改 X 行程和全局配方速度。
        var limits = new AxisDynamicLimits(575, 0.0001, 180, 360, 180, 360);

        var plan = planner.Plan(points, Setup, Recipe, Settings(3) with { LocalDynamicSlowdown = true }, limits);
        Assert.Equal(1, plan.XReciprocation!.SpeedScale);
        Assert.NotNull(plan.LocalDynamicSlowdown);
        Assert.Contains(plan.Blocks.SelectMany(block => block.Commands), command =>
            command.Laser == LaserGate.On && command.SpeedProfile?.Acceleration is not null);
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

        // 疏采样也必须完成完整往返（采样点覆盖整个 X 区间，终点回纸面中心）。
        Assert.Equal(Setup.CenterX.Value, sparse.Last().X, 6);
        Assert.Equal(100, sparse.Max(sample => sample.X), 3);
        Assert.Equal(100, dense.Max(sample => sample.X), 3);
        Assert.All(dense, sample => Assert.InRange(sample.X, 50 - 1e-6, 100 + 1e-6));

        // 采样点的 X 由其全局进度（累计弧长）唯一决定，与顶点数量无关：两种密度的每个采样点
        // 都必须落在同一条余弦分配曲线上（X = XAt(arc/L)，允许数值计算公差）。
        double XAt(double arc) => Settings(1).XAt(arc / 600, Setup.CenterX.Value);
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
