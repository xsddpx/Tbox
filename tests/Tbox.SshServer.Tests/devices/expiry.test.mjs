import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { DatabaseSync } from 'node:sqlite';
import { test } from 'node:test';
import { openControl } from '../../../src/Tbox.SshServer/devices/control.mjs';
import { enrollmentLifetime, openHeadscale } from '../../../src/Tbox.SshServer/devices/headscale.mjs';
import { AccessDenied, openRegistry } from '../../../src/Tbox.SshServer/devices/registry.mjs';

const origin = 'https://login.invalid';
const user = { id: '7' };
const ownerId = randomUUID();
const identity = { ownerId, async getOwnerSession() { return { ownerId, sessionId: 's' }; } };
const peer = id => ({ ownerId, networkNodeId: id, credentialId: 'credential-' + id });

function fixture(t) {
  const dir = mkdtempSync(join(tmpdir(), 'tbox-enrollment-'));
  const databasePath = join(dir, 'devices.sqlite');
  const state = { now: Date.now(), nodes: [], deletes: [], detail: n => n, remove: () => 204 };
  t.mock.method(Date, 'now', () => state.now);
  const registries = [];
  t.after(() => {
    for (const registry of registries) registry.close();
    rmSync(dir, { recursive: true, force: true });
  });
  const endpoint = 'http://127.0.0.1:9912';
  const network = openHeadscale({ endpoint, apiKey: randomUUID(), userId: user.id, controlUrl: 'https://net.invalid' });
  t.mock.method(globalThis, 'fetch', async (url, { method }) => {
    if (url === endpoint + '/api/v1/node' && method === 'GET') {
      return state.failList ? new Response(null, { status: 503 }) : Response.json({ nodes: state.nodes });
    }
    const id = url.slice((endpoint + '/api/v1/node/').length);
    const node = state.nodes.find(n => n.id === id);
    if (method === 'GET') return Response.json({ node: await state.detail(node) });
    if (method === 'DELETE') {
      state.deletes.push(id);
      return new Response(null, { status: await state.remove(node) });
    }
    throw Error('Unexpected request');
  });
  function open() {
    const registry = openRegistry({ ownerId, databasePath });
    registries.push(registry);
    return { registry, control: openControl({ origin, identity, registry, network }) };
  }
  function issue(registry, keyId, session = 'session-' + keyId) {
    const expires = state.now + enrollmentLifetime;
    registry.reserve(session, expires);
    registry.assign(session, keyId, expires);
    const node = {
      id: String(100 + Number(keyId)), user, createdAt: new Date(state.now + 10).toISOString(),
      registerMethod: 'REGISTER_METHOD_AUTH_KEY',
      preAuthKey: { id: keyId, user, expiration: new Date(expires).toISOString(), used: true },
    };
    state.nodes.push(node);
    return node;
  }
  return { state, databasePath, network, open, issue };
}

test('failed issuance releases its reservation and a late response cannot consume a replacement', async t => {
  const { state, network, open } = fixture(t);
  const { registry, control } = open();
  const start = () => control.handler(new Request(origin + '/device/start', {
    method: 'POST', body: '{}', headers: { origin, 'content-type': 'application/json' },
  }));
  network.issue = async () => { throw Error('offline'); };
  assert.equal((await start()).status, 503);
  const late = Promise.withResolvers();
  network.issue = () => late.promise;
  const first = start();
  assert.equal((await start()).status, 403);
  state.now += enrollmentLifetime;
  const replacement = Promise.withResolvers();
  network.issue = () => replacement.promise;
  const retry = start();
  assert.equal((await start()).status, 403);
  late.resolve({ id: '22', key: randomUUID() });
  assert.equal((await first).status, 403);
  replacement.resolve({ id: '23', key: randomUUID() });
  assert.equal((await retry).status, 200);
  assert.equal(registry.pending('s'), '23');
  assert.equal(registry.expiredTickets().length, 0);
});

test('existing databases keep completed sessions consumed and release only stale reservations', async t => {
  const { databasePath, open, state } = fixture(t);
  const old = new DatabaseSync(databasePath);
  old.exec(`CREATE TABLE enrollment(session_id TEXT PRIMARY KEY, preauth_id TEXT UNIQUE, expires INTEGER NOT NULL) STRICT;
    INSERT INTO enrollment VALUES ('completed','1',0),('held',NULL,1),('abandoned','2',1)`);
  old.close();
  const { registry, control } = open();
  state.failList = true;
  await control.cleanup();
  assert.deepEqual(registry.expiredTickets().map(x => x.keyId), ['2']);
  const expires = state.now + enrollmentLifetime;
  assert.throws(() => registry.reserve('completed', expires), AccessDenied);
  registry.reserve('held', expires);
  registry.reserve('abandoned', expires);
  assert.throws(() => registry.assign('abandoned', '2', expires), AccessDenied);
  registry.assign('abandoned', '3', expires);
  state.failList = false;
  await open().control.cleanup();
  assert.equal(registry.pending('abandoned'), '3');
  assert.deepEqual(registry.expiredTickets(), []);
  assert.deepEqual(state.deletes, []);
});

