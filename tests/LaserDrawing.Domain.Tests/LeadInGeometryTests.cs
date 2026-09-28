using LaserDrawing.Domain;

namespace LaserDrawing.Domain.Tests;

/// <summary>
/// 关光引入的几何验收（方案第 7 节 A01–A07 的几何部分）：过渡点位于后续几何的反向延长线上，
/// 距离按纸面弧长计算，数值与独立解析基准核对。
/// </summary>
public sealed class LeadInGeometryTests
{
    private const double Tolerance = 1e-6;

    private static PaperPoint Point(double u, double v, SourceCurve? curve = null) =>
        new(new(u), new(v)) { OutgoingSourceCurve = curve, IncomingSourceCurve = curve };

    private static ArcCurve Circle(double radius = 10, double centerU = 0, double centerV = 0) =>
        new(new(centerU, centerV), radius);

    private static PaperPoint OnCircle(ArcCurve circle, double angle) => Point(
        circle.Center.U + circle.Radius * Math.Cos(angle),
        circle.Center.V + circle.Radius * Math.Sin(angle), circle);

    /// <summary>A01：直线笔划的反向延长线上取过渡点，不允许回到旧空走方向的取点方式。</summary>
    [Fact]
    public void Line_stroke_extends_its_own_first_segment()
    {
        var stroke = new[] { Point(10, 10), Point(30, 10) };
        var path = LeadInBuilder.Build(stroke, 5, .1);

        Assert.False(path.IsCurve);
        Assert.Equal(2, path.Samples.Count);
        Assert.Equal(5, path.TransitionPoint.U.Value, 9);
        Assert.Equal(10, path.TransitionPoint.V.Value, 9);
        Assert.Equal(5, path.LengthMm, 9);
        // 全部引入点在 y=10 上，且从 Q 到 P0 朝 +x 前进。
        Assert.All(path.Samples, sample => Assert.Equal(10, sample.Point.V.Value, 12));
        Assert.True(path.Samples[0].Point.U.Value < path.Samples[^1].Point.U.Value);
    }

    /// <summary>A01 反向：首段朝 −x 时过渡点在 +x 侧。</summary>
    [Fact]
    public void Line_stroke_honours_the_actual_first_segment_direction()
    {
        var path = LeadInBuilder.Build([Point(30, 10), Point(10, 10)], 5, .1);
        Assert.Equal(35, path.TransitionPoint.U.Value, 9);
        Assert.Equal(10, path.TransitionPoint.V.Value, 9);
    }

    /// <summary>前导重复点先按既有容差消除，再取第一条非零长度线段作为延长基准。</summary>
    [Fact]
    public void Leading_duplicate_points_do_not_change_the_extension()
    {
        var stroke = new[] { Point(10, 10), Point(10, 10), Point(30, 10) };
        var path = LeadInBuilder.Build(stroke, 5, .1);
        Assert.Equal(5, path.TransitionPoint.U.Value, 9);
    }

    /// <summary>A03：圆心 (0,0)、R=10、起点 (10,0)、逆时针、L=5 时 Q 的解析值。</summary>
    [Fact]
    public void Circle_stroke_extends_along_the_arc_not_the_chord()
    {
        var circle = Circle();
        var stroke = new[] { OnCircle(circle, 0), OnCircle(circle, 0.2), OnCircle(circle, 0.4) };
        var path = LeadInBuilder.Build(stroke, 5, .05);

        Assert.True(path.IsCurve);
        var expected = new PlanePoint(10 * Math.Cos(-0.5), 10 * Math.Sin(-0.5));
        Assert.Equal(expected.U, path.TransitionPoint.U.Value, 9);
        Assert.Equal(expected.V, path.TransitionPoint.V.Value, 9);
        Assert.Equal(5, path.LengthMm, 9);
        // 每个采样点都落在同一个圆上，且累计距离沿圆弧递增。
        foreach (var sample in path.Samples)
        {
            var distance = Math.Sqrt(sample.Point.U.Value * sample.Point.U.Value + sample.Point.V.Value * sample.Point.V.Value);
            Assert.Equal(10, distance, 9);
        }
        Assert.True(path.Samples.Count > 2);
        Assert.Equal(path.LengthMm, path.Samples[^1].DistanceFromStartMm, 9);
    }

