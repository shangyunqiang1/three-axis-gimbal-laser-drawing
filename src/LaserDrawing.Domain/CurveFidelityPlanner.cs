using System.Globalization;

namespace LaserDrawing.Domain;

/// <summary>
/// 执行段的基线几何类别。按源段几何判定：LINE／普通折线直边是直线；圆、圆弧、椭圆、样条及 bulge
/// 圆弧段是曲线。样条即使局部曲率为零仍是曲线，不得因拐点、局部半径无穷大或采样弦而反复切换类别。
/// </summary>
internal enum SegmentSourceKind
{
    Line,
    Curve
}

/// <summary>
/// 纸面参数区间（可反向）。周期参数（圆、椭圆）的区间按行进方向给出，跨 2π 分支时端点可能相差一个
/// 完整周期，因此不能简单用「最小到最大」重建：区间语义由构造方向决定。
/// </summary>
internal readonly record struct ParameterRange(double From, double To)
{
    public double Low => Math.Min(From, To);
    public double High => Math.Max(From, To);
    public bool IsIncreasing => To > From;
    public bool Contains(double parameter) => parameter >= Low && parameter <= High;
    public ParameterRange Reversed => new(To, From);
    public double At(double t) => From + (To - From) * t;
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"[{From:R}, {To:R}]");
}

/// <summary>
/// 执行段携带的源曲线身份与参数区间。曲线保真的限速上界、接缝切向转角都从这里取值：有了参数区间
/// 才能在源解析几何上求曲率峰与单侧切线，而不是拿采样弦角或某个半径字段替代。
/// </summary>
internal sealed record Traversal(SourceCurve? Source, ParameterRange? Range)
{
    public bool IsCurve => Source is not null;

    /// <summary>
    /// 由段端点推导源曲线与参数区间。优先使用起点的「离开」几何（执行段沿它前进）；起点缺失该几何时
    /// 退回终点的「到达」几何，并把参数区间翻转为该段的行进方向。两端几何身份不一致时明确放弃，
    /// 由调用方按保守半径或明确失败处理，不做「取最近参数」的猜测。
    /// </summary>
    public static Traversal Infer(PaperPoint start, PaperPoint end)
    {
        // 两个分支都必须确认「另一侧确实携带同一条曲线」：只写 ReferenceEquals 会让两侧都是 null 时
        // 也判定为同一条曲线，从而把两条不同曲线（或直线端点）的参数拼成一段虚构区间。
        // 端点参数还必须折算到同一个周期分支：圆、椭圆的采样角跨过 2π 时，原始两个角会组成
        // 一段「几乎整周」的假区间。
        var forward = start.OutgoingSourceCurve;
        if (forward is not null && start.OutgoingSourceParameter is { } fromParameter && end.OutgoingSourceParameter is { } toParameter &&
            end.OutgoingSourceCurve is { } forwardEnd && ReferenceEquals(forward, forwardEnd))
            return new(forward, new(fromParameter, forward.NormalizeParameter(fromParameter, toParameter)));
        var backward = end.IncomingSourceCurve;
        if (backward is not null && end.IncomingSourceParameter is { } arrival && start.IncomingSourceParameter is { } departure &&
            start.IncomingSourceCurve is { } backwardStart && ReferenceEquals(backward, backwardStart))
            return new(backward, new(backward.NormalizeParameter(arrival, departure), arrival));
        return new(forward ?? backward, null);
    }

    /// <summary>两个端点已在同一段上的参数区间。</summary>
    public static Traversal Of(SourceCurve source, double fromParameter, double toParameter) =>
        new(source, new(fromParameter, toParameter));
}

/// <summary>
/// 执行段（一次连续 SP 插补命令）。带起点/终点纸面点与轴坐标：源几何、参数区间、曲率上界与接缝判定
/// 全部由它派生。旧记录只有半径字段，曲线保真无法区分「同一平滑曲线的内部采样点」与「真实接缝」，
/// 因此这里保留完整的源曲线身份与参数区间。
/// </summary>
internal sealed record PlannedSegment(int CommandIndex, PaperPoint Start, PaperPoint End, AxisPoint StartAxes, AxisPoint EndAxes)
{
    /// <summary>关光引入段：参与与亮光段相同的几何、容差与速度规划，但门控关闭且不计入亮光统计。</summary>
    public bool IsLeadIn { get; init; }

