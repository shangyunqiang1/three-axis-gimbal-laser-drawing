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
        Assert.True(PaperSetupConfiguration.TryParse(PaperSetupConfiguration.Default, out var setup, out var reciprocation));
        Assert.Equal(1000, setup.CorrectedDistance.Value);
        Assert.Equal(210, setup.Width.Value);
        Assert.Equal(297, setup.Height.Value);
        Assert.Equal(75, setup.CenterX.Value);
        // 随包默认：往返开启，范围 50～100 mm，N=1。
        Assert.True(reciprocation.Enabled);
        Assert.Equal(50, reciprocation.MinX.Value);
        Assert.Equal(100, reciprocation.MaxX.Value);
        Assert.Equal(1, reciprocation.RoundTrips);
    }

    [Fact]
    public void Round_trips_the_last_used_paper_entry()
    {
        var path = Path.Combine(Path.GetTempPath(), $"paper-setup-{Guid.NewGuid():N}.json");
        var store = new PaperSetupStore(path, new InMemoryTextFileStore(path, JsonSerializer.Serialize(PaperSetupConfiguration.Default)));

        store.Save(new PaperSetupConfiguration(PaperSetupConfiguration.CurrentSchemaVersion, "1200.00", "400.00", "300.00", "-20.00", "5.50",
            XReciprocationEnabled: true, XMinPosition: "40.00", XMaxPosition: "90.00", XRoundTrips: "3"));
        var load = store.Load();

        Assert.Null(load.Error);
        Assert.Equal("1200.00", load.Configuration.PaperDistance);
        Assert.Equal("400.00", load.Configuration.Width);
        Assert.Equal("300.00", load.Configuration.Height);
        Assert.Equal("-20.00", load.Configuration.CenterX);
        Assert.Equal("5.50", load.Configuration.VerticalOffset);
        Assert.True(load.Configuration.XReciprocationEnabled);
        Assert.Equal("40.00", load.Configuration.XMinPosition);
        Assert.Equal("90.00", load.Configuration.XMaxPosition);
        Assert.Equal("3", load.Configuration.XRoundTrips);
        Assert.True(PaperSetupConfiguration.TryParse(load.Configuration, out _, out var settings));
        Assert.Equal(3, settings.RoundTrips);
        Assert.Equal(40, settings.MinX.Value);
        Assert.Equal(90, settings.MaxX.Value);
    }

    [Fact]
    public void Migrates_an_old_schema1_file_by_filling_only_the_new_fields()
    {
        // 旧版文件没有往返字段：迁移补齐新字段默认值，其余保存值（包括非默认 Xc）原样保留，
        // 并在下次保存时以当前版本写回。
        var path = Path.Combine(Path.GetTempPath(), $"paper-setup-{Guid.NewGuid():N}.json");
        var store = new PaperSetupStore(path, new InMemoryTextFileStore(path,
            "{\"SchemaVersion\":1,\"PaperDistance\":\"1200.00\",\"Width\":\"400.00\",\"Height\":\"300.00\",\"CenterX\":\"80.00\",\"VerticalOffset\":\"5.50\"}"));

        var load = store.Load();

        Assert.Null(load.Error);
        Assert.Equal(PaperSetupConfiguration.CurrentSchemaVersion, load.Configuration.SchemaVersion);
        Assert.Equal("1200.00", load.Configuration.PaperDistance);
        Assert.Equal("80.00", load.Configuration.CenterX);
        Assert.Equal("5.50", load.Configuration.VerticalOffset);
        Assert.True(load.Configuration.XReciprocationEnabled);
        Assert.Equal("50.00", load.Configuration.XMinPosition);
        Assert.Equal("100.00", load.Configuration.XMaxPosition);
        Assert.Equal("1", load.Configuration.XRoundTrips);
        Assert.True(PaperSetupConfiguration.TryParse(load.Configuration, out _, out _));
    }

    [Fact]
    public void Migrated_file_normalizes_hand_edited_schema2_with_missing_fields()
    {
        var path = Path.Combine(Path.GetTempPath(), $"paper-setup-{Guid.NewGuid():N}.json");
        var store = new PaperSetupStore(path, new InMemoryTextFileStore(path,
            "{\"SchemaVersion\":2,\"PaperDistance\":\"1000.00\",\"Width\":\"210.00\",\"Height\":\"297.00\",\"CenterX\":\"75.00\",\"VerticalOffset\":\"0.00\",\"XMinPosition\":\"30\"}"));

        var load = store.Load();

        Assert.Null(load.Error);
        Assert.Equal("30", load.Configuration.XMinPosition);
        Assert.Equal("100.00", load.Configuration.XMaxPosition);
        Assert.Equal("1", load.Configuration.XRoundTrips);
        Assert.True(load.Configuration.XReciprocationEnabled);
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
            "{\"SchemaVersion\":1,\"PaperDistance\":\"1,000\",\"Width\":\"210.00\",\"Height\":\"297.00\",\"CenterX\":\"0.00\",\"VerticalOffset\":\"0.00\"}",
            // 往返字段非法（范围倒置 / 次数越界 / 非数字）同样不能进入界面。
            "{\"SchemaVersion\":2,\"PaperDistance\":\"1000.00\",\"Width\":\"210.00\",\"Height\":\"297.00\",\"CenterX\":\"75.00\",\"VerticalOffset\":\"0.00\",\"XReciprocationEnabled\":true,\"XMinPosition\":\"100.00\",\"XMaxPosition\":\"50.00\",\"XRoundTrips\":\"1\"}",
            "{\"SchemaVersion\":2,\"PaperDistance\":\"1000.00\",\"Width\":\"210.00\",\"Height\":\"297.00\",\"CenterX\":\"75.00\",\"VerticalOffset\":\"0.00\",\"XReciprocationEnabled\":true,\"XMinPosition\":\"50.00\",\"XMaxPosition\":\"100.00\",\"XRoundTrips\":\"0\"}",
            "{\"SchemaVersion\":2,\"PaperDistance\":\"1000.00\",\"Width\":\"210.00\",\"Height\":\"297.00\",\"CenterX\":\"75.00\",\"VerticalOffset\":\"0.00\",\"XReciprocationEnabled\":true,\"XMinPosition\":\"50.00\",\"XMaxPosition\":\"100.00\",\"XRoundTrips\":\"11\"}",
            "{\"SchemaVersion\":2,\"PaperDistance\":\"1000.00\",\"Width\":\"210.00\",\"Height\":\"297.00\",\"CenterX\":\"75.00\",\"VerticalOffset\":\"0.00\",\"XReciprocationEnabled\":true,\"XMinPosition\":\"abc\",\"XMaxPosition\":\"100.00\",\"XRoundTrips\":\"1\"}"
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
        Assert.Throws<InvalidOperationException>(() =>
            store.Save(new PaperSetupConfiguration(PaperSetupConfiguration.CurrentSchemaVersion, "1000.00", "210.00", "297.00", "75.00", "0.00",
                XReciprocationEnabled: true, XMinPosition: "120.00", XMaxPosition: "80.00", XRoundTrips: "1")));
        Assert.Equal(before, fileStore.Contents);
    }
}
