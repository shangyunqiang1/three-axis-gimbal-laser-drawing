using System.Text;
using LaserDrawing.Application;

namespace LaserDrawing.Import;

/// <summary>
/// 随程序集发布的内置 CAD 图案。当前只有甲方的 Logo：DXF 原文以嵌入资源随本程序集发布，运行时不再依赖
/// 磁盘上的样例目录，也不读操作员的任何文件。
/// <para>
/// 解析走与「导入 CAD 图」完全相同的链路（<see cref="ArtworkImportService.Parse"/>）：单位按毫米解释、
/// 实体白名单、平面判定与弦高容差都只有一份实现，因此内置 Logo 的几何与操作员导入同一份文件得到的几何
/// 逐点一致——包括 bulge 圆弧采样点上的源曲线信息，关光引入与曲线保真据此工作。
/// </para>
/// </summary>
public static class BuiltinArtworkLibrary
{
    /// <summary>嵌入资源名与 <c>LaserDrawing.Import.csproj</c> 的 LogicalName 必须一致。</summary>
    public const string LogoResourceName = "LaserDrawing.Import.Assets.logo.dxf";

    /// <summary>内置 Logo 的图案 Id：播放清单、内置图案列表与断言都按它引用这一张。</summary>
    public const string LogoId = "logo";

    /// <summary>一次运行内只解析一遍：图案库在每张卡上都要读，重复解析 2.4 万行 DXF 没有意义。</summary>
    private static readonly Lazy<IReadOnlyList<BuiltinArtwork>> Cached =
        new(LoadAll, LazyThreadSafetyMode.ExecutionAndPublication);

    public static IReadOnlyList<BuiltinArtwork> Load() => Cached.Value;

    private static IReadOnlyList<BuiltinArtwork> LoadAll() => [LoadLogo()];

    private static BuiltinArtwork LoadLogo()
    {
        using var stream = typeof(BuiltinArtworkLibrary).Assembly.GetManifestResourceStream(LogoResourceName)
            ?? throw new InvalidOperationException(
                $"内置 Logo 图案缺少嵌入资源 {LogoResourceName}：请检查 LaserDrawing.Import.csproj 中的 EmbeddedResource 配置。");
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var document = new ArtworkImportService().Parse(new DxfSourceSnapshot("logo.dxf", reader.ReadToEnd()));
        var contours = document.Contours.Where(contour => contour.Count >= 2).ToArray();
        // 缺资源或解析不出几何都直接抛出：这是构建/打包缺陷，静默少一张卡会让现场只看到「Logo 不见了」。
        if (contours.Length == 0)
            throw new InvalidOperationException(
                $"内置 Logo 图案无法从 {LogoResourceName} 解析出可绘制的轮廓：{string.Join(" ", document.Issues.Select(issue => issue.Message))}");
        // 固定 X 是这张图本身的性质（甲方标识按纸面中心一次性绘制），不是当前界面的临时开关。
        return new BuiltinArtwork(LogoId, "Logo", contours, AllowsXAxisMotion: false);
    }
}
