using LaserDrawing.Domain;

namespace LaserDrawing.Import;

public sealed class SplineTessellationLimitException(string message) : InvalidOperationException(message);

/// <summary>样条离散点及其在样条参数域中的位置；参数用于反查几何来源与沿曲线反向延长。</summary>
public sealed record SplineSample(PaperPoint Point, double Parameter);

/// <summary>
/// 样条离散结果：轮廓采样点，加上可在参数域外解析延续的齐次表示（每个非零节点区间都是独立 Bézier 段）。
/// </summary>
public sealed record SplineTessellation(
    IReadOnlyList<IReadOnlyList<SplineSample>> Contours, SplineShape Shape, string Description)
{
    /// <summary>纯坐标视图，供只关心折线的调用方使用。</summary>
    public IReadOnlyList<IReadOnlyList<PaperPoint>> Points =>
        Contours.Select(contour => (IReadOnlyList<PaperPoint>)contour.Select(sample => sample.Point).ToArray()).ToArray();
}

/// <summary>Converts planar polynomial and rational B-splines into polylines with a geometric error bound.</summary>
public static class SplineTessellator
{
    private const int MaximumSubdivisionDepth = 64;

    public static IReadOnlyList<IReadOnlyList<PaperPoint>> Tessellate(
        IReadOnlyList<PaperPoint> controlPoints,
        IReadOnlyList<double> knots,
        int degree,
        IReadOnlyList<double>? weights,
        double toleranceMm,
        int maxPoints,
        CancellationToken cancellationToken = default) =>
        TessellateWithGeometry(controlPoints, knots, degree, weights, toleranceMm, maxPoints, cancellationToken).Points;

    /// <summary>
    /// 除折线外还返回可解析延续的几何描述：节点矢量已提升到每个区间都是独立 Bézier 段，
    /// 控制点是齐次坐标（X = w·u、Y = w·v），因此反向延长可以在跨度外继续使用同一条多项式。
    /// </summary>
    public static SplineTessellation TessellateWithGeometry(
        IReadOnlyList<PaperPoint> controlPoints,
        IReadOnlyList<double> knots,
        int degree,
        IReadOnlyList<double>? weights,
        double toleranceMm,
        int maxPoints,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Validate(controlPoints, knots, degree, weights, toleranceMm, maxPoints, cancellationToken);

        var points = new List<HomogeneousPoint>(controlPoints.Count);
        for (var index = 0; index < controlPoints.Count; index++)
        {
            CheckCancellation(cancellationToken, index);
            var weight = weights?[index] ?? 1;
            points.Add(new(controlPoints[index].U.Value * weight, controlPoints[index].V.Value * weight, weight));
        }
        var refinedKnots = knots.ToList();
        var domainStart = refinedKnots[degree];
        var domainEnd = refinedKnots[points.Count];
        var discontinuities = DomainBreaks(knots, domainStart, domainEnd, cancellationToken)
            .Where(knot => knot > domainStart && knot < domainEnd && Multiplicity(knots, knot, cancellationToken) >= degree + 1)
            .ToHashSet();

        // Raising every domain break to p + 1 turns every non-zero knot span into a rational Bezier segment.
        // This includes non-clamped domain ends: their original control polygon is not a Bezier polygon.
        foreach (var knot in DomainBreaks(refinedKnots, domainStart, domainEnd, cancellationToken))
            while (Multiplicity(refinedKnots, knot, cancellationToken) < degree + 1)
                InsertKnot(points, refinedKnots, degree, knot, domainStart, domainEnd, cancellationToken);

        var contours = new List<IReadOnlyList<SplineSample>>();
        List<SplineSample>? contour = null;
        var emitted = 0;

        for (var span = degree; span < points.Count; span++)
        {
            CheckCancellation(cancellationToken, span);
            if (refinedKnots[span] >= refinedKnots[span + 1]) continue;
            if (refinedKnots[span] < domainStart || refinedKnots[span + 1] > domainEnd) continue;

            var startsDiscontinuity = contour is null || discontinuities.Contains(refinedKnots[span]);
            if (startsDiscontinuity)
            {
                contour = [];
                contours.Add(contour);
            }

            var bezier = points.GetRange(span - degree, degree + 1);
            var currentContour = contour!;
            AppendBezier(bezier, currentContour, refinedKnots[span], refinedKnots[span + 1], toleranceMm,
                ref emitted, maxPoints, 0, appendStart: currentContour.Count == 0, cancellationToken);
        }

        if (contours.Count == 0)
            throw new InvalidOperationException("样条在有效参数域内没有非零节点区间。");
        var shape = new SplineShape(
            points.Select(point => new HomogeneousControlPoint(point.X, point.Y, point.W)).ToArray(),
            refinedKnots.ToArray(), degree);
        return new(contours, shape,
            $"次数 {degree}、控制点 {controlPoints.Count}、节点 {knots.Count}、参数域 [{domainStart:R}, {domainEnd:R}]");
    }

