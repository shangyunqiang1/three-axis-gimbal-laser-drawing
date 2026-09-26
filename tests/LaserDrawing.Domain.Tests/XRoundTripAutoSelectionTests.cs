using LaserDrawing.Domain;

namespace LaserDrawing.Domain.Tests;

/// <summary>
/// X 自动往返次数选择：策略参数校验、初选公式的 8/30/60/120 秒基线与舍入边界、候选回退、
/// 一次往返例外、全部失败摘要、取消与输入错误传播；以及基于真实结构模型与完整规划器的集成案例
/// （短图/长图/需降速图形/哈希确定性/采样密度稳定性/换向端点）。
/// </summary>
public class XRoundTripAutoSelectionTests
{
    private static readonly PaperSetup Setup = new(new(1000), new(0), new(800), new(600), new(75), new(0), "structure-v1");
    private static readonly KinematicCalibration Calibration = new("recip-test-v1", SchemaVersion: 2, LaserOffsetZ: 55);
    private static readonly SoftLimits Travel = new(new(-100), new(200), new(-60), new(60), new(-40), new(40));
    private static readonly Recipe Recipe = new("test", 100, .2, EffectiveBufferCapacity: 512, MaxSegmentLengthMm: 50);

    /// <summary>对自动选择足够宽松、不触发同步降速的各轴动态参数。</summary>
    private static readonly AxisDynamicLimits GenerousLimits = new(5000, 5000, 180, 360, 180, 360);

    private static XReciprocationSettings AutoSettings(XRoundTripAutoStrategy? strategy = null) =>
        new(true, new(50), new(100), 1, CountMode: XRoundTripCountMode.Auto,
            AutoStrategy: strategy ?? XRoundTripAutoStrategy.Default);

    // ---------- 策略参数校验 ----------

    [Fact]
    public void Auto_strategy_rejects_nonpositive_period_and_negative_ratio()
    {
        Assert.Empty(XRoundTripAutoStrategy.Default.Validate());
        Assert.NotEmpty(new XRoundTripAutoStrategy(0, .2).Validate());                       // 周期必须为正
        Assert.NotEmpty(new XRoundTripAutoStrategy(double.NaN, .2).Validate());              // 周期必须有限
        Assert.NotEmpty(new XRoundTripAutoStrategy(15, -0.01).Validate());                   // 增时比例不能为负
        Assert.NotEmpty(new XRoundTripAutoStrategy(15, double.PositiveInfinity).Validate()); // 增时比例必须有限
        Assert.NotEmpty(new XRoundTripAutoStrategy(15, .2, MinRoundTrips: 0).Validate());    // 最小次数下界
        Assert.NotEmpty(new XRoundTripAutoStrategy(15, .2, MinRoundTrips: 3, MaxRoundTrips: 2).Validate()); // 上界小于下界
        Assert.NotEmpty(new XRoundTripAutoStrategy(15, .2, MaxRoundTrips: 11).Validate());   // 复用现有合法次数上限
    }

    [Fact]
    public void Auto_settings_require_a_valid_strategy_and_ignore_the_dormant_manual_count()
    {
        // 自动模式下手动次数是休眠数值：越界也不阻断（有效次数由选择器确定）。
        Assert.Empty(new XReciprocationSettings(true, new(50), new(100), 0,
            CountMode: XRoundTripCountMode.Auto, AutoStrategy: XRoundTripAutoStrategy.Default).Validate());
        // 缺少策略或策略非法必须在输入校验阶段被拒绝。
        Assert.NotEmpty(new XReciprocationSettings(true, new(50), new(100), 1, CountMode: XRoundTripCountMode.Auto).Validate());
        Assert.NotEmpty(new XReciprocationSettings(true, new(50), new(100), 1,
            CountMode: XRoundTripCountMode.Auto, AutoStrategy: new XRoundTripAutoStrategy(0, .2)).Validate());
        // 手动模式维持原校验。
        Assert.NotEmpty(new XReciprocationSettings(true, new(50), new(100), 0).Validate());
    }

    // ---------- 初选公式（选择器，桩规划入口） ----------

