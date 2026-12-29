using System.Net;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Tbox.Desktop.Platform;
using Tbox.Desktop.Ssh;
using Tbox.Desktop.Views;
using Xunit;
using Membership = Tbox.Desktop.Ssh.SshPageClient.Membership;

namespace Tbox.Desktop.Tests.Ssh;

public class SshClientTests
{
    private static readonly SshReceiverAccount User = new("S-1-5-21-98765432-12345678-1001", "tester", "Windows",
        (_, _, _, _, _) => Task.CompletedTask);

    private static (Membership Member, SshDirectory Directory) NewDevice(SshReceiverAccount? candidate)
    {
        var profile = new SshProfile(Guid.NewGuid(), "owner", true, false);
        var device = new SshEnrollment(Guid.NewGuid(), "42", Guid.NewGuid().ToString("N"));
        var member = Membership.Enroll("https://test.invalid/", "https://net.invalid", "tbox-local",
            profile, "GitHub", device, candidate);
        var platform = candidate?.Platform ?? "Windows";
        var local = new SshDevice(device.DeviceId, device.NodeId, true, platform, "home", "Home", true,
            "100.64.0.1", null, null, null);
        return (member, new(7, [local], profile));
    }

    [Theory]
    [InlineData("Windows")]
    [InlineData("macOS")]
    public void NewSignInPublishesOnlyForTheVerifiedCurrentAccount(string platform)
    {
        var user = platform == "Windows" ? User : User with { Id = "501", Platform = platform };
        var (member, directory) = NewDevice(user);
        var restored = JsonSerializer.Deserialize<Membership>(JsonSerializer.Serialize(member))!;
        Assert.True(restored.FirstSync);
        Assert.Equal(user.Id, restored.LocalAccount);
        Assert.Equal(new SshLocalSettings("Home", "home", true, user.Login),
            restored.InitialReceiver(directory, user));
        Assert.Null((restored with { Leaving = true }).InitialReceiver(directory, user));
        Assert.Null(restored.InitialReceiver(directory, user with { Id = "different" }));
        Assert.False(restored.AfterRefresh(directory, user with { Id = "different" }).FirstSync);
        var local = directory.Devices[0];
        foreach (var existing in new[] { local with { Platform = "Other" }, local with { HostKey = "existing" },
            local with { LoginName = "existing" } })
        {
            var updated = directory with { Devices = [existing] };
            Assert.Null(restored.InitialReceiver(updated, user));
            Assert.False(restored.AfterRefresh(updated, user).FirstSync);
        }
        Assert.Throws<SshDeniedException>(() => restored.InitialReceiver(directory with
            { Profile = directory.Profile with { OwnerId = Guid.NewGuid() } }, user));
        Assert.Throws<SshDeniedException>(() => restored.InitialReceiver(directory with
            { Devices = [local with { NodeId = "other" }] }, user));
        Assert.Throws<SshDeniedException>(() => restored.InitialReceiver(directory with
            { Devices = [local with { DeviceId = Guid.NewGuid() }] }, user));
    }

    [Fact]
    public void UnknownLocalIdentityAtSignInNeverGrantsAccessToAnotherUserOnRestart()
    {
        var (member, directory) = NewDevice(null);
        Assert.False(member.FirstSync);
        Assert.Null(member.LocalAccount);
        Assert.Null(member.AfterRefresh(directory, User).InitialReceiver(directory, User));
    }

    [Fact]
    public void FailedProbeAtSignInPreservesPendingConsentAndAllowsExplicitOptOut()
    {
        var (member, directory) = NewDevice(User);
        var updated = directory with { Profile = directory.Profile with { GoogleLinked = true } };
        Assert.Null(member.InitialReceiver(updated, null));
        Assert.True(member.AfterRefresh(updated, null).FirstSync);
        Assert.False(member.WithReceiver(null).AfterRefresh(updated, null).FirstSync);
        var saved = JsonSerializer.Serialize(member.AfterRefresh(updated, User));
        var restored = JsonSerializer.Deserialize<Membership>(saved)!;
        Assert.Equal(updated.Profile, restored.Profile);
        Assert.True(restored.FirstSync);
        Assert.True(restored.Matches(User));
        Assert.Null(restored.InitialReceiver(updated, null));
        Assert.NotNull(restored.InitialReceiver(updated, User));
        var disabled = restored.WithReceiver(null).AfterRefresh(updated, User);
        Assert.False(disabled.FirstSync);
        Assert.False(disabled.Matches(User));
        Assert.Null(disabled.InitialReceiver(updated, User));
    }