    private static void Validate(IReadOnlyList<PaperPoint>? controlPoints, IReadOnlyList<double>? knots, int degree, IReadOnlyList<double>? weights, double toleranceMm, int maxPoints, CancellationToken cancellationToken)
    {
        if (controlPoints is null || knots is null) throw new InvalidOperationException("样条控制点和节点矢量不能为空。");
        if (degree is < 1 or > 8) throw new InvalidOperationException("样条次数必须在 1 到 8 之间。");
        if (controlPoints.Count < degree + 1) throw new InvalidOperationException("样条控制点数量不足以支持该次数。");
        if (knots.Count != controlPoints.Count + degree + 1) throw new InvalidOperationException("样条节点数量必须等于控制点数量加次数加一。");
        if (!double.IsFinite(toleranceMm) || toleranceMm <= 0) throw new InvalidOperationException("样条离散容差必须为正的有限数值。");
        if (maxPoints < 2) throw new InvalidOperationException("样条离散点上限至少必须为 2。");
        for (var index = 0; index < controlPoints.Count; index++)
        {
            CheckCancellation(cancellationToken, index);
            if (!double.IsFinite(controlPoints[index].U.Value) || !double.IsFinite(controlPoints[index].V.Value)) throw new InvalidOperationException("样条控制点必须为有限坐标。");
        }
        var runLength = 0;
        for (var index = 0; index < knots.Count; index++)
        {
            CheckCancellation(cancellationToken, index);
            if (!double.IsFinite(knots[index]) || index > 0 && knots[index - 1] > knots[index]) throw new InvalidOperationException("样条节点必须是非递减的有限数值。");
            runLength = index > 0 && knots[index] == knots[index - 1] ? runLength + 1 : 1;
            if (runLength > degree + 1) throw new InvalidOperationException("样条节点重数不能超过次数加一。");
        }
        if (weights is not null)
        {
            if (weights.Count != controlPoints.Count) throw new InvalidOperationException("有理样条权重必须与控制点数量一致且为正的有限数值。");
            for (var index = 0; index < weights.Count; index++)
            {
                CheckCancellation(cancellationToken, index);
                if (!double.IsFinite(weights[index]) || weights[index] <= 0) throw new InvalidOperationException("有理样条权重必须与控制点数量一致且为正的有限数值。");
            }
        }

        var domainStart = knots[degree];
        var domainEnd = knots[controlPoints.Count];
        if (domainEnd <= domainStart) throw new InvalidOperationException("样条有效参数域必须有正长度。");
    }

    private static IReadOnlyList<double> DomainBreaks(IReadOnlyList<double> knots, double domainStart, double domainEnd, CancellationToken cancellationToken)
    {
        var result = new List<double>();
        for (var index = 0; index < knots.Count; index++)
        {
            CheckCancellation(cancellationToken, index);
            var value = knots[index];
            if (value >= domainStart && value <= domainEnd && (result.Count == 0 || result[^1] != value)) result.Add(value);
        }
        return result;
    }

