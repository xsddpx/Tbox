using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Tbox.Desktop.Platform;
using Xunit;

namespace Tbox.Desktop.Tests;

public sealed class SshDeviceStoreTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("tbox-ssh-store-");

    // macOS exposes its system temp directory via the /var -> /private/var link.
    private string Root => OperatingSystem.IsMacOS() && _root.FullName.StartsWith("/var/", StringComparison.Ordinal)
        ? "/private" + _root.FullName : _root.FullName;
    private string Folder => Path.Combine(Root, "device");
    public void Dispose() => _root.Delete(true);

    [Fact]
    public void MissingCredentialDoesNotCreateFoldersOrAcceptPasswords()
    {
        var store = new SshDeviceStore(Folder);
        Assert.Null(store.Load());
        store.Delete();
        Assert.Throws<InvalidDataException>(() => store.Save(JsonSerializer.Serialize(new { data = new { Password = Guid.NewGuid() } })));
        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public void CurrentUserCanReopenReplaceAndDeleteAnEncryptedGrant()
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsWindows()) return;
        var store = new SshDeviceStore(Folder);
        var token = Guid.NewGuid().ToString("N");
        var first = JsonSerializer.Serialize(new { token, deviceId = Guid.NewGuid(), control = "https://test.invalid" });
        var second = JsonSerializer.Serialize(new { token = Guid.NewGuid().ToString("N"), deviceId = Guid.NewGuid() });
        try
        {
            store.Save(first);
            Assert.True(first == new SshDeviceStore(Folder).Load());
            foreach (var file in Directory.EnumerateFiles(Folder))
                Assert.Equal(-1, File.ReadAllBytes(file).AsSpan().IndexOf(Encoding.UTF8.GetBytes(token)));
            store.Save(second);
            Assert.True(second == store.Load());
            store.Delete();
            Assert.Null(store.Load());
        }
        finally { store.Delete(); }
    }

    [Fact]
    public void WindowsGrantsBelongOnlyToTheCurrentUserAfterCreationAndReplacement()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var identity = WindowsIdentity.GetCurrent();
        var store = new SshDeviceStore(Folder);
        foreach (var value in new[] { "{}", """{"updated":true}""" })
        {
            store.Save(value);
            var file = Assert.Single(new DirectoryInfo(Folder).GetFiles());
            foreach (var security in new FileSystemSecurity[] { new DirectoryInfo(Folder).GetAccessControl(), file.GetAccessControl() })
            {
                Assert.Equal(identity.User, security.GetOwner(typeof(SecurityIdentifier)));
                Assert.True(security.AreAccessRulesProtected);
                var rule = Assert.Single(security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>());
                Assert.Equal(identity.User, rule.IdentityReference);
                Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
            }
        }
    }

    [Fact]
    public void WindowsDoesNotTakeOwnershipOfAnExistingGroupOwnedGrant()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return;
        var store = new SshDeviceStore(Folder);
        store.Save("{}");
        var file = Assert.Single(new DirectoryInfo(Folder).GetFiles());
        var group = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var security = file.GetAccessControl();
        security.SetOwner(group);
        file.SetAccessControl(security);
        Assert.Throws<UnauthorizedAccessException>(() => store.Load());
        Assert.Throws<UnauthorizedAccessException>(() => store.Save("{}"));
        Assert.Throws<UnauthorizedAccessException>(store.Delete);
        Assert.Equal(group, file.GetAccessControl().GetOwner(typeof(SecurityIdentifier)));
    }

    [Fact]
    public void RejectsSymlinksAndPublicDirectories()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var real = Directory.CreateDirectory(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var link = Directory.CreateSymbolicLink(Path.Combine(Root, "link"), real.FullName);
        foreach (var path in new[] { link.FullName, Path.Combine(link.FullName, "child") })
        {
            var store = new SshDeviceStore(path);
            Assert.Throws<UnauthorizedAccessException>(() => store.Load());
            Assert.Throws<UnauthorizedAccessException>(() => store.Save("{}"));
            Assert.Throws<UnauthorizedAccessException>(store.Delete);
        }
        File.SetUnixFileMode(Folder, real.UnixFileMode | UnixFileMode.GroupRead);
        Assert.Throws<UnauthorizedAccessException>(() => new SshDeviceStore(Folder).Save("{}"));
        Assert.Empty(real.EnumerateFiles());
    }
}
