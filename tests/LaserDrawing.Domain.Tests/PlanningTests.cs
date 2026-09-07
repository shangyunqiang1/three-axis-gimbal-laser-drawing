using LaserDrawing.Domain;

namespace LaserDrawing.Domain.Tests;

public class PlanningTests
{
    private static PaperSetup Setup => new(new(1000), new(1000), new(800), new(600), new(0), new(0), "dh-v1");

    [Fact]
    public void Cancellation_during_projection_stops_without_returning_partial_plan()
    {
        using var cancellation = new CancellationTokenSource();
        var model = new CancelingModel(cancellation);
        var planner = new TrajectoryPlanner(model);
        Assert.Throws<OperationCanceledException>(() => planner.Plan(
            [new(new(0), new(0)), new(new(10), new(10)), new(new(20), new(20))],
            Setup, new("test", 10, .2), cancellation.Token));
        Assert.Equal(2, model.InverseCalls);
    }

    private sealed class CancelingModel(CancellationTokenSource cancellation) : IKinematicsModel
    {
        private readonly DemoKinematicsModel _inner = new(SoftLimits.Default);
        public int InverseCalls { get; private set; }
        public string ModelVersion => "cancel-test";
        public KinematicsResult<AxisPoint> Inverse(PaperPoint point, AxisPoint? previous)
        {
            InverseCalls++;
            return _inner.Inverse(point, previous);
        }
        public KinematicsResult<PaperPoint> Forward(AxisPoint axes)
        {
            cancellation.Cancel();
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
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(SoftLimits.Default));
        Assert.Throws<InvalidOperationException>(() => planner.Plan([new(new(0), new(0)), new(new(0), new(0))], Setup, new("test", 10, .2)));
        Assert.Throws<InvalidOperationException>(() => planner.Plan([new(new(0), new(0)), new(new(450), new(0))], Setup, new("test", 10, .2)));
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
        Assert.NotEmpty(new Recipe("test", value, .2).Validate());
        Assert.NotEmpty(new Recipe("test", 100, value).Validate());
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
    public void Duration_uses_drawing_length_and_is_independent_of_sampling_density()
    {
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(SoftLimits.Default));
        var recipe = new Recipe("test", 10, .2);
        var sparse = planner.Plan([new(new(0), new(0)), new(new(30), new(40))], Setup, recipe);
        var dense = planner.Plan([new(new(0), new(0)), new(new(15), new(20)), new(new(30), new(40))], Setup, recipe);
        Assert.Equal(TimeSpan.FromSeconds(5), sparse.EstimatedDuration);
        Assert.Equal(sparse.EstimatedDuration, dense.EstimatedDuration);
        var separated = planner.PlanContours([[new(new(0), new(0)), new(new(10), new(0))], [new(new(100), new(0)), new(new(110), new(0))]], Setup, recipe);
        Assert.Equal(TimeSpan.FromSeconds(2), separated.EstimatedDuration);
    }

    [Fact]
    public void Plan_hash_is_culture_independent_and_includes_recipe()
    {
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(SoftLimits.Default));
        PaperPoint[] points = [new(new(.5), new(.25)), new(new(10.5), new(1.25))];
        var recipe = new Recipe("test", 10, .2);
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
        var coarse = planner.Plan(points, Setup, new("test", 10, 30));
        var fine = planner.Plan(points, Setup, new("test", 10, .1));
        Assert.True(fine.Blocks[0].Commands.Count > coarse.Blocks[0].Commands.Count);
        var commands = fine.Blocks[0].Commands;
        for (var index = 1; index < commands.Count - 1; index++)
        {
            var left = commands[index - 1].Target;
            var right = commands[index].Target;
            var x = (left.X.Value + right.X.Value) / 2;
            Assert.InRange(Math.Abs((left.A.Value + right.A.Value) / 2 - x * x), 0, .1);
        }
        Assert.Throws<InvalidOperationException>(() => planner.Plan(points, Setup, new("test", 10, .001, 5)));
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
    public void Paper_setup_rejects_out_of_range_distance_and_soft_limit_overflow()
    {
        var setup = new PaperSetup(new(400), new(1000), new(1200), new(600), new(0), new(0), "dh-v1");
        Assert.Contains(setup.Validate(), x => x.Contains("500–2000"));
        Assert.Contains(setup.Validate(), x => x.Contains("X 轴软限位"));
    }

