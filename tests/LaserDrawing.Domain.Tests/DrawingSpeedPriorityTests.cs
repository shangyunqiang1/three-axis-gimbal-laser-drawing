using LaserDrawing.Domain;

namespace LaserDrawing.Domain.Tests;

public class DrawingSpeedPriorityTests
{
    private static readonly PaperSetup Setup = new(new(1000), new(0), new(800), new(600), new(75), new(0), "priority");
    private static readonly Recipe Recipe = new("priority", 100, .2, CornerAccelerationMmPerSecondSquared: 700);
    private static readonly AxisDynamicLimits Limits = new(575, 1000, 180, 360, 180, 360);
    private static readonly PaperPoint[] Line = [new(new(-200), new(0)), new(new(400), new(0))];
    private static readonly XReciprocationSettings Settings = new(true, new(50), new(100), 3)
    {
        PrioritizeDrawingSpeed = true, LocalDynamicSlowdown = true
    };
    private static TrajectoryPlanner Planner() => new(new CalibratedKinematicsModel(
        new("priority", SchemaVersion: 2, LaserOffsetZ: 55), new SoftLimits(new(-100), new(200), new(-60), new(60), new(-40), new(40))));
    private static PlanSnapshot Stub(string id) => new(id, id, [], TimeSpan.FromSeconds(1));
    private static PlanningException Rejected() => new("受限", PlanningFailureCategory.DynamicInfeasible);

    [Fact]
    public void Selector_reduces_count_before_range_and_freezes_the_successful_plan()
    {
        var seen = new List<(double, double, int, double)>();
        var chosen = Stub("chosen");
        var result = DrawingSpeedPrioritySelector.Select(50, 100, 75, 3, (min, max, count, speed) =>
        {
            seen.Add((min, max, count, speed));
            if (max - min > 25) throw Rejected();
            return chosen;
        }, default);
        Assert.Equal(new[] { (50d, 100d, 3, 1d), (50d, 100d, 2, 1d), (50d, 100d, 1, 1d),
            (56.25, 93.75, 1, 1d), (62.5, 87.5, 1, 1d) }, seen);
        Assert.Same(chosen, result.Plan);
        Assert.Equal(1, result.Info.SpeedScale);
        Assert.Equal(3, result.Info.RequestedRoundTrips);
    }

    [Fact]
    public void Selector_shortens_the_travel_around_the_paper_center()
    {
        var seen = new List<(double Min, double Max)>();
        var result = DrawingSpeedPrioritySelector.Select(30, 100, 70, 1, (min, max, _, _) =>
        {
            seen.Add((min, max));
            if (max - min > 20) throw Rejected();
            return Stub("shortened");
        }, default);
        // 缩程以纸面中心 Xc=70 为对称中心（范围不对称：左 40 mm、右 30 mm），每个候选都包含 Xc，
        // 因为余弦分配自 Xc 起止，范围不含 Xc 会被规划器拒绝。
        Assert.Equal(new[] { (30d, 100d), (40, 92.5), (50, 85), (60, 77.5) }, seen);
        Assert.Equal(60, result.Info.ActualMinX, 6);
        Assert.Equal(77.5, result.Info.ActualMaxX, 6);
    }

    [Fact]
    public void Selector_fails_after_zero_stroke_instead_of_globally_slowing_down()
    {
        var seen = new List<(double Width, int Count, double Speed)>();
        var error = Assert.Throws<PlanningException>(() => DrawingSpeedPrioritySelector.Select(50, 100, 75, 2, (min, max, count, speed) =>
        {
            seen.Add((max - min, count, speed));
            throw Rejected();
        }, default));
        Assert.Contains((0d, 0, 1d), seen);
        Assert.Equal(PlanningFailureCategory.DynamicInfeasible, error.Category);
    }

