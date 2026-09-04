using System;
using System.IO;
using LaserDrawing.Persistence;

namespace LaserDrawing.Application.Tests;

public sealed class SqliteRunHistoryStoreTests
{
    [Fact]
    public async Task Records_are_durable_ordered_and_backed_up()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"laser-history-{Guid.NewGuid():N}");
        var database = Path.Combine(directory, "history.db");
        try
        {
            var store = new SqliteRunHistoryStore(database);
            await store.RecordAsync(new("one", DateTimeOffset.Parse("2026-09-04T01:00:00+00:00"), "Started", "Running", "first"), CancellationToken.None);
            await store.RecordAsync(new("two", DateTimeOffset.Parse("2026-09-04T01:01:00+00:00"), "Stopped", "Ready", "second"), CancellationToken.None);

            var records = await store.GetRecentAsync(10, CancellationToken.None);
            var backup = await store.CreateBackupAsync(Path.Combine(directory, "backups"), CancellationToken.None);

            Assert.Equal(["two", "one"], records.Select(record => record.Id));
            Assert.True(File.Exists(backup));
            Assert.True(new FileInfo(backup).Length > 0);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
