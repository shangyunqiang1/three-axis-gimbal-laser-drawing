using System.IO;
using System.Text.Json;
using LaserDrawing.App;

namespace LaserDrawing.Application.Tests;

public sealed class BatchPlaylistStoreTests
{
    [Fact]
    public void Round_trips_the_playlist_and_its_settings()
    {
        var path = Path.Combine(Path.GetTempPath(), $"batch-playlist-{Guid.NewGuid():N}.json");
        var store = new BatchPlaylistStore(path, new InMemoryTextFileStore(path, JsonSerializer.Serialize(BatchPlaylist.Default)));

        store.Save(new BatchPlaylist(BatchPlaylist.CurrentSchemaVersion, Loop: true, DwellSeconds: 12,
            [new("内置图案", "star"), new("自定义图案", "abc123"), new("内置图案", "star")]));
        var load = store.Load();

        Assert.Null(load.Error);
        Assert.True(load.Playlist.Loop);
        Assert.Equal(12, load.Playlist.DwellSeconds);
        Assert.Equal(3, load.Playlist.Entries.Count);   // the same image twice is legitimate
        Assert.Equal("自定义图案", load.Playlist.Entries[1].Kind);
        Assert.Equal("abc123", load.Playlist.Entries[1].Id);
    }

    [Fact]
    public void Reports_a_damaged_file_instead_of_blocking_startup()
    {
        foreach (var contents in new[] { "{ not json", "{\"SchemaVersion\":99,\"Loop\":false,\"DwellSeconds\":5,\"Entries\":[]}",
            "{\"SchemaVersion\":1,\"Loop\":false,\"DwellSeconds\":5,\"Entries\":[{\"Kind\":\"别的来源\",\"Id\":\"x\"}]}" })
        {
            var path = Path.Combine(Path.GetTempPath(), $"batch-playlist-{Guid.NewGuid():N}.json");
            var store = new BatchPlaylistStore(path, new InMemoryTextFileStore(path, contents));

            var load = store.Load();

            Assert.Empty(load.Playlist.Entries);
            Assert.Contains("播放清单读取失败", load.Error);
        }
    }

    [Fact]
    public void Refuses_to_store_an_out_of_range_dwell()
    {
        var path = Path.Combine(Path.GetTempPath(), $"batch-playlist-{Guid.NewGuid():N}.json");
        var fileStore = new InMemoryTextFileStore(path, JsonSerializer.Serialize(BatchPlaylist.Default));
        var store = new BatchPlaylistStore(path, fileStore);
        var before = fileStore.Contents;

        Assert.Throws<InvalidOperationException>(() =>
            store.Save(new BatchPlaylist(BatchPlaylist.CurrentSchemaVersion, true, 3601, [])));
        Assert.Equal(before, fileStore.Contents);
    }
}
