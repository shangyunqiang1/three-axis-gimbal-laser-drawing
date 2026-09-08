namespace LaserDrawing.Application;

public sealed record RunRecord(
    string Id,
    DateTimeOffset OccurredAt,
    string EventType,
    string State,
    string Summary);

public interface IRunHistoryStore
{
    Task RecordAsync(RunRecord record, CancellationToken cancellationToken);
    Task<IReadOnlyList<RunRecord>> GetRecentAsync(int take, CancellationToken cancellationToken);
    Task<string> CreateBackupAsync(string backupDirectory, CancellationToken cancellationToken);
}

public sealed record DiagnosticSummary(
    string SoftwareVersion,
    DateTimeOffset CreatedAt,
    IReadOnlyDictionary<string, string> Values);

public interface IDiagnosticBundleWriter
{
    Task WriteAsync(string path, DiagnosticSummary summary, CancellationToken cancellationToken);
}
