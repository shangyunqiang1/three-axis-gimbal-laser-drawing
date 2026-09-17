namespace LaserDrawing.Application;

public static class UserRoles
{
    public const string Operator = "演示操作员";
    public const string Engineer = "设备工程师";
    public const string Administrator = "维护管理员";
}

public interface IRoleAccessControl
{
    bool CreatedInitialAccounts { get; }
    bool Verify(string role, string password);
    void ChangePassword(string role, string password);
}

public interface ITextFileStore
{
    bool Exists(string path);
    string ReadAllText(string path);
    void WriteAllTextAtomically(string path, string contents);
}
