using System.IO;
using LaserDrawing.Device;
using LaserDrawing.Device.ZMotion;
using LaserDrawing.Domain;

namespace LaserDrawing.Application.Tests;

/// <summary>
/// 随包机器配置模板（`machine.sample.json`）是首启复制成 `machine.json` 的来源：现场已经调好整机参数，
/// 装好后不应再要求操作员/工程师逐项填写。这里的断言就是“新安装是否开箱可用”的门禁——它只检查
/// 完整性（占位值、空字段、未核验标记），不锁定具体现场数值，避免现场微调（IP、打包位置、标定值）就红。
/// </summary>
public sealed class MachineTemplateTests
{
    private static ZMotionOptions LoadTemplate()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "machine.sample.json");
        Assert.True(File.Exists(path), $"随包机器配置模板缺失：{path}");
        return ZMotionOptions.Parse(File.ReadAllText(path));
    }

    [Fact]
    public void Shipped_template_is_ready_for_motion_without_re_entering_parameters()
    {
        var options = LoadTemplate();

        // 连接与运动前置条件：IP 可用、缓冲语义已核验、回零读回方式确定、机构标定已存在且合法。
        Assert.True(options.IsConnectionConfigured, $"控制器 IP 仍是占位值：{options.ControllerIp}");
        options.ValidateForMotion();
    }

    [Fact]
    public void Shipped_template_carries_packing_position_calibration_and_axis_profiles()
    {
        var options = LoadTemplate();

        // 「到打包位置」的目标位姿：未配置时该动作会被明确拒绝，模板必须带现场值。
        Assert.NotNull(options.PackingPositionX);
        Assert.NotNull(options.PackingPositionA);
        Assert.NotNull(options.PackingPositionB);
        Assert.All(new[] { options.PackingPositionX!.Value, options.PackingPositionA!.Value, options.PackingPositionB!.Value },
            value => Assert.True(double.IsFinite(value), "打包位置必须是有限数值"));
        foreach (var (axis, target) in new[]
        {
            (EngineeringAxis.X, options.PackingPositionX.Value),
            (EngineeringAxis.A, options.PackingPositionA.Value),
            (EngineeringAxis.B, options.PackingPositionB.Value)
        })
        {
            var drive = options.RequireDriveProfile(axis);
            var margin = JobCoordinator.SoftLimitSafetyMargin;
            Assert.InRange(target, drive.ReverseSoftLimit + margin, drive.ForwardSoftLimit - margin);
        }

        // 机构标定：版本号、激光安装位姿与纸面距离修正都要是现场值，不能留 SET_AFTER_P0_* 占位。
        var calibration = Assert.IsType<KinematicCalibration>(options.Kinematics);
        Assert.DoesNotContain("SET_AFTER_P0", calibration.Version);
        Assert.True(calibration.SchemaVersion >= 2, $"结构模型版本过低：{calibration.SchemaVersion}");
        Assert.True(calibration.LaserOffsetZ > 0, "激光安装 Z 应为现场实测值");
        Assert.True(calibration.PaperDistanceCorrectionMm > 0, "纸面距离修正 ΔD 应为现场实测值");

        // 三轴驱动参数：软限位与速度/加减速都在，且限位方向正确。
        foreach (var axis in new[] { EngineeringAxis.X, EngineeringAxis.A, EngineeringAxis.B })
        {
            var profile = options.RequireDriveProfile(axis);
            Assert.True(profile.Units > 0, $"{axis} 轴单位缺失");
            Assert.True(profile.Speed > 0, $"{axis} 轴速度缺失");
            Assert.True(profile.Accel > 0, $"{axis} 轴加速度缺失");
            Assert.True(profile.ForwardSoftLimit > profile.ReverseSoftLimit, $"{axis} 轴软限位方向错误");
            Assert.NotNull(options.Engineering!.ForAxis(axis).Homing);
            Assert.NotNull(options.Engineering!.ForAxis(axis).Jog);
        }
    }
}
