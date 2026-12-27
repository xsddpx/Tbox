import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createHash, randomBytes, randomUUID } from 'node:crypto';
import { fixture, mockProviders, checkOidc } from './fixtures.mjs';

const random = () => randomBytes(32).toString('base64url');
const otherOrigin = { origin: 'https://other.invalid' };

function desktop(provider) {
  const verifier = random();
  const challenge = createHash('sha256').update(verifier).digest('base64url');
  const state = random();
  const query = new URLSearchParams({ provider, challenge, state, port: '43129' });
  return { query, verifier, state };
}

test('浏览器同源登录、展示绑定状态并拒绝伪造的授权请求', async t => {
  const app = await fixture(t);
  const flow = await mockProviders(t, app);
  const guest = app.client();
  assert.equal(await app.service.getProfile(guest.headers()), null);
  const login = await guest('/login');
  assert.equal(login.status, 200);
  assert.match(login.headers.get('content-security-policy'), /frame-ancestors 'none'/);
  assert.equal(login.headers.get('referrer-policy'), 'no-referrer');
  assert.ok(login.contents.includes('autocomplete="current-password"'));
  assert.equal((await guest('/login?sig=invalid')).status, 400);
  const c = await app.login();
  assert.ok((await c('/login')).contents.includes('关联 GitHub'));
  assert.equal((await c('/link-social', { provider: 'github' }, otherOrigin)).status, 403);
  assert.equal(await flow(c, 'github', app.config.github.subject, app.config.owner.email, true), '/accepted');
  const profile = await app.service.getProfile(c.headers());
  assert.ok(profile.ownerId === app.service.ownerId && profile.username === app.config.owner.username);
  assert.ok(profile.githubLinked && !profile.googleLinked);
  assert.ok((await c('/login')).contents.includes('已关联'));
});

for (const provider of ['github', 'google']) {
  test(provider + ' 桌面授权只回本机，凭 PKCE 一次换取独立的桌面会话', async t => {
    const app = await fixture(t);
    const flow = await mockProviders(t, app);
    const subject = app.config[provider].subject;
    const email = randomUUID() + '@example.invalid';
    assert.equal(await flow(await app.login(), provider, subject, email, true), '/accepted');
    const browser = app.client();
    const client = app.client();
    const sessionCount = () => app.read('SELECT count(*) AS total FROM session').total;
    const initial = sessionCount();
    const { query, state, verifier } = desktop(provider);
    assert.equal((await browser('/desktop/start?' + query)).status, 200);
    assert.equal((await browser('/desktop/authorize?' + query, {}, otherOrigin)).status, 403);
    const start = await browser('/desktop/authorize?' + query, {});
    const uri = await flow.finish(browser, start, provider, subject, email);
    assert.equal(await browser.session(), null);
    assert.equal(sessionCount(), initial);
    assert.equal(uri.origin + uri.pathname, 'http://127.0.0.1:43129/tbox-callback');
    assert.deepEqual([...uri.searchParams.keys()], ['code', 'state']);
    assert.ok(uri.searchParams.get('state') === state);
    const form = { code: uri.searchParams.get('code'), verifier };
    assert.equal((await client('/desktop/exchange', form, otherOrigin)).status, 403);
    const response = await client('/desktop/exchange', form);
    assert.equal(response.status, 200);
    assert.deepEqual(Object.keys(response.data), ['ownerId']);
    assert.ok(response.data.ownerId === app.service.ownerId);
    assert.ok(response.headers.getSetCookie().some(line => line.includes('HttpOnly') && line.includes('Secure')));
    const desktopSession = await client.session();
    assert.ok(desktopSession.ownerId === app.service.ownerId);
    assert.equal(sessionCount(), initial + 1);
    assert.equal((await app.client()('/desktop/exchange', form)).status, 400);
    await client('/sign-out', {});
    assert.equal(sessionCount(), initial);
  });
}

test('多次桌面授权保留已有网页会话，不积累临时会话', async t => {
  const app = await fixture(t);
  const flow = await mockProviders(t, app);
  const browser = await app.login();
  const original = await browser.session();
  const subject = app.config.github.subject, email = app.config.owner.email;
  assert.equal(await flow(browser, 'github', subject, email, true), '/accepted');
  for (let i = 0; i < 2; i++) {
    const { query } = desktop('github');
    const start = await browser('/desktop/authorize?' + query, {});
    const callback = await flow.finish(browser, start, 'github', subject, email);
    assert.ok(callback.searchParams.has('code'));
    assert.ok((await browser.session()).sessionId === original.sessionId);
    assert.equal(app.read('SELECT count(*) AS total FROM session').total, 1);
  }
});

test('拒绝错误端口、额外回调、错误验证器、过期授权、未绑定主体及浏览器已有会话复用', async t => {
  const app = await fixture(t);
  const flow = await mockProviders(t, app);
  const c = await app.login();
  const subject = app.config.google.subject, email = app.config.owner.email;
  const { query } = desktop('google');
  for (const [name, value] of [['port', '0'], ['port', '65536'], ['port', '42@evil.invalid'],
    ['challenge', 'x'], ['state', 'x'], ['provider', 'other'], ['redirect_uri', 'https://other.invalid']]) {
    const bad = new URLSearchParams(query);
    bad.set(name, value);
    assert.equal((await c('/desktop/start?' + bad)).status, 400);
    assert.equal((await c('/desktop/authorize?' + bad, {})).status, 400);
  }
  const failed = await c('/desktop/authorize?' + query, {});
  const rejection = await flow.finish(c, failed, 'google', subject, email);
  assert.ok(rejection.origin === app.config.origin && !rejection.searchParams.has('code'));
  assert.equal(await flow(c, 'google', subject, email, true), '/accepted');
  for (const reason of ['wrong', 'expired']) {
    const { query, verifier } = desktop('google');
    const start = await c('/desktop/authorize?' + query, {});
    const uri = await flow.finish(c, start, 'google', subject, email);
    const code = uri.searchParams.get('code');
    assert.ok(code);
    if (reason === 'expired') {
      const timestamp = Date.now();
      t.mock.method(Date, 'now', () => timestamp + 61_000);
    }
    const stranger = app.client();
    const body = { code, verifier: reason === 'wrong' ? random() : verifier };
    assert.equal((await stranger('/desktop/exchange', body)).status, 400);
    assert.equal((await stranger('/desktop/exchange', { code, verifier })).status, 400);
    assert.equal(await stranger.session(), null);
  }
});

test('Headscale 未登录时，浏览器用本地账号或已绑定的第三方登录后继续授权', async t => {
  const app = await fixture(t);
  const flow = await mockProviders(t, app);
  const owner = await app.login();
  const client = await app.service.registerHeadscaleClient(owner.headers());
  const c = app.client();
  await checkOidc(app, client, c, async oauth_query => {
    const result = await c('/sign-in/username', { ...app.credentials, oauth_query });
    assert.equal(result.status, 200);
    assert.ok(result.data.url && !result.data.token);
    return new URL(result.data.url);
  });
  for (const provider of ['github', 'google']) {
    const subject = app.config[provider].subject, email = app.config.owner.email;
    assert.equal(await flow(owner, provider, subject, email, true), '/accepted');
    const browser = app.client();
    await checkOidc(app, client, browser, async oauth_query => {
      const response = await browser('/sign-in/social', {
        provider, callbackURL: app.config.origin + '/login', disableRedirect: true, oauth_query,
      });
      return flow.finish(browser, response, provider, subject, email);
    });
  }
});
