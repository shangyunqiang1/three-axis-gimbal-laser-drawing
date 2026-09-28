using LaserDrawing.Domain;

namespace LaserDrawing.Domain.Tests;

public class PlanningTests
{
    [Theory]
    [InlineData(2e-9)]
    [InlineData(1e-7)]
    [InlineData(5e-6)]
    public void Structural_inverse_resolves_nonzero_submicron_moves(double distance)
    {
        var model = new CalibratedKinematicsModel(new("micro", SchemaVersion: 2, LaserOffsetZ: 55), SoftLimits.Default);
        var setup = new PaperSetup(new(1000), new(65), new(180), new(240), new(0), new(0), "micro");
        var start = model.Inverse(new(new(20), new(30)), setup, null);
        Assert.True(start.IsSuccess, start.Error);
        var target = new PaperPoint(new(20 + distance), new(30));
        var end = model.Inverse(target, setup, start.Value);
        Assert.True(end.IsSuccess, end.Error);
        Assert.NotEqual(start.Value, end.Value);
        var projected = model.Forward(end.Value!, setup);
        Assert.True(projected.IsSuccess, projected.Error);
        Assert.InRange(Math.Abs(projected.Value!.U.Value - target.U.Value), 0, distance / 10);
    }

    private static PaperSetup Setup => new(new(1000), new(1000), new(800), new(600), new(0), new(0), "dh-v1");

    [Fact]
    public void Cancellation_during_projection_stops_without_returning_partial_plan()
    {
        using var cancellation = new CancellationTokenSource();
        var model = new CancelingModel(cancellation);
        var planner = new TrajectoryPlanner(model);
        Assert.Throws<OperationCanceledException>(() => planner.Plan(
            [new(new(0), new(0)), new(new(10), new(10)), new(new(20), new(20))],
            Setup, new("test", 10, .2) { RapidApproachDistanceMm = 0 }, cancellation.Token));
        // 第一次逆解是待机位求解（Xc=0、ΔZ=0 时即 (0,0,0)），其后是各轨迹点；取消应发生在绘制段的投影检查中。
        Assert.Equal(3, model.InverseCalls);
    }

    private sealed class CancelingModel(CancellationTokenSource cancellation) : IKinematicsModel
    {
        private readonly DemoKinematicsModel _inner = new(SoftLimits.Default);
        public int InverseCalls { get; private set; }
        private int _forwardCalls;
        public string ModelVersion => "cancel-test";
        public KinematicsResult<AxisPoint> Inverse(PaperPoint point, AxisPoint? previous)
        {
            InverseCalls++;
            return _inner.Inverse(point, previous);
        }
        public KinematicsResult<PaperPoint> Forward(AxisPoint axes)
        {
            // 取消应发生在绘制段的投影检查中：待机位求解只用逆解，不再消耗正解次数。
            if (++_forwardCalls >= 2) cancellation.Cancel();
            return _inner.Forward(axes);
        }
    }

    [Fact]
    public void Layout_reports_scale_and_reserves_error_margin()
    {
        var layout = ArtworkLayout.Fit([[new(new(0), new(0)), new(new(10), new(10))]], Setup, 2);
        Assert.Equal(59.6, layout.Scale);
        Assert.Equal(-298, layout.Contours[0][0].V.Value);
        Assert.Equal(298, layout.Contours[0][1].V.Value);
        Assert.Throws<InvalidOperationException>(() => ArtworkLayout.Fit(layout.Contours, Setup, 300));
        Assert.Throws<InvalidOperationException>(() => ArtworkLayout.Fit(layout.Contours, Setup, double.NaN));
    }

    [Fact]
    public void Planner_rejects_zero_length_and_out_of_paper_paths()
    {
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(new(new(-500), new(500), new(-90), new(90), new(-60), new(60))));
        Assert.Throws<PlanningException>(() => planner.Plan([new(new(0), new(0)), new(new(0), new(0))], Setup, new("test", 10, .2)));
        Assert.Throws<PlanningException>(() => planner.Plan([new(new(0), new(0)), new(new(450), new(0))], Setup, new("test", 10, .2)));
        var point = new AxisPoint(new(0), new(0), new(0));
        Assert.False(new BufferBlock(0, [new(point, LaserGate.Off), new(point, (LaserGate)42), new(point, LaserGate.Off)], "").IsValid(512));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Parameters_reject_nonfinite_values(double value)
    {
        Assert.NotEmpty((Setup with { Width = new(value) }).Validate());
        Assert.NotEmpty((Setup with { VerticalOffsetZ = new(value) }).Validate());
        Assert.NotEmpty((Setup with { ReferenceDistance = new(value) }).Validate());
        Assert.NotEmpty(new Recipe("test", value, .2) { RapidApproachDistanceMm = 0 }.Validate());
        Assert.NotEmpty(new Recipe("test", 100, value) { RapidApproachDistanceMm = 0 }.Validate());
    }

