using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LaserDrawing.Persistence;

public sealed record VersionedDocument<T>(int SchemaVersion, string CreatedByVersion, string ContentHash, T Content);

public sealed class VersionedJsonStore
{
    public async Task SaveAsync<T>(string path, T content, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(content);
        var document = new VersionedDocument<T>(1, "0.1", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))), content);
        var temporary = path + ".tmp";
        await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(document), cancellationToken);
        File.Move(temporary, path, true);
    }

    public async Task<VersionedDocument<T>> LoadAsync<T>(string path, CancellationToken cancellationToken) =>
        JsonSerializer.Deserialize<VersionedDocument<T>>(await File.ReadAllTextAsync(path, cancellationToken)) ?? throw new InvalidDataException("配置文件格式无效。");
}