    /// <summary>该执行段所属的源曲线与参数区间；null 区间表示来源可识别但参数不可用。</summary>
    public Traversal Source { get; init; } = Traversal.Infer(Start, End);

    /// <summary>基线几何类别：由源段几何判定，不由采样弦角或局部半径推断。</summary>
    public SegmentSourceKind Kind => Source.IsCurve || End.IncomingCurveRadiusMm is not null
        ? SegmentSourceKind.Curve : SegmentSourceKind.Line;

    public double PaperLength => Math.Sqrt(Math.Pow(End.U.Value - Start.U.Value, 2) + Math.Pow(End.V.Value - Start.V.Value, 2));
    public double AxisLength => Math.Sqrt(Math.Pow(EndAxes.X.Value - StartAxes.X.Value, 2) + Math.Pow(EndAxes.A.Value - StartAxes.A.Value, 2) + Math.Pow(EndAxes.B.Value - StartAxes.B.Value, 2));

    /// <summary>本段参数区间上的曲率上界（1/mm）；无来源或参数区间不可用时返回 null。</summary>
    public double? MaxCurvaturePerMm => Source switch
    {
        { Source: { } curve, Range: { } range } => MaxCurvature(curve, range),
        _ => null
    };

    private static double? MaxCurvature(SourceCurve curve, ParameterRange range)
    {
        var interval = curve.CurvatureInterval(range.From, range.To);
        return interval.Error is null && double.IsFinite(interval.MaxCurvaturePerMm) ? interval.MaxCurvaturePerMm : null;
    }
}

/// <summary>
/// 一个接缝结点的分类结果。多个规则命中同一结点时保留多个原因，但只生成一个零速结点，
/// 不重复插入命令（见 <see cref="CurveFidelityPlanner"/>）。
/// </summary>
internal sealed record CurveJunction(
    bool Stationary,
    bool CornerInRange,
    bool CurveJoinInRange,
    bool LineCurveTransition,
    bool InteriorOfSmoothCurve,
    bool InteriorOfStraightLine,
    double AngleDegrees,
    string Reason)
{
    public bool IsCurveJoin => CornerInRange || CurveJoinInRange || LineCurveTransition;
}

/// <summary>曲线保真的可追溯诊断：开关有效值、覆盖范围与零速结点统计，随计划快照返回。</summary>
public sealed record CurveFidelityPlanInfo(
    bool PreserveCurves,
    bool StopAtLineCurveTransition,
    IReadOnlyList<string> CurveKindsCovered,
    int UnknownSourceSegmentCount,
    int CurvatureLimitedSegmentCount,
    IReadOnlyList<string> CurvatureApproximationReasons,
    int CurveJoinStopCount,
    int TransitionStopCount,
    int CornerStopCount,
    int ConstrainedJunctionCount,
    double PlannedSpeedMinMmPerSecond,
    double PlannedSpeedMaxMmPerSecond,
    string Note);

