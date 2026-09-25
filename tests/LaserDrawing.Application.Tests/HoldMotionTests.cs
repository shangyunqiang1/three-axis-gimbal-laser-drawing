using LaserDrawing.Application;
using LaserDrawing.Device;
using LaserDrawing.Domain;

namespace LaserDrawing.Application.Tests;

/// <summary>
/// Hold-to-run semantics: the axis moves only while the button is down, one press may never travel further than
/// the configured budget, and positioning additionally requires a homed axis with the target inside the budget.
/// </summary>
public sealed class HoldMotionTests
{
    private static async Task<(JobCoordinator Coordinator, FlakyMotionController Controller)> ConnectedAsync()
    {
        var controller = new FlakyMotionController();
        var coordinator = new JobCoordinator(controller, new PreflightService());
        await coordinator.ConnectAsync(CancellationToken.None);
        return (coordinator, controller);
    }

    [Fact]
    public async Task Jog_hold_commands_the_step_as_a_relative_move_and_reports_an_early_release()
    {
        var (coordinator, controller) = await ConnectedAsync();

        await coordinator.BeginJogHoldAsync(EngineeringAxis.X, 1, 20, CancellationToken.None);

        // The budget is the offset the controller is asked to travel, so the press itself is bounded.
        Assert.Equal([(EngineeringAxis.X, 20d)], controller.Jogs);
        Assert.True(coordinator.HoldMotion.IsActive);
        Assert.Equal(HoldMotionKind.Jog, coordinator.HoldMotion.Kind);
        Assert.Equal(20, coordinator.HoldMotion.MaxDistance);
        Assert.Equal(20, coordinator.HoldMotion.Target!.Value, 3);

        controller.Advance(EngineeringAxis.X, 5);
        await coordinator.RefreshAsync(CancellationToken.None);

        // Still pressed and still moving: the axis must keep going towards the offset it was given.
        Assert.True(coordinator.HoldMotion.IsActive);
        Assert.Equal(5, coordinator.HoldMotion.Traveled, 3);
        Assert.Equal(15, coordinator.HoldMotion.Remaining, 3);
        Assert.Empty(controller.AxisStops);

        await coordinator.EndHoldMotionAsync("已松开按钮", CancellationToken.None);

        Assert.False(coordinator.HoldMotion.IsActive);
        Assert.Equal([EngineeringAxis.X], controller.AxisStops);
        Assert.NotNull(coordinator.LastHoldStop);
        Assert.Equal(HoldMotionKind.Jog, coordinator.LastHoldStop!.Kind);
        Assert.False(coordinator.LastHoldStop.AutoStopped);
        Assert.Contains("已松开按钮", coordinator.LastHoldStop.Reason);
        Assert.Equal(5, coordinator.LastHoldStop.Traveled, 3);
    }

    [Fact]
    public async Task Jog_hold_ends_at_the_step_it_commanded_even_when_the_button_stays_down()
    {
        var (coordinator, controller) = await ConnectedAsync();
        await coordinator.BeginJogHoldAsync(EngineeringAxis.X, -1, 20, CancellationToken.None);

        controller.Advance(EngineeringAxis.X, -20, moving: false);
        await coordinator.RefreshAsync(CancellationToken.None);

        // The controller brought the axis to the offset and stopped it: the press is over even though the button
        // is still down, because "kept holding" must never mean "kept moving".
        Assert.False(coordinator.HoldMotion.IsActive);
        Assert.Equal([EngineeringAxis.X], controller.AxisStops);
        Assert.NotNull(coordinator.LastHoldStop);
        Assert.True(coordinator.LastHoldStop!.AutoStopped);
        Assert.Contains("已达点动最大步进距离", coordinator.LastHoldStop.Reason);
        Assert.Equal(20, coordinator.LastHoldStop.MaxDistance, 3);
        Assert.Equal(20, coordinator.LastHoldStop.Traveled, 3);

        // A press that has ended cannot be ended twice, and the release that follows is a no-op.
        await coordinator.EndHoldMotionAsync("已松开按钮", CancellationToken.None);
        Assert.Single(controller.AxisStops);

        // Pressing again starts a fresh budget from wherever the axis came to rest.
        await coordinator.BeginJogHoldAsync(EngineeringAxis.X, 1, 20, CancellationToken.None);
        Assert.True(coordinator.HoldMotion.IsActive);
        Assert.Equal(-20, coordinator.HoldMotion.AnchorPosition, 3);
        Assert.Equal(0, coordinator.HoldMotion.Target!.Value, 3);
        Assert.Equal(2, controller.Jogs.Count);
    }

