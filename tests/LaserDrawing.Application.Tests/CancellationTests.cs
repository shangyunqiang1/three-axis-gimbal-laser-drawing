using System.Collections;
using LaserDrawing.Domain;
using LaserDrawing.Import;

namespace LaserDrawing.Application.Tests;

public sealed class CancellationTests
{
    [Fact]
    public async Task Canceled_import_and_refinement_propagate_cancellation_instead_of_issues()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var importer = new ArtworkImportService();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => importer.ImportAsync("unused.dxf", cancellation.Token));
        var artwork = new ArtworkDocument("test", [], []) { Source = new("test", "0\nEOF\n") };
        Assert.ThrowsAny<OperationCanceledException>(() => importer.Retessellate(artwork, new(), cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => new ArtworkPlanningService().Prepare(artwork,
            new(new(1000), new(1000), new(400), new(400), new(0), new(0), "test"),
            new("test", 10, .2), new DemoKinematicsModel(TestLimits.Wide), xReciprocation: null,
            dynamicLimits: null, cancellation.Token));
    }

    [Fact]
    public void Cancellation_during_spline_input_processing_stops_without_partial_output()
    {
        using var cancellation = new CancellationTokenSource();
        var controls = new CancelOnRead(cancellation);
        Assert.ThrowsAny<OperationCanceledException>(() => SplineTessellator.Tessellate(
            controls, [0, 0, 0, 1, 1, 1], 2, null, .01, 1000, cancellation.Token));
        Assert.True(controls.Reads > 0);
    }

    private sealed class CancelOnRead(CancellationTokenSource cancellation) : IReadOnlyList<PaperPoint>
    {
        private readonly PaperPoint[] _points = [new(new(0), new(0)), new(new(1), new(2)), new(new(2), new(0))];
        public int Reads { get; private set; }
        public int Count => _points.Length;
        public PaperPoint this[int index]
        {
            get { Reads++; cancellation.Cancel(); return _points[index]; }
        }
        public IEnumerator<PaperPoint> GetEnumerator() => ((IEnumerable<PaperPoint>)_points).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
