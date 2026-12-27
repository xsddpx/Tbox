import assert from 'node:assert/strict';
import { randomBytes, randomUUID, randomInt, createHash } from 'node:crypto';
import { mkdtempSync, rmSync } from 'node:fs';
import { createRequire } from 'node:module';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { DatabaseSync } from 'node:sqlite';
import { openIdentity, hashOwnerPassword } from '../../../src/Tbox.SshServer/identity/index.mjs';

const require = createRequire(new URL('../../../src/Tbox.SshServer/identity/package.json', import.meta.url));
const { createLocalJWKSet, jwtVerify, generateKeyPair, exportJWK, SignJWT } = require('jose');
const random = () => randomBytes(32).toString('base64url');
const social = subject => ({ clientId: random(), clientSecret: random(), subject });
export const githubId = () => String(randomInt(1, 1_000_000_000));

export async function fixture(t, password = random()) {
  const dir = mkdtempSync(join(tmpdir(), 'tbox-auth-'));
  const username = 'test_' + randomUUID().slice(0, 8);
  const config = {
    origin: 'https://login.invalid', headscaleCallback: 'https://network.invalid/oidc/callback',
    databasePath: join(dir, 'identity.sqlite'), secret: random(),
    owner: { username, email: randomUUID() + '@example.invalid', passwordHash: await hashOwnerPassword(password) },
    github: social(githubId()), google: social(randomUUID()),
  };
  const app = {
    config, credentials: { username, password },
    async reopen() {
      await this.service?.close();
      this.service = await openIdentity(config);
    },
    read(sql) {
      const db = new DatabaseSync(config.databasePath, { readOnly: true });
      try { return db.prepare(sql).get(); } finally { db.close(); }
    },
    client() {
      const cookies = new Map();
      const headers = () => new Headers({ cookie: [...cookies].map(pair => pair.join('=')).join('; ') });
      const request = async (path, body, extra = {}) => {
        const h = headers();
        h.set('origin', config.origin);
        for (const [k, v] of Object.entries(extra)) h.set(k, v);
        const options = { headers: h };
        if (body) {
          options.method = 'POST';
          if (body instanceof URLSearchParams) options.body = body;
          else {
            h.set('content-type', 'application/json');
            options.body = JSON.stringify(body);
          }
        }
        const target = path.startsWith('/desktop/') || path.startsWith('/login') ? config.origin : app.service.issuer;
        const result = await app.service.handler(new Request(target + path, options));
        for (const line of result.headers.getSetCookie()) {
          const cookie = line.split(';')[0], pos = cookie.indexOf('=');
          const k = cookie.slice(0, pos), v = cookie.slice(pos + 1);
          if (!v) cookies.delete(k);
          else cookies.set(k, v);
        }
        const contents = await result.text();
        const data = contents && result.headers.get('content-type')?.includes('json') ? JSON.parse(contents) : null;
        return { status: result.status, data, redirect: result.headers.get('location'), contents, headers: result.headers };
      };
      return Object.assign(request, { headers, session: () => app.service.getOwnerSession(headers()) });
    },
    async login() {
      const c = this.client();
      const response = await c('/sign-in/username', this.credentials);
      assert.equal(response.status, 200);
      assert.deepEqual(Object.keys(response.data), ['ownerId']);
      assert.ok(response.data.ownerId === this.service.ownerId);
      return c;
    },
  };
  t.after(async () => {
    await app.service?.close();
    rmSync(dir, { recursive: true, force: true });
  });
  await app.reopen();
  return app;
}

