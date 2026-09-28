using System.IO;
using LaserDrawing.Domain;
using LaserDrawing.Import;

namespace LaserDrawing.Application.Tests;

public sealed class CadSamplePlanningTests
{
    private static string SampleDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "LaserDrawing.sln")))
            directory = directory.Parent;
        var root = directory?.FullName ?? throw new DirectoryNotFoundException("Cannot locate LaserDrawing.sln.");
        return Path.Combine(root, "doc", "测试样例");
    }

    public static IEnumerable<object[]> Samples() => Directory.EnumerateFiles(SampleDirectory())
            .Where(path => Path.GetExtension(path) is ".dwg" or ".dxf")
            .OrderBy(path => path).SelectMany(path => new[] { "fixed", "manual", "auto" }
                .Select(mode => new object[] { Path.GetFileName(path), mode }));

    [Theory]
    [MemberData(nameof(Samples))]
    public async Task Imported_sample_plans_with_curve_lead_in_and_x_motion(string fileName, string mode)
    {
        var path = Path.Combine(SampleDirectory(), fileName);
        var artwork = await new ArtworkImportService().ImportAsync(path, CancellationToken.None);
        Assert.True(artwork.IsUsable, string.Join("; ", artwork.Issues.Select(issue => issue.Message)));
        var setup = new PaperSetup(new(1000), new(65), new(180), new(240), new(75), new(0), "samples");
        var limits = new SoftLimits(new(-2), new(150), new(-38), new(38), new(-25), new(25));
        var model = new CalibratedKinematicsModel(new("samples", SchemaVersion: 2, LaserOffsetZ: 55), limits);
        var recipe = new Recipe("samples", 200, .2) { RapidApproachDistanceMm = 5 };
        var settings = new XReciprocationSettings(mode != "fixed", new(50), new(100), 1,
            CountMode: mode == "auto" ? XRoundTripCountMode.Auto : XRoundTripCountMode.Manual,
            AutoStrategy: XRoundTripAutoStrategy.Default);
        var prepared = new ArtworkPlanningService().Prepare(artwork, setup, recipe, model, settings);

        Assert.True(double.IsFinite(prepared.Plan.EffectiveDrawingSeconds));
        Assert.True(prepared.Plan.EffectiveDrawingSeconds > 0);
        var expected = ContourDeduplication.RemoveRepeatedDrawing(prepared.Layout.Contours);
        Assert.Equal(expected.Count, prepared.Plan.ExecutionContours.Count);
        Assert.InRange(Math.Abs(Length(expected) - Length(prepared.Plan.ExecutionContours)), 0, 1e-5);
        var commands = prepared.Plan.Blocks.SelectMany(block => block.Commands).ToArray();
        Assert.Contains(commands, command => command.IsLeadIn && command.Laser == LaserGate.Off);
        Assert.Contains(commands, command => command.Laser == LaserGate.On);
        Assert.All(commands, command => Assert.True(limits.Contains(command.Target)));
        Assert.All(commands.Where(command => command.SpeedProfile is not null), command =>
        {
            Assert.True(double.IsFinite(command.SpeedProfile!.CruiseSpeed));
            Assert.True(command.SpeedProfile.CruiseSpeed > 0);
        });
    }

    private static double Length(IReadOnlyList<IReadOnlyList<PaperPoint>> contours) =>
        contours.Sum(contour => contour.Zip(contour.Skip(1), (start, end) =>
            PlanePoint.From(start).DistanceTo(PlanePoint.From(end))).Sum());
}