    [Fact]
    public void Layout_fits_all_contours_together_without_distorting_or_joining_them()
    {
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours =
        [ [new(new(10), new(20)), new(new(30), new(30))], [new(new(20), new(25)), new(new(25), new(25))] ];
        var result = ArtworkLayout.FitContours(contours, Setup with { Width = new(200), Height = new(200), CenterX = new(50), VerticalOffsetZ = new(-10) });
        Assert.Equal(2, result.Count);
        Assert.Equal(new PaperPoint(new(-50), new(-60)), result[0][0]);
        Assert.Equal(new PaperPoint(new(150), new(40)), result[0][1]);
        Assert.Equal(new PaperPoint(new(50), new(-10)), result[1][0]);
    }

    [Fact]
    public void Layout_supports_vertical_lines_but_rejects_zero_length_artwork()
    {
        var result = ArtworkLayout.FitContours([[new(new(4), new(0)), new(new(4), new(10))]], Setup);
        Assert.Equal(new PaperPoint(new(0), new(-300)), result[0][0]);
        Assert.Equal(new PaperPoint(new(0), new(300)), result[0][1]);
        Assert.Throws<InvalidOperationException>(() => ArtworkLayout.FitContours([[new(new(1), new(1)), new(new(1), new(1))]], Setup));
    }

    [Fact]
    public void Duration_uses_speed_profile_and_is_independent_of_straight_line_sampling_density()
    {
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(new(new(-500), new(500), new(-90), new(90), new(-60), new(60))));
        var recipe = new Recipe("test", 10, .2) { RapidApproachDistanceMm = 0 };
        var sparse = planner.Plan([new(new(0), new(0)), new(new(30), new(40))], Setup, recipe);
        var dense = planner.Plan([new(new(0), new(0)), new(new(15), new(20)), new(new(30), new(40))], Setup, recipe);
        Assert.True(sparse.EstimatedDuration > TimeSpan.FromSeconds(5));
        Assert.Equal(sparse.EstimatedDuration, dense.EstimatedDuration);
        var separated = planner.PlanContours([[new(new(0), new(0)), new(new(10), new(0))], [new(new(100), new(0)), new(new(110), new(0))]], Setup, recipe);
        Assert.True(separated.EstimatedDuration > TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Planner_emits_sp_profiles_with_zero_contour_boundary_speeds()
    {
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(new(new(-500), new(500), new(-90), new(90), new(-60), new(60))));
        var plan = planner.Plan([new(new(0), new(0)), new(new(10), new(0)), new(new(20), new(0))], Setup,
            new("test", 10, .2, MaxSegmentLengthMm: 100) { RapidApproachDistanceMm = 0 });
        var drawing = plan.Blocks.Single().Commands.Where(command => command.Laser == LaserGate.On).ToArray();

        Assert.Equal(2, drawing.Length);
        var first = Assert.IsType<SegmentSpeedProfile>(drawing[0].SpeedProfile);
        var second = Assert.IsType<SegmentSpeedProfile>(drawing[1].SpeedProfile);
        Assert.Equal(0, first.StartSpeed);
        Assert.Equal(first.CruiseSpeed, first.EndSpeed, 8);
        Assert.Equal(second.CruiseSpeed, second.StartSpeed, 8);
        Assert.Equal(0, second.EndSpeed);
        Assert.True(first.IsValid);
        Assert.True(second.IsValid);
    }

    [Fact]
    public void Travel_legs_move_at_the_demo_drawing_pace_instead_of_axis_defaults()
    {
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(new(new(-500), new(500), new(-90), new(90), new(-60), new(60))));
        // 待机位 (Xc,0,0)=(0,0,0) 在模型限位内：纸面投影 (0,0)，演示模型下 U=X/0.15、V=A×10。
        var setup = new PaperSetup(new(1000), new(0), new(800), new(600), new(0), new(0), "demo");
        const double drawingSpeed = 10.0;
        var plan = planner.PlanContours(
            [[new(new(100), new(0)), new(new(100), new(50))], [new(new(200), new(0)), new(new(200), new(50))]],
            setup, new Recipe("test", drawingSpeed, .2, MaxSegmentLengthMm: 100) { RapidApproachDistanceMm = 0 });
        var commands = plan.Blocks.SelectMany(block => block.Commands).ToArray();

        // 开场直达首点：起始位姿未知，按 X 平移与纸面 1:1 取待机动作速度，段首段尾零速。
        var approach = Assert.IsType<SegmentSpeedProfile>(commands[0].SpeedProfile);
        Assert.Equal(new SegmentSpeedProfile(drawingSpeed, 0, 0), approach);

        Assert.Equal(new AxisPoint(new(15), new(0), new(0)), commands[0].Target);
        // 第二轮廓的定位腿从上一轮廓终点出发。
        var secondPositioning = Assert.IsType<SegmentSpeedProfile>(commands[3].SpeedProfile);
        Assert.Equal(drawingSpeed * Math.Sqrt(15 * 15 + 5 * 5) / Math.Sqrt(100 * 100 + 50 * 50), secondPositioning.CruiseSpeed, 6);
        Assert.Equal(0, secondPositioning.StartSpeed);
        Assert.Equal(0, secondPositioning.EndSpeed);

