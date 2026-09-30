using System.Security.Cryptography;
using System.Text.Json;
using LaserDrawing.Application;
using LaserDrawing.Domain;

namespace LaserDrawing.Import;

/// <summary>Budgets source approximation in paper units before planning axis interpolation.</summary>
public sealed class ArtworkPlanningService(IArtworkRetessellator? retessellator = null) : IArtworkPlanner
{
    private readonly IArtworkRetessellator _retessellator = retessellator ?? new ArtworkImportService();

    public PreparedArtworkPlan Prepare(ArtworkDocument artwork, PaperSetup setup, Recipe recipe,
        IKinematicsModel kinematics, XReciprocationSettings? xReciprocation = null,
        AxisDynamicLimits? dynamicLimits = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var errors = setup.Validate().Concat(recipe.Validate()).ToArray();
        if (errors.Length > 0) throw new InvalidOperationException(string.Join(" ", errors));
        if (!artwork.IsUsable) throw new InvalidOperationException("CAD 源不包含可规划的有效轮廓。");
        if (artwork.Source is not null && artwork.TessellationOptions is null)
            throw new InvalidOperationException("CAD 源缺少曲线离散参数。");
        var cadBudget = artwork.Source is null ? 0 : recipe.SegmentToleranceMm / 2;
        var current = artwork;
        // 图案库的旧轮廓缓存只保存坐标：开启尖角保真、曲线保真或「直线／曲线切换零速」，或需要用源几何
        // 生成关光引入时，都从权威源快照重新离散，恢复逐点曲线标记、源几何身份与参数区间。
        // 曲线保真与切换零速即使另外两个开关关闭、引入距离为 0，也必须恢复来源，否则无法识别接缝与类型切换。
        if ((recipe.PreserveCorners || recipe.PreserveCurves || recipe.StopAtLineCurveTransition ||
             recipe.RapidApproachDistanceMm > 0) && artwork.Source is not null)
        {
            current = _retessellator.Retessellate(artwork, artwork.TessellationOptions!, cancellationToken);
            ValidateRetessellationResult(artwork, current);
        }
        for (var attempt = 0; attempt < 8; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var layout = ArtworkLayout.Fit(current.Contours, setup, cadBudget);
            var cadError = current.Source is null ? 0 : layout.Scale * current.TessellationOptions!.CurveChordToleranceMm;
            if (double.IsFinite(cadError) && cadError <= cadBudget)
            {
                var projectionTolerance = recipe.SegmentToleranceMm - cadError;
                cancellationToken.ThrowIfCancellationRequested();
                // 布局之后、去重与规划之前按“从左往右分区”排序定向：去重保持轮廓间相对顺序，
                // 区域次序因此得以保持（doc/软件设计/从左往右分区绘制_规则与验收_2026-09-30.md）。
                var orderedContours = ContourRegionOrdering.Order(layout.Contours, cancellationToken);
                var plan = new TrajectoryPlanner(kinematics).PlanContours(orderedContours, setup,
                    recipe with { SegmentToleranceMm = projectionTolerance },
                    xReciprocation, dynamicLimits, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                var provenance = new ArtworkPlanProvenance(current.Source?.Sha256, layout.Scale,
                    cadError, projectionTolerance, recipe.SegmentToleranceMm);
                var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
                    { PlanHash = plan.Hash, Recipe = recipe, Provenance = provenance })));
                // 布局结果随排序一并返回：预览与执行点列因此展示同一份绘制顺序。
                return new(current, layout with { Contours = orderedContours }, plan with { Hash = hash, ArtworkProvenance = provenance });
            }
            var options = current.TessellationOptions! with { CurveChordToleranceMm = cadBudget / layout.Scale / 2 };
            var refined = _retessellator.Retessellate(current, options, cancellationToken);
            ValidateRetessellationResult(current, refined);
            current = refined;
        }
        throw new InvalidOperationException("CAD 缩放与离散未能收敛到纸面容差，请检查图案尺寸或调整容差。");
    }

    private static void ValidateRetessellationResult(ArtworkDocument original, ArtworkDocument refined)
    {
        if (!refined.IsUsable || refined.Issues.Except(original.Issues).Any() || refined.Contours.Count != original.Contours.Count)
            throw new InvalidOperationException("缩放后无法在曲线点数限制内满足容差：" +
                string.Join(" ", refined.Issues.Select(issue => issue.Message)));
        if (refined.Source is null)
            throw new InvalidOperationException("重离散结果缺少 CAD 源快照。");
        if (!string.Equals(refined.Source.Sha256, original.Source!.Sha256, StringComparison.Ordinal))
            throw new InvalidOperationException("重离散结果的 CAD 源快照与原图不一致。");
        if (refined.TessellationOptions is null)
            throw new InvalidOperationException("重离散结果缺少曲线离散参数。");
        if (!refined.TessellationOptions.IsValid)
            throw new InvalidOperationException("重离散结果的曲线离散参数无效。");
    }
}
