using System.IO;
using LaserDrawing.Application;
using LaserDrawing.Diagnostics;

namespace LaserDrawing.Application.Tests;

public sealed class MaintenanceServiceTests
{
    [Fact]
    public async Task Gets_the_latest_twenty_records_from_the_history_store()
    {
        var history = new RecordingHistoryStore
        {
            RecentRecords = [new("one", DateTimeOffset.UtcNow, "Started", "Running", "first")]
        };
        var service = new MaintenanceService(history);

        var records = await service.GetRecentAsync(CancellationToken.None);

        Assert.True(service.HistoryAvailable);
        Assert.Equal(20, history.RequestedRecordCount);
        Assert.Same(history.RecentRecords, records);
    }

    [Fact]
    public async Task Export_writes_a_diagnostic_bundle_and_records_its_audit_event()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var history = new RecordingHistoryStore();
            var service = new MaintenanceService(history, new DiagnosticBundleWriter(), directory);

            var path = await service.ExportDiagnosticsAsync(new Dictionary<string, string> { ["controller"] = "controller-1" }, "Ready", CancellationToken.None);

            Assert.True(service.DiagnosticsAvailable);
            Assert.Equal(Path.Combine(directory, "Diagnostics"), Path.GetDirectoryName(path));
            Assert.True(File.Exists(path));
            var bundle = await File.ReadAllTextAsync(path);
            Assert.Contains("\"SoftwareVersion\": \"0.1\"", bundle);
            Assert.Contains("\"controller\": \"controller-1\"", bundle);
            var record = Assert.Single(history.Records);
            Assert.Equal(("DiagnosticExported", "Ready", "已导出脱敏诊断摘要。"), (record.EventType, record.State, record.Summary));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task Backup_uses_the_backups_directory_and_audit_failures_do_not_change_its_result()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var history = new RecordingHistoryStore { ThrowWhenRecording = true };
            var service = new MaintenanceService(history, dataDirectory: directory);

            var path = await service.BackupHistoryAsync("Ready", CancellationToken.None);

            Assert.Equal(Path.Combine(directory, "Backups"), history.BackupDirectory);
            Assert.Equal(history.BackupResult, path);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task Failed_diagnostic_write_does_not_record_a_success_event()
    {
        var history = new RecordingHistoryStore();
        var service = new MaintenanceService(history, new FailingDiagnosticWriter(), Path.GetTempPath());

        await Assert.ThrowsAsync<IOException>(() => service.ExportDiagnosticsAsync(new Dictionary<string, string>(), "Ready", CancellationToken.None));

        Assert.Empty(history.Records);
    }

    [Fact]
    public async Task Unavailable_services_preserve_the_existing_configuration_errors()
    {
        var service = new MaintenanceService();

        var diagnostics = await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExportDiagnosticsAsync(new Dictionary<string, string>(), "Ready", CancellationToken.None));
        var history = await Assert.ThrowsAsync<InvalidOperationException>(() => service.BackupHistoryAsync("Ready", CancellationToken.None));

        Assert.Equal("当前部署未配置诊断存储位置。", diagnostics.Message);
        Assert.Equal("当前部署未配置运行记录数据库。", history.Message);
    }

    private static string CreateTemporaryDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"laser-maintenance-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class RecordingHistoryStore : IRunHistoryStore
    {
        public IReadOnlyList<RunRecord> RecentRecords { get; init; } = [];
        public int RequestedRecordCount { get; private set; }
        public List<RunRecord> Records { get; } = [];
        public string? BackupDirectory { get; private set; }
        public string BackupResult { get; } = "backup.db";
        public bool ThrowWhenRecording { get; init; }

        public Task RecordAsync(RunRecord record, CancellationToken cancellationToken)
        {
            if (ThrowWhenRecording) throw new IOException("history unavailable");
            Records.Add(record);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<RunRecord>> GetRecentAsync(int take, CancellationToken cancellationToken)
        {
            RequestedRecordCount = take;
            return Task.FromResult(RecentRecords);
        }

        public Task<string> CreateBackupAsync(string backupDirectory, CancellationToken cancellationToken)
        {
            BackupDirectory = backupDirectory;
            return Task.FromResult(BackupResult);
        }
    }

    private sealed class FailingDiagnosticWriter : IDiagnosticBundleWriter
    {
        public Task WriteAsync(string path, DiagnosticSummary summary, CancellationToken cancellationToken)
        {
            throw new IOException("diagnostic disk unavailable");
        }
    }
}
