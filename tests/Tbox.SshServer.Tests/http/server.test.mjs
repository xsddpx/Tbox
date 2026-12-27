import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { randomBytes, randomUUID } from 'node:crypto';
import { once } from 'node:events';
import { chmod, mkdtemp, readFile, rm, stat, symlink, writeFile } from 'node:fs/promises';
import { createServer, request } from 'node:http';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { startServer } from '../../../src/Tbox.SshServer/server.mjs';

const entry = fileURLToPath(new URL('../../../src/Tbox.SshServer/server.mjs', import.meta.url));
const host = 'login.invalid';
const origin = 'https://' + host;
const proxy = { host, 'x-forwarded-host': host, 'x-forwarded-proto': 'https' };

async function listen(server) {
  server.listen(0, '127.0.0.1');
  await once(server, 'listening');
  return server.address().port;
}

async function setup(t) {
  const dir = await mkdtemp(join(tmpdir(), 'tbox-http-'));
  const path = join(dir, 'config.json');
  const servicePort = createServer();
  const port = await listen(servicePort);
  await new Promise(resolve => servicePort.close(resolve));
  const config = {
    port, dataDirectory: join(dir, 'private'), origin,
    owner: { username: 'test_' + randomUUID().slice(0, 8), email: randomUUID() + '@example.invalid' },
    headscale: { apiKey: randomUUID(), userId: '7', controlUrl: 'https://network.invalid' },
  };
  const state = { removed: false, online: false, available: false };
  const ticket = randomUUID();
  // 独立的本机 HTTP 替身，仅接受受限的管理请求。
  const network = createServer((req, res) => {
    if (req.headers.authorization !== 'Bearer ' + config.headscale.apiKey) return res.writeHead(403).end();
    const user = { id: '7' };
    res.setHeader('content-type', 'application/json');
    if (req.method === 'POST' && req.url === '/api/v1/preauthkey') {
      return res.end(JSON.stringify({ preAuthKey: { id: '4', key: ticket, user, reusable: false, ephemeral: false } }));
    }
    if (req.method === 'GET' && req.url === '/api/v1/node') {
      const node = { id: '8', user, preAuthKey: { id: '4' }, online: state.online, ipAddresses: ['100.64.0.1'] };
      return res.end(JSON.stringify({ nodes: [node] }));
    }
    if (req.method === 'DELETE' && req.url === '/api/v1/node/8' && state.available) {
      state.removed = true;
      return res.writeHead(204).end();
    }
    res.writeHead(503).end();
  });
  config.headscale.endpoint = 'http://127.0.0.1:' + await listen(network);
  const app = {
    config, path, ticket, state,
    cli(action, input, expected = 0) {
      const result = spawnSync(process.execPath, [entry, action, path], { input, encoding: 'utf8', timeout: 10000 });
      assert.equal(result.status, expected);
      assert.ok(!result.stdout && (expected !== 0 || !result.stderr));
      assert.ok(!result.stderr.includes(config.headscale.apiKey) && (!input || !result.stderr.includes(input)));
    },
    async start() { this.server = await startServer(path); },
    call(route, body, extra = {}, chunked = false) {
      return new Promise((resolve, reject) => {
        const headers = { ...proxy, ...body && { origin, 'content-type': 'application/json' }, ...extra };
        for (const key of Object.keys(headers)) if (headers[key] === null) delete headers[key];
        const req = request({
          hostname: '127.0.0.1', port, path: route, method: body ? 'POST' : 'GET', headers, agent: false,
        }, async response => {
          const parts = [];
          for await (const chunk of response) parts.push(chunk);
          const raw = Buffer.concat(parts).toString('utf8');
          const data = raw && response.headers['content-type']?.includes('json') ? JSON.parse(raw) : null;
          resolve({ status: response.statusCode, headers: response.headers, data });
        });
        req.on('error', reject);
        if (chunked) req.write(JSON.stringify(body));
        req.end(body && !chunked ? JSON.stringify(body) : undefined);
      });
    },
  };
  t.after(async () => {
    await app.server?.close();
    await new Promise(resolve => network.close(resolve));
    await rm(dir, { recursive: true, force: true });
  });
  await writeFile(path, JSON.stringify(config), { mode: 0o600 });
  return app;
}

