using LaserDrawing.Domain;

namespace LaserDrawing.Import;

public sealed record ImportIssue(string Code, string Message);
public sealed record ArtworkDocument(string SourceName, IReadOnlyList<PaperPoint> Points, IReadOnlyList<ImportIssue> Issues);

public sealed class ArtworkImportService
{
    public ArtworkDocument CreatePlaceholder(string filename)
    {
        var extension = Path.GetExtension(filename).ToLowerInvariant();
        if (extension is not ".dxf" and not ".dwg") return new(filename, [], [new("ART-UNSUPPORTED", "仅支持 DXF/DWG 导入入口。")] );
        return new(filename, [], [new("ART-PARSER-PENDING", "DXF/DWG 解析器需在授权、x64 兼容性和丢失实体报告验收后接入。")]);
    }
}
