using System.Text.Json;
using LaserDrawing.App;
using LaserDrawing.Device.Simulator;
using LaserDrawing.Domain;

namespace LaserDrawing.Application.Tests;

/// <summary>
/// 共享测试行程。随包默认软限位（X 0～150）是"这台机器"的配置；测试里需要覆盖负方向坐标
/// 或更宽行程时显式使用这里给出的值，不依赖也不修改随包默认。
/// </summary>
internal static class TestLimits
{
    public static SoftLimits Wide { get; } = new(new(-500), new(500), new(-90), new(90), new(-60), new(60));

    /// <summary>尚未改程的旧控制器：X 仍读回 ±75（配合 JobCoordinator 裕量后有效范围 ±73）。</summary>
    public static (double Forward, double Reverse) LegacyXTravel => (75, -75);

    /// <summary>报告旧 ±75 行程的仿真控制器，配合待机 X=0 的既有测试几何。</summary>
    public static SimulatedMotionController LegacySimulator()
    {
        var controller = new SimulatedMotionController();
        controller.SoftLimits[Device.EngineeringAxis.X] = LegacyXTravel;
        return controller;
    }

    /// <summary>
    /// 规划类用例的配方基线：内置配方现在是现场设定（最大线段 1 mm、待机速度 120 mm/s、绘图选项开启），
    /// 轨迹点数与时长都会随之改变。需要锁定旧规划结果的用例传入这份配方存储，把参数固定回基线
    /// （最大线段 5 mm、待机 300 mm/s、三项绘图选项与曲线保真、类型切换零速全部关闭），
    /// 让断言只反映规划本身。曲线保真必须显式写 false：它可空，缺字段会按尖角保真推导。
    /// </summary>
    public static RecipeConfigurationStore PlanningBaselineStore()
    {
        var path = System.IO.Path.GetFullPath("planning-baseline-recipes.json");
        var baseline = RecipeConfiguration.Default with
        {
            Recipes = [RecipeConfiguration.Default.Recipes[0] with { MaxSegmentLength = "5.00", StandbySpeed = "300.00" }],
            PrioritizeDrawingSpeed = false,
            PreserveCorners = false,
            PreserveCurves = false,
            StopAtLineCurveTransition = false,
            LocalDynamicSlowdown = false
        };
        return new RecipeConfigurationStore(path, new InMemoryTextFileStore(path, JsonSerializer.Serialize(baseline)));
    }
}