    [Fact]
    public async Task Jog_hold_ends_when_the_axis_stops_short_of_its_step()
    {
        var (coordinator, controller) = await ConnectedAsync();
        await coordinator.BeginJogHoldAsync(EngineeringAxis.X, 1, 20, CancellationToken.None);

        // A soft limit (or a stop from outside the press) brings a bounded move to rest before its offset. Waiting
        // for the exact offset would leave the press active with the axis standing still, so the session ends here.
        controller.Advance(EngineeringAxis.X, 7, moving: false);
        await coordinator.RefreshAsync(CancellationToken.None);

        Assert.False(coordinator.HoldMotion.IsActive);
        Assert.True(coordinator.LastHoldStop!.AutoStopped);
        Assert.Equal(7, coordinator.LastHoldStop.Traveled, 3);
        Assert.Contains("未走满", coordinator.LastHoldStop.Reason);
    }

    [Fact]
    public async Task A_press_that_has_not_pulled_the_axis_away_yet_stays_active()
    {
        var (coordinator, controller) = await ConnectedAsync();
        await coordinator.BeginJogHoldAsync(EngineeringAxis.X, 1, 20, CancellationToken.None);

        // The controller has not started the move yet: an idle readback right after the command must not be read as
        // "it stopped short" and end the press before the axis has moved at all.
        controller.Advance(EngineeringAxis.X, 0, moving: false);
        await coordinator.RefreshAsync(CancellationToken.None);

        Assert.True(coordinator.HoldMotion.IsActive);
        Assert.Null(coordinator.LastHoldStop);
    }

    [Fact]
    public async Task A_step_smaller_than_the_position_tolerance_still_has_to_be_travelled()
    {
        var (coordinator, controller) = await ConnectedAsync();

        // 0.02 mm is a legal step and a real move on a 729444 pulses/mm axis. It is below the 0.05 position
        // tolerance, so a fixed arrival window would declare it reached — and cancel it — before it ever moved.
        await coordinator.BeginJogHoldAsync(EngineeringAxis.X, 1, 0.02, CancellationToken.None);

        controller.Advance(EngineeringAxis.X, 0, moving: true);
        await coordinator.RefreshAsync(CancellationToken.None);
        Assert.True(coordinator.HoldMotion.IsActive);
        Assert.Null(coordinator.LastHoldStop);

        controller.Advance(EngineeringAxis.X, 0.02, moving: false);
        await coordinator.RefreshAsync(CancellationToken.None);

        Assert.False(coordinator.HoldMotion.IsActive);
        Assert.True(coordinator.LastHoldStop!.AutoStopped);
        Assert.Contains("已达点动最大步进距离", coordinator.LastHoldStop.Reason);
        Assert.Equal(0.02, coordinator.LastHoldStop.Traveled, 3);
    }

    [Fact]
    public async Task Hold_motion_is_refused_when_the_budget_is_zero_or_invalid()
    {
        var (coordinator, controller) = await ConnectedAsync();

        // Zero is a legal budget that means "cannot move", and a press that cannot move is refused with a reason.
        var zero = await Assert.ThrowsAsync<InvalidOperationException>(
            () => coordinator.BeginJogHoldAsync(EngineeringAxis.X, 1, 0, CancellationToken.None));
        Assert.Contains("不会移动", zero.Message);

        var negative = await Assert.ThrowsAsync<InvalidOperationException>(
            () => coordinator.BeginJogHoldAsync(EngineeringAxis.X, 1, -1, CancellationToken.None));
        Assert.Contains("不小于 0", negative.Message);

        var notANumber = await Assert.ThrowsAsync<InvalidOperationException>(
            () => coordinator.BeginJogHoldAsync(EngineeringAxis.X, 1, double.NaN, CancellationToken.None));
        Assert.Contains("不小于 0", notANumber.Message);
        Assert.Empty(controller.Jogs);

        // A configuration without a budget is no longer a refusal reason: the operator input is authoritative.
        controller.MaxJogDistance = 0;
        controller.ReportMotionLimits = false;
        await coordinator.BeginJogHoldAsync(EngineeringAxis.X, 1, 5, CancellationToken.None);

        Assert.True(coordinator.HoldMotion.IsActive);
        Assert.Equal(5, coordinator.HoldMotion.MaxDistance, 3);
        Assert.Equal([(EngineeringAxis.X, 5d)], controller.Jogs);
    }

