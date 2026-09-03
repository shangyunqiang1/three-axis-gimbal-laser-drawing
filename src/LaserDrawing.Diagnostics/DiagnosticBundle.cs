using System.Text.Json;

namespace LaserDrawing.Diagnostics;

public sealed record DiagnosticSummary(string SoftwareVersion, DateTimeOffset CreatedAt, IReadOnlyDictionary<string, string> Values);

public sealed class DiagnosticBundleWriter
{
    public Task WriteAsync(string path, DiagnosticSummary summary, CancellationToken cancellationToken) =>
        File.WriteAllTextAsync(path, JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }), cancellationToken);
}
