using Tbox.Core.Ssh;
using Xunit;

namespace Tbox.Core.Tests.Ssh;

public sealed class SshAccessPolicyTests
{
    private static readonly SshTarget Target = new(Guid.NewGuid(), Guid.NewGuid(), "local-account-id");
    private static readonly SshGrant Mac = new(Target.OwnerId, Guid.NewGuid(), new("node-A", "credential-A"));
    private static readonly SshGrant Other = new(Target.OwnerId, Guid.NewGuid(), new("node-B", "credential-B"));
    private static readonly SshSnapshot Initial = new(Target, 1, [Mac, Other]);
    private static readonly SshSnapshot Revoked = new(Target, 2, [Other]);

    private static SshAccessPolicy Ready()
    {
        var policy = new SshAccessPolicy(Target);
        Assert.Equal(SshDecision.Synchronized, policy.CompleteCheck(policy.BeginRefresh(), Initial));
        return policy;
    }

    private static Guid? Request(SshAccessPolicy policy, Guid channel, VerifiedPeer? peer) =>
        policy.BeginOpen(channel, peer, Target.DeviceId, Target.SystemAccountId);

    private static Guid Begin(SshAccessPolicy policy, Guid channel, SshGrant grant) =>
        Assert.IsType<Guid>(Request(policy, channel, grant.Peer));

    private static Guid Connect(SshAccessPolicy policy, SshGrant grant)
    {
        var channel = Guid.NewGuid();
        var check = Begin(policy, channel, grant);
        Assert.False(policy.CanForward(channel));
        Assert.Equal(SshDecision.Granted, policy.CompleteCheck(check, Initial));
        Assert.True(policy.CanForward(channel));
        return channel;
    }

    [Fact]
    public void OnlyVerifiedPeerAndExactReceiverAndSystemAccountAreAccepted()
    {
        var policy = Ready();
        var c = Guid.NewGuid();
        Assert.Null(Request(policy, c, null));
        Assert.Null(Request(policy, c, default(VerifiedPeer)));
        Assert.Null(Request(policy, Guid.Empty, Mac.Peer));
        Assert.Null(policy.BeginOpen(c, Mac.Peer, Other.DeviceId, Target.SystemAccountId));
        Assert.Null(policy.BeginOpen(c, Mac.Peer, Target.DeviceId, "administrator"));
        foreach (var impostor in new VerifiedPeer[]
        {
            new(Mac.Peer.NetworkNodeId, Other.Peer.CredentialId),
            new(Other.Peer.NetworkNodeId, Mac.Peer.CredentialId),
            new("unregistered", "unknown"),
            new("node-a", "credential-A")
        })
        {
            var check = Assert.IsType<Guid>(Request(policy, c, impostor));
            Assert.Equal(SshDecision.Denied, policy.CompleteCheck(check, Initial));
            Assert.False(policy.CanForward(c));
        }
    }

    [Fact]
    public void ForeignScopeDuplicateIdsAndEmptyEvidenceCannotUpdateTrustedState()
    {
        var policy = Ready();
        var existing = Connect(policy, Mac);
        var invalid = new SshSnapshot[]
        {
            new(Target with { OwnerId = Guid.NewGuid() }, 2, []),
            new(Target with { DeviceId = Guid.NewGuid() }, 2, []),
            new(Target with { SystemAccountId = "another" }, 2, []),
            new(Target, 2, default),
            new(Target, 0, []),
            new(Target, 2, [Mac with { OwnerId = Guid.NewGuid() }]),
            new(Target, 2, [Mac with { DeviceId = Target.DeviceId }]),
            new(Target, 2, [Mac with { DeviceId = Guid.Empty }]),
            new(Target, 2, [Mac with { Peer = default }]),
            new(Target, 2, [Mac, Other with { DeviceId = Mac.DeviceId }]),
            new(Target, 2, [Mac, Other with { Peer = new("node-A", "credential-B") }]),
            new(Target, 2, [Mac, Other with { Peer = new("node-B", "credential-A") }])
        };
        foreach (var snapshot in invalid)
        {
            var channel = Guid.NewGuid();
            Assert.Equal(SshDecision.InvalidSnapshot, policy.CompleteCheck(Begin(policy, channel, Mac), snapshot));
            Assert.Same(Initial, policy.LastAccepted);
            Assert.True(policy.CanForward(existing));
            Assert.False(policy.CanForward(channel));
        }
    }

