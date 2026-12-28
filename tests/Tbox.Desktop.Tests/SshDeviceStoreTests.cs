using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Tbox.Desktop.Platform;
using Tbox.Desktop.Ssh;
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
    public void InterruptedRevocationSuppressesThePreviousGrantWithoutStoringAnotherCredential()
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsWindows()) return;
        var store = new SshDeviceStore(Folder);
        var previous = PendingGrant();
        try
        {
            store.Save(JsonSerializer.Serialize(previous));
            var existing = Directory.GetFiles(Folder);
            foreach (var leaving in new[] { false, true })
            {
                // Simulate termination or a locked keychain after recording the decision
                // but before replacing the credential containing FirstSync = true.
                store.MarkRevocation(leaving);
                store.MarkRevocation(leaving);
                var restored = JsonSerializer.Deserialize<SshPageClient.Membership>(new SshDeviceStore(Folder).Load()!)!;
                Assert.Null(restored.LocalAccount);
                Assert.False(restored.FirstSync);
                Assert.Equal(leaving, restored.Leaving);
                Assert.Equal(previous.Device, restored.Device);
                Assert.All(Directory.GetFiles(Folder).Except(existing), file => Assert.Equal(0, new FileInfo(file).Length));
            }
            var fresh = PendingGrant();
            store.Save(JsonSerializer.Serialize(fresh));
            Assert.Equal(fresh, JsonSerializer.Deserialize<SshPageClient.Membership>(new SshDeviceStore(Folder).Load()!));
            Assert.Equal(existing, Directory.GetFiles(Folder));
        }
        finally { store.Delete(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnwritableStorageStillPublishesRevocationAndWarnsAboutRestart(bool leaving)
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsWindows()) return;
        File.WriteAllText(Folder, "blocked");
        var revoked = PendingGrant().WithReceiver(null) with { Leaving = leaving };
        var publishes = 0;
        var error = await Assert.ThrowsAsync<SshMessageException>(() => SshPageClient.PersistRevocationAsync(
            new SshDeviceStore(Folder), revoked, Task.CompletedTask, () =>
            {
                publishes++;
                return Task.FromException(new HttpRequestException());
            }));
        Assert.Equal(1, publishes);
        Assert.Contains("未能确认服务端撤销", error.Message);
        Assert.Contains("重启后可能重新接收", error.Message);
        Assert.Equal("blocked", File.ReadAllText(Folder));
    }

    [Fact]
    public async Task ServerOnlyRevocationInvalidatesLogoutButCannotReplaceAnUnsavedOptOut()
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsWindows()) return;
        File.WriteAllText(Folder, "blocked");
        var revoked = PendingGrant().WithReceiver(null);
        Task Publish(bool leaving) => SshPageClient.PersistRevocationAsync(new SshDeviceStore(Folder),
            revoked with { Leaving = leaving }, Task.CompletedTask, () => Task.CompletedTask);
        var warning = await Assert.ThrowsAsync<SshMessageException>(() => Publish(false));
        Assert.Contains("重启后可能重新接收", warning.Message);
        await Publish(true);
    }

    [Fact]
    public async Task FailedHelperStopCannotPreventCredentialReplacementOrServerNotification()
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsWindows()) return;
        var store = new SshDeviceStore(Folder);
        var previous = PendingGrant();
        try
        {
            store.Save(JsonSerializer.Serialize(previous));
            var revoked = previous.WithReceiver(null);
            var publishes = 0;
            await Assert.ThrowsAsync<IOException>(() => SshPageClient.PersistRevocationAsync(store, revoked,
                Task.FromException(new IOException()), () => { publishes++; return Task.CompletedTask; }));
            Assert.Equal(1, publishes);
            Assert.Equal(revoked, JsonSerializer.Deserialize<SshPageClient.Membership>(new SshDeviceStore(Folder).Load()!));
        }
        finally { store.Delete(); }
    }

    private static SshPageClient.Membership PendingGrant() => new("https://test.invalid/", "https://net.invalid",
        "tbox-local", new(Guid.NewGuid(), "owner", false, false), "Tbox",
        new(Guid.NewGuid(), "1", Guid.NewGuid().ToString("N")), "501", FirstSync: true);

    [SupportedOSPlatform("windows")]
    private static void AssertPrivateAcl(FileSystemSecurity security)
    {
        using var identity = WindowsIdentity.GetCurrent();
        Assert.Equal(identity.User, security.GetOwner(typeof(SecurityIdentifier)));
        Assert.True(security.AreAccessRulesProtected);
        var rule = Assert.Single(security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>());
        Assert.Equal(identity.User, rule.IdentityReference);
        Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
        Assert.Equal(FileSystemRights.FullControl, rule.FileSystemRights);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FreshDeviceKeyBelongsToCurrentUserAndIsReusedOnRestart(bool host)
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsWindows()) return;
        new SshDeviceStore(Folder).Prepare();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ssh = new SshOpenSsh(Root, Folder);
        var published = await ssh.GenerateAsync(host, timeout.Token);
        Assert.StartsWith("ssh-ed25519 ", published);
        var key = new FileInfo(host ? ssh.HostPath : ssh.IdentityPath);
        var original = await File.ReadAllBytesAsync(key.FullName, timeout.Token);
        Assert.NotEmpty(original);
        if (OperatingSystem.IsWindows()) AssertPrivateAcl(key.GetAccessControl());
        else Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, key.UnixFileMode);

        var reopened = new SshOpenSsh(Root, Folder);
        Assert.Equal(published, await reopened.GenerateAsync(host, timeout.Token));
        var restored = await File.ReadAllBytesAsync(key.FullName, timeout.Token);
        Assert.True(original.SequenceEqual(restored));
        if (OperatingSystem.IsWindows()) AssertPrivateAcl(key.GetAccessControl());
        Assert.Equal(2, Directory.GetFiles(Folder).Length);
    }

    [Fact]
    public void WindowsProtectsNewUserOwnedKeyWithoutTakeOwnershipPermission()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User!;
        var key = new FileInfo(Path.Combine(Root, "new-key"));
        // Match the permissions assigned by Windows ssh-keygen for a normal desktop user.
        var security = new FileSecurity();
        security.SetOwner(owner);
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.Modify, AccessControlType.Allow));
        using (key.Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096, FileOptions.None, security)) { }

        SshDeviceStore.ProtectNewKey(key);

        AssertPrivateAcl(key.GetAccessControl());
    }

    [Fact]
    public void WindowsGrantsBelongOnlyToTheCurrentUserAfterCreationAndReplacement()
    {
        if (!OperatingSystem.IsWindows()) return;
        var store = new SshDeviceStore(Folder);
        foreach (var value in new[] { "{}", """{"updated":true}""" })
        {
            store.Save(value);
            var file = Assert.Single(new DirectoryInfo(Folder).GetFiles());
            AssertPrivateAcl(new DirectoryInfo(Folder).GetAccessControl());
            AssertPrivateAcl(file.GetAccessControl());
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