// 只在测试中截住提供方的 HTTP 请求。OAuth 状态、Google 签名验证与绑定仍由真实库处理。
export async function mockProviders(t, app) {
  const { privateKey, publicKey } = await generateKeyPair('RS256');
  const kid = random();
  const jwk = { ...await exportJWK(publicKey), kid, alg: 'RS256', use: 'sig' };
  let profile;
  t.mock.method(globalThis, 'fetch', async (input, options) => {
    const request = new Request(input, options);
    switch (request.url) {
      case 'https://github.com/login/oauth/access_token':
      case 'https://oauth2.googleapis.com/token': {
        const params = new URLSearchParams(await request.text());
        if (!profile?.code || params.get('code') !== profile.code) return new Response(null, { status: 400 });
        profile.code = null;
        const tokens = { access_token: random(), token_type: 'Bearer', expires_in: 3600 };
        if (profile.provider === 'google') {
          tokens.id_token = await new SignJWT({
            email: profile.email, email_verified: true, name: 'Fixture', nonce: profile.nonce,
          }).setProtectedHeader({ kid, alg: 'RS256' }).setIssuedAt().setExpirationTime('5m')
            .setIssuer('https://accounts.google.com').setSubject(profile.subject)
            .setAudience(app.config.google.clientId).sign(privateKey);
        }
        return Response.json(tokens);
      }
      case 'https://api.github.com/user':
        return Response.json({ id: Number(profile.subject), email: profile.email, name: 'Fixture' });
      case 'https://api.github.com/user/emails':
        return Response.json([{ email: profile.email, verified: true, primary: true }]);
      case 'https://www.googleapis.com/oauth2/v3/certs':
        return Response.json({ keys: [jwk] });
      default:
        throw Error('禁止测试连接外网');
    }
  });
  async function flow(c, provider, subject, email, link = false) {
    const response = await c(link ? '/link-social' : '/sign-in/social', {
      provider, callbackURL: app.config.origin + '/accepted',
      errorCallbackURL: app.config.origin + '/rejected', disableRedirect: true,
    });
    const target = await flow.finish(c, response, provider, subject, email);
    return target.pathname;
  }
  flow.finish = async (c, response, provider, subject, email) => {
    assert.equal(response.status, 200);
    const location = new URL(response.data.url);
    assert.equal(location.hostname, provider === 'github' ? 'github.com' : 'accounts.google.com');
    assert.equal(location.searchParams.get('redirect_uri'), app.service.issuer + '/callback/' + provider);
    const state = location.searchParams.get('state');
    assert.ok(state);
    profile = { provider, subject, email, code: random(), nonce: location.searchParams.get('nonce') };
    const callback = await c('/callback/' + provider + '?' + new URLSearchParams({ state, code: profile.code }),
      undefined, { accept: 'text/html', 'sec-fetch-mode': 'navigate' });
    assert.equal(callback.status, 302);
    return new URL(callback.redirect, app.config.origin);
  };
  return flow;
}

export async function checkOidc(app, client, ownerSession, login) {
  const { issuer, ownerId } = app.service;
  const callback = app.config.headscaleCallback;
  const verifier = random(), nonce = random(), state = random();
  const query = new URLSearchParams({
    client_id: client.clientId, redirect_uri: callback, response_type: 'code',
    scope: 'openid profile email', nonce, state,
    code_challenge_method: 'S256',
    code_challenge: createHash('sha256').update(verifier).digest('base64url'),
  });
  const authorization = await ownerSession('/oauth2/authorize?' + query, undefined, {
    accept: 'text/html', 'sec-fetch-mode': 'navigate',
  });
  const target = authorization.redirect ?? authorization.data?.url;
  assert.ok([200, 302].includes(authorization.status) && target);
  let uri = new URL(target, app.config.origin);
  if (login) {
    assert.equal(uri.pathname, '/login');
    const page = await ownerSession('/login' + uri.search);
    assert.equal(page.status, 200);
    assert.ok(page.contents.includes('name="username"'));
    uri = await login(uri.search.slice(1));
  }
  assert.ok(uri.origin + uri.pathname === callback && uri.searchParams.has('code') && uri.searchParams.get('state') === state);
  const service = app.client();
  const form = new URLSearchParams({
    grant_type: 'authorization_code', redirect_uri: callback,
    code: uri.searchParams.get('code'), code_verifier: verifier,
  });
  const result = await service('/oauth2/token', form, {
    authorization: 'Basic ' + Buffer.from(client.clientId + ':' + client.clientSecret).toString('base64'),
  });
  assert.equal(result.status, 200);
  const keys = await service('/jwks');
  assert.ok(keys.data.keys.every(k => k.kty === 'RSA' && !k.d));
  const { payload } = await jwtVerify(result.data.id_token, createLocalJWKSet(keys.data), {
    issuer, audience: client.clientId, algorithms: ['RS256'],
  });
  assert.ok(payload.sub === ownerId && payload.nonce === nonce && payload.email_verified === true);
  const info = await service('/oauth2/userinfo', undefined, { authorization: 'Bearer ' + result.data.access_token });
  assert.ok(info.status === 200 && info.data.sub === ownerId && info.data.email_verified === true);
  assert.ok(info.data.email === app.config.owner.email);
}