    /// <summary>A04：顺时针且起点跨 2π 时方向正确；L 大于周长时按真实弧长绕多圈，不截断。</summary>
    [Fact]
    public void Circle_stroke_handles_clockwise_and_multi_turn_extensions()
    {
        var circle = Circle();
        // 顺时针笔划：0 → −0.2 → −0.4，起点取在 2π 附近。
        var stroke = new[] { OnCircle(circle, 2 * Math.PI), OnCircle(circle, 2 * Math.PI - 0.2),
            OnCircle(circle, 2 * Math.PI - 0.4) };
        var clockwise = LeadInBuilder.Build(stroke, 5, .05);
        var expectedClockwise = new PlanePoint(10 * Math.Cos(0.5), 10 * Math.Sin(0.5));
        Assert.Equal(expectedClockwise.U, clockwise.TransitionPoint.U.Value, 9);
        Assert.Equal(expectedClockwise.V, clockwise.TransitionPoint.V.Value, 9);

        // L = 1.2 周：必须生成完整的 1.2 周弧长，不改成弦线也不截断到一周。
        var multiTurn = LeadInBuilder.Build(stroke, 10 * 2 * Math.PI * 1.2, .05);
        var turnAngle = 2 * Math.PI + 2 * Math.PI * 1.2;
        var expectedTurns = new PlanePoint(10 * Math.Cos(turnAngle), 10 * Math.Sin(turnAngle));
        Assert.Equal(expectedTurns.U, multiTurn.TransitionPoint.U.Value, 8);
        Assert.Equal(expectedTurns.V, multiTurn.TransitionPoint.V.Value, 8);
        Assert.Equal(10 * 2 * Math.PI * 1.2, multiTurn.LengthMm, 6);
        Assert.True(multiTurn.Samples.Count > 50);
    }

    /// <summary>点数预算不足时明确失败，不静默截短距离。</summary>
    [Fact]
    public void Circle_stroke_that_exceeds_the_point_budget_fails_explicitly()
    {
        var circle = Circle(radius: 1000);
        var stroke = new[] { OnCircle(circle, 0), OnCircle(circle, 0.001) };
        // 0.01 mm 的弦高容差配上约 8 周的距离必然超过单条笔划的采样预算。
        var error = Assert.Throws<PlanningException>(() => LeadInBuilder.Build(stroke, 50_000, 0.01));
        Assert.Contains("关光引入段的点数超过", error.Message);
    }

    /// <summary>A05：旋转椭圆的延长点必须符合变换后的椭圆，弧长与独立高精度积分一致。</summary>
    [Fact]
    public void Ellipse_stroke_extends_on_the_ellipse_with_accurate_arc_length()
    {
        const double major = 20;
        const double minor = 10;
        const double rotation = 0.7;
        var axisU = new PlanePoint(major * Math.Cos(rotation), major * Math.Sin(rotation));
        var axisV = new PlanePoint(-minor * Math.Sin(rotation), minor * Math.Cos(rotation));
        var ellipse = new EllipseCurve(new(3, -4), axisU, axisV);

        foreach (var parameter in new[] { 0.0, 1.2, 3.4, 5.7 })
        {
            var stroke = new[] { OnCurvePoint(ellipse, parameter), OnCurvePoint(ellipse, parameter + 0.03),
                OnCurvePoint(ellipse, parameter + 0.06) };
            var path = LeadInBuilder.Build(stroke, 7.5, .01);
            Assert.True(path.IsCurve);
            // 独立基准：对参数域作 800 万步的复合积分核对反向弧长；参数按 2π 取模后比较位置。
            var solved = NumericParameterForArcLength(ellipse, parameter, 7.5);
            var expected = Evaluate(ellipse, solved);
            Assert.Equal(expected.U, path.TransitionPoint.U.Value, 6);
            Assert.Equal(expected.V, path.TransitionPoint.V.Value, 6);
            Assert.Equal(7.5, path.LengthMm, 6);
        }
    }

    /// <summary>A05 反向：笔划沿椭圆参数减小的方向绘制时，求根与取样方向必须一并反向。</summary>
    [Fact]
    public void Reversed_ellipse_stroke_extends_the_other_way()
    {
        var ellipse = new EllipseCurve(new(0, 0), new(20, 0), new(0, 10));
        var stroke = new[] { OnCurvePoint(ellipse, 1.0), OnCurvePoint(ellipse, 0.98), OnCurvePoint(ellipse, 0.96) };
        var path = LeadInBuilder.Build(stroke, 6, .01);
        var solved = NumericParameterForArcLength(ellipse, 1.0, -6);
        var expected = Evaluate(ellipse, solved);
        Assert.Equal(expected.U, path.TransitionPoint.U.Value, 6);
        Assert.Equal(expected.V, path.TransitionPoint.V.Value, 6);
        Assert.Equal(6, path.LengthMm, 6);
    }