/// <summary>
/// 曲线保真与两类角度范围的判定中心。把「哪些真实连接点零速」按源几何类别统一分派，避免旧的通用尖角
/// 分支先判零速、使曲线接缝范围失效；同时给出每段的曲率限速上界，供段间前瞻与轴空间映射复用。
/// </summary>
internal static class CurveFidelityPlanner
{
    /// <summary>
    /// 计算全部结点速度与每段巡航上限。零速只来自明确规则；其余结点按两侧巡航上限与方向变化取较小值。
    /// 返回的诊断信息随计划快照返回，用于区分「规划零速」与「实际到位」。
    /// </summary>
    public static (double[] JunctionSpeeds, CurveFidelityPlanInfo Info) ComputeJunctionSpeeds(
        IReadOnlyList<PlannedSegment> segments, Recipe recipe)
    {
        if (segments.Count == 0) throw new PlanningException("轨迹不包含有效绘制段。", PlanningFailureCategory.TrajectoryInfeasible);
        var cruiseSpeeds = new double[segments.Count];
        var curvatureLimited = 0;
        var unknownSource = 0;
        var curvatureReasons = new List<string>();
        for (var index = 0; index < segments.Count; index++)
        {
            var segment = segments[index];
            var speed = DrawingCruiseSpeed(segment, recipe);
            if (recipe.PreserveCurves && segment.Kind is SegmentSourceKind.Curve)
            {
                if (CurvatureCap(segment, recipe) is { } cap)
                {
                    speed = Math.Min(speed, cap);
                    // 只有向心限速真正把速度收得比画曲线速度更紧时，才算「被曲率限速的段」。
                    // 曲率为零的局部直线、以及 √(a·R) ≥ 画曲线速度的大半径段都不计入。
                    if (cap < recipe.EffectiveCurveSpeedMmPerSecond * (1 - 1e-12)) curvatureLimited++;
                }
                else
                {
                    // 来源可识别但参数区间不可用：退回保守的半径上限，并明确记为「非精确曲率覆盖」，
                    // 绝不当成直線高速通过，也不谎称已按参数区间完成覆盖。
                    unknownSource++;
                    AddReason(curvatureReasons,
                        $"有 {segment.PaperLength:F3} mm 的曲线段缺少可用的源参数区间，已按半径保守限速。");
                }
            }
            cruiseSpeeds[index] = speed;
        }

        var junctionSpeeds = new double[segments.Count + 1];
        var junctions = new CurveJunction[segments.Count + 1];
        var curveJoinStops = 0;
        var transitionStops = 0;
        var cornerStops = 0;
        for (var index = 1; index < junctionSpeeds.Length - 1; index++)
        {
            var junction = Classify(segments, index, recipe);
            junctions[index] = junction;
            if (junction.Stationary)
            {
                // 多个规则可能命中同一结点：只生成一个零速结点，原因全部保留在诊断里。
                junctionSpeeds[index] = 0;
                if (junction.CurveJoinInRange) curveJoinStops++;
                if (junction.LineCurveTransition) transitionStops++;
                if (junction.CornerInRange) cornerStops++;
            }
            else
            {
                junctionSpeeds[index] = Math.Min(Math.Min(cruiseSpeeds[index - 1], cruiseSpeeds[index]),
                    recipe.DrawingSpeedMmPerSecond * PassByFactor(segments, index, recipe));
            }
        }

        for (var index = segments.Count - 1; index >= 0; index--)
            junctionSpeeds[index] = Math.Min(junctionSpeeds[index],
                ReachableSpeed(junctionSpeeds[index + 1], segments[index].PaperLength, recipe.CornerAccelerationMmPerSecondSquared));
        for (var index = 0; index < segments.Count; index++)
            junctionSpeeds[index + 1] = Math.Min(junctionSpeeds[index + 1],
                ReachableSpeed(junctionSpeeds[index], segments[index].PaperLength, recipe.CornerAccelerationMmPerSecondSquared));

        var constrained = junctions.Count(junction => junction is { Stationary: true });
        // 纸面计划速度范围取自最终下发的段速包络：最小/最大巡航与结点速度，含零速结点，
        // 用于验收与诊断区分「整条曲线被压到最小段速」与「只有曲率峰与接缝受限」。
        var minimum = segments.Count == 0 ? 0.0 : double.PositiveInfinity;
        var maximum = 0.0;
        for (var index = 0; index < segments.Count; index++)
        {
            minimum = Math.Min(minimum, Math.Min(cruiseSpeeds[index], Math.Min(junctionSpeeds[index], junctionSpeeds[index + 1])));
            maximum = Math.Max(maximum, Math.Max(cruiseSpeeds[index], Math.Max(junctionSpeeds[index], junctionSpeeds[index + 1])));
        }
        if (!double.IsFinite(minimum)) minimum = maximum;
        var kinds = segments.Where(segment => segment.Kind is SegmentSourceKind.Curve)
            .Select(segment => segment.Source.Source?.Kind ?? "radius-only").Distinct().OrderBy(kind => kind, StringComparer.Ordinal).ToArray();
        var info = new CurveFidelityPlanInfo(
            recipe.PreserveCurves,
            recipe.StopAtLineCurveTransition,
            kinds,
            unknownSource,
            curvatureLimited,
            curvatureReasons.ToArray(),
            curveJoinStops,
            transitionStops,
            cornerStops,
            constrained,
            double.IsFinite(minimum) ? minimum : 0,
            maximum,
            BuildNote(recipe, curveJoinStops, transitionStops, cornerStops));
        return (junctionSpeeds, info);
    }

