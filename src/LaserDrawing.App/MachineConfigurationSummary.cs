using LaserDrawing.Domain;

namespace LaserDrawing.App;

public sealed record EngineerDetailRow(string Label, string Value, string Hint);
public sealed record AxisParameterDisplay(
    string Axis,
    string ControllerReverse,
    string ControllerForward,
    string ConfiguredRange,
    string EffectiveRange,
    string ReadStatus);
public sealed record AxisDynamicParameterDisplay(
    string Axis,
    string ControllerText,
    string ConfiguredText,
    string EffectiveText,
    string ReadStatus);
public sealed record AdministratorDetailRow(string Label, string Value, string Hint);

/// <summary>Safe-to-display machine configuration. Connection details and native library paths stay in infrastructure.</summary>
public sealed record MachineConfigurationSummary(
    string ControllerModel,
    string Firmware,
    int XAxis,
    int AAxis,
    int BAxis,
    int LaserOutput,
    bool LaserActiveHigh,
    int BufferCapacity,
    int HomedStatusMask,
    bool IsConnectionConfigured,
    KinematicCalibration? Kinematics = null,
    int LaserOnDelayMs = 0,
    int LaserOffDelayMs = 0,
    double? PackingPositionX = null,
    double? PackingPositionA = null,
    double? PackingPositionB = null)
{
    public static MachineConfigurationSummary Unconfigured { get; } = new(
        "未加载",
        "未配置",
        0,
        1,
        2,
        0,
        true,
        512,
        0,
        false);
}
