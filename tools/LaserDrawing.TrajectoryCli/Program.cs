using LaserDrawing.Domain;

// 离线自检：不接控制器，只用演示运动学把一张三角形样例规划成轨迹并打印结果，用来确认
// 「布局 → 离散与投影细分 → 逆解 → 缓冲块编译 → 时长估计」这条链路在本机跑得通。
// 限位取显式演示值（不是 SoftLimits.Default）：本工具验证的是规划链路，不代表实机行程；
// 实机行程与限位由 HardwareProbe 与主程序读取控制器后核对。
var limits = new SoftLimits(new(-150), new(150), new(-45), new(45), new(-30), new(30));
var setup = new PaperSetup(new(1000), new(1000), new(800), new(600), new(0), new(0), "demo-dh-v1");
var recipe = new Recipe("demo-approved-v1", 120, .2);
var contour = new[]
{
    new PaperPoint(new(-120), new(-80)),
    new PaperPoint(new(120), new(-80)),
    new PaperPoint(new(0), new(100)),
    new PaperPoint(new(-120), new(-80))
};

Console.WriteLine($"演示限位：X {limits.XMin.Value:F1}–{limits.XMax.Value:F1} mm、A {limits.AMin.Value:F1}–{limits.AMax.Value:F1}°、B {limits.BMin.Value:F1}–{limits.BMax.Value:F1}°（演示运动学，非实机行程）");
try
{
    var plan = new TrajectoryPlanner(new DemoKinematicsModel(limits)).Plan(contour, setup, recipe);
    Console.WriteLine($"Plan={plan.Id}; hash={plan.Hash}; blocks={plan.Blocks.Count}; estimated={plan.EstimatedDuration.TotalSeconds:F2}s");
}
catch (PlanningException error)
{
    // 规划被拒绝时给出可读结论与退出码，而不是让现场面对一堆堆栈。
    Console.Error.WriteLine($"规划失败：{error.Message}");
    Environment.ExitCode = 2;
}
