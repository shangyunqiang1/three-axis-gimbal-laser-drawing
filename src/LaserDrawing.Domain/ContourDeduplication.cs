namespace LaserDrawing.Domain;

/// <summary>
/// 轨迹去重：不允许一个地方重复绘制。往返重描或共线搭接的走线只允许激光执行一次：
/// 先把与其它端点共线搭接的长段在搭接点拆分成基本线段，再按无向基本段去重（保留首次出现），
/// 最后在每个轮廓内部把保留的线段重组为若干连续笔划（欧拉分解：优先从上一笔划终点续笔，
/// 其次从奇度端点起笔，尽量减少关激光空移）。重组只在轮廓内部进行，绝不桥接不同轮廓，
/// 因此不会把独立的 CAD 图元用激光连起来；未发生实际去重的轮廓按原样返回，
/// 逐点曲线标记（IsCurveSample 等）不丢失。
/// </summary>
public static class ContourDeduplication
{
    /// <summary>判定同点与共线搭接的几何容差（0.1 µm），远小于光斑直径与纸面投影容差。</summary>
    private const double Tolerance = 1e-4;
    /// <summary>端点网格单元尺寸下限（mm），避免极小图形把采样步数撑得过大。</summary>
    private const double MinimumCellSize = .1;

    /// <summary>返回去除重复绘制后的笔划序列；轮廓间相对顺序不变，被完全重复的轮廓整条消失。</summary>
    public static IReadOnlyList<IReadOnlyList<PaperPoint>> RemoveRepeatedDrawing(
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours, CancellationToken cancellationToken = default)
    {
        if (contours.Count == 0) return [];

        // 端点按 0.1 µm 网格吸附（首现坐标为该点基准），展开为原始线段；零长段直接丢弃。
        var vertices = new List<PaperPoint>();
        var coordinates = new List<(double U, double V)>();
        var vertexIndex = new Dictionary<(long U, long V), int>();
        var segments = new List<RawSegment>();
        var zeroLengthRemoved = new bool[contours.Count];
        for (var contourIndex = 0; contourIndex < contours.Count; contourIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var contour = contours[contourIndex];
            for (var pointIndex = 1; pointIndex < contour.Count; pointIndex++)
            {
                var start = VertexOf(contour[pointIndex - 1]);
                var end = VertexOf(contour[pointIndex]);
                if (start == end) zeroLengthRemoved[contourIndex] = true;
                else segments.Add(new(contourIndex, start, end));
            }
        }
        if (segments.Count == 0) return [];

        var elementary = SplitAtTouchingEndpoints(segments, coordinates, cancellationToken);
        return Reassemble(contours, vertices, elementary, zeroLengthRemoved, cancellationToken);

        int VertexOf(PaperPoint point)
        {
            if (!double.IsFinite(point.U.Value) || !double.IsFinite(point.V.Value))
                throw new PlanningException("轨迹坐标必须为有限数值。", PlanningFailureCategory.InvalidInput);
            var key = ((long)Math.Round(point.U.Value / Tolerance), (long)Math.Round(point.V.Value / Tolerance));
            if (vertexIndex.TryGetValue(key, out var index)) return index;
            index = vertices.Count;
            vertexIndex[key] = index;
            vertices.Add(point);
            coordinates.Add((point.U.Value, point.V.Value));
            return index;
        }
    }

    private readonly record struct RawSegment(int Contour, int Start, int End);

    private readonly record struct ElementarySegment(int Contour, int Start, int End);