    /// <summary>椭圆上曲率最大处（短轴端）的采样不得退化成圆近似。</summary>
    [Fact]
    public void Ellipse_sampling_respects_the_smallest_curvature_radius()
    {
        var ellipse = new EllipseCurve(new(0, 0), new(20, 0), new(0, 5));
        var stroke = new[] { OnCurvePoint(ellipse, Math.PI / 2), OnCurvePoint(ellipse, Math.PI / 2 + 0.02) };
        var path = LeadInBuilder.Build(stroke, 4, .01);
        // 短轴端曲率半径 = A²/B = 80 mm（远大于 B=5），每段弦的偏差仍需满足容差。
        foreach (var (first, second) in path.Samples.Zip(path.Samples.Skip(1)))
        {
            var middle = Evaluate(ellipse, (ParameterOf(ellipse, first.Point) + ParameterOf(ellipse, second.Point)) / 2);
            var deviation = DistanceToChord(middle, first.Point, second.Point);
            Assert.True(deviation <= .01, $"弦高偏差 {deviation} mm 超出容差。");
        }
    }

    /// <summary>去重把笔划反向之后，延长方向必须跟随实际首段，而不是原来的起点方向。</summary>
    [Fact]
    public void Reversed_stroke_extends_in_the_direction_it_is_actually_drawn()
    {
        var circle = Circle();
        var forward = new[] { OnCircle(circle, 0), OnCircle(circle, 0.2), OnCircle(circle, 0.4) };
        var reversed = Enumerable.Reverse(forward).ToArray();
        var path = LeadInBuilder.Build(reversed, 5, .05);
        // 反向笔划从 0.4 起笔向参数减小方向走，反向延长即越过起点继续增大参数。
        var expected = Evaluate(circle, 0.4 + 0.5);
        Assert.Equal(expected.U, path.TransitionPoint.U.Value, 9);
        Assert.Equal(expected.V, path.TransitionPoint.V.Value, 9);
    }

    /// <summary>A07：只有采样点、来源不明的曲线笔划必须明确失败，不允许静默走直线。</summary>
    [Fact]
    public void Curve_stroke_without_a_source_definition_fails_explicitly()
    {
        var stroke = new[]
        {
            new PaperPoint(new(10), new(0)) { IncomingCurveRadiusMm = null, IsCurveSample = false },
            new PaperPoint(new(9.98), new(0.63)) { IsCurveSample = true, IncomingCurveRadiusMm = 10 },
            new PaperPoint(new(9.92), new(1.26)) { IsCurveSample = true, IncomingCurveRadiusMm = 10 }
        };
        var error = Assert.Throws<PlanningException>(() => LeadInBuilder.Build(stroke, 5, .05));
        Assert.Contains("缺少曲线延长所需的几何来源", error.Message);
        Assert.Contains("过渡距离设为 0", error.Message);
    }

    /// <summary>描述与实际首段不符时明确失败，不能沿错误的曲线延长，也不能退回直线。</summary>
    [Fact]
    public void Curve_description_that_does_not_contain_the_first_segment_is_rejected()
    {
        var wrong = Circle(radius: 42);
        var stroke = new[] { Point(10, 0, wrong), Point(11, 0, wrong), Point(12, 0, wrong) };
        var error = Assert.Throws<PlanningException>(() => LeadInBuilder.Build(stroke, 5, .05));
        Assert.Contains("几何描述与实际线段不一致", error.Message);
    }