    /// <summary>
    /// 汇总各笔划分别求解的曲线保真诊断：一份计划可能包含多个笔划，每个笔划各自完成一次段间前瞻。
    /// 开关有效值取任一（同一次计划内一致），计数相加，覆盖类型取并集，纸面速度范围取包络。
    /// </summary>
    public static CurveFidelityPlanInfo Combine(IReadOnlyList<CurveFidelityPlanInfo> items)
    {
        if (items.Count == 0) throw new PlanningException("曲线保真诊断缺少笔划结果。", PlanningFailureCategory.TrajectoryInfeasible);
        if (items.Count == 1) return items[0];
        var minimum = items.Min(item => item.PlannedSpeedMinMmPerSecond);
        var maximum = items.Max(item => item.PlannedSpeedMaxMmPerSecond);
        var reasons = items.SelectMany(item => item.CurvatureApproximationReasons).Distinct().Take(8).ToArray();
        var note = string.Join(" ", items.Select(item => item.Note).Distinct());
        return new CurveFidelityPlanInfo(
            items[0].PreserveCurves,
            items[0].StopAtLineCurveTransition,
            items.SelectMany(item => item.CurveKindsCovered).Distinct().OrderBy(kind => kind, StringComparer.Ordinal).ToArray(),
            items.Sum(item => item.UnknownSourceSegmentCount),
            items.Sum(item => item.CurvatureLimitedSegmentCount),
            reasons,
            items.Sum(item => item.CurveJoinStopCount),
            items.Sum(item => item.TransitionStopCount),
            items.Sum(item => item.CornerStopCount),
            items.Sum(item => item.ConstrainedJunctionCount),
            minimum,
            maximum,
            note);
    }

    private static string BuildNote(Recipe recipe, int curveJoinStops, int transitionStops, int cornerStops)
    {
        var parts = new List<string>();
        parts.Add(recipe.PreserveCurves ? "曲线保真开启：按源几何曲率连续限速" : "曲线保真关闭：不做曲率向心限速");
        if (recipe.PreserveCurves)
            parts.Add($"曲线接缝 {recipe.CurveJoinStopMinAngleDegrees:0.###}°～{recipe.CurveJoinStopMaxAngleDegrees:0.###}° 范围内零速 {curveJoinStops} 处");
        parts.Add(recipe.PreserveCorners
            ? $"两直线转角 {recipe.CornerStopMinAngleDegrees:0.###}°～{recipe.CornerStopMaxAngleDegrees:0.###}° 范围内零速 {cornerStops} 处"
            : "尖角保真关闭：不按直线转角范围停车");
        if (recipe.StopAtLineCurveTransition) parts.Add($"直线／曲线切换零速 {transitionStops} 处（相切也生效）");
        parts.Add("零速为规划约束，不代表轴已实际到位，也不构成光斑精度保证");
        return string.Join("；", parts) + "。";
    }

    /// <summary>
    /// 结点是否零速、属于哪类规则。优先级：引入段边界与轮廓边界一律连续通过；同一条平滑曲线／直线的
    /// 内部采样点不制造停点；直线—直线按尖角保真与角度范围、长度阈值；曲线—曲线按曲线保真与接缝范围；
    /// 直线↔曲线按独立的切换零速选项。
    /// </summary>
    public static CurveJunction Classify(IReadOnlyList<PlannedSegment> segments, int index, Recipe recipe)
    {
        var previous = segments[index - 1];
        var next = segments[index];
        if (previous.IsLeadIn != next.IsLeadIn)
            return None(0, false);
        var crossing = SourceCrossing(segments, index);
        var angle = TangentAngle(segments, index);
        if (crossing.Interior)
        {
            var interiorStraight = crossing.BothStraight;
            return new(false, false, false, false, !interiorStraight, interiorStraight, angle,
                interiorStraight ? "同一直线的内部细分点" : "同一平滑曲线的内部采样点");
        }
        var bothCurves = previous.Kind is SegmentSourceKind.Curve && next.Kind is SegmentSourceKind.Curve;
        var bothLines = previous.Kind is SegmentSourceKind.Line && next.Kind is SegmentSourceKind.Line;
        var mixed = !bothCurves && !bothLines;
        if (mixed)
        {
            if (recipe.StopAtLineCurveTransition)
                return new(true, false, false, true, false, false, angle, "直线／曲线类型切换零速（相切也生效）");
            // 切换零速关闭：保留尖角保真对混合类型真实折角的处理，但角度按源几何单侧切线求，
            // 且同一条几何方向连续（共线细分点）时不制造停点。两组新增角度范围不应用于混合类型。
            if (recipe.PreserveCorners && !previous.End.IsCurveSample &&
                !IsPaperDirectionContinuous(previous, next) &&
                CornerLengthSatisfied(segments, index, recipe))
                return new(true, true, false, false, false, false, angle, "混合类型真实折角（源几何方向不连续）");
            return None(angle, false);
        }
        if (bothCurves)
        {
            // 曲线—曲线接缝不被旧的通用尖角分支先行判为零速，否则曲线接缝范围不起作用。
            if (recipe.PreserveCurves && InCurveJoinRange(angle, recipe))
                return new(true, false, true, false, false, false, angle, "真实曲线接缝切向转角命中曲线接缝范围");
            return None(angle, false);
        }
        if (recipe.PreserveCorners && InCornerRange(angle, recipe) && CornerLengthSatisfied(segments, index, recipe))
            return new(true, true, false, false, false, false, angle, "两直线真实转角命中直线转角范围与最小直线长度");
        return None(angle, false);

        static CurveJunction None(double angle, bool interior) =>
            new(false, false, false, false, false, interior, angle, interior ? "内部采样点" : "不命中任何零速规则");
    }