    /// <summary>
    /// 把每条线段在“其它端点落在其上”的位置切开，使重叠关系变成端点一致的基本段。
    /// 端点检索用均匀网格：沿线段按半格步长采样并取 3×3 邻域，保证距线段 Tolerance
    /// 以内的所有端点都会被检测到。
    /// </summary>
    private static List<ElementarySegment> SplitAtTouchingEndpoints(List<RawSegment> segments,
        List<(double U, double V)> coordinates, CancellationToken cancellationToken)
    {
        double minU = double.PositiveInfinity, minV = double.PositiveInfinity;
        double maxU = double.NegativeInfinity, maxV = double.NegativeInfinity;
        foreach (var (u, v) in coordinates)
        {
            minU = Math.Min(minU, u);
            maxU = Math.Max(maxU, u);
            minV = Math.Min(minV, v);
            maxV = Math.Max(maxV, v);
        }
        var cell = Math.Max(MinimumCellSize, Math.Max(maxU - minU, maxV - minV) / 64);
        var grid = new Dictionary<(int U, int V), List<int>>();
        for (var index = 0; index < coordinates.Count; index++)
        {
            var key = CellOf(coordinates[index].U, coordinates[index].V, cell);
            if (!grid.TryGetValue(key, out var bucket)) grid[key] = bucket = [];
            bucket.Add(index);
        }

        var elementary = new List<ElementarySegment>();
        var candidates = new List<(double Along, int Vertex)>();
        var nearbyVertices = new HashSet<int>();
        var visitedCells = new HashSet<(int U, int V)>();
        foreach (var segment in segments)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (au, av) = coordinates[segment.Start];
            var (bu, bv) = coordinates[segment.End];
            var du = bu - au;
            var dv = bv - av;
            var length = Math.Sqrt(du * du + dv * dv);
            candidates.Clear();
            if (length > 2 * Tolerance)
            {
                CollectNearbyVertices(au, av, du, dv, length, cell, grid, visitedCells, nearbyVertices);
                foreach (var vertex in nearbyVertices)
                {
                    if (vertex == segment.Start || vertex == segment.End) continue;
                    var (pu, pv) = coordinates[vertex];
                    var along = ((pu - au) * du + (pv - av) * dv) / length;
                    if (along <= Tolerance || along >= length - Tolerance) continue;
                    if (Math.Abs((pu - au) * dv - (pv - av) * du) / length > Tolerance) continue;
                    candidates.Add((along, vertex));
                }
            }
            candidates.Sort((left, right) =>
            {
                var order = left.Along.CompareTo(right.Along);
                return order != 0 ? order : left.Vertex.CompareTo(right.Vertex);
            });
            var previous = segment.Start;
            foreach (var (_, vertex) in candidates)
            {
                elementary.Add(new(segment.Contour, previous, vertex));
                previous = vertex;
            }
            elementary.Add(new(segment.Contour, previous, segment.End));
        }
        return elementary;
    }

    private static void CollectNearbyVertices(double au, double av, double du, double dv, double length, double cell,
        Dictionary<(int U, int V), List<int>> grid, HashSet<(int U, int V)> visitedCells, HashSet<int> result)
    {
        visitedCells.Clear();
        result.Clear();
        var steps = Math.Max(1, (int)Math.Ceiling(2 * length / cell));
        for (var step = 0; step <= steps; step++)
        {
            var t = (double)step / steps;
            var (centerU, centerV) = CellOf(au + du * t, av + dv * t, cell);
            for (var offsetU = -1; offsetU <= 1; offsetU++)
            {
                for (var offsetV = -1; offsetV <= 1; offsetV++)
                {
                    var key = (centerU + offsetU, centerV + offsetV);
                    if (!visitedCells.Add(key) || !grid.TryGetValue(key, out var bucket)) continue;
                    foreach (var vertex in bucket) result.Add(vertex);
                }
            }
        }
    }

    private static (int U, int V) CellOf(double u, double v, double cell) =>
        ((int)Math.Floor(u / cell), (int)Math.Floor(v / cell));

    private static IReadOnlyList<IReadOnlyList<PaperPoint>> Reassemble(
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours, List<PaperPoint> vertices,
        List<ElementarySegment> elementary, bool[] zeroLengthRemoved, CancellationToken cancellationToken)
    {
        var elementaryCount = new int[contours.Count];
        var seen = new HashSet<(int Start, int End)>();
        var keptByContour = new List<List<(int Start, int End)>>(contours.Count);
        for (var index = 0; index < contours.Count; index++) keptByContour.Add([]);
        foreach (var segment in elementary)
        {
            elementaryCount[segment.Contour]++;
            var key = (Math.Min(segment.Start, segment.End), Math.Max(segment.Start, segment.End));
            if (seen.Add(key)) keptByContour[segment.Contour].Add((segment.Start, segment.End));
        }

        var strokes = new List<IReadOnlyList<PaperPoint>>();
        for (var contourIndex = 0; contourIndex < contours.Count; contourIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var kept = keptByContour[contourIndex];
            if (kept.Count == 0) continue;
            // 没有零长段也没有重复段被裁剪时按原样返回，保留逐点曲线标记并避免无谓的顶点细分。
            if (kept.Count == elementaryCount[contourIndex] && !zeroLengthRemoved[contourIndex])
            {
                strokes.Add(contours[contourIndex]);
                continue;
            }
            foreach (var stroke in BuildStrokes(kept))
                strokes.Add(stroke.Select(vertex => vertices[vertex]).ToArray());
        }
        return strokes;
    }

    /// <summary>
    /// 把一个轮廓内保留的基本段重组为覆盖每段恰一次的连续笔划（欧拉分解）。
    /// 基本段从 remaining 集合结构性消费（取走即移除），任何单点失效都表现为
    /// 快速失败或结果不完整，而不会死循环耗尽内存。
    /// </summary>
    private static List<int[]> BuildStrokes(List<(int Start, int End)> kept)
    {
        var incident = new Dictionary<int, List<int>>();
        for (var index = 0; index < kept.Count; index++)
        {
            AddIncident(incident, kept[index].Start, index);
            AddIncident(incident, kept[index].End, index);
        }
        var remaining = new HashSet<int>(Enumerable.Range(0, kept.Count));
        var verticesWithEdges = incident.Keys.OrderBy(vertex => vertex).ToArray();
        var strokes = new List<int[]>();
        var resume = -1;
        while (remaining.Count > 0)
        {
            if (!TryPickStart(resume, incident, remaining, verticesWithEdges, out var start))
                throw new InvalidOperationException("轨迹重组仍有未用基本段却找不到可续笔的顶点，基本段邻接关系异常。");
            var stroke = new List<int> { start };
            var position = start;
            while (TryTakeUnused(position, incident, remaining, out var segment))
            {
                var (segmentStart, segmentEnd) = kept[segment];
                position = segmentStart == position ? segmentEnd : segmentStart;
                stroke.Add(position);
            }
            strokes.Add([.. stroke]);
            resume = position;
        }
        return strokes;
    }

    private static bool TryPickStart(int resume, Dictionary<int, List<int>> incident, HashSet<int> remaining,
        int[] verticesWithEdges, out int start)
    {
        // 上一笔划终点仍有未用边时原地续笔（空移为零）；否则优先奇度端点起笔。
        if (resume >= 0 && HasUnusedEdge(resume, incident, remaining))
        {
            start = resume;
            return true;
        }
        foreach (var vertex in verticesWithEdges)
        {
            if (HasUnusedEdge(vertex, incident, remaining) && UnusedEdgeCount(vertex, incident, remaining) % 2 == 1)
            {
                start = vertex;
                return true;
            }
        }
        foreach (var vertex in verticesWithEdges)
        {
            if (HasUnusedEdge(vertex, incident, remaining))
            {
                start = vertex;
                return true;
            }
        }
        start = -1;
        return false;
    }

    /// <summary>取走顶点处一条未用基本段：从 remaining 集合移除即结构性消费，不会被重复取到。</summary>
    private static bool TryTakeUnused(int vertex, Dictionary<int, List<int>> incident,
        HashSet<int> remaining, out int segment)
    {
        if (incident.TryGetValue(vertex, out var edges))
        {
            foreach (var candidate in edges)
            {
                if (remaining.Remove(candidate))
                {
                    segment = candidate;
                    return true;
                }
            }
        }
        segment = -1;
        return false;
    }

    private static bool HasUnusedEdge(int vertex, Dictionary<int, List<int>> incident, HashSet<int> remaining)
    {
        if (incident.TryGetValue(vertex, out var edges))
        {
            foreach (var candidate in edges)
                if (remaining.Contains(candidate)) return true;
        }
        return false;
    }

    private static int UnusedEdgeCount(int vertex, Dictionary<int, List<int>> incident, HashSet<int> remaining)
    {
        var count = 0;
        if (incident.TryGetValue(vertex, out var edges))
        {
            foreach (var candidate in edges)
                if (remaining.Contains(candidate)) count++;
        }
        return count;
    }

    private static void AddIncident(Dictionary<int, List<int>> incident, int vertex, int segment)
    {
        if (!incident.TryGetValue(vertex, out var edges)) incident[vertex] = edges = [];
        edges.Add(segment);
    }
}
