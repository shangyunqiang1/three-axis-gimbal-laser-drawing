namespace LaserDrawing.Domain;

public readonly record struct Millimeters(double Value)
{
    public static Millimeters operator +(Millimeters left, Millimeters right) => new(left.Value + right.Value);
    public override string ToString() => $"{Value:F2} mm";
}

public readonly record struct Degrees(double Value)
{
    public override string ToString() => $"{Value:F2}°";
}

public sealed record PaperPoint(Millimeters U, Millimeters V);
public sealed record AxisPoint(Millimeters X, Degrees A, Degrees B)
{
    /// <summary>
    /// 零中心纸面的待机位。实际演示使用本次纸面的 Xc、A=0、B=0；
    /// 空移腿随计划一起下发，预检按生效软限位一并校验。
    /// </summary>
    public static AxisPoint Standby { get; } = new(new(0), new(0), new(0));
}

public sealed record PaperSetup(
    Millimeters PaperDistance,
    Millimeters ReferenceDistance,
    Millimeters Width,
    Millimeters Height,
    Millimeters CenterX,
    Millimeters VerticalOffsetZ,
    string DhCalibrationVersion)
{
    public Millimeters CorrectedDistance => PaperDistance + ReferenceDistance;

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (new[] { PaperDistance.Value, ReferenceDistance.Value, Width.Value, Height.Value, CenterX.Value, VerticalOffsetZ.Value, CorrectedDistance.Value }.Any(value => !double.IsFinite(value)))
            errors.Add("纸面参数必须为有限数值。");
        if (CorrectedDistance.Value <= 0) errors.Add("修正后的纸面距离必须大于 0。");
        if (PaperDistance.Value is < 500 or > 2000) errors.Add("纸面距离必须在 500–2000 mm 范围内。");
        if (Width.Value <= 0 || Height.Value <= 0) errors.Add("打印区域 W/H 必须大于 0。");
        if (string.IsNullOrWhiteSpace(DhCalibrationVersion)) errors.Add("缺少有效的 DH 机构标定版本。");
        if (CenterX.Value is < -75 or > 75) errors.Add("纸面中心 Xc 必须在 X 轴 ±75 mm 行程内。");
        return errors;
    }
}

public sealed record SoftLimits(Millimeters XMin, Millimeters XMax, Degrees AMin, Degrees AMax, Degrees BMin, Degrees BMax)
{
    public bool Contains(AxisPoint point) =>
        point.X.Value >= XMin.Value && point.X.Value <= XMax.Value &&
        point.A.Value >= AMin.Value && point.A.Value <= AMax.Value &&
        point.B.Value >= BMin.Value && point.B.Value <= BMax.Value;

    public static SoftLimits Default { get; } = new(new(-75), new(75), new(-38), new(38), new(-25), new(25));
}

public sealed record Recipe(
    string Version,
    double DrawingSpeedMmPerSecond,
    double SegmentToleranceMm,
    int EffectiveBufferCapacity = 512,
    double CornerAccelerationMmPerSecondSquared = 1000,
    double MaxSegmentLengthMm = 5.0)
{
    public IReadOnlyList<string> Validate() =>
        string.IsNullOrWhiteSpace(Version) || !double.IsFinite(DrawingSpeedMmPerSecond) || !double.IsFinite(SegmentToleranceMm) ||
        !double.IsFinite(CornerAccelerationMmPerSecondSquared) || DrawingSpeedMmPerSecond <= 0 || SegmentToleranceMm <= 0 ||
        CornerAccelerationMmPerSecondSquared <= 0 || !double.IsFinite(MaxSegmentLengthMm) || MaxSegmentLengthMm <= 0 || EffectiveBufferCapacity is < 2 or > 512
            ? ["配方参数无效。"]
            : [];
}
