using System.Collections.Immutable;

namespace Tbox.Core.Ssh;

// The receiver's local choice is authoritative. SystemAccountId is a stable OS ID.
public sealed record SshTarget(Guid OwnerId, Guid DeviceId, string SystemAccountId);

// Each field comes from an independent check by the trusted transport adapter.
// No peer-supplied source ID, display name, address or username is accepted.
public readonly record struct VerifiedPeer(string NetworkNodeId, string CredentialId);
public sealed record SshGrant(Guid OwnerId, Guid DeviceId, VerifiedPeer Peer);

// Full set of allowed source devices for a single target, not a patch.
// An empty set keeps the receiver active. Receiver denial is explicit.
public sealed record SshSnapshot(SshTarget Target, long Revision, ImmutableArray<SshGrant> Sources);

public enum SshDecision { UnknownCheck, InvalidSnapshot, StaleSnapshot, Synchronized, Denied, Granted, ReceiverDenied }

// One instance per receiving account. All sockets, including VS Code forwarding
// sockets, have independent local channel IDs. The host owns the actual I/O.
public sealed class SshAccessPolicy
{
    private sealed record PendingOpen(Guid ChannelId, VerifiedPeer Peer);

    private readonly Lock sync = new();
    private readonly SshTarget target;
    private readonly Dictionary<Guid, PendingOpen?> checks = [];
    private readonly Dictionary<Guid, SshGrant> open = [];
    private readonly HashSet<Guid> closing = [];
    private SshSnapshot? snapshot;
    private bool synchronized;
    private bool disabled;

    public SshAccessPolicy(SshTarget target, SshSnapshot? lastAccepted = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target.OwnerId == Guid.Empty || target.DeviceId == Guid.Empty ||
            !IsValidIdentifier(target.SystemAccountId))
            throw new ArgumentException("Missing local authorization scope.", nameof(target));

        this.target = target;
        if (lastAccepted is not null && !IsValid(lastAccepted))
            throw new ArgumentException("Invalid saved authorization scope.", nameof(lastAccepted));
        // A restored revision prevents rollback, but cannot authorize any connection on its own.
        snapshot = lastAccepted;
    }

    public SshSnapshot? LastAccepted { get { lock (sync) return snapshot; } }
    public ImmutableArray<Guid> PendingClosures { get { lock (sync) return [.. closing]; } }

    public Guid BeginRefresh()
    {
        lock (sync)
        {
            if (disabled) return Guid.Empty;
            var check = Guid.NewGuid();
            checks.Add(check, null);
            return check;
        }
    }

    // Each open requires its own fresh control-plane response, even for the same peer.
    public Guid? BeginOpen(Guid channelId, VerifiedPeer? verifiedPeer, Guid targetId, string accountId)
    {
        lock (sync)
        {
            if (!synchronized || closing.Count != 0 || channelId == Guid.Empty ||
                targetId != target.DeviceId || accountId != target.SystemAccountId ||
                verifiedPeer is not { } peer || !IsValid(peer) || open.ContainsKey(channelId) ||
                checks.Values.Any(p => p?.ChannelId == channelId))
                return null;

            var check = Guid.NewGuid();
            checks.Add(check, new PendingOpen(channelId, peer));
            return check;
        }
    }

    public void CancelCheck(Guid check)
    {
        lock (sync) checks.Remove(check);
    }

    public void ControlUnavailable()
    {
        lock (sync)
        {
            synchronized = false;
            checks.Clear(); // Late responses from the previous control connection cannot restore access.
            // Keep established channels, including direct SSH, until transport loss or revalidation.
        }
    }

    // The adapter must authenticate the response and bind it to this exact check.
    public SshDecision CompleteCheck(Guid check, SshSnapshot incoming)
    {
        lock (sync)
        {
            if (!checks.Remove(check, out var request))
                return SshDecision.UnknownCheck;
            if (!IsValid(incoming))
                return SshDecision.InvalidSnapshot;
            if (snapshot is not null)
            {
                if (incoming.Revision < snapshot.Revision)
                    return SshDecision.StaleSnapshot;
                if (incoming.Revision == snapshot.Revision &&
                    !snapshot.Sources.ToHashSet().SetEquals(incoming.Sources))
                    return SshDecision.InvalidSnapshot;
            }

            snapshot = incoming;
            synchronized = true;
            var allowed = incoming.Sources.ToHashSet();
            foreach (var (channelId, grant) in open)
                if (!allowed.Contains(grant))
                    closing.Add(channelId);

            if (request is null)
                return SshDecision.Synchronized;
            if (closing.Count != 0)
                return SshDecision.Denied;
            var match = incoming.Sources.FirstOrDefault(g => g.Peer == request.Peer);
            if (match is null)
                return SshDecision.Denied;

            open.Add(request.ChannelId, match);
            return SshDecision.Granted;
        }
    }

    // Use only for an authenticated refusal of this receiving device or account.
    // Transport errors and expired control sessions are handled by ControlUnavailable.
    public SshDecision ReceiverDenied(Guid check)
    {
        lock (sync)
        {
            if (!checks.ContainsKey(check)) return SshDecision.UnknownCheck;
            DisableReceiverCore();
            return SshDecision.ReceiverDenied;
        }
    }

    // Local revocation takes effect even when the VPS is unreachable.
    // Stop using this instance when the receiver is disabled or its OS account changes.
    public void DisableReceiver()
    {
        lock (sync) DisableReceiverCore();
    }

    private void DisableReceiverCore()
    {
        disabled = true;
        synchronized = false;
        checks.Clear();
        closing.UnionWith(open.Keys);
    }

    public bool CanForward(Guid channelId)
    {
        lock (sync) return open.ContainsKey(channelId) && !closing.Contains(channelId);
    }

    // A host may acknowledge closure only after the corresponding transport has stopped.
    public void ChannelClosed(Guid channelId)
    {
        lock (sync)
        {
            if (!open.Remove(channelId))
            {
                var pending = checks.FirstOrDefault(p => p.Value?.ChannelId == channelId);
                checks.Remove(pending.Key);
            }
            closing.Remove(channelId);
        }
    }

    private static bool IsValidIdentifier(string? value) =>
        value is { Length: > 0 and <= 256 } &&
        !IsBoundaryWhitespace(value[0]) && !IsBoundaryWhitespace(value[^1]) &&
        !value.Any(c => c is < ' ' or (char)127);

    // JavaScript trim() also removes the BOM, but not NEXT LINE.
    private static bool IsBoundaryWhitespace(char c) =>
        c == (char)0xfeff || (c != (char)0x85 && char.IsWhiteSpace(c));

    private static bool IsValid(VerifiedPeer peer) =>
        IsValidIdentifier(peer.NetworkNodeId) && IsValidIdentifier(peer.CredentialId);

    private bool IsValid(SshSnapshot info)
    {
        if (info is null || info.Target != target || info.Revision is < 1 or > 9_007_199_254_740_991 || info.Sources.IsDefault)
            return false;

        var ids = new HashSet<Guid>();
        var nodes = new HashSet<string>(StringComparer.Ordinal);
        var credentials = new HashSet<string>(StringComparer.Ordinal);
        foreach (var grant in info.Sources)
            if (grant is null || grant.OwnerId != target.OwnerId || grant.DeviceId == target.DeviceId ||
                grant.DeviceId == Guid.Empty || !IsValid(grant.Peer) || !ids.Add(grant.DeviceId) ||
                !nodes.Add(grant.Peer.NetworkNodeId) || !credentials.Add(grant.Peer.CredentialId))
                return false;

        return true;
    }
}