test('only unambiguous new nodes with this owner and exact expired ticket qualify for deletion', async t => {
  const { state, open, issue } = fixture(t);
  const { registry, control } = open();
  const node = id => issue(registry, String(id));
  node(1);
  node(2).user = { id: '8' };
  node(3).preAuthKey.user = { id: '8' };
  node(4).preAuthKey.expiration = new Date(state.now + enrollmentLifetime + 1).toISOString();
  node(5).createdAt = new Date(state.now - 1).toISOString();
  node(6).preAuthKey.reusable = true;
  node(7).preAuthKey = null;
  node(8).registerMethod = 'REGISTER_METHOD_OIDC';
  node(13).preAuthKey.createdAt = new Date(state.now + 100).toISOString();
  delete node(14).registerMethod;
  const duplicate = node(9);
  state.nodes.push({ ...duplicate, id: '909' });
  const existing = node(10);
  registry.enroll(peer(existing.id), 'registered');
  const completed = node(11);
  registry.enroll(peer(completed.id), 'finished', {
    sessionId: 'session-11', keyId: '11', tokenHash: randomUUID(), name: 'Finished', platform: 'macOS',
  });
  state.nodes.push({ ...completed, id: '999', preAuthKey: { ...completed.preAuthKey, id: '999' } });
  state.now += enrollmentLifetime - 1;
  node(12);
  await control.cleanup();
  assert.deepEqual(state.deletes, []);
  state.now++;
  await control.cleanup();
  assert.deepEqual(state.deletes, ['101']);
  assert.equal(registry.pending('session-12'), '12');
  assert.equal(registry.list(peer(existing.id)).devices.length, 2);
  assert.throws(() => registry.reserve('session-11', state.now + enrollmentLifetime), AccessDenied);
});

test('a late node appears on retry, ownership and local registration are checked again before DELETE', async t => {
  const { state, open, issue } = fixture(t);
  const { registry, control } = open();
  const second = open();
  issue(registry, '1');
  issue(registry, '2');
  const late = issue(registry, '3');
  state.nodes.pop();
  state.now += enrollmentLifetime;
  state.detail = node => {
    if (node.id === '101') return { ...node, user: { id: '8' } };
    if (node.id === '102') second.registry.enroll(peer(node.id), 'just-registered');
    return node;
  };
  await control.cleanup();
  assert.deepEqual(state.deletes, []);
  state.nodes.push(late);
  await second.control.cleanup();
  assert.deepEqual(state.deletes, ['103']);
  assert.equal(registry.list(peer('102')).devices.length, 1);
});

test('concurrent sweeps and a same-session retry preserve the new ticket while a failed deletion is retried', async t => {
  const { state, open, issue } = fixture(t);
  const { registry, control } = open();
  const first = issue(registry, '1', 's');
  state.now += enrollmentLifetime;
  issue(registry, '2', 's');
  assert.throws(() => registry.enroll(peer(first.id), 'old-finish', {
    sessionId: 's', keyId: '1', tokenHash: randomUUID(), name: 'Old', platform: 'macOS',
  }), AccessDenied);
  const second = open();
  const deleting = Promise.withResolvers(), unblock = Promise.withResolvers();
  state.remove = () => { deleting.resolve(); return unblock.promise; };
  const sweep = control.cleanup();
  assert.equal(control.cleanup(), sweep);
  await deleting.promise;
  await second.control.cleanup();
  assert.throws(() => second.registry.enroll(peer(first.id), 'racing'), AccessDenied);
  assert.deepEqual(state.deletes, ['101']);
  unblock.resolve(503);
  await sweep;
  assert.deepEqual(registry.expiredTickets().map(x => x.keyId), ['1']);
  state.remove = () => 404;
  await second.control.cleanup();
  assert.deepEqual(state.deletes, ['101', '101']);
  assert.deepEqual(registry.expiredTickets(), []);
  assert.equal(registry.pending('s'), '2');
});

test('an interrupted sweep can resume after the lease without accepting stale completion', async t => {
  const { state, open, issue } = fixture(t);
  const { registry } = open();
  const node = issue(registry, '1');
  state.now += enrollmentLifetime;
  const [ticket] = registry.expiredTickets();
  const oldLease = registry.claimExpired(ticket, node.id);
  const second = open();
  await second.control.cleanup();
  assert.deepEqual(state.deletes, []);
  state.now += 60_000;
  const nextLease = second.registry.claimExpired(ticket, node.id);
  registry.settleExpired(ticket, oldLease, true);
  second.registry.settleExpired(ticket, nextLease, false);
  await second.control.cleanup();
  assert.deepEqual(state.deletes, [node.id]);
  assert.deepEqual(registry.expiredTickets(), []);
});
