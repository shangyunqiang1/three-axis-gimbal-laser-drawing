using LaserDrawing.Domain;

namespace LaserDrawing.Device;

public sealed class MachineConfigurationDraft
{
    public string ControllerIp { get; set; } = "";
    public string ControllerModel { get; init; } = "";
    public string Firmware { get; init; } = "";
    public int XAxis { get; set; }
    public int AAxis { get; set; }
    public int BAxis { get; set; }
    public int BufferAnchorAxis { get; set; }
    public int LaserOutput { get; set; }
    public bool LaserActiveHigh { get; set; }
    public int BufferCapacity { get; init; }
    public IReadOnlyList<MachineAxisSettingsDraft> Axes { get; init; } = [];
    public KinematicCalibrationDraft Kinematics { get; set; } = new();
}

public sealed class KinematicCalibrationDraft
{
    public string Version { get; set; } = "";
    public int SchemaVersion { get; set; } = 2;
    public double LaserOffsetX { get; set; }
    public double LaserOffsetY { get; set; }
    public double LaserOffsetZ { get; set; }
    public double LaserYawDegrees { get; set; }
    public double LaserPitchDegrees { get; set; }
    public double LaserRollDegrees { get; set; }
    public double AxisOffsetX { get; set; }
    public double AxisOffsetY { get; set; }
    public double AxisOffsetZ { get; set; }
    public double AxisOrthogonalityErrorDegrees { get; set; }
    public double LaserBaselineOffsetMm { get; set; }
    public double AZeroDegrees { get; set; }
    public double BZeroDegrees { get; set; }
    public double XLeadMmPerRevolution { get; set; } = 11.5;
    public double AReductionRatio { get; set; } = 100;
    public double BReductionRatio { get; set; } = 100;

    public KinematicCalibration ToCalibration() => new(
        Version, SchemaVersion, LaserOffsetX, LaserOffsetY, LaserOffsetZ,
        LaserYawDegrees, LaserPitchDegrees, LaserRollDegrees,
        AxisOffsetX, AxisOffsetY, AxisOffsetZ, AxisOrthogonalityErrorDegrees,
        LaserBaselineOffsetMm, AZeroDegrees, BZeroDegrees,
        XLeadMmPerRevolution, AReductionRatio, BReductionRatio);
}

public sealed class MachineAxisSettingsDraft
{
    public string AxisName { get; init; } = "";
    public float Units { get; set; }
    public float Speed { get; set; }
    public float Accel { get; set; }
    public float Decel { get; set; }
    public float Sramp { get; set; }
    public float FastDecel { get; set; }
    public float ForwardSoftLimit { get; set; }
    public float ReverseSoftLimit { get; set; }
    public int DatumInput { get; set; }
    public int ForwardLimitInput { get; set; }
    public int ReverseLimitInput { get; set; }
    public int AlarmInput { get; set; }
    public int HomingMode { get; set; }
    public float HomingSpeed { get; set; }
    public float HomingCreep { get; set; }
    public float HomingOffset { get; set; }
    public bool UseDriveHoming { get; set; }
    public float JogSpeed { get; set; }
    public int JogStopMode { get; set; }
}

public interface IMachineConfigurationCodec : IMachineConfigurationValidator
{
    MachineConfigurationDraft ReadDraft(string json);
    string ApplyDraft(string originalJson, MachineConfigurationDraft draft);
}
