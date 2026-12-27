using System.Net;
using System.Text.Json;
using Tbox.Desktop.Platform;
using Tbox.Desktop.Ssh;
using Tbox.Desktop.Views;
using Xunit;

namespace Tbox.Desktop.Tests.Ssh;

public class SshClientTests
{
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request);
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
