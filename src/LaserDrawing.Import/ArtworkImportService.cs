using System.Globalization;
using LaserDrawing.Application;
using LaserDrawing.Domain;

namespace LaserDrawing.Import;

/// <summary>Imports the open ASCII DXF entity subset required for the first production drawing workflow.</summary>
public sealed class ArtworkImportService : IArtworkImporter, IArtworkRetessellator, IBuiltinArtworkSource
{
    /// <summary>内置图案随本程序集发布，因此「谁来解析内置图纸」与「谁来解析操作员文件」是同一个实现。</summary>
    public IReadOnlyList<BuiltinArtwork> LoadBuiltinArtwork() => BuiltinArtworkLibrary.Load();

    public async Task<ArtworkDocument> ImportAsync(string path, CancellationToken cancellationToken = default, ImportOptions? options = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new ImportOptions();
        if (!options.IsValid)
            return new(Path.GetFileName(path), [], [new("ART-OPTIONS", "曲线弦高容差必须为正的有限毫米值，且每条曲线至少允许两个点。")]);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return new(Path.GetFileName(path), [], [new("ART-NOT-FOUND", "未找到所选 CAD 文件。")]);

        var extension = Path.GetExtension(path).ToLowerInvariant();
        return extension switch
        {
            ".dxf" => await ImportDxfAsync(path, cancellationToken, options),
            ".dwg" => await ImportDwgAsync(path, cancellationToken, options),
            _ => new(Path.GetFileName(path), [], [new("ART-UNSUPPORTED", "仅支持 DXF 或 DWG 图纸。")])
        };
    }