    [Fact]
    public async Task Positioning_needs_a_homed_axis()
    {
        var (coordinator, controller) = await ConnectedAsync();
        controller.Homed = false;
        await coordinator.RefreshAsync(CancellationToken.None);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => coordinator.BeginPositioningHoldAsync(EngineeringAxis.X, 10, CancellationToken.None));

        Assert.Contains("未回零", refusal.Message);
        Assert.Contains("拒绝定位", refusal.Message);
        Assert.Empty(controller.Moves);
        Assert.False(coordinator.HoldMotion.IsActive);
    }

    [Fact]
    public async Task Positioning_ignores_the_jog_budget_but_respects_the_safe_range()
    {
        var (coordinator, controller) = await ConnectedAsync();

        await coordinator.BeginPositioningHoldAsync(EngineeringAxis.X, 50, CancellationToken.None);
        Assert.Equal([(EngineeringAxis.X, 50d)], controller.Moves);
        await coordinator.EndHoldMotionAsync("已松开按钮", CancellationToken.None);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => coordinator.BeginPositioningHoldAsync(EngineeringAxis.X, 120, CancellationToken.None));

        Assert.Contains("软限位安全范围", refusal.Message);
        Assert.Single(controller.Moves);
    }

    [Fact]
    public async Task Homed_jog_stops_at_the_inset_soft_limit_and_unhomed_jog_uses_only_its_budget()
    {
        var (coordinator, controller) = await ConnectedAsync();
        controller.Advance(EngineeringAxis.X, 70, moving: false);
        await coordinator.RefreshAsync(CancellationToken.None);

        await coordinator.BeginJogHoldAsync(EngineeringAxis.X, 1, 10, CancellationToken.None);
        Assert.Equal([(EngineeringAxis.X, 3d)], controller.Jogs);
        Assert.Equal(73, coordinator.HoldMotion.Target);
        controller.Advance(EngineeringAxis.X, 3, moving: false);
        await coordinator.RefreshAsync(CancellationToken.None);
        Assert.Contains("软限位安全边界", coordinator.LastHoldStop!.Reason);
        var outward = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            coordinator.BeginJogHoldAsync(EngineeringAxis.X, 1, 10, CancellationToken.None));
        Assert.Contains("安全边界", outward.Message);
        Assert.Single(controller.Jogs);

        controller.Homed = false;
        await coordinator.RefreshAsync(CancellationToken.None);
        await coordinator.BeginJogHoldAsync(EngineeringAxis.X, -1, 2, CancellationToken.None);
        Assert.Equal((EngineeringAxis.X, -2d), controller.Jogs[^1]);
    }

    [Fact]
    public async Task Positioning_accepts_the_inset_boundary_and_rejects_a_coordinate_one_unit_beyond_it()
    {
        var (coordinator, controller) = await ConnectedAsync();
        await coordinator.BeginPositioningHoldAsync(EngineeringAxis.X, 73, CancellationToken.None);
        Assert.Equal((EngineeringAxis.X, 73d), controller.Moves[^1]);
        await coordinator.EndHoldMotionAsync("已松开按钮", CancellationToken.None);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            coordinator.BeginPositioningHoldAsync(EngineeringAxis.X, 74, CancellationToken.None));
        Assert.Contains("-73.000~73.000", refusal.Message);
    }

    [Fact]
    public async Task Positioning_refuses_a_target_outside_the_soft_limits()
    {
        var (coordinator, controller) = await ConnectedAsync();

        // The target lies inside the safe soft-limit range, so the press is accepted.
        await coordinator.BeginPositioningHoldAsync(EngineeringAxis.X, 12, CancellationToken.None);
        Assert.Equal([(EngineeringAxis.X, 12d)], controller.Moves);
        await coordinator.EndHoldMotionAsync("已松开按钮", CancellationToken.None);

        controller.ForwardSoftLimit = 10;
        var outside = await Assert.ThrowsAsync<InvalidOperationException>(
            () => coordinator.BeginPositioningHoldAsync(EngineeringAxis.X, 11, CancellationToken.None));

        Assert.Contains("软限位安全范围", outside.Message);
        Assert.Contains("8.000", outside.Message);
        Assert.Single(controller.Moves);
    }

    [Fact]
    public async Task Positioning_hold_stops_on_release_and_reports_the_travel()
    {
        var (coordinator, controller) = await ConnectedAsync();

        await coordinator.BeginPositioningHoldAsync(EngineeringAxis.X, 10, CancellationToken.None);

        Assert.Equal([(EngineeringAxis.X, 10d)], controller.Moves);
        Assert.True(coordinator.HoldMotion.IsActive);
        Assert.Equal(HoldMotionKind.Positioning, coordinator.HoldMotion.Kind);
        Assert.Equal(10, coordinator.HoldMotion.Target);
        Assert.Equal(1, coordinator.HoldMotion.Direction);

        controller.Advance(EngineeringAxis.X, 4);
        await coordinator.RefreshAsync(CancellationToken.None);
        Assert.True(coordinator.HoldMotion.IsActive);
        Assert.Equal(4, coordinator.HoldMotion.Traveled, 3);
        Assert.False(coordinator.HoldMotion.Reached);

        await coordinator.EndHoldMotionAsync("已松开按钮", CancellationToken.None);

        Assert.False(coordinator.HoldMotion.IsActive);
        Assert.Equal([EngineeringAxis.X], controller.AxisStops);
        Assert.Equal(HoldMotionKind.Positioning, coordinator.LastHoldStop!.Kind);
        Assert.False(coordinator.LastHoldStop.AutoStopped);
        Assert.Equal(4, coordinator.LastHoldStop.Traveled, 3);
    }

    [Fact]
    public async Task Positioning_ends_when_the_axis_reaches_its_target()
    {
        var (coordinator, controller) = await ConnectedAsync();
        await coordinator.BeginPositioningHoldAsync(EngineeringAxis.X, 10, CancellationToken.None);

        controller.Advance(EngineeringAxis.X, 10);
        await coordinator.RefreshAsync(CancellationToken.None);

        Assert.False(coordinator.HoldMotion.IsActive);
        Assert.Equal([EngineeringAxis.X], controller.AxisStops);
        Assert.True(coordinator.LastHoldStop!.AutoStopped);
        Assert.Contains("已到达目标", coordinator.LastHoldStop.Reason);
    }

    [Fact]
    public async Task An_inverted_axis_jogs_the_other_way_while_still_reporting_the_button_that_was_pressed()
    {
        var (coordinator, controller) = await ConnectedAsync();
        controller.InvertedJogAxes.Add(EngineeringAxis.X);

        await coordinator.BeginJogHoldAsync(EngineeringAxis.X, 1, 20, CancellationToken.None);

        // JOG+ on an axis whose direction is inverted sends the offset the other way, and because the endpoint is
        // derived from that same offset the session still watches the endpoint the controller was actually given.
        Assert.Equal([(EngineeringAxis.X, -20d)], controller.Jogs);
        Assert.Equal(1, coordinator.HoldMotion.Direction);
        Assert.Equal("X 轴 JOG+", coordinator.HoldMotion.Describe());
        Assert.Equal(-20, coordinator.HoldMotion.Target!.Value, 3);

        controller.Advance(EngineeringAxis.X, -20, moving: false);
        await coordinator.RefreshAsync(CancellationToken.None);

        Assert.False(coordinator.HoldMotion.IsActive);
        Assert.True(coordinator.LastHoldStop!.AutoStopped);
        Assert.Contains("已达点动最大步进距离", coordinator.LastHoldStop.Reason);
        Assert.Equal(20, coordinator.LastHoldStop.Traveled, 3);
    }

    [Fact]
    public async Task Jog_minus_on_an_inverted_axis_travels_in_the_positive_coordinate_direction()
    {
        var (coordinator, controller) = await ConnectedAsync();
        controller.InvertedJogAxes.Add(EngineeringAxis.A);

        await coordinator.BeginJogHoldAsync(EngineeringAxis.A, -1, 5, CancellationToken.None);

        Assert.Equal([(EngineeringAxis.A, 5d)], controller.Jogs);
        Assert.Equal("A 轴 JOG−", coordinator.HoldMotion.Describe());
    }

    [Fact]
    public async Task An_inverted_axis_keeps_the_coordinate_convention_for_positioning()
    {
        var (coordinator, controller) = await ConnectedAsync();
        controller.InvertedJogAxes.Add(EngineeringAxis.X);

        // Only the manual relative jog is flipped: an absolute target is still the coordinate the operator typed,
        // so a jog mapping can never move the machine outside the coordinates a trajectory was planned in.
        await coordinator.BeginPositioningHoldAsync(EngineeringAxis.X, 12, CancellationToken.None);

        Assert.Equal([(EngineeringAxis.X, 12d)], controller.Moves);
        Assert.Equal(12, coordinator.HoldMotion.Target);
        Assert.Equal(1, coordinator.HoldMotion.Direction);
    }

    [Fact]
    public async Task Only_one_hold_motion_runs_at_a_time()
    {
        var (coordinator, controller) = await ConnectedAsync();
        await coordinator.BeginJogHoldAsync(EngineeringAxis.X, 1, 20, CancellationToken.None);

        var otherAxis = await Assert.ThrowsAsync<InvalidOperationException>(
            () => coordinator.BeginJogHoldAsync(EngineeringAxis.A, 1, 20, CancellationToken.None));
        var positioning = await Assert.ThrowsAsync<InvalidOperationException>(
            () => coordinator.BeginPositioningHoldAsync(EngineeringAxis.X, 5, CancellationToken.None));

        Assert.Contains("已有按住动作未结束", otherAxis.Message);
        Assert.Contains("已有按住动作未结束", positioning.Message);
        Assert.Single(controller.Jogs);
        Assert.Empty(controller.Moves);
    }

    [Fact]
    public async Task A_press_refuses_moving_an_axis_that_is_already_moving()
    {
        var (coordinator, controller) = await ConnectedAsync();
        controller.Advance(EngineeringAxis.A, 0, moving: true);
        await coordinator.RefreshAsync(CancellationToken.None);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => coordinator.BeginJogHoldAsync(EngineeringAxis.A, 1, 20, CancellationToken.None));

        Assert.Contains("已在运动", refusal.Message);
        Assert.Empty(controller.Jogs);
    }

    [Fact]
    public async Task Job_start_and_engineering_actions_are_refused_while_a_press_is_active()
    {
        var (coordinator, controller) = await ConnectedAsync();
        await coordinator.BeginJogHoldAsync(EngineeringAxis.X, 1, 20, CancellationToken.None);

        var homing = await Assert.ThrowsAsync<InvalidOperationException>(
            () => coordinator.StartHomingAsync(EngineeringAxis.A, CancellationToken.None));
        var laser = await Assert.ThrowsAsync<InvalidOperationException>(
            () => coordinator.StartManualLaserTestAsync(CancellationToken.None));
        var profile = await Assert.ThrowsAsync<InvalidOperationException>(
            () => coordinator.ApplyAxisProfileAsync(EngineeringAxis.X, CancellationToken.None));

        Assert.Contains("按住动作未结束", homing.Message);
        Assert.Contains("按住动作未结束", laser.Message);
        Assert.Contains("按住动作未结束", profile.Message);

        var setup = new PaperSetup(new(1000), new(1000), new(800), new(600), new(0), new(0), "dh-v1");
        var recipe = new Recipe("test", 120, .2);
        var plan = new TrajectoryPlanner(new DemoKinematicsModel(SoftLimits.Default)).Plan(
            [new(new(-10), new(0)), new(new(10), new(0))], setup, recipe);
        var start = await coordinator.StartAsync(setup, recipe, plan, CancellationToken.None);

        Assert.False(start.Passed);
        Assert.Contains(start.Failures, failure => failure.Contains("按住动作未结束"));
        Assert.Equal([(EngineeringAxis.X, 20d)], controller.Jogs);
    }

    [Fact]
    public async Task Updating_the_jog_direction_is_refused_while_a_press_is_active()
    {
        var (coordinator, controller) = await ConnectedAsync();
        await coordinator.BeginJogHoldAsync(EngineeringAxis.X, 1, 20, CancellationToken.None);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => coordinator.ApplyJogDirectionsAsync(
                new Dictionary<EngineeringAxis, bool> { [EngineeringAxis.X] = true }, CancellationToken.None));

        Assert.Contains("按住动作未结束", refusal.Message);
        Assert.Empty(controller.InvertedJogAxes);

        await coordinator.EndHoldMotionAsync("已松开按钮", CancellationToken.None);
        await coordinator.ApplyJogDirectionsAsync(
            new Dictionary<EngineeringAxis, bool> { [EngineeringAxis.X] = true }, CancellationToken.None);
        Assert.Contains(EngineeringAxis.X, controller.InvertedJogAxes);
    }

    [Fact]
    public async Task Software_stop_ends_a_press_and_stops_its_axis()
    {
        var (coordinator, controller) = await ConnectedAsync();
        await coordinator.BeginJogHoldAsync(EngineeringAxis.X, 1, 20, CancellationToken.None);

        await coordinator.StopAsync(CancellationToken.None);

        Assert.False(coordinator.HoldMotion.IsActive);
        Assert.Contains(EngineeringAxis.X, controller.AxisStops);
        Assert.Contains("软件停止", coordinator.LastHoldStop!.Reason);
        Assert.Equal(JobState.Ready, coordinator.State);
    }

    [Fact]
    public async Task Stop_axis_ends_the_matching_press()
    {
        var (coordinator, controller) = await ConnectedAsync();
        await coordinator.BeginJogHoldAsync(EngineeringAxis.X, 1, 20, CancellationToken.None);

        await coordinator.StopAxisAsync(EngineeringAxis.X, CancellationToken.None);

        Assert.False(coordinator.HoldMotion.IsActive);
        Assert.Contains("停止该轴", coordinator.LastHoldStop!.Reason);

        // Stopping a different axis leaves the press alone.
        await coordinator.BeginJogHoldAsync(EngineeringAxis.A, 1, 20, CancellationToken.None);
        await coordinator.StopAxisAsync(EngineeringAxis.B, CancellationToken.None);
        Assert.True(coordinator.HoldMotion.IsActive);
        Assert.Equal(EngineeringAxis.A, coordinator.HoldMotion.Axis);
    }

    [Fact]
    public async Task Losing_the_connection_ends_a_press()
    {
        var (coordinator, controller) = await ConnectedAsync();
        await coordinator.BeginJogHoldAsync(EngineeringAxis.X, 1, 20, CancellationToken.None);

        controller.FailRead = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => coordinator.RefreshAsync(CancellationToken.None));

        Assert.False(coordinator.HoldMotion.IsActive);
        Assert.Contains("连接", coordinator.LastHoldStop!.Reason);
        Assert.Equal(JobState.Unknown, coordinator.State);
    }

    [Fact]
    public async Task Travel_limits_are_exposed_for_display()
    {
        var (coordinator, controller) = await ConnectedAsync();

        var limits = coordinator.TryGetMotionLimits(EngineeringAxis.X);

        Assert.NotNull(limits);
        // The configured value is the starting value offered to the operator, not the budget enforced per press.
        Assert.Equal(20, limits!.MaxJogDistance, 3);
        Assert.Equal(75, limits.ForwardSoftLimit);
        Assert.Equal(-75, limits.ReverseSoftLimit);

        controller.ForwardSoftLimit = null;
        controller.ReverseSoftLimit = null;
        Assert.Null(coordinator.TryGetMotionLimits(EngineeringAxis.X)!.ForwardSoftLimit);
        Assert.Null(coordinator.TryGetMotionLimits(EngineeringAxis.X)!.ReverseSoftLimit);

        controller.ReportMotionLimits = false;
        Assert.Null(coordinator.TryGetMotionLimits(EngineeringAxis.X));
    }
}