    /// <summary>构造只含有效绘图时长的基准/候选快照（桩：不关心缓冲块内容）。</summary>
    private static PlanSnapshot Snapshot(double effectiveSeconds) =>
        new("stub", "stub", [], TimeSpan.FromSeconds(effectiveSeconds)) { EffectiveDrawingSeconds = effectiveSeconds };

    private static int InitialCandidateForBaseline(double baselineSeconds, XRoundTripAutoStrategy? strategy = null)
    {
        var requested = new List<int>();
        var (_, selection) = XRoundTripAutoSelector.Select(
            Snapshot(baselineSeconds), strategy ?? XRoundTripAutoStrategy.Default,
            (roundTrips, _) => { requested.Add(roundTrips); return Snapshot(baselineSeconds); },
            CancellationToken.None);
        Assert.Equal(requested[0], selection.InitialCandidate);
        return selection.InitialCandidate;
    }

    [Fact]
    public void Initial_candidate_follows_the_baseline_duration()
    {
        // 15 秒目标周期：8/30/60/120 秒基准 → 1/2/4/8 次。
        Assert.Equal(1, InitialCandidateForBaseline(8));
        Assert.Equal(2, InitialCandidateForBaseline(30));
        Assert.Equal(4, InitialCandidateForBaseline(60));
        Assert.Equal(8, InitialCandidateForBaseline(120));
        // 上下限：0.5 秒 → 1 次；300 秒 → 上限 10 次。
        Assert.Equal(1, InitialCandidateForBaseline(0.5));
        Assert.Equal(XReciprocationSettings.MaxRoundTrips, InitialCandidateForBaseline(300));
    }

    [Fact]
    public void Half_way_durations_round_up_to_the_next_count()
    {
        // 正数四舍五入（floor(x+0.5)）：7.5/15+0.5=1.0 → 1；22.5/15+0.5=2.0 → 2；37.5/15+0.5=3.0 → 3。
        Assert.Equal(1, InitialCandidateForBaseline(7.5));
        Assert.Equal(2, InitialCandidateForBaseline(22.5));
        Assert.Equal(3, InitialCandidateForBaseline(37.5));
    }

    // ---------- 候选核验与回退（选择器，桩规划入口） ----------

    [Fact]
    public void First_feasible_candidate_within_the_increase_budget_is_frozen()
    {
        var baseline = Snapshot(60);
        var candidates = new Dictionary<int, PlanSnapshot>();
        var (plan, selection) = XRoundTripAutoSelector.Select(baseline, XRoundTripAutoStrategy.Default,
            (roundTrips, _) =>
            {
                // N=4 增时 30%（超限），N=3 增时 10%（可接受）。
                var seconds = roundTrips switch { 4 => 78, 3 => 66, _ => 60 };
                var snapshot = Snapshot(seconds);
                candidates[roundTrips] = snapshot;
                return snapshot;
            }, CancellationToken.None);

        Assert.Equal(4, selection.InitialCandidate);
        Assert.Equal(2, selection.AttemptedCandidates);
        var rejection = Assert.Single(selection.RejectedCandidates);
        Assert.Contains("4 次", rejection);
        Assert.Contains("超过允许的 20%", rejection);
        Assert.Equal(60, selection.BaselineSeconds, 6);
        Assert.Equal(plan.EffectiveDrawingSeconds, selection.SelectedSeconds, 6);
        Assert.Equal(0.1, selection.IncreaseRatio, 6);
        // 选定候选被原样冻结返回（仅附加自动选择摘要，不重新规划）：内容与候选一致。
        Assert.Equal(66, plan.EffectiveDrawingSeconds, 6);
        Assert.Equal(candidates[3] with { AutoSelection = plan.AutoSelection }, plan);
    }

    [Fact]
    public void Single_trip_is_accepted_even_when_over_budget_with_an_explicit_hint()
    {
        var (_, selection) = XRoundTripAutoSelector.Select(Snapshot(60), XRoundTripAutoStrategy.Default,
            (roundTrips, _) => roundTrips == 1
                ? Snapshot(60 * 1.6)
                : throw new PlanningException("候选不可行", PlanningFailureCategory.TrajectoryInfeasible),
            CancellationToken.None);

        Assert.Equal(4, selection.InitialCandidate);
        Assert.Equal(4, selection.AttemptedCandidates);
        Assert.Equal(3, selection.RejectedCandidates.Count);
        Assert.Contains("图形较短或运动约束较紧", selection.Reason);
        Assert.Equal(0.6, selection.IncreaseRatio, 6);
    }

