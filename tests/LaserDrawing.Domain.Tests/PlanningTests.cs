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
    }
}
