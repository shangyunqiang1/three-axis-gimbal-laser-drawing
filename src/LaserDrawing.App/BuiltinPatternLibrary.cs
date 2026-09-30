using LaserDrawing.Application;
using LaserDrawing.Domain;

namespace LaserDrawing.App;

/// <summary>
/// 内置图案库。五角星／爱心／雪花是程序内生成的演示图样（纯几何，不依赖任何适配器）；Logo 是甲方标识，
/// 由注入的 <see cref="IBuiltinArtworkSource"/> 提供——生产环境是 DXF 导入服务，它自带图纸原文并走与
/// 「导入 CAD 图」相同的解析链路。表现层因此只认契约，不引用解析实现，也就不会为了读一份内置图纸而
/// 在界面层做文件与解析。
/// <para>
/// 固定 X 图案（<see cref="PatternCard.AllowsXAxisMotion"/> 为 false，当前是 Logo）的约束随图案声明：
/// 绘图时 X 轴不动作，X 固定在纸面中心 Xc，规划与界面读取同一处，不做两套判定。
/// </para>
/// </summary>
internal static class BuiltinPatternLibrary
{
    /// <summary>内置图案卡的推荐配方统一为「演示」（产品决定 A-13）。</summary>
    private const string DemoRecipe = "演示";

    /// <summary>
    /// 组装内置图案卡。<paramref name="cadArtwork"/> 为空（替换导入器的测试替身，或未实现该契约的适配器）
    /// 时不补一张空白 Logo，只少这一张 CAD 来源的卡；生产环境注入的导入服务始终提供它。
    /// </summary>
    public static IReadOnlyList<PatternCard> Load(IBuiltinArtworkSource? cadArtwork)
    {
        var patterns = new List<PatternCard>
        {
            new("star", "五角星", DemoRecipe, [Star()]),
            new("heart", "爱心", DemoRecipe, [Heart()]),
            new("snowflake", "雪花", DemoRecipe, [Snowflake()])
        };
        if (cadArtwork is not null)
            patterns.AddRange(cadArtwork.LoadBuiltinArtwork()
                .Where(artwork => artwork.Contours.Count > 0)
                .Select(artwork => new PatternCard(artwork.Id, artwork.Name, DemoRecipe, artwork.Contours)
                {
                    AllowsXAxisMotion = artwork.AllowsXAxisMotion
                }));
        return patterns;
    }

    private static IReadOnlyList<PaperPoint> Star()
    {
        var vertices = Enumerable.Range(0, 10).Select(index =>
        {
            var angle = Math.PI / 2 + index * Math.PI / 5;
            var radius = index % 2 == 0 ? 120 : 48;
            return new PaperPoint(new(radius * Math.Cos(angle)), new(radius * Math.Sin(angle)));
        }).ToArray();
        return [.. vertices, vertices[0]];
    }

    private static IReadOnlyList<PaperPoint> Heart() => Enumerable.Range(0, 80).Select(index =>
    {
        var t = index * 2 * Math.PI / 79;
        return new PaperPoint(new(9 * Math.Pow(Math.Sin(t), 3)), new(7 * Math.Cos(t) - 3 * Math.Cos(2 * t) - 1.5 * Math.Cos(3 * t) - .7 * Math.Cos(4 * t)));
    }).ToArray();

    private static IReadOnlyList<PaperPoint> Snowflake()
    {
        const double armRadius = 150;
        const double branchRadius = 86;
        const double branchLength = 45;
        var points = new List<PaperPoint> { new(new(0), new(0)) };

        for (var arm = 0; arm < 6; arm++)
        {
            var angle = Math.PI / 2 + arm * Math.PI / 3;
            var tip = PolarPoint(angle, armRadius);
            var branchBase = PolarPoint(angle, branchRadius);
            points.Add(tip);
            points.Add(branchBase);
            points.Add(Offset(branchBase, angle + Math.PI / 3, branchLength));
            points.Add(branchBase);
            points.Add(Offset(branchBase, angle - Math.PI / 3, branchLength));
            points.Add(branchBase);
            points.Add(new(new(0), new(0)));
        }

        return points;
    }

    private static PaperPoint PolarPoint(double angle, double radius) => new(new(radius * Math.Cos(angle)), new(radius * Math.Sin(angle)));

    private static PaperPoint Offset(PaperPoint point, double angle, double distance) =>
        new(new(point.U.Value + distance * Math.Cos(angle)), new(point.V.Value + distance * Math.Sin(angle)));
}
