using System;
using System.IO;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;
using LaserDrawing.Import;

namespace LaserDrawing.Application.Tests;

public sealed class ArtworkImportServiceTests
{
    [Fact]
    public async Task Ascii_dxf_line_polyline_and_arc_are_converted_to_plannable_points()
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        await File.WriteAllTextAsync(path, """
            0
            SECTION
            2
            ENTITIES
            0
            LINE
            10
            -20
            20
            5
            11
            30
            21
            15
            0
            LWPOLYLINE
            10
            0
            20
            0
            10
            10
            20
            20
            10
            20
            20
            0
            0
            ARC
            10
            0
            20
            0
            40
            10
            50
            0
            51
            90
            0
            ENDSEC
            0
            EOF
            """);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None);

            Assert.True(result.IsUsable, string.Join(" | ", result.Issues.Select(issue => $"{issue.Code}: {issue.Message}")));
            Assert.Equal(-20, result.Points[0].U.Value);
            Assert.Equal(5, result.Points[0].V.Value);
            Assert.Equal(30, result.Points[1].U.Value);
            Assert.Equal(15, result.Points[1].V.Value);
            Assert.True(result.Points.Count > 10);
            Assert.DoesNotContain(result.Issues, issue => issue.Code is "ART-PARSE" or "ART-EMPTY");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Entity_group_code_2_does_not_end_the_entities_section()
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        await File.WriteAllTextAsync(path, """
            0
            SECTION
            2
            ENTITIES
            0
            INSERT
            2
            SYMBOL_NAME
            10
            0
            20
            0
            0
            LINE
            10
            1
            20
            2
            11
            3
            21
            4
            0
            ENDSEC
            0
            EOF
            """);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None);

            Assert.True(result.IsUsable, string.Join(" | ", result.Issues.Select(issue => issue.Message)));
            Assert.Single(result.Contours);
            Assert.Equal(1, result.Points[0].U.Value);
            Assert.Equal(4, result.Points[1].V.Value);
            Assert.Contains(result.Issues, issue => issue.Code == "ART-ENTITY-SKIPPED");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Empty_group_values_do_not_shift_subsequent_dxf_pairs()
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        await File.WriteAllTextAsync(path, """
            0
            SECTION
            2
            ENTITIES
            999

            0
            LINE
            1

            10
            1
            20
            2
            11
            3
            21
            4
            0
            ENDSEC
            0
            EOF
            """);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None);

            Assert.True(result.IsUsable, string.Join(" | ", result.Issues.Select(issue => issue.Message)));
            Assert.Single(result.Contours);
            Assert.Equal(1, result.Points[0].U.Value);
            Assert.Equal(4, result.Points[1].V.Value);
            Assert.DoesNotContain(result.Issues, issue => issue.Code == "ART-PARSE");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Non_finite_polyline_coordinates_are_rejected_without_discarding_valid_entities()
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        await File.WriteAllTextAsync(path, """
            0
            SECTION
            2
            ENTITIES
            0
            LWPOLYLINE
            10
            NaN
            20
            0
            10
            10
            20
            10
            0
            LINE
            10
            1
            20
            2
            11
            3
            21
            4
            0
            ENDSEC
            0
            EOF
            """);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None);

            Assert.True(result.IsUsable, string.Join(" | ", result.Issues.Select(issue => issue.Message)));
            Assert.Single(result.Contours);
            Assert.All(result.Points, point =>
            {
                Assert.True(double.IsFinite(point.U.Value));
                Assert.True(double.IsFinite(point.V.Value));
            });
            Assert.Contains(result.Issues, issue => issue.Code == "ART-POLYLINE");
            Assert.DoesNotContain(result.Issues, issue => issue.Code == "ART-PARSE");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Non_monotonic_spline_knots_are_rejected_without_discarding_valid_entities()
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        await File.WriteAllTextAsync(path, """
            0
            SECTION
            2
            ENTITIES
            0
            SPLINE
            71
            2
            40
            0
            40
            0
            40
            0
            40
            1
            40
            0.5
            40
            1
            10
            0
            20
            0
            10
            10
            20
            10
            10
            20
            20
            20
            0
            LINE
            10
            1
            20
            2
            11
            3
            21
            4
            0
            ENDSEC
            0
            EOF
            """);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None);

            Assert.True(result.IsUsable, string.Join(" | ", result.Issues.Select(issue => issue.Message)));
            Assert.Single(result.Contours);
            Assert.Contains(result.Issues, issue => issue.Code == "ART-SPLINE");
            Assert.DoesNotContain(result.Issues, issue => issue.Code == "ART-PARSE");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Lwpolyline_bulges_are_expanded_in_both_directions()
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        await File.WriteAllTextAsync(path, """
            0
            SECTION
            2
            ENTITIES
            0
            LWPOLYLINE
            10
            0
            20
            0
            42
            1
            10
            10
            20
            0
            0
            LWPOLYLINE
            10
            0
            20
            0
            42
            -1
            10
            10
            20
            0
            0
            ENDSEC
            0
            EOF
            """);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None);

            Assert.True(result.IsUsable, string.Join(" | ", result.Issues.Select(issue => issue.Message)));
            Assert.Equal(2, result.Contours.Count);
            Assert.True(result.Contours[0].Count > 2);
            Assert.True(result.Contours[0].Min(point => point.V.Value) < -4.9);
            Assert.True(result.Contours[1].Max(point => point.V.Value) > 4.9);
            Assert.Equal(10, result.Contours[0][^1].U.Value, 10);
            Assert.DoesNotContain(result.Issues, issue => issue.Code == "ART-POLYLINE-BULGE");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Legacy_closed_polyline_expands_its_last_bulge_segment()
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        await File.WriteAllTextAsync(path, """
            0
            SECTION
            2
            ENTITIES
            0
            POLYLINE
            70
            1
            0
            VERTEX
            10
            0
            20
            0
            0
            VERTEX
            10
            10
            20
            0
            42
            1
            0
            SEQEND
            0
            ENDSEC
            0
            EOF
            """);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None);

            Assert.True(result.IsUsable, string.Join(" | ", result.Issues.Select(issue => issue.Message)));
            var contour = Assert.Single(result.Contours);
            Assert.True(contour.Count > 3);
            // 闭合的是几何坐标；末点还携带最后一段弧的入段半径。
            Assert.Equal(contour[0].U, contour[^1].U);
            Assert.Equal(contour[0].V, contour[^1].V);
            Assert.Equal(5, contour[^1].IncomingCurveRadiusMm);
            Assert.True(contour.Max(point => point.V.Value) > 4.9);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Large_and_zero_bulges_keep_their_intended_geometry()
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        await File.WriteAllTextAsync(path, """
            0
            SECTION
            2
            ENTITIES
            0
            LWPOLYLINE
            10
            0
            20
            0
            42
            2.414213562373095
            10
            10
            20
            0
            0
            LWPOLYLINE
            10
            1
            20
            2
            42
            0
            10
            3
            20
            4
            0
            ENDSEC
            0
            EOF
            """);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None);

            Assert.True(result.IsUsable, string.Join(" | ", result.Issues.Select(issue => issue.Message)));
            Assert.True(result.Contours[0].Count > 4);
            Assert.Equal(10, result.Contours[0][^1].U.Value, 10);
            Assert.Equal(2, result.Contours[1].Count);
            Assert.Equal(1, result.Contours[1][0].U.Value);
            Assert.Equal(4, result.Contours[1][^1].V.Value);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Curve_chord_error_and_point_limit_are_enforced_without_discarding_other_entities()
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        await File.WriteAllTextAsync(path, """
            0
            SECTION
            2
            ENTITIES
            0
            ARC
            10
            0
            20
            0
            40
            10
            50
            0
            51
            90
            0
            CIRCLE
            10
            100
            20
            100
            40
            10
            0
            LINE
            10
            1
            20
            2
            11
            3
            21
            4
            0
            ENDSEC
            0
            EOF
            """);
        try
        {
            var tolerance = 0.1;
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None, new ImportOptions(tolerance, 16));

            Assert.Equal(2, result.Contours.Count);
            var arc = result.Contours[0];
            foreach (var (left, right) in arc.Zip(arc.Skip(1)))
            {
                var midpointRadius = Math.Sqrt(Math.Pow((left.U.Value + right.U.Value) / 2, 2) + Math.Pow((left.V.Value + right.V.Value) / 2, 2));
                Assert.InRange(10 - midpointRadius, 0, tolerance + 1e-10);
            }
            Assert.Equal(1, result.Contours[1][0].U.Value);
            Assert.Contains(result.Issues, issue => issue.Code == "ART-CURVE-LIMIT");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Three_dimensional_polyline_is_rejected_without_losing_a_valid_entity()
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        await File.WriteAllTextAsync(path, """
            0
            SECTION
            2
            ENTITIES
            0
            LWPOLYLINE
            38
            2
            10
            0
            20
            0
            10
            10
            20
            0
            0
            LINE
            10
            1
            20
            2
            11
            3
            21
            4
            0
            ENDSEC
            0
            EOF
            """);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None);

            Assert.True(result.IsUsable);
            Assert.Single(result.Contours);
            Assert.Contains(result.Issues, issue => issue.Code == "ART-POLYLINE-3D");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("20\nNaN")]
    [InlineData("20\n5\n42\nNaN")]
    public async Task Legacy_polyline_with_an_invalid_vertex_is_rejected_as_a_whole_without_losing_a_valid_entity(string invalidVertexField)
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        await File.WriteAllTextAsync(path, $$"""
            0
            SECTION
            2
            ENTITIES
            0
            POLYLINE
            0
            VERTEX
            10
            0
            20
            0
            0
            VERTEX
            10
            5
            {{invalidVertexField}}
            0
            VERTEX
            10
            10
            20
            0
            0
            SEQEND
            0
            LINE
            10
            100
            20
            200
            11
            300
            21
            400
            0
            ENDSEC
            0
            EOF
            """);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None);

            var contour = Assert.Single(result.Contours);
            Assert.Equal(2, contour.Count);
            Assert.Equal(100, contour[0].U.Value);
            Assert.Equal(400, contour[1].V.Value);
            Assert.Contains(result.Issues, issue => issue.Code == "ART-POLYLINE");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Non_xy_line_circle_arc_and_ellipse_are_rejected_without_losing_a_valid_entity()
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        await File.WriteAllTextAsync(path, """
            0
            SECTION
            2
            ENTITIES
            0
            LINE
            10
            0
            20
            0
            30
            1
            11
            10
            21
            0
            31
            1
            0
            CIRCLE
            10
            0
            20
            0
            40
            10
            210
            1
            220
            0
            230
            0
            0
            ARC
            10
            0
            20
            0
            30
            1
            40
            10
            50
            0
            51
            90
            0
            ELLIPSE
            10
            0
            20
            0
            11
            10
            21
            0
            31
            1
            40
            0.5
            0
            LINE
            10
            100
            20
            200
            11
            300
            21
            400
            0
            ENDSEC
            0
            EOF
            """);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None);

            var contour = Assert.Single(result.Contours);
            Assert.Equal(100, contour[0].U.Value);
            Assert.Equal(400, contour[1].V.Value);
            Assert.Contains(result.Issues, issue => issue.Code == "ART-LINE-3D");
            Assert.Contains(result.Issues, issue => issue.Code == "ART-CIRCLE-3D");
            Assert.Contains(result.Issues, issue => issue.Code == "ART-ARC-3D");
            Assert.Contains(result.Issues, issue => issue.Code == "ART-ELLIPSE-3D");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Dwg_is_imported_through_the_dxf_translation()
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dwg");
        WriteDwgWithFourEntities(path);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None);

            Assert.True(result.IsUsable, string.Join(" | ", result.Issues.Select(issue => issue.Message)));
            Assert.Equal(Path.GetFileName(path), result.SourceName);
            Assert.Equal(4, result.Contours.Count);
            Assert.Equal(100, result.Points.Max(point => point.U.Value));
            Assert.Equal(50, result.Points.Max(point => point.V.Value));
            // Retessellation and the pattern library replay the snapshot text, so a DWG import has to keep the
            // converted DXF rather than the binary container.
            Assert.Contains("ENTITIES", result.Source!.Text);
            // The container's own layout viewport must not become drawn geometry.
            Assert.Contains(result.Issues, issue => issue.Code == "ART-PAPER-SPACE");
            Assert.DoesNotContain(result.Issues, issue => issue.Code is "ART-ENTITY-SKIPPED" or "ART-EMPTY");
            // Decoding this container reports unimplemented visual styles; those carry no geometry and must not
            // reach the operator as actionable import problems.
            Assert.DoesNotContain(result.Issues, issue => issue.Code == "ART-DWG-NOTICE");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_file_that_is_not_a_decodable_dwg_is_reported_instead_of_thrown()
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dwg");
        await File.WriteAllBytesAsync(path, [0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07]);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None);

            Assert.False(result.IsUsable);
            Assert.Contains(result.Issues, issue => issue.Code == "ART-DWG-PARSE");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_damaged_dwg_reports_a_result_instead_of_throwing()
    {
        var source = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dwg");
        var damaged = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dwg");
        WriteDwgWithFourEntities(source);
        var bytes = await File.ReadAllBytesAsync(source);
        // Damage the second half, where the entity data of this container lives rather than its header.
        for (var index = bytes.Length / 2; index < Math.Min(bytes.Length / 2 + 400, bytes.Length); index++) bytes[index] ^= 0xFF;
        await File.WriteAllBytesAsync(damaged, bytes);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(damaged, CancellationToken.None);

            // A damaged binary container may still decode, so the invariant is that the caller always gets a
            // coherent report: geometry to draw, or a reason it is unusable.
            Assert.True(result.IsUsable ? result.Contours.Count > 0 : result.Issues.Count > 0);
        }
        finally
        {
            File.Delete(source);
            File.Delete(damaged);
        }
    }

    /// <summary>
    /// Builds a real binary DWG with the same library the importer decodes, so the test covers the container
    /// without committing a binary fixture.
    /// </summary>
    private static void WriteDwgWithFourEntities(string path)
    {
        var document = new CadDocument();
        document.Header.Version = ACadVersion.AC1027;
        document.ModelSpace.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(100, 50, 0)));
        document.ModelSpace.Entities.Add(new Circle { Center = new XYZ(20, 20, 0), Radius = 5 });
        document.ModelSpace.Entities.Add(new Arc { Center = new XYZ(0, 0, 0), Radius = 10, StartAngle = 0, EndAngle = Math.PI / 2 });
        var polyline = new LwPolyline();
        polyline.Vertices.Add(new LwPolyline.Vertex(new XY(0, 0)));
        polyline.Vertices.Add(new LwPolyline.Vertex(new XY(10, 0)));
        polyline.Vertices.Add(new LwPolyline.Vertex(new XY(10, 10)));
        polyline.IsClosed = true;
        document.ModelSpace.Entities.Add(polyline);
        using var writer = new DwgWriter(path, document);
        writer.Write();
    }

    [Fact]
    public async Task A_rounded_extrusion_normal_is_read_as_the_default_plane()
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        // A real DWG stores 0.9999999999999998 for the plane normal, so exact equality would reject flat geometry
        // as three-dimensional.
        await File.WriteAllTextAsync(path, """
            0
            SECTION
            2
            ENTITIES
            0
            ELLIPSE
            10
            0
            20
            0
            30
            0
            11
            10
            21
            0
            31
            0
            40
            0.5
            210
            0
            220
            0
            230
            0.9999999999999998
            0
            ENDSEC
            0
            EOF
            """);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None);

            Assert.True(result.IsUsable);
            Assert.Single(result.Contours);
            Assert.Empty(result.Issues);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("230\n0.7")]
    [InlineData("210\n0.000005\n220\n0\n230\n1")]
    [InlineData("30\n0.000005")]
    public async Task Geometry_out_of_the_plane_is_still_rejected(string extrudedField)
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        await File.WriteAllTextAsync(path, $"""
            0
            SECTION
            2
            ENTITIES
            0
            ELLIPSE
            10
            0
            20
            0
            11
            10
            21
            0
            40
            0.5
            {extrudedField}
            0
            ENDSEC
            0
            EOF
            """);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None);

            Assert.Empty(result.Contours);
            Assert.Contains(result.Issues, issue => issue.Code == "ART-ELLIPSE-3D");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Dxf_ellipse_and_separate_entities_keep_their_contour_boundaries()
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        await File.WriteAllTextAsync(path, """
            0
            SECTION
            2
            ENTITIES
            0
            LINE
            10
            0
            20
            0
            11
            10
            21
            0
            0
            ELLIPSE
            10
            20
            20
            30
            11
            10
            21
            0
            40
            0.5
            41
            0
            42
            1.5707963267948966
            0
            ENDSEC
            0
            EOF
            """);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None);

            Assert.True(result.IsUsable, string.Join(" | ", result.Issues.Select(issue => issue.Message)));
            Assert.Equal(2, result.Contours.Count);
            Assert.Equal(2, result.Contours[0].Count);
            Assert.True(result.Contours[1].Count >= 3);
            Assert.Equal(30, result.Contours[1][0].U.Value, 6);
            Assert.Equal(30, result.Contours[1][0].V.Value, 6);
            Assert.Equal(20, result.Contours[1][^1].U.Value, 6);
            Assert.Equal(35, result.Contours[1][^1].V.Value, 6);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Legacy_closed_polyline_is_converted_from_vertex_entities()
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        await File.WriteAllTextAsync(path, """
            0
            SECTION
            2
            ENTITIES
            0
            POLYLINE
            70
            1
            0
            VERTEX
            10
            1
            20
            2
            0
            VERTEX
            10
            3
            20
            4
            0
            VERTEX
            10
            5
            20
            6
            0
            SEQEND
            0
            ENDSEC
            0
            EOF
            """);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None);

            Assert.True(result.IsUsable, string.Join(" | ", result.Issues.Select(issue => $"{issue.Code}: {issue.Message}")));
            Assert.Equal(4, result.Points.Count);
            Assert.Equal(result.Points[0], result.Points[^1]);
            Assert.DoesNotContain(result.Issues, issue => issue.Code == "ART-POLYLINE-LEGACY");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Non_rational_spline_is_sampled_to_a_real_trajectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        await File.WriteAllTextAsync(path, """
            0
            SECTION
            2
            ENTITIES
            0
            SPLINE
            71
            2
            40
            0
            40
            0
            40
            0
            40
            1
            40
            1
            40
            1
            10
            0
            20
            0
            10
            10
            20
            10
            10
            20
            20
            0
            0
            ENDSEC
            0
            EOF
            """);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None);

            Assert.True(result.IsUsable, string.Join(" | ", result.Issues.Select(issue => $"{issue.Code}: {issue.Message}")));
            Assert.True(result.Points.Count >= 12);
            Assert.Equal(0, result.Points[0].U.Value, 6);
            Assert.Equal(0, result.Points[0].V.Value, 6);
            Assert.Equal(20, result.Points[^1].U.Value, 6);
            Assert.Equal(0, result.Points[^1].V.Value, 6);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Rational_spline_is_imported_with_the_requested_error_bound()
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        await File.WriteAllTextAsync(path, """
            0
            SECTION
            2
            ENTITIES
            0
            SPLINE
            71
            2
            40
            0
            40
            0
            40
            0
            40
            1
            40
            1
            40
            1
            10
            1
            20
            0
            41
            1
            10
            1
            20
            1
            41
            0.7071067811865476
            10
            0
            20
            1
            41
            1
            0
            ENDSEC
            0
            EOF
            """);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None, new ImportOptions(.002, 10_000));

            Assert.True(result.IsUsable, string.Join(" | ", result.Issues.Select(issue => $"{issue.Code}: {issue.Message}")));
            Assert.Single(result.Contours);
            Assert.DoesNotContain(result.Issues, issue => issue.Code == "ART-SPLINE-RATIONAL");
            Assert.All(result.Points, point => Assert.InRange(Math.Sqrt(point.U.Value * point.U.Value + point.V.Value * point.V.Value), .999999, 1.000001));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Full_multiplicity_spline_knot_creates_separate_import_contours()
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        await File.WriteAllTextAsync(path, """
            0
            SECTION
            2
            ENTITIES
            0
            SPLINE
            71
            2
            40
            0
            40
            0
            40
            0
            40
            1
            40
            1
            40
            1
            40
            2
            40
            2
            40
            2
            10
            0
            20
            0
            10
            1
            20
            0
            10
            1
            20
            1
            10
            5
            20
            5
            10
            6
            20
            5
            10
            6
            20
            6
            0
            ENDSEC
            0
            EOF
            """);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None, new ImportOptions(.01, 10_000));

            Assert.True(result.IsUsable, string.Join(" | ", result.Issues.Select(issue => $"{issue.Code}: {issue.Message}")));
            Assert.Equal(2, result.Contours.Count);
            Assert.Equal(1, result.Contours[0][^1].U.Value);
            Assert.Equal(1, result.Contours[0][^1].V.Value);
            Assert.Equal(5, result.Contours[1][0].U.Value);
            Assert.Equal(5, result.Contours[1][0].V.Value);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Spline_point_limit_is_reported_without_partial_contour()
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dxf");
        await File.WriteAllTextAsync(path, """
            0
            SECTION
            2
            ENTITIES
            0
            SPLINE
            71
            2
            40
            0
            40
            0
            40
            0
            40
            1
            40
            1
            40
            1
            10
            0
            20
            0
            10
            10
            20
            20
            10
            20
            20
            20
            0
            ENDSEC
            0
            EOF
            """);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None, new ImportOptions(.001, 2));

            Assert.Empty(result.Contours);
            Assert.Contains(result.Issues, issue => issue.Code == "ART-SPLINE-LIMIT");
        }
        finally
        {
            File.Delete(path);
        }
    }
}