    [Fact]
    public void All_candidates_failing_produces_a_summary_and_no_plan()
    {
        var error = Assert.Throws<PlanningException>(() => XRoundTripAutoSelector.Select(
            Snapshot(60), XRoundTripAutoStrategy.Default,
            (roundTrips, _) => throw new PlanningException($"候选 {roundTrips} 不可行", PlanningFailureCategory.TrajectoryInfeasible),
            CancellationToken.None));

        Assert.Equal(PlanningFailureCategory.TrajectoryInfeasible, error.Category);
        Assert.Contains("自动往返次数选择失败", error.Message);
        Assert.Contains("4 个候选", error.Message);
        Assert.Contains("1 次：候选 1 不可行", error.Message);
    }

    [Fact]
    public void Count_independent_input_errors_are_not_masked_by_fewer_retries()
    {
        var attempts = 0;
        var error = Assert.Throws<PlanningException>(() => XRoundTripAutoSelector.Select(
            Snapshot(60), XRoundTripAutoStrategy.Default,
            (_, _) => { attempts++; throw new PlanningException("纸面参数无效。", PlanningFailureCategory.InvalidInput); },
            CancellationToken.None));

        Assert.Equal(1, attempts);
        Assert.Equal(PlanningFailureCategory.InvalidInput, error.Category);
        Assert.Contains("纸面参数无效", error.Message);
    }

    [Fact]
    public void Cancellation_between_candidates_propagates_without_a_stale_result()
    {
        using var cancellation = new CancellationTokenSource();
        var attempted = 0;
        Assert.ThrowsAny<OperationCanceledException>(() => XRoundTripAutoSelector.Select(
            Snapshot(60), XRoundTripAutoStrategy.Default,
            (_, token) =>
            {
                attempted++;
                if (attempted == 1)
                {
                    // 第一个候选因轨迹分配失败被拒绝，同时用户请求取消：下一个候选前必须停止。
                    cancellation.Cancel();
                    throw new PlanningException("候选不可行", PlanningFailureCategory.TrajectoryInfeasible);
                }
                token.ThrowIfCancellationRequested();
                return Snapshot(60);
            }, cancellation.Token));
        Assert.Equal(1, attempted);
    }