    private static int Multiplicity(IReadOnlyList<double> knots, double value, CancellationToken cancellationToken)
    {
        return KnotBound(knots, value, upper: true, cancellationToken) - KnotBound(knots, value, upper: false, cancellationToken);
    }

    // The vector has been validated as sorted. Equal-knot bounds avoid rescanning it per span.
    private static int KnotBound(IReadOnlyList<double> knots, double value, bool upper, CancellationToken cancellationToken)
    {
        var low = 0;
        var high = knots.Count;
        while (low < high)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var middle = low + (high - low) / 2;
            if (knots[middle] < value || upper && knots[middle] == value) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    private static void InsertKnot(List<HomogeneousPoint> points, List<double> knots, int degree, double parameter, double domainStart, double domainEnd, CancellationToken cancellationToken)
    {
        var n = points.Count - 1;
        var multiplicity = Multiplicity(knots, parameter, cancellationToken);
        var span = FindInsertionSpan(knots, parameter, degree, n, domainStart, domainEnd, cancellationToken);
        if (multiplicity >= degree + 1) throw new InvalidOperationException("样条节点插入超过了允许的节点重数。");

        var result = new HomogeneousPoint[points.Count + 1];
        for (var index = 0; index <= span - degree; index++) { CheckCancellation(cancellationToken, index); result[index] = points[index]; }
        for (var index = span - multiplicity; index <= n; index++) { CheckCancellation(cancellationToken, index); result[index + 1] = points[index]; }
        for (var index = span - degree + 1; index <= span - multiplicity; index++)
        {
            CheckCancellation(cancellationToken, index);
            var denominator = knots[index + degree] - knots[index];
            if (denominator <= 0 || !double.IsFinite(denominator)) throw new InvalidOperationException("样条节点无法形成有效的插值区间。");
            var alpha = (parameter - knots[index]) / denominator;
            result[index] = HomogeneousPoint.Lerp(points[index - 1], points[index], alpha);
        }

        points.Clear();
        points.AddRange(result);
        knots.Insert(span + 1, parameter);
    }

    private static int FindInsertionSpan(IReadOnlyList<double> knots, double parameter, int degree, int n, double domainStart, double domainEnd, CancellationToken cancellationToken)
    {
        var last = LastIndexOf(knots, parameter, cancellationToken);
        if (parameter == domainEnd && parameter != domainStart)
        {
            // At a non-clamped right endpoint the last occurrence is n + 1, not n.  That is
            // the insertion span required by the standard knot-insertion recurrence.
            if (last == n + 1) return last;
            if (last > n + 1) return n;
        }
        if (parameter == domainStart && last >= degree) return last;
        return Math.Min(last, n);
    }

    private static int LastIndexOf(IReadOnlyList<double> values, double value, CancellationToken cancellationToken)
    {
        var index = KnotBound(values, value, upper: true, cancellationToken) - 1;
        if (index >= 0 && values[index] == value) return index;
        throw new InvalidOperationException("样条节点插入参数不在节点矢量中。");
    }

    private static void AppendBezier(IReadOnlyList<HomogeneousPoint> controlPoints, List<SplineSample> destination,
        double from, double to, double toleranceMm, ref int emitted, int maxPoints, int depth, bool appendStart,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsFlatEnough(controlPoints, toleranceMm, cancellationToken))
        {
            if (appendStart) AppendPoint(controlPoints[0], from, destination, ref emitted, maxPoints);
            AppendPoint(controlPoints[^1], to, destination, ref emitted, maxPoints);
            return;
        }
        if (depth >= MaximumSubdivisionDepth)
            throw new SplineTessellationLimitException($"样条在 {MaximumSubdivisionDepth} 层细分后仍不能满足 {toleranceMm} mm 误差界。");

        var (left, right) = Split(controlPoints, cancellationToken);
        var middle = (from + to) / 2;
        AppendBezier(left, destination, from, middle, toleranceMm, ref emitted, maxPoints, depth + 1, appendStart, cancellationToken);
        AppendBezier(right, destination, middle, to, toleranceMm, ref emitted, maxPoints, depth + 1, appendStart: false, cancellationToken);
    }

