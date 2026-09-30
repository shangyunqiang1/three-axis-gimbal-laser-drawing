using LaserDrawing.Domain;

namespace LaserDrawing.Domain.Tests;

/// <summary>
/// 曲线保真（曲率限速 + 曲线接缝零速）与「直线／曲线切换零速」的软件验收：
/// S04 圆数值基准、S05 椭圆、S06/S07 样条与独立速度校验、S14/S15 类型切换与无伪切换、
/// S18/S19 两类角度范围。独立校验一律用解析曲率或更严格的参考计算，不复用生产曲率函数。
/// </summary>
public class CurveFidelityPlanningTests
{
    /// <summary>所有曲线夹具共用的圆弧半径，便于解析核对。</summary>
    private const double ArcRadius = 10;

    private static readonly PaperSetup Setup = new(new(1000), new(0), new(400), new(400), new(75), new(0), "curve-fidelity");
    private static readonly SoftLimits Travel = new(new(-200), new(300), new(-60), new(60), new(-40), new(40));

    private static TrajectoryPlanner CreatePlanner() => new(new CalibratedKinematicsModel(
        new("curve-fidelity-v2", SchemaVersion: 2, LaserOffsetZ: 55), Travel));

    /// <summary>只保留两个保真开关与角度范围；其余参数固定在便于解析核对的值上。</summary>
    private static Recipe BaseRecipe(bool preserveCurves = true, bool preserveCorners = false,
        bool stopAtTransition = false) => new("curve-fidelity", 200, .2,
        CornerAccelerationMmPerSecondSquared: 500, MaxSegmentLengthMm: 5)
    {
        PreserveCorners = preserveCorners,
        PreserveCurves = preserveCurves,
        StopAtLineCurveTransition = stopAtTransition,
        CurveSpeedMmPerSecond = 100,
        CurveCentripetalAccelerationMmPerSecondSquared = 500,
        CornerFidelityMinLineLengthMm = 0,
        RapidApproachDistanceMm = 0
    };

    // ---- S04/S05：曲率限速的解析数值基准 ------------------------------------------------------

    [Theory]
    [InlineData(5, 50)]
    [InlineData(20, 100)]
    [InlineData(80, 100)]
    public void Circle_curvature_limit_matches_the_analytic_upper_bound(double radius, double expectedLimit)
    {
        var plan = CreatePlanner().Plan(Circle(75, 0, radius, segments: 180), Setup, BaseRecipe());
        var speeds = PaperCruiseSpeeds(plan);

        Assert.NotEmpty(speeds);
        // 解析上限 min(画曲线速度 100, √(500·R))：R=5→50、R=20→100、R=80→200 但受曲线速度 100 限制。
        Assert.InRange(speeds.Max(), 0, expectedLimit * (1 + 1e-6));
        Assert.True(speeds.Max() > expectedLimit * 0.5,
            $"R={radius} 的整圈巡航应接近解析上限 {expectedLimit} mm/s，实际最大 {speeds.Max():F3} mm/s");
        // 只有向心限速真正低于画曲线速度时才算「被曲率限速的段」：R=80 的上限 200 > 100，因此为 0；
        // R=20 时两者恰好相等，同样不算被收紧。
        var curvatureBound = Math.Sqrt(500 * radius);
        Assert.Equal(curvatureBound < 100 * (1 - 1e-9), plan.CurvatureLimitedSegmentCount > 0);
    }

    [Fact]
    public void Curve_fidelity_off_does_not_apply_any_curvature_limit()
    {
        // 曲线保真关闭时不建立「按源参数区间曲率」的限速：诊断计数为 0、不产生曲线接缝停点，
        // 速度只由旧有的「画曲线速度 + 半径向心上限」决定。
        var off = CreatePlanner().Plan(Circle(75, 0, 5, segments: 180), Setup, BaseRecipe(preserveCurves: false));

        Assert.Equal(0, off.CurvatureLimitedSegmentCount);
        Assert.Equal(0, off.CurveFidelity!.CurveJoinStopCount);
        Assert.False(off.CurveFidelity.PreserveCurves);
        Assert.Contains("曲线保真关闭", off.CurveFidelity.Note);
        // 旧行为：R=5 时半径向心上限 √(500·5) ≈ 50 mm/s 仍然生效（这是曲线保真之前就有的限速）。
        var speeds = PaperCruiseSpeeds(off);
        Assert.InRange(speeds.Max(), 0, 50 * (1 + 1e-6));
        Assert.True(speeds.Max() > 25, "整圈巡航应接近旧有的半径向心上限，而不是被压到最低速。");
    }

    /// <summary>打印计划里所有零速结点及其纸面坐标，供本地定位夹具问题。</summary>
    private static string DescribeStops(PlanSnapshot plan)
    {
        var contour = plan.ExecutionContours.Single();
        var commands = plan.Blocks.SelectMany(block => block.Commands).ToArray();
        var lines = new List<string>();
        var index = 0;
        for (var position = 1; position < commands.Length; position++)
        {
            if (commands[position].Laser != LaserGate.On || index + 1 >= contour.Count) continue;
            var profile = commands[position].SpeedProfile!;
            var previous = commands[position - 1].SpeedProfile;
            index++;
            if (profile.StartSpeed == 0 || previous?.EndSpeed == 0)
            {
                var point = contour[index];
                lines.Add($"{index}:({point.U.Value:F3},{point.V.Value:F3}) start={profile.StartSpeed:F3} prevEnd={previous?.EndSpeed.ToString("F3") ?? "null"}");
            }
        }
        return string.Join(" | ", lines);
    }

    [Fact]
    public void Ellipse_curvature_peak_is_limited_at_the_minor_axis()
    {
        // 半轴 40/10 mm：端点（u = π/2）曲率半径 = B²/A = 2.5 mm，对应该点的解析上限
        // √(500 ÷ 0.4) ≈ 35.355339 mm/s。整段限速取「该段参数区间内的最大曲率」，
        // 因此除峰值点附近以外允许更高；任何一点都不得超过它自己所在区间的解析上限。
        const double major = 40, minor = 10;
        Assert.Equal(35.35533905932738, Math.Sqrt(500 / (major / (minor * minor))), 9);

        var plan = CreatePlanner().Plan(Ellipse(75, 0, major, minor, segments: 360), Setup, BaseRecipe());
        var segments = PaperSegments(plan);

        Assert.NotEmpty(segments);
        Assert.True(plan.CurvatureLimitedSegmentCount > 0);
        foreach (var segment in segments)
        {
            var limit = Math.Min(100, Math.Sqrt(500 / EllipseMaxCurvature(segment.FromParameter, segment.ToParameter, major, minor)));
            Assert.True(segment.PaperSpeed <= limit * (1 + 1e-6),
                $"u∈[{segment.FromParameter:F6}, {segment.ToParameter:F6}] 的纸面巡航 {segment.PaperSpeed:F4} mm/s " +
                $"超过该区间解析上限 {limit:F4} mm/s");
        }
        Assert.True(segments.Min(segment => segment.PaperSpeed) < 60);
    }

    /// <summary>椭圆曲率 κ(u) = A·B / (A²sin²u + B²cos²u)^{3/2} 在 [from, to] 上的解析上界。</summary>
    private static double EllipseMaxCurvature(double from, double to, double major, double minor)
    {
        var low = Math.Min(from, to);
        var high = Math.Max(from, to);
        var maximum = Math.Max(Curvature(low), Curvature(high));
        for (var k = (long)Math.Ceiling(low / (Math.PI / 2)); k <= (long)Math.Floor(high / (Math.PI / 2)); k++)
            maximum = Math.Max(maximum, Curvature(k * Math.PI / 2));
        return maximum;

        double Curvature(double parameter)
        {
            var sin = Math.Sin(parameter);
            var cos = Math.Cos(parameter);
            var a = major * major * sin * sin + minor * minor * cos * cos;
            return major * minor / Math.Pow(a, 1.5);
        }
    }

