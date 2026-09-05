using System.Globalization;
using LaserDrawing.Domain;

namespace LaserDrawing.Import;

public sealed record ImportIssue(string Code, string Message);
public sealed record ArtworkDocument(string SourceName, IReadOnlyList<IReadOnlyList<PaperPoint>> Contours, IReadOnlyList<ImportIssue> Issues)
{
    public IReadOnlyList<PaperPoint> Points => Contours.SelectMany(contour => contour).ToArray();
    public bool IsUsable => Points.Count >= 2 && Issues.All(issue => issue.Code is not "ART-UNSUPPORTED" and not "ART-PARSE");
}

/// <summary>Imports the open ASCII DXF entity subset required for the first production drawing workflow.</summary>
public sealed class ArtworkImportService
{
    public async Task<ArtworkDocument> ImportAsync(string path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new(Path.GetFileName(path), [], [new("ART-NOT-FOUND", "未找到所选 CAD 文件。")]);

        var extension = Path.GetExtension(path).ToLowerInvariant();
        return extension switch
        {
            ".dxf" => await ImportDxfAsync(path, cancellationToken),
            ".dwg" => new(Path.GetFileName(path), [], [new("ART-DWG-REQUIRES-ADAPTER", "DWG 为专有二进制格式；请安装经批准、x64 兼容的 DWG 解析适配器后再导入。")]),
            _ => new(Path.GetFileName(path), [], [new("ART-UNSUPPORTED", "仅支持 DXF 或已配置的 DWG 解析适配器。")])
        };
    }

    private static async Task<ArtworkDocument> ImportDxfAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var rawLines = await File.ReadAllLinesAsync(path, cancellationToken);
            if (rawLines.Length % 2 != 0)
                return new(Path.GetFileName(path), [], [new("ART-PARSE", "DXF 组码数量不完整。")]);

            var pairs = new List<DxfPair>(rawLines.Length / 2);
            for (var index = 0; index < rawLines.Length; index += 2)
            {
                if (!int.TryParse(rawLines[index].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
                    return new(Path.GetFileName(path), [], [new("ART-PARSE", $"DXF 组码无效：第 {index + 1} 行。")]);
                pairs.Add(new(code, rawLines[index + 1].Trim()));
            }

            var entities = ExtractEntities(pairs);
            var contours = new List<IReadOnlyList<PaperPoint>>();
            var issues = new List<ImportIssue>();
            AppendEntities(entities, contours, issues);

            if (contours.Sum(contour => contour.Count) < 2)
                issues.Add(new("ART-EMPTY", "未在 DXF 的 ENTITIES 段找到可绘制的 LINE、LWPOLYLINE、POLYLINE、CIRCLE、ARC、ELLIPSE 或 SPLINE 实体。"));
            return new(Path.GetFileName(path), contours, issues);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return new(Path.GetFileName(path), [], [new("ART-PARSE", $"DXF 解析失败：{ex.Message}")]);
        }
    }