    [Fact]
    public void LossOfControlKeepsLiveChannelsButBlocksNewOpensAndRejectsLateResponses()
    {
        var policy = Ready();
        var existing = Connect(policy, Mac);
        var dropped = Connect(policy, Other);
        var stale = Begin(policy, Guid.NewGuid(), Mac);
        var lateRefresh = policy.BeginRefresh();
        policy.ControlUnavailable();
        policy.ChannelClosed(dropped);
        Assert.True(policy.CanForward(existing));
        Assert.False(policy.CanForward(dropped));
        Assert.Null(Request(policy, dropped, Other.Peer));
        Assert.Null(Request(policy, Guid.NewGuid(), Mac.Peer));
        Assert.Equal(SshDecision.UnknownCheck, policy.CompleteCheck(stale, Initial));
        Assert.Equal(SshDecision.UnknownCheck, policy.CompleteCheck(lateRefresh, Initial));
        var recovery = policy.BeginRefresh();
        Assert.Null(Request(policy, dropped, Other.Peer));
        Assert.Equal(SshDecision.Synchronized, policy.CompleteCheck(recovery, Initial));
        Assert.True(policy.CanForward(existing));
        Assert.True(policy.CanForward(Connect(policy, Other)));
    }

    [Fact]
    public void RecoveryClosesEveryRevokedChannelAndLeavesOtherDeviceConnected()
    {
        var policy = Ready();
        var terminal = Connect(policy, Mac);
        var editor = Connect(policy, Mac);
        var forwarding = Connect(policy, Mac);
        var other = Connect(policy, Other);
        policy.ControlUnavailable();
        Assert.Equal(SshDecision.Synchronized, policy.CompleteCheck(policy.BeginRefresh(), Revoked));
        Assert.Equal(3, policy.PendingClosures.Length);
        foreach (var channel in new[] { terminal, editor, forwarding })
        {
            Assert.False(policy.CanForward(channel));
            Assert.Contains(channel, policy.PendingClosures);
            Assert.Null(Request(policy, Guid.NewGuid(), Other.Peer));
            policy.ChannelClosed(channel);
        }
        Assert.Empty(policy.PendingClosures);
        Assert.True(policy.CanForward(other));
        Assert.Equal(SshDecision.Denied, policy.CompleteCheck(Begin(policy, Guid.NewGuid(), Mac), Revoked));
        Assert.Equal(SshDecision.Granted, policy.CompleteCheck(Begin(policy, Guid.NewGuid(), Other), Revoked));
    }

    [Fact]
    public void RemovedPermissionNeverReopensAnOldSocketEvenWhenGrantedAgain()
    {
        var policy = Ready();
        var channel = Connect(policy, Mac);
        Assert.Equal(SshDecision.Synchronized, policy.CompleteCheck(policy.BeginRefresh(), Revoked));
        Assert.Equal(SshDecision.Synchronized, policy.CompleteCheck(policy.BeginRefresh(), Initial with { Revision = 3 }));
        Assert.False(policy.CanForward(channel));
        Assert.Equal(channel, Assert.Single(policy.PendingClosures));
        policy.ChannelClosed(channel);
        Assert.False(policy.CanForward(channel));
    }

    [Fact]
    public void OlderAndConflictingSnapshotsCannotRestoreARevokedDevice()
    {
        var policy = Ready();
        var pending = Begin(policy, Guid.NewGuid(), Mac);
        Assert.Equal(SshDecision.Synchronized, policy.CompleteCheck(policy.BeginRefresh(), Revoked));
        Assert.Equal(SshDecision.StaleSnapshot, policy.CompleteCheck(pending, Initial));
        Assert.Equal(SshDecision.InvalidSnapshot, policy.CompleteCheck(policy.BeginRefresh(), Initial with { Revision = 2 }));
        Assert.Equal(SshDecision.Denied, policy.CompleteCheck(Begin(policy, Guid.NewGuid(), Mac), Revoked));
        Assert.Same(Revoked, policy.LastAccepted);
    }

