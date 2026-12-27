import { spawnSync } from 'node:child_process';
import test from 'node:test';
import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { AccessDenied, openRegistry } from '../../../src/Tbox.SshServer/devices/registry.mjs';

test('SQLite device snapshots reach the desktop policy without schema conversion', () => {
  const ownerId = randomUUID();
  const peer = name => ({ ownerId, networkNodeId: 'test-node-' + name, credentialId: 'test-cred-' + name });
  const home = peer('home');
  const a = peer('a');
  const b = peer('b');
  const settings = { systemAccountId: 'local-test', hostKeyId: 'test-host', unattended: false };
  const db = openRegistry({ ownerId, databasePath: ':memory:' });
  try {
    const { deviceId: homeId } = db.enroll(home, 'home');
    const { deviceId: aId } = db.enroll(a, 'client-a');
    const { deviceId: bId, revision } = db.enroll(b, 'client-b');
    db.configureReceiver(home, settings, revision);
    const before = db.snapshot(home, settings.systemAccountId);
    assert.equal(before.sources.length, 2);
    assert.throws(() => db.snapshot(home, 'other-user'), AccessDenied);
    assert.throws(() => db.snapshot({ ...home, ownerId: randomUUID() }, settings.systemAccountId), AccessDenied);

    db.revoke(home, aId, before.revision);
    const after = db.snapshot(home, settings.systemAccountId);
    assert.equal(after.sources.length, 1);
    assert.equal(after.sources[0].deviceId, bId);
    assert.throws(() => db.list(a), AccessDenied);
    assert.throws(() => db.enroll(a, 'renewed'), AccessDenied);

    db.configureReceiver(home, { ...settings, systemAccountId: 'other-user' }, after.revision);
    const otherAccount = db.snapshot(home, 'other-user');
    assert.throws(() => db.snapshot(home, settings.systemAccountId), AccessDenied);
    db.revoke(b, homeId, otherAccount.revision);
    assert.throws(() => db.snapshot(home, 'other-user'), AccessDenied);

    // No DTO remapping. Snapshots pass through exactly as the service emitted them.
    const contract = spawnSync('dotnet', [
      'run', '--project', 'RegistryContract.csproj', '-c', 'Release', '--no-launch-profile',
      '-p:NuGetAudit=false',
    ], {
      cwd: import.meta.dirname,
      input: JSON.stringify({ ownerId, homeId, aId, bId, before, after, otherAccount }),
      encoding: 'utf8',
      timeout: 90_000,
    });
    assert.ifError(contract.error);
    assert.equal(contract.status, 0, contract.stdout + contract.stderr);
  } finally {
    db.close();
  }
});
