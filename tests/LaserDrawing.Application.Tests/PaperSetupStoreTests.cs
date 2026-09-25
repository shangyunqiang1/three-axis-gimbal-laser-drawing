using System.IO;
using System.Text.Json;
using LaserDrawing.App;
using LaserDrawing.Persistence;

namespace LaserDrawing.Application.Tests;

public sealed class PaperSetupStoreTests
{
    [Fact]
    public void First_run_writes_the_shipped_default_and_returns_it()
    {
        var path = Path.Combine(Path.GetTempPath(), $"paper-setup-{Guid.NewGuid():N}.json");
        try
        {
            var store = new PaperSetupStore(path, new FileTextStore());

            var load = store.Load();

            Assert.Null(load.Error);
            Assert.Equal(PaperSetupConfiguration.Default, load.Configuration);
            // The file appears on the first run, so the shipped values can be inspected and corrected on site.
            Assert.Contains("210.00", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Shipped_default_is_a_setup_the_operator_page_accepts()
    {
        Assert.True(PaperSetupConfiguration.TryParse(PaperSetupConfiguration.Default, out var setup));
        Assert.Equal(1000, setup.CorrectedDistance.Value);
        Assert.Equal(210, setup.Width.Value);
        Assert.Equal(297, setup.Height.Value);
        Assert.Equal(75, setup.CenterX.Value);
    }

    [Fact]
    public void Round_trips_the_last_used_paper_entry()
    {
        var path = Path.Combine(Path.GetTempPath(), $"paper-setup-{Guid.NewGuid():N}.json");
        var store = new PaperSetupStore(path, new InMemoryTextFileStore(path, JsonSerializer.Serialize(PaperSetupConfiguration.Default)));

        store.Save(new PaperSetupConfiguration(PaperSetupConfiguration.CurrentSchemaVersion, "1200.00", "400.00", "300.00", "-20.00", "5.50"));
        var load = store.Load();

        Assert.Null(load.Error);
        Assert.Equal("1200.00", load.Configuration.PaperDistance);
        Assert.Equal("400.00", load.Configuration.Width);
        Assert.Equal("300.00", load.Configuration.Height);
        Assert.Equal("-20.00", load.Configuration.CenterX);
        Assert.Equal("5.50", load.Configuration.VerticalOffset);
    }

    [Fact]
    public void Reports_a_damaged_or_out_of_range_file_instead_of_blocking_startup()
    {
        foreach (var contents in new[]
        {
            "{ not json",
            "{\"SchemaVersion\":99,\"PaperDistance\":\"1000.00\",\"Width\":\"210.00\",\"Height\":\"297.00\",\"CenterX\":\"75.00\",\"VerticalOffset\":\"0.00\"}",
            "{\"SchemaVersion\":1,\"PaperDistance\":\"200.00\",\"Width\":\"210.00\",\"Height\":\"297.00\",\"CenterX\":\"75.00\",\"VerticalOffset\":\"0.00\"}",
            "{\"SchemaVersion\":1,\"PaperDistance\":\"1000.00\",\"Width\":\"0.00\",\"Height\":\"297.00\",\"CenterX\":\"75.00\",\"VerticalOffset\":\"0.00\"}",
            "{\"SchemaVersion\":1,\"PaperDistance\":\"1000.00\",\"Width\":\"210.00\",\"Height\":\"297.00\",\"CenterX\":\"80.00\",\"VerticalOffset\":\"0.00\"}",
            "{\"SchemaVersion\":1,\"PaperDistance\":\"1,000\",\"Width\":\"210.00\",\"Height\":\"297.00\",\"CenterX\":\"0.00\",\"VerticalOffset\":\"0.00\"}"
        })
        {
            var path = Path.Combine(Path.GetTempPath(), $"paper-setup-{Guid.NewGuid():N}.json");
            var store = new PaperSetupStore(path, new InMemoryTextFileStore(path, contents));

            var load = store.Load();

            Assert.Equal(PaperSetupConfiguration.Default, load.Configuration);
            Assert.Contains("纸面参数读取失败", load.Error);
        }
    }

    [Fact]
    public void Refuses_to_store_an_unusable_setup()
    {
        var path = Path.Combine(Path.GetTempPath(), $"paper-setup-{Guid.NewGuid():N}.json");
        var fileStore = new InMemoryTextFileStore(path, JsonSerializer.Serialize(PaperSetupConfiguration.Default));
        var store = new PaperSetupStore(path, fileStore);
        var before = fileStore.Contents;

        Assert.Throws<InvalidOperationException>(() =>
            store.Save(new PaperSetupConfiguration(PaperSetupConfiguration.CurrentSchemaVersion, "1000.00", "210.00", "297.00", "75.00", "1,5")));
        Assert.Equal(before, fileStore.Contents);
    }
}
