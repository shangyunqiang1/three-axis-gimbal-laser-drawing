using LaserDrawing.Application;
using System.Text.Json;

namespace LaserDrawing.App;

public sealed record RecipeConfiguration(int SchemaVersion, string SelectedRecipeName, IReadOnlyList<RecipeCard> Recipes,
    bool PrioritizeDrawingSpeed = false,
    bool PreserveCorners = false,
    bool LocalDynamicSlowdown = false)
{
    /// <summary>
    /// 曲线保真开关。可空是刻意的：旧 recipes.json 没有该字段时按旧 <see cref="PreserveCorners"/> 推导，
    /// 保持旧文件里向心限速的开关意图（旧实现把向心率引在尖角保真上）；新安装显式开启。
    /// 首次正常保存即写入显式布尔值，之后往返不变。
    /// </summary>
    public bool? PreserveCurves { get; init; }

    /// <summary>
    /// 「直线／曲线切换零速」开关。旧配置缺字段时按 false 处理（升级不悄悄增加停点）；
    /// 新安装随包默认开启（2026-09-30 现场设定，见 <see cref="Default"/>）。该选项独立于两个保真开关。
    /// </summary>
    public bool StopAtLineCurveTransition { get; init; }

    /// <summary>生效的曲线保真开关：字段缺失时按旧尖角保真推导，保证旧文件的向心限速意图不丢。</summary>
    public bool EffectivePreserveCurves => PreserveCurves ?? PreserveCorners;

    /// <summary>
    /// 内置配方：现场只使用「演示」一种，其数值即现场调试运行的当前设定（2026-09-30 复核）
    /// （画直线 200、画曲线 100、空走 500、待机 200、加减速 1000、向心上限 1000、容差 0.20、空走过渡 10、
    /// 最大线段 1、尖角保真最小直线 0、两直线转角 20～180°、两曲线接缝 5～180°）。只用于首次运行与旧文件自愈：
    /// 现场每次保存都会覆盖 recipes.json，此后开机取的都是文件里的值。
    /// 最大线段长度回到 1 mm（2026-09-30）：0.2.2 起流式补给批量下发一次事务携带多行指令，
    /// 1 mm 的指令密度可保障吞吐；预检另有补给密度守卫，超限图案会在预检阶段提示增大该值。
    /// 直线加减速与曲线向心上限由 500 提到 1000 mm/s²：现场实机验收选定，保真停车后的起停更跟手，
    /// 曲线段仍受向心上限约束。
    /// 绘图选项按现场当前勾选状态随包：尖角保真、曲线保真、直线／曲线切换零速与超限处局部降速开启，
    /// 「轴动态限制优化（自动调整 X 往返）」关闭。
    /// 尖角保真最小直线长度现场改为 0（不设下限）：所有真实转角都零速停车保真；
    /// 导入折线与离散样条弦的微段按共线细分段累计的整条直线计算，不受影响。
    /// 两直线转角范围默认 20～180°（2026-09-30 现场设定）、两曲线接缝切向转角范围默认 5～180°，
    /// 均为本项目初始调试建议。
    /// </summary>
    public static RecipeConfiguration Default { get; } = new(
        1,
        "演示",
        [
            new RecipeCard("演示", "demo-v1", "200.00", "0.20", "1000.00",
                MaxSegmentLength: "1", CurveCentripetalAcceleration: "1000.00",
                CurveSpeed: "100.00", RapidSpeed: "500.00", StandbySpeed: "200.00", RapidApproachDistance: "10.00",
                CornerFidelityMinLineLength: "0.00",
                CornerStopMinAngle: "20.00", CornerStopMaxAngle: "180.00",
                CurveJoinStopMinAngle: "5.00", CurveJoinStopMaxAngle: "180.00")
        ],
        PrioritizeDrawingSpeed: false,
        PreserveCorners: true,
        LocalDynamicSlowdown: true)
    {
        PreserveCurves = true,
        StopAtLineCurveTransition = true
    };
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

        // 内置配方集合是唯一的：旧版本写下的「演示/精细/快速」文件在本版本无法使用。
        // 这里按内置配方重写而不是抛错，否则现场升级后程序一启动就失败，只能手动删文件才能打开。
        // 文件损坏同样按内置配方重写，语义与首次运行一致。
        RecipeConfiguration? configuration = null;
        try
        {
            configuration = JsonSerializer.Deserialize<RecipeConfiguration>(textFileStore.ReadAllText(Path), JsonOptions);
        }
        catch (JsonException)
        {
            // 落到下面的重写分支。
        }

        if (configuration is null || IsOutdated(configuration))
        {
            Save(RecipeConfiguration.Default);
            return RecipeConfiguration.Default;
        }

        return Validate(configuration);
    }

    /// <summary>旧文件的判断依据是配方集合与内置不一致（含旧版三配方文件与损坏文件）。</summary>
    private static bool IsOutdated(RecipeConfiguration configuration) =>
        configuration.SchemaVersion != RecipeConfiguration.Default.SchemaVersion ||
        (configuration.Recipes ?? []).Select(recipe => recipe.Name)
            .SequenceEqual(RecipeConfiguration.Default.Recipes.Select(recipe => recipe.Name)) is false;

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
            throw new InvalidOperationException($"配方配置必须与内置配方一致：{string.Join("、", expected)}。");
        if (recipes.Any(recipe => string.IsNullOrWhiteSpace(recipe.Version)))
            throw new InvalidOperationException("每种配方都需要版本号。");
        return configuration with { Recipes = recipes.ToArray() };
    }
}