    private static IReadOnlyList<DxfEntity> ExtractEntities(IReadOnlyList<DxfPair> pairs)
    {
        var entities = new List<DxfEntity>();
        var inEntities = false;
        var expectingSectionName = false;
        DxfEntity? current = null;

        foreach (var pair in pairs)
        {
            if (pair.Code == 0 && pair.Value.Equals("SECTION", StringComparison.OrdinalIgnoreCase))
            {
                current = null;
                inEntities = false;
                expectingSectionName = true;
                continue;
            }
            if (expectingSectionName)
            {
                expectingSectionName = false;
                inEntities = pair.Code == 2 && pair.Value.Equals("ENTITIES", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (pair.Code == 0 && pair.Value.Equals("ENDSEC", StringComparison.OrdinalIgnoreCase))
            {
                if (inEntities && current is not null) entities.Add(current);
                current = null;
                inEntities = false;
                continue;
            }
            if (!inEntities) continue;
            if (pair.Code == 0)
            {
                if (current is not null) entities.Add(current);
                current = new DxfEntity(pair.Value.ToUpperInvariant());
                continue;
            }
            current?.Pairs.Add(pair);
        }
        if (inEntities && current is not null) entities.Add(current);
        return entities;
    }

    private static void AppendEntity(DxfEntity entity, ICollection<PaperPoint> points, ICollection<ImportIssue> issues)
    {
        switch (entity.Type)
        {
            case "LINE":
                AppendLine(entity, points, issues);
                break;
            case "LWPOLYLINE":
                AppendPolyline(entity.Pairs, points, issues);
                break;
            case "CIRCLE":
                AppendArc(entity, points, issues, true);
                break;
            case "ARC":
                AppendArc(entity, points, issues, false);
                break;
            case "SPLINE":
                AppendSpline(entity, points, issues);
                break;
            case "ELLIPSE":
                AppendEllipse(entity, points, issues);
                break;
            default:
                if (entity.Type is not "EOF")
                    issues.Add(new("ART-ENTITY-SKIPPED", $"已跳过不支持的 DXF 实体：{entity.Type}。"));
                break;
        }
    }

    private static void AppendEntities(IReadOnlyList<DxfEntity> entities, ICollection<IReadOnlyList<PaperPoint>> contours, ICollection<ImportIssue> issues)
    {
        DxfEntity? legacyPolyline = null;
        var legacyVertices = new List<PaperPoint>();
        var legacyHasUnsupportedBulge = false;

        foreach (var entity in entities)
        {
            if (entity.Type == "POLYLINE")
            {
                CompleteLegacyPolyline(legacyPolyline, legacyVertices, legacyHasUnsupportedBulge, contours, issues);
                legacyPolyline = entity;
                legacyVertices = [];
                legacyHasUnsupportedBulge = false;
                continue;
            }
            if (entity.Type == "VERTEX" && legacyPolyline is not null)
            {
                if (TryVertex(entity.Pairs, out var vertex)) legacyVertices.Add(vertex);
                else issues.Add(new("ART-POLYLINE", "POLYLINE 顶点缺少有效的 X/Y 坐标。"));
                legacyHasUnsupportedBulge |= HasUnsupportedBulge(entity.Pairs);
                continue;
            }
            if (entity.Type == "SEQEND" && legacyPolyline is not null)
            {
                CompleteLegacyPolyline(legacyPolyline, legacyVertices, legacyHasUnsupportedBulge, contours, issues);
                legacyPolyline = null;
                legacyVertices = [];
                legacyHasUnsupportedBulge = false;
                continue;
            }

            CompleteLegacyPolyline(legacyPolyline, legacyVertices, legacyHasUnsupportedBulge, contours, issues);
            legacyPolyline = null;
            legacyVertices = [];
            legacyHasUnsupportedBulge = false;
            if (entity.Type is not "VERTEX" and not "SEQEND")
            {
                var contour = new List<PaperPoint>();
                AppendEntity(entity, contour, issues);
                if (contour.Count >= 2) contours.Add(contour);
            }
        }
        CompleteLegacyPolyline(legacyPolyline, legacyVertices, legacyHasUnsupportedBulge, contours, issues);
    }

    private static void CompleteLegacyPolyline(DxfEntity? polyline, IReadOnlyList<PaperPoint> vertices, bool hasUnsupportedBulge, ICollection<IReadOnlyList<PaperPoint>> contours, ICollection<ImportIssue> issues)
    {
        if (polyline is null) return;
        if (hasUnsupportedBulge)
        {
            issues.Add(new("ART-POLYLINE-BULGE", "POLYLINE 包含 bulge 弧段，当前导入器无法安全转换；请在 CAD 中离散为线段后再导入。"));
            return;
        }
        if (vertices.Count < 2)
        {
            issues.Add(new("ART-POLYLINE", "POLYLINE 至少需要两个有效顶点。"));
            return;
        }
        var contour = vertices.ToList();
        if (IsClosed(polyline.Pairs)) contour.Add(vertices[0]);
        contours.Add(contour);
    }

    private static void AppendLine(DxfEntity entity, ICollection<PaperPoint> points, ICollection<ImportIssue> issues)
    {
        if (!TryValue(entity.Pairs, 10, out var x1) || !TryValue(entity.Pairs, 20, out var y1) || !TryValue(entity.Pairs, 11, out var x2) || !TryValue(entity.Pairs, 21, out var y2))
        {
            issues.Add(new("ART-LINE", "LINE 实体缺少端点坐标。"));
            return;
        }
        points.Add(Point(x1, y1));
        points.Add(Point(x2, y2));
    }

    private static void AppendPolyline(IReadOnlyList<DxfPair> pairs, ICollection<PaperPoint> points, ICollection<ImportIssue> issues)
    {
        if (HasUnsupportedBulge(pairs))
        {
            issues.Add(new("ART-POLYLINE-BULGE", "LWPOLYLINE 包含 bulge 弧段，当前导入器无法安全转换；请在 CAD 中离散为线段后再导入。"));
            return;
        }
        if (!TryValues(pairs, 10, out var xs) || !TryValues(pairs, 20, out var ys) || xs.Length < 2 || xs.Length != ys.Length)
        {
            issues.Add(new("ART-POLYLINE", "LWPOLYLINE 顶点坐标不完整。"));
            return;
        }
        for (var index = 0; index < xs.Length; index++) points.Add(Point(xs[index], ys[index]));
        if (IsClosed(pairs)) points.Add(Point(xs[0], ys[0]));
    }

    private static void AppendArc(DxfEntity entity, ICollection<PaperPoint> points, ICollection<ImportIssue> issues, bool fullCircle)
    {
        if (!TryValue(entity.Pairs, 10, out var cx) || !TryValue(entity.Pairs, 20, out var cy) || !TryValue(entity.Pairs, 40, out var radius) || radius <= 0)
        {
            issues.Add(new(fullCircle ? "ART-CIRCLE" : "ART-ARC", "圆弧实体缺少有效的圆心或半径。"));
            return;
        }

        var start = fullCircle ? 0 : TryValue(entity.Pairs, 50, out var startAngle) ? startAngle : double.NaN;
        var end = fullCircle ? 360 : TryValue(entity.Pairs, 51, out var endAngle) ? endAngle : double.NaN;
        if (double.IsNaN(start) || double.IsNaN(end))
        {
            issues.Add(new("ART-ARC", "ARC 实体缺少起止角度。"));
            return;
        }
        if (end <= start) end += 360;
        var count = Math.Clamp((int)Math.Ceiling((end - start) / 5), 8, 144);
        for (var index = 0; index <= count; index++)
        {
            var radians = (start + (end - start) * index / count) * Math.PI / 180;
            points.Add(Point(cx + radius * Math.Cos(radians), cy + radius * Math.Sin(radians)));
        }
    }

    private static void AppendEllipse(DxfEntity entity, ICollection<PaperPoint> points, ICollection<ImportIssue> issues)
    {
        if (!TryValue(entity.Pairs, 10, out var centerX) || !TryValue(entity.Pairs, 20, out var centerY) ||
            !TryValue(entity.Pairs, 11, out var majorX) || !TryValue(entity.Pairs, 21, out var majorY) ||
            !TryValue(entity.Pairs, 40, out var ratio) || ratio is <= 0 or > 1)
        {
            issues.Add(new("ART-ELLIPSE", "ELLIPSE 实体缺少有效的圆心、长轴向量或短长轴比。"));
            return;
        }
        var start = TryValue(entity.Pairs, 41, out var startParameter) ? startParameter : 0;
        var end = TryValue(entity.Pairs, 42, out var endParameter) ? endParameter : Math.PI * 2;
        if (!double.IsFinite(start) || !double.IsFinite(end) || Math.Abs(majorX) + Math.Abs(majorY) < double.Epsilon)
        {
            issues.Add(new("ART-ELLIPSE", "ELLIPSE 实体的参数范围或长轴向量无效。"));
            return;
        }
        if (end <= start) end += Math.PI * 2;
        var count = Math.Clamp((int)Math.Ceiling((end - start) / (Math.PI / 36)), 12, 720);
        for (var index = 0; index <= count; index++)
        {
            var parameter = start + (end - start) * index / count;
            points.Add(Point(
                centerX + majorX * Math.Cos(parameter) - majorY * ratio * Math.Sin(parameter),
                centerY + majorY * Math.Cos(parameter) + majorX * ratio * Math.Sin(parameter)));
        }
    }

    private static void AppendSpline(DxfEntity entity, ICollection<PaperPoint> points, ICollection<ImportIssue> issues)
    {
        if (!TryValues(entity.Pairs, 10, out var xs) || !TryValues(entity.Pairs, 20, out var ys) || !TryValues(entity.Pairs, 40, out var knots))
        {
            issues.Add(new("ART-SPLINE", "SPLINE 实体包含无效或非有限的控制点或节点值。"));
            return;
        }
        var weights = entity.Pairs.Where(pair => pair.Code == 41).ToArray();
        var degreePair = entity.Pairs.FirstOrDefault(pair => pair.Code == 71);
        if (degreePair is null || !int.TryParse(degreePair.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var degree) ||
            degree is < 1 or > 8 || xs.Length != ys.Length || xs.Length < degree + 1 || knots.Length != xs.Length + degree + 1 ||
            !IsNonDecreasing(knots))
        {
            issues.Add(new("ART-SPLINE", "SPLINE 实体的阶数、控制点或节点矢量无效。"));
            return;
        }
        if (weights.Length > 0)
        {
            issues.Add(new("ART-SPLINE-RATIONAL", "暂不接受带权重的有理 SPLINE；请在 CAD 中转换为无权重样条或 LWPOLYLINE。"));
            return;
        }

        var first = knots[degree];
        var last = knots[knots.Length - degree - 1];
        if (!double.IsFinite(first) || !double.IsFinite(last) || last <= first)
        {
            issues.Add(new("ART-SPLINE", "SPLINE 节点范围无效。"));
            return;
        }
        var spans = Math.Max(1, knots.Skip(degree).Take(knots.Length - 2 * degree - 1).Zip(knots.Skip(degree + 1), (left, right) => right > left ? 1 : 0).Sum());
        var samples = Math.Clamp(spans * 12, 12, 720);
        var controls = xs.Zip(ys, (x, y) => Point(x, y)).ToArray();
        for (var index = 0; index <= samples; index++)
            points.Add(EvaluateBSpline(controls, knots, degree, first + (last - first) * index / samples));
    }

    private static PaperPoint EvaluateBSpline(IReadOnlyList<PaperPoint> controls, IReadOnlyList<double> knots, int degree, double parameter)
    {
        var n = controls.Count - 1;
        var span = parameter >= knots[n + 1] ? n : degree;
        if (parameter < knots[n + 1])
            while (span < n && parameter >= knots[span + 1]) span++;

        var working = new (double X, double Y)[degree + 1];
        for (var index = 0; index <= degree; index++)
        {
            var control = controls[span - degree + index];
            working[index] = (control.U.Value, control.V.Value);
        }
        for (var level = 1; level <= degree; level++)
        {
            for (var index = degree; index >= level; index--)
            {
                var denominator = knots[span + 1 + index - level] - knots[span - degree + index];
                var alpha = Math.Abs(denominator) < double.Epsilon ? 0 : (parameter - knots[span - degree + index]) / denominator;
                working[index] = (
                    (1 - alpha) * working[index - 1].X + alpha * working[index].X,
                    (1 - alpha) * working[index - 1].Y + alpha * working[index].Y);
            }
        }
        return Point(working[degree].X, working[degree].Y);
    }

    private static bool TryValue(IEnumerable<DxfPair> pairs, int code, out double value)
    {
        var pair = pairs.FirstOrDefault(item => item.Code == code);
        if (pair is null) { value = 0; return false; }
        return TryParseFinite(pair.Value, out value);
    }

    private static bool TryValues(IEnumerable<DxfPair> pairs, int code, out double[] values)
    {
        var parsed = new List<double>();
        foreach (var pair in pairs.Where(pair => pair.Code == code))
        {
            if (!TryParseFinite(pair.Value, out var value))
            {
                values = [];
                return false;
            }
            parsed.Add(value);
        }
        values = parsed.ToArray();
        return true;
    }

    private static bool HasUnsupportedBulge(IEnumerable<DxfPair> pairs)
    {
        foreach (var pair in pairs.Where(pair => pair.Code == 42))
        {
            if (!TryParseFinite(pair.Value, out var bulge))
            {
                return true;
            }
            if (bulge != 0) return true;
        }
        return false;
    }

    private static bool IsNonDecreasing(IReadOnlyList<double> values) =>
        values.Zip(values.Skip(1), (left, right) => right >= left).All(valid => valid);

    private static bool TryVertex(IReadOnlyList<DxfPair> pairs, out PaperPoint point)
    {
        if (TryValue(pairs, 10, out var x) && TryValue(pairs, 20, out var y))
        {
            point = Point(x, y);
            return true;
        }
        point = default!;
        return false;
    }

    private static bool IsClosed(IEnumerable<DxfPair> pairs)
    {
        var flags = pairs.FirstOrDefault(pair => pair.Code == 70);
        return flags is not null && int.TryParse(flags.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && (value & 1) != 0;
    }

    private static bool TryParseFinite(string value, out double result) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result) && double.IsFinite(result);
    private static PaperPoint Point(double x, double y) => new(new Millimeters(x), new Millimeters(y));

    private sealed record DxfPair(int Code, string Value);
    private sealed class DxfEntity(string type)
    {
        public string Type { get; } = type;
        public List<DxfPair> Pairs { get; } = [];
    }
}