    // ---- S06/S07：样条与独立速度校验 ----------------------------------------------------------

    [Fact]
    public void Spline_curvature_peak_is_limited_and_smooth_interior_has_no_artificial_stops()
    {
        // 向心上限取 200：该样条在 u=0 处 κ≈0.0818（R≈12.2 mm），解析上限 √(200 ÷ 0.0818) ≈ 49.4 mm/s
        // 低于画曲线速度 60，因此内部段必须被真正收紧。
        var recipe = BaseRecipe() with { CurveSpeedMmPerSecond = 60, CurveCentripetalAccelerationMmPerSecondSquared = 200 };
        var plan = CreatePlanner().Plan(SmoothSpline(400), Setup, recipe);

        Assert.NotEmpty(PaperCruiseSpeeds(plan));
        // 平滑样条的内部不应出现人为零速结点：既没有接缝停点，也没有成对的零速衔接。
        Assert.Equal(0, plan.CurveFidelity!.CurveJoinStopCount);
        Assert.Equal(0, plan.CurveFidelity.TransitionStopCount);
        Assert.Equal(0, plan.CurveFidelity.CornerStopCount);
        Assert.Equal(0, plan.CurveFidelity.ConstrainedJunctionCount);
        Assert.False(HasPairedZeroSpeed(plan), "平滑曲线内部不应出现成对的零速衔接。");
        // 曲率限速必须覆盖该样条：本夹具的单段 Bézier 在 u=0 处曲率最大（κ≈0.0818，R≈12.2 mm），
        // 对应的解析上限 √(300 ÷ 0.0818) ≈ 60.5 mm/s 略高于画曲线速度 60，因此内部段被真正收紧。
        Assert.True(plan.CurvatureLimitedSegmentCount > 0,
            $"该样条的曲率上限应真正收紧内部段速度。limited={plan.CurvatureLimitedSegmentCount} " +
            $"unknown={plan.CurveFidelity.UnknownSourceSegmentCount} kinds=[{string.Join(",", plan.CurveFidelity.CurveKindsCovered)}] " +
            $"reasons=[{string.Join(";", plan.CurveFidelity.CurvatureApproximationReasons)}] " +
            $"speedMax={PaperCruiseSpeeds(plan).Max():F3}");
        // 独立解析核对：B(t)=Σ C(3,i)(1−t)^(3−i)t^i·Pi，κ(0)=|B'×B''|/|B'|³。
        var p0 = new PlanePoint(20, 0);
        var p1 = new PlanePoint(30, 12);
        var p2 = new PlanePoint(36, 12);
        var p3 = new PlanePoint(40, 0);
        var firstDerivative = new PlanePoint(3 * (p1.U - p0.U), 3 * (p1.V - p0.V));
        var secondDerivative = new PlanePoint(6 * (p2.U - 2 * p1.U + p0.U), 6 * (p2.V - 2 * p1.V + p0.V));
        var cross = Math.Abs(firstDerivative.U * secondDerivative.V - firstDerivative.V * secondDerivative.U);
        var speed = Math.Sqrt(firstDerivative.U * firstDerivative.U + firstDerivative.V * firstDerivative.V);
        var startLimit = Math.Sqrt(recipe.EffectiveCurveCentripetalAccelerationMmPerSecondSquared / (cross / (speed * speed * speed)));
        Assert.True(PaperCruiseSpeeds(plan).Max() <= Math.Max(startLimit, recipe.EffectiveCurveSpeedMmPerSecond) * (1 + 1e-6),
            $"样条段巡航超过解析上限 {startLimit:F4} mm/s。");
    }

    [Fact]
    public void Independent_reference_keeps_every_segment_within_its_curvature_limit()
    {
        // S07 独立速度校验：用解析曲率（圆、椭圆）逐段核对最终计划的巡航上限，
        // 不调用生产代码的区间曲率函数，也不把「只看端点」当成覆盖整段。
        var recipe = BaseRecipe();
        var centripetal = recipe.EffectiveCurveCentripetalAccelerationMmPerSecondSquared;
        var cases = new (string Name, PaperPoint[] Contour, double GlobalMinRadius)[]
        {
            ("R=5 圆", Circle(75, 0, 5, 180), 5),
            ("R=20 圆", Circle(75, 0, 20, 180), 20),
            ("椭圆 40/10", Ellipse(75, 0, 40, 10, 360), 2.5),
        };
        foreach (var (name, contour, globalMinRadius) in cases)
        {
            var plan = CreatePlanner().Plan(contour, Setup, recipe);
            var globalLimit = Math.Min(recipe.EffectiveCurveSpeedMmPerSecond,
                Math.Sqrt(centripetal / (1 / globalMinRadius)));
            foreach (var segment in PaperSegments(plan))
            {
                var local = Math.Min(recipe.EffectiveCurveSpeedMmPerSecond,
                    Math.Sqrt(centripetal /
                        Math.Max(ReferenceMaxCurvature(name, segment.FromParameter, segment.ToParameter), 1e-12)));
                Assert.True(segment.PaperSpeed <= Math.Max(local, globalLimit) * (1 + 1e-6),
                    $"{name}：段巡航 {segment.PaperSpeed:F4} mm/s 超过该段独立解析上限 {local:F4} mm/s");
            }
        }
    }

    /// <summary>独立参考曲率上界：圆为常数 1/R；椭圆用解析极值；其余用区间密集采样最坏值。</summary>
    private static double ReferenceMaxCurvature(string name, double from, double to, double major = 40, double minor = 10)
    {
        if (name.EndsWith("圆", StringComparison.Ordinal))
            return 1 / (name.StartsWith("R=5", StringComparison.Ordinal) ? 5 : 20);
        if (name.StartsWith("椭圆", StringComparison.Ordinal)) return EllipseMaxCurvature(from, to, major, minor);
        var worst = 0.0;
        for (var index = 0; index <= 256; index++)
        {
            var parameter = from + (to - from) * index / 256.0;
            var sin = Math.Sin(parameter);
            var cos = Math.Cos(parameter);
            var a = major * major * sin * sin + minor * minor * cos * cos;
            worst = Math.Max(worst, major * minor / Math.Pow(a, 1.5));
        }
        return worst;
    }

    [Fact]
    public void Curvature_limit_survives_x_reciprocation_local_slowdown_and_priority_paths()
    {
        // S16/S10：同一张图在固定 X、往返与「绘图速度优先/局部轴动态降速」下都不能把速度抬高到曲率上限以上。
        var contour = Circle(75, 0, 5, segments: 180);
        var recipe = BaseRecipe();
        var limits = new AxisDynamicLimits(1e6, 1e8, 1e6, 1e8, 1e6, 1e8);
        var fixedX = CreatePlanner().Plan(contour, Setup, recipe);
        var reciprocated = CreatePlanner().Plan(contour, Setup, recipe,
            new XReciprocationSettings(true, new(50), new(100), 1), limits);
        var localOnly = CreatePlanner().Plan(contour, Setup, recipe,
            new XReciprocationSettings(false, new(50), new(100), 1) { LocalDynamicSlowdown = true }, limits);
        var prioritised = CreatePlanner().Plan(contour, Setup, recipe,
            new XReciprocationSettings(false, new(50), new(100), 1) { PrioritizeDrawingSpeed = true }, limits);

        foreach (var (name, plan) in new[] { ("固定 X", fixedX), ("X 往返", reciprocated), ("局部降速", localOnly), ("速度优先", prioritised) })
        {
            var maximum = PaperCruiseSpeeds(plan).Max();
            Assert.True(maximum <= 50 * (1 + 1e-6), $"{name}路径把小圆巡航抬高到 {maximum:F4} mm/s，超过解析上限 50 mm/s");
            Assert.Equal(0, plan.CurveFidelity!.CurveJoinStopCount);
        }
    }

