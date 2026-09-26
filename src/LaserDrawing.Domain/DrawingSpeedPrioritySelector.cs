namespace LaserDrawing.Domain;

public sealed record DrawingSpeedPriorityInfo(
    double RequestedMinX, double RequestedMaxX, int RequestedRoundTrips,
    double ActualMinX, double ActualMaxX, int ActualRoundTrips, double SpeedScale, string Reason);

/// <summary>只选已完整核验的候选：先次数、再对称缩程、最后固定 X 降速。不修改用户设定。</summary>
public static class DrawingSpeedPrioritySelector
{
    public static (PlanSnapshot Plan, DrawingSpeedPriorityInfo Info) Select(
        double minX, double maxX, int initialRoundTrips,
        Func<double, double, int, double, PlanSnapshot> planCandidate, CancellationToken cancellationToken)
    {
        if (!double.IsFinite(minX) || !double.IsFinite(maxX) || minX > maxX ||
            initialRoundTrips < 0 || initialRoundTrips > XReciprocationSettings.MaxRoundTrips)
            throw new PlanningException("绘图速度优先的范围或次数无效。", PlanningFailureCategory.InvalidInput);
        var center = minX / 2 + maxX / 2;
        string? lastFailure = null;
        for (var count = initialRoundTrips; count >= 1 && minX < maxX; count--)
            if (Try(minX, maxX, count, 1) is { } full)
                return Result(full, minX, maxX, count, 1);

        if (initialRoundTrips > 0 && minX < maxX)
            foreach (var fraction in new[] { .75, .5, .25, .125, .0625, .03125, .015625 })
            {
                var half = (maxX - minX) * fraction / 2;
                if (Try(center - half, center + half, 1, 1) is { } shortened)
                    return Result(shortened, center - half, center + half, 1, 1);
            }
        if (Try(center, center, 0, 1) is { } stationary)
            return Result(stationary, center, center, 0, 1);

        var lower = .01;
        var upper = 1.0;
        var feasible = Try(center, center, 0, lower)
            ?? throw new PlanningException($"绘图速度优先：X 行程已缩至零，降速后仍无法执行。{lastFailure}",
                PlanningFailureCategory.DynamicInfeasible);
        for (var i = 0; i < 12; i++)
        {
            var scale = (lower + upper) / 2;
            if (Try(center, center, 0, scale) is { } candidate)
            {
                feasible = candidate;
                lower = scale;
            }
            else upper = scale;
        }
        return Result(feasible, center, center, 0, lower);

        PlanSnapshot? Try(double min, double max, int count, double speed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return planCandidate(min, max, count, speed); }
            catch (PlanningException ex) when (ex.Category is PlanningFailureCategory.DynamicInfeasible
                or PlanningFailureCategory.TrajectoryInfeasible)
            {
                lastFailure = ex.Message;
                return null;
            }
        }

        (PlanSnapshot, DrawingSpeedPriorityInfo) Result(PlanSnapshot plan, double min, double max, int count, double speed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var motion = count == 0 ? $"X 固定在 {min:F2} mm（行程 0，往返 0 次）"
                : $"X 实际范围 {min:F2}–{max:F2} mm，往返 {count} 次";
            var reason = speed == 1 ? $"绘图速度优先：保持设定绘图速度；{motion}。"
                : $"绘图速度优先：X 行程已缩至零，A/B 仍受动态限制，绘图速度已降低至 {speed:P1}；{motion}。";
            return (plan, new(minX, maxX, initialRoundTrips, min, max, count, speed, reason));
        }
    }
}
