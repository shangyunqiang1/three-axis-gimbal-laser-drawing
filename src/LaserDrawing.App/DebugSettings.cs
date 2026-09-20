using System.Text.Json;

namespace LaserDrawing.App;

/// <summary>Local development-only settings that never change device command interlocks.</summary>
public sealed record DebugSettings(bool AllowRestrictedWorkspaceNavigation = false)
{
    public const string FileName = "debug.settings.json";

    /// <summary>
    /// Whether restricted workspaces may be opened without showing the role login dialog.
    /// This setting only changes navigation and authentication; device actions retain their controller-state
    /// and motion-safety checks.
    /// </summary>
    public bool IsRestrictedWorkspaceNavigationAllowed => AllowRestrictedWorkspaceNavigation;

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