    [Fact]
    public void Non_planning_exceptions_are_not_swallowed_as_candidate_rejections()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => XRoundTripAutoSelector.Select(
            Snapshot(60), XRoundTripAutoStrategy.Default,
            (_, _) => throw new ArgumentOutOfRangeException("roundTrips"),
            CancellationToken.None));
    }

    // ---------- 真实规划器集成 ----------

    private static (TrajectoryPlanner Planner, CalibratedKinematicsModel Model) CreatePlanner() =>
        (new TrajectoryPlanner(new CalibratedKinematicsModel(Calibration, Travel)),
         new CalibratedKinematicsModel(Calibration, Travel));

    /// <summary>2700 mm 的蛇形连续轮廓：4 条 600 mm 横线与 3 条 100 mm 连接段（V 范围 ±300 以内）。</summary>
    private static IReadOnlyList<PaperPoint> Serpentine()
    {
        var points = new List<PaperPoint> { new(new(-200), new(0)) };
        for (var row = 0; row < 4; row++)
        {
            var y = row * 100;
            points.Add(new(new(row % 2 == 0 ? 400 : -200), new(y)));
            if (row < 3) points.Add(new(new(row % 2 == 0 ? 400 : -200), new(y + 100)));
        }
        return points;
    }

    [Fact]
    public void Short_drawing_selects_a_single_round_trip_with_generous_limits()
    {
        var (planner, _) = CreatePlanner();
        // 600 mm 直线，基准有效绘图约 6 秒 → 初选 1 次，增时 0 → 选定 1 次。
        var plan = planner.PlanContours([new PaperPoint[] { new(new(-200), new(0)), new(new(400), new(0)) }],
            Setup, Recipe, AutoSettings(), GenerousLimits);

        Assert.NotNull(plan.AutoSelection);
        Assert.Equal(1, plan.XReciprocation!.RoundTrips);
        Assert.Equal(1, plan.AutoSelection!.InitialCandidate);
        Assert.Equal(1, plan.AutoSelection.AttemptedCandidates);
        Assert.Empty(plan.AutoSelection.RejectedCandidates);
        // 控制器动力学下固定 X 基准（纯 A/B 驱动）与往返候选的逐段加速度折算略有差异，
        // 增时比例允许浮点级负值，但不允许明显为负。
        Assert.InRange(plan.AutoSelection.IncreaseRatio, -1e-3, 0.2);
        Assert.Equal(1, plan.AutoSelection.Strategy.Version);
        Assert.Equal(15, plan.AutoSelection.Strategy.TargetPeriodSeconds, 6);
        // 有效绘图时长与固定 X 基准同源：总时长比它只多开关光等待（TimeSpan 毫秒取整允许亚毫秒负差）。
        Assert.True(plan.EstimatedDuration.TotalSeconds >= plan.EffectiveDrawingSeconds - 5e-4);
    }

    [Fact]
    public void Long_drawing_selects_the_initial_candidate_when_all_candidates_hold()
    {
        var (planner, _) = CreatePlanner();
        var plan = planner.PlanContours([Serpentine()], Setup, Recipe, AutoSettings(), GenerousLimits);

        // 2850 mm → 基准约 28.5 秒 → 初选 2 次；宽松动态参数下无降速，选定初选值。
        Assert.Equal(2, plan.AutoSelection!.InitialCandidate);
        Assert.Equal(2, plan.XReciprocation!.RoundTrips);
        Assert.Equal(1, plan.AutoSelection.AttemptedCandidates);
        Assert.True(plan.AutoSelection.BaselineSeconds > 20);

        // 最终计划真实包含对应数量的换向端点：p=k/4 全部显式存在。
        var xs = plan.Blocks.SelectMany(block => block.Commands).Where(command => command.Laser == LaserGate.On)
            .Select(command => command.Target.X.Value).ToArray();
        Assert.True(xs.Count(x => Math.Abs(x - 100) <= 0.05) >= 2, "N=2 需要 2 个最大位置换向端点");
        Assert.All(xs, x => Assert.InRange(x, 50 - 1e-6, 100 + 1e-6));
    }

    [Fact]
    public void Excessive_slowdown_falls_back_to_fewer_round_trips()
    {
        var (planner, _) = CreatePlanner();
        // X 速度上限 8 mm/s：N=2 的换向速度需求（≈11 mm/s）迫使同步降速至约 0.73（增时远超 20%）→
        // 该候选可行但超预算被拒绝；N=1 的需求（≈5.5 mm/s）低于上限，无降速，增时 0 → 选定 1 次。
        var limits = new AxisDynamicLimits(8, 5000, 180, 360, 180, 360);
        var plan = planner.PlanContours([Serpentine()], Setup, Recipe, AutoSettings(), limits);

        Assert.Equal(2, plan.AutoSelection!.InitialCandidate);
        Assert.Equal(1, plan.XReciprocation!.RoundTrips);
        Assert.Equal(2, plan.AutoSelection.AttemptedCandidates);
        var rejection = Assert.Single(plan.AutoSelection.RejectedCandidates);
        Assert.Contains("2 次", rejection);
        Assert.Contains("超过允许的 20%", rejection);
        Assert.Equal(1.0, plan.XReciprocation.SpeedScale, 6);
    }

    [Fact]
    public void Impossible_x_dynamic_limits_fail_with_a_candidate_summary()
    {
        var (planner, _) = CreatePlanner();
        var limits = new AxisDynamicLimits(575, 0.0001, 180, 360, 180, 360);
        var error = Assert.Throws<PlanningException>(() =>
            planner.PlanContours([Serpentine()], Setup, Recipe, AutoSettings(), limits));

        Assert.Contains("自动往返次数选择失败", error.Message);
        Assert.Contains("即使同步降速", error.Message);
        Assert.Contains("X 轴", error.Message);
    }

    [Fact]
    public void Auto_mode_requires_usable_x_dynamic_parameters_but_ignores_a_and_b()
    {
        var (planner, _) = CreatePlanner();
        var error = Assert.Throws<PlanningException>(() =>
            planner.PlanContours([Serpentine()], Setup, Recipe, AutoSettings(), null));

        Assert.Contains("无法取得 X 轴动态参数，不能完成自动次数选择", error.Message);
        // X 参数不可用时仍阻断自动选择。
        var unusable = new AxisDynamicLimits(double.NaN, 1000, 180, 360, 180, 360);
        Assert.Throws<PlanningException>(() =>
            planner.PlanContours([Serpentine()], Setup, Recipe, AutoSettings(), unusable));

        // A/B 即使为不可用值，也不参与自动候选的动态核验或降速。
        var withUnusableAb = new AxisDynamicLimits(5000, 5000, 0, 0, 0, 0);
        var expected = planner.PlanContours([Serpentine()], Setup, Recipe, AutoSettings(), GenerousLimits);
        var actual = planner.PlanContours([Serpentine()], Setup, Recipe, AutoSettings(), withUnusableAb);
        Assert.Equal(expected.XReciprocation!.RoundTrips, actual.XReciprocation!.RoundTrips);
        Assert.Equal(expected.XReciprocation.SpeedScale, actual.XReciprocation.SpeedScale, 8);
        Assert.Equal(expected.EffectiveDrawingSeconds, actual.EffectiveDrawingSeconds, 8);
        Assert.Equal(expected.EstimatedDuration, actual.EstimatedDuration);
    }

    [Fact]
    public void Auto_mode_validates_the_strategy_before_planning()
    {
        var (planner, _) = CreatePlanner();
        var invalid = AutoSettings(new XRoundTripAutoStrategy(0, .2));
        var error = Assert.Throws<PlanningException>(() =>
            planner.PlanContours([Serpentine()], Setup, Recipe, invalid, GenerousLimits));
        Assert.Contains("目标周期", error.Message);

        var missing = new XReciprocationSettings(true, new(50), new(100), 1, CountMode: XRoundTripCountMode.Auto);
        error = Assert.Throws<PlanningException>(() =>
            planner.PlanContours([Serpentine()], Setup, Recipe, missing, GenerousLimits));
        Assert.Contains("缺少自动策略配置", error.Message);
    }

    [Fact]
    public void Baseline_failure_is_reported_as_an_estimation_error_with_the_reason()
    {
        var (planner, _) = CreatePlanner();
        // 固定 X 基准就不可行（点超出纸面）→ 明确报"无法生成自动次数估时基准"，不编造时长。
        var outside = new[] { new PaperPoint(new(-200), new(0)), new PaperPoint(new(600), new(0)) };
        var error = Assert.Throws<PlanningException>(() =>
            planner.PlanContours([outside], Setup, Recipe, AutoSettings(), GenerousLimits));

        Assert.Contains("无法生成自动次数估时基准", error.Message);
        Assert.Contains("超出本次纸面打印区域", error.Message);
    }

    [Fact]
    public void Repeated_planning_of_the_same_inputs_is_deterministic_and_the_strategy_enters_the_identity()
    {
        var (planner, _) = CreatePlanner();
        var line = new[] { new PaperPoint[] { new(new(-200), new(0)), new(new(400), new(0)) } };
        var first = planner.PlanContours(line, Setup, Recipe, AutoSettings(), GenerousLimits);
        var same = planner.PlanContours(line, Setup, Recipe, AutoSettings(), GenerousLimits);
        var otherStrategy = planner.PlanContours(line, Setup, Recipe,
            AutoSettings(new XRoundTripAutoStrategy(30, .2)), GenerousLimits);

        // 同一图与同一输入重复规划结果确定（哈希不含时间戳等随机字段；Id 是随机的，不算身份）。
        Assert.Equal(first.Hash, same.Hash);
        Assert.Equal(first.AutoSelection, same.AutoSelection);
        // 策略进入计划哈希：两条路径都选定 1 次，但目标周期不同即不同计划。
        Assert.Equal(1, first.XReciprocation!.RoundTrips);
        Assert.Equal(1, otherStrategy.XReciprocation!.RoundTrips);
        Assert.NotEqual(first.Hash, otherStrategy.Hash);
    }

    [Fact]
    public void Collinear_resampling_does_not_change_the_selected_count()
    {
        var (planner, _) = CreatePlanner();
        // 同一几何路径仅增加共线采样点：基准时长由弧长驱动，选择结果必须稳定。
        var sparse = planner.PlanContours([Serpentine()], Setup, Recipe, AutoSettings(), GenerousLimits);

        var dense = new List<PaperPoint>();
        var contour = Serpentine();
        for (var index = 1; index < contour.Count; index++)
        {
            var start = contour[index - 1];
            var end = contour[index];
            dense.Add(start);
            var steps = (int)Math.Ceiling(Math.Sqrt(Math.Pow(end.U.Value - start.U.Value, 2) +
                Math.Pow(end.V.Value - start.V.Value, 2)) / 60);
            for (var step = 1; step < steps; step++)
            {
                var t = (double)step / steps;
                dense.Add(new PaperPoint(
                    new(start.U.Value * (1 - t) + end.U.Value * t),
                    new(start.V.Value * (1 - t) + end.V.Value * t)));
            }
        }
        dense.Add(contour[^1]);
        var densePlan = planner.PlanContours([dense], Setup, Recipe, AutoSettings(), GenerousLimits);

        Assert.Equal(sparse.XReciprocation!.RoundTrips, densePlan.XReciprocation!.RoundTrips);
        Assert.Equal(sparse.AutoSelection!.InitialCandidate, densePlan.AutoSelection!.InitialCandidate);
    }

    [Fact]
    public void Manual_mode_plans_remain_unchanged_by_the_auto_path()
    {
        var (planner, _) = CreatePlanner();
        var manual = new XReciprocationSettings(true, new(50), new(100), 3);
        var plan = planner.PlanContours([Serpentine()], Setup, Recipe, manual, GenerousLimits);

        Assert.Null(plan.AutoSelection);
        Assert.Equal(3, plan.XReciprocation!.RoundTrips);
        Assert.Equal(XRoundTripCountMode.Manual, plan.XReciprocation.Mode);
        // 手动模式不强制要求动态参数（缺少时维持原有跳过动态核验的行为）。
        var withoutLimits = planner.PlanContours([Serpentine()], Setup, Recipe, manual, null);
        Assert.Equal(plan.XReciprocation.RoundTrips, withoutLimits.XReciprocation!.RoundTrips);
        Assert.Null(withoutLimits.AutoSelection);
    }

    [Fact]
    public void A_and_b_acceleration_limits_do_not_change_manual_round_trip_speed_or_duration()
    {
        var (planner, _) = CreatePlanner();
        var points = new[] { new PaperPoint(new(-200), new(0)), new PaperPoint(new(400), new(0)) };
        var trips = new XReciprocationSettings(true, new(50), new(100), 10);
        var generous = new AxisDynamicLimits(5000, 5000, 180, 360, 180, 360);
        var unusableAb = new AxisDynamicLimits(5000, 5000, 0, 0, 0, 0);

        var expected = planner.Plan(points, Setup, Recipe, trips, generous);
        var actual = planner.Plan(points, Setup, Recipe, trips, unusableAb);

        Assert.Equal(expected.XReciprocation!.SpeedScale, actual.XReciprocation!.SpeedScale, 8);
        Assert.Equal(expected.EffectiveDrawingSeconds, actual.EffectiveDrawingSeconds, 8);
        Assert.Equal(expected.EstimatedDuration, actual.EstimatedDuration);
    }

    [Fact]
    public void Strategy_version_change_alone_changes_the_plan_identity()
    {
        var (planner, _) = CreatePlanner();
        var line = new[] { new PaperPoint[] { new(new(-200), new(0)), new(new(400), new(0)) } };
        var first = planner.PlanContours(line, Setup, Recipe, AutoSettings(), GenerousLimits);
        var bumped = planner.PlanContours(line, Setup, Recipe,
            AutoSettings(XRoundTripAutoStrategy.Default with { Version = 2 }), GenerousLimits);

        // 仅策略版本不同：选定次数一致，但计划哈希与快照中的版本必须不同。
        Assert.Equal(first.XReciprocation!.RoundTrips, bumped.XReciprocation!.RoundTrips);
        Assert.NotEqual(first.Hash, bumped.Hash);
        Assert.Equal(2, bumped.AutoSelection!.Strategy.Version);
        Assert.Equal(1, first.AutoSelection!.Strategy.Version);
    }
}
