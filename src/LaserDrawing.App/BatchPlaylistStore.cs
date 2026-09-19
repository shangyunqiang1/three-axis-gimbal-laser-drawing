using System.Text.Json;
using LaserDrawing.Application;

namespace LaserDrawing.App;

/// <summary>One playlist slot. Built-in ids are the shipped pattern ids; custom ids are saved-pattern ids.</summary>
public sealed record BatchPlaylistEntry(string Kind, string Id);

/// <summary>
/// The batch demo playlist: which images play, whether the list repeats forever, and how long the
/// laser stays off between images. The same paper setup and recipe apply to the whole list.
/// </summary>
public sealed record BatchPlaylist(int SchemaVersion, bool Loop, int DwellSeconds, IReadOnlyList<BatchPlaylistEntry> Entries)
{
    public const int CurrentSchemaVersion = 1;

    public static BatchPlaylist Default { get; } = new(CurrentSchemaVersion, false, 5, []);
}

/// <summary>Load outcome; a damaged playlist is reported instead of throwing so startup is never blocked.</summary>
public sealed record BatchPlaylistLoad(BatchPlaylist Playlist, string? Error);

public interface IBatchPlaylistStore
{
    string Path { get; }
    BatchPlaylistLoad Load();
    void Save(BatchPlaylist playlist);
}

/// <summary>Versioned JSON playlist written atomically through the file-store port.</summary>
public sealed class BatchPlaylistStore(string path, ITextFileStore textFileStore) : IBatchPlaylistStore
{
    private const int MaximumDwellSeconds = 3600;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string Path { get; } = System.IO.Path.GetFullPath(path);

    public BatchPlaylistLoad Load()
    {
        if (!textFileStore.Exists(Path))
        {
            Save(BatchPlaylist.Default);
            return new(BatchPlaylist.Default, null);
        }

        try
        {
            var playlist = JsonSerializer.Deserialize<BatchPlaylist>(textFileStore.ReadAllText(Path), JsonOptions)
                ?? throw new InvalidOperationException("播放清单文件为空或无效。");
            return new(Validate(playlist), null);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return new(BatchPlaylist.Default, $"播放清单读取失败：{error.Message}");
        }
    }

    public void Save(BatchPlaylist playlist) =>
        textFileStore.WriteAllTextAtomically(Path, JsonSerializer.Serialize(Validate(playlist), JsonOptions));

    private static BatchPlaylist Validate(BatchPlaylist playlist)
    {
        if (playlist.SchemaVersion != BatchPlaylist.CurrentSchemaVersion)
            throw new InvalidOperationException("不支持的播放清单版本。");
        if (playlist.DwellSeconds < 0 || playlist.DwellSeconds > MaximumDwellSeconds)
            throw new InvalidOperationException($"图间间隔必须在 0 到 {MaximumDwellSeconds} 秒之间。");
        foreach (var entry in playlist.Entries ?? [])
        {
            if (string.IsNullOrWhiteSpace(entry.Id)) throw new InvalidOperationException("播放清单包含缺少标识的条目。");
            if (entry.Kind is not ("内置图案" or "自定义图案")) throw new InvalidOperationException("播放清单包含无法识别的图案来源。");
        }
        return playlist with { Entries = (playlist.Entries ?? []).ToArray() };
    }
}
