using System.Text.Json;
using Tbox.Core.Ssh;

using var fixture = JsonDocument.Parse(Console.In.ReadToEnd());
var root = fixture.RootElement;
var ownerId = root.GetProperty("ownerId").GetGuid();
var homeId = root.GetProperty("homeId").GetGuid();
var aId = root.GetProperty("aId").GetGuid();
var bId = root.GetProperty("bId").GetGuid();
var raw = root.GetProperty("before").GetRawText();
var before = SshSnapshotJson.Read(raw);
var after = SshSnapshotJson.Read(root.GetProperty("after").GetRawText());
var otherAccount = SshSnapshotJson.Read(root.GetProperty("otherAccount").GetRawText());
var target = new SshTarget(ownerId, homeId, "local-test");
var a = new VerifiedPeer("test-node-a", "test-cred-a");
var b = new VerifiedPeer("test-node-b", "test-cred-b");
var policy = new SshAccessPolicy(target);

static void Require(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

SshDecision Refresh(SshSnapshot snapshot) => policy.CompleteCheck(policy.BeginRefresh(), snapshot);

SshDecision Open(Guid id, VerifiedPeer peer, SshSnapshot snapshot)
{
    var check = policy.BeginOpen(id, peer, homeId, target.SystemAccountId);
    return check.HasValue ? policy.CompleteCheck(check.Value, snapshot) : SshDecision.Denied;
}

Require(before.Target == target && before.Sources.Length == 2, "Initial receiver binding");
Require(before.Sources.Contains(new SshGrant(ownerId, aId, a)), "Initial grant A");
Require(before.Sources.Contains(new SshGrant(ownerId, bId, b)), "Initial grant B");
Require(after.Revision > before.Revision && otherAccount.Revision > after.Revision, "Revision order");
Require(Refresh(before) == SshDecision.Synchronized, "Snapshot rejected");
var terminal = Guid.NewGuid();
var editor = Guid.NewGuid();
var kept = Guid.NewGuid();
Require(Open(terminal, a, before) == SshDecision.Granted, "Terminal A");
Require(Open(editor, a, before) == SshDecision.Granted, "Editor A");
Require(Open(kept, b, before) == SshDecision.Granted, "Terminal B");
Require(Open(Guid.NewGuid(), new VerifiedPeer(a.NetworkNodeId, b.CredentialId), before) == SshDecision.Denied,
    "Mixed binding");
Console.WriteLine("PASS  Node SQLite registry -> strict C# JSON decoder -> scoped grants A and B");

policy.ControlUnavailable();
Require(policy.CanForward(terminal) && policy.CanForward(kept), "Preserve direct channels");
Require(Refresh(after) == SshDecision.Synchronized, "Apply revocation");
Require(policy.PendingClosures.ToHashSet().SetEquals([terminal, editor]), "Only close A");
foreach (var channel in policy.PendingClosures) policy.ChannelClosed(channel);
Require(policy.CanForward(kept), "Preserve B");
Require(Open(Guid.NewGuid(), a, after) == SshDecision.Denied, "Revoked A not denied");
Require(Open(Guid.NewGuid(), b, after) == SshDecision.Granted, "New B login");
Require(Refresh(before) == SshDecision.StaleSnapshot && policy.LastAccepted == after, "Rollback");
Console.WriteLine("PASS  Revocation closes both A channels, B survives, old revision rejected");

Require(policy.BeginOpen(Guid.NewGuid(), b, homeId, "other-user") is null, "Wrong local account");
Require(Refresh(otherAccount) == SshDecision.InvalidSnapshot && policy.LastAccepted == after,
    "Other receiver account cannot replace pinned account");
var otherOwner = new SshAccessPolicy(target with { OwnerId = Guid.NewGuid() });
Require(otherOwner.CompleteCheck(otherOwner.BeginRefresh(), after) == SshDecision.InvalidSnapshot,
    "Other owner cannot import the snapshot");
// The registry test also verified the old receiving account gets AccessDenied.
// The transport adapter must treat explicit denial differently from an outage.
Require(policy.ReceiverDenied(policy.BeginRefresh()) == SshDecision.ReceiverDenied, "Receiver denial ignored");
Require(!policy.CanForward(kept) && policy.PendingClosures.Length == 2, "Explicit receiver denial");
Console.WriteLine("PASS  Account and owner isolated, explicit receiver disable closes all remaining channels");

foreach (var malformed in new[]
{
    raw.Replace("\"revision\"", "\"revision\":0,\"revision\""),
    raw.Replace("\"networkNodeId\"", "\"untrustedSelfReport\""),
    raw.Replace("\"systemAccountId\":\"local-test\"", "\"systemAccountId\":null")
})
{
    try
    {
        _ = SshSnapshotJson.Read(malformed);
        throw new InvalidOperationException("Malformed snapshot was accepted");
    }
    catch (JsonException) { }
}
Console.WriteLine("PASS  Duplicate fields, missing peer IDs and null OS account rejected");
