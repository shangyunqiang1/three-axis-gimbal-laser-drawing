using System.IO;
using LaserDrawing.Domain;
using LaserDrawing.Import;

namespace LaserDrawing.Application.Tests;

public sealed class ArtworkPlanningServiceTests
{
    private static readonly PaperSetup Setup = new(new(1000), new(1000), new(400), new(400), new(0), new(0), "test");
    private static readonly IKinematicsModel Model = new DemoKinematicsModel(TestLimits.Wide);
    private const string Circle = "0\nSECTION\n2\nENTITIES\n0\nCIRCLE\n10\n0\n20\n0\n40\n0.1\n0\nENDSEC\n0\nEOF\n";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Corner_fidelity_keeps_imported_circle_samples_continuous(bool reciprocate)
    {
        var artwork = await Import(Circle);
        var setup = new PaperSetup(new(1000), new(0), new(210), new(297), new(75), new(0), "circle");
        var model = new CalibratedKinematicsModel(new("circle", SchemaVersion: 2, LaserOffsetZ: 55), TestLimits.Wide);
        var recipe = new Recipe("circle", 200, .2, CornerAccelerationMmPerSecondSquared: 3000, MaxSegmentLengthMm: 2)
            { RapidApproachDistanceMm = 0 };
        var settings = new XReciprocationSettings(reciprocate, new(50), new(100), 1);
        var limits = new AxisDynamicLimits(575, 1000, 180, 360, 180, 360);
        var service = new ArtworkPlanningService();
        var original = service.Prepare(artwork, setup, recipe, model, settings, limits);
        var cached = new ArtworkDocument(artwork.SourceName,
            artwork.Contours.Select(c => (IReadOnlyList<PaperPoint>)c.Select(p => p with { IsCurveSample = false }).ToArray()).ToArray(),
            artwork.Issues) { Source = artwork.Source, TessellationOptions = artwork.TessellationOptions };
        var preserved = service.Prepare(cached, setup, recipe with { PreserveCorners = true }, model, settings, limits);
        Assert.Contains(preserved.Layout.Contours.SelectMany(c => c), p => p.IsCurveSample);
        Assert.All(preserved.Layout.Contours.Single().Skip(1), p =>
            Assert.Equal(.1 * preserved.Layout.Scale, p.IncomingCurveRadiusMm!.Value, 10));
        var drawing = preserved.Plan.Blocks.SelectMany(b => b.Commands).Where(c => c.Laser == LaserGate.On)
            .Select(c => c.SpeedProfile!).ToArray();
        Assert.All(drawing.SkipLast(1), p => Assert.True(p.EndSpeed > 0));
        Assert.All(drawing.Skip(1), p => Assert.True(p.StartSpeed > 0));
        Assert.Equal(0, drawing[0].StartSpeed);
        Assert.Equal(0, drawing[^1].EndSpeed);
        Assert.Equal(original.Plan.EffectiveDrawingSeconds, preserved.Plan.EffectiveDrawingSeconds, 7);
    }

    [Fact]
    public async Task Enlarged_curve_and_axis_path_share_the_requested_paper_error_budget()
    {
        var artwork = await Import(Circle);
        var prepared = new ArtworkPlanningService().Prepare(artwork, Setup, new("test", 20, .2), Model);
        var provenance = Assert.IsType<ArtworkPlanProvenance>(prepared.Plan.ArtworkProvenance);
        Assert.True(prepared.Artwork.Points.Count > artwork.Points.Count);
        Assert.True(provenance.LayoutScale > 1000);
        Assert.InRange(provenance.CadErrorBoundMm, 0, .1);
        Assert.Equal(.2, provenance.CadErrorBoundMm + provenance.ProjectionToleranceMm, 12);
        Assert.Equal(artwork.Source!.Sha256, provenance.SourceSha256);

        var points = prepared.Artwork.Points;
        var centerU = (points.Min(p => p.U.Value) + points.Max(p => p.U.Value)) / 2;
        var centerV = (points.Min(p => p.V.Value) + points.Max(p => p.V.Value)) / 2;
        var commands = prepared.Plan.Blocks.SelectMany(b => b.Commands).ToArray();
        var segments = commands.Zip(commands.Skip(1)).Where(pair => pair.Second.Laser == LaserGate.On)
            .Select(pair => (Model.Forward(pair.First.Target).Value!, Model.Forward(pair.Second.Target).Value!)).ToArray();
        for (var i = 0; i < 4000; i++)
        {
            var angle = 2 * Math.PI * i / 4000;
            var exact = new PaperPoint(new((.1 * Math.Cos(angle) - centerU) * prepared.Layout.Scale),
                new((.1 * Math.Sin(angle) - centerV) * prepared.Layout.Scale));
            Assert.InRange(segments.Min(segment => Distance(exact, segment.Item1, segment.Item2)), 0, .2 + 1e-8);
        }
    }