    [Fact]
    public void RestartRequiresLiveRevalidationAndCannotRollBackSavedRevision()
    {
        var policy = new SshAccessPolicy(Target, Revoked);
        Assert.Null(Request(policy, Guid.NewGuid(), Other.Peer));
        Assert.Equal(SshDecision.StaleSnapshot, policy.CompleteCheck(policy.BeginRefresh(), Initial));
        Assert.Null(Request(policy, Guid.NewGuid(), Other.Peer));
        Assert.Equal(SshDecision.Synchronized, policy.CompleteCheck(policy.BeginRefresh(), Revoked));
        Assert.Equal(SshDecision.Denied, policy.CompleteCheck(Begin(policy, Guid.NewGuid(), Mac), Revoked));
    }

    [Fact]
    public void ReorderedSnapshotIsEquivalentButChangedEnrollmentClosesChannels()
    {
        var policy = Ready();
        var channel = Connect(policy, Mac);
        var reordered = Initial with { Sources = [Other, Mac] };
        Assert.Equal(SshDecision.Synchronized, policy.CompleteCheck(policy.BeginRefresh(), reordered));
        Assert.True(policy.CanForward(channel));
        var changed = new SshSnapshot(Target, 2, [Mac with { Peer = new("node-A", "rotated") }, Other]);
        Assert.Equal(SshDecision.Synchronized, policy.CompleteCheck(policy.BeginRefresh(), changed));
        Assert.False(policy.CanForward(channel));
        Assert.Equal(channel, Assert.Single(policy.PendingClosures));
    }

    [Fact]
    public void ACheckIsSingleUseAndCannotBeAppliedToACancelledSocket()
    {
        var policy = Ready();
        var channel = Guid.NewGuid();
        var cancelled = Begin(policy, channel, Mac);
        Assert.Null(Request(policy, channel, Mac.Peer));
        policy.CancelCheck(cancelled);
        Assert.Equal(SshDecision.UnknownCheck, policy.CompleteCheck(cancelled, Initial));
        var dropped = Begin(policy, channel, Mac);
        policy.ChannelClosed(channel);
        Assert.Equal(SshDecision.UnknownCheck, policy.CompleteCheck(dropped, Initial));
        var check = Begin(policy, channel, Mac);
        Assert.Equal(SshDecision.Granted, policy.CompleteCheck(check, Initial));
        Assert.Equal(SshDecision.UnknownCheck, policy.CompleteCheck(check, Initial));
        Assert.Null(Request(policy, channel, Mac.Peer));
    }

    [Fact]
    public void LocalDisableImmediatelyStopsForwardingEvenIfOffline()
    {
        var policy = Ready();
        var channel = Connect(policy, Mac);
        policy.ControlUnavailable();
        policy.DisableReceiver();
        Assert.False(policy.CanForward(channel));
        Assert.Equal(channel, Assert.Single(policy.PendingClosures));
        policy.ChannelClosed(channel);
        Assert.Equal(SshDecision.UnknownCheck, policy.CompleteCheck(policy.BeginRefresh(), Initial));
        Assert.Null(Request(policy, Guid.NewGuid(), Mac.Peer));
    }

    [Fact]
    public void EmptySourceSetClosesAllChannelsButAllowsFutureRefresh()
    {
        var policy = Ready();
        var terminal = Connect(policy, Mac);
        var editor = Connect(policy, Other);
        var check = Begin(policy, Guid.NewGuid(), Other);
        var disabled = new SshSnapshot(Target, 2, []);
        Assert.Equal(SshDecision.Denied, policy.CompleteCheck(check, disabled));
        Assert.False(policy.CanForward(terminal));
        Assert.False(policy.CanForward(editor));
        Assert.Equal(2, policy.PendingClosures.Length);
        policy.ChannelClosed(terminal);
        policy.ChannelClosed(editor);
        Assert.Equal(SshDecision.Denied, policy.CompleteCheck(Begin(policy, Guid.NewGuid(), Other), disabled));
    }

    [Fact]
    public void ExplicitDenialInvalidatesEveryCheckAndClosesAllChannelsPermanently()
    {
        var policy = Ready();
        var first = Connect(policy, Mac);
        var second = Connect(policy, Other);
        var pending = Begin(policy, Guid.NewGuid(), Mac);
        var denied = policy.BeginRefresh();
        Assert.Equal(SshDecision.ReceiverDenied, policy.ReceiverDenied(denied));
        Assert.Equal(SshDecision.UnknownCheck, policy.ReceiverDenied(denied));
        Assert.Equal(SshDecision.UnknownCheck, policy.CompleteCheck(pending, Initial));
        Assert.False(policy.CanForward(first));
        Assert.False(policy.CanForward(second));
        Assert.Equal(2, policy.PendingClosures.Length);
        policy.ChannelClosed(first);
        policy.ChannelClosed(second);
        Assert.Equal(Guid.Empty, policy.BeginRefresh());
        Assert.Null(Request(policy, Guid.NewGuid(), Mac.Peer));
    }

