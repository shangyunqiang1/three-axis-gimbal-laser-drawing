namespace LaserDrawing.Domain;

/// <summary>关光引入段的一个采样点：DistanceFromStartMm 是沿引入路径从过渡点 Q 量起的纸面弧长。</summary>
public sealed record LeadInSample(PaperPoint Point, double DistanceFromStartMm);

/// <summary>Q 到 P0 的关光引入路径。首元素是过渡点 Q（零速起点），末元素是绘制起点 P0。</summary>
public sealed record LeadInPath(IReadOnlyList<LeadInSample> Samples, SourceCurve? Curve, string Description)
{
    /// <summary>过渡点 Q：位于后续笔划首段真实几何的反向延长线上。</summary>
    public PaperPoint TransitionPoint => Samples[0].Point;

    /// <summary>绘制起点 P0：与正式绘制几何的首点完全相同，不新增或改写逐点元数据。</summary>
    public PaperPoint DrawingStart => Samples[^1].Point;

    /// <summary>引入段的纸面弧长，直线是线段长，曲线是弧长；等于配置的过渡距离。</summary>
    public double LengthMm => Samples[^1].DistanceFromStartMm;

    public bool IsCurve => Curve is not null;

    /// <summary>进入计划哈希的几何身份：算法版本 + 曲线描述，几何或求解方式改变即让旧预检失效。</summary>
    public string Identity => $"leadin-v{SourceCurve.AlgorithmVersion}:{(Curve is null ? "line" : Curve.Identity())}";
}

/// <summary>
/// 关光引入的几何生成：过渡点位于后续直线或曲线首段的反向延长线上，Q→P0 与首段共线同向
/// （曲线则同曲线同向），因此到达起点时位置与切向都连续。直线段没有几何描述，两根端点已经
/// 唯一确定其延长线；带曲线描述的点一律按描述求延长，不允许退回切线、弦线或最小曲率圆。
/// 描述与实际首段不符、缺少来源、求解不收敛或超出点数预算时明确失败，不静默降级。
/// </summary>
public static class LeadInBuilder
{
    /// <summary>单条笔划引入段的采样点上限：超出即预检失败，绝不截短距离或丢弃整周。</summary>
    public const int MaximumSamples = 4096;

    /// <summary>前导重复点的判定容差（mm），与去重的端点吸附容差一致。</summary>
    private const double DuplicateToleranceMm = 1e-4;

    /// <summary>点必须落在曲线上才承认该几何描述；容差覆盖去重端点吸附（0.1 µm），远小于任何真实形状偏差。</summary>
    private const double OnCurveToleranceMm = 2e-4;

    /// <summary>方向判据的歧义上限（弧度）：首段跨越角度过大时无法唯一确定走向，按失败处理。</summary>
    private const double AmbiguousDirectionRadians = 2.0;

    /// <summary>采样平坦度判据的余量：中点到弦的距离不超过容差的一半才收点。</summary>
    private const double FlatnessMargin = 0.5;

    private const int MaximumSubdivisionDepth = 24;

    public static LeadInPath Build(IReadOnlyList<PaperPoint> stroke, double distanceMm, double chordToleranceMm,
        CancellationToken cancellationToken = default)
    {
        if (stroke.Count < 2) throw new PlanningException("关光引入需要至少两个笔划点。", PlanningFailureCategory.InvalidInput);
        if (!double.IsFinite(distanceMm) || distanceMm <= 0)
            throw new PlanningException("关光引入距离必须为正的有限数值；0 表示关闭引入。", PlanningFailureCategory.InvalidInput);
        if (!double.IsFinite(chordToleranceMm) || chordToleranceMm <= 0)
            throw new PlanningException("关光引入的曲线离散容差必须为正的有限数值。", PlanningFailureCategory.InvalidInput);

        var start = stroke[0];
        var from = PlanePoint.From(start);
        var next = start;
        var found = false;
        for (var index = 1; index < stroke.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!double.IsFinite(stroke[index].U.Value) || !double.IsFinite(stroke[index].V.Value))
                throw new PlanningException("轨迹坐标必须为有限数值。", PlanningFailureCategory.InvalidInput);
            // 前导重复点先按既有的端点吸附容差消除，首段方向取第一条非零长度线段。
            if (PlanePoint.From(stroke[index]).DistanceTo(from) <= DuplicateToleranceMm) continue;
            next = stroke[index];
            found = true;
            break;
        }
        if (!found)
            throw new PlanningException("笔划首段长度为零，无法确定关光引入的反向延长方向。", PlanningFailureCategory.InvalidInput);
        var to = PlanePoint.From(next);

        var curve = ResolveCurve(start, next, from, to, out var parameter, out var direction);
        if (curve is null) return LinePath(start, from, to, distanceMm);
        // 样条按起笔位置选择引入几何：节点起笔且解析延续可达时归约为绘制侧跨度（切向与首段一致），
        // 其余情形保持完整曲线、域内沿真实曲线跨跨度延长（闭合轮廓被旋转到曲线中部时依赖这一点）。
        if (curve is SplineCurve spline) curve = spline.ForLeadIn(parameter, direction, distanceMm);

