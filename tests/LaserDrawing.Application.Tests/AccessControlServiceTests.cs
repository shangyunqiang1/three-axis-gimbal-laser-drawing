using System.IO;
using LaserDrawing.Application;
using LaserDrawing.Persistence;

namespace LaserDrawing.Application.Tests;

public sealed class AccessControlServiceTests
{
    [Fact]
    public void Initial_accounts_authenticate_and_password_changes_persist()
    {
        var directory = Path.Combine(Path.GetTempPath(), "LaserDrawingTests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "access-control.json");
        try
        {
            var access = new AccessControlService(path);

            Assert.True(access.CreatedInitialAccounts);
            Assert.True(access.Verify(UserRoles.Engineer, "admin123"));
            Assert.True(access.Verify(UserRoles.Administrator, "shangyunqiang"));
            Assert.False(access.Verify(UserRoles.Engineer, "wrong-password"));

            access.ChangePassword(UserRoles.Engineer, "new-engineer-password");
            var reloaded = new AccessControlService(path);

            Assert.False(reloaded.CreatedInitialAccounts);
            Assert.True(reloaded.Verify(UserRoles.Engineer, "new-engineer-password"));
            Assert.False(reloaded.Verify(UserRoles.Engineer, "admin123"));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
