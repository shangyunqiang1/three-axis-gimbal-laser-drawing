using System.Text.Json;
using LaserDrawing.Application;

namespace LaserDrawing.App;

/// <summary>One cached contour stored as flat U,V pairs.</summary>
public sealed record SavedContour(double[] Coordinates);

/// <summary>
/// An imported CAD pattern kept for reuse. The DXF text is authoritative: planning re-tessellates from
/// this snapshot instead of re-reading the original file, so a saved pattern behaves exactly like a
/// fresh import even after the source file is edited or deleted. Contours and import options are cached
/// so the card list and the preview are available without re-parsing the text.
/// </summary>
public sealed record SavedPattern(
    string Id,
    string SourceFileName,
    string DxfText,
    IReadOnlyList<SavedContour> Contours,
    IReadOnlyList<ImportIssue> Issues,
    double CurveChordToleranceMm,
    int MaxPointsPerCurve,
    DateTimeOffset SavedAt);

public sealed record CustomPatternLibrary(int SchemaVersion, IReadOnlyList<SavedPattern> Patterns)
{
    public const int CurrentSchemaVersion = 1;

    public static CustomPatternLibrary Empty { get; } = new(CurrentSchemaVersion, []);
}

/// <summary>
/// Load outcome. A damaged library is reported instead of throwing, because this file holds user
/// content and must not prevent the application from starting.
/// </summary>
public sealed record CustomPatternLibraryLoad(CustomPatternLibrary Library, string? Error);

public interface ICustomPatternStore
{
    string Path { get; }
    CustomPatternLibraryLoad Load();
    void Save(CustomPatternLibrary library);
}

/// <summary>Versioned JSON library of imported CAD patterns, written atomically through the file-store port.</summary>
public sealed class CustomPatternStore(string path, ITextFileStore textFileStore) : ICustomPatternStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string Path { get; } = System.IO.Path.GetFullPath(path);

    public CustomPatternLibraryLoad Load()
    {
        if (!textFileStore.Exists(Path))
        {
            Save(CustomPatternLibrary.Empty);
            return new(CustomPatternLibrary.Empty, null);
        }

        try
        {
            var library = JsonSerializer.Deserialize<CustomPatternLibrary>(textFileStore.ReadAllText(Path), JsonOptions)
                ?? throw new InvalidOperationException("图案库文件为空或无效。");
            return new(Validate(library), null);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return new(CustomPatternLibrary.Empty, $"图案库读取失败：{error.Message}");
        }
    }

    public void Save(CustomPatternLibrary library) =>
        textFileStore.WriteAllTextAtomically(Path, JsonSerializer.Serialize(Validate(library), JsonOptions));

    private static CustomPatternLibrary Validate(CustomPatternLibrary library)
    {
        if (library.SchemaVersion != CustomPatternLibrary.CurrentSchemaVersion)
            throw new InvalidOperationException("不支持的图案库版本。");
        var patterns = library.Patterns ?? [];
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pattern in patterns)
        {
            if (string.IsNullOrWhiteSpace(pattern.Id) || !ids.Add(pattern.Id))
                throw new InvalidOperationException("图案库包含空或重复的图案标识。");
            if (string.IsNullOrWhiteSpace(pattern.SourceFileName))
                throw new InvalidOperationException("图案库包含缺少文件名的图案。");
            if (string.IsNullOrWhiteSpace(pattern.DxfText))
                throw new InvalidOperationException("图案库包含缺少 DXF 原文的图案。");
            if (!double.IsFinite(pattern.CurveChordToleranceMm) || pattern.CurveChordToleranceMm <= 0 || pattern.MaxPointsPerCurve < 2)
                throw new InvalidOperationException("图案库包含无效的曲线离散参数。");
            var points = 0;
            foreach (var contour in pattern.Contours ?? [])
            {
                var coordinates = contour.Coordinates ?? [];
                if (coordinates.Length < 4 || coordinates.Length % 2 != 0 || coordinates.Any(value => !double.IsFinite(value)))
                    throw new InvalidOperationException("图案库包含无效的轮廓点坐标。");
                points += coordinates.Length / 2;
            }
            if (points < 2) throw new InvalidOperationException("图案库包含没有可规划轨迹点的图案。");
        }
        return library with { Patterns = patterns.ToArray() };
    }
}
