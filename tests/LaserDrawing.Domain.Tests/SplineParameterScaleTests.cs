using LaserDrawing.Domain;

namespace LaserDrawing.Domain.Tests;

public sealed class SplineParameterScaleTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(1000)]
    public void Spline_lead_in_is_independent_of_knot_parameter_scale(double parameterScale)
    {
        var shape = new SplineShape([new(0, 0, 1), new(10, 0, 1), new(20, 0, 1), new(30, 0, 1)],
            [0, 0, 0, 0, parameterScale, parameterScale, parameterScale, parameterScale], 3);
        var curve = new SplineCurve(shape, "straight cubic");
        var stroke = new[] { Point(0), Point(3), Point(6) };
        var lead = LeadInBuilder.Build(stroke, 5, .05);
        Assert.Equal(-5, lead.TransitionPoint.U.Value, 6);
        Assert.Equal(0, lead.TransitionPoint.V.Value, 6);
        Assert.Equal(5, lead.LengthMm, 6);

        PaperPoint Point(double u) => new(new(u), new(0))
            { OutgoingSourceCurve = curve, IncomingSourceCurve = curve };
    }
}