    /// <summary>
    /// 两侧是否为同一条平滑曲线／直线的连续内部点。<c>IsCurveSample</c> 保证被检查的点本身是内部
    /// 采样点（实体端点不设置该标记）；两侧源曲线身份相同、且结点处的切线方向连续（夹角在统一数值
    /// 容差内）即说明没有真实接缝。凸角或多段线闭合点虽然身份相同，但它们的单侧切线相差很大，
    /// 因此仍按真实接缝处理。只有采样点、没有源几何的旧缓存退回原来的「两点弦方向共线」判据。
    /// </summary>
    private static (bool Interior, bool BothStraight) SourceCrossing(IReadOnlyList<PlannedSegment> segments, int index)
    {
        var previous = segments[index - 1];
        var next = segments[index];
        if (!next.Start.IsCurveSample) return (false, false);
        var left = previous.Source;
        var right = next.Source;
        if (!left.IsCurve && !right.IsCurve)
        {
            // 直线内部点：既要方向连续（共线），也不能是掉头——`IsPaperDirectionContinuous` 对
            // 反向共线同样成立，必须显式要求前后同向，否则 180° 掉头会被当成内部点而失去零速。
            var direction = (previous.End.U.Value - previous.Start.U.Value) * (next.End.U.Value - next.Start.U.Value) +
                (previous.End.V.Value - previous.Start.V.Value) * (next.End.V.Value - next.Start.V.Value);
            return (direction > 0 && IsPaperDirectionContinuous(previous, next), true);
        }
        if (!left.IsCurve || !right.IsCurve || !ReferenceEquals(left.Source, right.Source)) return (false, false);
        // 两侧身份相同但参数区间报不出来：不能确定是同一条曲线的连续内部点，按真实接缝处理（保守）。
        if (left.Range is null || right.Range is null) return (false, false);
        var angle = TangentAngle(segments, index);
        return (angle <= Recipe.AngleToleranceDegrees, false);
    }

    /// <summary>
    /// 结点处的行进方向转角（°）：θ = atan2(|t_in × t_out|, clamp(t_in·t_out, −1, 1))·180/π，
    /// 直行 0°、直角 90°、掉头 180°。始终在纸面坐标计算，不使用 X/A/B 混合单位向量。
    /// </summary>
    public static double TangentAngle(IReadOnlyList<PlannedSegment> segments, int index)
    {
        var incoming = NodeTangent(segments, index, outgoing: false);
        var outgoing = NodeTangent(segments, index, outgoing: true);
        return TangentAngle(incoming, outgoing);
    }

    public static double TangentAngle(PlanePoint? incoming, PlanePoint? outgoing)
    {
        if (incoming is not { } first || outgoing is not { } second) return 0;
        var length = Math.Sqrt(first.U * first.U + first.V * first.V) * Math.Sqrt(second.U * second.U + second.V * second.V);
        if (!double.IsFinite(length) || length <= 1e-18) return 0;
        var cross = Math.Abs(first.U * second.V - first.V * second.U) / length;
        var dot = Math.Clamp((first.U * second.U + first.V * second.V) / length, -1, 1);
        var degrees = Math.Atan2(cross, dot) * 180 / Math.PI;
        return double.IsFinite(degrees) ? degrees : 0;
    }