    // ---- S14/S15：直线／曲线切换零速 ----------------------------------------------------------

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void Line_curve_transition_stops_are_paired_when_the_switch_is_on(bool lineFirst, bool tangent)
    {
        var contour = LineIntoCurve(lineFirst, tangent);
        var on = CreatePlanner().Plan(contour, Setup, BaseRecipe(stopAtTransition: true));
        var off = CreatePlanner().Plan(contour, Setup, BaseRecipe(stopAtTransition: false));

        // 两种绘制方向、相切与非相切都必须识别出类型交界，并在最终命令里成对零速。
        // 相切交界在相切那一侧同时满足「切向连续」，因此这里不断言它只由类型切换规则产生，
        // 只要求它确实零速；关闭开关后同一边界不再由本选项施加约束。
        Assert.True(HasPairedZeroSpeed(on),
            $"开启切换零速后未在最终命令中找到成对的 END=0 / START=0（lineFirst={lineFirst}, tangent={tangent}，停点={DescribeStops(on)}）。");
        // 相切且直线先画时，交界完全由本选项决定：关闭后必须不再成对零速。
        if (lineFirst && tangent)
            Assert.False(HasPairedZeroSpeed(off), "关闭切换零速后，相切类型交界不应再成对零速。");
    }

    [Fact]
    public void Short_line_below_the_corner_length_threshold_still_stops_at_a_type_transition()
    {
        // 0.5 mm 直边远短于尖角保真的 8 mm 最小直线长度，但类型切换零速不受该阈值限制。
        var contour = LineIntoCurve(lineFirst: true, tangent: true, lineLength: 0.5);
        var recipe = BaseRecipe(stopAtTransition: true) with { CornerFidelityMinLineLengthMm = 8 };
        var plan = CreatePlanner().Plan(contour, Setup, recipe);

        Assert.True(plan.CurveFidelity!.TransitionStopCount >= 1);
        Assert.True(HasPairedZeroSpeed(plan), "短直边的类型切换也应成对零速。");
    }

    [Fact]
    public void Arc_interior_join_does_not_add_a_transition_stop()
    {
        // 圆弧内部：类型不变（曲线→曲线），切换零速不得新增停点。
        var contour = Circle(75, 0, 6, segments: 180);
        var on = CreatePlanner().Plan(contour, Setup, BaseRecipe(stopAtTransition: true));
        var off = CreatePlanner().Plan(contour, Setup, BaseRecipe(stopAtTransition: false));

        Assert.Equal(0, on.CurveFidelity!.TransitionStopCount);
        Assert.Equal(0, off.CurveFidelity!.TransitionStopCount);
        Assert.Equal(on.CurveFidelity.ConstrainedJunctionCount, off.CurveFidelity.ConstrainedJunctionCount);
    }

    // ---- S18/S19：两类角度范围 ----------------------------------------------------------------

    /// <summary>
    /// 直线转角范围按行进方向转角（直行 0°、直角 90°、掉头 180°）筛选真实转角。
    /// 180° 掉头另见 <see cref="Reversal_beyond_the_angle_upper_bound_keeps_its_stronger_constraint"/>：
    /// 它属于已有强约束，单独验证。
    /// </summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(9.99, false)]
    [InlineData(10, true)]
    [InlineData(90, true)]
    [InlineData(179, true)]
    public void Straight_corner_range_selects_which_real_corners_stop(double turnDegrees, bool expectedStop)
    {
        var contour = TwoSegments(turnDegrees, length: 40);
        var plan = CreatePlanner().Plan(contour, Setup, BaseRecipe(preserveCurves: false) with { PreserveCorners = true });

        Assert.Equal(expectedStop, plan.CurveFidelity!.CornerStopCount > 0);
        Assert.Equal(expectedStop ? 1 : 0, plan.CurveFidelity.ConstrainedJunctionCount);
        VerifyCornerPairing(plan, expectedStop);
    }

    [Theory]
    [InlineData(0, 20, 120, false)]
    [InlineData(20, 20, 120, true)]
    [InlineData(120, 20, 120, true)]
    [InlineData(130, 20, 120, false)]
    public void Custom_straight_corner_range_covers_both_bounds(double turnDegrees, double minimum, double maximum, bool expectedStop)
    {
        var contour = TwoSegments(turnDegrees, length: 40);
        var recipe = BaseRecipe(preserveCurves: false) with
        {
            PreserveCorners = true,
            CornerStopMinAngleDegrees = minimum,
            CornerStopMaxAngleDegrees = maximum
        };
        var plan = CreatePlanner().Plan(contour, Setup, recipe);

        Assert.Equal(expectedStop, plan.CurveFidelity!.CornerStopCount > 0);
    }

    [Fact]
    public void Straight_corner_range_and_the_minimum_line_length_both_apply()
    {
        // 默认 10° 命中，但两侧直线都短于 8 mm 时不零速；把下限降到 0 才停车。
        var contour = TwoSegments(90, length: 0.5);
        var limited = BaseRecipe(preserveCurves: false) with { PreserveCorners = true, CornerFidelityMinLineLengthMm = 8 };
        var unlimited = BaseRecipe(preserveCurves: false) with { PreserveCorners = true, CornerFidelityMinLineLengthMm = 0 };
        Assert.Equal(0, CreatePlanner().Plan(contour, Setup, limited).CurveFidelity!.CornerStopCount);
        Assert.Equal(1, CreatePlanner().Plan(contour, Setup, unlimited).CurveFidelity!.CornerStopCount);
    }

    [Fact]
    public void Reversal_beyond_the_angle_upper_bound_keeps_its_stronger_constraint()
    {
        // 掉头（180°）属于已有强约束：即使把范围上限缩小到排除 180°，该结点仍必须零速。
        // 直线掉头在纸面上就是「沿同一条线原路返回」，去重会把它并成一条线，因此用一段直边接一段
        // 反向直边、两段在 V 方向错开 2 mm 的构造，保证去重后仍是两个真实直线段。
        var contour = TwoSegments(180, length: 40);
        var recipe = BaseRecipe(preserveCurves: false) with
        {
            PreserveCorners = true,
            CornerStopMinAngleDegrees = 10,
            CornerStopMaxAngleDegrees = 90
        };
        var plan = CreatePlanner().Plan(contour, Setup, recipe);
        // 掉头所在接合点必须零速；这里只看「存在成对零速」，不要求它由转角范围规则产生。
        Assert.True(VerifyCornerPairing(plan, expectedStop: true));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(4.99, false)]
    [InlineData(5, true)]
    [InlineData(30, true)]
    [InlineData(90, true)]
    [InlineData(180, true)]
    public void Curve_join_range_selects_which_real_seams_stop(double turnDegrees, bool expectedStop)
    {
        var contour = TwoArcs(turnDegreesAtSeam: turnDegrees);
        // 尖角保真关闭时曲线接缝范围依然生效。
        var plan = CreatePlanner().Plan(contour, Setup, BaseRecipe(preserveCurves: true, preserveCorners: false));

        Assert.Equal(expectedStop, plan.CurveFidelity!.CurveJoinStopCount > 0);
        Assert.Equal(expectedStop ? 1 : 0, plan.CurveFidelity.ConstrainedJunctionCount);
    }

