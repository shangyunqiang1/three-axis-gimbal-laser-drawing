using System.ComponentModel;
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
    /// <summary>激光开关等待时间（毫秒），设备工程师维护的机器参数；非负整数，0 与现状一致。</summary>
    public int LaserOnDelayMs { get; set; }
    public int LaserOffDelayMs { get; set; }
    /// <summary>打包位置（X mm / A ° / B °），设备工程师维护；任一分量缺失时操作员「到打包位置」被拒绝。</summary>
    public double? PackingPositionX { get; set; }
    public double? PackingPositionA { get; set; }
    public double? PackingPositionB { get; set; }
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
    public double PaperDistanceCorrectionMm { get; set; }

    public KinematicCalibration ToCalibration() => new(
        Version, SchemaVersion, LaserOffsetX, LaserOffsetY, LaserOffsetZ,
        LaserYawDegrees, LaserPitchDegrees, LaserRollDegrees,
        AxisOffsetX, AxisOffsetY, AxisOffsetZ, AxisOrthogonalityErrorDegrees,
        LaserBaselineOffsetMm, AZeroDegrees, BZeroDegrees, PaperDistanceCorrectionMm);
}

public sealed class MachineAxisSettingsDraft : INotifyPropertyChanged
{
    private bool _useDriveHoming;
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
    public bool UseDriveHoming
    {
        get => _useDriveHoming;
        set
        {
            if (_useDriveHoming == value) return;
            _useDriveHoming = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UseDriveHoming)));
        }
    }
    public float JogSpeed { get; set; }
    public int JogStopMode { get; set; }
    /// <summary>
    /// Maps this axis's JOG+ button to the decreasing coordinate direction. It is an upper-computer setting for
    /// manual jogs only, which is why the configuration editor may write it while the drive parameters stay
    /// owned by RTSys.
    /// </summary>
    public bool JogDirectionInverted { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public interface IMachineConfigurationCodec : IMachineConfigurationValidator
{
    MachineConfigurationDraft ReadDraft(string json);
    string ApplyDraft(string originalJson, MachineConfigurationDraft draft);
}
