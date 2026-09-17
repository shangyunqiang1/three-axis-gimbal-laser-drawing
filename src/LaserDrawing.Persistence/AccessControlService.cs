using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using LaserDrawing.Application;

namespace LaserDrawing.Persistence;

/// <summary>Local role authentication. Passwords are persisted only as salted PBKDF2 hashes.</summary>
public sealed class AccessControlService : IRoleAccessControl
{
    private const int Iterations = 210_000;
    private readonly string _path;
    private AccessControlDocument _document;

    public AccessControlService(string path)
    {
        _path = path;
        _document = LoadOrCreate(path, out var created);
        CreatedInitialAccounts = created;
    }

    public bool CreatedInitialAccounts { get; }

    public bool Verify(string role, string password)
    {
        var account = _document.Accounts.SingleOrDefault(candidate => candidate.Role == role);
        if (account is null || string.IsNullOrEmpty(password)) return false;

        var actual = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(account.Salt), Iterations, HashAlgorithmName.SHA256, 32);
        return CryptographicOperations.FixedTimeEquals(actual, Convert.FromBase64String(account.Hash));
    }

    public void ChangePassword(string role, string password)
    {
        if (role is not (UserRoles.Engineer or UserRoles.Administrator)) throw new InvalidOperationException("该角色不使用密码登录。");
        if (password.Length < 8) throw new InvalidOperationException("密码至少需要 8 个字符。");

        var account = _document.Accounts.Single(candidate => candidate.Role == role);
        var salt = RandomNumberGenerator.GetBytes(16);
        account.Salt = Convert.ToBase64String(salt);
        account.Hash = Convert.ToBase64String(Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32));
        account.ChangedAt = DateTimeOffset.UtcNow;
        Save();
    }

    private static AccessControlDocument LoadOrCreate(string path, out bool created)
    {
        if (File.Exists(path))
        {
            created = false;
            var document = JsonSerializer.Deserialize<AccessControlDocument>(File.ReadAllText(path))
                ?? throw new InvalidOperationException("访问控制文件为空或无效。");
            if (document.Accounts.All(account => account.Role != UserRoles.Engineer) || document.Accounts.All(account => account.Role != UserRoles.Administrator))
                throw new InvalidOperationException("访问控制文件缺少受保护角色账户。");
            return document;
        }

        created = true;
        var initial = new AccessControlDocument
        {
            Accounts = [CreateAccount(UserRoles.Engineer, "admin123"), CreateAccount(UserRoles.Administrator, "shangyunqiang")]
        };
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new InvalidOperationException("访问控制文件路径无效。"));
        File.WriteAllText(path, JsonSerializer.Serialize(initial, JsonOptions));
        return initial;
    }

    private static AccessControlAccount CreateAccount(string role, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return new()
        {
            Role = role,
            Salt = Convert.ToBase64String(salt),
            Hash = Convert.ToBase64String(Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32)),
            ChangedAt = DateTimeOffset.UtcNow
        };
    }

    private void Save()
    {
        var temporaryPath = _path + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(_document, JsonOptions));
        File.Move(temporaryPath, _path, true);
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private sealed class AccessControlDocument
    {
        public int SchemaVersion { get; init; } = 1;
        public List<AccessControlAccount> Accounts { get; init; } = [];
    }

    private sealed class AccessControlAccount
    {
        public string Role { get; init; } = "";
        public string Salt { get; set; } = "";
        public string Hash { get; set; } = "";
        public DateTimeOffset ChangedAt { get; set; }
    }
}
