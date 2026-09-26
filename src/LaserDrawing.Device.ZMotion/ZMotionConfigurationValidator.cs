using System.Text.Json;
using LaserDrawing.Device;
using LaserDrawing.Domain;

namespace LaserDrawing.Device.ZMotion;

public sealed class ZMotionConfigurationValidator : IMachineConfigurationCodec
{
    public void Validate(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new InvalidOperationException("配置内容不能为空。");
        var options = ZMotionOptions.Parse(json);
        options.ValidateForConnection();
        if (options.BufferStateVerified && options.CanVerifyHoming) options.ValidateForMotion();
        if (options.Kinematics is { Version.Length: > 0 } calibration) calibration.Validate();
    }

    public MachineConfigurationDraft ReadDraft(string json)
    {
        var options = Deserialize(json);
        return new()
        {
            ControllerIp = options.ControllerIp,
            ControllerModel = options.ControllerModel,
            Firmware = options.Firmware,
            XAxis = options.XAxis,
            AAxis = options.AAxis,
            BAxis = options.BAxis,
            BufferAnchorAxis = options.BufferAnchorAxis,
            LaserOutput = options.LaserOutput,
            LaserActiveHigh = options.LaserActiveHigh,
            LaserOnDelayMs = options.LaserOnDelayMs,
            LaserOffDelayMs = options.LaserOffDelayMs,
            PackingPositionX = options.PackingPositionX,
            PackingPositionA = options.PackingPositionA,
            PackingPositionB = options.PackingPositionB,
            BufferCapacity = options.BufferCapacity,
            Axes = [ToDraft("X", options.Engineering?.X), ToDraft("A", options.Engineering?.A), ToDraft("B", options.Engineering?.B)],
            Kinematics = ToKinematicsDraft(options.Kinematics)
        };
    }

    public string ApplyDraft(string originalJson, MachineConfigurationDraft draft)
    {
        var options = Deserialize(originalJson);
        var axes = draft.Axes.ToDictionary(axis => axis.AxisName, StringComparer.OrdinalIgnoreCase);
        foreach (var expected in new[] { "X", "A", "B" })
            if (!axes.ContainsKey(expected)) throw new InvalidOperationException($"缺少 {expected} 轴设置。");

        var engineering = options.Engineering ?? new EngineeringConfiguration();
        options = options with
        {
            ControllerIp = draft.ControllerIp.Trim(),
            XAxis = draft.XAxis,
            AAxis = draft.AAxis,
            BAxis = draft.BAxis,
            BufferAnchorAxis = draft.BufferAnchorAxis,
            LaserOutput = draft.LaserOutput,
            LaserActiveHigh = draft.LaserActiveHigh,
            LaserOnDelayMs = draft.LaserOnDelayMs,
            LaserOffDelayMs = draft.LaserOffDelayMs,
            PackingPositionX = draft.PackingPositionX,
            PackingPositionA = draft.PackingPositionA,
            PackingPositionB = draft.PackingPositionB,
            Kinematics = draft.Kinematics.ToCalibration(),
            Engineering = engineering with
            {
                X = ApplyAxis(engineering.X, axes["X"]),
                A = ApplyAxis(engineering.A, axes["A"]),
                B = ApplyAxis(engineering.B, axes["B"])
            }
        };
        return JsonSerializer.Serialize(options, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            IgnoreReadOnlyProperties = true
        });
    }

    private static ZMotionOptions Deserialize(string json)
    {
        return ZMotionOptions.Parse(json);
    }

    private static MachineAxisSettingsDraft ToDraft(string name, EngineeringAxisProfile? profile)
    {
        var drive = profile?.Drive ?? new();
        var homing = profile?.Homing ?? new();
        var jog = profile?.Jog ?? new();
        return new()
        {
            AxisName = name,
            Units = drive.Units,
            Speed = drive.Speed,
            Accel = drive.Accel,
            Decel = drive.Decel,
            Sramp = drive.Sramp,
            FastDecel = drive.FastDecel,
            ForwardSoftLimit = drive.ForwardSoftLimit,
            ReverseSoftLimit = drive.ReverseSoftLimit,
            DatumInput = drive.DatumInput,
            ForwardLimitInput = drive.ForwardLimitInput,
            ReverseLimitInput = drive.ReverseLimitInput,
            AlarmInput = drive.AlarmInput,
            HomingMode = homing.Mode,
            HomingSpeed = homing.Speed,
            HomingCreep = homing.Creep,
            HomingOffset = homing.Offset,
            UseDriveHoming = homing.UseDriveHoming,
            JogSpeed = jog.Speed,
            JogStopMode = jog.StopMode,
            JogDirectionInverted = jog.InvertDirection
        };
    }

    private static KinematicCalibrationDraft ToKinematicsDraft(KinematicCalibration? calibration)
    {
        var value = calibration ?? new KinematicCalibration("");
        return new()
        {
            Version = value.Version,
            SchemaVersion = value.SchemaVersion,
            LaserOffsetX = value.LaserOffsetX,
            LaserOffsetY = value.LaserOffsetY,
            LaserOffsetZ = value.LaserOffsetZ,
            LaserYawDegrees = value.LaserYawDegrees,
            LaserPitchDegrees = value.LaserPitchDegrees,
            LaserRollDegrees = value.LaserRollDegrees,
            AxisOffsetX = value.AxisOffsetX,
            AxisOffsetY = value.AxisOffsetY,
            AxisOffsetZ = value.AxisOffsetZ,
            AxisOrthogonalityErrorDegrees = value.AxisOrthogonalityErrorDegrees,
            LaserBaselineOffsetMm = value.LaserBaselineOffsetMm,
            AZeroDegrees = value.AZeroDegrees,
            BZeroDegrees = value.BZeroDegrees,
            PaperDistanceCorrectionMm = value.PaperDistanceCorrectionMm
        };
    }

    private static EngineeringAxisProfile ApplyAxis(EngineeringAxisProfile? original, MachineAxisSettingsDraft draft)
    {
        var profile = original ?? new EngineeringAxisProfile();
        return profile with
        {
            Drive = (profile.Drive ?? new AxisDriveProfile()) with
            {
                Units = draft.Units,
                Speed = draft.Speed,
                Accel = draft.Accel,
                Decel = draft.Decel,
                Sramp = draft.Sramp,
                FastDecel = draft.FastDecel,
                ForwardSoftLimit = draft.ForwardSoftLimit,
                ReverseSoftLimit = draft.ReverseSoftLimit,
                DatumInput = draft.DatumInput,
                ForwardLimitInput = draft.ForwardLimitInput,
                ReverseLimitInput = draft.ReverseLimitInput,
                AlarmInput = draft.AlarmInput
            },
            Homing = (profile.Homing ?? new AxisHomingProfile()) with
            {
                Mode = draft.HomingMode,
                Speed = draft.HomingSpeed,
                Creep = draft.HomingCreep,
                Offset = draft.HomingOffset,
                UseDriveHoming = draft.UseDriveHoming
            },
            Jog = (profile.Jog ?? new AxisJogProfile()) with
            {
                Speed = draft.JogSpeed,
                StopMode = draft.JogStopMode,
                InvertDirection = draft.JogDirectionInverted
            }
        };
    }
}
