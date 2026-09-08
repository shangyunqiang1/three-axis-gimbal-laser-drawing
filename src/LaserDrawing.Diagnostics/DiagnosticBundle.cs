using System.Text.Json;
using LaserDrawing.Application;

namespace LaserDrawing.Diagnostics;

public sealed class DiagnosticBundleWriter : IDiagnosticBundleWriter
{
    public Task WriteAsync(string path, DiagnosticSummary summary, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new ArgumentException("必须指定诊断包文件路径。", nameof(path)));
        return File.WriteAllTextAsync(path, JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }), cancellationToken);
    }
}