    /// <summary>
    /// 结点一侧的行进方向单位向量：有源曲线的段用源解析导数（单侧极限按该段自己的参数区间取内点），
    /// 直线段与引入段用真实行进方向。最大线段长度会把一条直线或一段曲线切成多段，单段弦方向并不等于
    /// 接合点处的真实方向，因此这里沿命令相邻、方向严格一致的细分段累计到真实连接点（方向不变时
    /// 向量相加与累计一致）。导数退化时返回 null，交由调用方按「无法确定」处理。
    /// </summary>
    public static PlanePoint? NodeTangent(IReadOnlyList<PlannedSegment> segments, int index, bool outgoing)
    {
        if (index < 0 || index >= segments.Count) return null;
        var step = outgoing ? 1 : -1;
        var cursor = outgoing ? index : index - 1;
        if (cursor < 0 || cursor >= segments.Count) return null;
        var start = outgoing ? segments[cursor].Start : segments[cursor].End;
        double du = 0;
        double dv = 0;
        while (cursor >= 0 && cursor < segments.Count)
        {
            var segment = segments[cursor];
            if (segment.Kind is SegmentSourceKind.Curve && segment.Source is { Source: { } curve, Range: { } range })
            {
                // 有源曲线的段：取该段自己端点处的一侧切线。源切线不可用时退回这一段自己的弦方向，
                // 相邻段不并入累计——曲线段不能与相邻弧段合成向量。
                return SourceTangent(curve, range, outgoing) ?? ChordDirection(segment);
            }
            var direction = ChordDirection(segment);
            if (direction is not { } unit) return null;
            du += unit.U * segment.PaperLength;
            dv += unit.V * segment.PaperLength;
            var following = cursor + step;
            if (following < 0 || following >= segments.Count) break;
            var neighbour = segments[following];
            if (segment.CommandIndex + step != neighbour.CommandIndex || segment.IsLeadIn != neighbour.IsLeadIn ||
                neighbour.Kind is SegmentSourceKind.Curve || !IsPaperDirectionContinuous(segment, neighbour))
                break;
            cursor = following;
        }
        var length = Math.Sqrt(du * du + dv * dv);
        if (!double.IsFinite(length) || length <= 1e-15) return null;
        return new(du / length, dv / length);

        static PlanePoint? ChordDirection(PlannedSegment segment)
        {
            var x = segment.End.U.Value - segment.Start.U.Value;
            var y = segment.End.V.Value - segment.Start.V.Value;
            var length = Math.Sqrt(x * x + y * y);
            return double.IsFinite(length) && length > 1e-15 ? new(x / length, y / length) : null;
        }
    }

    private static PlanePoint? SourceTangent(SourceCurve curve, ParameterRange range, bool outgoing)
    {
        var parameter = outgoing ? range.From : range.To;
        if (!curve.TryTangent(parameter, out var raw, out _)) return null;
        // 行进方向切向量 = ±C'(p)：参数沿行进方向递减时取反。单侧性已经由「取该段自己的端点参数」
        // 给出（前段的末端、后段的起端），不需要再向段内退步，更不能按「哪一端更靠内」二次翻转符号。
        var sign = ParameterIncreases(curve, range) ? 1 : -1;
        var tangent = new PlanePoint(raw.U * sign, raw.V * sign);
        return double.IsFinite(tangent.U) && double.IsFinite(tangent.V) ? tangent : null;
    }

    /// <summary>该段的参数是否沿行进方向增大。周期参数按「折算到最近分支后的区间方向」判定，避免整周歧义。</summary>
    private static bool ParameterIncreases(SourceCurve curve, ParameterRange range) => range.To > range.From;

    /// <summary>结点两侧按源曲线不可区分（相切）时为真：用于混合类型不用采样弦制造假尖角。</summary>
    private static bool IsTangent(double angleDegrees) => angleDegrees <= Recipe.AngleToleranceDegrees;

    public static bool InCornerRange(double angleDegrees, Recipe recipe) =>
        angleDegrees > 0 &&
        angleDegrees >= recipe.CornerStopMinAngleDegrees - Recipe.AngleToleranceDegrees &&
        angleDegrees <= recipe.CornerStopMaxAngleDegrees + Recipe.AngleToleranceDegrees;

    public static bool InCurveJoinRange(double angleDegrees, Recipe recipe) =>
        angleDegrees > 0 &&
        angleDegrees >= recipe.CurveJoinStopMinAngleDegrees - Recipe.AngleToleranceDegrees &&
        angleDegrees <= recipe.CurveJoinStopMaxAngleDegrees + Recipe.AngleToleranceDegrees;