    [Fact]
    public void ReopeningNeverPublishesANewGrantOrUndoesAnExplicitOptOut()
    {
        var (member, directory) = NewDevice(User);
        var enabled = member.WithReceiver(User.Id);
        var disabled = enabled.WithReceiver(null);
        var legacy = JsonSerializer.Serialize(new { member.Origin, member.Control, member.Hostname,
            member.Profile, member.Provider, member.Device, LocalAccount = (string?)null, Leaving = false });
        foreach (var (saved, expected) in new (string, string?)[]
        {
            (JsonSerializer.Serialize(enabled), User.Id),
            (JsonSerializer.Serialize(disabled), null),
            (legacy, null)
        })
        {
            var restored = JsonSerializer.Deserialize<Membership>(saved)!.AfterRefresh(directory, User);
            Assert.False(restored.FirstSync);
            Assert.Null(restored.InitialReceiver(directory, User));
            Assert.Equal(expected != null, restored.Matches(User));
            Assert.Equal(expected, restored.LocalAccount);
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request);
    }

    [Theory]
    [InlineData("administrator", false)]
    [InlineData("Root", false)]
    [InlineData("0", false)]
    [InlineData("-name", false)]
    [InlineData("two words", false)]
    [InlineData("user.a_b", true)]
    [InlineData("S-1-5-21-98765432-12345678-1001", true)]
    public void ReceiverUsesTheSameAccountRestrictionsAsTheServer(string account, bool allowed)
    {
        Assert.Equal(allowed, SshReceiverAccount.ValidName(account));
    }

    [Fact]
    public void WindowsLoginPreservesSafeNamesAndMapsOnlySupportedUsers()
    {
        foreach (var name in new[] { "", " \t", "aDmInIsTrAtOr", "ROOT", "0" })
            Assert.Null(SshReceiverAccount.WindowsLogin(name));
        foreach (var name in new[] { "Owner_1.test-user", "_local", "tbox-user", new string('u', 64) })
            Assert.Equal(name, SshReceiverAccount.WindowsLogin(name));
        foreach (var name in new[] { "用户", "Someone Else", "my@example.com", new string('u', 65) })
            Assert.Equal("tbox-user", SshReceiverAccount.WindowsLogin(name));
    }

    [Fact]
    public void SharedWindowsProtocolNameCannotGrantAccessToAnotherSid()
    {
        var owner = User with { Login = SshReceiverAccount.WindowsLogin("用户")! };
        var another = User with { Id = "S-1-5-21-98765432-12345678-1002",
            Login = SshReceiverAccount.WindowsLogin("Someone Else")! };
        var (member, directory) = NewDevice(owner);
        Assert.Equal(owner.Login, another.Login);
        Assert.Equal(owner.Id, member.LocalAccount);
        Assert.Equal("tbox-user", member.InitialReceiver(directory, owner)?.Account);
        Assert.Null(member.InitialReceiver(directory, another));
        Assert.False(member.WithReceiver(owner.Id).Matches(another));
    }

