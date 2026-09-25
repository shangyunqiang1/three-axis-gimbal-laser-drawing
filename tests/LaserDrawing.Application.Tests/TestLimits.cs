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
}