    /// <summary>
    /// 原有最小直线长度条件：下限只约束直线。已知曲线（终点带半径来源或源几何的圆/圆弧/椭圆/样条
    /// 采样段）不是折线，不参与下限判断；两侧都是直线时要求同向共线细分段累计长度都长于下限。
    /// </summary>
    public static bool CornerLengthSatisfied(IReadOnlyList<PlannedSegment> segments, int index, Recipe recipe)
    {
        var minimum = recipe.CornerFidelityMinLineLengthMm;
        if (minimum <= 0) return true;
        if (IsCurveSide(segments[index - 1]) || IsCurveSide(segments[index])) return true;
        return StraightLineLength(segments, index, -1) > minimum && StraightLineLength(segments, index, 1) > minimum;

        static bool IsCurveSide(PlannedSegment segment) =>
            segment.Kind is SegmentSourceKind.Curve || segment.End.IncomingCurveRadiusMm is not null;
    }

    /// <summary>
    /// 接合点一侧的直线长度（纸面 mm）：从该侧相邻的执行段起，沿命令相邻、同为亮光（或同为引入）、
    /// 方向严格一致（共线）的细分段累计。最大线段长度会把一条图元直线切成多段，单段长度因此可能远
    /// 小于这条直线本身；下限若按执行段比较，一条长直线的细分点会被误当成微段而失去尖角保真，
    /// 所以这里按累计的整条直线比较。命令相邻保证不跨过空移、门控命令与轮廓边界把两条平行线算成一线。
    /// </summary>
    public static double StraightLineLength(IReadOnlyList<PlannedSegment> segments, int index, int step)
    {
        var cursor = step < 0 ? index - 1 : index;
        if (cursor < 0 || cursor >= segments.Count) return 0;
        var total = segments[cursor].PaperLength;
        while (true)
        {
            var following = cursor + step;
            if (following < 0 || following >= segments.Count) return total;
            var left = step < 0 ? segments[following] : segments[cursor];
            var right = step < 0 ? segments[cursor] : segments[following];
            if (left.CommandIndex + 1 != right.CommandIndex || left.IsLeadIn != right.IsLeadIn ||
                !IsPaperDirectionContinuous(left, right))
                return total;
            total += segments[following].PaperLength;
            cursor = following;
        }
    }

    public static bool IsPaperDirectionContinuous(PlannedSegment previous, PlannedSegment next) =>
        Math.Abs((previous.End.U.Value - previous.Start.U.Value) / previous.PaperLength -
                 (next.End.U.Value - next.Start.U.Value) / next.PaperLength) <= 1e-8 &&
        Math.Abs((previous.End.V.Value - previous.Start.V.Value) / previous.PaperLength -
                 (next.End.V.Value - next.Start.V.Value) / next.PaperLength) <= 1e-8;

    /// <summary>
    /// 非零通过时的结点速度因子：方向变化越大通过速度越低。曲线—曲线接缝在曲线保真开启时不再叠加
    /// 该因子——曲线接缝是否停车由源切向转角范围单独决定，避免旧通用规则绕过新范围。
    /// </summary>
    private static double PassByFactor(IReadOnlyList<PlannedSegment> segments, int index, Recipe recipe)
    {
        var previous = segments[index - 1];
        var next = segments[index];
        if (recipe.PreserveCurves && previous.Kind is SegmentSourceKind.Curve && next.Kind is SegmentSourceKind.Curve) return 1;
        var previousU = (previous.End.U.Value - previous.Start.U.Value) / previous.PaperLength;
        var previousV = (previous.End.V.Value - previous.Start.V.Value) / previous.PaperLength;
        var nextU = (next.End.U.Value - next.Start.U.Value) / next.PaperLength;
        var nextV = (next.End.V.Value - next.Start.V.Value) / next.PaperLength;
        var dot = Math.Clamp(previousU * nextU + previousV * nextV, -1, 1);
        return Math.Sqrt((1 + dot) / 2);
    }

