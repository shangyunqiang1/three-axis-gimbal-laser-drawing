namespace LaserDrawing.Domain;

public sealed record DrawingSpeedPriorityInfo(
    double RequestedMinX, double RequestedMaxX, int RequestedRoundTrips,
    double ActualMinX, double ActualMaxX, int ActualRoundTrips, double SpeedScale, string Reason);

/// <summary>只选已完整核验的候选：先次数、再按纸面中心对称缩程、最后固定 X=Xc。不修改用户设定或配方速度。</summary>
public static class DrawingSpeedPrioritySelector
{
    public static (PlanSnapshot Plan, DrawingSpeedPriorityInfo Info) Select(
        double minX, double maxX, double centerX, int initialRoundTrips,
        Func<double, double, int, double, PlanSnapshot> planCandidate, CancellationToken cancellationToken)
    {
        if (!double.IsFinite(minX) || !double.IsFinite(maxX) || minX > maxX ||
            !double.IsFinite(centerX) ||
            initialRoundTrips < 0 || initialRoundTrips > XReciprocationSettings.MaxRoundTrips)
            throw new PlanningException("绘图速度优先的范围或次数无效。", PlanningFailureCategory.InvalidInput);
        // 缩程以纸面中心 Xc 为对称中心：余弦分配自 Xc 起止，任何候选范围都必须包含 Xc，
        // 缩到零即退化为固定 X=Xc（与关闭往返的兼容路径一致）。
        var left = centerX - minX;
        var right = maxX - centerX;
        string? lastFailure = null;
        for (var count = initialRoundTrips; count >= 1 && minX < maxX; count--)
            if (Try(minX, maxX, count, 1) is { } full)
                return Result(full, minX, maxX, count, 1);

        if (initialRoundTrips > 0 && minX < maxX)
            foreach (var fraction in new[] { .75, .5, .25, .125, .0625, .03125, .015625 })
            {
                var low = centerX - left * fraction;
                var high = centerX + right * fraction;
                if (Try(low, high, 1, 1) is { } shortened)
                    return Result(shortened, low, high, 1, 1);
            }
        if (Try(centerX, centerX, 0, 1) is { } stationary)
            return Result(stationary, centerX, centerX, 0, 1);

        throw new PlanningException($"绘图速度优先：X 行程已缩至零后仍超出动态限制。{lastFailure}",
            PlanningFailureCategory.DynamicInfeasible);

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
            var reason = $"绘图速度优先：保持设定绘图速度；{motion}。";
            return (plan, new(minX, maxX, initialRoundTrips, min, max, count, speed, reason));
        }
    }
}