test('初始化只从 stdin 读非空口令，配置和私有数据检查权限，拒绝覆盖', async t => {
  const app = await setup(t);
  const password = randomUUID() + '  ';
  app.cli('init', '', 1);
  await assert.rejects(startServer(app.path));
  app.cli('init', password);
  const privateFile = join(app.config.dataDirectory, 'bootstrap.json');
  const bootstrap = await readFile(privateFile, 'utf8');
  assert.ok(!bootstrap.includes(password));
  assert.equal((await stat(privateFile)).mode & 0o777, 0o600);
  assert.equal((await stat(app.config.dataDirectory)).mode & 0o777, 0o700);
  app.cli('init', randomUUID(), 1);
  assert.ok(bootstrap === await readFile(privateFile, 'utf8'));
  await chmod(app.path, 0o644);
  await assert.rejects(startServer(app.path), /0600/);
  await chmod(app.path, 0o600);
  const link = app.path + '.link';
  await symlink(app.path, link);
  await assert.rejects(startServer(link));
  await chmod(privateFile, 0o644);
  await assert.rejects(startServer(app.path), /0600/);
  await chmod(privateFile, 0o600);
  app.cli('register-headscale', randomUUID(), 1);
  app.cli('register-headscale', password);
  const clientPath = join(app.config.dataDirectory, 'headscale-oidc.json');
  assert.equal((await stat(clientPath)).mode & 0o777, 0o600);
  const client = JSON.parse(await readFile(clientPath));
  assert.ok(client.issuer === origin + '/api/auth' && client.clientId && client.clientSecret);
  await app.start();
  for (const name of ['identity.sqlite', 'devices.sqlite']) {
    assert.equal((await stat(join(app.config.dataDirectory, name))).mode & 0o777, 0o600);
  }
});

test('仅接受指定 Host 与 HTTPS 反代头，拒绝跨源、超大及未认证请求', async t => {
  const app = await setup(t);
  app.cli('init', randomUUID());
  await app.start();
  const login = await app.call('/login');
  assert.equal(login.status, 200);
  assert.equal(login.headers['cache-control'], 'no-store');
  for (const invalid of [
    { host: 'other.invalid' }, { 'x-forwarded-host': 'other.invalid' },
    { 'x-forwarded-proto': 'http' }, { 'x-forwarded-proto': null }, { origin: 'https://other.invalid' },
  ]) assert.equal((await app.call('/login', null, invalid)).status, 403);
  assert.equal((await app.call('/device/profile', {}, { origin: null })).status, 403);
  assert.equal((await app.call('/device/profile', {})).status, 401);
  assert.equal((await app.call('/device/start', { ownerId: randomUUID() })).status, 401);
  assert.equal((await app.call('/api/auth/sign-up/email', {})).status, 404);
  for (const chunked of [false, true]) {
    const result = await app.call('/api/auth/sign-in/username', { password: 'x'.repeat(65536) }, {}, chunked);
    assert.equal(result.status, 413);
  }
});

test('登录 Cookie 贯通设备登记，撤销即时生效，启动时重试待清理节点', async t => {
  const app = await setup(t);
  const password = ' ';
  app.cli('init', password);
  await app.start();
  const login = await app.call('/api/auth/sign-in/username', { username: app.config.owner.username, password });
  assert.equal(login.status, 200);
  assert.deepEqual(Object.keys(login.data), ['ownerId']);
  const cookie = login.headers['set-cookie'].map(c => c.split(';')[0]).join('; ');
  const profile = await app.call('/device/profile', {}, { cookie });
  assert.ok(profile.data.ownerId === login.data.ownerId && profile.data.username === app.config.owner.username);
  const start = await app.call('/device/start', {}, { cookie });
  assert.ok(start.data.control === app.config.headscale.controlUrl && start.data.authKey === app.ticket);
  const body = {
    alias: 'test-node', platform: 'macOS', name: 'Fixture',
    publicKey: 'ssh-ed25519 ' + Buffer.concat([
      Buffer.from('0000000b7373682d6564323535313900000020', 'hex'), randomBytes(32),
    ]).toString('base64'),
  };
  assert.equal((await app.call('/device/finish', body, { cookie })).status, 409);
  app.state.online = true;
  const finish = await app.call('/device/finish', body, { cookie });
  assert.equal(finish.status, 200);
  const device = { authorization: 'Bearer ' + finish.data.token };
  assert.equal((await app.call('/device/list', {}, device)).data.devices.length, 1);
  assert.equal((await app.call('/api/auth/sign-out', {}, { cookie })).status, 200);
  assert.equal((await app.call('/device/profile', {}, { cookie })).status, 401);
  const { deviceId, revision } = finish.data;
  const removed = await app.call('/device/remove', { deviceId, revision }, device);
  assert.ok(removed.data.cleanupPending && !app.state.removed);
  assert.equal((await app.call('/device/list', {}, device)).status, 403);
  await Promise.all([app.server.close(), app.server.close()]);
  app.state.available = true;
  await app.start();
  await app.server.close();
  assert.ok(app.state.removed);
});
