using LaserDrawing.Application;
using System.Text.Json;

namespace LaserDrawing.App;

public sealed record RecipeConfiguration(int SchemaVersion, string SelectedRecipeName, IReadOnlyList<RecipeCard> Recipes,
    bool PrioritizeDrawingSpeed = false,
    bool PreserveCorners = false,
    bool LocalDynamicSlowdown = false)
{
    public static RecipeConfiguration Default { get; } = new(
        1,
        "演示",
        [
            new RecipeCard("演示", "demo-v1", "120.00", "0.20", "700.00", CurveSpeed: "120.00", RapidSpeed: "300.00", StandbySpeed: "300.00", RapidApproachDistance: "5.00"),
            new RecipeCard("精细", "precision-v1", "80.00", "0.10", "500.00", CurveSpeed: "80.00", RapidSpeed: "200.00", StandbySpeed: "200.00", RapidApproachDistance: "5.00"),
            new RecipeCard("快速", "fast-v1", "180.00", "0.35", "1000.00", CurveSpeed: "180.00", RapidSpeed: "400.00", StandbySpeed: "400.00", RapidApproachDistance: "5.00")
        ]);
}

public interface IRecipeConfigurationStore
{
    string Path { get; }
    RecipeConfiguration Load();
    void Save(RecipeConfiguration configuration);
}

public sealed class RecipeConfigurationStore(string path, ITextFileStore textFileStore) : IRecipeConfigurationStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string Path { get; } = System.IO.Path.GetFullPath(path);

    public RecipeConfiguration Load()
    {
        if (!textFileStore.Exists(Path))
        {
            Save(RecipeConfiguration.Default);
            return RecipeConfiguration.Default;
        }

        var configuration = JsonSerializer.Deserialize<RecipeConfiguration>(textFileStore.ReadAllText(Path), JsonOptions)
            ?? throw new InvalidOperationException("配方配置文件为空或无效。");
        return Validate(configuration);
    }

    public void Save(RecipeConfiguration configuration)
    {
        var valid = Validate(configuration);
        textFileStore.WriteAllTextAtomically(Path, JsonSerializer.Serialize(valid, JsonOptions));
    }

    private static RecipeConfiguration Validate(RecipeConfiguration configuration)
    {
        if (configuration.SchemaVersion != 1) throw new InvalidOperationException("不支持的配方配置版本。");
        var recipes = configuration.Recipes ?? [];
        var expected = RecipeConfiguration.Default.Recipes.Select(recipe => recipe.Name).ToArray();
        if (recipes.Count != expected.Length || recipes.Select(recipe => recipe.Name).OrderBy(name => name).SequenceEqual(expected.OrderBy(name => name)) is false)
            throw new InvalidOperationException("配方配置必须包含演示、精细和快速三种配方。");
        if (recipes.Any(recipe => string.IsNullOrWhiteSpace(recipe.Version)))
            throw new InvalidOperationException("每种配方都需要版本号。");
        return configuration with { Recipes = recipes.ToArray() };
    }
}
