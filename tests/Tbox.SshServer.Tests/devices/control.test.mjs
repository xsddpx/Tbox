import { test } from 'node:test';
import assert from 'node:assert/strict';
import { randomBytes, randomUUID } from 'node:crypto';
import { openControl } from '../../../src/Tbox.SshServer/devices/control.mjs';
import { openRegistry } from '../../../src/Tbox.SshServer/devices/registry.mjs';
import { fixture } from '../identity/fixtures.mjs';

function key() {
  const data = Buffer.concat([Buffer.from('0000000b7373682d6564323535313900000020','hex'), randomBytes(32)]);
  return 'ssh-ed25519 ' + data.toString('base64');
}
test('fresh owner sessions can enroll one verified node each and revoke without relying on Headscale availability', async t => {
  const app = await fixture(t);
  const origin = app.config.origin;
  const identity = app.service;
  const registry = openRegistry({ databasePath: ':memory:', ownerId: identity.ownerId });
  t.after(() => registry.close());
  const nodes = [];
  let offline = true;
  let seq = 0;
  const network = {
    controlUrl: 'https://net.invalid',
    async issue() { return { id: String(++seq), key: randomUUID() }; },
    async nodes() { return nodes; },
    async remove(id) {
      if (offline) throw Error('network unavailable');
      nodes.splice(nodes.findIndex(n => n.id === id), 1);
    },
  };
  const control = openControl({ identity, registry, network, origin });
  function post(route, body, { user, token } = {}) {
    const headers = user?.headers() ?? new Headers();
    headers.set('origin', origin);
    headers.set('content-type', 'application/json');
    if (token) headers.set('authorization', 'Bearer ' + token);
    return control.handler(new Request(origin + '/device/' + route, {
      method: 'POST', headers, body: JSON.stringify(body),
    }));
  }
  assert.equal((await post('start', {})).status, 401);
  async function join(alias) {
    const user = await app.login();
    assert.equal((await post('start', {}, { user })).status, 200);
    assert.equal((await post('start', {}, { user })).status, 403);
    const registration = { platform: 'macOS', name: alias, alias, publicKey: key(), nodeId: '999' };
    assert.equal((await post('finish', registration, { user })).status, 409);
    const id = String(seq + 10);
    nodes.push({ id, keyId: String(seq), online: true, address: '100.64.0.' + id });
    const result = await post('finish', registration, { user });
    assert.equal(result.status, 200);
    const device = await result.json();
    assert.equal(device.nodeId, id);
    assert.equal((await post('finish', registration, { user })).status, 403);
    return { ...device, user };
  }
  const mac = await join('mac-book');
  const laptop = await join('laptop');
  const list = await (await post('list', {}, mac)).json();
  assert.equal(list.devices.length, 2);
  assert.deepEqual(list.profile, identity.getOwnerProfile());
  assert.ok(!JSON.stringify(list).includes(laptop.token));
  const settings = { revision: list.revision, alias: 'home', name: 'Home', receive: true,
    unattended: false, hostKey: key(), loginName: 'tester', systemAccountId: '501' };
  assert.equal((await post('settings', { ...settings, alias: 'a\nHost bad' }, mac)).status, 400);
  assert.equal((await post('settings', { ...settings, hostKey: key()+'\ncommand=' }, mac)).status, 400);
  assert.equal((await post('settings', { ...settings, loginName: 'root' }, mac)).status, 400);
  assert.equal((await post('settings', settings, mac)).status, 200);
  assert.equal((await post('settings', settings, mac)).status, 409);
  const snap = await (await post('snapshot', { systemAccountId: '501' }, mac)).json();
  assert.equal(snap.sources[0].peer.networkNodeId, laptop.nodeId);
  assert.equal((await post('snapshot', { systemAccountId: '501' }, laptop)).status, 403);
  const removed = await post('remove', { deviceId: laptop.deviceId, revision: snap.revision }, mac);
  assert.equal((await removed.json()).cleanupPending, true);
  assert.equal((await post('list', {}, laptop)).status, 403);
  assert.equal((await post('start', {}, laptop)).status, 403);
  assert.deepEqual(registry.cleanupQueue(), [laptop.nodeId]);
  offline = false;
  await control.cleanup();
  assert.deepEqual(registry.cleanupQueue(), []);
  assert.equal(nodes[0].id, mac.nodeId);
  assert.equal((await post('logout', { deviceId: laptop.deviceId }, mac)).status, 200);
  assert.equal((await post('list', {}, mac)).status, 403);
  assert.equal(nodes.length, 0);
});
