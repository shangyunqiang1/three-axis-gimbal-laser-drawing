namespace LaserDrawing.Domain;

/// <summary>
/// 从左往右分区绘制排序（规则与验收见 doc/软件设计/从左往右分区绘制_规则与验收_2026-09-30.md）。
/// 以纸面坐标 U 向右、V 向上为准：横向范围明显重叠或嵌套的绘制单元归入同一区域，区域自左向右
/// 依次执行，区域内固定从上到下；开放笔划从左端起笔，闭合轮廓从最左点起笔并先向上绘制。
/// 它只消除跨区域来回补画并统一起笔，不拆散轮廓、不增删或移动任何几何点；圆与闭合轮廓内部的
/// 左右运动全部保留。排序在布局之后、去重与轨迹规划之前进行：去重只在轮廓内部重组、保持轮廓间
/// 相对顺序，因此排序结果经去重后仍然成立。
/// </summary>
public static class ContourRegionOrdering
{
    /// <summary>两单元横向区间交叠达到该阈值（纸面 mm）视为“明显重叠/交错”，归入同一区域。</summary>
    public const double OverlapThresholdMm = 1.0;

    /// <summary>区域内按顶部 V 从上到下排序时，顶部差在该阈值内视为并列，改按左端 U 排序。</summary>
    public const double TopTieThresholdMm = 0.5;

    /// <summary>端点重合与左右/上下并列的几何容差（0.1 µm），与轨迹去重同量级。</summary>
    private const double PointToleranceMm = 1e-4;

    private readonly record struct UnitBounds(double MinU, double MaxU, double MaxV);

    /// <summary>返回按区域与起笔规则排序、定向后的轮廓序列；原始顺序只作为确定性的并列兜底。</summary>
    public static IReadOnlyList<IReadOnlyList<PaperPoint>> Order(
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours, CancellationToken cancellationToken = default)
    {
        if (contours.Count == 0) return [];
        var bounds = new UnitBounds[contours.Count];
        for (var index = 0; index < contours.Count; index++)
        {
            double minU = double.PositiveInfinity, maxU = double.NegativeInfinity, maxV = double.NegativeInfinity;
            foreach (var point in contours[index])
            {
                minU = Math.Min(minU, point.U.Value);
                maxU = Math.Max(maxU, point.U.Value);
                maxV = Math.Max(maxV, point.V.Value);
            }
            bounds[index] = new(minU, maxU, maxV);
        }

        // 区域是“横向区间明显交叠或嵌套”的等价类（传递闭包）。按 MinU 扫描做并查合并；
        // 端点并列的归属由原始顺序兜底，保证同一输入永远得到同一划分。
        var parent = new int[contours.Count];
        for (var index = 0; index < parent.Length; index++) parent[index] = index;
        var sweep = Enumerable.Range(0, contours.Count)
            .OrderBy(index => bounds[index].MinU).ThenBy(index => index).ToArray();
        var scannedMaxU = double.NegativeInfinity;
        for (var position = 0; position < sweep.Length; position++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = bounds[sweep[position]];
            // 没有任何已扫描单元的横向范围延伸到当前左端时，它与左侧全部单元都不相交，直接跳过。
            if (scannedMaxU >= current.MinU)
            {
                for (var prior = 0; prior < position; prior++)
                {
                    if (bounds[sweep[prior]].MaxU < current.MinU) continue;
                    if (SharesRegion(bounds[sweep[prior]], current))
                        parent[Find(parent, sweep[prior])] = Find(parent, sweep[position]);
                }
            }
            scannedMaxU = Math.Max(scannedMaxU, current.MaxU);
        }

        // 各区域在扫描中的首次出现即其最左单元：区域列表因此天然自左向右。
        var regions = new List<List<int>>();
        var regionOfRoot = new Dictionary<int, int>();
        foreach (var index in sweep)
        {
            var root = Find(parent, index);
            if (!regionOfRoot.TryGetValue(root, out var region))
            {
                region = regions.Count;
                regionOfRoot[root] = region;
                regions.Add([]);
            }
            regions[region].Add(index);
        }

        var ordered = new List<IReadOnlyList<PaperPoint>>(contours.Count);
        foreach (var region in regions)
            foreach (var index in OrderTopDown(region, bounds, cancellationToken))
                ordered.Add(Orient(contours[index]));
        return ordered;
    }

    /// <summary>明显交叠（交叠长度 ≥ 阈值）或嵌套（含零宽单元）的两单元归入同一区域。</summary>
    private static bool SharesRegion(UnitBounds left, UnitBounds right)
    {
        if (Math.Min(left.MaxU, right.MaxU) - Math.Max(left.MinU, right.MinU) >= OverlapThresholdMm) return true;
        return (left.MinU >= right.MinU - PointToleranceMm && left.MaxU <= right.MaxU + PointToleranceMm) ||
               (right.MinU >= left.MinU - PointToleranceMm && right.MaxU <= left.MaxU + PointToleranceMm);
    }

    private static int Find(int[] parent, int index)
    {
        while (parent[index] != index) index = parent[index] = parent[parent[index]];
        return index;
    }

