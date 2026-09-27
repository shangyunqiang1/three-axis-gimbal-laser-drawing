using System.IO;
using System.Text.Json;
using LaserDrawing.App;
using LaserDrawing.Domain;
using LaserDrawing.Persistence;

namespace LaserDrawing.Application.Tests;

public sealed class PaperSetupStoreTests
{
    /// <summary>随包默认目标周期（10 秒）对应的自动策略；领域策略基线 15 秒只用于缺少该字段的回落。</summary>
    private static XRoundTripAutoStrategy ShippedDefaultStrategy =>
        XRoundTripAutoStrategy.Default with { TargetPeriodSeconds = PaperSetupConfiguration.ShippedTargetPeriodSeconds };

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
            Assert.Contains("180.00", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Shipped_default_is_a_setup_the_operator_page_accepts()
    {
        Assert.True(PaperSetupConfiguration.TryParse(PaperSetupConfiguration.Default, out var setup, out var reciprocation));
        Assert.Equal(1000, setup.CorrectedDistance.Value);
        Assert.Equal(180, setup.Width.Value);
        Assert.Equal(230, setup.Height.Value);
        Assert.Equal(75, setup.CenterX.Value);
        Assert.Equal(-100, setup.VerticalOffsetZ.Value);
        // 随包默认：往返开启，范围 50～100 mm，新安装默认自动次数模式（手动次数保留为休眠默认值）。
        Assert.True(reciprocation.Enabled);
        Assert.Equal(50, reciprocation.MinX.Value);
        Assert.Equal(100, reciprocation.MaxX.Value);
        Assert.Equal(1, reciprocation.RoundTrips);
        Assert.Equal(XRoundTripCountMode.Auto, reciprocation.CountMode);
        // 随包界面默认周期（10 秒）与领域策略基线（15 秒，旧文件缺少该字段时的回落值）是两件事。
        Assert.Equal(ShippedDefaultStrategy, reciprocation.AutoStrategy);
    }

    [Fact]
    public void Default_seeds_automatic_count_mode_while_keeping_a_dormant_manual_count()
    {
        Assert.True(PaperSetupConfiguration.Default.XRoundTripCountAuto);
        Assert.Equal("1", PaperSetupConfiguration.Default.XRoundTrips);
        // 目标周期是自动模式的节奏偏好，随包默认 10 秒（2026-09-27 现场设定），操作员页可改并持久化。
        Assert.Equal("10", PaperSetupConfiguration.Default.XRoundTripTargetPeriod);
    }

    [Fact]
    public void Target_period_is_parsed_into_the_auto_strategy()
    {
        var configuration = PaperSetupConfiguration.Default with { XRoundTripTargetPeriod = "7.5" };
        Assert.True(PaperSetupConfiguration.TryParse(configuration, out _, out var reciprocation));
        Assert.Equal(7.5, reciprocation.AutoStrategy!.TargetPeriodSeconds, 6);

        // 手动模式下周期是休眠数值：越界不阻断；自动模式下必须可用，否则整份配置被拒绝。
        var manual = PaperSetupConfiguration.Default with { XRoundTripCountAuto = false, XRoundTripTargetPeriod = "0" };
        Assert.True(PaperSetupConfiguration.TryParse(manual, out _, out var manualReciprocation));
        Assert.Equal(XRoundTripCountMode.Manual, manualReciprocation.CountMode);
        Assert.Null(manualReciprocation.AutoStrategy);

        foreach (var invalid in new[] { "0", "abc", "3601", "-1" })
        {
            var auto = PaperSetupConfiguration.Default with { XRoundTripTargetPeriod = invalid };
            Assert.False(PaperSetupConfiguration.TryParse(auto, out _, out _), invalid);
        }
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
    public void Schema2_with_a_manual_count_migrates_into_manual_mode_and_keeps_the_value()
    {
        // 旧配置存在有效的手动次数：迁移为手动模式并保留数值，升级不悄悄改变既有演示。
        var path = Path.Combine(Path.GetTempPath(), $"paper-setup-{Guid.NewGuid():N}.json");
        var store = new PaperSetupStore(path, new InMemoryTextFileStore(path,
            "{\"SchemaVersion\":2,\"PaperDistance\":\"1000.00\",\"Width\":\"210.00\",\"Height\":\"297.00\",\"CenterX\":\"75.00\",\"VerticalOffset\":\"0.00\",\"XReciprocationEnabled\":true,\"XMinPosition\":\"40.00\",\"XMaxPosition\":\"90.00\",\"XRoundTrips\":\"3\"}"));

        var load = store.Load();

        Assert.Null(load.Error);
        Assert.Equal(PaperSetupConfiguration.CurrentSchemaVersion, load.Configuration.SchemaVersion);
        Assert.False(load.Configuration.XRoundTripCountAuto);
        Assert.Equal("3", load.Configuration.XRoundTrips);
        Assert.True(PaperSetupConfiguration.TryParse(load.Configuration, out _, out var reciprocation));
        Assert.Equal(XRoundTripCountMode.Manual, reciprocation.CountMode);
        Assert.Equal(3, reciprocation.RoundTrips);
    }

    [Fact]
    public void Schema2_without_a_count_field_migrates_into_automatic_mode()
    {
        // 缺少模式且无历史手动次数的配置补为自动；手动次数框补随包默认值以便切回手动。
        var path = Path.Combine(Path.GetTempPath(), $"paper-setup-{Guid.NewGuid():N}.json");
        var store = new PaperSetupStore(path, new InMemoryTextFileStore(path,
            "{\"SchemaVersion\":2,\"PaperDistance\":\"1000.00\",\"Width\":\"210.00\",\"Height\":\"297.00\",\"CenterX\":\"75.00\",\"VerticalOffset\":\"0.00\",\"XReciprocationEnabled\":true,\"XMinPosition\":\"40.00\",\"XMaxPosition\":\"90.00\"}"));

        var load = store.Load();

        Assert.Null(load.Error);
        Assert.True(load.Configuration.XRoundTripCountAuto);
        Assert.Equal("1", load.Configuration.XRoundTrips);
        Assert.True(PaperSetupConfiguration.TryParse(load.Configuration, out _, out var reciprocation));
        Assert.Equal(XRoundTripCountMode.Auto, reciprocation.CountMode);
        // 缺少目标周期的旧文件补随包默认周期（10 秒），不是领域策略基线。
        Assert.Equal(ShippedDefaultStrategy, reciprocation.AutoStrategy);
    }

    [Fact]
    public void Automatic_mode_tolerates_a_dormant_out_of_range_manual_count()
    {
        // 自动模式不使用手动次数：越界的手动数值保持休眠，不阻断加载与保存。
        var path = Path.Combine(Path.GetTempPath(), $"paper-setup-{Guid.NewGuid():N}.json");
        var fileStore = new InMemoryTextFileStore(path,
            "{\"SchemaVersion\":3,\"PaperDistance\":\"1000.00\",\"Width\":\"210.00\",\"Height\":\"297.00\",\"CenterX\":\"75.00\",\"VerticalOffset\":\"0.00\",\"XReciprocationEnabled\":true,\"XMinPosition\":\"50.00\",\"XMaxPosition\":\"100.00\",\"XRoundTrips\":\"0\",\"XRoundTripCountAuto\":true}");
        var store = new PaperSetupStore(path, fileStore);

        var load = store.Load();

        Assert.Null(load.Error);
        Assert.True(load.Configuration.XRoundTripCountAuto);
        Assert.Equal("0", load.Configuration.XRoundTrips);
        Assert.True(PaperSetupConfiguration.TryParse(load.Configuration, out _, out var reciprocation));
        Assert.Equal(XRoundTripCountMode.Auto, reciprocation.CountMode);
    }

    [Fact]
    public void Manual_mode_still_rejects_an_out_of_range_count()
    {
        var path = Path.Combine(Path.GetTempPath(), $"paper-setup-{Guid.NewGuid():N}.json");
        var store = new PaperSetupStore(path, new InMemoryTextFileStore(path,
            "{\"SchemaVersion\":3,\"PaperDistance\":\"1000.00\",\"Width\":\"210.00\",\"Height\":\"297.00\",\"CenterX\":\"75.00\",\"VerticalOffset\":\"0.00\",\"XReciprocationEnabled\":true,\"XMinPosition\":\"50.00\",\"XMaxPosition\":\"100.00\",\"XRoundTrips\":\"11\",\"XRoundTripCountAuto\":false}"));

        var load = store.Load();

        Assert.NotNull(load.Error);
        Assert.Equal(PaperSetupConfiguration.Default, load.Configuration);
    }

    [Fact]
    public void Disabled_reciprocation_tolerates_dormant_garbage_inputs()
    {
        // 关闭往返后全部往返字段休眠：垃圾范围/次数/周期不阻止加载与保存，重新开启后由预检校验现值。
        var path = Path.Combine(Path.GetTempPath(), $"paper-setup-{Guid.NewGuid():N}.json");
        var fileStore = new InMemoryTextFileStore(path,
            "{\"SchemaVersion\":3,\"PaperDistance\":\"1000.00\",\"Width\":\"210.00\",\"Height\":\"297.00\",\"CenterX\":\"75.00\",\"VerticalOffset\":\"0.00\",\"XReciprocationEnabled\":false,\"XMinPosition\":\"abc\",\"XMaxPosition\":\"\",\"XRoundTrips\":\"0\",\"XRoundTripTargetPeriod\":\"0\",\"XRoundTripCountAuto\":true}");
        var store = new PaperSetupStore(path, fileStore);

        var load = store.Load();

        Assert.Null(load.Error);
        Assert.False(load.Configuration.XReciprocationEnabled);
        Assert.Equal("abc", load.Configuration.XMinPosition);
        Assert.True(PaperSetupConfiguration.TryParse(load.Configuration, out _, out var reciprocation));
        Assert.False(reciprocation.Enabled);

        // 同一份休眠值可以原样保存（原子写回不因休眠字段失败）。
        store.Save(load.Configuration);
        Assert.Contains("abc", fileStore.Contents);
    }

    [Fact]
    public void Count_mode_round_trips_through_save_and_load()
    {
        var path = Path.Combine(Path.GetTempPath(), $"paper-setup-{Guid.NewGuid():N}.json");
        var store = new PaperSetupStore(path, new InMemoryTextFileStore(path, "{}"));

        store.Save(PaperSetupConfiguration.Default with { XRoundTripCountAuto = true, XRoundTrips = "2", XRoundTripTargetPeriod = "8" });
        var autoLoad = store.Load();
        Assert.Null(autoLoad.Error);
        Assert.True(autoLoad.Configuration.XRoundTripCountAuto);
        Assert.Equal("2", autoLoad.Configuration.XRoundTrips);
        Assert.Equal("8", autoLoad.Configuration.XRoundTripTargetPeriod);
        Assert.True(PaperSetupConfiguration.TryParse(autoLoad.Configuration, out _, out var autoReciprocation));
        Assert.Equal(8, autoReciprocation.AutoStrategy!.TargetPeriodSeconds, 6);

        store.Save(autoLoad.Configuration with { XRoundTripCountAuto = false });
        var manualLoad = store.Load();
        Assert.Null(manualLoad.Error);
        Assert.False(manualLoad.Configuration.XRoundTripCountAuto);
        Assert.Equal("2", manualLoad.Configuration.XRoundTrips);
        Assert.Equal("8", manualLoad.Configuration.XRoundTripTargetPeriod);
        Assert.True(PaperSetupConfiguration.TryParse(manualLoad.Configuration, out _, out var reciprocation));
        Assert.Equal(XRoundTripCountMode.Manual, reciprocation.CountMode);
        Assert.Equal(2, reciprocation.RoundTrips);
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
