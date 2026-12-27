import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { test } from 'node:test';
import { openIdentity, hashOwnerPassword } from '../../../src/Tbox.SshServer/identity/index.mjs';
import { fixture, mockProviders, checkOidc, githubId } from './fixtures.mjs';

test('只要求非空密码，错误密码和其他用户名无法建立会话', async t => {
  await assert.rejects(hashOwnerPassword(''), /密码不能为空/);
  const app = await fixture(t, randomUUID()[0]);
  const stranger = app.client();
  for (const body of [
    { ...app.credentials, password: '' },
    { ...app.credentials, password: randomUUID() },
    { ...app.credentials, username: 'someone_else' },
  ]) {
    assert.equal((await stranger('/sign-in/username', body)).status, 401);
    assert.equal(await stranger.session(), null);
  }
  const user = await app.login();
  const session = await user.session();
  assert.ok(session.ownerId === app.service.ownerId && session.sessionId);
  assert.deepEqual(Object.keys(session).sort(), ['ownerId', 'sessionId']);
  const headers = user.headers();
  assert.equal((await user('/sign-out', {})).status, 200);
  assert.equal(await app.service.getOwnerSession(headers), null);
});

test('按路径统一限流，重启和更换转发地址不会重置限制', async t => {
  const app = await fixture(t);
  const c = app.client();
  for (let i = 1; i <= 5; i++) {
    const response = await c('/sign-in/username', { ...app.credentials, password: randomUUID() },
      { 'x-forwarded-for': '192.0.2.' + i });
    assert.equal(response.status, 401);
  }
  await app.reopen();
  assert.equal((await c('/sign-in/username', app.credentials)).status, 429);
  assert.equal(await c.session(), null);
});

test('拒绝非同源浏览器请求、公开注册、管理接口及直接提交外部令牌', async t => {
  const app = await fixture(t);
  const c = app.client();
  for (const path of ['/sign-up/email', '/change-password', '/oauth2/register', '/admin/create-user',
    '/unlink-account', '/oauth2/admin/create-client', '/sign-in/email', '/get-session']) {
    assert.equal((await c(path, {})).status, 404);
    assert.equal((await c(path)).status, 404);
  }
  assert.equal((await c('/sign-in/social', { provider: 'google', idToken: {} })).status, 400);
  assert.equal((await c('/link-social', { provider: 'github' })).status, 401);
  assert.equal((await c('/sign-in/username', app.credentials, { origin: 'https://other.invalid' })).status, 403);
  assert.equal(await c.session(), null);
  assert.equal(app.read('SELECT count(*) n FROM user').n, 1);
  await assert.rejects(app.service.registerHeadscaleClient(c.headers()), /先登录/);
});

test('同一数据库保留 UUID、会话和唯一 OIDC 客户端，凭据不符时拒绝启动', async t => {
  const app = await fixture(t);
  const c = await app.login();
  const session = await c.session();
  assert.match(session.ownerId, /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/);
  const client = await app.service.registerHeadscaleClient(c.headers());
  await app.reopen();
  assert.ok(session.ownerId === app.service.ownerId && session.sessionId === (await c.session()).sessionId);
  await assert.rejects(app.service.registerHeadscaleClient(c.headers()), /已登记/);
  const discovery = (await c('/.well-known/openid-configuration')).data;
  assert.equal(discovery.issuer, app.service.issuer);
  assert.equal(discovery.authorization_endpoint, app.service.issuer + '/oauth2/authorize');
  assert.equal(discovery.token_endpoint, app.service.issuer + '/oauth2/token');
  assert.equal(discovery.userinfo_endpoint, app.service.issuer + '/oauth2/userinfo');
  assert.equal(discovery.jwks_uri, app.service.issuer + '/jwks');
  assert.ok(discovery.code_challenge_methods_supported.includes('S256') && !discovery.registration_endpoint);
  await checkOidc(app, client, c);
  await app.service.close();
  await assert.rejects(openIdentity({
    ...app.config, owner: { ...app.config.owner, passwordHash: await hashOwnerPassword(randomUUID()) },
  }), /不一致/);
  await assert.rejects(openIdentity({ ...app.config, headscaleCallback: 'https://other.invalid/oidc/callback' }), /回调/);
});

