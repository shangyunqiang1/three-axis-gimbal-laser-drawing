using System;
using System.IO;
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
    public async Task Dwg_is_rejected_until_an_approved_adapter_is_installed()
    {
        var path = Path.Combine(Path.GetTempPath(), $"laser-drawing-{Guid.NewGuid():N}.dwg");
        await File.WriteAllBytesAsync(path, []);
        try
        {
            var result = await new ArtworkImportService().ImportAsync(path, CancellationToken.None);

            Assert.False(result.IsUsable);
            Assert.Contains(result.Issues, issue => issue.Code == "ART-DWG-REQUIRES-ADAPTER");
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
            Assert.True(result.Contours[1].Count >= 12);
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
}