    /// <summary>三次 Bézier 跨度（作为样条跨度）的反向解析延续：点必须落在解析延续的多项式上，弧长为 L。</summary>
    [Fact]
    public void Spline_span_extends_analytically_outside_the_span()
    {
        var shape = new SplineShape(
            [new(0, 0, 1), new(10, 0, 1), new(10, 10, 1), new(20, 10, 1)],
            [0, 0, 0, 0, 1, 1, 1, 1], 3);
        var curve = new SplineCurve(shape, "test");
        var stroke = new[] { OnCurvePoint(curve, 0), OnCurvePoint(curve, 0.05), OnCurvePoint(curve, 0.1) };
        var path = LeadInBuilder.Build(stroke, 3, .02);

        Assert.True(path.IsCurve);
        // 独立基准：用 Bernstein 多项式与复合 Simpson 积分求出“参数域外弧长为 3 mm”的参数，
        // 再核对实现给出的延长点就是该参数处的解析延续点（参数域外沿同一多项式）。
        var expectedParameter = IndependentBackwardParameter(shape, 3);
        Assert.True(expectedParameter < 0, $"独立基准参数 {expectedParameter} 应位于参数域起点之外。");
        var expected = PolynomialPoint(shape, expectedParameter);
        Assert.Equal(expected.U, path.TransitionPoint.U.Value, 6);
        Assert.Equal(expected.V, path.TransitionPoint.V.Value, 6);
        Assert.Equal(3, CompositeSimpsonLength(shape, expectedParameter, 0, 100_000), 6);
    }

    /// <summary>一次样条的二阶齐次导数为零；多项式与有理情形仍须能按真实弧长反向延长。</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Degree_one_spline_extends_by_arc_length(bool rational)
    {
        var shape = new SplineShape(
            rational ? [new(0, 0, 1), new(20, 0, 2)] : [new(0, 0, 1), new(10, 0, 1)],
            [0, 0, 1, 1], 1);
        var curve = new SplineCurve(shape, "degree-one");
        var stroke = new[] { OnCurvePoint(curve, 0), OnCurvePoint(curve, .05), OnCurvePoint(curve, .1) };

        var path = LeadInBuilder.Build(stroke, 2, .02);

        Assert.True(path.IsCurve);
        Assert.Equal(-2, path.TransitionPoint.U.Value, 6);
        Assert.Equal(0, path.TransitionPoint.V.Value, 9);
        Assert.Equal(2, path.LengthMm, 6);
        Assert.True(curve.TryBackwardParameter(0, 1, 2, out var extended, out var parameterError), parameterError);
        Assert.Equal(rational ? -1.0 / 11 : -.2, extended, 8);
        Assert.True(curve.TryEvaluate(extended, out var evaluated, out var evaluateError), evaluateError);
        Assert.Equal(path.TransitionPoint.U.Value, evaluated.U, 8);
        Assert.True(curve.TryArcLengthBetween(extended, 0, out var length, out var lengthError), lengthError);
        Assert.Equal(2, length, 6);
    }

    [Fact]
    public void Spline_with_zero_start_slope_uses_analytic_extension_arc_length()
    {
        var shape = new SplineShape(
            [new(0, 0, 1), new(0, 0, 1), new(10, 0, 1), new(20, 0, 1)],
            [0, 0, 0, 0, 1, 1, 1, 1], 3);
        var curve = new SplineCurve(shape, "stationary-start");

        Assert.True(curve.TryBackwardParameter(0, 1, 2, out var extended, out var error), error);
        Assert.True(curve.TryArcLengthBetween(extended, 0, out var length, out error), error);
        Assert.Equal(2, length, 6);
        Assert.True(curve.TryEvaluate(extended, out var point, out error), error);
        Assert.True(double.IsFinite(point.U));
    }

    [Fact]
    public void Spline_parameter_search_finds_points_in_short_knot_spans()
    {
        var shape = new SplineShape(
            [new(0, 0, 1), new(10, 0, 1), new(10, 10, 1), new(0, 0, 1),
                new(0, 0, 1), new(100, 0, 1), new(100, 100, 1), new(0, 100, 1)],
            [0, 0, 0, 0, .0001, .0001, .0001, .0001, 1, 1, 1, 1], 3);
        Assert.True(shape.TryEvaluate(.00005, out var point, out var error), error);

        Assert.True(shape.TryParameterAt(point, 1e-6, out var parameter, out error), error);
        Assert.Equal(.00005, parameter, 8);
    }