for (const provider of ['github', 'google']) {
  test(provider + ' 拒绝同邮箱的陌生账号，仅允许显式绑定的外部主体登录原账号', async t => {
    const app = await fixture(t);
    const flow = await mockProviders(t, app);
    const c = app.client();
    const external = app.config[provider].subject;
    assert.equal(app.service.isLinkedSubject(provider + ':' + external), false);
    const stranger = provider === 'github' ? githubId() : randomUUID();
    const email = randomUUID() + '@example.invalid';
    for (const address of [app.config.owner.email, email]) {
      assert.equal(await flow(c, provider, stranger, address), '/rejected');
      assert.equal(await c.session(), null);
    }
    assert.equal(await flow(c, provider, external, app.config.owner.email), '/rejected');
    assert.equal(await c.session(), null);
    const owner = await app.login();
    assert.equal(await flow(owner, provider, stranger, app.config.owner.email, true), '/rejected');
    assert.equal(app.read('SELECT count(*) n FROM account').n, 1);
    const client = await app.service.registerHeadscaleClient(owner.headers());
    assert.equal(await flow(owner, provider, external, email, true), '/accepted');
    assert.equal(app.service.isLinkedSubject(provider + ':' + external), true);
    assert.equal(app.service.isLinkedSubject(provider + ':' + stranger), false);
    await app.reopen();
    assert.equal(await flow(c, provider, external, email), '/accepted');
    assert.ok((await c.session()).ownerId === app.service.ownerId);
    await checkOidc(app, client, c);
    const other = app.client();
    assert.equal(await flow(other, provider, stranger, email), '/rejected');
    assert.equal(await other.session(), null);
    assert.equal(app.read('SELECT count(*) n FROM user').n, 1);
    assert.equal(app.read('SELECT count(*) n FROM account').n, 2);
    await app.service.close();
    await assert.rejects(openIdentity({
      ...app.config, [provider]: { ...app.config[provider], subject: stranger },
    }), /外部主体/);
    assert.equal(app.read('SELECT count(*) n FROM account WHERE accessToken IS NOT NULL OR refreshToken IS NOT NULL OR idToken IS NOT NULL').n, 0);
  });
}

test('关闭等待进行中的请求，重复关闭安全并拒绝新请求', async t => {
  const app = await fixture(t);
  const pending = app.login();
  await Promise.all([app.service.close(), app.service.close()]);
  const c = await pending;
  await assert.rejects(c.session(), /关闭/);
});

test('允许全空格和超出默认长度的密码，不裁剪字符', async t => {
  for (const password of ['   ', '长'.repeat(1024)]) {
    const app = await fixture(t, password);
    const c = await app.login();
    assert.ok((await c.session()).ownerId === app.service.ownerId);
    for (const wrong of ['', password.slice(1)]) {
      assert.equal((await app.client()('/sign-in/username', { ...app.credentials, password: wrong })).status, 401);
    }
    await app.service.close();
  }
});

test('未配置外部主体时仅本地用户名密码可登录', async t => {
  const app = await fixture(t);
  delete app.config.google;
  delete app.config.github.subject;
  await app.reopen();
  const c = await app.login();
  for (const provider of ['github', 'google']) {
    assert.equal((await c('/link-social', { provider })).status, 400);
    assert.equal((await c('/sign-in/social', { provider })).status, 400);
  }
  assert.equal(app.read('SELECT count(*) n FROM account').n, 1);
});

test('同库三种登录方式使用同一 Headscale 客户端、主体和签名公钥', async t => {
  const app = await fixture(t);
  const flow = await mockProviders(t, app);
  const owner = await app.login();
  const client = await app.service.registerHeadscaleClient(owner.headers());
  await checkOidc(app, client, owner);
  const jwks = (await owner('/jwks')).data;
  for (const provider of ['github', 'google']) {
    const subject = app.config[provider].subject;
    const email = randomUUID() + '@example.invalid';
    assert.equal(await flow(owner, provider, subject, email, true), '/accepted');
    await app.reopen();
    const c = app.client();
    assert.equal(await flow(c, provider, subject, email), '/accepted');
    await checkOidc(app, client, c);
    assert.deepEqual((await c('/jwks')).data, jwks);
  }
  assert.equal(app.read('SELECT count(*) n FROM user').n, 1);
  assert.equal(app.read('SELECT count(*) n FROM account').n, 3);
});
