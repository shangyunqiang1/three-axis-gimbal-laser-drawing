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

public interface IArtworkRetessellator
{
    ArtworkDocument Retessellate(ArtworkDocument artwork, ImportOptions options, CancellationToken cancellationToken = default);
}
