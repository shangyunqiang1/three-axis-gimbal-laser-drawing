using LaserDrawing.App;
using LaserDrawing.Domain;

namespace LaserDrawing.Application.Tests;

public sealed class ArtworkPreviewTests
{
    [Fact]
    public void Submillimeter_artwork_fills_the_thumbnail_without_changing_aspect_ratio()
    {
        var card = new PatternCard("tiny", "tiny", "test",
        [
            [
                new(new(2730.438), new(1663.026)),
                new(new(2730.496), new(1663.026)),
                new(new(2730.496), new(1663.097)),
                new(new(2730.438), new(1663.097))
            ]
        ]);

        var bounds = card.ThumbnailGeometry.Bounds;
        Assert.InRange(bounds.Width, 32, 34);
        Assert.InRange(bounds.Height, 39, 41);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void One_dimensional_artwork_uses_the_nonzero_dimension(bool vertical)
    {
        var points = vertical
            ? new PaperPoint[] { new(new(2730.438), new(1663.026)), new(new(2730.438), new(1663.097)) }
            : [new(new(2730.438), new(1663.026)), new(new(2730.496), new(1663.026))];
        var card = new PatternCard("line", "line", "test", [points]);

        var bounds = card.ThumbnailGeometry.Bounds;
        Assert.InRange(vertical ? bounds.Height : bounds.Width, vertical ? 39 : 35, vertical ? 41 : 37);
        Assert.Equal(0, vertical ? bounds.Width : bounds.Height);
    }
}
