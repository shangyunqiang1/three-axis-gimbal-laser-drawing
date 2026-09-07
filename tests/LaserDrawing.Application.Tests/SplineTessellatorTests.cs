using LaserDrawing.Domain;
using LaserDrawing.Import;

namespace LaserDrawing.Application.Tests;

public sealed class SplineTessellatorTests
{
    [Fact]
    public void Many_disconnected_spans_preserve_geometry_without_quadratic_knot_scans()
    {
        const int spans = 2000;
        var controls = Enumerable.Range(0, spans * 2).Select(i => Point(i, i % 2)).ToArray();
        var knots = new CountingKnots(Enumerable.Range(0, spans + 1).SelectMany(i => new[] { (double)i, (double)i }).ToArray());
        var contours = SplineTessellator.Tessellate(controls, knots, 1, null, .01, spans * 2);
        Assert.Equal(spans, contours.Count);
        for (var i = 0; i < spans; i++)
            Assert.Equal(new[] { controls[2 * i], controls[2 * i + 1] }, contours[i]);
        // Deterministic work bound; independent of machine speed and CI scheduling.
        Assert.True(knots.Reads < knots.Count * 100, $"Excessive knot reads: {knots.Reads}");
    }

    private sealed class CountingKnots(double[] values) : IReadOnlyList<double>
    {
        public int Reads { get; private set; }
        public int Count => values.Length;
        public double this[int index] { get { Reads++; return values[index]; } }
        public IEnumerator<double> GetEnumerator()
        {
            for (var i = 0; i < Count; i++) yield return this[i];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Theory]
    [MemberData(nameof(PolynomialSplines))]
    public void Polynomial_splines_stay_within_requested_polyline_error(
        PaperPoint[] controls, double[] knots, int degree)
    {
        const double tolerance = .025;
        var contours = SplineTessellator.Tessellate(controls, knots, degree, null, tolerance, 10_000);

        Assert.Single(contours);
        AssertCurveWithinTolerance(controls, knots, degree, null, contours[0], tolerance);
    }

    public static TheoryData<PaperPoint[], double[], int> PolynomialSplines => new()
    {
        {
            [Point(0, 0), Point(10, 20), Point(20, 0)],
            [0, 0, 0, 1, 1, 1], 2
        },
        {
            [Point(0, 0), Point(6, 25), Point(24, -20), Point(32, 5), Point(40, 10)],
            [0, 0, 0, 0, 1, 2, 2, 2, 2], 3
        }
    };

    [Fact]
    public void Rational_quarter_circle_stays_within_requested_polyline_error()
    {
        const double tolerance = .002;
        PaperPoint[] controls = [Point(1, 0), Point(1, 1), Point(0, 1)];
        double[] knots = [0, 0, 0, 1, 1, 1];
        double[] weights = [1, Math.Sqrt(.5), 1];

        var contours = SplineTessellator.Tessellate(controls, knots, 2, weights, tolerance, 10_000);

        Assert.Single(contours);
        AssertCurveWithinTolerance(controls, knots, 2, weights, contours[0], tolerance);
        Assert.All(contours[0], point => Assert.InRange(Math.Sqrt(point.U.Value * point.U.Value + point.V.Value * point.V.Value), .999999, 1.000001));
    }

    [Fact]
    public void Non_clamped_uniform_quadratic_uses_its_actual_domain_endpoints()
    {
        PaperPoint[] controls = [Point(0, 0), Point(5, 20), Point(20, -5), Point(35, 10)];
        double[] knots = [0, 1, 2, 3, 4, 5, 6];
        var contours = SplineTessellator.Tessellate(controls, knots, 2, null, .01, 10_000);

        Assert.Single(contours);
        Assert.Equal(Evaluate(controls, knots, 2, null, 2), contours[0][0]);
        Assert.Equal(Evaluate(controls, knots, 2, null, 4), contours[0][^1]);
        AssertCurveWithinTolerance(controls, knots, 2, null, contours[0], .01);
    }

