import { timingSafeEqual, createHash } from 'node:crypto';

// NAV has its own credential, not a device token. It cannot enroll nodes,
// export host keys or create a new SSH grant on a remote computer.
export function authorizedNav(request, tokenHash, subject, identity) {
  const match = /^TboxNav ([A-Za-z0-9_-]{43})$/.exec(request.headers.get('authorization'));
  if (!match || !/^[a-f0-9]{64}$/.test(tokenHash) || request.headers.has('cookie')) return false;
  if (!timingSafeEqual(createHash('sha256').update(match[1]).digest(), Buffer.from(tokenHash, 'hex'))) return false;
  return typeof subject === 'string' && identity.isLinkedSubject(subject);
}

const uuid = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/;
const stale = () => { throw new Error('Refresh device list first'); };
const invalid = () => { throw new TypeError('Invalid management request'); };

export function openManagement({ db, transaction, current, bump, active, revoke, validateAlias }) {
  db.exec(`
    CREATE TABLE IF NOT EXISTS nav_pause (device_id TEXT PRIMARY KEY) STRICT;
    CREATE TABLE IF NOT EXISTS ssh_channel (
      id TEXT PRIMARY KEY, source TEXT NOT NULL, target TEXT NOT NULL,
      started INTEGER NOT NULL, seen INTEGER NOT NULL, ended INTEGER,
      path TEXT, latency INTEGER, stopping INTEGER NOT NULL DEFAULT 0
    ) STRICT;
    CREATE INDEX IF NOT EXISTS channel_seen ON ssh_channel(seen);
  `);
  function cleanup(now) {
    db.prepare('DELETE FROM ssh_channel WHERE seen < ?').run(now - 30 * 86400000);
    db.exec('DELETE FROM ssh_channel WHERE id IN (SELECT id FROM ssh_channel ORDER BY seen DESC LIMIT -1 OFFSET 500)');
  }
  function devices() {
    return transaction(() => ({
      revision: current(),
      devices: db.prepare(`SELECT id AS deviceId, node_id AS nodeId, name, alias, platform,
          CASE WHEN host_key_id IS NULL THEN 'off'
          WHEN id IN (SELECT device_id FROM nav_pause) THEN 'paused' ELSE 'allowed' END AS receive
        FROM device WHERE revoked=0 ORDER BY alias`).all(),
    }));
  }
  function change(body) {
    return transaction(() => {
      const { action, deviceId, revision } = body;
      if (revision !== current()) stale();
      if (!uuid.test(deviceId)) invalid();
      if (action === 'remove') return revoke(deviceId, revision);
      const device = db.prepare('SELECT host_key_id FROM device WHERE id=? AND revoked=0').get(deviceId);
      if (!device) stale();
      if (action === 'edit') {
        validateAlias(body.alias);
        if (typeof body.name !== 'string' || !body.name.trim() || body.name.length > 50 ||
            /[\x00-\x1f\x7f]/.test(body.name)) invalid();
        db.prepare('UPDATE device SET name=?,alias=? WHERE id=?').run(body.name.trim(), body.alias, deviceId);
      } else if (action === 'pause' || action === 'resume') {
        if (!device.host_key_id) stale();
        const result = action === 'pause'
          ? db.prepare('INSERT OR IGNORE INTO nav_pause VALUES(?)').run(deviceId)
          : db.prepare('DELETE FROM nav_pause WHERE device_id=?').run(deviceId);
        if (!result.changes) stale();
      } else invalid();
      return bump();
    });
  }
  function report(peer, { channelId, targetId, ended, path, latency }) {
    if (!uuid.test(channelId) || !uuid.test(targetId) || typeof ended !== 'boolean' ||
        ![null, 'direct', 'relay'].includes(path) ||
        !(path === null ? latency === null : Number.isInteger(latency) && latency >= 0 && latency <= 60000)) invalid();
    return transaction(() => {
      const source = active(peer).id;
      if (source === targetId) invalid();
      const now = Date.now();
      const existing = db.prepare('SELECT * FROM ssh_channel WHERE id=?').get(channelId);
      if (existing && (existing.source !== source || existing.target !== targetId || existing.ended !== null)) invalid();
      if (!existing) {
        if (!db.prepare(`SELECT 1 FROM device WHERE id=? AND revoked=0 AND host_key_id IS NOT NULL
            AND id NOT IN (SELECT device_id FROM nav_pause)`).get(targetId)) invalid();
        db.prepare(`INSERT INTO ssh_channel (id,source,target,started,seen,ended,path,latency)
          VALUES (?,?,?,?,?,?,?,?)`).run(channelId, source, targetId, now, now, ended ? now : null, path, latency);
        cleanup(now);
      } else {
        db.prepare(`UPDATE ssh_channel SET seen=?, ended=?, path=coalesce(?,path),
          latency=coalesce(?,latency) WHERE id=?`).run(now, ended ? now : null, path, latency, channelId);
      }
      return { disconnect: existing?.stopping === 1 && !ended };
    });
  }
  function history() {
    const now = Date.now();
    cleanup(now);
    return db.prepare(`SELECT id, source, target, started, seen, ended, path, latency,
      CASE WHEN ended IS NOT NULL THEN 'ended' WHEN seen < ? THEN 'unknown'
        WHEN stopping=1 THEN 'stopping' ELSE 'active' END AS state
      FROM ssh_channel ORDER BY started DESC LIMIT 100`).all(now - 45000);
  }
  function disconnect(id) {
    if (!uuid.test(id)) invalid();
    const result = db.prepare(`UPDATE ssh_channel SET stopping=1
      WHERE id=? AND ended IS NULL AND stopping=0 AND seen>=?`).run(id, Date.now() - 45000);
    if (!result.changes) stale();
  }
  return { devices, change, report, history, disconnect, cleanup };
}