    /// <summary>区域内从上到下：按顶部 V 降序；顶部差在阈值内的相邻单元并为一组，组内按左端 U 升序。
    /// 分组在排序之后进行，避免并列容差破坏比较器的传递性，结果保持确定。</summary>
    private static List<int> OrderTopDown(List<int> region, UnitBounds[] bounds, CancellationToken cancellationToken)
    {
        var units = region.OrderByDescending(index => bounds[index].MaxV)
            .ThenBy(index => bounds[index].MinU).ThenBy(index => index).ToList();
        var result = new List<int>(units.Count);
        for (var start = 0; start < units.Count;)
        {
            var end = start + 1;
            while (end < units.Count && bounds[units[start]].MaxV - bounds[units[end]].MaxV <= TopTieThresholdMm) end++;
            cancellationToken.ThrowIfCancellationRequested();
            var group = units[start..end];
            group.Sort((a, b) =>
            {
                var du = bounds[a].MinU - bounds[b].MinU;
                return Math.Abs(du) <= PointToleranceMm ? a - b : du > 0 ? 1 : -1;
            });
            result.AddRange(group);
            start = end;
        }
        return result;
    }

    private static IReadOnlyList<PaperPoint> Orient(IReadOnlyList<PaperPoint> contour)
    {
        if (contour.Count < 2) return contour;
        return IsClosed(contour) ? OrientClosed(contour) : OrientOpen(contour);
    }

    private static bool IsClosed(IReadOnlyList<PaperPoint> contour)
    {
        var first = contour[0];
        var last = contour[contour.Count - 1];
        return Math.Abs(first.U.Value - last.U.Value) <= PointToleranceMm &&
               Math.Abs(first.V.Value - last.V.Value) <= PointToleranceMm;
    }

    private static IReadOnlyList<PaperPoint> OrientOpen(IReadOnlyList<PaperPoint> contour)
    {
        var first = contour[0];
        var last = contour[contour.Count - 1];
        var du = last.U.Value - first.U.Value;
        // 左端起笔；U 并列（如竖直线段）取 V 更高的一端，与区域内从上到下一致。
        var startFromLast = Math.Abs(du) > PointToleranceMm ? du < 0 : last.V.Value - first.V.Value > PointToleranceMm;
        return startFromLast ? Reverse(contour) : contour;
    }

    private static IReadOnlyList<PaperPoint> OrientClosed(IReadOnlyList<PaperPoint> contour)
    {
        // 排除重复的收尾点后在其余点中选最左起点；U 并列取 V 更高者（如矩形取左上角）。
        var bodyCount = contour.Count - 1;
        var start = 0;
        for (var index = 1; index < bodyCount; index++)
            if (LefterThan(contour[index], contour[start])) start = index;
        // 旋转起点（保持走线方向）后要求首段向上，首段水平时向右；不满足则整体反转。
        var rotated = contour.Skip(start).Concat(contour.Take(start + 1).Skip(1)).ToArray();
        if (start != 0)
        {
            // 原收尾点随旋转进入走线中部：它原本是笔划终点（导入的收尾点不带曲线采样标记），
            // 现在却成了内部接合点。带曲线来源时必须按曲线采样点标记，否则曲线保真会把同一条
            // 曲线的内部点当成真实接缝而零速停车；真实的直线拐点保持原样。旋转不改变段序列，
            // 因此各点的「离开/到达」来源与参数仍然描述原来那两段，不需要迁移。
            var moved = rotated.Length - 1 - start;
            if (rotated[moved].IncomingCurveRadiusMm is not null || rotated[moved].IncomingSourceCurve is not null)
                rotated[moved] = rotated[moved] with { IsCurveSample = true };
        }
        var du = rotated[1].U.Value - rotated[0].U.Value;
        var dv = rotated[1].V.Value - rotated[0].V.Value;
        if (dv < -PointToleranceMm || (Math.Abs(dv) <= PointToleranceMm && du < -PointToleranceMm))
            rotated = Reverse(rotated).ToArray();
        return rotated;
    }

    private static bool LefterThan(PaperPoint candidate, PaperPoint incumbent)
    {
        var du = candidate.U.Value - incumbent.U.Value;
        if (Math.Abs(du) > PointToleranceMm) return du < 0;
        return candidate.V.Value - incumbent.V.Value > PointToleranceMm;
    }

    /// <summary>
    /// 反转笔划。到达半径随段走：反向后到达第 j 点的段是原来的倒数第 j 段，其半径存在原来的到达点上，
    /// 必须随段迁移，否则曲线限速与尖角保真会取错端的半径。源曲线身份、参数与参数增大方向同样必须
    /// 随段迁移：反向后「离开第 j 点的段」就是原来的「到达第 j 点的段」，两者成对交换；只迁移半径
    /// 而让来源曲线留在原位置，会让曲线保真在错误的参数区间上求曲率上界与接缝切线。
    /// </summary>
    private static IReadOnlyList<PaperPoint> Reverse(IReadOnlyList<PaperPoint> contour)
    {
        var count = contour.Count;
        var reversed = new PaperPoint[count];
        for (var index = 0; index < count; index++)
        {
            var point = contour[count - 1 - index];
            reversed[index] = point with
            {
                // 反向后第 j 点到达的段是原来的第 count−1−j 段，其半径存在原来的到达点上（即原
                // count−1−j+1 = count−j 点）；新首点没有到达段，半径为 null。
                IncomingCurveRadiusMm = index == 0 ? null : contour[count - index].IncomingCurveRadiusMm,
                OutgoingSourceCurve = point.IncomingSourceCurve,
                IncomingSourceCurve = point.OutgoingSourceCurve,
                OutgoingSourceParameter = point.IncomingSourceParameter,
                IncomingSourceParameter = point.OutgoingSourceParameter,
                OutgoingParameterIncreases = point.IncomingParameterIncreases,
                IncomingParameterIncreases = point.OutgoingParameterIncreases
            };
        }
        return reversed;
    }
}
