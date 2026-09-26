namespace LaserDrawing.Domain;

/// <summary>
/// 自动往返次数选择的结果快照：策略与参数、初始候选、基准/选定有效绘图时长、增时比例与选择原因。
/// 模式与最终次数记录在 <see cref="XReciprocationPlanInfo"/>；非空即表示本计划为自动选择结果。
/// </summary>
public sealed record XRoundTripAutoSelection(
    XRoundTripAutoStrategy Strategy,
    int InitialCandidate,
    double BaselineSeconds,
    double SelectedSeconds,
    double IncreaseRatio,
    int AttemptedCandidates,
    string Reason,
    IReadOnlyList<string> RejectedCandidates);

/// <summary>
/// 确定性的自动次数选择：以固定 X=Xc 基准计划的有效绘图时长 T0 按目标周期初选 N0，
/// 再从 N0 向下逐候选用完整往返规划器核验，选定第一个完整可执行且增时不超过允许比例的候选。
/// 只向下递减、不用降速后的时长反向加次；N=1 是演示目标的明确例外（可执行即接受并提示）。
/// 每个候选必须完整规划与核验，不复用上一候选结果；取消随时向上传播。
/// </summary>
public static class XRoundTripAutoSelector
{
    /// <summary>
    /// 执行自动选择。<paramref name="planCandidate"/> 是复用的固定次数规划入口：给定次数返回完整计划
    /// （含动态核验与同步降速），失败抛 <see cref="PlanningException"/>。基准计划由调用方先行规划，
    /// 其 <see cref="PlanSnapshot.EffectiveDrawingSeconds"/> 即 T0。
    /// </summary>
    public static (PlanSnapshot Plan, XRoundTripAutoSelection Selection) Select(
        PlanSnapshot baseline,
        XRoundTripAutoStrategy strategy,
        Func<int, CancellationToken, PlanSnapshot> planCandidate,
        CancellationToken cancellationToken)
    {
        var baselineSeconds = baseline.EffectiveDrawingSeconds;
        if (!double.IsFinite(baselineSeconds) || baselineSeconds <= 0)
            throw new PlanningException("自动次数估时基准无效：基准计划不包含有效的有效绘图时长。", PlanningFailureCategory.InvalidInput);

        // 正数四舍五入（floor(x+0.5)），避免不同舍入规则在 .5 处产生歧义；次数是可达演示节奏与
        // 运动负担之间的策略选择，不承诺严格周期。
        var initial = (int)Math.Floor(baselineSeconds / strategy.TargetPeriodSeconds + 0.5);
        initial = Math.Clamp(initial, strategy.MinRoundTrips, strategy.MaxRoundTrips);

        var rejected = new List<string>();
        var attempted = 0;
        for (var roundTrips = initial; roundTrips >= strategy.MinRoundTrips; roundTrips--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            attempted++;
            PlanSnapshot candidate;
            try
            {
                candidate = planCandidate(roundTrips, cancellationToken);
            }
            catch (PlanningException error) when (error.Category is PlanningFailureCategory.TrajectoryInfeasible
                or PlanningFailureCategory.DynamicInfeasible)
            {
                // 与轨迹分配相关的失败：记录原因后尝试更少次数；候选减少不一定更可行，逐个完整验证。
                // 取消与程序缺陷、IO 等非候选异常不被这里掩盖，原样向上传播。
                rejected.Add($"{roundTrips} 次：{error.Message}");
                continue;
            }

            var selectedSeconds = candidate.EffectiveDrawingSeconds;
            var increaseRatio = selectedSeconds / baselineSeconds - 1;
            if (increaseRatio <= strategy.AcceptableIncreaseRatio || roundTrips == strategy.MinRoundTrips)
            {
                var reason = increaseRatio <= strategy.AcceptableIncreaseRatio
                    ? $"按基准有效绘图 {baselineSeconds:F1} 秒与目标周期 {strategy.TargetPeriodSeconds:0.#} 秒初选 {initial} 次，" +
                      $"核验后选定 {roundTrips} 次（预计有效绘图 {selectedSeconds:F1} 秒，较基准 {FormatRatio(increaseRatio)}）"
                    : "图形较短或运动约束较紧，为完成一次 X 往返已降低绘图速度";
                var selection = new XRoundTripAutoSelection(strategy, initial, baselineSeconds, selectedSeconds,
                    increaseRatio, attempted, reason, rejected.ToArray());
                return (candidate with { AutoSelection = selection }, selection);
            }
            // 可行但增时超限：接受会明显拖慢演示，继续尝试更少次数；不因该候选已降速而反向加次。
            rejected.Add($"{roundTrips} 次：预计有效绘图 {selectedSeconds:F1} 秒，较基准 {FormatRatio(increaseRatio)}，" +
                         $"超过允许的 {strategy.AcceptableIncreaseRatio:P0}");
        }

        var attemptedRange = initial - strategy.MinRoundTrips + 1;
        var summary = string.Join("；", rejected.TakeLast(3));
        throw new PlanningException(
            $"自动往返次数选择失败：{attemptedRange} 个候选（{strategy.MinRoundTrips}–{initial} 次）均无法完整执行。{summary}" +
            "请调整 X 范围、绘制速度或改用手动次数。",
            PlanningFailureCategory.TrajectoryInfeasible);
    }

    private static string FormatRatio(double ratio) =>
        ratio <= 0 ? "无增时" : $"增加 {ratio:P0}";
}