    private static void AppendPoint(HomogeneousPoint point, double parameter, List<SplineSample> destination,
        ref int emitted, int maxPoints)
    {
        if (++emitted > maxPoints) throw new SplineTessellationLimitException($"样条在指定误差界下需要超过 {maxPoints} 个离散点。");
        destination.Add(new(point.ToPaperPoint(), parameter));
    }

    private static bool IsFlatEnough(IReadOnlyList<HomogeneousPoint> controlPoints, double toleranceMm, CancellationToken cancellationToken)
    {
        var start = controlPoints[0].ToCartesian();
        var end = controlPoints[^1].ToCartesian();
        for (var index = 0; index < controlPoints.Count; index++)
        {
            CheckCancellation(cancellationToken, index);
            if (DistanceToSegment(controlPoints[index].ToCartesian(), start, end) > toleranceMm) return false;
        }
        return true;
    }

    private static double DistanceToSegment((double X, double Y) point, (double X, double Y) start, (double X, double Y) end)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var lengthSquared = dx * dx + dy * dy;
        if (lengthSquared == 0) return Math.Sqrt((point.X - start.X) * (point.X - start.X) + (point.Y - start.Y) * (point.Y - start.Y));
        var t = Math.Clamp(((point.X - start.X) * dx + (point.Y - start.Y) * dy) / lengthSquared, 0, 1);
        var x = start.X + t * dx;
        var y = start.Y + t * dy;
        return Math.Sqrt((point.X - x) * (point.X - x) + (point.Y - y) * (point.Y - y));
    }

    private static (IReadOnlyList<HomogeneousPoint> Left, IReadOnlyList<HomogeneousPoint> Right) Split(IReadOnlyList<HomogeneousPoint> controlPoints, CancellationToken cancellationToken)
    {
        var count = controlPoints.Count;
        var triangle = controlPoints.ToArray();
        var left = new HomogeneousPoint[count];
        var right = new HomogeneousPoint[count];
        left[0] = triangle[0];
        right[^1] = triangle[^1];
        for (var level = 1; level < count; level++)
        {
            for (var index = 0; index < count - level; index++)
            {
                CheckCancellation(cancellationToken, index);
                triangle[index] = HomogeneousPoint.Lerp(triangle[index], triangle[index + 1], .5);
            }
            left[level] = triangle[0];
            right[count - level - 1] = triangle[count - level - 1];
        }
        return (left, right);
    }

    private static void CheckCancellation(CancellationToken cancellationToken, int index)
    {
        if ((index & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
    }

    private readonly record struct HomogeneousPoint(double X, double Y, double W)
    {
        public static HomogeneousPoint Lerp(HomogeneousPoint left, HomogeneousPoint right, double amount) =>
            new(left.X + (right.X - left.X) * amount, left.Y + (right.Y - left.Y) * amount, left.W + (right.W - left.W) * amount);

        public (double X, double Y) ToCartesian()
        {
            if (!double.IsFinite(W) || W <= 0 || !double.IsFinite(X) || !double.IsFinite(Y)) throw new InvalidOperationException("有理样条细分产生了无效的齐次坐标。");
            var x = X / W;
            var y = Y / W;
            if (!double.IsFinite(x) || !double.IsFinite(y)) throw new InvalidOperationException("有理样条细分产生了无效的笛卡尔坐标。");
            return (x, y);
        }

        public PaperPoint ToPaperPoint()
        {
            var (x, y) = ToCartesian();
            return new PaperPoint(new Millimeters(x), new Millimeters(y));
        }
    }
}