    [Fact]
    public void Invalid_input_unexpected_errors_and_cancellation_do_not_fall_back()
    {
        var calls = 0;
        Assert.Throws<PlanningException>(() => DrawingSpeedPrioritySelector.Select(50, 100, 75, 2, (_, _, _, _) =>
        { calls++; throw new PlanningException("输入错误", PlanningFailureCategory.InvalidInput); }, default));
        Assert.Equal(1, calls);
        Assert.Throws<ArgumentException>(() => DrawingSpeedPrioritySelector.Select(50, 100, 75, 2, (_, _, _, _) =>
            throw new ArgumentException("bug"), default));
        using var cts = new CancellationTokenSource(); cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => DrawingSpeedPrioritySelector.Select(50, 100, 75, 2, (_, _, _, _) =>
        { calls++; return Stub("unexpected"); }, cts.Token));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Impossible_zero_stroke_reports_failure_instead_of_returning_an_unverified_plan()
    {
        var error = Assert.Throws<PlanningException>(() => DrawingSpeedPrioritySelector.Select(50, 100, 75, 1,
            (_, _, _, _) => throw Rejected(), default));
        Assert.Equal(PlanningFailureCategory.DynamicInfeasible, error.Category);
        Assert.Contains("行程已缩至零", error.Message);
    }