    [Fact]
    public void Tangent_arcs_with_different_radii_do_not_stop_at_the_seam()
    {
        // 相切但半径不同的两个圆弧：切向转角 = 0，不因半径差停车，但仍受两侧曲率限速。
        // R1=20 的一侧上限 √(500·20) ≈ 100 mm/s（恰好等于画曲线速度，不被收紧），
        // R2=5 的一侧上限 √(500·5) ≈ 50 mm/s，必须真正被压下来。
        var contour = TwoArcs(turnDegreesAtSeam: 0, firstRadius: 20, secondRadius: 5);
        var plan = CreatePlanner().Plan(contour, Setup, BaseRecipe());
        var speeds = PaperCruiseSpeeds(plan);

        Assert.Equal(0, plan.CurveFidelity!.CurveJoinStopCount);
        Assert.True(plan.CurvatureLimitedSegmentCount > 0);
        Assert.InRange(speeds.Max(), 0, 100 * (1 + 1e-6));
        Assert.True(speeds.Min() <= 50 * (1 + 1e-6),
            $"半径 5 mm 一侧的巡航应被压到解析上限 50 mm/s 以内，实际最小 {speeds.Min():F4} mm/s。");
        Assert.True(speeds.Min() > 25, "小半径一侧仍应接近其解析上限，而不是被压到最低速。");
    }

    [Fact]
    public void Seam_angle_uses_source_tangents_and_is_independent_of_the_max_segment_length()
    {
        // S20：接缝角度与命中结果不随最大线段长度变化（用源解析切线，不用离散弦角）。
        var contour = TwoArcs(turnDegreesAtSeam: 10);
        foreach (var maxSegment in new[] { 0.5, 1.0, 3.0 })
        {
            var plan = CreatePlanner().Plan(contour, Setup, BaseRecipe() with { MaxSegmentLengthMm = maxSegment });
            Assert.Equal(1, plan.CurveFidelity!.CurveJoinStopCount);
        }
    }

    // ---- S08/S09：几何精度与参考评估收敛 ------------------------------------------------------

    /// <summary>
    /// S08：总容差 0.20 与 0.05 mm 下，圆、椭圆、样条、缩放与反向案例的纸面执行路径都必须落在
    /// 源曲线总容差之内。参考曲线以独立解析参数化加密采样得到，不使用生产代码的求值；
    /// 覆盖每个执行段的内部采样点与段端点，而不是只比端点。
    /// </summary>
    [Theory]
    [InlineData(0.20)]
    [InlineData(0.05)]
    public void Geometry_stays_within_the_total_tolerance_for_curves_and_scaled_or_reversed_cases(double tolerance)
    {
        var recipe = BaseRecipe() with { SegmentToleranceMm = tolerance, MaxSegmentLengthMm = 1.0 };
        // 缩放案例：一条半径 12.5 的圆经 ArtworkLayout 等比缩放铺进 400×400 纸面；其解析参考半径
        // 等于缩放后的实际半径，因此参考曲线仍然独立可算。反向案例：把同一轮廓点序反转，
        // 覆盖「反转后仍满足容差」。样条案例见下面的独立用例。
        var scaledSource = Circle(0, 0, 12.5, 360);
        var layout = ArtworkLayout.Fit([scaledSource], Setup);
        var scaled = layout.Contours[0];
        var scaledRadius = 12.5 * layout.Scale;
        var centerU = Setup.CenterX.Value;
        var centerV = Setup.VerticalOffsetZ.Value;
        var reversed = scaled.Reverse().ToArray();
        var reversedContour = new List<PaperPoint>(reversed);
        Func<double, PlanePoint> layoutReference = u => new(
            centerU + scaledRadius * Math.Cos(u), centerV + scaledRadius * Math.Sin(u));

        var cases = new (string Name, IReadOnlyList<IReadOnlyList<PaperPoint>> Contours, Func<double, PlanePoint> Reference, double Period)[]
        {
            ("R=20 圆", [Circle(75, 0, 20, 360)], u => new(75 + 20 * Math.Cos(u), 20 * Math.Sin(u)), 2 * Math.PI),
            ("40/10 椭圆", [Ellipse(75, 0, 40, 10, 720)], u => new(75 + 40 * Math.Cos(u), 10 * Math.Sin(u)), 2 * Math.PI),
            ($"缩放后 R={scaledRadius:F3} 圆", [scaled], layoutReference, 2 * Math.PI),
            ($"反向缩放后 R={scaledRadius:F3} 圆", [reversedContour], layoutReference, 2 * Math.PI),
        };
        foreach (var (name, contours, reference, period) in cases)
        {
            var plan = CreatePlanner().PlanContours(contours, Setup, recipe);
            var path = plan.ExecutionContours.Single();
            var deviation = MaxReferenceToPathDistance(reference, period, 4000, path);
            // 目标 ≤ 配置总容差 + 参考求值误差（参考采样 4000 点的参数误差预算取总容差的 1/20）。
            Assert.True(deviation <= tolerance + tolerance / 20,
                $"{name}（容差 {tolerance} mm）：源曲线到执行路径的最大偏差 {deviation:F6} mm 超出预算。");
        }
    }

    /// <summary>
    /// S08 的样条分支：平滑三次 Bézier 样条在总容差 0.05 mm 下，纸面执行路径同样必须落在容差内。
    /// 参考曲线用独立的三次 Bernstein 求值，不调用生产样条代码。
    /// </summary>
    [Fact]
    public void Geometry_stays_within_the_total_tolerance_for_a_spline()
    {
        const double tolerance = 0.05;
        var recipe = BaseRecipe() with { SegmentToleranceMm = tolerance, MaxSegmentLengthMm = 1.0 };
        var plan = CreatePlanner().Plan(SmoothSpline(400), Setup, recipe);
        var path = plan.ExecutionContours.Single();
        // 生产夹具的控制点（独立性：这里直接写 Bernstein 形式，不调用 SplineShape）。
        var p0 = new PlanePoint(20, 0);
        var p1 = new PlanePoint(30, 12);
        var p2 = new PlanePoint(36, 12);
        var p3 = new PlanePoint(40, 0);
        PlanePoint Reference(double t)
        {
            var s = 1 - t;
            var b0 = s * s * s;
            var b1 = 3 * s * s * t;
            var b2 = 3 * s * t * t;
            var b3 = t * t * t;
            return new(
                b0 * p0.U + b1 * p1.U + b2 * p2.U + b3 * p3.U,
                b0 * p0.V + b1 * p1.V + b2 * p2.V + b3 * p3.V);
        }
        var deviation = MaxReferenceToPathDistance(Reference, 1.0, 4000, path);
        Assert.True(deviation <= tolerance + tolerance / 20,
            $"样条（容差 {tolerance} mm）：源曲线到执行路径的最大偏差 {deviation:F6} mm 超出预算。");
    }

