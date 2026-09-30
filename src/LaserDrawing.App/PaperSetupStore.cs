using System.Globalization;
using System.Text.Json;
using LaserDrawing.Application;
using LaserDrawing.Domain;

namespace LaserDrawing.App;

/// <summary>
/// The operator's paper entry (纸面距离 / W / H / Xc / ΔZ) and X reciprocation settings (往返开关 / X 最小与最大
/// 位置 / 次数模式 / 手动每张图往返次数) as last used, kept as decimal text so the box shows back exactly what
/// was typed. These are the next start's defaults: <see cref="Default"/> only seeds the first run.
/// </summary>
public sealed record PaperSetupConfiguration(
    int SchemaVersion,
    string PaperDistance,
    string Width,
    string Height,
    string CenterX,
    string VerticalOffset,
    bool? XReciprocationEnabled = null,
    string? XMinPosition = null,
    string? XMaxPosition = null,
    string? XRoundTrips = null,
    bool? XRoundTripCountAuto = null,
    string? XRoundTripTargetPeriod = null)
{
    public const int CurrentSchemaVersion = 3;

    /// <summary>自动往返目标周期的界面可设范围（秒）：下界避免无意义的高频换向，上界与图间间隔一致。</summary>
    public const double MinTargetPeriodSeconds = 1;
    public const double MaxTargetPeriodSeconds = 3600;

    /// <summary>
    /// 随包默认目标周期（秒）：现场当前节奏偏好（2026-09-30 调试设定），只用于首次运行。
    /// 领域侧 <see cref="XRoundTripAutoStrategy.Default"/>（15 秒）是自动次数选择的策略基线，也是旧文件缺少
    /// 该字段时的回落值；两者用途不同，这里跟现场设定走。
    /// </summary>
    public const double ShippedTargetPeriodSeconds = 20;

    /// <summary>
    /// 随包默认值 = 现场当前设定（2026-09-30 复核）：Dp 1000.00 mm、W 180.00 × H 230.00 mm、
    /// Xc 75.00 mm、ΔZ −100.00 mm，X 往返开启（60～90 mm、手动 1 次、目标周期 20 秒）。这些值只用于首次运行
    /// （文件不存在或损坏）；操作员每次有效改动都会覆盖该文件，此后开机取的都是文件里的值。
    /// 新安装默认手动次数模式（现场 2026-09-30 设定）：往返次数固定 1 次；需要按目标周期自动配次数时
    /// 操作员可随时切回自动模式。
    /// </summary>
    public static PaperSetupConfiguration Default { get; } = new(
        CurrentSchemaVersion, "1000.00", "180.00", "230.00", "75.00", "-100.00",
        XReciprocationEnabled: XReciprocationSettings.Default.Enabled,
        XMinPosition: XReciprocationSettings.Default.MinX.Value.ToString("0.00", CultureInfo.InvariantCulture),
        XMaxPosition: XReciprocationSettings.Default.MaxX.Value.ToString("0.00", CultureInfo.InvariantCulture),
        XRoundTrips: XReciprocationSettings.Default.RoundTrips.ToString(CultureInfo.InvariantCulture),
        XRoundTripCountAuto: false,
        XRoundTripTargetPeriod: ShippedTargetPeriodSeconds.ToString("0.#", CultureInfo.InvariantCulture));

    /// <summary>
    /// Old files (schema 1/2) predate the count mode: they migrate into manual mode when they carry a
    /// historical manual round-trip count (升级不悄悄改变既有演示), and into automatic mode when the count
    /// field is absent altogether. Hand-edited current-schema files missing a field are normalized the same
    /// way — a missing field never wipes what the operator saved, and the mode field is only trusted when
    /// the file actually stores it.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public PaperSetupConfiguration Normalized => SchemaVersion switch
    {
        1 or 2 => this with
        {
            SchemaVersion = CurrentSchemaVersion,
            XReciprocationEnabled = XReciprocationEnabled ?? XReciprocationSettings.Default.Enabled,
            XMinPosition = XMinPosition ?? Default.XMinPosition,
            XMaxPosition = XMaxPosition ?? Default.XMaxPosition,
            XRoundTrips = XRoundTrips ?? Default.XRoundTrips,
            XRoundTripCountAuto = XRoundTripCountAuto ?? XRoundTrips is null,
            XRoundTripTargetPeriod = XRoundTripTargetPeriod ?? Default.XRoundTripTargetPeriod
        },
        CurrentSchemaVersion => this with
        {
            XReciprocationEnabled = XReciprocationEnabled ?? XReciprocationSettings.Default.Enabled,
            XMinPosition = XMinPosition ?? Default.XMinPosition,
            XMaxPosition = XMaxPosition ?? Default.XMaxPosition,
            XRoundTrips = XRoundTrips ?? Default.XRoundTrips,
            XRoundTripCountAuto = XRoundTripCountAuto ?? XRoundTrips is null,
            XRoundTripTargetPeriod = XRoundTripTargetPeriod ?? Default.XRoundTripTargetPeriod
        },
        _ => this
    };

    /// <summary>
    /// Parses the paper fields plus the reciprocation fields and applies the domain rules the operator page
    /// enforces, so a file edited by hand cannot seed a setup that the precheck would reject on format. The
    /// calibration version is a placeholder here: this value only ever initialises the input boxes, and
    /// planning rebuilds the setup with the loaded model version. Whether Xc and the reciprocation range fit
    /// the machine's actual travel is deliberately not checked here — that is the precheck's machine-validity
    /// job against the controller's live limits. When the reciprocation toggle is off, every reciprocation
    /// field is dormant and is not parsed or validated (关闭往返后停用参数不阻止保存与加载)；in automatic
    /// mode the target period is active and must be a usable number of seconds while the manual count stays
    /// dormant, and the roles flip in manual mode.
    /// </summary>
    public static bool TryParse(PaperSetupConfiguration configuration, out PaperSetup setup, out XReciprocationSettings reciprocation)
    {
        setup = null!;
        reciprocation = XReciprocationSettings.Default;
        var enabled = configuration.XReciprocationEnabled ?? XReciprocationSettings.Default.Enabled;
        var countAuto = configuration.XRoundTripCountAuto ?? configuration.XRoundTrips is null;
        if (!TryParseField(configuration.PaperDistance, out var paperDistance) ||
            !TryParseField(configuration.Width, out var width) ||
            !TryParseField(configuration.Height, out var height) ||
            !TryParseField(configuration.CenterX, out var centerX) ||
            !TryParseField(configuration.VerticalOffset, out var verticalOffset))
            return false;
        var candidate = new PaperSetup(new(paperDistance), new(0), new(width), new(height), new(centerX), new(verticalOffset), "paper-setup");
        if (candidate.Validate().Count > 0) return false;
        if (!enabled)
        {
            setup = candidate;
            reciprocation = new XReciprocationSettings(false, XReciprocationSettings.Default.MinX, XReciprocationSettings.Default.MaxX, 1);
            return true;
        }
        var minX = configuration.XMinPosition ?? "60.00";
        var maxX = configuration.XMaxPosition ?? "90.00";
        if (!TryParseField(minX, out var minXValue) || !TryParseField(maxX, out var maxXValue))
            return false;
        var roundTripsText = configuration.XRoundTrips ?? "1";
        var targetPeriodText = configuration.XRoundTripTargetPeriod ?? Default.XRoundTripTargetPeriod!;
        var roundTrips = 1;
        if (!countAuto && !int.TryParse(roundTripsText, NumberStyles.Integer, CultureInfo.InvariantCulture, out roundTrips))
            return false;
        var targetPeriod = XRoundTripAutoStrategy.Default.TargetPeriodSeconds;
        if (countAuto && (!double.TryParse(targetPeriodText, NumberStyles.Float, CultureInfo.InvariantCulture, out targetPeriod) ||
                targetPeriod < MinTargetPeriodSeconds || targetPeriod > MaxTargetPeriodSeconds))
            return false;
        var settings = new XReciprocationSettings(enabled, new(minXValue), new(maxXValue), roundTrips,
            CountMode: countAuto ? XRoundTripCountMode.Auto : XRoundTripCountMode.Manual,
            AutoStrategy: countAuto ? new XRoundTripAutoStrategy(targetPeriod) : null);
        if (settings.Validate().Count > 0) return false;
        setup = candidate;
        reciprocation = settings;
        return true;
    }

    private static bool TryParseField(string value, out double number) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);
}

