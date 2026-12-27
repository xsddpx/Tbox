namespace Tbox.Desktop.Views;

internal interface ISshPageService
{
    SshPageState State { get; }
    event Action? Changed;

    // Null indicates success. Errors must be safe to show to the account owner.
    Task<string?> ExecuteAsync(SshPageRequest request);
}

internal enum SshPageAction
{
    Login, Logout, Refresh, SaveSettings, Connect, OpenCode, Disconnect, Remove, LinkAccount
}

internal sealed record SshPageRequest(SshPageAction Action, string? DeviceId = null, SshLocalSettings? Settings = null,
    string? Provider = null, string? Username = null, string? Password = null)
{
    public override string ToString() => Action.ToString();
}

internal sealed record SshLocalSettings(string Name = "", string Alias = "", bool Receive = false,
    string Account = "", bool Unattended = false);

internal sealed record SshRemoteDevice(string Id, string Name, string Alias, string Platform, bool Online,
    string? Account = null, string? Session = null, string? Route = null, int? LatencyMs = null,
    string? LastSeen = null, bool PendingRemoval = false, bool Receive = true);

internal sealed record SshPageState
{
    public bool Configured { get; init; }
    public bool SignedIn { get; init; }
    public bool Online { get; init; }
    public string Username { get; init; } = "";
    public string Provider { get; init; } = "Tbox";
    public bool GitHubLinked { get; init; }
    public bool GoogleLinked { get; init; }
    public bool CanLinkAccounts { get; init; }
    public bool SupportsUnattended { get; init; }
    public bool SupportsReceive { get; init; } = true;
    public string? Message { get; init; }
    public SshLocalSettings Local { get; init; } = new();
    public IReadOnlyList<string> Accounts { get; init; } = [];
    public IReadOnlyList<SshRemoteDevice> Devices { get; init; } = [];
}