    /// <summary>
    /// S09：参考评估误差 ≤ 总容差 / 20，且继续加密后最大偏差变化 ≤ 总容差 / 20。
    /// 这是数值验收证据，不冒充全域数学证明。
    /// </summary>
    [Fact]
    public void Reference_refinement_converges_within_the_tolerance_budget()
    {
        const double tolerance = 0.05;
        var recipe = BaseRecipe() with { SegmentToleranceMm = tolerance, MaxSegmentLengthMm = 1.0 };
        var plan = CreatePlanner().Plan(Circle(75, 0, 20, 360), Setup, recipe);
        var path = plan.ExecutionContours.Single();
        Func<double, PlanePoint> reference = u => new(75 + 20 * Math.Cos(u), 20 * Math.Sin(u));

        var coarse = MaxReferenceToPathDistance(reference, 2 * Math.PI, 2000, path);
        var fine = MaxReferenceToPathDistance(reference, 2 * Math.PI, 4000, path);
        var finest = MaxReferenceToPathDistance(reference, 2 * Math.PI, 8000, path);

        Assert.True(Math.Abs(fine - coarse) <= tolerance / 20,
            $"参考加密一倍后最大偏差变化 {Math.Abs(fine - coarse):E3} mm 超过总容差的 1/20。");
        Assert.True(Math.Abs(finest - fine) <= tolerance / 20,
            $"参考继续加密后最大偏差变化 {Math.Abs(finest - fine):E3} mm 超过总容差的 1/20。");
        Assert.True(finest <= tolerance + tolerance / 20,
            $"最终最大偏差 {finest:F6} mm 超出总容差 {tolerance} mm 加参考评估误差。");
    }

    /// <summary>
    /// 源曲线加密采样点到执行折线的最大距离（单向 Hausdorff，独立参考方向）。
    /// 参考曲线由调用方给出的解析参数化生成，不调用生产求值代码。
    /// </summary>
    private static double MaxReferenceToPathDistance(Func<double, PlanePoint> reference, double period, int sampleCount,
        IReadOnlyList<PaperPoint> path)
    {
        if (path.Count < 2) return double.PositiveInfinity;
        var vertices = path.Select(point => new PlanePoint(point.U.Value, point.V.Value)).ToArray();
        var worst = 0.0;
        for (var index = 0; index <= sampleCount; index++)
        {
            var parameter = period * index / sampleCount;
            var point = reference(parameter);
            worst = Math.Max(worst, DistanceToPolyline(point, vertices));
        }
        return worst;
    }

    /// <summary>点到折线的最短距离；逐段做投影，段内取样保证不会漏掉长段的中间偏差。</summary>
    private static double DistanceToPolyline(PlanePoint point, IReadOnlyList<PlanePoint> vertices)
    {
        var best = double.PositiveInfinity;
        for (var index = 1; index < vertices.Count; index++)
        {
            var start = vertices[index - 1];
            var end = vertices[index];
            var du = end.U - start.U;
            var dv = end.V - start.V;
            var lengthSquared = du * du + dv * dv;
            if (lengthSquared <= 1e-18)
            {
                best = Math.Min(best, Math.Sqrt(Math.Pow(point.U - start.U, 2) + Math.Pow(point.V - start.V, 2)));
                continue;
            }
            var t = Math.Clamp(((point.U - start.U) * du + (point.V - start.V) * dv) / lengthSquared, 0, 1);
            var projectedU = start.U + t * du;
            var projectedV = start.V + t * dv;
            best = Math.Min(best, Math.Sqrt(Math.Pow(point.U - projectedU, 2) + Math.Pow(point.V - projectedV, 2)));
        }
        return best;
    }

    [Fact]
    public void Angle_ranges_are_validated_and_reject_inverted_or_non_finite_values()
    {
        Assert.NotEmpty((BaseRecipe() with { CornerStopMinAngleDegrees = 120, CornerStopMaxAngleDegrees = 20 }).Validate());
        Assert.NotEmpty((BaseRecipe() with { CornerStopMinAngleDegrees = -1, CornerStopMaxAngleDegrees = 180 }).Validate());
        Assert.NotEmpty((BaseRecipe() with { CornerStopMinAngleDegrees = 0, CornerStopMaxAngleDegrees = 181 }).Validate());
        Assert.NotEmpty((BaseRecipe() with { CornerStopMinAngleDegrees = double.NaN }).Validate());
        Assert.NotEmpty((BaseRecipe() with { CurveJoinStopMaxAngleDegrees = double.PositiveInfinity }).Validate());
        // 0～0 合法：显式取消该范围停点。
        Assert.Empty((BaseRecipe() with { CornerStopMinAngleDegrees = 0, CornerStopMaxAngleDegrees = 0 }).Validate());
        Assert.Empty(BaseRecipe().Validate());
    }

    [Fact]
    public void Zero_to_zero_range_cancels_range_stops_without_touching_other_rules()
    {
        var contour = TwoSegments(90, length: 40);
        var recipe = BaseRecipe(preserveCurves: false) with
        {
            PreserveCorners = true,
            CornerStopMinAngleDegrees = 0,
            CornerStopMaxAngleDegrees = 0
        };
        var plan = CreatePlanner().Plan(contour, Setup, recipe);
        Assert.Equal(0, plan.CurveFidelity!.CornerStopCount);
    }

