using LaserDrawing.Domain;

namespace LaserDrawing.Domain.Tests;

/// <summary>
/// 回归：有效绘图时长的估计基准。结点速度指令（运动契约）始终按配方加速度前瞻、不受控制器
/// 动态参数影响；时长在动态参数可用时按插补基准轴（X）的 ACCEL 成形梯形并对每条绘制段计入
/// 其 SRAMP 平滑时间，参数不可用时回退配方加速度的纯梯形模型。
/// </summary>
public class ExecutionTimeEstimationTests
{
    private static readonly PaperSetup Setup = new(new(1000), new(0), new(200), new(200), new(50), new(0), "estimation");
    private static readonly SoftLimits Travel = new(new(-20), new(40), new(-10), new(10), new(-10), new(10));
    // 本文件覆盖估时模型本身，统一关闭关光引入（过渡距离 0）保持比对基准不变。
    private static readonly Recipe Recipe = new("estimation", 100, .2, CornerAccelerationMmPerSecondSquared: 1, MaxSegmentLengthMm: 5)
    {
        PreserveCorners = true, RapidApproachDistanceMm = 0
    };

    /// <summary>5 条 2 mm 直角折线段：无需细分，尖角保真使全部结点零速，估时差异只来自加减速成形。</summary>
    private static IReadOnlyList<PaperPoint> Staircase() =>
    [
        new(new(0), new(0)), new(new(2), new(0)), new(new(2), new(2)),
        new(new(4), new(2)), new(new(4), new(0)), new(new(6), new(0))
    ];

    private static TrajectoryPlanner CreatePlanner() => new(new DemoKinematicsModel(Travel));

    private static SegmentSpeedProfile[] BrightProfiles(PlanSnapshot plan) =>
        plan.Blocks.SelectMany(block => block.Commands)
            .Where(command => command.Laser == LaserGate.On)
            .Select(command => Assert.IsType<SegmentSpeedProfile>(command.SpeedProfile))
            .ToArray();

    [Fact]
    public void Corner_fidelity_applies_recipe_acceleration_to_controller_motion()
    {
        var planner = CreatePlanner();
        var contour = Staircase();
        var byRecipe = planner.PlanContours([contour], Setup, Recipe);
        var byController = planner.PlanContours([contour], Setup, Recipe, null, new AxisDynamicLimits(575, 1000, 180, 360, 180, 360));

        // 配方加速度低于控制器基准时，尖角保真必须将它映射到轴空间并实际下发。
        Assert.Equal(byRecipe.Hash, byController.Hash);
        Assert.Equal(BrightProfiles(byRecipe), BrightProfiles(byController));
        Assert.All(BrightProfiles(byController), profile =>
        {
            Assert.Equal(0, profile.StartSpeed, 8);
            Assert.Equal(0, profile.EndSpeed, 8);
            Assert.NotNull(profile.Acceleration);
        });
        Assert.Equal(new[] { .15, .1, .15, .1, .15 },
            BrightProfiles(byController).Select(profile => Math.Round(profile.Acceleration!.Value, 8)));

        // 配方加速度 1 mm/s² 的纯梯形：每段 2·√(aL)/a = 2.8284 s。
        Assert.Equal(14.142, byRecipe.EffectiveDrawingSeconds, 1);
        Assert.Equal(14.142, byController.EffectiveDrawingSeconds, 3);
        Assert.False(byRecipe.EstimatedWithControllerDynamics);
        Assert.True(byController.EstimatedWithControllerDynamics);
    }

    [Fact]
    public void Configured_sramp_is_counted_once_per_drawing_segment()
    {
        var planner = CreatePlanner();
        var contour = Staircase();
        var without = planner.PlanContours([contour], Setup, Recipe, null, new AxisDynamicLimits(575, 1000, 180, 360, 180, 360));
        var with = planner.PlanContours([contour], Setup, Recipe, null, new AxisDynamicLimits(575, 1000, 180, 360, 180, 360, XSrampMilliseconds: 20));

        var segments = BrightProfiles(with).Length;
        Assert.Equal(5, segments);
        Assert.Equal(without.EffectiveDrawingSeconds + 0.02 * segments, with.EffectiveDrawingSeconds, 6);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    [InlineData(double.NaN)]
    public void Missing_x_dynamics_fall_back_to_the_recipe_acceleration_estimate(double? xAccel)
    {
        var planner = CreatePlanner();
        var contour = Staircase();
        var byRecipe = planner.PlanContours([contour], Setup, Recipe);
        var limits = xAccel is null
            ? null
            : new AxisDynamicLimits(575, xAccel.Value, 180, 360, 180, 360);
        var fallback = planner.PlanContours([contour], Setup, Recipe, null, limits);

        Assert.Equal(byRecipe.EffectiveDrawingSeconds, fallback.EffectiveDrawingSeconds, 9);
        Assert.False(fallback.EstimatedWithControllerDynamics);
    }

    [Fact]
    public void Gate_waits_are_still_added_on_top_of_the_controller_based_estimate()
    {
        var planner = CreatePlanner();
        var contour = Staircase();
        var timed = Recipe with { LaserOnDelayMs = 50, LaserOffDelayMs = 30 };
        var plan = planner.PlanContours([contour], Setup, timed, null, new AxisDynamicLimits(575, 1000, 180, 360, 180, 360, XSrampMilliseconds: 20));

        Assert.True(plan.EstimatedWithControllerDynamics);
        Assert.Equal(plan.EffectiveDrawingSeconds + 0.08, plan.EstimatedDuration.TotalSeconds, 3);
    }
}
