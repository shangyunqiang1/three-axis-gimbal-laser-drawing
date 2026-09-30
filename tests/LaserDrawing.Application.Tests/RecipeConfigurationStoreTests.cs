using System.Text.Json;
using LaserDrawing.App;

namespace LaserDrawing.Application.Tests;

/// <summary>
/// 内置配方是唯一的「演示」配方，其数值即当前现场设定（画直线 200、画曲线 100、空走 500、待机 200、
/// 加减速 1000、向心上限 1000、容差 0.20、空走过渡 10、最大线段 1、尖角保真最小直线 0、两直线转角 20～180°）；
/// 绘图选项按现场勾选状态：尖角保真、曲线保真、直线／曲线切换零速与局部降速开启，X 往返自动调整关闭。
/// </summary>
public class RecipeConfigurationStoreTests
{
    [Fact]
    public void Builtin_recipe_carries_the_current_field_settings()
    {
        var recipe = Assert.Single(RecipeConfiguration.Default.Recipes);

        Assert.Equal("演示", recipe.Name);
        Assert.Equal("200.00", recipe.DrawingSpeed);
        Assert.Equal("0.20", recipe.SegmentTolerance);
        Assert.Equal("1000.00", recipe.CornerAcceleration);
        Assert.Equal("1", recipe.MaxSegmentLength);
        Assert.Equal("1000.00", recipe.CurveCentripetalAcceleration);
        Assert.Equal("100.00", recipe.CurveSpeed);
        Assert.Equal("500.00", recipe.RapidSpeed);
        Assert.Equal("200.00", recipe.StandbySpeed);
        Assert.Equal("10.00", recipe.RapidApproachDistance);
        Assert.Equal("0.00", recipe.CornerFidelityMinLineLength);
        Assert.Equal("20.00", recipe.CornerStopMinAngle);
        Assert.Equal("180.00", recipe.CornerStopMaxAngle);
        Assert.Equal("5.00", recipe.CurveJoinStopMinAngle);
        Assert.Equal("180.00", recipe.CurveJoinStopMaxAngle);
        Assert.False(RecipeConfiguration.Default.PrioritizeDrawingSpeed);
        Assert.True(RecipeConfiguration.Default.PreserveCorners);
        Assert.True(RecipeConfiguration.Default.PreserveCurves);
        Assert.True(RecipeConfiguration.Default.StopAtLineCurveTransition);
        Assert.True(RecipeConfiguration.Default.LocalDynamicSlowdown);
    }

    [Fact]
    public void Outdated_three_recipe_file_is_replaced_by_the_builtin_recipe_instead_of_failing_startup()
    {
        // 旧版本写下的「演示/精细/快速」文件：升级后必须能启动，按内置配方重写而不是抛错。
        var outdated = new RecipeConfiguration(1, "精细",
        [
            new RecipeCard("演示", "demo-v1", "120.00", "0.20", "700.00"),
            new RecipeCard("精细", "precision-v1", "80.00", "0.10", "500.00"),
            new RecipeCard("快速", "fast-v1", "180.00", "0.35", "1000.00")
        ]);
        var path = System.IO.Path.GetFullPath("recipes-outdated-test.json");
        var files = new InMemoryTextFileStore(path, JsonSerializer.Serialize(outdated));
        var store = new RecipeConfigurationStore(path, files);

        var loaded = store.Load();

        Assert.Equal("演示", loaded.SelectedRecipeName);
        Assert.Same(RecipeConfiguration.Default.Recipes[0], Assert.Single(loaded.Recipes));
        // 文件也被重写：下次启动不必再自愈，现场看到的 recipes.json 与实际生效一致。
        Assert.Equal(RecipeConfiguration.Default.Recipes[0],
            Assert.Single(JsonSerializer.Deserialize<RecipeConfiguration>(files.Contents)!.Recipes));
    }

    [Fact]
    public void Corrupt_file_is_replaced_by_the_builtin_recipe_instead_of_failing_startup()
    {
        var path = System.IO.Path.GetFullPath("recipes-corrupt-test.json");
        var files = new InMemoryTextFileStore(path, "{ not json");
        var store = new RecipeConfigurationStore(path, files);

        var loaded = store.Load();

        Assert.Equal(RecipeConfiguration.Default.Recipes[0], Assert.Single(loaded.Recipes));
        Assert.Equal(RecipeConfiguration.Default.Recipes[0],
            Assert.Single(JsonSerializer.Deserialize<RecipeConfiguration>(files.Contents)!.Recipes));
    }

    [Fact]
    public void Edits_to_the_builtin_recipe_survive_a_round_trip()
    {
        var path = System.IO.Path.GetFullPath("recipes-roundtrip-test.json");
        var files = new InMemoryTextFileStore(path, JsonSerializer.Serialize(RecipeConfiguration.Default));
        var store = new RecipeConfigurationStore(path, files);
        var edited = RecipeConfiguration.Default with
        {
            Recipes = [RecipeConfiguration.Default.Recipes[0] with { DrawingSpeed = "95.50", MaxSegmentLength = "4.00" }]
        };

        store.Save(edited);
        var loaded = store.Load();

        var recipe = Assert.Single(loaded.Recipes);
        Assert.Equal("95.50", recipe.DrawingSpeed);
        Assert.Equal("4.00", recipe.MaxSegmentLength);
    }
}
