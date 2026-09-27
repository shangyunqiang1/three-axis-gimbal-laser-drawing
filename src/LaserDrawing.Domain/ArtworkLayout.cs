namespace LaserDrawing.Domain;

public sealed record ArtworkLayoutResult(IReadOnlyList<IReadOnlyList<PaperPoint>> Contours, double Scale);

/// <summary>Uniformly fits CAD bounds into the paper region without changing contour order.</summary>
public static class ArtworkLayout
{
    public static IReadOnlyList<IReadOnlyList<PaperPoint>> FitContours(
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours, PaperSetup setup)
        => Fit(contours, setup).Contours;

    public static ArtworkLayoutResult Fit(
        IReadOnlyList<IReadOnlyList<PaperPoint>> contours, PaperSetup setup, double insetMm = 0)
    {
        var errors = setup.Validate();
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(" ", errors));
        if (!double.IsFinite(insetMm) || insetMm < 0 || setup.Width.Value <= 2 * insetMm || setup.Height.Value <= 2 * insetMm)
            throw new InvalidOperationException("打印区域过小，无法为曲线误差保留边界余量。");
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
        var scale = Math.Min(width == 0 ? double.PositiveInfinity : (setup.Width.Value - 2 * insetMm) / width,
                             height == 0 ? double.PositiveInfinity : (setup.Height.Value - 2 * insetMm) / height);
        if (!double.IsFinite(scale) || scale <= 0) throw new InvalidOperationException("图案缩放比例无效。");
        var centerU = minU + width / 2;
        var centerV = minV + height / 2;
        var offsetU = setup.CenterX.Value - centerU * scale;
        var offsetV = setup.VerticalOffsetZ.Value - centerV * scale;
        var laidOut = contours.Select(contour => (IReadOnlyList<PaperPoint>)contour.Select(point => new PaperPoint(
            new(point.U.Value * scale + offsetU),
            new(point.V.Value * scale + offsetV))
        {
            IsCurveSample = point.IsCurveSample,
            IncomingCurveRadiusMm = point.IncomingCurveRadiusMm * scale,
            // 源曲线几何随布局一起做等比缩放与平移，否则关光引入会沿错误的圆心/半轴/控制点延长。
            OutgoingSourceCurve = point.OutgoingSourceCurve?.Scale(scale, offsetU, offsetV),
            IncomingSourceCurve = point.IncomingSourceCurve?.Scale(scale, offsetU, offsetV)
        }).ToArray()).ToArray();
        return new(laidOut, scale);
    }
}
