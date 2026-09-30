using System.Security.Cryptography;
using System.Text;
using LaserDrawing.Domain;

namespace LaserDrawing.Application;

public sealed record ImportIssue(string Code, string Message);

public sealed record ArtworkDocument(
    string SourceName,
    IReadOnlyList<IReadOnlyList<PaperPoint>> Contours,
    IReadOnlyList<ImportIssue> Issues)
{
    public DxfSourceSnapshot? Source { get; init; }
    public ImportOptions? TessellationOptions { get; init; }
    public IReadOnlyList<PaperPoint> Points => Contours.SelectMany(contour => contour).ToArray();
    public bool IsUsable => Points.Count >= 2 && Issues.All(issue => issue.Code is not "ART-UNSUPPORTED" and not "ART-PARSE");
}

/// <summary>Immutable imported text: re-tessellation never silently reloads a changed file.</summary>
public sealed class DxfSourceSnapshot(string name, string text)
{
    public string Name { get; } = name;
    public string Text { get; } = text;
    public string Sha256 { get; } = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

/// <summary>
/// Controls the proven chord-height bound used for all supported curved entities, including SPLINE.
/// DXF coordinate values are interpreted as millimetres; the file's declared drawing units are not converted automatically.
/// </summary>
public sealed record ImportOptions(double CurveChordToleranceMm = 0.05, int MaxPointsPerCurve = 10_000)
{
    public bool IsValid => double.IsFinite(CurveChordToleranceMm) && CurveChordToleranceMm > 0 && MaxPointsPerCurve >= 2;
}

public interface IArtworkImporter
{
    Task<ArtworkDocument> ImportAsync(string path, CancellationToken cancellationToken = default, ImportOptions? options = null);
}

/// <summary>
/// 随程序集发布、不来自操作员文件的内置 CAD 图案。实现方自带图纸原文并负责解析，调用方既不需要文件路径，
/// 也看不到解析细节——表现层因此只依赖本契约，不必依赖任何解析实现。
/// </summary>
/// <param name="AllowsXAxisMotion">
/// false 表示这张图必须固定 X 绘制：绘图时 X 轴不动作（X 固定在纸面中心 Xc），往返设置对它不生效。
/// 约束随图案本身声明，规划与界面读同一处。
/// </param>
public sealed record BuiltinArtwork(string Id, string Name, IReadOnlyList<IReadOnlyList<PaperPoint>> Contours,
    bool AllowsXAxisMotion = true);

/// <summary>能够提供内置 CAD 图案的导入实现；不支持内置图纸的实现不实现该接口即可。</summary>
public interface IBuiltinArtworkSource
{
    /// <summary>全部内置 CAD 图案；没有则为空集合，不会返回空图或占位几何。</summary>
    IReadOnlyList<BuiltinArtwork> LoadBuiltinArtwork();
}

public interface IArtworkRetessellator
{
    ArtworkDocument Retessellate(ArtworkDocument artwork, ImportOptions options, CancellationToken cancellationToken = default);
}