    [Fact]
    public void LateRefusalAfterControlLossCannotDisableAFreshlyAuthorizedSession()
    {
        var policy = Ready();
        var expired = policy.BeginRefresh();
        policy.ControlUnavailable();
        Assert.Equal(SshDecision.InvalidSnapshot, policy.CompleteCheck(policy.BeginRefresh(),
            Initial with { Target = Target with { OwnerId = Guid.NewGuid() } }));
        Assert.Null(Request(policy, Guid.NewGuid(), Mac.Peer));
        Assert.Equal(SshDecision.Synchronized, policy.CompleteCheck(policy.BeginRefresh(), Initial));
        var current = Connect(policy, Mac);
        Assert.Equal(SshDecision.UnknownCheck, policy.ReceiverDenied(expired));
        Assert.True(policy.CanForward(current));
    }

    [Fact]
    public void SavedStateAndIdentifiersMustMatchTheRegistryScopeAndRange()
    {
        var policy = Ready();
        foreach (var invalid in new[] { "", " a", "a ", "a\0b", "a\u007fb", "\ufeffid", "id\n", new string('x', 257) })
        {
            Assert.Throws<ArgumentException>(() => new SshAccessPolicy(Target with { SystemAccountId = invalid }));
            Assert.Null(Request(policy, Guid.NewGuid(), new(invalid, "key")));
            var malformed = Initial with { Revision = 2, Sources = [Mac with { Peer = new("node", invalid) }] };
            Assert.Equal(SshDecision.InvalidSnapshot, policy.CompleteCheck(policy.BeginRefresh(), malformed));
        }
        Assert.Throws<ArgumentException>(() => new SshAccessPolicy(Target with { OwnerId = Guid.NewGuid() }, Initial));
        var last = Initial with
        {
            Revision = 9_007_199_254_740_991,
            Sources = [Mac with
            { Peer = new(new string('x', 256), "key") }]
        };
        Assert.Equal(SshDecision.Synchronized, policy.CompleteCheck(policy.BeginRefresh(), last));
        Assert.Equal(SshDecision.InvalidSnapshot,
            policy.CompleteCheck(policy.BeginRefresh(), last with { Revision = last.Revision + 1 }));
    }

    [Fact]
    public void WireFormatRejectsAmbiguousMissingAndUnknownProperties()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(Initial, System.Text.Json.JsonSerializerOptions.Web);
        var snapshot = SshSnapshotJson.Read(json);
        Assert.Equal(Target, snapshot.Target);
        Assert.Equal(Initial.Sources.ToArray(), snapshot.Sources.ToArray());
        foreach (var invalid in new[]
        {
            "null", "{}", json.Replace("\"revision\":1,", ""), json.Replace("\"revision\":1", "\"revision\":\"1\""),
            json.Replace("\"revision\"", "\"revision\":1,\"revision\""),
            json.Replace("\"target\"", "\"Target\""), json.Replace("\"peer\"", "\"extra\":1,\"peer\""),
            json.Replace("\"local-account-id\"", "null")
        })
            Assert.Throws<System.Text.Json.JsonException>(() => SshSnapshotJson.Read(invalid));
    }

    [Fact]
    public void ConcurrentOpensCannotOutrunNewerRevocation()
    {
        var policy = Ready();
        var pending = Enumerable.Range(0, 32).Select(_ => Guid.NewGuid())
            .Select(id => (Id: id, Check: Begin(policy, id, Mac))).ToArray();
        var revoke = policy.BeginRefresh();
        Parallel.Invoke(
            () => Parallel.ForEach(pending, p => policy.CompleteCheck(p.Check, Initial)),
            () => policy.CompleteCheck(revoke, Revoked));
        Assert.Same(Revoked, policy.LastAccepted);
        Assert.All(pending, p => Assert.False(policy.CanForward(p.Id)));
    }
}