    [Fact]
    public void Buffer_compiler_requires_closed_ttl_boundaries()
    {
        var point = new AxisPoint(new(0), new(0), new(0));
        var compiler = new BufferCompiler();
        Assert.Throws<InvalidOperationException>(() => compiler.Compile([new(point, LaserGate.On), new(point, LaserGate.Off)], 512));
        var blocks = compiler.Compile([new(point, LaserGate.Off), new(point, LaserGate.On), new(point, LaserGate.Off)], 512);
        Assert.Single(blocks);
        Assert.True(blocks[0].IsValid(512));
        Assert.Equal(5, blocks[0].ControllerInstructionCount);
    }

    [Fact]
    public void Buffer_compiler_counts_move_op_transitions_against_the_512_item_limit()
    {
        var point = new AxisPoint(new(0), new(0), new(0));
        var withinCapacity = new List<MotionCommand> { new(point, LaserGate.Off) };
        withinCapacity.AddRange(Enumerable.Repeat(new MotionCommand(point, LaserGate.On), 508));
        withinCapacity.Add(new(point, LaserGate.Off, true));

        var block = Assert.Single(new BufferCompiler().Compile(withinCapacity, 512));
        Assert.Equal(512, block.ControllerInstructionCount);

        withinCapacity.Insert(withinCapacity.Count - 1, new(point, LaserGate.On));
        Assert.Throws<InvalidOperationException>(() => new BufferCompiler().Compile(withinCapacity, 512));
    }

    [Fact]
    public void Planner_turns_ttl_off_between_separate_imported_contours()
    {
        var planner = new TrajectoryPlanner(new DemoKinematicsModel(SoftLimits.Default));
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours =
        [
            [new(new(-20), new(0)), new(new(-10), new(0))],
            [new(new(10), new(0)), new(new(20), new(0))]
        ];
        var setup = new PaperSetup(new(1000), new(1000), new(800), new(600), new(0), new(0), "dh-v1");
        var plan = planner.PlanContours(contours, setup, new Recipe("test", 100, .2));
        var commands = Assert.Single(plan.Blocks).Commands;

        Assert.Equal([LaserGate.Off, LaserGate.On, LaserGate.Off, LaserGate.Off, LaserGate.On, LaserGate.Off], commands.Select(command => command.Laser));
        Assert.True(commands[2].IsContourBoundary);
        Assert.True(commands[^1].IsContourBoundary);
    }

    [Fact]
    public void Approved_kinematics_maps_and_reverse_maps_paper_coordinates()
    {
        var calibration = new KinematicCalibration("p0-grid-v1", 1, 0, 10, 0, .5, 2, .2, -.25, -3, true);
        var model = new CalibratedKinematicsModel(calibration, SoftLimits.Default);

        var axes = model.Inverse(new(new(20), new(40)), null);
        var paper = model.Forward(axes.Value!);

        Assert.True(axes.IsSuccess);
        Assert.True(paper.IsSuccess);
        Assert.Equal(30, axes.Value!.X.Value);
        Assert.Equal(22, axes.Value.A.Value);
        Assert.Equal(-9, axes.Value.B.Value);
        Assert.Equal(20, paper.Value!.U.Value, 6);
        Assert.Equal(40, paper.Value.V.Value, 6);
    }

    [Fact]
    public void Unapproved_kinematics_refuses_motion_mapping()
    {
        var calibration = new KinematicCalibration("not-approved", 1, 0, 0, 0, 1, 0, 1, 0, 0, false);
        var model = new CalibratedKinematicsModel(calibration, SoftLimits.Default);

        var result = model.Inverse(new(new(0), new(0)), null);

        Assert.False(result.IsSuccess);
        Assert.Contains("P0", result.Error);
    }
}