    [Fact]
    public void Full_internal_knot_multiplicity_starts_a_new_contour()
    {
        PaperPoint[] controls = [Point(0, 0), Point(1, 0), Point(1, 1), Point(5, 5), Point(6, 5), Point(6, 6)];
        double[] knots = [0, 0, 0, 1, 1, 1, 2, 2, 2];

        var contours = SplineTessellator.Tessellate(controls, knots, 2, null, .01, 10_000);

        Assert.Equal(2, contours.Count);
        Assert.Equal(Point(1, 1), contours[0][^1]);
        Assert.Equal(Point(5, 5), contours[1][0]);
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(-1d)]
    public void Invalid_weights_are_rejected(double invalidWeight)
    {
        var error = Assert.Throws<InvalidOperationException>(() => SplineTessellator.Tessellate(
            [Point(0, 0), Point(1, 1), Point(2, 0)], [0, 0, 0, 1, 1, 1], 2, [1, invalidWeight, 1], .1, 100));
        Assert.Contains("权重", error.Message);
    }

    [Fact]
    public void Invalid_knot_vector_is_rejected()
    {
        var error = Assert.Throws<InvalidOperationException>(() => SplineTessellator.Tessellate(
            [Point(0, 0), Point(1, 1), Point(2, 0)], [0, 0, .5, .25, 1, 1], 2, null, .1, 100));
        Assert.Contains("节点", error.Message);
    }

    [Fact]
    public void Point_limit_is_never_silently_truncated()
    {
        var error = Assert.Throws<SplineTessellationLimitException>(() => SplineTessellator.Tessellate(
            [Point(0, 0), Point(10, 20), Point(20, 0)], [0, 0, 0, 1, 1, 1], 2, null, .001, 2));
        Assert.Contains("超过 2", error.Message);
    }

    private static void AssertCurveWithinTolerance(IReadOnlyList<PaperPoint> controls, IReadOnlyList<double> knots, int degree, IReadOnlyList<double>? weights, IReadOnlyList<PaperPoint> polyline, double tolerance)
    {
        var start = knots[degree];
        var end = knots[controls.Count];
        for (var index = 0; index <= 20_000; index++)
        {
            var point = Evaluate(controls, knots, degree, weights, start + (end - start) * index / 20_000d);
            Assert.True(DistanceToPolyline(point, polyline) <= tolerance + 1e-9,
                $"Sample {index} exceeds tolerance: {DistanceToPolyline(point, polyline)} > {tolerance}");
        }
    }

    private static PaperPoint Evaluate(IReadOnlyList<PaperPoint> controls, IReadOnlyList<double> knots, int degree, IReadOnlyList<double>? weights, double parameter)
    {
        var n = controls.Count - 1;
        var span = parameter == knots[n + 1] ? n : Enumerable.Range(degree, n - degree + 1).Last(index => knots[index] <= parameter && parameter < knots[index + 1]);
        var working = Enumerable.Range(0, degree + 1).Select(index =>
        {
            var weight = weights?[span - degree + index] ?? 1;
            var point = controls[span - degree + index];
            return (X: point.U.Value * weight, Y: point.V.Value * weight, W: weight);
        }).ToArray();
        for (var level = 1; level <= degree; level++)
            for (var index = degree; index >= level; index--)
            {
                var denominator = knots[span + 1 + index - level] - knots[span - degree + index];
                var alpha = denominator == 0 ? 0 : (parameter - knots[span - degree + index]) / denominator;
                working[index] = (
                    working[index - 1].X + (working[index].X - working[index - 1].X) * alpha,
                    working[index - 1].Y + (working[index].Y - working[index - 1].Y) * alpha,
                    working[index - 1].W + (working[index].W - working[index - 1].W) * alpha);
            }
        return Point(working[degree].X / working[degree].W, working[degree].Y / working[degree].W);
    }

    private static double DistanceToPolyline(PaperPoint point, IReadOnlyList<PaperPoint> polyline) =>
        polyline.Zip(polyline.Skip(1), (start, end) => DistanceToSegment(point, start, end)).Min();

    private static double DistanceToSegment(PaperPoint point, PaperPoint start, PaperPoint end)
    {
        var dx = end.U.Value - start.U.Value;
        var dy = end.V.Value - start.V.Value;
        var denominator = dx * dx + dy * dy;
        var t = denominator == 0 ? 0 : Math.Clamp(((point.U.Value - start.U.Value) * dx + (point.V.Value - start.V.Value) * dy) / denominator, 0, 1);
        var x = start.U.Value + t * dx;
        var y = start.V.Value + t * dy;
        return Math.Sqrt((point.U.Value - x) * (point.U.Value - x) + (point.V.Value - y) * (point.V.Value - y));
    }

    private static PaperPoint Point(double x, double y) => new(new Millimeters(x), new Millimeters(y));
}