    private static async Task<ArtworkDocument> ImportDxfAsync(string path, CancellationToken cancellationToken, ImportOptions options)
    {
        try
        {
            var text = await File.ReadAllTextAsync(path, cancellationToken);
            return ParseSnapshot(new DxfSourceSnapshot(Path.GetFileName(path), text), options, cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return new(Path.GetFileName(path), [], [new("ART-PARSE", $"DXF 解析失败：{ex.Message}")]);
        }
    }

    /// <summary>
    /// DWG reaches the same parser through a DXF translation. The snapshot keeps the original file name but holds
    /// the converted text, which is what retessellation and the pattern library replay.
    /// </summary>
    private static async Task<ArtworkDocument> ImportDwgAsync(string path, CancellationToken cancellationToken, ImportOptions options)
    {
        try
        {
            var conversion = await DwgArtworkSource.ConvertAsync(path, cancellationToken);
            var document = ParseSnapshot(new DxfSourceSnapshot(Path.GetFileName(path), conversion.DxfText), options, cancellationToken);
            // A malformed CAD file is ordinary user input, so the decoder's whole exception surface becomes a report
            // entry rather than an unhandled failure.
            return conversion.ReaderNotices.Count == 0
                ? document
                : document with { Issues = [.. document.Issues, .. conversion.ReaderNotices.Select(message => new ImportIssue("ART-DWG-NOTICE", message))] };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new(Path.GetFileName(path), [], [new("ART-DWG-PARSE", $"DWG 解析失败：{ex.Message}")]);
        }
    }

    /// <summary>
    /// Parses an already-read DXF text snapshot. The built-in artwork ships inside the application assembly and
    /// has no file to import from, so it enters the same parser, entity whitelist, planarity and chord-tolerance
    /// rules as an operator import instead of getting a second, weaker reading of its own.
    /// </summary>
    public ArtworkDocument Parse(DxfSourceSnapshot source, ImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        options ??= new ImportOptions();
        return options.IsValid
            ? ParseSnapshot(source, options, CancellationToken.None)
            : new(source.Name, [], [new("ART-OPTIONS", "曲线弦高容差必须为正的有限毫米值，且每条曲线至少允许两个点。")]);
    }

    public ArtworkDocument Retessellate(ArtworkDocument artwork, ImportOptions options, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (artwork.Source is null) throw new InvalidOperationException("没有可重新离散的 CAD 源快照。");
        if (!options.IsValid) throw new InvalidOperationException("曲线离散参数无效。");
        return ParseSnapshot(artwork.Source, options, cancellationToken);
    }

    private static ArtworkDocument ParseSnapshot(DxfSourceSnapshot source, ImportOptions options, CancellationToken cancellationToken)
    {
        try
        {
            var pairs = new List<DxfPair>();
            using var reader = new StringReader(source.Text);
            var line = 0;
            while (reader.ReadLine() is { } rawCode)
            {
                cancellationToken.ThrowIfCancellationRequested();
                line++;
                if (reader.ReadLine() is not { } value)
                    return new(source.Name, [], [new("ART-PARSE", "DXF 组码数量不完整。")]);
                if (!int.TryParse(rawCode.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
                    return new(source.Name, [], [new("ART-PARSE", $"DXF 组码无效：第 {line} 行。")]);
                pairs.Add(new(code, value.Trim()));
                line++;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var entities = ExtractEntities(pairs, cancellationToken);
            var modelSpace = entities.Where(entity => !IsPaperSpace(entity)).ToArray();
            var contours = new List<IReadOnlyList<PaperPoint>>();
            var issues = new List<ImportIssue>();
            AppendEntities(modelSpace, contours, issues, options, cancellationToken);
            if (modelSpace.Length < entities.Count)
                issues.Add(new("ART-PAPER-SPACE", $"已跳过 {entities.Count - modelSpace.Length} 个图纸空间（布局）实体，图案只取模型空间几何。"));

            if (contours.Sum(contour => contour.Count) < 2)
                issues.Add(new("ART-EMPTY", "未在 DXF 的 ENTITIES 段找到可绘制的 LINE、LWPOLYLINE、POLYLINE、CIRCLE、ARC、ELLIPSE 或 SPLINE 实体。"));
            return new(source.Name, contours, issues) { Source = source, TessellationOptions = options };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            return new(source.Name, [], [new("ART-PARSE", $"DXF 解析失败：{ex.Message}")]);
        }
    }

    private static IReadOnlyList<DxfEntity> ExtractEntities(IReadOnlyList<DxfPair> pairs, CancellationToken cancellationToken)
    {
        var entities = new List<DxfEntity>();
        var inEntities = false;
        var expectingSectionName = false;
        DxfEntity? current = null;

        for (var index = 0; index < pairs.Count; index++)
        {
            if ((index & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
            var pair = pairs[index];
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

    private static void AppendEntity(DxfEntity entity, ICollection<PaperPoint> points, ICollection<ImportIssue> issues, ImportOptions options, CancellationToken cancellationToken)
    {
        switch (entity.Type)
        {
            case "LINE":
                AppendLine(entity, points, issues);
                break;
            case "LWPOLYLINE":
                AppendPolyline(entity.Pairs, points, issues, options, cancellationToken);
                break;
            case "CIRCLE":
                AppendArc(entity, points, issues, true, options, cancellationToken);
                break;
            case "ARC":
                AppendArc(entity, points, issues, false, options, cancellationToken);
                break;
            case "ELLIPSE":
                AppendEllipse(entity, points, issues, options, cancellationToken);
                break;
            default:
                if (entity.Type is not "EOF")
                    issues.Add(new("ART-ENTITY-SKIPPED", $"已跳过不支持的 DXF 实体：{entity.Type}。"));
                break;
        }
    }

    private static void AppendEntities(IReadOnlyList<DxfEntity> entities, ICollection<IReadOnlyList<PaperPoint>> contours, ICollection<ImportIssue> issues, ImportOptions options, CancellationToken cancellationToken)
    {
        DxfEntity? legacyPolyline = null;
        var legacyVertices = new List<PolylineVertex>();
        var legacyIsPlanar = true;
        var legacyHasInvalidVertex = false;

        for (var index = 0; index < entities.Count; index++)
        {
            if ((index & 31) == 0) cancellationToken.ThrowIfCancellationRequested();
            var entity = entities[index];
            if (entity.Type == "POLYLINE")
            {
                CompleteLegacyPolyline(legacyPolyline, legacyVertices, legacyIsPlanar, legacyHasInvalidVertex, contours, issues, options, cancellationToken);
                legacyPolyline = entity;
                legacyVertices = [];
                legacyIsPlanar = IsTwoDimensionalLegacyPolyline(entity.Pairs);
                legacyHasInvalidVertex = false;
                continue;
            }
            if (entity.Type == "VERTEX" && legacyPolyline is not null)
            {
                if (TryPolylineVertex(entity.Pairs, out var vertex)) legacyVertices.Add(vertex);
                else
                {
                    legacyHasInvalidVertex = true;
                    issues.Add(new("ART-POLYLINE", "POLYLINE 顶点缺少有效的 X/Y 坐标或 bulge 值，已拒绝整个实体。"));
                }
                legacyIsPlanar &= IsTwoDimensionalLegacyVertex(entity.Pairs);
                continue;
            }
            if (entity.Type == "SEQEND" && legacyPolyline is not null)
            {
                CompleteLegacyPolyline(legacyPolyline, legacyVertices, legacyIsPlanar, legacyHasInvalidVertex, contours, issues, options, cancellationToken);
                legacyPolyline = null;
                legacyVertices = [];
                legacyIsPlanar = true;
                legacyHasInvalidVertex = false;
                continue;
            }

            CompleteLegacyPolyline(legacyPolyline, legacyVertices, legacyIsPlanar, legacyHasInvalidVertex, contours, issues, options, cancellationToken);
            legacyPolyline = null;
            legacyVertices = [];
            legacyIsPlanar = true;
            legacyHasInvalidVertex = false;
            if (entity.Type is not "VERTEX" and not "SEQEND")
            {
                if (entity.Type == "SPLINE")
                {
                    AppendSpline(entity, contours, issues, options, cancellationToken);
                    continue;
                }
                var contour = new List<PaperPoint>();
                AppendEntity(entity, contour, issues, options, cancellationToken);
                if (contour.Count >= 2) contours.Add(contour);
            }
        }
        CompleteLegacyPolyline(legacyPolyline, legacyVertices, legacyIsPlanar, legacyHasInvalidVertex, contours, issues, options, cancellationToken);
    }

    private static void CompleteLegacyPolyline(DxfEntity? polyline, IReadOnlyList<PolylineVertex> vertices, bool isPlanar, bool hasInvalidVertex, ICollection<IReadOnlyList<PaperPoint>> contours, ICollection<ImportIssue> issues, ImportOptions options, CancellationToken cancellationToken)
    {
        if (polyline is null) return;
        if (hasInvalidVertex) return;
        if (!isPlanar)
        {
            issues.Add(new("ART-POLYLINE-3D", "POLYLINE 包含三维或非 XY 平面几何，无法在不丢失几何信息的情况下导入。"));
            return;
        }
        if (vertices.Count < 2)
        {
            issues.Add(new("ART-POLYLINE", "POLYLINE 至少需要两个有效顶点。"));
            return;
        }
        if (TryExpandPolyline(vertices, IsClosed(polyline.Pairs), options, out var contour, out var error, cancellationToken)) contours.Add(contour);
        else issues.Add(error!);
    }

    private static void AppendLine(DxfEntity entity, ICollection<PaperPoint> points, ICollection<ImportIssue> issues)
    {
        if (!IsInXyPlane(entity.Pairs, 30, 31))
        {
            issues.Add(new("ART-LINE-3D", "LINE 包含三维或非 XY 平面几何，无法在不丢失几何信息的情况下导入。"));
            return;
        }
        if (!TryValue(entity.Pairs, 10, out var x1) || !TryValue(entity.Pairs, 20, out var y1) || !TryValue(entity.Pairs, 11, out var x2) || !TryValue(entity.Pairs, 21, out var y2))
        {
            issues.Add(new("ART-LINE", "LINE 实体缺少端点坐标。"));
            return;
        }
        points.Add(Point(x1, y1));
        points.Add(Point(x2, y2));
    }

    private static void AppendPolyline(IReadOnlyList<DxfPair> pairs, ICollection<PaperPoint> points, ICollection<ImportIssue> issues, ImportOptions options, CancellationToken cancellationToken)
    {
        if (!IsTwoDimensionalLightweightPolyline(pairs))
        {
            issues.Add(new("ART-POLYLINE-3D", "LWPOLYLINE 包含三维或非 XY 平面几何，无法在不丢失几何信息的情况下导入。"));
            return;
        }
        if (!TryLightweightVertices(pairs, out var vertices, cancellationToken) || vertices.Count < 2)
        {
            issues.Add(new("ART-POLYLINE", "LWPOLYLINE 顶点坐标不完整。"));
            return;
        }
        if (TryExpandPolyline(vertices, IsClosed(pairs), options, out var contour, out var error, cancellationToken))
            foreach (var point in contour)
            {
                cancellationToken.ThrowIfCancellationRequested();
                points.Add(point);
            }
        else
            issues.Add(error!);
    }

    private static void AppendArc(DxfEntity entity, ICollection<PaperPoint> points, ICollection<ImportIssue> issues, bool fullCircle, ImportOptions options, CancellationToken cancellationToken)
    {
        if (!IsInXyPlane(entity.Pairs, 30))
        {
            issues.Add(new(fullCircle ? "ART-CIRCLE-3D" : "ART-ARC-3D", $"{(fullCircle ? "CIRCLE" : "ARC")} 包含三维或非 XY 平面几何，无法在不丢失几何信息的情况下导入。"));
            return;
        }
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
        if (!TryAppendCircularArc(points, cx, cy, radius, start * Math.PI / 180, (end - start) * Math.PI / 180, options, out var error, cancellationToken))
            issues.Add(error!);
    }

    private static void AppendEllipse(DxfEntity entity, ICollection<PaperPoint> points, ICollection<ImportIssue> issues, ImportOptions options, CancellationToken cancellationToken)
    {
        if (!IsInXyPlane(entity.Pairs, 30, 31))
        {
            issues.Add(new("ART-ELLIPSE-3D", "ELLIPSE 包含三维或非 XY 平面几何，无法在不丢失几何信息的情况下导入。"));
            return;
        }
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
        var majorRadius = Math.Sqrt(majorX * majorX + majorY * majorY);
        if (!TryGetCurveSegmentCount(majorRadius, end - start, options, out var count, out var error))
        {
            issues.Add(error!);
            return;
        }

        var sampled = new List<PaperPoint>(count + 1);
        // 半轴向量按 DXF 的椭圆参数方程给出：p(t) = 圆心 + 长轴向量·cos t + 长轴向量垂直方向·短长轴比·sin t。
        var curve = new EllipseCurve(new(centerX, centerY), new(majorX, majorY),
            new(-majorY * ratio, majorX * ratio));
        var increases = end >= start;
        for (var index = 0; index <= count; index++)
        {
            if ((index & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
            var parameter = start + (end - start) * index / count;
            if (!TryCreatePoint(
                    centerX + majorX * Math.Cos(parameter) - majorY * ratio * Math.Sin(parameter),
                    centerY + majorY * Math.Cos(parameter) + majorX * ratio * Math.Sin(parameter), out var point))
            {
                issues.Add(new("ART-ELLIPSE", "ELLIPSE 离散点超出有限坐标范围。"));
                return;
            }
            sampled.Add(point with
            {
                IsCurveSample = index > 0 && index < count,
                // 半径来源取该参数处的真实曲率半径（不再是全域保守值）：曲线保真的曲率上界另按参数区间
                // 求解，这里的半径只服务于旧行为与诊断，取真值不会削弱任何保守判据。
                IncomingCurveRadiusMm = index > 0 ? CurveRadiusAt(curve, parameter) : null,
                OutgoingSourceCurve = index < count ? curve : null,
                IncomingSourceCurve = index > 0 ? curve : null,
                OutgoingSourceParameter = index < count ? parameter : null,
                IncomingSourceParameter = index > 0 ? parameter : null,
                OutgoingParameterIncreases = increases,
                IncomingParameterIncreases = increases
            });
        }
        foreach (var point in sampled)
        {
            cancellationToken.ThrowIfCancellationRequested();
            points.Add(point);
        }
    }

    private static void AppendSpline(DxfEntity entity, ICollection<IReadOnlyList<PaperPoint>> contours, ICollection<ImportIssue> issues, ImportOptions options, CancellationToken cancellationToken)
    {
        if (!IsInXyPlane(entity.Pairs, 30))
        {
            issues.Add(new("ART-SPLINE-3D", "SPLINE 包含三维或非 XY 平面几何，无法在不丢失几何信息的情况下导入。"));
            return;
        }
        if (!TryValues(entity.Pairs, 10, out var xs, cancellationToken) || !TryValues(entity.Pairs, 20, out var ys, cancellationToken) ||
            !TryValues(entity.Pairs, 40, out var knots, cancellationToken) || !TryValues(entity.Pairs, 41, out var weights, cancellationToken))
        {
            issues.Add(new("ART-SPLINE", "SPLINE 实体包含无效或非有限的控制点、节点或权重值。"));
            return;
        }
        var degreePair = entity.Pairs.FirstOrDefault(pair => pair.Code == 71);
        if (degreePair is null || !int.TryParse(degreePair.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var degree) ||
            degree is < 1 or > 8 || xs.Length != ys.Length || xs.Length < degree + 1 || knots.Length != xs.Length + degree + 1 ||
            !IsNonDecreasing(knots))
        {
            issues.Add(new("ART-SPLINE", "SPLINE 实体的阶数、控制点或节点矢量无效。"));
            return;
        }
        var controls = xs.Zip(ys, (x, y) => Point(x, y)).ToArray();
        try
        {
            var tessellation = SplineTessellator.TessellateWithGeometry(controls, knots, degree,
                weights.Length == 0 ? null : weights, options.CurveChordToleranceMm, options.MaxPointsPerCurve,
                cancellationToken);
            // 采样点携带可在跨度外解析延续的样条几何：关光引入沿首端跨度的多项式反向延长，
            // 不是沿切线或弦线，也不把曲线缓存当成折线。
            var curve = new SplineCurve(tessellation.Shape, tessellation.Description);
            foreach (var contour in tessellation.Contours)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (contour.Count < 2) continue;
                var points = new List<PaperPoint>(contour.Count);
                for (var index = 0; index < contour.Count; index++)
                {
                    // 离散参数必须随采样点保留：曲线保真据此在源几何上求该执行段的曲率上界与接缝切线；
                    // 丢弃参数就只能退回采样弦角，角度会随最大线段长度改变。
                    var parameter = contour[index].Parameter;
                    var radius = curve.CurvatureRadius(parameter);
                    points.Add(contour[index].Point with
                    {
                        IsCurveSample = index > 0 && index < contour.Count - 1,
                        IncomingCurveRadiusMm = index > 0 && radius is { } value && double.IsFinite(value) && value > 0 ? value : null,
                        OutgoingSourceCurve = index < contour.Count - 1 ? curve : null,
                        IncomingSourceCurve = index > 0 ? curve : null,
                        OutgoingSourceParameter = index < contour.Count - 1 ? parameter : null,
                        IncomingSourceParameter = index > 0 ? parameter : null,
                        OutgoingParameterIncreases = index + 1 < contour.Count && contour[index + 1].Parameter >= parameter,
                        IncomingParameterIncreases = index > 0 && parameter >= contour[index - 1].Parameter
                    });
                }
                contours.Add(points);
            }
        }
        catch (InvalidOperationException ex)
        {
            var code = ex is SplineTessellationLimitException ? "ART-SPLINE-LIMIT" : "ART-SPLINE";
            issues.Add(new(code, $"SPLINE 实体无法按 {options.CurveChordToleranceMm.ToString(CultureInfo.InvariantCulture)} mm 容差离散：{ex.Message}"));
        }
    }

    private static bool TryExpandPolyline(IReadOnlyList<PolylineVertex> vertices, bool closed, ImportOptions options, out List<PaperPoint> contour, out ImportIssue? error, CancellationToken cancellationToken)
    {
        contour = [];
        error = null;
        var segmentCount = closed ? vertices.Count : vertices.Count - 1;
        long expandedSegments = 0;
        for (var index = 0; index < segmentCount; index++)
        {
            if ((index & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
            var start = vertices[index];
            var end = vertices[(index + 1) % vertices.Count];
            if (!TryGetBulgeSegmentCount(start, end, options, out var count, out error)) return false;
            expandedSegments += count;
            if (expandedSegments + 1 > options.MaxPointsPerCurve)
            {
                error = CurveLimitIssue(options);
                return false;
            }
        }

        contour.Add(vertices[0].Point);
        for (var index = 0; index < segmentCount; index++)
        {
            if ((index & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
            var start = vertices[index];
            var end = vertices[(index + 1) % vertices.Count];
            if (!AppendBulgeSegment(contour, start, end, options, out error, cancellationToken))
            {
                contour = [];
                return false;
            }
        }
        return true;
    }

    private static bool TryGetBulgeSegmentCount(PolylineVertex start, PolylineVertex end, ImportOptions options, out int count, out ImportIssue? error)
    {
        count = 0;
        error = null;
        if (start.Bulge == 0)
        {
            count = 1;
            return true;
        }

        var dx = end.Point.U.Value - start.Point.U.Value;
        var dy = end.Point.V.Value - start.Point.V.Value;
        var chord = Math.Sqrt(dx * dx + dy * dy);
        if (!double.IsFinite(chord) || chord <= double.Epsilon)
        {
            error = new("ART-POLYLINE-BULGE", "bulge 弧段的两个端点不能重合。");
            return false;
        }
        var radius = chord * (1 + start.Bulge * start.Bulge) / (4 * Math.Abs(start.Bulge));
        if (!double.IsFinite(radius) || radius <= 0 || !TryGetCurveSegmentCount(radius, Math.Abs(4 * Math.Atan(start.Bulge)), options, out count, out error))
        {
            error ??= new("ART-POLYLINE-BULGE", "bulge 弧段半径无效。");
            return false;
        }
        return true;
    }

    private static bool AppendBulgeSegment(List<PaperPoint> points, PolylineVertex start, PolylineVertex end, ImportOptions options, out ImportIssue? error, CancellationToken cancellationToken)
    {
        error = null;
        if (start.Bulge == 0)
        {
            points.Add(end.Point);
            return true;
        }

        if (!TryGetBulgeSegmentCount(start, end, options, out var count, out error)) return false;
        var startX = start.Point.U.Value;
        var startY = start.Point.V.Value;
        var endX = end.Point.U.Value;
        var endY = end.Point.V.Value;
        var dx = endX - startX;
        var dy = endY - startY;
        var chord = Math.Sqrt(dx * dx + dy * dy);
        var radius = chord * (1 + start.Bulge * start.Bulge) / (4 * Math.Abs(start.Bulge));
        var offset = chord * (1 - start.Bulge * start.Bulge) / (4 * start.Bulge);
        var centerX = (startX + endX) / 2 - dy * offset / chord;
        var centerY = (startY + endY) / 2 + dx * offset / chord;
        var initialAngle = Math.Atan2(startY - centerY, startX - centerX);
        var sweep = 4 * Math.Atan(start.Bulge);
        var curve = new ArcCurve(new(centerX, centerY), radius);

        // 弧段起点由上一段加入，这里补上「离开该点的线段属于这条圆弧」，使从该点起笔的笔划
        // 也能沿圆弧反向延长（点对象不可变，替换为带描述的新实例）。
        if (points.Count > 0)
            points[^1] = points[^1] with { OutgoingSourceCurve = curve };

        var sampled = new List<PaperPoint>(count);
        var increases = sweep >= 0;
        // 上一取样点的角度：末点用多段线顶点坐标替换，其角度由该坐标反求并对齐到同一支
        // （周期参数跨 2π 时不能把末点参数折回负角，否则参数区间会反向）。
        var previousAngle = initialAngle;
        for (var index = 1; index <= count; index++)
        {
            if ((index & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
            var angle = initialAngle + sweep * index / count;
            if (!TryCreatePoint(centerX + radius * Math.Cos(angle), centerY + radius * Math.Sin(angle), out var point))
            {
                error = new("ART-POLYLINE-BULGE", "bulge 弧段离散点超出有限坐标范围。");
                return false;
            }
            if (index == count)
            {
                // 末点坐标取自多段线顶点（权威值），因此其角度按该坐标反求；再取与上一取样点相差
                // 整周数最小的那一支，保证参数区间单调、不出现整周跳变。
                var solved = Math.Atan2(endY - centerY, endX - centerX);
                angle = solved + 2 * Math.PI * Math.Round((previousAngle - solved) / (2 * Math.PI));
            }
            sampled.Add((index == count ? end.Point : point with { IsCurveSample = true }) with
            {
                IncomingCurveRadiusMm = radius,
                OutgoingSourceCurve = index < count ? curve : null,
                IncomingSourceCurve = curve,
                OutgoingSourceParameter = index < count ? angle : null,
                IncomingSourceParameter = angle,
                OutgoingParameterIncreases = increases,
                IncomingParameterIncreases = increases
            });
            previousAngle = angle;
        }
        foreach (var point in sampled)
        {
            cancellationToken.ThrowIfCancellationRequested();
            points.Add(point);
        }
        return true;
    }

    private static bool TryAppendCircularArc(ICollection<PaperPoint> points, double centerX, double centerY, double radius, double start, double sweep, ImportOptions options, out ImportIssue? error, CancellationToken cancellationToken)
    {
        error = null;
        if (!TryGetCurveSegmentCount(radius, sweep, options, out var count, out error)) return false;
        // 每个采样点携带它所属的圆：离开该点的线段与到达该点的线段都在这个圆上，
        // 关光引入据此沿同一条圆反向延长，而不是沿弦线或切线。
        var curve = new ArcCurve(new(centerX, centerY), radius);
        var sampled = new List<PaperPoint>(count + 1);
        for (var index = 0; index <= count; index++)
        {
            if ((index & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
            var angle = start + sweep * index / count;
            if (!TryCreatePoint(centerX + radius * Math.Cos(angle), centerY + radius * Math.Sin(angle), out var point))
            {
                error = new("ART-ARC", "圆弧离散点超出有限坐标范围。");
                return false;
            }
            sampled.Add(point with
            {
                IsCurveSample = index > 0 && index < count,
                IncomingCurveRadiusMm = index > 0 ? radius : null,
                OutgoingSourceCurve = index < count ? curve : null,
                IncomingSourceCurve = index > 0 ? curve : null,
                OutgoingSourceParameter = index < count ? angle : null,
                IncomingSourceParameter = index > 0 ? angle : null,
                OutgoingParameterIncreases = sweep >= 0,
                IncomingParameterIncreases = sweep >= 0
            });
        }
        foreach (var point in sampled)
        {
            cancellationToken.ThrowIfCancellationRequested();
            points.Add(point);
        }
        return true;
    }

    /// <summary>椭圆在给定参数处的真实曲率半径（纸面 mm）；无法给出时返回 null，绝不返回 0 冒充直线。</summary>
    private static double? CurveRadiusAt(EllipseCurve curve, double parameter)
    {
        var radius = curve.CurvatureRadius(parameter);
        return radius is { } value && double.IsFinite(value) && value > 0 ? value : null;
    }

    // For a circular span θ, sagitta is r(1-cos(θ/2)).  An ellipse is an affine image of
    // a unit circle, so scaling this bound by the major-axis length is a conservative bound.
    private static bool TryGetCurveSegmentCount(double radiusBound, double sweep, ImportOptions options, out int count, out ImportIssue? error)
    {
        count = 0;
        error = null;
        if (!double.IsFinite(radiusBound) || radiusBound <= 0 || !double.IsFinite(sweep) || sweep <= 0)
        {
            error = new("ART-CURVE", "曲线半径或参数范围无效。");
            return false;
        }

        var maximumAngle = Math.Min(Math.PI, 4 * Math.Asin(Math.Sqrt(Math.Min(options.CurveChordToleranceMm / (2 * radiusBound), 0.5))));
        if (!double.IsFinite(maximumAngle) || maximumAngle <= 0)
        {
            error = new("ART-CURVE", "曲线弦高容差无法产生有限的离散步长。");
            return false;
        }
        var required = Math.Ceiling(sweep / maximumAngle);
        if (!double.IsFinite(required) || required > options.MaxPointsPerCurve - 1 || required > int.MaxValue)
        {
            error = CurveLimitIssue(options);
            return false;
        }
        count = Math.Max(1, (int)required);
        return true;
    }

    private static ImportIssue CurveLimitIssue(ImportOptions options) =>
        new("ART-CURVE-LIMIT", $"曲线在 {options.CurveChordToleranceMm.ToString(CultureInfo.InvariantCulture)} mm 弦高容差下需要超过 {options.MaxPointsPerCurve} 个点，已拒绝导入该实体。");

    private static bool TryLightweightVertices(IReadOnlyList<DxfPair> pairs, out List<PolylineVertex> vertices, CancellationToken cancellationToken)
    {
        vertices = [];
        PolylineVertexBuilder? current = null;
        for (var index = 0; index < pairs.Count; index++)
        {
            if ((index & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
            var pair = pairs[index];
            if (pair.Code == 10)
            {
                if (current is not null)
                {
                    if (!current.TryBuild(out var completed)) return false;
                    vertices.Add(completed);
                }
                if (!TryParseFinite(pair.Value, out var x)) return false;
                current = new PolylineVertexBuilder(x);
            }
            else if (current is not null && pair.Code == 20)
            {
                if (!TryParseFinite(pair.Value, out var y)) return false;
                current.Y = y;
            }
            else if (current is not null && pair.Code == 42)
            {
                if (!TryParseFinite(pair.Value, out var bulge)) return false;
                current.Bulge = bulge;
            }
        }
        if (current is not null && current.TryBuild(out var last)) vertices.Add(last);
        else if (current is not null) return false;
        return true;
    }

    private static bool TryValue(IEnumerable<DxfPair> pairs, int code, out double value)
    {
        var pair = pairs.FirstOrDefault(item => item.Code == code);
        if (pair is null) { value = 0; return false; }
        return TryParseFinite(pair.Value, out value);
    }

    private static bool TryValues(IEnumerable<DxfPair> pairs, int code, out double[] values, CancellationToken cancellationToken = default)
    {
        var parsed = new List<double>();
        var index = 0;
        foreach (var pair in pairs.Where(pair => pair.Code == code))
        {
            if ((index++ & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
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

    private static bool TryPolylineVertex(IReadOnlyList<DxfPair> pairs, out PolylineVertex vertex)
    {
        if (!TryValue(pairs, 10, out var x) || !TryValue(pairs, 20, out var y) ||
            !TryFirstValue(pairs, 42, out var bulge, out var hasBulge))
        {
            vertex = default!;
            return false;
        }
        vertex = new(Point(x, y), hasBulge ? bulge : 0);
        return true;
    }

    private static bool IsNonDecreasing(IReadOnlyList<double> values) =>
        values.Zip(values.Skip(1), (left, right) => right >= left).All(valid => valid);

    private static bool IsTwoDimensionalLightweightPolyline(IReadOnlyList<DxfPair> pairs) =>
        IsInXyPlane(pairs, 38, 30);

    private static bool IsTwoDimensionalLegacyPolyline(IReadOnlyList<DxfPair> pairs)
    {
        var flags = pairs.FirstOrDefault(pair => pair.Code == 70);
        return (flags is null || int.TryParse(flags.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && (value & (8 | 16 | 64)) == 0) &&
            IsInXyPlane(pairs, 30);
    }

    private static bool IsTwoDimensionalLegacyVertex(IReadOnlyList<DxfPair> pairs)
    {
        var flags = pairs.FirstOrDefault(pair => pair.Code == 70);
        return (flags is null || int.TryParse(flags.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && (value & (32 | 64 | 128)) == 0) &&
            IsInXyPlane(pairs, 30);
    }

    private static bool IsInXyPlane(IEnumerable<DxfPair> pairs, params int[] zCodes) =>
        zCodes.All(code => IsZeroOrAbsent(pairs, code)) && HasDefaultExtrusion(pairs);

    /// <summary>Paper space carries layouts, viewports and title blocks, which are never part of the drawn pattern.</summary>
    private static bool IsPaperSpace(DxfEntity entity) =>
        TryFirstValue(entity.Pairs, 67, out var flag, out _) && flag == 1;

    /// <summary>
    /// Real drawings store the plane's Z and extrusion direction as floating-point values rounded by the writing
    /// system, so an exported 0.9999999999999998 has to read as the extrusion axis instead of as a tilt. The
    /// bound stays far below any tilt a drawing would actually carry: 1e-6 mm and 1e-6 of a unit vector.
    /// </summary>
    private const double PlanarityTolerance = 1e-6;

    private static bool IsZeroOrAbsent(IEnumerable<DxfPair> pairs, int code) =>
        TryFirstValue(pairs, code, out var value, out var present) && (!present || Math.Abs(value) <= PlanarityTolerance);

    private static bool HasDefaultExtrusion(IEnumerable<DxfPair> pairs)
    {
        if (!TryFirstValue(pairs, 210, out var x, out var hasX) || !TryFirstValue(pairs, 220, out var y, out var hasY) || !TryFirstValue(pairs, 230, out var z, out var hasZ))
            return false;
        return !hasX && !hasY && !hasZ ||
            hasX && hasY && hasZ && Math.Abs(x) <= PlanarityTolerance && Math.Abs(y) <= PlanarityTolerance && Math.Abs(z - 1) <= PlanarityTolerance;
    }

    private static bool TryFirstValue(IEnumerable<DxfPair> pairs, int code, out double value, out bool present)
    {
        var pair = pairs.FirstOrDefault(item => item.Code == code);
        present = pair is not null;
        if (!present)
        {
            value = 0;
            return true;
        }
        return TryParseFinite(pair!.Value, out value);
    }

    private static bool TryCreatePoint(double x, double y, out PaperPoint point)
    {
        if (double.IsFinite(x) && double.IsFinite(y))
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

    private sealed record PolylineVertex(PaperPoint Point, double Bulge);
    private sealed class PolylineVertexBuilder(double x)
    {
        public double X { get; } = x;
        public double? Y { get; set; }
        public double Bulge { get; set; }

        public bool TryBuild(out PolylineVertex vertex)
        {
            if (Y is { } y)
            {
                vertex = new(Point(X, y), Bulge);
                return true;
            }
            vertex = default!;
            return false;
        }
    }

    private sealed record DxfPair(int Code, string Value);
    private sealed class DxfEntity(string type)
    {
        public string Type { get; } = type;
        public List<DxfPair> Pairs { get; } = [];
    }
}
