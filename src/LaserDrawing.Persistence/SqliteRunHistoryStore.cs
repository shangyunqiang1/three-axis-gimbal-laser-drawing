using Microsoft.Data.Sqlite;

namespace LaserDrawing.Persistence;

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

/// <summary>Local, transactional history for operator jobs and diagnostics. Uses WAL so UI reads do not block writes.</summary>
public sealed class SqliteRunHistoryStore : IRunHistoryStore
{
    private readonly string _databasePath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SqliteRunHistoryStore(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath)) throw new ArgumentException("必须指定运行记录数据库路径。", nameof(databasePath));
        _databasePath = Path.GetFullPath(databasePath);
    }

    public async Task RecordAsync(RunRecord record, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenInitializedAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO run_records (id, occurred_at_utc, event_type, state, summary)
                VALUES ($id, $occurredAt, $eventType, $state, $summary);
                """;
            command.Parameters.AddWithValue("$id", record.Id);
            command.Parameters.AddWithValue("$occurredAt", record.OccurredAt.UtcDateTime.ToString("O"));
            command.Parameters.AddWithValue("$eventType", record.EventType);
            command.Parameters.AddWithValue("$state", record.State);
            command.Parameters.AddWithValue("$summary", record.Summary);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<RunRecord>> GetRecentAsync(int take, CancellationToken cancellationToken)
    {
        if (take is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(take), "读取数量必须在 1 到 500 之间。");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenInitializedAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT id, occurred_at_utc, event_type, state, summary
                FROM run_records
                ORDER BY occurred_at_utc DESC
                LIMIT $take;
                """;
            command.Parameters.AddWithValue("$take", take);
            var records = new List<RunRecord>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                records.Add(new(reader.GetString(0), DateTimeOffset.Parse(reader.GetString(1)), reader.GetString(2), reader.GetString(3), reader.GetString(4)));
            return records;
        }
        finally { _gate.Release(); }
    }

    public async Task<string> CreateBackupAsync(string backupDirectory, CancellationToken cancellationToken)
    {
        var directory = Path.GetFullPath(backupDirectory);
        Directory.CreateDirectory(directory);
        var backupPath = Path.Combine(directory, $"laser-drawing-history-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.db");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenInitializedAsync(cancellationToken);
            await using var checkpoint = connection.CreateCommand();
            checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            await checkpoint.ExecuteNonQueryAsync(cancellationToken);
            File.Copy(_databasePath, backupPath, false);
            return backupPath;
        }
        finally { _gate.Release(); }
    }

    private async Task<SqliteConnection> OpenInitializedAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString());
        await connection.OpenAsync(cancellationToken);
        await using var setup = connection.CreateCommand();
        setup.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA foreign_keys=ON;
            CREATE TABLE IF NOT EXISTS run_records (
                id TEXT PRIMARY KEY NOT NULL,
                occurred_at_utc TEXT NOT NULL,
                event_type TEXT NOT NULL,
                state TEXT NOT NULL,
                summary TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_run_records_occurred_at ON run_records(occurred_at_utc DESC);
            """;
        await setup.ExecuteNonQueryAsync(cancellationToken);
        return connection;
    }
}