        // 反向延长用真实弧长求根；随后核对求得的弧长，不把求解误差带进运动规划。
        if (!curve.TryBackwardParameter(parameter, direction, distanceMm, out var extension, out var extensionError))
            throw new PlanningException($"关光引入的曲线延长求解失败：{extensionError}", PlanningFailureCategory.TrajectoryInfeasible);
        var samples = SampleCurve(curve, extension, parameter, chordToleranceMm, cancellationToken);
        samples[^1] = samples[^1] with { Point = start };
        if (!curve.TryArcLengthBetween(extension, parameter, out var solved, out var arcError))
            throw new PlanningException($"关光引入的曲线弧长无法核对：{arcError}", PlanningFailureCategory.TrajectoryInfeasible);
        var accuracy = Math.Min(0.001, chordToleranceMm / 10);
        if (!double.IsFinite(solved) || Math.Abs(Math.Abs(solved) - distanceMm) > accuracy)
            throw new PlanningException(
                $"关光引入的曲线弧长求解误差过大（要求 {distanceMm:F6} mm，实得 {solved:F6} mm）。",
                PlanningFailureCategory.TrajectoryInfeasible);
        return new(samples, curve, $"{curve.Describe()}·反向延长 {distanceMm:F3} mm");
    }

    private static LeadInPath LinePath(PaperPoint start, PlanePoint from, PlanePoint to, double distanceMm)
    {
        var du = to.U - from.U;
        var dv = to.V - from.V;
        var length = Math.Sqrt(du * du + dv * dv);
        var transition = new PaperPoint(new(from.U - du / length * distanceMm), new(from.V - dv / length * distanceMm));
        return new([new(transition, 0), new(start, distanceMm)], null, $"直线反向延长 {distanceMm:F3} mm");
    }

    /// <summary>
    /// 从首段两端点携带的来源判定延长几何与走向。首段在源定义中的方向只有两种可能，同一线段的描述因此
    /// 有两条等价来源：正向是「起点的离开线段」与「终点的到达线段」，反向则相反。判定顺序：
    /// 先看哪条描述真的同时过首段两端的点；都没有描述时，若正向能确认为直线就按直线延长，
    /// 否则只要任一端点带曲线采样标记（旧缓存只有采样点）或描述与实际线段矛盾，都明确失败。
    /// 去重可能拆分、重排或反向笔划，因此判定必须基于首段自身的实际方向。
    /// </summary>
    private static SourceCurve? ResolveCurve(PaperPoint start, PaperPoint next, PlanePoint from, PlanePoint to,
        out double parameter, out int direction)
    {
        parameter = 0;
        direction = 0;
        // 正向：源序从起点到终点；曲线证据取终点的「到达」标记，它与这条线段一一对应。
        var forward = new[] { start.OutgoingSourceCurve, next.IncomingSourceCurve };
        // 反向：源序从终点到起点，此时起点的「到达」标记描述的就是这条线段。
        var backward = new[] { start.IncomingSourceCurve, next.OutgoingSourceCurve };
        foreach (var candidate in forward.Concat(backward))
        {
            if (candidate is null) continue;
            if (!candidate.TryParameterAt(from, OnCurveToleranceMm, out var fromParameter, out _)) continue;
            if (!candidate.TryParameterAt(to, OnCurveToleranceMm, out var toParameter, out _)) continue;
            var delta = toParameter - fromParameter;
            if (candidate.IsPeriodicParameter && Math.Abs(delta) > Math.PI)
                delta -= Math.Sign(delta) * 2 * Math.PI;
            if (!double.IsFinite(delta) || Math.Abs(delta) <= 1e-12) continue;
            // 圆/椭圆用弧度，样条节点参数可以任意缩放，不能拿弧度阈值拒绝合法样条。
            if (candidate.IsPeriodicParameter && Math.Abs(delta) > AmbiguousDirectionRadians) continue;
            parameter = fromParameter;
            direction = Math.Sign(delta);
            return candidate;
        }
        var forwardDescribed = forward.Any(candidate => candidate is not null);
        var backwardDescribed = backward.Any(candidate => candidate is not null);
        // 该方向的判据自洽（无描述也无曲线标记）时，首段在源定义中就是直线，可以按直线延长。
        if (!forwardDescribed && !CurveEvidence(next)) return null;
        if (CurveEvidence(next))
            throw MissingSource();
        if (!backwardDescribed && !CurveEvidence(start)) return null;
        if (CurveEvidence(start))
            throw MissingSource();
        throw new PlanningException(
            "关光引入的首段几何描述与实际线段不一致：该线段既不在描述所指的曲线（圆/椭圆/样条）上，方向也无法唯一确定。" +
            "请重新导入原图，或把空走过渡距离设为 0。",
            PlanningFailureCategory.InvalidInput);

        static PlanningException MissingSource() => new(
            "关光引入缺少曲线延长所需的几何来源：该笔划首段来自曲线，但当前轨迹只有采样点，无法恢复其圆心、半轴或样条定义。" +
            "请重新导入原图（或从图案库重新载入该图的 CAD 源），或把空走过渡距离设为 0。",
            PlanningFailureCategory.InvalidInput);
    }

    /// <summary>
    /// 只有采样点、但已知其源为曲线的旧缓存：用既有的曲线采样标记识别。这类笔划在 L > 0 时拒绝预检，
    /// 不能把失真缓存当成用户原本要求的折线。
    /// </summary>
    private static bool CurveEvidence(PaperPoint point) =>
        point.IsCurveSample || point.IncomingCurveRadiusMm is not null;

    /// <summary>按中点偏差递归细分，使每段弦的曲线偏差不超过容差的一半；点数超预算即失败。</summary>
    private static List<LeadInSample> SampleCurve(SourceCurve curve, double from, double to, double toleranceMm,
        CancellationToken cancellationToken)
    {
        if (!curve.TryEvaluate(from, out var startPoint, out var startError))
            throw new PlanningException($"关光引入的曲线延长点无法求值：{startError}", PlanningFailureCategory.TrajectoryInfeasible);
        var parameters = new List<double> { from };
        var points = new List<PlanePoint> { startPoint };
        Subdivide(from, to, 0);
        var samples = new List<LeadInSample>(parameters.Count);
        // 引入段沿参数递增还是递减由延长点与起点参数的先后决定：曲线保真据此在源几何上取向，
        // 不能假定方向恒定（不同曲线上延长点可能小于或大于起点参数）。
        var increases = to >= from;
        for (var index = 0; index < parameters.Count; index++)
        {
            var radius = curve.CurvatureRadius(parameters[index]);
            var point = new PaperPoint(new(points[index].U), new(points[index].V))
            {
                // 引入段与正式曲线绘制使用同一套曲线速度与向心规则。
                IsCurveSample = true,
                IncomingCurveRadiusMm = radius is { } value && double.IsFinite(value) && value > 0 ? value : null,
                OutgoingSourceCurve = index < parameters.Count - 1 ? curve : null,
                IncomingSourceCurve = index > 0 ? curve : null,
                OutgoingSourceParameter = index < parameters.Count - 1 ? parameters[index] : null,
                IncomingSourceParameter = index > 0 ? parameters[index] : null,
                OutgoingParameterIncreases = increases,
                IncomingParameterIncreases = increases
            };
            if (!curve.TryArcLengthBetween(from, parameters[index], out var distance, out var arcError))
                throw new PlanningException($"关光引入的曲线弧长无法核对：{arcError}", PlanningFailureCategory.TrajectoryInfeasible);
            samples.Add(new(point, index == 0 ? 0 : Math.Abs(distance)));
        }
        return samples;

        void Subdivide(double left, double right, int depth)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!curve.TryEvaluate(left, out var leftPoint, out var leftError))
                throw new PlanningException($"关光引入的曲线离散求值失败：{leftError}", PlanningFailureCategory.TrajectoryInfeasible);
            if (!curve.TryEvaluate(right, out var rightPoint, out var rightError))
                throw new PlanningException($"关光引入的曲线离散求值失败：{rightError}", PlanningFailureCategory.TrajectoryInfeasible);
            var middle = (left + right) / 2;
            if (middle == left || middle == right)
            {
                Append(right, rightPoint);
                return;
            }
            if (!curve.TryEvaluate(middle, out var middlePoint, out var middleError))
                throw new PlanningException($"关光引入的曲线离散求值失败：{middleError}", PlanningFailureCategory.TrajectoryInfeasible);
            if (DistanceToChord(middlePoint, leftPoint, rightPoint) <= toleranceMm * FlatnessMargin)
            {
                Append(right, rightPoint);
                return;
            }
            if (depth >= MaximumSubdivisionDepth)
                throw new PlanningException(
                    $"关光引入段的曲线离散在 {MaximumSubdivisionDepth} 层细分后仍不能满足 {toleranceMm:F4} mm 容差。",
                    PlanningFailureCategory.TrajectoryInfeasible);
            Subdivide(left, middle, depth + 1);
            Subdivide(middle, right, depth + 1);
        }

        void Append(double parameter, PlanePoint point)
        {
            if (parameters.Count >= MaximumSamples)
                throw new PlanningException(
                    $"关光引入段的点数超过 {MaximumSamples} 点上限；请缩短过渡距离、增大最大线段长度或放宽容差后重新预检。",
                    PlanningFailureCategory.TrajectoryInfeasible);
            parameters.Add(parameter);
            points.Add(point);
        }
    }

    /// <summary>点到弦的最短距离，用作曲线离散的平坦度判据。</summary>
    private static double DistanceToChord(PlanePoint point, PlanePoint start, PlanePoint end)
    {
        var du = end.U - start.U;
        var dv = end.V - start.V;
        var lengthSquared = du * du + dv * dv;
        if (lengthSquared <= 0) return point.DistanceTo(start);
        var t = Math.Clamp(((point.U - start.U) * du + (point.V - start.V) * dv) / lengthSquared, 0, 1);
        var residualU = point.U - start.U - t * du;
        var residualV = point.V - start.V - t * dv;
        return Math.Sqrt(residualU * residualU + residualV * residualV);
    }
}
