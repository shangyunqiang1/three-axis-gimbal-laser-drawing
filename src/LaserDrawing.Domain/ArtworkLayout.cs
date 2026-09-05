namespace LaserDrawing.Domain;

/// <summary>Uniformly fits CAD bounds into the paper region without changing contour order.</summary>
public static class ArtworkLayout
{
    public static IReadOnlyList<IReadOnlyList<PaperPoint>> FitContours(
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours, PaperSetup setup)
    {
        var errors = setup.Validate();
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(" ", errors));
        if (contours.Count == 0 || contours.Any(contour => contour.Count < 2))
            throw new InvalidOperationException("每个轨迹轮廓至少需要两个点。");
        var points = contours.SelectMany(contour => contour).ToArray();
        if (points.Any(point => !double.IsFinite(point.U.Value) || !double.IsFinite(point.V.Value)))
            throw new InvalidOperationException("图案坐标必须为有限数值。");
        var minU = points.Min(point => point.U.Value);
        var maxU = points.Max(point => point.U.Value);
        var minV = points.Min(point => point.V.Value);
        var maxV = points.Max(point => point.V.Value);
        var width = maxU - minU;
        var height = maxV - minV;
        if (!double.IsFinite(width) || !double.IsFinite(height) || (width == 0 && height == 0))
            throw new InvalidOperationException("图案包围盒无效或没有可绘制长度。");
        var scale = Math.Min(width == 0 ? double.PositiveInfinity : setup.Width.Value / width,
                             height == 0 ? double.PositiveInfinity : setup.Height.Value / height);
        if (!double.IsFinite(scale) || scale <= 0) throw new InvalidOperationException("图案缩放比例无效。");
        var centerU = minU + width / 2;
        var centerV = minV + height / 2;
        return contours.Select(contour => (IReadOnlyList<PaperPoint>)contour.Select(point => new PaperPoint(
            new((point.U.Value - centerU) * scale + setup.CenterX.Value),
            new((point.V.Value - centerV) * scale + setup.VerticalOffsetZ.Value))).ToArray()).ToArray();
    }
}