    [Fact]
    public async Task ReceiverProbeHonorsCancellationBeforeStartingTheHelper()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SshReceiverAccount.ResolveAsync(stop.Token));
        Assert.Equal(stop.Token, error.CancellationToken);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, true)]
    [InlineData(HttpStatusCode.Conflict, false)]
    public async Task OnlyPermanentSettingsRejectionCancelsAutomaticOptIn(HttpStatusCode status, bool permanent)
    {
        using var api = new SshApi(new("https://test.invalid"), CancellationToken.None,
            new Handler(_ => Task.FromResult(new HttpResponseMessage(status))));
        var error = await Assert.ThrowsAsync<SshMessageException>(() => api.SendAsync("device/settings", new { }, "test"));
        Assert.Equal(permanent, error.InvalidSettings);
    }

    [Theory]
    [InlineData("http://login.invalid")]
    [InlineData("https://user@login.invalid")]
    [InlineData("https://login.invalid/tbox")]
    public void NeverPassesSignInToInsecureOrAmbiguousOrigins(string url)
    {
        Assert.Throws<ArgumentException>(() => new SshApi(new(url), CancellationToken.None));
        using var desktop = new SshPageClient(url, Path.GetTempPath());
        Assert.False(desktop.State.Configured);
    }

    [Fact]
    public async Task NoServiceNeverPretendsToSignInOrCreatesLocalFiles()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using var desktop = new SshPageClient(null, path);
        var error = await desktop.ExecuteAsync(new(SshPageAction.Login, Provider: "GitHub"));
        Assert.NotNull(error);
        Assert.False(desktop.State.SignedIn);
        Assert.False(Directory.Exists(path));
    }

    [AvaloniaFact]
    public async Task ImmediateLoginWaitsForOneStartupProbeBeforeRunning()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var probe = new TaskCompletionSource<SshReceiverAccount?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var desktop = new SshPageClient("https://test.invalid", path, token =>
        {
            calls++;
            return probe.Task.WaitAsync(token);
        });
        var login = desktop.ExecuteAsync(new(SshPageAction.Login, Provider: "unsupported"));
        Assert.False(login.IsCompleted);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, calls);
        Assert.Null(desktop.State.Message);
        Assert.False(login.IsCompleted);
        probe.SetResult(null);
        Assert.Equal("请选择登录方式。", await login.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.False(desktop.State.SupportsReceive);
        Assert.False(desktop.State.SignedIn);
        await desktop.ExecuteAsync(new(SshPageAction.Refresh));
        Assert.Equal(1, calls);
        Assert.False(Directory.Exists(path));
    }

    [AvaloniaFact]
    public async Task WaitingForACredentialDialogDoesNotBlockTheUiOrReleaseQueuedRequests()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var decision = new ManualResetEventSlim();
        using var desktop = new SshPageClient("https://test.invalid", path,
            _ => Task.FromResult<SshReceiverAccount?>(null), () =>
            {
                entered.SetResult(Dispatcher.UIThread.CheckAccess());
                if (!decision.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
                return null;
            });
        Dispatcher.UIThread.RunJobs();
        var queued = desktop.ExecuteAsync(new(SshPageAction.Refresh));
        try
        {
            Assert.False(await entered.Task.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.True(desktop.State.Restoring);
            Assert.False(desktop.State.SignedIn);
            Assert.False(queued.IsCompleted);
            var rendered = false;
            Dispatcher.UIThread.Post(() => rendered = true);
            Dispatcher.UIThread.RunJobs();
            Assert.True(rendered);
        }
        finally { decision.Set(); }
        Assert.Equal("请登录后刷新设备列表。", await queued.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.False(desktop.State.Restoring);
        Assert.False(Directory.Exists(path));
    }

    [AvaloniaFact]
    public async Task ClosingDuringStartupCancelsPendingLogin()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var probe = new TaskCompletionSource<SshReceiverAccount?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probeToken = CancellationToken.None;
        var desktop = new SshPageClient("https://test.invalid", path, token =>
        {
            probeToken = token;
            return probe.Task.WaitAsync(token);
        });
        var updates = 0;
        desktop.Changed += () => updates++;
        Dispatcher.UIThread.RunJobs();
        Assert.True(probeToken.CanBeCanceled);
        var login = desktop.ExecuteAsync(new(SshPageAction.Login, Provider: "unsupported"));
        Assert.False(login.IsCompleted);
        desktop.Dispose();
        Assert.True(probeToken.IsCancellationRequested);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => login.WaitAsync(TimeSpan.FromSeconds(3)));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, updates);
        Assert.False(Directory.Exists(path));
    }

    [Fact]
    public async Task ShortAndWhitespacePasswordsAreUnmodifiedAndNotIncludedInDiagnostics()
    {
        var id = Guid.NewGuid();
        string? expected = null;
        using var api = new SshApi(new("https://test.invalid"), CancellationToken.None, new Handler(async req =>
        {
            Assert.Equal("https://test.invalid", req.Headers.GetValues("Origin").Single());
            var body = await req.Content!.ReadAsStringAsync();
            if (req.RequestUri!.AbsolutePath == "/device/profile")
            {
                Assert.Equal("{}", body);
                return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
                    { ownerId = id, username = "sample", googleLinked = true, githubLinked = false })) };
            }
            Assert.Equal("/api/auth/sign-in/username", req.RequestUri.AbsolutePath);
            using var data = JsonDocument.Parse(body);
            Assert.Equal(expected, data.RootElement.GetProperty("password").GetString());
            return new(HttpStatusCode.OK) { Content = new StringContent("{}") };
        }));
        var request = new SshPageRequest(SshPageAction.Login, Provider: "Tbox", Username: "sample", Password: "");
        await Assert.ThrowsAsync<SshMessageException>(() => api.SignInAsync(request));
        foreach (var value in new[] { " ", "1", " 密 码 ", new string('x', 400) })
        {
            expected = value;
            var result = await api.SignInAsync(request with { Password = value });
            Assert.Equal(id, result.OwnerId);
            Assert.True(result.GoogleLinked);
            Assert.Equal("Login", (request with { Password = value }).ToString());
        }
    }

    [Theory]
    [InlineData("Google")]
    [InlineData("GitHub")]
    public async Task UnavailableProviderReturnsImmediatelyWithoutLaunchingBrowser(string provider)
    {
        using var api = new SshApi(new("https://test.invalid"), CancellationToken.None, new Handler(req =>
        {
            Assert.Equal(HttpMethod.Get, req.Method);
            Assert.Equal("/desktop/start", req.RequestUri!.AbsolutePath);
            Assert.Contains("provider=" + provider.ToLowerInvariant(), req.RequestUri.Query);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
        }));
        var error = await Assert.ThrowsAsync<SshMessageException>(() =>
            api.SignInAsync(new(SshPageAction.Login, Provider: provider)));
        Assert.Contains("使用 Tbox 账号登录", error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EnrollmentClosesLoginAndRollsBackOnlyWhenStorageFails(bool storageFails)
    {
        var calls = new List<string>();
        var grant = new SshEnrollment(Guid.NewGuid(), "42", Guid.NewGuid().ToString("N"));
        using var api = new SshApi(new("https://test.invalid"), CancellationToken.None, new Handler(req =>
        {
            var route = req.RequestUri!.AbsolutePath;
            calls.Add(route);
            if (route == "/device/logout")
                Assert.Equal(grant.Token, req.Headers.Authorization?.Parameter);
            else Assert.Null(req.Headers.Authorization);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(route == "/device/finish" ? JsonSerializer.Serialize(grant) : "{}")
            });
        }));
        var registration = api.RegisterAsync(new { }, device =>
        {
            Assert.Equal(grant, device);
            if (storageFails) throw new UnauthorizedAccessException();
        });
        if (storageFails)
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => registration);
            Assert.Equal(["/device/finish", "/device/logout", "/api/auth/sign-out"], calls);
        }
        else
        {
            await registration;
            Assert.Equal(["/device/finish", "/api/auth/sign-out"], calls);
        }
    }

    [Fact]
    public void OnlyAcceptsBoundBrowserCallback()
    {
        var code = new string('a', 43);
        string request = $"GET /tbox-callback?code={code}&state=expected HTTP/1.1\r\nHost: 127.0.0.1:54000\r\n\r\n";
        Assert.Equal(code, SshApi.ParseCallback(request, 54000, "expected"));
        Assert.Null(SshApi.ParseCallback(request, 54001, "expected"));
        Assert.Null(SshApi.ParseCallback(request, 54000, "wrong"));
        Assert.Null(SshApi.ParseCallback(request.Replace("127.0.0.1", "other.invalid"), 54000, "expected"));
        Assert.Null(SshApi.ParseCallback(request.Replace("expected", "expected&state=wrong"), 54000, "expected"));
    }

    [Fact]
    public void AliasConfigRestoresExistingTextAndPinsTheHost()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var ssh = new SshOpenSsh(dir.FullName, dir.FullName);
            var folder = dir.CreateSubdirectory(".ssh");
            var config = Path.Combine(folder.FullName, "config");
            var generated = Path.Combine(folder.FullName, "tbox-hosts.conf");
            const string existing = "# Keep this line\r\nHost other\r\n  HostName other.invalid\r\n";
            File.WriteAllText(config, existing);
            var host = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAI" + new string('A', 43);
            var target = new SshDevice(Guid.NewGuid(), "3", false, "macOS", "home-mac",
                "Home", true, "100.64.0.5", "tester", host, null);
            foreach (var alias in new[] { "other", "localhost", "*", "644", "bad\ncommand", "-o" })
                Assert.Throws<SshMessageException>(() => ssh.Update([(target with { Alias = alias }, 52000)]));
            Assert.Equal(existing, File.ReadAllText(config));
            ssh.Update([(target, 52000)]);
            ssh.Update([(target, 52001)]);
            var contents = File.ReadAllText(generated);
            Assert.Contains("Port 52001", contents);
            Assert.Contains("StrictHostKeyChecking yes", contents);
            Assert.Contains("IdentityAgent none", contents);
            Assert.DoesNotContain("52000", contents);
            Assert.EndsWith(existing, File.ReadAllText(config));
            Assert.Throws<SshMessageException>(() => ssh.Update([(target with { HostKey = host[..^1] + "B" }, 52001)]));
            Assert.Throws<InvalidDataException>(() => ssh.Update([(target with { LoginName = "test\nProxyCommand" }, 52001)]));
            Assert.Equal(contents, File.ReadAllText(generated));
            ssh.Update([]);
            Assert.False(File.Exists(generated));
            Assert.Equal(existing, File.ReadAllText(config));
        }
        finally { dir.Delete(true); }
    }
}
