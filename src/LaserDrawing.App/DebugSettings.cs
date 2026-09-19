using System.Text.Json;

namespace LaserDrawing.App;

/// <summary>Local development-only settings that never change device command interlocks.</summary>
public sealed record DebugSettings(bool AllowRestrictedWorkspaceNavigation = false)
{
    public const string FileName = "debug.settings.json";

    /// <summary>
    /// Whether the debug override is applied to this build. The file is always parsed and its raw value
    /// is preserved for reporting, but the override takes effect only in DEBUG builds: a Release build
    /// ignores it, so a shipped app always requires a controller-backed, password-verified role login.
    /// </summary>
    public bool IsRestrictedWorkspaceNavigationAllowed
    {
        get
        {
#if DEBUG
            return AllowRestrictedWorkspaceNavigation;
#else
            return false;
#endif
        }
    }

    public static DebugSettings Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<DebugSettings>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            }) ?? new();
        }
        catch (JsonException error)
        {
            System.Diagnostics.Trace.TraceError("Unable to read debug settings: {0}", error.Message);
            return new();
        }
    }
}
