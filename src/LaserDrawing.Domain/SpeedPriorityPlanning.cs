using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LaserDrawing.Domain;

public sealed partial class TrajectoryPlanner
{
    private PlanSnapshot PlanSpeedPriority(IReadOnlyList<IReadOnlyList<PaperPoint>> contours,
        PaperSetup setup, Recipe recipe, XReciprocationSettings requested, AxisDynamicLimits? limits,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (limits is not { IsUsable: true })
            throw new PlanningException("X 往返优化需要可用的 X/A/B 速度与加速度参数，请刷新设备参数。",
                PlanningFailureCategory.InvalidInput);
        var errors = setup.Validate().Concat(recipe.Validate())
            .Concat(requested.Enabled ? requested.Validate() : []).ToArray();
        if (errors.Length > 0) throw new PlanningException(string.Join(" ", errors), PlanningFailureCategory.InvalidInput);
        var specified = kinematics as IXSpecifiedKinematicsModel
            ?? throw new PlanningException("绘图速度优先需要支持指定 X 的结构模型。", PlanningFailureCategory.InvalidInput);
        var initial = requested.Enabled ? requested.RoundTrips : 0;
        if (requested.Enabled && requested.CountMode == XRoundTripCountMode.Auto)
        {
            var baseline = PlanFixedX(contours, setup, recipe, limits, token);
            var strategy = requested.AutoStrategy!;
            initial = (int)Math.Clamp(Math.Floor(baseline.EffectiveDrawingSeconds / strategy.TargetPeriodSeconds + .5),
                strategy.MinRoundTrips, strategy.MaxRoundTrips);
        }
        var min = requested.Enabled ? requested.MinX.Value : setup.CenterX.Value;
        var max = requested.Enabled ? requested.MaxX.Value : setup.CenterX.Value;
        var canonical = RemoveCollinearPoints(contours, token);
        var (plan, info) = DrawingSpeedPrioritySelector.Select(min, max, setup.CenterX.Value, initial, (lo, hi, count, _) =>
        {
            var settings = requested with
            {
                Enabled = true, MinX = new(lo), MaxX = new(hi), RoundTrips = Math.Max(1, count),
                CountMode = XRoundTripCountMode.Manual, AutoStrategy = null, AllowStationaryCandidate = count == 0
            };
            // 选项一只改变 X 次数/行程。若所有候选都超限，只有在选项二开启时才允许固定 X 的
            // 局部动态限速；绝不按比例缩放整张图、空走或待机速度。
            if (count == 0 && requested.LocalDynamicSlowdown)
            {
                try
                {
                    ValidatePriorityDynamics(canonical, setup, recipe, settings, specified, limits, token);
                    return PlanReciprocated(contours, setup, recipe, settings with { LocalDynamicSlowdown = false }, null,
                        token, estimationLimits: limits);
                }
                catch (PlanningException error) when (error.Category == PlanningFailureCategory.DynamicInfeasible)
                {
                    // 选项一已穷尽到固定 X；现在才进入选项二的局部限速，且仅作用于亮光绘制段。
                    return PlanReciprocated(contours, setup, recipe, settings with { LocalDynamicSlowdown = true }, limits,
                        token, estimationLimits: limits);
                }
            }
            ValidatePriorityDynamics(canonical, setup, recipe, settings, specified, limits, token);
            return PlanReciprocated(contours, setup, recipe, settings with { LocalDynamicSlowdown = false }, null,
                token, estimationLimits: limits);
        }, token);
        if (plan.LocalDynamicSlowdown is { } local)
            info = info with
            {
                Reason = $"绘图速度优先已将 X 固定在 {info.ActualMinX:F2} mm；" +
                    $"固定 X 后仍有动态超限，{local.Reason}"
            };
        // 身份只包含数值策略结果；中文提示的数字格式会随区域设置改变，不应改变计划身份。
        var material = JsonSerializer.Serialize(new
        {
            plan.Hash, Requested = requested, Recipe = recipe, Limits = limits, Version = 2,
            info.RequestedRoundTrips, info.ActualMinX, info.ActualMaxX, info.ActualRoundTrips, info.SpeedScale
        });
        return plan with
        {
            Hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material))),
            DrawingSpeedPriority = info,
            XReciprocation = plan.XReciprocation! with
            { RoundTrips = info.ActualRoundTrips, SpeedScale = info.SpeedScale, Mode = requested.CountMode }
        };
    }

    // 动态估算使用独立的纸面弧长网格；不使用用于控制器投影精度的细分点距。
    // 使用与执行相同的转角选项；尖角保真在转角零速衔接，其余位置计算连续曲率。
    private void ValidatePriorityDynamics(IReadOnlyList<IReadOnlyList<PaperPoint>> contours,
        PaperSetup setup, Recipe recipe, XReciprocationSettings settings, IXSpecifiedKinematicsModel model,
        AxisDynamicLimits limits, CancellationToken token)
    {
        var total = contours.Sum(c => c.Zip(c.Skip(1), Distance).Sum());
        if (!double.IsFinite(total) || total <= 0)
            throw new PlanningException("绘图速度优先需要有效的绘制轨迹。", PlanningFailureCategory.InvalidInput);
        // 每次余弦往返至少 64 个动态样本，纸面步长最多 5 mm；与 MaxSegmentLengthMm 无关。
        var spacing = Math.Min(5, total / (64 * settings.RoundTrips));
        var offset = 0.0;
        var sampled = 0;
        var commands = new List<MotionCommand>();
        var drawing = new List<(PlannedSegment Segment, double StartProgress, double EndProgress)>();
        foreach (var contour in contours)
        {
            if (contour.Count < 2) throw new PlanningException("每个轨迹轮廓至少需要两个点。", PlanningFailureCategory.InvalidInput);
            var start = contour[0];
            var previous = Solve(start, offset, null);
            commands.Add(new(previous, LaserGate.Off));
            var segments = new List<PlannedSegment>();
            for (var edge = 1; edge < contour.Count; edge++)
            {
                var from = contour[edge - 1];
                var to = contour[edge];
                var length = Distance(from, to);
                if (length <= 1e-9) throw new PlanningException("轨迹不能包含零长度绘制段。", PlanningFailureCategory.InvalidInput);
                var steps = Math.Ceiling(length / spacing);
                if (!double.IsFinite(steps) || steps > MaximumExecutionPointCount - sampled)
                    throw new PlanningException("动态核验采样点数超过上限。", PlanningFailureCategory.TrajectoryInfeasible);
                for (var step = 1; step <= (int)steps; step++)
                {
                    token.ThrowIfCancellationRequested();
                    sampled++;
                    var end = LerpPoint(from, to, step / steps);
                    var arc = offset + length * step / steps;
                    var axes = Solve(end, arc, previous);
                    commands.Add(new(axes, LaserGate.On));
                    var segment = new PlannedSegment(commands.Count - 1, start, end, previous, axes);
                    segments.Add(segment);
                    drawing.Add((segment, (arc - length / steps) / total, arc / total));
                    start = end;
                    previous = axes;
                }
                offset += length;
            }
            ApplySpeedProfiles(commands, segments, recipe, limits);
        }
        var violations = FindDynamicViolations(commands, drawing, recipe, settings, total, setup.CenterX.Value, limits);
        // 与规划同口径的转角判定需要整条命令序列（转角下限按同一侧共线细分段累计），先物化一次。
        var ordered = drawing.Select(entry => entry.Segment).ToArray();
        for (var i = 0; i < drawing.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var s = drawing[i].Segment;
            var profile = commands[s.CommandIndex].SpeedProfile!;
            var mapping = s.AxisLength / s.PaperLength;
            var peak = Math.Min(profile.CruiseSpeed / mapping, Math.Sqrt(Math.Max(0,
                recipe.CornerAccelerationMmPerSecondSquared * s.PaperLength +
                (Math.Pow(profile.StartSpeed / mapping, 2) + Math.Pow(profile.EndSpeed / mapping, 2)) / 2)));
            var aSlope = (s.EndAxes.A.Value - s.StartAxes.A.Value) / s.PaperLength;
            var bSlope = (s.EndAxes.B.Value - s.StartAxes.B.Value) / s.PaperLength;
            Check("A", peak * Math.Abs(aSlope), limits.ASpeedDegreesPerSecond);
            Check("B", peak * Math.Abs(bSlope), limits.BSpeedDegreesPerSecond);
            var aCurve = 0.0;
            var bCurve = 0.0;
            // 零速转角两侧分别核验切向加速度，不把静止换向当作高速曲率。
            if (i > 0 && drawing[i - 1].Segment.CommandIndex + 1 == s.CommandIndex &&
                (!recipe.PreserveCorners || !MustStopAtCorner(ordered, i, recipe)))
            {
                var p = drawing[i - 1].Segment;
                // 已知曲线使用局部巡航上限；否则按直线/曲线速度中较大者保守核验。
                var curvatureSpeed = recipe.PreserveCorners && p.End.IncomingCurveRadiusMm is not null &&
                    s.End.IncomingCurveRadiusMm is not null
                    ? Math.Max(profile.CruiseSpeed / mapping,
                        commands[p.CommandIndex].SpeedProfile!.CruiseSpeed / (p.AxisLength / p.PaperLength))
                    : Math.Max(recipe.DrawingSpeedMmPerSecond, recipe.EffectiveCurveSpeedMmPerSecond);
                var factor = curvatureSpeed * curvatureSpeed / ((s.PaperLength + p.PaperLength) / 2);
                aCurve = factor * Math.Abs(aSlope - (p.EndAxes.A.Value - p.StartAxes.A.Value) / p.PaperLength);
                bCurve = factor * Math.Abs(bSlope - (p.EndAxes.B.Value - p.StartAxes.B.Value) / p.PaperLength);
            }
            Check("A", recipe.CornerAccelerationMmPerSecondSquared * Math.Abs(aSlope) + aCurve, limits.AAccelDegreesPerSecondSquared);
            Check("B", recipe.CornerAccelerationMmPerSecondSquared * Math.Abs(bSlope) + bCurve, limits.BAccelDegreesPerSecondSquared);

            // 选项一不下发逐段 ACCEL；控制器会按当前 BASE=X 的实际 ACCEL 成形，而非按配方转角
            // 加速度。因此候选核验必须额外覆盖该真实向量加速度，避免“配方较慢、控制器实际较快”虚通过。
            var vectorAcceleration = limits.XAccelMmPerSecondSquared;
            Check("A", vectorAcceleration * Math.Abs(s.EndAxes.A.Value - s.StartAxes.A.Value) / s.AxisLength + aCurve,
                limits.AAccelDegreesPerSecondSquared);
            Check("B", vectorAcceleration * Math.Abs(s.EndAxes.B.Value - s.StartAxes.B.Value) / s.AxisLength + bCurve,
                limits.BAccelDegreesPerSecondSquared);
        }
        if (violations.Count > 0)
            throw new PlanningException("动态核验未通过：" + string.Join("；", violations.GroupBy(v => v.Axis).Select(g =>
                $"{g.Key} 轴需求超出上限（最大比例 {g.Max(v => v.Demand / v.Limit):F2}）")), PlanningFailureCategory.DynamicInfeasible);

        AxisPoint Solve(PaperPoint point, double arc, AxisPoint? prior)
        {
            token.ThrowIfCancellationRequested();
            var result = model.InverseAtX(point, setup, settings.XAt(arc / total, setup.CenterX.Value), prior);
            return result.IsSuccess ? result.Value! : throw new PlanningException(result.Error, PlanningFailureCategory.TrajectoryInfeasible);
        }
        void Check(string axis, double demand, double limit)
        {
            if (!double.IsFinite(demand) || demand > limit) violations.Add((axis, demand, limit));
        }
    }

    private static double Distance(PaperPoint a, PaperPoint b) =>
        Math.Sqrt(Math.Pow(b.U.Value - a.U.Value, 2) + Math.Pow(b.V.Value - a.V.Value, 2));

    private static IReadOnlyList<IReadOnlyList<PaperPoint>> RemoveCollinearPoints(
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours, CancellationToken token)
    {
        var result = new List<IReadOnlyList<PaperPoint>>();
        foreach (var contour in contours)
        {
            var points = new List<PaperPoint>();
            foreach (var point in contour)
            {
                token.ThrowIfCancellationRequested();
                if (!double.IsFinite(point.U.Value) || !double.IsFinite(point.V.Value))
                    throw new PlanningException("轨迹坐标必须为有限数值。", PlanningFailureCategory.InvalidInput);
                while (points.Count >= 2)
                {
                    var a = points[^2]; var b = points[^1];
                    var left = Distance(a, b); var right = Distance(b, point);
                    if (left <= 1e-9 || right <= 1e-9) break;
                    var du = (b.U.Value - a.U.Value) / left - (point.U.Value - b.U.Value) / right;
                    var dv = (b.V.Value - a.V.Value) / left - (point.V.Value - b.V.Value) / right;
                    if (Math.Abs(du) > 1e-9 || Math.Abs(dv) > 1e-9) break;
                    points.RemoveAt(points.Count - 1);
                }
                points.Add(point);
            }
            result.Add(points);
        }
        return result;
    }
}
