import { test } from 'node:test';
import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { mkdtempSync, rmSync } from 'node:fs';
import { join } from 'node:path';
import { tmpdir } from 'node:os';
import { AccessDenied, openRegistry } from '../../../src/Tbox.SshServer/devices/registry.mjs';

const ownerId = randomUUID();
const device = () => ({ ownerId, networkNodeId: randomUUID(), credentialId: randomUUID() });
const target = () => ({ systemAccountId: 'local-user-1', hostKeyId: randomUUID(), unattended: true });

function fixture(t) {
  const dir = mkdtempSync(join(tmpdir(), 'tbox-devices-'));
  const opts = { databasePath: join(dir, 'registry.db'), ownerId };
  const db = openRegistry(opts);
  t.after(() => {
    db.close();
    rmSync(dir, { recursive: true, force: true });
  });
  const home = device(), work = device(), laptop = device();
  const h = db.enroll(home, 'home-win');
  const w = db.enroll(work, 'studio-mac');
  const l = db.enroll(laptop, 'travel-pc');
  return { opts, db, home, work, laptop, h, w, l };
}

test('only the enrolled owner and exact pair of device identities can read or change the registry', t => {
  const { db, opts, home, work, w, l } = fixture(t);
  assert.throws(() => openRegistry({ ...opts, ownerId: randomUUID() }), AccessDenied);
  for (const invalid of [null, { ...home, ownerId: randomUUID() }, { ...home, credentialId: '' },
    { ...home, credentialId: work.credentialId }, { ...home, networkNodeId: randomUUID() }]) {
    assert.throws(() => db.enroll(invalid, 'new'), AccessDenied);
    assert.throws(() => db.list(invalid), AccessDenied);
    assert.throws(() => db.configureReceiver(invalid, target(), l.revision), AccessDenied);
    assert.throws(() => db.revoke(invalid, w.deviceId, l.revision), AccessDenied);
  }
  assert.equal(db.list(home).devices.length, 3);
  assert.equal(db.list(work).revision, l.revision);
});

test('registration retries are idempotent, host aliases are literal and unique', t => {
  const { db, home, h, l } = fixture(t);
  assert.deepEqual(db.enroll(home, 'different-name'), { ...h, revision: l.revision });
  for (const alias of ['home-win', '*', '..', 'localhost', '-p', 'a b', 'A', 'a\nHost', '0', '']) {
    assert.throws(() => db.enroll(device(), alias), TypeError);
  }
  assert.equal(db.list(home).revision, l.revision);
});

test('a fresh device starts in outgoing-only mode and can publish only its own receiver', t => {
  const { db, home, work, w, h, l } = fixture(t);
  const config = target();
  assert.ok(db.list(home).devices.every(d => !d.acceptsConnections && !d.unattended));
  assert.throws(() => db.snapshot(home, config.systemAccountId), AccessDenied);
  assert.throws(() => db.configureReceiver(home, {}, l.revision), TypeError);
  const revision = db.configureReceiver(home, config, l.revision);
  const enabled = db.list(work).devices.filter(d => d.acceptsConnections);
  assert.deepEqual(enabled, [{ deviceId: h.deviceId, alias: h.alias, isLocal: false,
    acceptsConnections: true, unattended: true, hostKeyId: config.hostKeyId }]);
  const snapshot = db.snapshot(home, config.systemAccountId);
  assert.deepEqual(snapshot.target, { ownerId, deviceId: h.deviceId, systemAccountId: config.systemAccountId });
  assert.equal(snapshot.revision, revision);
  assert.deepEqual(snapshot.sources.map(d => d.deviceId).sort(), [w.deviceId, l.deviceId].sort());
  assert.throws(() => db.snapshot(home, 'administrator'), AccessDenied);
  assert.throws(() => db.snapshot(work, config.systemAccountId), AccessDenied);
  assert.throws(() => db.configureReceiver(work, config, revision), /UNIQUE/);
  assert.equal(db.list(home).revision, revision);
  db.configureReceiver(home, null, revision);
  assert.throws(() => db.snapshot(home, config.systemAccountId), AccessDenied);
  assert.ok(db.list(home).devices.every(d => !d.unattended));
});

test('revocation survives restart, cannot reuse stale device proof and leaves other devices active', t => {
  const { db, opts, home, work, laptop, w, l } = fixture(t);
  const config = target();
  const revision = db.configureReceiver(home, config, l.revision);
  const second = openRegistry(opts);
  try {
    const revoked = db.revoke(home, l.deviceId, revision);
    assert.throws(() => second.configureReceiver(home, config, revision), /Refresh/);
    assert.throws(() => second.revoke(home, w.deviceId, revision), /Refresh/);
    assert.throws(() => second.enroll(laptop, l.alias), AccessDenied);
    assert.throws(() => second.list(laptop), AccessDenied);
    assert.throws(() => second.revoke(laptop, w.deviceId, revoked), AccessDenied);
    const snap = second.snapshot(home, config.systemAccountId);
    assert.equal(snap.revision, revoked);
    assert.deepEqual(snap.sources, [{ deviceId: w.deviceId, ownerId, peer: {
      networkNodeId: work.networkNodeId, credentialId: work.credentialId,
    } }]);
    assert.notEqual(second.enroll(device(), l.alias).deviceId, l.deviceId);
    assert.throws(() => second.list(laptop), AccessDenied);
  } finally {
    second.close();
  }
});