    [Theory]
    [InlineData(.001)]
    [InlineData(.999)]
    public void Spline_parameter_search_refines_near_span_endpoints(double expected)
    {
        var shape = new SplineShape(
            [new(0, 0, 1), new(10.0 / 3, 0, 1), new(20.0 / 3, 0, 1), new(10, 0, 1)],
            [0, 0, 0, 0, 1, 1, 1, 1], 3);
        Assert.True(shape.TryEvaluate(expected, out var point, out var error), error);

        Assert.True(shape.TryParameterAt(point, 1e-6, out var parameter, out error), error);
        Assert.Equal(expected, parameter, 8);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Spline_lead_in_uses_the_drawn_side_of_an_internal_knot(bool forward)
    {
        var shape = new SplineShape(
            [new(0, 0, 1), new(10, 0, 1), new(10, 0, 1), new(10, 20, 1)],
            [0, 0, .5, .5, 1, 1], 1);
        var curve = new SplineCurve(shape, "knot");
        var stroke = new[] { OnCurvePoint(curve, .5), OnCurvePoint(curve, forward ? .55 : .45) };

        var path = LeadInBuilder.Build(stroke, 2, .02);

        Assert.Equal(forward ? 10 : 12, path.TransitionPoint.U.Value, 6);
        Assert.Equal(forward ? -2 : 0, path.TransitionPoint.V.Value, 6);
        Assert.Equal(2, path.LengthMm, 6);
    }

    [Fact]
    public void Spline_arc_length_between_two_parameters_outside_the_domain_is_local()
    {
        var shape = new SplineShape([new(0, 0, 1), new(10, 0, 1)], [0, 0, 1, 1], 1);

        Assert.True(shape.TryArcLengthBetween(-.4, -.2, out var head, out var error), error);
        Assert.Equal(2, head, 8);
        Assert.True(shape.TryArcLengthBetween(1.2, 1.4, out var tail, out error), error);
        Assert.Equal(2, tail, 8);
    }

    /// <summary>有理样条解析延续进入分母过零区间时明确拒绝该笔划的引入。</summary>
    [Fact]
    public void Rational_spline_with_a_pole_is_rejected()
    {
        // 权重一正一负：解析延续跨过分母过零处，弧长积分发散，必须明确失败。
        var shape = new SplineShape(
            [new(0, 0, 1), new(10, 0, .1), new(10, 10, -1), new(20, 10, 1)],
            [0, 0, 0, 0, 1, 1, 1, 1], 3);
        var curve = new SplineCurve(shape, "pole");
        var stroke = new[] { OnCurvePoint(curve, 0), OnCurvePoint(curve, 0.02), OnCurvePoint(curve, 0.04) };
        var error = Assert.Throws<PlanningException>(() => LeadInBuilder.Build(stroke, 1e6, .05));
        Assert.Contains("关光引入", error.Message);
    }

    /// <summary>非法过渡距离必须被拒绝，0 表示关闭引入（由规划层处理）。</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Invalid_distances_are_rejected(double distance) =>
        Assert.Throws<PlanningException>(() => LeadInBuilder.Build([Point(10, 10), Point(30, 10)], distance, .05));

    /// <summary>退化首段（全部点重合）明确失败。</summary>
    [Fact]
    public void Degenerate_first_segment_is_rejected() =>
        Assert.Throws<PlanningException>(() => LeadInBuilder.Build([Point(10, 10), Point(10, 10)], 5, .05));

    private static PlanePoint Evaluate(SourceCurve curve, double parameter)
    {
        Assert.True(curve.TryEvaluate(parameter, out var point, out var error), error);
        return point;
    }

    /// <summary>曲线上的纸面点，携带该曲线的来源描述。</summary>
    private static PaperPoint OnCurvePoint(SourceCurve curve, double parameter)
    {
        var point = Evaluate(curve, parameter);
        return new PaperPoint(new(point.U), new(point.V)) { OutgoingSourceCurve = curve, IncomingSourceCurve = curve };
    }

    private static double ParameterOf(SourceCurve curve, PaperPoint point)
    {
        Assert.True(curve.TryParameterAt(PlanePoint.From(point), 1e-3, out var parameter, out var error), error);
        return parameter;
    }

    /// <summary>
    /// 独立基准：用 800 万步复合积分求“沿参数方向（由 lengthMm 的符号给出）走过指定弧长”后的参数。
    /// </summary>
    private static double NumericParameterForArcLength(EllipseCurve ellipse, double parameter, double lengthMm)
    {
        const int steps = 8_000_000;
        var forward = lengthMm < 0;
        var target = Math.Abs(lengthMm);
        var span = 2.0;
        var previous = parameter;
        var accumulated = 0.0;
        for (var index = 1; index <= steps; index++)
        {
            var current = parameter + (forward ? 1 : -1) * span * index / steps;
            var mid = (previous + current) / 2;
            accumulated += ArcSpeed(ellipse, mid) * (span / steps);
            previous = current;
            if (accumulated >= target)
            {
                var fraction = (accumulated - target) / (ArcSpeed(ellipse, mid) * (span / steps));
                return current - (forward ? 1 : -1) * (span / steps) * fraction;
            }
        }
        throw new InvalidOperationException("基准积分区间不足。");
    }

    /// <summary>
    /// 独立基准：多项式三次 Bézier 的解析导数做 10 万段复合 Simpson 积分。与实现里按齐次 de Casteljau
    /// 求导数的方式互不依赖，用于核对解析延续段上的弧长。
    /// </summary>
    private static double CompositeSimpsonLength(SplineShape shape, double from, double to, int intervals)    {
        var controls = shape.ControlPoints.Select(control => (control.X, control.Y)).ToArray();
        Assert.All(shape.ControlPoints, control => Assert.Equal(1, control.W));
        var step = (to - from) / intervals;
        var total = 0.0;
        for (var index = 0; index < intervals; index++)
        {
            var left = from + step * index;
            var right = left + step;
            total += (right - left) / 6 * (Speed(left) + 4 * Speed((left + right) / 2) + Speed(right));
        }
        return total;

        double Speed(double parameter)
        {
            // 三次 Bézier 的导数控制点：3(P1−P0)、3(P2−P1)、3(P3−P2) 构成的二次多项式。
            var first = (X: 3 * (controls[1].X - controls[0].X), Y: 3 * (controls[1].Y - controls[0].Y));
            var second = (X: 3 * (controls[2].X - controls[1].X), Y: 3 * (controls[2].Y - controls[1].Y));
            var third = (X: 3 * (controls[3].X - controls[2].X), Y: 3 * (controls[3].Y - controls[2].Y));
            var weight0 = (1 - parameter) * (1 - parameter);
            var weight1 = 2 * parameter * (1 - parameter);
            var weight2 = parameter * parameter;
            var du = weight0 * first.X + weight1 * second.X + weight2 * third.X;
            var dv = weight0 * first.Y + weight1 * second.Y + weight2 * third.Y;
            return Math.Sqrt(du * du + dv * dv);
        }
    }

    private static double ArcSpeed(EllipseCurve ellipse, double parameter)
    {
        var major = ellipse.MajorRadius;
        var minor = ellipse.MinorRadius;
        return Math.Sqrt(major * major * Math.Sin(parameter) * Math.Sin(parameter) +
            minor * minor * Math.Cos(parameter) * Math.Cos(parameter));
    }

    /// <summary>独立基准：二分独立 Simpson 弧长，求参数域起点之外、到起点弧长为 lengthMm 的参数。</summary>
    private static double IndependentBackwardParameter(SplineShape shape, double lengthMm)
    {
        // 参数越小弧长越大：区间端点分别位于根的两侧，二分时按“弧长仍然偏长就继续抬高参数”。
        var low = -10.0;
        var high = 0.0;
        for (var iteration = 0; iteration < 120; iteration++)
        {
            var middle = (low + high) / 2;
            if (CompositeSimpsonLength(shape, middle, 0, 4_000) > lengthMm) low = middle;
            else high = middle;
        }
        return (low + high) / 2;
    }

    /// <summary>独立基准：Bernstein 基直接求多项式三次 Bézier 的点，不使用实现里的 de Casteljau。</summary>
    private static PlanePoint PolynomialPoint(SplineShape shape, double parameter)
    {
        var controls = shape.ControlPoints;
        Assert.Equal(4, controls.Count);
        var weights = new[]
        {
            Math.Pow(1 - parameter, 3), 3 * parameter * Math.Pow(1 - parameter, 2),
            3 * parameter * parameter * (1 - parameter), Math.Pow(parameter, 3)
        };
        var u = 0.0;
        var v = 0.0;
        for (var index = 0; index < controls.Count; index++)
        {
            u += weights[index] * controls[index].X;
            v += weights[index] * controls[index].Y;
        }
        return new(u, v);
    }

    private static double DistanceToChord(PlanePoint point, PaperPoint start, PaperPoint end)
    {
        var du = end.U.Value - start.U.Value;
        var dv = end.V.Value - start.V.Value;
        var lengthSquared = du * du + dv * dv;
        var t = Math.Clamp(((point.U - start.U.Value) * du + (point.V - start.V.Value) * dv) / lengthSquared, 0, 1);
        var residualU = point.U - start.U.Value - t * du;
        var residualV = point.V - start.V.Value - t * dv;
        return Math.Sqrt(residualU * residualU + residualV * residualV);
    }
}