    [Theory]
    [InlineData(40, 50, 100)]
    [InlineData(20, 56.25, 93.75)]
    [InlineData(5, 71.875, 78.125)]
    public void X_limits_reduce_count_then_range_without_slowing_the_drawing(double xSpeed, double min, double max)
    {
        var planner = Planner();
        // Isolate X selection from independent A/B execution-acceleration restrictions.
        var limits = Limits with { AAccelDegreesPerSecondSquared = 10000, BAccelDegreesPerSecondSquared = 10000 };
        var original = planner.Plan(Line, Setup, Recipe, Settings, limits);
        var selected = planner.Plan(Line, Setup, Recipe, Settings, limits with { XSpeedMmPerSecond = xSpeed });
        var info = Assert.IsType<DrawingSpeedPriorityInfo>(selected.DrawingSpeedPriority);
        Assert.Equal(1, info.ActualRoundTrips);
        Assert.Equal(min, info.ActualMinX);
        Assert.Equal(max, info.ActualMaxX);
        Assert.Equal(1, info.SpeedScale);
        // X 收紧只减少次数/行程、不降速：收紧后的估时不得高于原计划。X 相位分布与 A/B 斜率含量都随
        // 范围变化（余弦自纸面中心起止，陡升段落在图纸的不同进度上），估时允许 0.01 s 级微差，
        // 但“收紧反而更慢”是规则违背，不允许出现。
        Assert.True(selected.EffectiveDrawingSeconds <= original.EffectiveDrawingSeconds + 0.01,
            $"收紧后估时 {selected.EffectiveDrawingSeconds:F3}s 高于原计划 {original.EffectiveDrawingSeconds:F3}s");
        Assert.Equal(3, Settings.RoundTrips);
        Assert.NotEqual(original.Hash, selected.Hash);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Ab_limits_are_checked_even_with_x_disabled_and_only_zero_stroke_may_slow_down(bool enableX)
    {
        var plan = Planner().Plan(Line, Setup, Recipe, Settings with { Enabled = enableX },
            Limits with { ASpeedDegreesPerSecond = .1 });
        var info = Assert.IsType<DrawingSpeedPriorityInfo>(plan.DrawingSpeedPriority);
        Assert.Equal(0, info.ActualRoundTrips);
        Assert.Equal(75, info.ActualMinX);
        Assert.Equal(75, info.ActualMaxX);
        Assert.Equal(1, info.SpeedScale);
        Assert.True(plan.LocalDynamicSlowdown!.LimitedSegmentCount > 0);
        Assert.All(plan.Blocks.SelectMany(b => b.Commands).Where(c => c.Laser == LaserGate.On),
            c => Assert.Equal(75, c.Target.X.Value, 7));
        Assert.Contains("动态超限", info.Reason);
        Assert.All(plan.Blocks.SelectMany(b => b.Commands).Where(c => c.Laser == LaserGate.On),
            c => Assert.InRange(c.SpeedProfile!.CruiseSpeed, 0, .101));
    }

    [Fact]
    public void Dynamic_options_require_all_axis_parameters_but_both_off_ignore_them()
    {
        var limits = Limits with { AAccelDegreesPerSecondSquared = 0 };
        var planner = Planner();
        Assert.Throws<PlanningException>(() => planner.Plan(Line, Setup, Recipe, Settings, limits));
        var plan = planner.Plan(Line, Setup, Recipe, Settings with { PrioritizeDrawingSpeed = false, LocalDynamicSlowdown = false }, limits);
        Assert.Null(plan.DrawingSpeedPriority);
        Assert.Equal(3, plan.XReciprocation!.RoundTrips);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Both_angular_acceleration_limits_can_trigger_the_final_fallback(bool constrainA)
    {
        PaperPoint[] points = constrainA ? Line : [new(new(75), new(-200)), new(new(75), new(200))];
        var limits = constrainA ? Limits with { AAccelDegreesPerSecondSquared = .1 }
            : Limits with { BAccelDegreesPerSecondSquared = .1 };
        var plan = Planner().Plan(points, Setup, Recipe, Settings, limits);
        var info = Assert.IsType<DrawingSpeedPriorityInfo>(plan.DrawingSpeedPriority);
        Assert.Equal(0, info.ActualRoundTrips);
        Assert.Equal(info.ActualMinX, info.ActualMaxX);
        Assert.Equal(1, info.SpeedScale);
        Assert.True(plan.LocalDynamicSlowdown!.LimitedSegmentCount > 0);
        Assert.Contains(plan.Blocks.SelectMany(b => b.Commands), c => c.Laser == LaserGate.On && c.SpeedProfile?.Acceleration < 1);
    }

    [Fact]
    public void Star_priority_result_is_independent_of_execution_subdivision_density()
    {
        var setup = Setup with { Width = new(210), Height = new(297) };
        var vertices = Enumerable.Range(0, 10).Select(i =>
        {
            var angle = Math.PI / 2 + i * Math.PI / 5;
            var radius = i % 2 == 0 ? 120 : 48;
            return new PaperPoint(new(radius * Math.Cos(angle)), new(radius * Math.Sin(angle)));
        }).ToArray();
        var star = ArtworkLayout.FitContours([[.. vertices, vertices[0]]], setup)[0];
        var planner = Planner();
        var settings = Settings with { CountMode = XRoundTripCountMode.Auto, AutoStrategy = XRoundTripAutoStrategy.Default };
        var recipe = Recipe with { DrawingSpeedMmPerSecond = 200 };
        var coarse = planner.Plan(star, setup, recipe, settings, Limits);
        var fine = planner.Plan(star, setup, recipe with { MaxSegmentLengthMm = 1 }, settings, Limits);
        Assert.Equal(161, coarse.ExecutionPointCount);
        Assert.Equal(1281, fine.ExecutionPointCount);
        Assert.Equal(coarse.DrawingSpeedPriority! with { Reason = "" }, fine.DrawingSpeedPriority! with { Reason = "" });
        // 控制器动力学估时按命令阶梯执行：细分的结点速度阶梯更贴近配方包络、估时略增，
        // 但只允许有界差异（同图 <10%），不允许密度改变选择结果或异常降速。
        Assert.InRange(fine.EffectiveDrawingSeconds / coarse.EffectiveDrawingSeconds, 1, 1.1);
        Assert.InRange(fine.EffectiveDrawingSeconds, 4, 10);
        // 改变输入轮廓的共线采样也不应改变动态核验。
        var dense = new List<PaperPoint>();
        for (var i = 0; i < star.Count - 1; i++)
            for (var step = 0; step < 4; step++)
                dense.Add(new(new(star[i].U.Value + (star[i + 1].U.Value - star[i].U.Value) * step / 4),
                    new(star[i].V.Value + (star[i + 1].V.Value - star[i].V.Value) * step / 4)));
        dense.Add(star[^1]);
        var resampled = planner.Plan(dense, setup, recipe, settings, Limits);
        Assert.Equal(coarse.DrawingSpeedPriority! with { Reason = "" }, resampled.DrawingSpeedPriority! with { Reason = "" });
    }

    [Fact]
    public void Priority_hash_is_deterministic_and_independent_of_display_culture()
    {
        var originalCulture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            var planner = Planner();
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("en-US");
            var first = planner.Plan(Line, Setup, Recipe, Settings, Limits with { XSpeedMmPerSecond = 20 });
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
            var second = planner.Plan(Line, Setup, Recipe, Settings, Limits with { XSpeedMmPerSecond = 20 });
            Assert.Equal(first.Hash, second.Hash);
            Assert.NotEqual(first.DrawingSpeedPriority!.Reason, second.DrawingSpeedPriority!.Reason);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = originalCulture; }
    }
}