        // 回待机腿：光点以绘制速度从最后轨迹点 (200,50) 滑回纸面中心。
        var returnLeg = Assert.IsType<SegmentSpeedProfile>(commands[^1].SpeedProfile);
        Assert.Equal(drawingSpeed * Math.Sqrt(30 * 30 + 5 * 5) / Math.Sqrt(200 * 200 + 50 * 50), returnLeg.CruiseSpeed, 6);
        Assert.Equal(0, returnLeg.StartSpeed);
        Assert.Equal(0, returnLeg.EndSpeed);
    }

    [Fact]
    public void Zero_length_travel_legs_keep_no_speed_profile()
    {
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(new(new(-500), new(500), new(-90), new(90), new(-60), new(60))));
        var setup = new PaperSetup(new(1000), new(0), new(800), new(600), new(0), new(0), "demo");
        // 轮廓终点正好落在待机位的纸面投影 (0,0)：回待机腿零行程，保持无速度指令。
        var plan = planner.Plan([new(new(100), new(0)), new(new(0), new(0))], setup,
            new Recipe("test", 10, .2, MaxSegmentLengthMm: 100) { RapidApproachDistanceMm = 0 });
        var commands = plan.Blocks.SelectMany(block => block.Commands).ToArray();

        Assert.Equal(new AxisPoint(new(0), new(0), new(0)), commands[^1].Target);
        Assert.Null(commands[^1].SpeedProfile);
    }

    [Fact]
    public void Planner_slows_sp_profile_at_a_sharp_corner()
    {
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(new(new(-500), new(500), new(-90), new(90), new(-60), new(60))));
        var plan = planner.Plan([new(new(0), new(0)), new(new(20), new(0)), new(new(20), new(20))], Setup, new("test", 10, .2, MaxSegmentLengthMm: 100));
        var drawing = plan.Blocks.Single().Commands.Where(command => command.Laser == LaserGate.On).ToArray();
        var first = Assert.IsType<SegmentSpeedProfile>(drawing[0].SpeedProfile);
        var paperCornerSpeed = first.EndSpeed / (first.CruiseSpeed / 10);

        Assert.InRange(paperCornerSpeed, 0, 10 / Math.Sqrt(2) + 1e-8);
        Assert.True(paperCornerSpeed < 10);
    }

    [Fact]
    public void Planner_lookahead_obeys_acceleration_and_deceleration_on_short_segments()
    {
        var acceleration = 100d;
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(new(new(-500), new(500), new(-90), new(90), new(-60), new(60))));
        var plan = planner.Plan([new(new(0), new(0)), new(new(.01), new(0)), new(new(.02), new(0))], Setup,
            new Recipe("test", 10, .2, CornerAccelerationMmPerSecondSquared: acceleration) { RapidApproachDistanceMm = 0 });
        var drawing = plan.Blocks.Single().Commands.Where(command => command.Laser == LaserGate.On).ToArray();
        var first = Assert.IsType<SegmentSpeedProfile>(drawing[0].SpeedProfile);
        var second = Assert.IsType<SegmentSpeedProfile>(drawing[1].SpeedProfile);
        var junctionSpeedInPaper = first.EndSpeed / (first.CruiseSpeed / 10);
        var reachable = Math.Sqrt(2 * acceleration * .01);

        Assert.InRange(junctionSpeedInPaper, 0, reachable + 1e-8);
        Assert.Equal(junctionSpeedInPaper, second.StartSpeed / (second.CruiseSpeed / 10), 8);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Recipe_rejects_invalid_corner_acceleration(double acceleration) =>
        Assert.NotEmpty(new Recipe("test", 100, .2, CornerAccelerationMmPerSecondSquared: acceleration) { RapidApproachDistanceMm = 0 }.Validate());

    [Fact]
    public void Plan_hash_is_culture_independent_and_includes_recipe()
    {
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(SoftLimits.Default));
        PaperPoint[] points = [new(new(.5), new(.25)), new(new(10.5), new(1.25))];
        var recipe = new Recipe("test", 10, .2) { RapidApproachDistanceMm = 0 };
        var original = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("en-US");
            var first = planner.Plan(points, Setup, recipe);
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
            Assert.Equal(first.Hash, planner.Plan(points, Setup, recipe).Hash);
            Assert.NotEqual(first.Hash, planner.Plan(points, Setup, recipe with { DrawingSpeedMmPerSecond = 20 }).Hash);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = original; }
    }

    [Fact]
    public void Nonlinear_projection_is_subdivided_to_meet_tolerance()
    {
        var planner = new TrajectoryPlanner(new CurvedModel());
        PaperPoint[] points = [new(new(0), new(0)), new(new(10), new(0))];
        var coarse = planner.Plan(points, Setup, new("test", 10, 30) { RapidApproachDistanceMm = 0 });
        var fine = planner.Plan(points, Setup, new("test", 10, .1) { RapidApproachDistanceMm = 0 });
        Assert.True(fine.Blocks[0].Commands.Count > coarse.Blocks[0].Commands.Count);
        var execution = Assert.Single(fine.ExecutionContours);
        Assert.Equal(points[0], execution[0]);
        Assert.Equal(points[^1], execution[^1]);
        Assert.Equal(fine.Blocks.SelectMany(block => block.Commands).Count(command => command.Laser == LaserGate.On) + 1,
            fine.ExecutionPointCount);
        Assert.All(execution, point => Assert.Equal(0, point.V.Value));
        Assert.Equal(execution.OrderBy(point => point.U.Value), execution);
        var commands = fine.Blocks[0].Commands;
        for (var index = 1; index < commands.Count - 1; index++)
        {
            var left = commands[index - 1].Target;
            var right = commands[index].Target;
            var x = (left.X.Value + right.X.Value) / 2;
            Assert.InRange(Math.Abs((left.A.Value + right.A.Value) / 2 - x * x), 0, .1);
        }
        var streamed = planner.Plan(points, Setup, new("test", 10, .001, 16));
        Assert.True(streamed.Blocks.Count > 1);
        Assert.All(streamed.Blocks, block => Assert.True(block.IsValid(16)));
    }

    private sealed class CurvedModel : IKinematicsModel
    {
        public string ModelVersion => "test-curve";
        public KinematicsResult<AxisPoint> Inverse(PaperPoint point, AxisPoint? previous) =>
            KinematicsResult<AxisPoint>.Success(new(point.U, new(point.V.Value + point.U.Value * point.U.Value), new(0)));
        public KinematicsResult<PaperPoint> Forward(AxisPoint axes) =>
            KinematicsResult<PaperPoint>.Success(new(axes.X, new(axes.A.Value - axes.X.Value * axes.X.Value)));
    }

    [Fact]
    public void Paper_setup_keeps_documented_distance_semantics()
    {
        var setup = new PaperSetup(new(1000), new(1000), new(800), new(600), new(0), new(0), "dh-v1");
        Assert.Equal(2000, setup.CorrectedDistance.Value);
        Assert.Empty(setup.Validate());
    }

    [Fact]
    public void Paper_setup_rejects_out_of_range_distance_and_keeps_finite_value_rules()
    {
        var setup = new PaperSetup(new(400), new(1000), new(1200), new(600), new(0), new(0), "dh-v1");
        Assert.Contains(setup.Validate(), x => x.Contains("500–2000"));
        Assert.DoesNotContain(setup.Validate(), x => x.Contains("X 轴"));

        // Xc 的行程适配取决于实际生效软限位（预检按控制器读回校验），纸面校验只负责有限性等几何规则。
        var valid = new PaperSetup(new(1000), new(1000), new(800), new(600), new(80), new(0), "dh-v1");
        Assert.Empty(valid.Validate());
        var nonFinite = valid with { CenterX = new Millimeters(double.NaN) };
        Assert.Contains(nonFinite.Validate(), x => x.Contains("有限数值"));
    }

    [Fact]
    public void Buffer_compiler_requires_closed_ttl_boundaries()
    {
        var point = new AxisPoint(new(0), new(0), new(0));
        var compiler = new BufferCompiler();
        Assert.Throws<PlanningException>(() => compiler.Compile([new(point, LaserGate.On), new(point, LaserGate.Off)], 512));
        var blocks = compiler.Compile([new(point, LaserGate.Off), new(point, LaserGate.On), new(point, LaserGate.Off)], 512);
        Assert.Single(blocks);
        Assert.True(blocks[0].IsValid(512));
        Assert.Equal(5, blocks[0].ControllerInstructionCount);
    }

    [Fact]
    public void Buffer_compiler_counts_move_op_transitions_and_splits_at_the_streaming_chunk_limit()
    {
        var point = new AxisPoint(new(0), new(0), new(0));
        var withinCapacity = new List<MotionCommand> { new(point, LaserGate.Off) };
        withinCapacity.AddRange(Enumerable.Repeat(new MotionCommand(point, LaserGate.On), 508));
        withinCapacity.Add(new(point, LaserGate.Off, true));

        var blocks = new BufferCompiler().Compile(withinCapacity, 512);
        Assert.True(blocks.Count > 1);
        Assert.All(blocks, block =>
        {
            Assert.True(block.IsValid(128));
            Assert.InRange(block.ControllerInstructionCount, 2, 128);
        });

        withinCapacity.Insert(withinCapacity.Count - 1, new(point, LaserGate.On));
        Assert.All(new BufferCompiler().Compile(withinCapacity, 512), block => Assert.True(block.IsValid(128)));
    }

    [Fact]
    public void Buffer_compiler_splits_a_long_lit_contour_without_dropping_or_travelling_any_draw_moves()
    {
        var points = Enumerable.Range(0, 300)
            .Select(index => new AxisPoint(new(index), new(0), new(0)))
            .ToArray();
        var commands = new List<MotionCommand> { new(points[0], LaserGate.Off) };
        commands.AddRange(points.Select(point => new MotionCommand(point, LaserGate.On, SpeedProfile: new(100, 25, 50))));
        commands.Add(new(points[^1], LaserGate.Off, IsContourBoundary: true));

        var blocks = new BufferCompiler().Compile(commands, 512);

        Assert.True(blocks.Count > 2);
        Assert.All(blocks, block =>
        {
            Assert.True(block.IsValid(128));
            Assert.InRange(block.ControllerInstructionCount, 2, 128);
        });
        Assert.Equal(points, blocks.SelectMany(block => block.Commands)
            .Where(command => command.Laser == LaserGate.On)
            .Select(command => command.Target));
        Assert.All(blocks.SelectMany(block => block.Commands).Where(command => command.Laser == LaserGate.On),
            command => Assert.Equal(new SegmentSpeedProfile(100, 25, 50), command.SpeedProfile));
        for (var index = 0; index < blocks.Count - 1; index++)
        {
            Assert.Equal(LaserGate.Off, blocks[index].Commands[^1].Laser);
            Assert.Equal(LaserGate.Off, blocks[index + 1].Commands[0].Laser);
            Assert.Equal(blocks[index].Commands[^1].Target, blocks[index + 1].Commands[0].Target);
        }
    }

    [Fact]
    public void Buffer_compiler_rejects_capacity_that_cannot_wrap_one_lit_move()
    {
        var point = new AxisPoint(new(0), new(0), new(0));

        var error = Assert.Throws<PlanningException>(() =>
            new BufferCompiler().Compile([new(point, LaserGate.Off), new(point, LaserGate.On), new(point, LaserGate.Off)], 4));

        Assert.Contains("至少需要 5", error.Message);
    }

    [Fact]
    public void Buffer_compiler_keeps_a_full_draw_block_safe_when_the_original_tail_contains_off_and_return_moves()
    {
        var standby = new AxisPoint(new(0), new(0), new(0));
        var start = new AxisPoint(new(1), new(0), new(0));
        var end = new AxisPoint(new(2), new(0), new(0));
        var blocks = new BufferCompiler().Compile(
            [new(standby, LaserGate.Off), new(start, LaserGate.Off), new(end, LaserGate.On),
             new(end, LaserGate.Off), new(standby, LaserGate.Off, IsContourBoundary: true)], 5);

        Assert.Equal(3, blocks.Count);
        Assert.All(blocks, block => Assert.True(block.IsValid(5)));
        Assert.Equal(end, blocks[1].Commands[^1].Target);
        Assert.Equal(end, blocks[2].Commands[0].Target);
        Assert.Equal(standby, blocks[^1].Commands[^1].Target);
    }

    [Fact]
    public void Buffer_compiler_splits_long_off_only_travel_without_exceeding_the_queue_limit()
    {
        var commands = Enumerable.Range(0, 12)
            .Select(index => new MotionCommand(new AxisPoint(new(index), new(0), new(0)), LaserGate.Off))
            .ToArray();

        var blocks = new BufferCompiler().Compile(commands, 2);

        Assert.True(blocks.Count > 1);
        Assert.All(blocks, block => Assert.True(block.IsValid(2)));
        Assert.Equal(commands[0].Target, blocks[0].Commands[0].Target);
        Assert.Equal(commands[^1].Target, blocks[^1].Commands[^1].Target);
    }

    [Fact]
    public void Planner_streams_more_than_one_controller_buffer_without_changing_execution_points()
    {
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(new(new(-500), new(500), new(-90), new(90), new(-60), new(60))));
        var plan = planner.Plan([new(new(0), new(0)), new(new(60), new(0))], Setup,
            new Recipe("test", 10, .2, MaxSegmentLengthMm: .1) { RapidApproachDistanceMm = 0 });

        Assert.True(plan.ExecutionPointCount > 512);
        Assert.True(plan.Blocks.Count > 1);
        Assert.Equal(plan.ExecutionPointCount - 1, plan.Blocks.SelectMany(block => block.Commands).Count(command => command.Laser == LaserGate.On));
        Assert.All(plan.Blocks, block => Assert.True(block.IsValid(128)));
    }

    [Fact]
    public void Planner_rejects_more_than_one_hundred_thousand_execution_points()
    {
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(new(new(-500), new(500), new(-90), new(90), new(-60), new(60))));

        var error = Assert.Throws<PlanningException>(() => planner.Plan(
            [new(new(0), new(0)), new(new(100), new(0)), new(new(200), new(0))], Setup,
            new Recipe("test", 10, .2, MaxSegmentLengthMm: .0016) { RapidApproachDistanceMm = 0 }));

        Assert.Contains("100,000", error.Message);
    }

    [Fact]
    public void Planner_turns_ttl_off_between_separate_imported_contours()
    {
        // 测试行程显式给出（覆盖负方向坐标），不依赖随包默认限位 0～150。
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(new(new(-500), new(500), new(-90), new(90), new(-60), new(60))));
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours =
        [
            [new(new(-20), new(0)), new(new(-10), new(0))],
            [new(new(10), new(0)), new(new(20), new(0))]
        ];
        var setup = new PaperSetup(new(1000), new(1000), new(800), new(600), new(0), new(0), "dh-v1");
        var plan = planner.PlanContours(contours, setup, new Recipe("test", 100, .2, MaxSegmentLengthMm: 100) { RapidApproachDistanceMm = 0 });
        var commands = Assert.Single(plan.Blocks).Commands;

        // 开场关光直达首点，只有收尾回待机。
        Assert.Equal([LaserGate.Off, LaserGate.On, LaserGate.Off, LaserGate.Off, LaserGate.On, LaserGate.Off, LaserGate.Off],
            commands.Select(command => command.Laser));
        Assert.Equal(new AxisPoint(new(-3), new(0), new(0)), commands[0].Target);
        Assert.Equal(AxisPoint.Standby, commands[^1].Target);
        Assert.True(commands[2].IsContourBoundary);
        Assert.True(commands[^1].IsContourBoundary);
    }

    [Fact]
    public void Structural_kinematics_maps_and_reverse_maps_paper_coordinates()
    {
        var calibration = new KinematicCalibration("p0-structure-v1", SchemaVersion: 2);
        var model = new CalibratedKinematicsModel(calibration, SoftLimits.Default);
        var setup = new PaperSetup(new(1000), new(0), new(800), new(600), new(0), new(0), "structure-v1");

        var axes = model.Inverse(new(new(200), new(150)), setup, null);
        var paper = model.Forward(axes.Value!, setup);

        Assert.True(axes.IsSuccess);
        Assert.True(paper.IsSuccess);
        Assert.Equal(0, axes.Value!.X.Value);
        Assert.InRange(axes.Value.A.Value, 11, 12);
        Assert.InRange(axes.Value.B.Value, 8, 9);
        Assert.Equal(200, paper.Value!.U.Value, 5);
        Assert.Equal(150, paper.Value.V.Value, 5);
    }

    [Fact]
    public void Structural_kinematics_keeps_nominal_center_at_axis_zero()
    {
        var model = new CalibratedKinematicsModel(new("p0-structure-v1", SchemaVersion: 2), SoftLimits.Default);
        var setup = new PaperSetup(new(1000), new(0), new(800), new(600), new(0), new(0), "structure-v1");

        var axes = model.Inverse(new(new(0), new(0)), setup, null);

        Assert.True(axes.IsSuccess);
        Assert.Equal(new AxisPoint(new(0), new(0), new(0)), axes.Value);
    }

    [Fact]
    public void Calibrated_zero_ray_defines_the_paper_normal_and_v_origin()
    {
        var calibration = new KinematicCalibration("installed-v1", SchemaVersion: 2, LaserOffsetX: 12, LaserOffsetY: 8, LaserOffsetZ: -4,
            LaserYawDegrees: .4, LaserPitchDegrees: -.3, AxisOffsetX: 2, AxisOffsetZ: 1);
        var model = new CalibratedKinematicsModel(calibration, SoftLimits.Default);
        var setup = new PaperSetup(new(1000), new(0), new(800), new(600), new(25), new(-30), "installed-v1");

        // 零位光斑落点定义纸面法向与 V 原点：轴位 (Xc,0,0) 投影为 V=0；ΔZ 是打印区域中心的真实高度偏移，
        // 需要俯仰 B≈atan2(ΔZ, Dcorr) 才能照准纸面中心 (Xc, ΔZ)。
        var center = model.Forward(new(new(25), new(0), new(0)), setup);
        var standby = model.Inverse(new(new(25), new(-30)), setup, null);
        var axes = model.Inverse(new(new(125), new(70)), setup, null);
        var roundTrip = model.Forward(axes.Value!, setup);

        Assert.True(center.IsSuccess);
        Assert.Equal(25, center.Value!.U.Value, 6);
        Assert.Equal(0, center.Value.V.Value, 6);
        Assert.True(standby.IsSuccess);
        Assert.Equal(25, standby.Value!.X.Value, 6);
        Assert.InRange(standby.Value.A.Value, -0.5, 0.5);
        // ΔZ<0 → 待机位俯仰向下；安装偏置使精确角度偏离 atan2(ΔZ, Dcorr)，照准由正解回投断言保证。
        Assert.True(standby.Value.B.Value < 0);
        var standbyPaper = model.Forward(standby.Value!, setup);
        Assert.True(standbyPaper.IsSuccess);
        // 逆解按纸面误差 1e-5 收敛：待机回投的 V 以四位小数核对。
        Assert.Equal(25, standbyPaper.Value!.U.Value, 4);
        Assert.Equal(-30, standbyPaper.Value.V.Value, 4);
        Assert.True(axes.IsSuccess);
        Assert.True(roundTrip.IsSuccess);
        Assert.Equal(125, roundTrip.Value!.U.Value, 4);
        Assert.Equal(70, roundTrip.Value.V.Value, 4);
    }

    [Fact]
    public void Standby_legs_aim_at_the_paper_center_of_a_vertically_offset_paper()
    {
        var model = new CalibratedKinematicsModel(new("p0-structure-v1", SchemaVersion: 2), SoftLimits.Default);
        var planner = new TrajectoryPlanner(model);
        // ΔZ=50：打印区域中心比零位光斑落点高 50 mm，待机腿的 B 必须抬向纸面中心。
        var setup = new PaperSetup(new(1000), new(0), new(800), new(600), new(0), new(50), "structure-v1");
        var plan = planner.Plan([new(new(-200), new(50)), new(new(200), new(50))], setup,
            new Recipe("test", 100, .2, MaxSegmentLengthMm: 100) { RapidApproachDistanceMm = 0 });
        var commands = plan.Blocks.SelectMany(block => block.Commands).ToArray();

        // 开场关光直达首点，收尾指向逆解出的待机位。
        Assert.Equal(-200, model.Forward(commands[0].Target, setup).Value!.U.Value, 4);
        var standby = commands[^1].Target;
        Assert.Equal(new AxisPoint(new(0), new(0), standby.B), standby);
        Assert.Equal(Math.Atan2(50, 1000) * 180 / Math.PI, standby.B.Value, 2);
        Assert.Equal(standby, commands[^1].Target);
        var paper = model.Forward(standby, setup);
        Assert.True(paper.IsSuccess, paper.Error);
        Assert.Equal(0, paper.Value!.U.Value, 4);
        Assert.Equal(50, paper.Value.V.Value, 4);

        // 待机位随 ΔZ 回零：ΔZ=0 时待机腿仍是 (Xc, 0, 0)。
        var levelPlan = planner.Plan([new(new(-200), new(0)), new(new(200), new(0))], setup with { VerticalOffsetZ = new(0) },
            new Recipe("test", 100, .2, MaxSegmentLengthMm: 100) { RapidApproachDistanceMm = 0 });
        var levelCommands = levelPlan.Blocks.SelectMany(block => block.Commands).ToArray();
        Assert.Equal(-200, model.Forward(levelCommands[0].Target, setup with { VerticalOffsetZ = new(0) }).Value!.U.Value, 4);
        Assert.Equal(new AxisPoint(new(0), new(0), new(0)), levelCommands[^1].Target);
    }

    [Fact]
    public void Greater_paper_distance_requires_less_angle_for_the_same_point()
    {
        var model = new CalibratedKinematicsModel(new("p0-structure-v1", SchemaVersion: 2), SoftLimits.Default);
        var near = new PaperSetup(new(500), new(0), new(800), new(600), new(0), new(0), "structure-v1");
        var far = near with { PaperDistance = new Millimeters(1500) };

        var nearAxes = model.Inverse(new(new(200), new(100)), near, null);
        var farAxes = model.Inverse(new(new(200), new(100)), far, null);

        Assert.True(nearAxes.IsSuccess);
        Assert.True(farAxes.IsSuccess);
        Assert.True(Math.Abs(farAxes.Value!.A.Value) < Math.Abs(nearAxes.Value!.A.Value));
        Assert.True(Math.Abs(farAxes.Value.B.Value) < Math.Abs(nearAxes.Value.B.Value));
    }

    [Fact]
    public void Paper_distance_correction_changes_the_structural_solution()
    {
        var model = new CalibratedKinematicsModel(new("p0-structure-v1", SchemaVersion: 2), SoftLimits.Default);
        var baseSetup = new PaperSetup(new(1000), new(0), new(800), new(600), new(0), new(0), "structure-v1");
        var correctedSetup = baseSetup with { ReferenceDistance = new Millimeters(100) };

        var baseAxes = model.Inverse(new(new(200), new(100)), baseSetup, null);
        var correctedAxes = model.Inverse(new(new(200), new(100)), correctedSetup, null);

        Assert.True(baseAxes.IsSuccess);
        Assert.True(correctedAxes.IsSuccess);
        Assert.True(Math.Abs(correctedAxes.Value!.A.Value) < Math.Abs(baseAxes.Value!.A.Value));
        Assert.True(Math.Abs(correctedAxes.Value.B.Value) < Math.Abs(baseAxes.Value.B.Value));
    }

    [Fact]
    public void Structural_calibration_enforces_baseline_tolerance()
    {
        Assert.Throws<InvalidOperationException>(() => new KinematicCalibration("bad", SchemaVersion: 2, LaserBaselineOffsetMm: .251).Validate());
        Assert.Throws<InvalidOperationException>(() => new KinematicCalibration("legacy").Validate());
        Assert.Equal(new SoftLimits(new(0), new(150), new(-38), new(38), new(-25), new(25)), SoftLimits.Default);
    }

    [Fact]
    public void Structural_calibration_requires_the_current_schema()
    {
        Assert.Throws<InvalidOperationException>(() => new KinematicCalibration("legacy").Validate());
    }

    [Fact]
    public void Plan_attaches_gate_delays_only_at_true_gate_transitions()
    {
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(new(new(-500), new(500), new(-90), new(90), new(-60), new(60))));
        var contours = new IReadOnlyList<PaperPoint>[]
        {
            [new(new(0), new(0)), new(new(60), new(0))],
            [new(new(0), new(10)), new(new(60), new(10))]
        };
        var plan = planner.PlanContours(contours, Setup, new Recipe("test", 10, .2, LaserOnDelayMs: 10, LaserOffDelayMs: 20) { RapidApproachDistanceMm = 0 });

        Assert.Equal(new LaserGateTiming(10, 20), plan.LaserTiming);
        var commands = plan.Blocks.SelectMany(block => block.Commands).ToArray();
        // 每个轮廓恰好一次开光转换（开光等待 10 ms）与一次关光转换（关光等待 20 ms）。
        Assert.Equal(2, commands.Count(command => command.Laser == LaserGate.On && command.GateDelayMs == 10));
        Assert.Equal(2, commands.Count(command => command.Laser == LaserGate.Off && command.GateDelayMs == 20));
        Assert.All(commands.Where(command => command.GateDelayMs != 0), command =>
            Assert.True((command.Laser == LaserGate.On && command.GateDelayMs == 10) ||
                        (command.Laser == LaserGate.Off && command.GateDelayMs == 20)));
        // SP 参数随运动进入缓冲，逐块计入 MOVE、门控、等待和三个速度参数。
        foreach (var block in plan.Blocks)
        {
            var transitions = block.Commands.Zip(block.Commands.Skip(1)).Count(pair => pair.First.Laser != pair.Second.Laser);
            var expectedInstructions = block.Commands.Count + transitions +
                block.Commands.Count(command => command.GateDelayMs > 0) +
                3 * block.Commands.Count(command => command.SpeedProfile is not null);
            Assert.Equal(expectedInstructions, block.ControllerInstructionCount);
        }
        // 等待期间不是运动指令：所有延迟命令本身仍是真实轨迹点。
        Assert.All(commands.Where(command => command.GateDelayMs > 0), command => Assert.True(double.IsFinite(command.Target.X.Value)));
    }

    [Fact]
    public void Zero_gate_delays_keep_the_command_stream_free_of_delay_instructions()
    {
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(new(new(-500), new(500), new(-90), new(90), new(-60), new(60))));
        var contour = new[] { new PaperPoint(new(0), new(0)), new PaperPoint(new(60), new(0)) };
        var implicitZero = planner.PlanContours([contour], Setup, new Recipe("test", 10, .2) { RapidApproachDistanceMm = 0 });
        var explicitZero = planner.PlanContours([contour], Setup, new Recipe("test", 10, .2, LaserOnDelayMs: 0, LaserOffDelayMs: 0) { RapidApproachDistanceMm = 0 });

        Assert.Equal(LaserGateTiming.Zero, implicitZero.LaserTiming);
        // 缓冲块是独立实例，按块哈希与结构逐项比较。
        Assert.Equal(implicitZero.Blocks.Select(block => block.Sha256), explicitZero.Blocks.Select(block => block.Sha256));
        Assert.Equal(implicitZero.Blocks.SelectMany(block => block.Commands).ToArray(),
            explicitZero.Blocks.SelectMany(block => block.Commands).ToArray());
        Assert.DoesNotContain(implicitZero.Blocks.SelectMany(block => block.Commands), command => command.GateDelayMs != 0);
        Assert.Equal(implicitZero.EstimatedDuration, explicitZero.EstimatedDuration);
    }

    [Fact]
    public void Plan_identity_and_estimated_duration_reflect_gate_delays()
    {
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(new(new(-500), new(500), new(-90), new(90), new(-60), new(60))));
        var contour = new[] { new PaperPoint(new(0), new(0)), new PaperPoint(new(60), new(0)) };
        var plain = planner.PlanContours([contour], Setup, new Recipe("test", 10, .2) { RapidApproachDistanceMm = 0 });
        var delayed = planner.PlanContours([contour], Setup, new Recipe("test", 10, .2, LaserOnDelayMs: 10, LaserOffDelayMs: 20) { RapidApproachDistanceMm = 0 });

        Assert.NotEqual(plain.Hash, delayed.Hash);
        // 单轮廓：一次开光等待 + 一次关光等待 = 30 ms。
        Assert.Equal(0.03, (delayed.EstimatedDuration - plain.EstimatedDuration).TotalSeconds, 6);
    }

    [Fact]
    public void Buffer_compiler_counts_gate_delay_instructions_and_carries_them_on_the_synthetic_close()
    {
        var points = Enumerable.Range(0, 300).Select(index => new AxisPoint(new(index), new(0), new(0))).ToArray();
        var commands = new List<MotionCommand> { new(points[0], LaserGate.Off) };
        commands.AddRange(points.Select(point => new MotionCommand(point, LaserGate.On) { GateDelayMs = 15 }));
        commands.Add(new(points[^1], LaserGate.Off, IsContourBoundary: true) { GateDelayMs = 25 });

        var blocks = new BufferCompiler().Compile(commands, 512, new LaserGateTiming(15, 25));

        Assert.True(blocks.Count > 2);
        Assert.All(blocks, block =>
        {
            Assert.True(block.IsValid(128));
            Assert.InRange(block.ControllerInstructionCount, 2, 128);
            // 分块新增的块尾关光同样是状态转换：合成的关闭命令必须携带关光等待。
            Assert.All(block.Commands.Where(command => command.Laser == LaserGate.Off), command =>
                Assert.True(command.GateDelayMs is 0 or 25));
            Assert.All(block.Commands.Where(command => command.Laser == LaserGate.On), command =>
                Assert.Equal(15, command.GateDelayMs));
        });
        // 每块第一条命令都是关光，且块首不引入开光转换之外的多余等待。
        Assert.All(blocks, block => Assert.Equal(LaserGate.Off, block.Commands[0].Laser));
    }

    [Fact]
    public void Buffer_compiler_rejects_capacity_that_cannot_fit_the_gate_delay_instructions()
    {
        var point = new AxisPoint(new(0), new(0), new(0));
        var commands = new[] { new MotionCommand(point, LaserGate.Off), new MotionCommand(point, LaserGate.On), new MotionCommand(point, LaserGate.Off) };

        var error = Assert.Throws<PlanningException>(() =>
            new BufferCompiler().Compile(commands, 5, new LaserGateTiming(10, 20)));

        Assert.Contains("至少需要 7", error.Message);
    }
}