/// <summary>Load outcome; a damaged file is reported instead of throwing so startup is never blocked.</summary>
public sealed record PaperSetupLoad(PaperSetupConfiguration Configuration, string? Error);

public interface IPaperSetupStore
{
    string Path { get; }
    PaperSetupLoad Load();
    void Save(PaperSetupConfiguration configuration);
}

/// <summary>Versioned JSON paper setup written atomically through the file-store port.</summary>
public sealed class PaperSetupStore(string path, ITextFileStore textFileStore) : IPaperSetupStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string Path { get; } = System.IO.Path.GetFullPath(path);

    public PaperSetupLoad Load()
    {
        if (!textFileStore.Exists(Path))
        {
            Save(PaperSetupConfiguration.Default);
            return new(PaperSetupConfiguration.Default, null);
        }

        try
        {
            var configuration = JsonSerializer.Deserialize<PaperSetupConfiguration>(textFileStore.ReadAllText(Path), JsonOptions)
                ?? throw new InvalidOperationException("纸面参数文件为空或无效。");
            // 旧版本文件在此迁移到当前结构：只补齐缺失的新字段（含次数模式），其余保存值原样保留。
            return new(Validate(configuration.Normalized), null);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return new(PaperSetupConfiguration.Default, $"纸面参数读取失败，已回到默认值：{error.Message}");
        }
    }

    public void Save(PaperSetupConfiguration configuration) =>
        textFileStore.WriteAllTextAtomically(Path, JsonSerializer.Serialize(Validate(configuration), JsonOptions));

    private static PaperSetupConfiguration Validate(PaperSetupConfiguration configuration)
    {
        if (configuration.SchemaVersion != PaperSetupConfiguration.CurrentSchemaVersion)
            throw new InvalidOperationException("不支持的纸面参数文件版本。");
        if (!PaperSetupConfiguration.TryParse(configuration, out _, out _))
            throw new InvalidOperationException(
                "纸面参数无效：纸面距离需为 500–2000 mm、W/H 需大于 0，X 往返范围、手动次数与自动目标周期需为合法数值，且全部为有限数值。");
        return configuration;
    }
}
