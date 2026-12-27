import { randomBytes } from 'node:crypto';
import { constants } from 'node:fs';
import { mkdir, open, lstat } from 'node:fs/promises';
import { createServer } from 'node:http';
import { once } from 'node:events';
import { isAbsolute, join } from 'node:path';
import { openIdentity, hashOwnerPassword } from './identity/index.mjs';
import { openControl } from './devices/control.mjs';
import { openHeadscale } from './devices/headscale.mjs';
import { openRegistry } from './devices/registry.mjs';

const maxBody = 64 * 1024;
const loopback = '127.0.0.1';

function owned(stat, mode) {
  return stat.uid === process.getuid() && (stat.mode & 0o7777) === mode;
}

async function readPrivate(path) {
  if (!isAbsolute(path)) throw Error('配置需要绝对路径');
  const file = await open(path, constants.O_RDONLY | constants.O_NOFOLLOW | constants.O_NONBLOCK);
  try {
    const stat = await file.stat();
    if (!stat.isFile() || !owned(stat, 0o600) || stat.size > 1024 * 1024) {
      throw Error('服务配置须为当前用户持有的 0600 普通文件');
    }
    return JSON.parse(await file.readFile('utf8'));
  } finally {
    await file.close();
  }
}

async function settings(path) {
  const config = await readPrivate(path);
  const { port, dataDirectory, origin, headscale, owner } = config;
  if (!Number.isInteger(port) || port < 1024 || port > 65535 || !isAbsolute(dataDirectory) ||
      !origin.startsWith('https://') || new URL(origin).origin !== origin ||
      !owner.username?.trim() || !/^[^\s@]+@[^\s@]+$/.test(owner.email)) throw Error('配置无效');
  openHeadscale(headscale);
  await mkdir(dataDirectory, { mode: 0o700, recursive: true });
  const stat = await lstat(dataDirectory);
  if (!stat.isDirectory() || !owned(stat, 0o700)) throw Error('数据目录必须为当前用户持有的 0700 目录');
  return config;
}

async function passwordFromPipe() {
  if (process.stdin.isTTY) throw Error('请从管道输入密码');
  let password = '';
  process.stdin.setEncoding('utf8');
  for await (const chunk of process.stdin) password += chunk;
  return password;
}

async function initialize(config) {
  const passwordHash = await hashOwnerPassword(await passwordFromPipe());
  const secret = randomBytes(48).toString('base64url');
  const file = await open(join(config.dataDirectory, 'bootstrap.json'), 'wx', 0o600);
  try { await file.writeFile(JSON.stringify({ passwordHash, secret })); }
  finally { await file.close(); }
}

async function privateDatabase(dir, name) {
  const path = join(dir, name);
  const file = await open(path, constants.O_CREAT | constants.O_RDWR | constants.O_NOFOLLOW, 0o600);
  try {
    const stat = await file.stat();
    if (!stat.isFile() || !owned(stat, 0o600)) throw Error('数据库须为当前用户持有的 0600 普通文件');
  } finally {
    await file.close();
  }
  return path;
}

async function identityFor(config) {
  const { origin, dataDirectory, owner, github, google, headscale } = config;
  const { passwordHash, secret } = await readPrivate(join(dataDirectory, 'bootstrap.json'));
  return openIdentity({
    origin, secret, github, google,
    databasePath: await privateDatabase(dataDirectory, 'identity.sqlite'),
    owner: { username: owner.username, email: owner.email, passwordHash },
    headscaleCallback: headscale.controlUrl + '/oidc/callback',
  });
}

// 可选的 OIDC 客户端只在本机注册。验证口令后独占创建输出文件，绝不输出密钥。
async function registerHeadscale(config) {
  const identity = await identityFor(config);
  try {
    const login = await identity.handler(new Request(identity.issuer + '/sign-in/username', {
      method: 'POST', headers: { origin: config.origin, 'content-type': 'application/json' },
      body: JSON.stringify({ username: config.owner.username, password: await passwordFromPipe() }),
    }));
    if (!login.ok) throw Error('需要本人账号');
    const cookie = login.headers.getSetCookie().map(line => line.split(';')[0]).join('; ');
    const headers = new Headers({ cookie, origin: config.origin });
    try {
      const file = await open(join(config.dataDirectory, 'headscale-oidc.json'), 'wx', 0o600);
      try {
        const client = await identity.registerHeadscaleClient(headers);
        await file.writeFile(JSON.stringify({ issuer: identity.issuer, ...client }));
      } finally { await file.close(); }
    } finally {
      await identity.handler(new Request(identity.issuer + '/sign-out', { method: 'POST', headers }));
    }
  } finally {
    await identity.close();
  }
}