    [Fact]
    public async Task Import_planning_carries_laser_gate_delays_into_the_plan()
    {
        // 导入图形与内置图形共用同一规划输入：等待参数随配方进入计划，不允许遗漏的规划分支。
        var artwork = await Import(Circle);
        var prepared = new ArtworkPlanningService().Prepare(artwork, Setup,
            new("test", 20, .2, LaserOnDelayMs: 5, LaserOffDelayMs: 8) { RapidApproachDistanceMm = 0 }, Model);

        Assert.Equal(new LaserGateTiming(5, 8), prepared.Plan.LaserTiming);
        var blocks = prepared.Plan.Blocks;
        Assert.All(blocks, block =>
        {
            var currentGate = LaserGate.Off;
            foreach (var command in block.Commands)
            {
                if (command.Laser == currentGate) continue;
                Assert.Equal(command.Laser == LaserGate.On ? 5 : 8, command.GateDelayMs);
                currentGate = command.Laser;
            }
        });
    }

    [Fact]
    public async Task Refinement_uses_captured_source_after_file_is_replaced_and_deleted()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".dxf");
        try
        {
            await File.WriteAllTextAsync(path, Circle);
            var importer = new ArtworkImportService();
            var original = await importer.ImportAsync(path, CancellationToken.None);
            await File.WriteAllTextAsync(path, "invalid replacement");
            var first = importer.Retessellate(original, new(.001));
            File.Delete(path);
            var second = importer.Retessellate(original, new(.001));
            Assert.True(first.IsUsable);
            Assert.Equal(first.Points, second.Points);
            Assert.Same(original.Source, first.Source);
            Assert.True(first.Points.Count > original.Points.Count);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Tightening_tolerance_refines_geometry_and_changes_plan_identity()
    {
        var artwork = await Import(Circle);
        var service = new ArtworkPlanningService();
        var coarse = service.Prepare(artwork, Setup, new("test", 20, 1), Model);
        var fine = service.Prepare(artwork, Setup, new("test", 20, .2), Model);
        Assert.True(fine.Artwork.Points.Count > coarse.Artwork.Points.Count);
        Assert.NotEqual(coarse.Plan.Hash, fine.Plan.Hash);
        var sameGeometryDifferentSource = await Import(Circle.Replace("0\nCIRCLE", "999\nsource annotation\n0\nCIRCLE"));
        var differentSource = service.Prepare(sameGeometryDifferentSource, Setup, new("test", 20, .2), Model);
        Assert.NotEqual(fine.Plan.Hash, differentSource.Plan.Hash);
    }

    [Fact]
    public async Task Refinement_cannot_silently_drop_a_curve_that_exceeds_point_limit()
    {
        var artwork = await Import(Circle.Replace("0\nENDSEC", "0\nLINE\n10\n0\n20\n0\n11\n0.1\n21\n0\n0\nENDSEC"), new(.05, 10));
        Assert.Equal(2, artwork.Contours.Count);
        Assert.Throws<InvalidOperationException>(() => new ArtworkPlanningService().Prepare(artwork, Setup, new("test", 20, .01), Model));
    }

    [Fact]
    public async Task Retessellation_result_without_tessellation_options_fails_with_a_contract_error()
    {
        var artwork = await Import(Circle);
        var exception = Assert.Throws<InvalidOperationException>(() =>
            new ArtworkPlanningService(new MissingOptionsRetessellator()).Prepare(artwork, Setup, new("test", 20, .2), Model));

        Assert.Contains("曲线离散参数", exception.Message);
    }

    [Fact]
    public void Exact_polyline_preserves_full_projection_budget()
    {
        var artwork = new ArtworkDocument("line", [[new(new(0), new(0)), new(new(1), new(1))]], []);
        var prepared = new ArtworkPlanningService().Prepare(artwork, Setup, new("test", 20, .2), Model);
        Assert.Equal(0, prepared.Plan.ArtworkProvenance!.CadErrorBoundMm);
        Assert.Equal(.2, prepared.Plan.ArtworkProvenance.ProjectionToleranceMm);
        Assert.Equal(400, prepared.Layout.Scale);
    }

    [Fact]
    public async Task Imported_straight_line_is_subdivided_in_paper_units_and_length_changes_plan_identity()
    {
        var artwork = await Import("0\nSECTION\n2\nENTITIES\n0\nLINE\n10\n0\n20\n0\n11\n10\n21\n0\n0\nENDSEC\n0\nEOF\n");
        var service = new ArtworkPlanningService();
        var coarse = service.Prepare(artwork, Setup, new("test", 20, .2, MaxSegmentLengthMm: 10), Model);
        var fine = service.Prepare(artwork, Setup, new("test", 20, .2, MaxSegmentLengthMm: 5), Model);
        Assert.True(fine.Plan.ExecutionPointCount > coarse.Plan.ExecutionPointCount);
        Assert.NotEqual(coarse.Plan.Hash, fine.Plan.Hash);
        var points = Assert.Single(fine.Plan.ExecutionContours);
        Assert.Equal(fine.Layout.Contours[0][0], points[0]);
        Assert.Equal(fine.Layout.Contours[0][^1], points[^1]);
        foreach (var pair in points.Zip(points.Skip(1)))
            Assert.InRange(Math.Sqrt(Math.Pow(pair.Second.U.Value - pair.First.U.Value, 2) +
                Math.Pow(pair.Second.V.Value - pair.First.V.Value, 2)), 0, 5 + 1e-9);
    }

    [Fact]
    public void Auto_count_mode_flows_through_import_planning_without_requiring_dynamic_options()
    {
        // 导入规划与内置图形共用同一规划输入：自动模式随 XReciprocationSettings 进入规划，
        // 选定候选计划被冻结返回；动态参数缺失时自动模式明确阻断。
        var setup = new PaperSetup(new(1000), new(0), new(800), new(600), new(75), new(0), "structure-v1");
        var model = new CalibratedKinematicsModel(new("recip-test-v1", SchemaVersion: 2, LaserOffsetZ: 55),
            new SoftLimits(new(-100), new(200), new(-60), new(60), new(-40), new(40)));
        var artwork = new ArtworkDocument("line", [[new PaperPoint(new(-200), new(0)), new PaperPoint(new(400), new(0))]], []);
        var settings = new XReciprocationSettings(true, new(50), new(100), 1,
            CountMode: XRoundTripCountMode.Auto, AutoStrategy: XRoundTripAutoStrategy.Default);
        var limits = new AxisDynamicLimits(5000, 5000, 180, 360, 180, 360);
        var recipe = new Recipe("test", 100, .2, MaxSegmentLengthMm: 50);

        var prepared = new ArtworkPlanningService().Prepare(artwork, setup, recipe, model, settings, limits);

        Assert.NotNull(prepared.Plan.AutoSelection);
        Assert.Equal(1, prepared.Plan.XReciprocation!.RoundTrips);
        Assert.Equal(XRoundTripCountMode.Auto, prepared.Plan.XReciprocation.Mode);
        Assert.Equal(1, prepared.Plan.AutoSelection!.InitialCandidate);
        Assert.True(prepared.Plan.EffectiveDrawingSeconds > 0);

        var withoutLimits = new ArtworkPlanningService().Prepare(artwork, setup, recipe, model, settings, null);
        Assert.Equal(1, withoutLimits.Plan.XReciprocation!.RoundTrips);
        Assert.Throws<PlanningException>(() => new ArtworkPlanningService().Prepare(artwork, setup, recipe, model,
            settings with { LocalDynamicSlowdown = true }, null));
    }

    private static async Task<ArtworkDocument> Import(string text, ImportOptions? options = null)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".dxf");
        try
        {
            await File.WriteAllTextAsync(path, text);
            return await new ArtworkImportService().ImportAsync(path, CancellationToken.None, options);
        }
        finally { File.Delete(path); }
    }

    private static double Distance(PaperPoint p, PaperPoint a, PaperPoint b)
    {
        var dx = b.U.Value - a.U.Value;
        var dy = b.V.Value - a.V.Value;
        var t = Math.Clamp(((p.U.Value - a.U.Value) * dx + (p.V.Value - a.V.Value) * dy) / (dx * dx + dy * dy), 0, 1);
        return Math.Sqrt(Math.Pow(p.U.Value - a.U.Value - t * dx, 2) + Math.Pow(p.V.Value - a.V.Value - t * dy, 2));
    }

    private sealed class MissingOptionsRetessellator : IArtworkRetessellator
    {
        public ArtworkDocument Retessellate(ArtworkDocument artwork, ImportOptions options, CancellationToken cancellationToken = default) =>
            new(artwork.SourceName, artwork.Contours, artwork.Issues) { Source = artwork.Source };
    }
}
