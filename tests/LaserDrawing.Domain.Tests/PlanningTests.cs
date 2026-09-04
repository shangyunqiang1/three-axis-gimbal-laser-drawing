using LaserDrawing.Domain;

namespace LaserDrawing.Domain.Tests;

public class PlanningTests
{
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
