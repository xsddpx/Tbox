import { createHash, randomBytes } from 'node:crypto';
import { enrollmentLifetime } from './headscale.mjs';
import { AccessDenied, validateAlias } from './registry.mjs';

const digest = value => createHash('sha256').update(value).digest('hex');
const invalid = () => { throw new TypeError('Invalid request'); };
function name(value) {
  if (typeof value !== 'string' || !value.trim() || value.length > 50 || /[\x00-\x1f\x7f]/u.test(value)) invalid();
  return value.trim();
}
function key(value) {
  if (typeof value !== 'string' || !/^ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAI[A-P][A-Za-z0-9+/]{42}$/.test(value)) invalid();
  return value;
}
function account(value) {
  if (typeof value !== 'string' || !/^[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,63}$/.test(value) ||
      /^(root|administrator|0)$/i.test(value)) invalid();
  return value;
}
function json(data, status = 200) {
  return Response.json(data, { status, headers: { 'cache-control': 'no-store' } });
}

export function openControl({ identity, registry, network, origin }) {
  // Revocation is durable before requesting the separate Headscale deletion.
  // A failed deletion is retried, even after a server restart.
  let sweeping;
  function cleanup() {
    return sweeping ??= (async () => {
      for (const id of registry.cleanupQueue()) {
        try { await network.remove(id); registry.cleaned(id); } catch { /* retry */ }
      }
      const tickets = registry.expiredTickets();
      if (!tickets.length) return;
      let orphans;
      try { orphans = await network.orphans(tickets); } catch { return; }
      for (const ticket of tickets) {
        const id = orphans.get(ticket.keyId);
        // Allow time for a registration in flight at expiration to appear.
        if (!id && Date.now() < ticket.expires + enrollmentLifetime) continue;
        if (id) {
          try { if (!await network.confirmOrphan(id, ticket)) continue; }
          catch { continue; }
        }
        // No await between the final local registration check and issuing DELETE.
        const lease = registry.claimExpired(ticket, id ?? null);
        if (!lease) continue;
        try {
          if (id) await network.remove(id);
          registry.settleExpired(ticket, lease, true);
        } catch {
          registry.settleExpired(ticket, lease, false);
        }
      }
    })().finally(() => { sweeping = null; });
  }
  async function handle(request) {
    const url = new URL(request.url);
    if (url.origin !== origin || request.headers.get('origin') !== origin) return json({}, 403);
    if (request.method !== 'POST' || !/^application\/json(?:\s*;|$)/i.test(request.headers.get('content-type'))) {
      return json({}, 400);
    }
    const body = await request.json().catch(() => null);
    if (!body || Array.isArray(body) || typeof body !== 'object') invalid();
    const route = url.pathname;
    if (route === '/device/profile') {
      const profile = await identity.getProfile(request.headers);
      return profile ? json(profile) : json({}, 401);
    }
    if (route === '/device/start' || route === '/device/finish') {
      const session = await identity.getOwnerSession(request.headers);
      if (!session || session.ownerId !== identity.ownerId) return json({}, 401);
      if (route === '/device/start') {
        const expires = Date.now() + enrollmentLifetime;
        registry.reserve(session.sessionId, expires);
        try {
          const ticket = await network.issue(expires);
          registry.assign(session.sessionId, ticket.id, expires);
          return json({ control: network.controlUrl, authKey: ticket.key });
        } catch (error) {
          registry.cancelReservation(session.sessionId, expires);
          throw error;
        }
      }
      // No node ID, owner, or device ID supplied by the requester is trusted.
      const keyId = registry.pending(session.sessionId);
      const nodes = (await network.nodes()).filter(n => n.keyId === keyId);
      if (nodes.length !== 1 || !nodes[0].online || !nodes[0].address) return json({ pending: true }, 409);
      if (!['macOS', 'Windows'].includes(body.platform)) invalid();
      validateAlias(body.alias);
      const token = randomBytes(32).toString('base64url');
      const info = registry.enroll({
        ownerId: identity.ownerId, networkNodeId: nodes[0].id, credentialId: key(body.publicKey),
      }, body.alias, {
        sessionId: session.sessionId, keyId, name: name(body.name),
        tokenHash: digest(token), platform: body.platform,
      });
      return json({ ...info, token, nodeId: nodes[0].id });
    }
    const match = /^Bearer ([\w-]{43})$/.exec(request.headers.get('authorization'));
    if (!match) return json({}, 401);
    const peer = registry.authenticate(digest(match[1]));
    if (route === '/device/snapshot') return json(registry.snapshot(peer, body.systemAccountId));
    if (route === '/device/list') {
      const nodes = new Map((await network.nodes()).map(n => [n.id, n]));
      const directory = registry.directory(peer);
      const devices = directory.devices.map(d => {
        const n = nodes.get(d.nodeId);
        return { ...d, address: n?.address, online: Boolean(n?.online && n?.address), lastSeen: n?.lastSeen };
      });
      return json({ revision: directory.revision, devices, profile: identity.getOwnerProfile() });
    }
    if (route === '/device/settings') {
      if (typeof body.receive !== 'boolean' || body.unattended !== false) invalid();
      const revision = registry.configureReceiver(peer, body.receive ? {
        systemAccountId: account(body.systemAccountId), hostKeyId: key(body.hostKey), unattended: false,
      } : null, body.revision, {
        name: name(body.name), alias: body.alias, loginName: body.receive ? account(body.loginName) : null,
      });
      return json({ revision });
    }
    if (route === '/device/logout') {
      const current = registry.directory(peer);
      const local = current.devices.find(d => d.isLocal);
      const revision = registry.revoke(peer, local.deviceId, current.revision);
      await cleanup();
      return json({ revision, cleanupPending: registry.cleanupQueue().length > 0 });
    }
    if (route === '/device/remove') {
      const revision = registry.revoke(peer, body.deviceId, body.revision);
      await cleanup();
      return json({ revision, cleanupPending: registry.cleanupQueue().length > 0 });
    }
    return json({}, 404);
  }

  return {
    cleanup,
    async handler(request) {
      try { return await handle(request); }
      catch (error) {
        if (error instanceof AccessDenied) return json({ denied: true }, 403);
        if (error.message === 'Refresh device list first' || error.errcode === 2067) return json({}, 409);
        if (error instanceof TypeError && !error.cause) return json({}, 400);
        return json({}, 503);
      }
    },
  };
}