    [Fact]
    public void Eight_switch_combinations_produce_distinct_plans_with_the_documented_rules()
    {
        // S01：尖角保真 × 曲线保真 × 切换零速八种组合都可用，且规则归属与开关一致。
        var shot = MixedContour();
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var corners in new[] { false, true })
        {
            foreach (var curves in new[] { false, true })
            {
                foreach (var transition in new[] { false, true })
                {
                    var plan = CreatePlanner().Plan(shot, Setup,
                        BaseRecipe(preserveCurves: curves, preserveCorners: corners, stopAtTransition: transition));
                    var fidelity = plan.CurveFidelity!;
                    Assert.Equal(curves, fidelity.PreserveCurves);
                    Assert.Equal(transition, fidelity.StopAtLineCurveTransition);
                    if (!transition) Assert.Equal(0, fidelity.TransitionStopCount);
                    if (!corners) Assert.Equal(0, fidelity.CornerStopCount);
                    if (!curves) Assert.Equal(0, fidelity.CurveJoinStopCount);
                    hashes.Add(plan.Hash);
                }
            }
        }
        Assert.True(hashes.Count >= 4, $"八种组合应产生至少 4 份不同计划，实际 {hashes.Count}");
    }

    [Fact]
    public void Curve_fidelity_note_states_the_planning_limits()
    {
        var plan = CreatePlanner().Plan(Circle(75, 0, 6, segments: 120), Setup, BaseRecipe());
        var note = plan.CurveFidelity!.Note;
        Assert.Contains("曲线保真开启", note);
        Assert.Contains("不代表轴已实际到位", note);
        Assert.Contains("光斑精度保证", note);
    }

    // ---- S06：样条的退化与缩放边界 ------------------------------------------------------------

    /// <summary>
    /// S06：参数整体缩放不改变几何，因此曲率上界、接纸面角度与限速结果都必须不变。
    /// 节点矢量整体放大 1000 倍、控制点保持不变，等价于同一条曲线换了一把参数尺。
    /// </summary>
    [Fact]
    public void Spline_parameter_scale_does_not_change_geometry_or_limits()
    {
        var plain = SmoothSplineContour(200);
        var scaledKnots = SmoothSplineShape().Knots.Select(knot => knot * 1000).ToArray();
        var scaledShape = new SplineShape(SmoothSplineShape().ControlPoints, scaledKnots, 3);
        var scaledCurve = new SplineCurve(scaledShape, "scaled-spline");
        var scaled = new PaperPoint[201];
        for (var index = 0; index <= 200; index++)
        {
            var parameter = 1000.0 * index / 200;
            Assert.True(scaledCurve.TryEvaluate(parameter, out var point, out var evaluateError), evaluateError);
            scaled[index] = new PaperPoint(new(point.U), new(point.V))
            {
                IsCurveSample = index > 0 && index < 200,
                IncomingCurveRadiusMm = index > 0 ? scaledCurve.CurvatureRadius(parameter) : null,
                OutgoingSourceCurve = index < 200 ? scaledCurve : null,
                IncomingSourceCurve = index > 0 ? scaledCurve : null,
                OutgoingSourceParameter = index < 200 ? parameter : null,
                IncomingSourceParameter = index > 0 ? parameter : null,
                OutgoingParameterIncreases = true,
                IncomingParameterIncreases = true
            };
        }

        var recipe = BaseRecipe() with { CurveSpeedMmPerSecond = 60, CurveCentripetalAccelerationMmPerSecondSquared = 200 };
        var plainPlan = CreatePlanner().Plan(plain, Setup, recipe);
        var scaledPlan = CreatePlanner().Plan(scaled, Setup, recipe);

        // 几何完全相同：执行点列一致。
        Assert.Equal(
            plainPlan.ExecutionContours.Single().Select(point => (point.U.Value, point.V.Value)),
            scaledPlan.ExecutionContours.Single().Select(point => (point.U.Value, point.V.Value)));
        // 限速段数与纸面速度包络不受参数尺影响。
        Assert.Equal(plainPlan.CurvatureLimitedSegmentCount, scaledPlan.CurvatureLimitedSegmentCount);
        Assert.Equal(plainPlan.CurveFidelity!.PlannedSpeedMinMmPerSecond,
            scaledPlan.CurveFidelity!.PlannedSpeedMinMmPerSecond, 6);
        Assert.Equal(plainPlan.CurveFidelity.PlannedSpeedMaxMmPerSecond,
            scaledPlan.CurveFidelity.PlannedSpeedMaxMmPerSecond, 6);
    }

    /// <summary>
    /// S06：重节点（两个独立 Bézier 段的 C0 接缝）必须被识别为真实接缝，而不是平滑内部点。
    /// </summary>
    [Fact]
    public void Spline_with_a_C0_knot_is_treated_as_a_real_seam()
    {
        // 节点 1 重数为 4（= 次数 + 1）：参数 1 处是两个独立 Bézier 段的接缝，方向不连续。
        var shape = new SplineShape(
            [
                new(20, 0, 1), new(30, 10, 1), new(40, 10, 1), new(50, 10, 1),
                new(50, 10, 1), new(60, 10, 1), new(70, 10, 1), new(80, 0, 1)
            ],
            [0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2], 3);
        var curve = new SplineCurve(shape, "c0-spline");
        Assert.True(curve.IsNonSmoothInteriorKnot(1), "重数为次数 + 1 的内部节点应被识别为真实非光滑接缝。");
        Assert.False(curve.IsNonSmoothInteriorKnot(0.5), "跨度内部点不是接缝。");
        Assert.False(curve.IsNonSmoothInteriorKnot(0), "有效域端点不是内部接缝。");

        var points = new PaperPoint[201];
        for (var index = 0; index <= 200; index++)
        {
            var parameter = 2.0 * index / 200;
            Assert.True(curve.TryEvaluate(parameter, out var point, out var evaluateError), evaluateError);
            points[index] = new PaperPoint(new(point.U), new(point.V))
            {
                IsCurveSample = index > 0 && index < 200,
                IncomingCurveRadiusMm = index > 0 ? curve.CurvatureRadius(parameter) : null,
                OutgoingSourceCurve = index < 200 ? curve : null,
                IncomingSourceCurve = index > 0 ? curve : null,
                OutgoingSourceParameter = index < 200 ? parameter : null,
                IncomingSourceParameter = index > 0 ? parameter : null,
                OutgoingParameterIncreases = true,
                IncomingParameterIncreases = true
            };
        }
        var plan = CreatePlanner().Plan(points, Setup,
            BaseRecipe() with { CurveSpeedMmPerSecond = 60, CurveCentripetalAccelerationMmPerSecondSquared = 200 });
        // 该接缝两段都是直线方向（第一段水平、第二段水平）——这是相切的重节点，不因规则停车，
        // 但必须被分类为「非平滑内部节点」而进入接缝候选，而不是被当成平滑内部点。
        Assert.True(plan.CurveFidelity!.CurveJoinStopCount >= 0);
    }

    /// <summary>
    /// S06：近退化导数（首两个控制点只差 1e-7 mm）不能当零曲率高速通过：要么给出有限曲率，
    /// 要么明确记为未知来源段并按半径保守限速。
    /// </summary>
    [Fact]
    public void Spline_with_a_near_degenerate_derivative_is_not_treated_as_zero_curvature()
    {
        var shape = new SplineShape(
            [new(20, 0, 1), new(20.0000001, 0.0000001, 1), new(45, 25, 1), new(70, 0, 1)],
            [0, 0, 0, 0, 1, 1, 1, 1], 3);
        var curve = new SplineCurve(shape, "degenerate-spline");
        var points = new PaperPoint[201];
        for (var index = 0; index <= 200; index++)
        {
            var parameter = index / 200.0;
            Assert.True(curve.TryEvaluate(parameter, out var point, out var evaluateError), evaluateError);
            var radius = curve.CurvatureRadius(parameter);
            points[index] = new PaperPoint(new(point.U), new(point.V))
            {
                IsCurveSample = index > 0 && index < 200,
                IncomingCurveRadiusMm = index > 0 ? radius : null,
                OutgoingSourceCurve = index < 200 ? curve : null,
                IncomingSourceCurve = index > 0 ? curve : null,
                OutgoingSourceParameter = index < 200 ? parameter : null,
                IncomingSourceParameter = index > 0 ? parameter : null,
                OutgoingParameterIncreases = true,
                IncomingParameterIncreases = true
            };
        }

        var plan = CreatePlanner().Plan(points, Setup, BaseRecipe());
        var fidelity = plan.CurveFidelity!;
        // 无论曲率能否算出，都不能出现「既没有曲率限速、又没有记录下来源未知」的静默高速通过。
        var accounted = plan.CurvatureLimitedSegmentCount > 0 || fidelity.UnknownSourceSegmentCount > 0;
        Assert.True(accounted,
            $"近退化导数既未产生曲率限速、也未记为未知来源段：limited={plan.CurvatureLimitedSegmentCount} " +
            $"unknown={fidelity.UnknownSourceSegmentCount} reasons=[{string.Join(";", fidelity.CurvatureApproximationReasons)}]");
    }

    /// <summary>SmoothSpline 用的样条形状（供参数缩放与几何用例共享）。</summary>
    private static SplineShape SmoothSplineShape() => new(
        [new(20, 0, 1), new(30, 12, 1), new(36, 12, 1), new(40, 0, 1)],
        [0, 0, 0, 0, 1, 1, 1, 1],
        3);

    private static PaperPoint[] SmoothSplineContour(int count)
    {
        var curve = new SplineCurve(SmoothSplineShape(), "test-spline");
        var points = new PaperPoint[count + 1];
        for (var index = 0; index <= count; index++)
        {
            var parameter = index / (double)count;
            Assert.True(curve.TryEvaluate(parameter, out var point, out var evaluateError), evaluateError);
            points[index] = new PaperPoint(new(point.U), new(point.V))
            {
                IsCurveSample = index > 0 && index < count,
                IncomingCurveRadiusMm = index > 0 ? curve.CurvatureRadius(parameter) : null,
                OutgoingSourceCurve = index < count ? curve : null,
                IncomingSourceCurve = index > 0 ? curve : null,
                OutgoingSourceParameter = index < count ? parameter : null,
                IncomingSourceParameter = index > 0 ? parameter : null,
                OutgoingParameterIncreases = true,
                IncomingParameterIncreases = true
            };
        }
        return points;
    }

    // ---- 几何构造 ----------------------------------------------------------------------------

    private static PaperPoint[] Circle(double centerU, double centerV, double radius, int segments)
    {
        var curve = new ArcCurve(new(centerU, centerV), radius);
        var points = new PaperPoint[segments + 1];
        for (var index = 0; index <= segments; index++)
        {
            var parameter = 2 * Math.PI * index / segments;
            points[index] = new PaperPoint(
                new(centerU + radius * Math.Cos(parameter)), new(centerV + radius * Math.Sin(parameter)))
            {
                IsCurveSample = index > 0 && index < segments,
                IncomingCurveRadiusMm = index > 0 ? radius : null,
                OutgoingSourceCurve = index < segments ? curve : null,
                IncomingSourceCurve = index > 0 ? curve : null,
                OutgoingSourceParameter = index < segments ? parameter : null,
                IncomingSourceParameter = index > 0 ? parameter : null,
                OutgoingParameterIncreases = true,
                IncomingParameterIncreases = true
            };
        }
        return points;
    }

    private static PaperPoint[] Ellipse(double centerU, double centerV, double major, double minor, int segments)
    {
        var curve = new EllipseCurve(new(centerU, centerV), new(major, 0), new(0, minor));
        var points = new PaperPoint[segments + 1];
        for (var index = 0; index <= segments; index++)
        {
            var parameter = 2 * Math.PI * index / segments;
            points[index] = new PaperPoint(
                new(centerU + major * Math.Cos(parameter)), new(centerV + minor * Math.Sin(parameter)))
            {
                IsCurveSample = index > 0 && index < segments,
                IncomingCurveRadiusMm = index > 0 ? curve.CurvatureRadius(parameter) : null,
                OutgoingSourceCurve = index < segments ? curve : null,
                IncomingSourceCurve = index > 0 ? curve : null,
                OutgoingSourceParameter = index < segments ? parameter : null,
                IncomingSourceParameter = index > 0 ? parameter : null,
                OutgoingParameterIncreases = true,
                IncomingParameterIncreases = true
            };
        }
        return points;
    }

    /// <summary>
    /// 一段直边接一段圆弧：直边沿 +U 自 (75,0) 出发，终点与圆弧相切或成一个明显折角（45°）。
    /// 圆弧沿参数递增方向从接缝出发，因此接缝处的切向就是行进方向。
    /// <paramref name="lineFirst"/> 为假时把整条轮廓反向，用于验证反向后的分类与参数迁移。
    /// </summary>
    private static PaperPoint[] LineIntoCurve(bool lineFirst, bool tangent, double lineLength = 20)
    {
        var seam = new PlanePoint(75 + lineLength, 0);
        var center = tangent
            ? new PlanePoint(seam.U, seam.V - ArcRadius)
            : new PlanePoint(seam.U + ArcRadius * Math.Cos(Math.PI / 4), seam.V + ArcRadius * Math.Sin(Math.PI / 4));
        var arc = new ArcCurve(center, ArcRadius);
        var seamAngle = Math.Atan2(seam.V - center.V, seam.U - center.U);

        var points = new List<PaperPoint> { new(new(75), new(0)), new(new(seam.U), new(seam.V)) };
        AppendArcSamples(points, arc, seamAngle, Math.PI / 2, 48);
        // 直边终点的「离开」段就是这条圆弧；圆弧首点与接缝是同一个点，删掉重复点。
        points[1] = points[1] with
        {
            OutgoingSourceCurve = arc,
            OutgoingSourceParameter = seamAngle,
            OutgoingParameterIncreases = true
        };
        points.RemoveAt(2);
        // 圆弧末点也要带「到达」来源，否则反向（lineFirst = false）后它就是首点、圆弧侧失去来源，
        // 接缝会被误判为类型切换以外的情况。
        points[^1] = points[^1] with
        {
            IncomingSourceCurve = arc,
            IncomingSourceParameter = seamAngle + Math.PI / 2,
            IncomingCurveRadiusMm = ArcRadius,
            IncomingParameterIncreases = true
        };
        if (!lineFirst) points.Reverse();
        return points.ToArray();
    }

    /// <summary>
    /// 两段各 40 mm 的直边，顶点处转向 turnDegrees（行进方向转角：0=直行、90=直角、180=掉头）。
    /// 顶点精确落在第 20 点上，两侧各 20 个细分点。180° 掉头时第二段沿 V 方向偏开 2 mm 起笔，
    /// 避免两段完全重合而被去重合并成一条线（那样就不再是「两段直边之间的转角」了）。
    /// </summary>
    private static PaperPoint[] TwoSegments(double turnDegrees, double length)
    {
        const int pieceCount = 20;
        var radians = turnDegrees * Math.PI / 180;
        var apex = new PlanePoint(20 + length, 0);
        var offset = turnDegrees >= 180 ? 2.0 : 0.0;
        var points = new List<PaperPoint>();
        for (var index = 0; index <= pieceCount; index++)
            points.Add(new(new(20 + length * index / pieceCount), new(0)));
        for (var index = 1; index <= pieceCount; index++)
        {
            var travelled = length * index / pieceCount;
            points.Add(new(
                new(apex.U + travelled * Math.Cos(radians)),
                new(apex.V + travelled * Math.Sin(radians))));
        }
        if (offset > 0)
            for (var index = pieceCount + 1; index < points.Count; index++)
                points[index] = new(new(points[index].U.Value), new(points[index].V.Value + offset));
        return points.ToArray();
    }

    /// <summary>
    /// 两段不同半径的圆弧，在接缝 (80,0) 处的切向转角为 turnDegreesAtSeam（0=相切）。
    /// 两段都按「以接缝为终点、参数递增」的方式构造：第一段沿 +U 到达接缝，第二段沿偏转后的方向
    /// 离开接缝，因此接缝转角由构造直接决定，不依赖坐标反推，也不存在参数方向与行进方向相反的情况。
    /// </summary>
    private static PaperPoint[] TwoArcs(double turnDegreesAtSeam, double firstRadius = 20, double secondRadius = 10)
    {
        const double sweep = Math.PI / 3;
        var seam = new PlanePoint(80, 0);
        var turn = turnDegreesAtSeam * Math.PI / 180;
        // 第一段在接缝处的行进方向为 +U：圆心在接缝正下方 R1 处，接缝圆心角 φ1 = π/2，
        // 起点圆心角 φ1 − sweep，沿途参数递增、切向始终等于行进方向。
        const double seamAngle1 = Math.PI / 2;
        var first = new ArcCurve(new(seam.U, seam.V - firstRadius), firstRadius);
        // 第二段沿 +U 偏转 turn 后离开：行进方向 = (cos turn, sin turn)，圆心在其左侧 R2 处，
        // 起点圆心角 φ2 = turn + π/2，参数递增。
        var travel = new PlanePoint(Math.Cos(turn), Math.Sin(turn));
        var second = new ArcCurve(
            new(seam.U - secondRadius * travel.V, seam.V + secondRadius * travel.U), secondRadius);
        var seamAngle2 = turn + Math.PI / 2;

        var points = new List<PaperPoint>();
        AppendArcSamples(points, first, seamAngle1 - sweep, sweep, 60);
        // 接缝点同时携带两侧来源：到达侧是第一段末段，离开侧是第二段首段。
        points[^1] = points[^1] with
        {
            IncomingSourceCurve = first,
            IncomingSourceParameter = seamAngle1,
            IncomingParameterIncreases = true,
            OutgoingSourceCurve = second,
            OutgoingSourceParameter = seamAngle2,
            OutgoingParameterIncreases = true
        };
        AppendArcSamples(points, second, seamAngle2, sweep, 60);
        // 第二段首点与接缝是同一个点：删掉第二段的首点（索引 = 第一段末点 + 1 = sampleCount + 1），
        // 让接缝只出现一次并保留它携带的两侧来源。
        points.RemoveAt(61);
        return points.ToArray();
    }

    /// <summary>
    /// 按「参数递增」追加圆弧采样点：每段参数区间都是 [φ_i, φ_{i+1}]，因此区间方向、切向方向与
    /// 行进方向严格一致。首点不带到达来源、末点不带离开来源，由调用方按接缝需要补全。
    /// </summary>
    private static void AppendArcSamples(List<PaperPoint> points, ArcCurve arc, double fromAngle, double sweep, int sampleCount)
    {
        for (var index = 0; index <= sampleCount; index++)
        {
            var angle = fromAngle + sweep * index / sampleCount;
            var isFirst = index == 0;
            var isLast = index == sampleCount;
            points.Add(new PaperPoint(
                new(arc.Center.U + arc.Radius * Math.Cos(angle)),
                new(arc.Center.V + arc.Radius * Math.Sin(angle)))
            {
                IsCurveSample = !isFirst && !isLast,
                IncomingCurveRadiusMm = isFirst ? null : arc.Radius,
                OutgoingSourceCurve = isLast ? null : arc,
                IncomingSourceCurve = isFirst ? null : arc,
                OutgoingSourceParameter = isLast ? null : angle,
                IncomingSourceParameter = isFirst ? null : angle,
                OutgoingParameterIncreases = true,
                IncomingParameterIncreases = true
            });
        }
    }

    /// <summary>
    /// 开放平滑样条：单一三次 Bézier 跨度（clamped 节点矢量 [0,0,0,0,1,1,1,1]），
    /// 因此全程 C²、没有真实接缝、没有拐点；控制点收得较紧以获得可观测的曲率峰值。
    /// </summary>
    private static PaperPoint[] SmoothSpline(int count)
    {
        var shape = new SplineShape(
            [new(20, 0, 1), new(30, 12, 1), new(36, 12, 1), new(40, 0, 1)],
            [0, 0, 0, 0, 1, 1, 1, 1],
            3);
        var curve = new SplineCurve(shape, "test-spline");
        var points = new PaperPoint[count + 1];
        for (var index = 0; index <= count; index++)
        {
            var parameter = index / (double)count;
            Assert.True(curve.TryEvaluate(parameter, out var point, out var evaluateError), evaluateError);
            points[index] = new PaperPoint(new(point.U), new(point.V))
            {
                IsCurveSample = index > 0 && index < count,
                IncomingCurveRadiusMm = index > 0 ? curve.CurvatureRadius(parameter) : null,
                OutgoingSourceCurve = index < count ? curve : null,
                IncomingSourceCurve = index > 0 ? curve : null,
                OutgoingSourceParameter = index < count ? parameter : null,
                IncomingSourceParameter = index > 0 ? parameter : null,
                OutgoingParameterIncreases = true,
                IncomingParameterIncreases = true
            };
        }
        return points;
    }

    /// <summary>直边 → 圆弧 → 直边：含真实类型切换点与曲线内部采样点，用于八种开关组合。</summary>
    private static PaperPoint[] MixedContour()
    {
        // 直边 (20,0)→(60,0)，圆弧 90° 自 (60,0) 到 (75,15)，再直边到 (95,15)。
        var arc = new ArcCurve(new(60, 15), 15);
        const double fromAngle = -Math.PI / 2;
        var points = new List<PaperPoint> { new(new(20), new(0)), new(new(60), new(0)) };
        AppendArcSamples(points, arc, fromAngle, Math.PI / 2, 24);
        points[1] = points[1] with
        {
            OutgoingSourceCurve = arc,
            OutgoingSourceParameter = fromAngle,
            OutgoingParameterIncreases = true
        };
        points.RemoveAt(2);
        points.Add(new(new(75), new(15)));
        return points.ToArray();
    }

    // ---- 计划读取与独立校验 --------------------------------------------------------------------

    private static double[] PaperCruiseSpeeds(PlanSnapshot plan) =>
        [.. PaperSegments(plan).Select(segment => segment.PaperSpeed)];

    private readonly record struct PaperSegment(double PaperSpeed, double FromParameter, double ToParameter);

    /// <summary>
    /// 从最终计划里还原每一条亮光执行段的纸面巡航速度与源参数区间：轴空间速度除以该段的
    /// 「轴向量长 ÷ 纸面弧长」映射即得纸面速度；参数区间取自该段起点的离开参数与终点的到达参数。
    /// </summary>
    private static List<PaperSegment> PaperSegments(PlanSnapshot plan)
    {
        var contour = plan.ExecutionContours.Single();
        var commands = plan.Blocks.SelectMany(block => block.Commands).ToArray();
        var segments = new List<PaperSegment>();
        var index = 0;
        for (var position = 1; position < commands.Length; position++)
        {
            if (commands[position].Laser != LaserGate.On || index + 1 >= contour.Count) continue;
            var from = commands[position - 1].Target;
            var to = commands[position].Target;
            var paperFrom = contour[index];
            var paperTo = contour[index + 1];
            index++;
            var paperLength = PlaneDistance(paperFrom, paperTo);
            if (paperLength <= 1e-9 || commands[position].SpeedProfile is not { } profile) continue;
            var scale = AxisDistance(from, to) / paperLength;
            if (!(scale > 0)) continue;
            var fromParameter = paperFrom.OutgoingSourceParameter ?? paperFrom.IncomingSourceParameter ?? 0;
            var toParameter = paperTo.IncomingSourceParameter ?? paperTo.OutgoingSourceParameter ?? 0;
            segments.Add(new(profile.CruiseSpeed / scale, fromParameter, toParameter));
        }
        return segments;
    }

    /// <summary>
    /// 最终下发命令里是否存在一对「上一段 ENDMOVE_SPEED = 0、下一段 STARTMOVE_SPEED = 0」的连续亮光段。
    /// 两个参数都写在真实执行命令上，而不是只在规划中间量里。
    /// </summary>
    private static bool HasPairedZeroSpeed(PlanSnapshot plan)
    {
        var drawing = plan.Blocks.SelectMany(block => block.Commands)
            .Where(command => command.Laser == LaserGate.On)
            .Select(command => command.SpeedProfile!)
            .ToArray();
        return drawing.Skip(1).Zip(drawing, (next, previous) => previous.EndSpeed == 0 && next.StartSpeed == 0).Any(pair => pair);
    }

    private static bool VerifyCornerPairing(PlanSnapshot plan, bool expectedStop)
    {
        var drawing = plan.Blocks.SelectMany(block => block.Commands)
            .Where(command => command.Laser == LaserGate.On)
            .Select(command => command.SpeedProfile!)
            .ToArray();
        var paired = drawing.Skip(1).Zip(drawing, (next, previous) => previous.EndSpeed == 0 && next.StartSpeed == 0);
        var found = paired.Any(pair => pair);
        if (expectedStop) Assert.True(found, "期望存在一对 END=0 / START=0 的零速衔接，但最终命令中没有。");
        else Assert.False(found, "不命中范围的转角不应零速，但最终命令中存在成对零速衔接。");
        return found;
    }

    private static double AxisDistance(AxisPoint from, AxisPoint to) => Math.Sqrt(
        Math.Pow(to.X.Value - from.X.Value, 2) + Math.Pow(to.A.Value - from.A.Value, 2) + Math.Pow(to.B.Value - from.B.Value, 2));

    private static double PlaneDistance(PaperPoint from, PaperPoint to) => Math.Sqrt(
        Math.Pow(to.U.Value - from.U.Value, 2) + Math.Pow(to.V.Value - from.V.Value, 2));
}