function allowed(req, origin, host) {
  const single = (name, value) => req.headersDistinct[name]?.length === 1 && req.headers[name] === value;
  if (req.socket.remoteAddress !== loopback || !single('host', host) ||
      !single('x-forwarded-host', host) || !single('x-forwarded-proto', 'https')) return false;
  if (!['GET', 'POST'].includes(req.method) || !req.url.startsWith('/') || /^\/[\/\\]/.test(req.url)) return false;
  if (req.headersDistinct.origin) return single('origin', origin);
  // 浏览器导航和服务间的 OIDC 换票通常没有 Origin。
  return req.method === 'GET' || req.url === '/api/auth/oauth2/token';
}

function httpHandler(origin, identity, control) {
  const host = new URL(origin).host;
  return async (req, res) => {
    res.setHeader('cache-control', 'no-store');
    res.setHeader('x-content-type-options', 'nosniff');
    res.setHeader('referrer-policy', 'no-referrer');
    const reject = status => {
      res.setHeader('connection', 'close');
      res.writeHead(status).end();
    };
    try {
      if (!allowed(req, origin, host)) return reject(403);
      const url = new URL(req.url, origin);
      if (url.origin !== origin) return reject(403);
      if (Number(req.headers['content-length']) > maxBody) return reject(413);
      const chunks = [];
      let size = 0;
      for await (const chunk of req.iterator({ destroyOnReturn: false })) {
        size += chunk.length;
        if (size > maxBody) return reject(413);
        chunks.push(chunk);
      }
      if (req.method === 'GET' && size) return reject(400);
      const headers = new Headers();
      for (const name of ['accept', 'authorization', 'content-type', 'cookie', 'origin',
        'sec-fetch-mode', 'sec-fetch-site', 'sec-fetch-dest', 'user-agent']) {
        if (req.headers[name]) headers.set(name, req.headers[name]);
      }
      const request = new Request(url, {
        method: req.method, headers, body: size ? Buffer.concat(chunks) : undefined,
      });
      const service = url.pathname.startsWith('/device/') ? control : identity;
      const response = await service.handler(request);
      const body = Buffer.from(await response.arrayBuffer());
      for (const [name, value] of response.headers) {
        if (!['set-cookie', 'content-length', 'cache-control'].includes(name) &&
            !name.startsWith('access-control-')) res.setHeader(name, value);
      }
      if (response.headers.has('set-cookie')) res.setHeader('set-cookie', response.headers.getSetCookie());
      res.writeHead(response.status).end(body);
    } catch {
      if (!res.headersSent) reject(500);
      else res.destroy();
    }
  };
}

export async function startServer(configPath) {
  const config = await settings(configPath);
  const { port, origin, dataDirectory } = config;
  const identity = await identityFor(config);
  let registry, server, timer, running, closing;
  async function shutdown() {
    clearInterval(timer);
    if (server?.listening) await new Promise(resolve => server.close(resolve));
    await running;
    try { registry?.close(); } finally { await identity.close(); }
  }
  function close() { return closing ??= shutdown(); }
  try {
    registry = openRegistry({
      databasePath: await privateDatabase(dataDirectory, 'devices.sqlite'), ownerId: identity.ownerId,
    });
    const control = openControl({ origin, identity, registry, network: openHeadscale(config.headscale),
      navTokenHash: config.navTokenHash });
    server = createServer({ requestTimeout: 20_000, headersTimeout: 10_000, keepAliveTimeout: 5_000 },
      httpHandler(origin, identity, control));
    server.listen(port, loopback);
    await once(server, 'listening');
    const sweep = () => { running = control.cleanup().catch(() => {}); };
    sweep();
    timer = setInterval(sweep, 60_000);
    timer.unref();
    return { port, close };
  } catch (error) {
    await close();
    throw error;
  }
}

if (import.meta.main) {
  process.umask(0o077);
  try {
    const args = process.argv.slice(2);
    if (args.length === 2 && args[0] === 'init') await initialize(await settings(args[1]));
    else if (args.length === 2 && args[0] === 'register-headscale') await registerHeadscale(await settings(args[1]));
    else if (args.length === 1) {
      const server = await startServer(args[0]);
      process.once('SIGINT', server.close);
      process.once('SIGTERM', server.close);
    } else throw Error('参数无效');
  } catch {
    // 配置、第三方错误和请求上下文可能含有密钥，不能转发到系统日志。
    console.error('Tbox 启动或初始化失败，请检查参数、文件权限、端口、已有初始化记录及凭据。');
    process.exitCode = 1;
  }
}
