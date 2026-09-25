using System.Globalization;
using System.Text.Json;
using LaserDrawing.Application;
using LaserDrawing.Domain;

namespace LaserDrawing.App;

/// <summary>
/// The operator's paper entry (纸面距离 / W / H / Xc / ΔZ) as last used, kept as decimal text so the box shows
/// back exactly what was typed. These are the next start's defaults: <see cref="Default"/> only seeds the first run.
/// </summary>
public sealed record PaperSetupConfiguration(
    int SchemaVersion, string PaperDistance, string Width, string Height, string CenterX, string VerticalOffset)
{
    public const int CurrentSchemaVersion = 1;

    /// <summary>A4 portrait at the paper distance the machine draws at.</summary>
    public static PaperSetupConfiguration Default { get; } = new(CurrentSchemaVersion, "1000.00", "210.00", "297.00", "75.00", "0.00");

    /// <summary>
    /// Parses the five fields and applies the domain rules the operator page enforces, so a file edited by hand
    /// cannot seed a setup that the precheck would reject. The calibration version is a placeholder here: this
    /// value only ever initialises the input boxes, and planning rebuilds the setup with the loaded model version.
    /// </summary>
    public static bool TryParse(PaperSetupConfiguration configuration, out PaperSetup setup)
    {
        setup = null!;
        if (!TryParseField(configuration.PaperDistance, out var paperDistance) ||
            !TryParseField(configuration.Width, out var width) ||
            !TryParseField(configuration.Height, out var height) ||
            !TryParseField(configuration.CenterX, out var centerX) ||
            !TryParseField(configuration.VerticalOffset, out var verticalOffset))
            return false;
        var candidate = new PaperSetup(new(paperDistance), new(0), new(width), new(height), new(centerX), new(verticalOffset), "paper-setup");
        if (candidate.Validate().Count > 0) return false;
        setup = candidate;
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
            return new(Validate(configuration), null);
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
        if (!PaperSetupConfiguration.TryParse(configuration, out _))
            throw new InvalidOperationException("纸面参数无效：纸面距离需为 500–2000 mm、W/H 需大于 0、Xc 需在 ±75 mm 内，且全部为有限数值。");
        return configuration;
    }
}