    /// <summary>
    /// 单段巡航上限：<c>v ≤ min(画曲线速度, sqrt(向心加速度上限 / κmax))</c>。已知曲率上界精确可求时按参数
    /// 区间求解；已有半径来源时退回保守的 <c>sqrt(a·R)</c>。向心上限为 null（配方未启用）时不做向心限速、
    /// 直接返回画曲线速度；两者都不成立（既无参数区间又无半径）时返回 null，由调用方按明确失败或保守限速
    /// 处理，不允许当作零曲率高速通过。
    /// </summary>
    public static double? CurvatureCap(PlannedSegment segment, Recipe recipe)
    {
        var centripetal = recipe.EffectiveCurveCentripetalAccelerationMmPerSecondSquared;
        if (segment.Source is { Source: { } curve, Range: { } range })
        {
            var interval = curve.CurvatureInterval(range.From, range.To);
            if (interval.Error is null && double.IsFinite(interval.MaxCurvaturePerMm))
            {
                var curvature = interval.MaxCurvaturePerMm;
                return curvature <= 0
                    ? recipe.EffectiveCurveSpeedMmPerSecond
                    : Math.Min(recipe.EffectiveCurveSpeedMmPerSecond, Math.Sqrt(centripetal / curvature));
            }
        }
        if (segment.End.IncomingCurveRadiusMm is { } radius && double.IsFinite(radius) && radius > 0)
            return Math.Min(recipe.EffectiveCurveSpeedMmPerSecond, Math.Sqrt(centripetal * radius));
        return null;
    }

    /// <summary>
    /// 单段巡航上限（纸面 mm/s）。曲线保真开启时对已知源几何按曲率限速；关闭时保留原有「曲线速度 +
    /// 半径上限」行为（向心上限未启用时不做向心限速）。普通无来源折线一律按画直线速度，不自动拟合为曲线。
    /// </summary>
    public static double DrawingCruiseSpeed(PlannedSegment segment, Recipe recipe)
    {
        if (recipe.PreserveCurves)
        {
            if (segment.Kind is SegmentSourceKind.Curve && CurvatureCap(segment, recipe) is { } cap) return cap;
            return segment.Kind is SegmentSourceKind.Curve
                ? recipe.EffectiveCurveSpeedMmPerSecond
                : recipe.DrawingSpeedMmPerSecond;
        }
        // 曲线保真关闭：保留旧行为——有半径来源的曲线段才用画曲线速度与向心限速，其余按画直线速度。
        if (segment.End.IncomingCurveRadiusMm is { } radius && double.IsFinite(radius) && radius > 0)
            return Math.Min(recipe.EffectiveCurveSpeedMmPerSecond,
                Math.Sqrt(recipe.EffectiveCurveCentripetalAccelerationMmPerSecondSquared * radius));
        return recipe.DrawingSpeedMmPerSecond;
    }

    /// <summary>
    /// 绘制段的纸面曲率限速上界（mm/s）：曲线保真关闭或向心上限未启用时为 null（不做曲率限速），
    /// 开启时对已知曲率给出上限，曲率为零（局部直线）时给 null 表示无向心限制。
    /// 供独立速度校验读取最终计划的逐段上限。
    /// </summary>
    public static double? PaperCurvatureSpeedLimit(PlannedSegment segment, Recipe recipe)
    {
        if (!recipe.PreserveCurves || segment.Kind is not SegmentSourceKind.Curve) return null;
        var centripetal = recipe.EffectiveCurveCentripetalAccelerationMmPerSecondSquared;
        if (segment.Source is { Source: { } curve, Range: { } range })
        {
            var interval = curve.CurvatureInterval(range.From, range.To);
            if (interval.Error is null && double.IsFinite(interval.MaxCurvaturePerMm))
                return interval.MaxCurvaturePerMm <= 0 ? null : Math.Sqrt(centripetal / interval.MaxCurvaturePerMm);
        }
        return null;
    }

    /// <summary>
    /// 本段是否正被源几何曲率限速约束。后续任何阶段（局部轴动态降速、自动调整 X 往返）只能保留或
    /// 收紧这个限速，不得把速度重新抬高到曲率上限以上。
    /// </summary>
    public static bool IsCurvatureLimited(PlannedSegment segment, Recipe recipe)
    {
        if (!recipe.PreserveCurves || segment.Kind is not SegmentSourceKind.Curve) return false;
        var cap = CurvatureCap(segment, recipe);
        return cap is { } value && value < recipe.EffectiveCurveSpeedMmPerSecond * (1 - 1e-12);
    }

    private static void AddReason(List<string> reasons, string reason)
    {
        if (reasons.Any(existing => existing == reason)) return;
        if (reasons.Count >= 8) return;
        reasons.Add(reason);
    }

    private static double ReachableSpeed(double terminalSpeed, double length, double acceleration) =>
        Math.Sqrt(Math.Max(0, terminalSpeed * terminalSpeed + 2 * acceleration * length));
}
