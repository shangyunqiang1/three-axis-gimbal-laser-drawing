namespace LaserDrawing.Application;

/// <summary>Coordinates maintenance records and diagnostic artifacts without exposing storage details to the UI.</summary>
public sealed class MaintenanceService
{
    private const int RecentRecordCount = 20;
    private const string SoftwareVersion = "0.1";
    private readonly IRunHistoryStore? _history;
    private readonly IDiagnosticBundleWriter? _diagnosticBundleWriter;
    private readonly string? _dataDirectory;

    public MaintenanceService(
        IRunHistoryStore? history = null,
        IDiagnosticBundleWriter? diagnosticBundleWriter = null,
        string? dataDirectory = null)
    {
        _history = history;
        _diagnosticBundleWriter = diagnosticBundleWriter;
        _dataDirectory = string.IsNullOrWhiteSpace(dataDirectory) ? null : Path.GetFullPath(dataDirectory);
    }

    public bool HistoryAvailable => _history is not null;

    public bool DiagnosticsAvailable => _diagnosticBundleWriter is not null && _dataDirectory is not null;

    public Task<IReadOnlyList<RunRecord>> GetRecentAsync(CancellationToken cancellationToken) =>
        _history is null
            ? Task.FromResult<IReadOnlyList<RunRecord>>([])
            : _history.GetRecentAsync(RecentRecordCount, cancellationToken);

    public async Task<string> ExportDiagnosticsAsync(
        IReadOnlyDictionary<string, string> values,
        string state,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(values);
        var writer = _diagnosticBundleWriter ?? throw new InvalidOperationException("当前部署未配置诊断存储位置。");
        var directory = GetDataSubdirectory("Diagnostics", "当前部署未配置诊断存储位置。");
        var path = Path.Combine(directory, $"diagnostic-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.json");
        await writer.WriteAsync(path, new DiagnosticSummary(SoftwareVersion, DateTimeOffset.UtcNow, values), cancellationToken);
        await RecordAsync("DiagnosticExported", state, "已导出脱敏诊断摘要。", cancellationToken);
        return path;
    }

    public async Task<string> BackupHistoryAsync(string state, CancellationToken cancellationToken)
    {
        var history = _history ?? throw new InvalidOperationException("当前部署未配置运行记录数据库。");
        var directory = GetDataSubdirectory("Backups", "当前部署未配置运行记录数据库。");
        var path = await history.CreateBackupAsync(directory, cancellationToken);
        await RecordAsync("HistoryBackup", state, "已创建本地 SQLite 运行记录备份。", cancellationToken);
        return path;
    }

    public async Task RecordAsync(string eventType, string state, string summary, CancellationToken cancellationToken)
    {
        if (_history is null) return;
        try
        {
            await _history.RecordAsync(
                new RunRecord(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, eventType, state, summary),
                cancellationToken);
        }
        catch
        {
            // Audit storage failures must not change the outcome of the initiating operation.
        }
    }

    private string GetDataSubdirectory(string name, string unavailableMessage)
    {
        if (_dataDirectory is null) throw new InvalidOperationException(unavailableMessage);
        return Path.Combine(_dataDirectory, name);
    }
}
