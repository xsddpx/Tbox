// Private service boundary. The identity + transport adapters must first verify
// ownerId, networkNodeId and credentialId. Never construct a peer from HTTP JSON.
import { randomUUID } from 'node:crypto';
import { DatabaseSync } from 'node:sqlite';
import { openManagement } from './management.mjs';

export class AccessDenied extends Error {
  constructor() {
    super('Device or owner not authorized');
  }
}

function validIdentifier(value) {
  return typeof value === 'string' && value.length > 0 && value.length <= 256 &&
    value.trim() === value && !/[\x00-\x1F\x7F]/u.test(value);
}

export function validateAlias(alias) {
  // Use one literal host token on both platforms. No patterns or SSH directives.
  if (typeof alias !== 'string' || !/^[a-z0-9][a-z0-9-]{0,47}$/.test(alias) ||
      alias === 'localhost' || /^\d+$/.test(alias)) {
    throw new TypeError('Invalid device alias');
  }
}

export function openRegistry({ databasePath, ownerId }) {
  if (typeof ownerId !== 'string' ||
      !/^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/.test(ownerId) ||
      ownerId === '00000000-0000-0000-0000-000000000000') throw new TypeError('Invalid owner ID');

  const db = new DatabaseSync(databasePath, { timeout: 2000 });
  function transaction(work) {
    db.exec('BEGIN IMMEDIATE');
    try {
      const result = work();
      db.exec('COMMIT');
      return result;
    } catch (error) {
      db.exec('ROLLBACK');
      throw error;
    }
  }
  try {
    db.exec(`
      PRAGMA trusted_schema = OFF;
      CREATE TABLE IF NOT EXISTS registry (
        singleton INTEGER PRIMARY KEY CHECK(singleton = 1),
        owner_id TEXT NOT NULL,
        revision INTEGER NOT NULL CHECK(revision BETWEEN 1 AND 9007199254740991)
      ) STRICT;
      CREATE TABLE IF NOT EXISTS enrollment (
        session_id TEXT PRIMARY KEY,
        preauth_id TEXT UNIQUE,
        expires INTEGER NOT NULL
      ) STRICT;
      CREATE TABLE IF NOT EXISTS expired_enrollment (
        preauth_id TEXT PRIMARY KEY,
        expires INTEGER NOT NULL,
        node_id TEXT UNIQUE,
        lease_until INTEGER NOT NULL DEFAULT 0
      ) STRICT;
      CREATE TABLE IF NOT EXISTS device (
        id TEXT PRIMARY KEY,
        node_id TEXT NOT NULL UNIQUE,
        credential_id TEXT NOT NULL UNIQUE,
        alias TEXT NOT NULL COLLATE NOCASE,
        token_hash TEXT UNIQUE,
        name TEXT,
        platform TEXT,
        login_name TEXT,
        cleanup_pending INTEGER NOT NULL DEFAULT 0,
        system_account_id TEXT,
        host_key_id TEXT,
        unattended INTEGER NOT NULL DEFAULT 0 CHECK(unattended IN (0,1)),
        revoked INTEGER NOT NULL DEFAULT 0 CHECK(revoked IN (0,1)),
        CHECK((system_account_id IS NULL) = (host_key_id IS NULL)),
        CHECK(system_account_id IS NOT NULL OR unattended = 0)
      ) STRICT;
      CREATE UNIQUE INDEX IF NOT EXISTS active_alias ON device(alias) WHERE revoked = 0;
      CREATE UNIQUE INDEX IF NOT EXISTS host_identity ON device(host_key_id) WHERE host_key_id IS NOT NULL;
    `);
    transaction(() => {
      db.prepare('INSERT OR IGNORE INTO registry VALUES(1,?,1)').run(ownerId);
      if (db.prepare('SELECT owner_id FROM registry').get().owner_id !== ownerId) throw new AccessDenied();
    });
  } catch (error) {
    db.close();
    throw error;
  }

  const current = () => db.prepare('SELECT revision FROM registry').get().revision;
  const bump = () => db.prepare('UPDATE registry SET revision=revision+1 RETURNING revision').get().revision;
  function verify(peer) {
    if (peer?.ownerId !== ownerId || !validIdentifier(peer.networkNodeId) ||
        !validIdentifier(peer.credentialId)) throw new AccessDenied();
  }
  function active(peer) {
    verify(peer);
    const row = db.prepare('SELECT * FROM device WHERE node_id=? AND credential_id=? AND revoked=0')
      .get(peer.networkNodeId, peer.credentialId);
    if (!row) throw new AccessDenied();
    return row;
  }

  // expires=0 marks a completed enrollment, including in existing databases.
  // Keep those sessions consumed. Archive only abandoned, issued tickets so a
  // retry can use the same session even while Headscale is unavailable.
  function retireExpired(now) {
    db.prepare(`INSERT INTO expired_enrollment(preauth_id, expires)
      SELECT preauth_id, expires FROM enrollment WHERE expires>0 AND expires<=? AND preauth_id IS NOT NULL`).run(now);
    db.prepare('DELETE FROM enrollment WHERE expires>0 AND expires<=?').run(now);
  }

  function revoke(deviceId, expectedRevision) {
    if (expectedRevision !== current()) throw new Error('Refresh device list first');
    const result = db.prepare(`UPDATE device SET revoked=1, unattended=0, cleanup_pending=1, token_hash=NULL,
      system_account_id=NULL, host_key_id=NULL WHERE id=? AND revoked=0`).run(deviceId);
    if (!result.changes) throw new AccessDenied();
    db.prepare('DELETE FROM nav_pause WHERE device_id=?').run(deviceId);
    return bump();
  }

  return {
    management: openManagement({ db, transaction, current, bump, active, revoke, validateAlias }),
    reserve(sessionId, expires) {
      transaction(() => {
        retireExpired(Date.now());
        const result = db.prepare('INSERT OR IGNORE INTO enrollment(session_id,expires) VALUES (?,?)')
          .run(sessionId, expires);
        if (result.changes !== 1) throw new AccessDenied();
      });
    },
    cancelReservation(sessionId, expires) {
      db.prepare('DELETE FROM enrollment WHERE session_id=? AND expires=? AND preauth_id IS NULL')
        .run(sessionId, expires);
    },
    assign(sessionId, keyId, expires) {
      if (!validIdentifier(keyId)) throw new AccessDenied();
      const result = db.prepare(`UPDATE enrollment SET preauth_id=?
        WHERE session_id=? AND expires=? AND expires>? AND preauth_id IS NULL
        AND NOT EXISTS(SELECT 1 FROM expired_enrollment WHERE preauth_id=?)`)
        .run(keyId, sessionId, expires, Date.now(), keyId);
      if (!result.changes) throw new AccessDenied();
    },
    expiredTickets() {
      return transaction(() => {
        const now = Date.now();
        retireExpired(now);
        return db.prepare(`SELECT preauth_id AS keyId, expires FROM expired_enrollment
          WHERE lease_until<=? AND expires<=?`).all(now, now);
      });
    },
    // Serialize deletion with enrollment across connections without holding a
    // SQLite write transaction open over HTTP. A crash releases the lease on
    // the next sweep. The Headscale deletion times out after five seconds.
    claimExpired({ keyId, expires }, nodeId) {
      return transaction(() => {
        const now = Date.now();
        if (nodeId && db.prepare('SELECT 1 FROM device WHERE node_id=?').get(nodeId)) {
          db.prepare('DELETE FROM expired_enrollment WHERE preauth_id=? AND expires=? AND lease_until<=?')
            .run(keyId, expires, now);
          return;
        }
        return db.prepare(`UPDATE OR IGNORE expired_enrollment SET node_id=?, lease_until=?
          WHERE preauth_id=? AND expires=? AND expires<=? AND lease_until<=? RETURNING lease_until`)
          .get(nodeId, now + 30_000, keyId, expires, now, now)?.lease_until;
      });
    },
    settleExpired({ keyId, expires }, lease, done) {
      const action = done ? 'DELETE FROM expired_enrollment' :
        'UPDATE expired_enrollment SET node_id=NULL, lease_until=0';
      db.prepare(action + ' WHERE preauth_id=? AND expires=? AND lease_until=?').run(keyId, expires, lease);
    },
    pending(sessionId) {
      const row = db.prepare('SELECT preauth_id FROM enrollment WHERE session_id=? AND expires>?')
        .get(sessionId, Date.now());
      if (!row?.preauth_id) throw new AccessDenied();
      return row.preauth_id;
    },
    authenticate(tokenHash) {
      const row = db.prepare('SELECT * FROM device WHERE token_hash=? AND revoked=0').get(tokenHash);
      if (!row) throw new AccessDenied();
      return { ownerId, networkNodeId: row.node_id, credentialId: row.credential_id };
    },
    // Called only on a fresh, successful enrollment. Tombstones prevent a
    // stale login callback from silently granting access to a revoked device.
    enroll(verifiedPeer, alias, registration) {
      verify(verifiedPeer);
      validateAlias(alias);
      const { networkNodeId, credentialId } = verifiedPeer;
      return transaction(() => {
        if (db.prepare('SELECT 1 FROM expired_enrollment WHERE node_id=? AND lease_until>?')
          .get(networkNodeId, Date.now())) throw new AccessDenied();
        if (registration) {
          const { sessionId, keyId } = registration;
          const consumed = db.prepare(`UPDATE enrollment SET expires=0
            WHERE session_id=? AND preauth_id=? AND expires>?`).run(sessionId, keyId, Date.now());
          if (consumed.changes !== 1) throw new AccessDenied();
        }
        const found = db.prepare('SELECT * FROM device WHERE node_id=? OR credential_id=?')
          .all(networkNodeId, credentialId);
        if (found.length) {
          if (registration) throw new AccessDenied();
          const existing = active(verifiedPeer);
          return { deviceId: existing.id, alias: existing.alias, revision: current() };
        }
        if (db.prepare('SELECT 1 FROM device WHERE alias=? AND revoked=0').get(alias)) {
          throw new TypeError('Device alias already in use');
        }
        const deviceId = randomUUID();
        db.prepare('INSERT INTO device (id, node_id, credential_id, alias) VALUES (?,?,?,?)')
          .run(deviceId, networkNodeId, credentialId, alias);
        if (registration) {
          db.prepare('UPDATE device SET token_hash=?, name=?, platform=? WHERE id=?')
            .run(registration.tokenHash, registration.name, registration.platform, deviceId);
        }
        return { deviceId, alias, revision: bump() };
      });
    },

    // Only the receiving computer can publish its own local account choice.
    // No passwords or private keys belong in this database.
    configureReceiver(peer, settings, expectedRevision, profile) {
      return transaction(() => {
        const device = active(peer);
        if (expectedRevision !== current()) throw new Error('Refresh device list first');
        if (settings !== null && (!validIdentifier(settings?.systemAccountId) ||
            !validIdentifier(settings.hostKeyId) || typeof settings.unattended !== 'boolean')) {
          throw new TypeError('Incomplete receiver settings');
        }
        if (profile) {
          validateAlias(profile.alias);
          if (!validIdentifier(profile.name)) throw new TypeError('Invalid name');
          db.prepare('UPDATE device SET name=?, alias=?, login_name=? WHERE id=?')
            .run(profile.name, profile.alias, settings ? profile.loginName : null, device.id);
        }
        if (!settings) db.prepare('DELETE FROM nav_pause WHERE device_id=?').run(device.id);
        db.prepare('UPDATE device SET system_account_id=?,host_key_id=?,unattended=? WHERE id=?')
          .run(settings?.systemAccountId ?? null, settings?.hostKeyId ?? null,
            settings?.unattended ? 1 : 0, device.id);
        return bump();
      });
    },

    list(peer) {
      return transaction(() => {
        const caller = active(peer);
        const rows = db.prepare(`SELECT id, alias,
          CASE WHEN id NOT IN (SELECT device_id FROM nav_pause) THEN host_key_id END AS host_key_id, unattended FROM device
          WHERE revoked=0 ORDER BY alias`).all();
        return {
          revision: current(),
          devices: rows.map(row => ({
            deviceId: row.id, alias: row.alias, isLocal: row.id === caller.id,
            acceptsConnections: row.host_key_id !== null, hostKeyId: row.host_key_id,
            unattended: Boolean(row.unattended),
          })),
        };
      });
    },

    directory(peer) {
      return transaction(() => {
        const caller = active(peer);
        const devices = db.prepare(`SELECT id AS deviceId, node_id AS nodeId, name, alias, platform,
          CASE WHEN id NOT IN (SELECT device_id FROM nav_pause) THEN host_key_id END AS hostKey,
          login_name AS loginName, unattended FROM device WHERE revoked=0 ORDER BY alias`).all();
        return { revision: current(), devices: devices.map(row => ({
          ...row, unattended: Boolean(row.unattended), isLocal: row.deviceId === caller.id,
        })) };
      });
    },
    cleanupQueue() {
      return db.prepare('SELECT node_id FROM device WHERE revoked=1 AND cleanup_pending=1').all().map(x => x.node_id);
    },
    cleaned(nodeId) {
      db.prepare('UPDATE device SET cleanup_pending=0 WHERE node_id=? AND revoked=1').run(nodeId);
    },

    revoke(peer, deviceId, expectedRevision) {
      return transaction(() => {
        active(peer);
        return revoke(deviceId, expectedRevision);
      });
    },

    // A complete list for exactly one receiving device and OS identity. An
    // unavailable control plane is different from an explicit denial.
    snapshot(peer, systemAccountId) {
      return transaction(() => {
        const target = active(peer);
        if (db.prepare('SELECT 1 FROM nav_pause WHERE device_id=?').get(target.id)) throw new AccessDenied();
        if (!validIdentifier(systemAccountId) || systemAccountId !== target.system_account_id) {
          throw new AccessDenied();
        }
        const rows = db.prepare(`SELECT id, node_id, credential_id FROM device
          WHERE revoked=0 AND id<>? ORDER BY id`).all(target.id);
        return {
          revision: current(),
          target: { ownerId, deviceId: target.id, systemAccountId },
          sources: rows.map(row => ({
            ownerId, deviceId: row.id,
            peer: { networkNodeId: row.node_id, credentialId: row.credential_id },
          })),
        };
      });
    },
    close() { db.close(); },
  };
}
