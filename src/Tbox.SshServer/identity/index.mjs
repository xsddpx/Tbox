import { DatabaseSync } from 'node:sqlite';
import { betterAuth } from 'better-auth';
import { hashPassword, verifyPassword } from 'better-auth/crypto';
import { getMigrations } from 'better-auth/db/migration';
import { jwt, username } from 'better-auth/plugins';
import { oauthProvider, verifyOAuthQueryParams } from '@better-auth/oauth-provider';
import { desktopRoutes, desktopSessions } from './desktop.mjs';
import { loginPage } from './login-page.mjs';

const basePath = '/api/auth';
const getRoutes = new Set([
  '/callback/google', '/callback/github', '/.well-known/openid-configuration',
  '/jwks', '/oauth2/authorize', '/oauth2/userinfo',
]);
const postRoutes = new Set([
  '/sign-in/username', '/sign-in/social', '/link-social', '/sign-out', '/oauth2/token',
]);
const scopes = ['openid', 'profile', 'email'];

function httpsUrl(value) {
  if (!URL.canParse(value)) throw Error('需要完整的 HTTPS 地址');
  const url = new URL(value);
  if (url.protocol !== 'https:' || url.username || url.password || url.href !== url.origin + url.pathname) {
    throw Error('仅允许无凭证、参数和片段的 HTTPS 地址');
  }
  return url;
}

function social({ clientId, clientSecret } = {}) {
  if (!clientId?.trim() || !clientSecret?.trim()) throw Error('缺少 OAuth 应用配置');
  return {
    clientId, clientSecret, disableSignUp: true, disableImplicitSignUp: true,
    overrideUserInfoOnSignIn: false,
  };
}

// 仅在服务端预置时使用，散列结果应和服务密钥分开保存。
export async function hashOwnerPassword(password) {
  if (typeof password !== 'string' || !password.length) throw Error('密码不能为空');
  return hashPassword(password);
}

// 认证完成后只保留外部主体标识，Tbox 不需要代表用户调用提供方 API。
function discardTokens() {
  return { data: { accessToken: null, refreshToken: null, idToken: null } };
}

async function ensureOwner(db, adapter, owner, callback, subjects) {
  const { username, email, passwordHash } = owner;
  db.exec('BEGIN IMMEDIATE');
  try {
    db.exec(`
      CREATE UNIQUE INDEX IF NOT EXISTS single_user ON user((1));
      CREATE UNIQUE INDEX IF NOT EXISTS provider_once ON account(providerId);
      CREATE UNIQUE INDEX IF NOT EXISTS single_client ON oauthClient((1));
    `);
    const client = db.prepare('SELECT redirectUris FROM oauthClient').get();
    if (client && JSON.stringify(JSON.parse(client.redirectUris)) !== JSON.stringify([callback])) {
      throw Error('已登记的 Headscale 回调与配置不符');
    }
    let user = db.prepare('SELECT id, username, email, emailVerified FROM user').get();
    if (!user) {
      user = await adapter.createUser({
        name: username, username, displayUsername: username, email, emailVerified: true,
      });
      await adapter.linkAccount({
        providerId: 'credential', userId: user.id, accountId: user.id, password: passwordHash,
      });
    }
    const credential = await adapter.findCredentialAccount(user.id);
    if (!/^[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/.test(user.id) ||
        user.username !== username.toLowerCase() || user.email !== email.toLowerCase() ||
        !user.emailVerified || credential?.accountId !== user.id || credential.password !== passwordHash) {
      throw Error('账号与现有数据库不一致，拒绝重新建号或改密');
    }
    const bindings = db.prepare("SELECT providerId, accountId, userId FROM account WHERE providerId <> 'credential'").all();
    if (bindings.some(row => row.userId !== user.id || subjects.get(row.providerId) !== row.accountId)) {
      throw Error('已绑定的外部主体与允许的账号不一致');
    }
    db.exec('COMMIT');
    return user.id;
  } catch (error) {
    db.exec('ROLLBACK');
    throw error;
  }
}

export async function openIdentity({ databasePath, origin, secret, owner, github, google, headscaleCallback }) {
  if (httpsUrl(origin).origin !== origin) throw Error('origin 只允许 HTTPS 源');
  const callback = httpsUrl(headscaleCallback).href;
  if (!databasePath || typeof secret !== 'string' || secret.length < 32) throw Error('缺少数据库路径或服务密钥');
  if (!owner?.username?.trim() || !/^[^\s@]+@[^\s@]+$/.test(owner.email) ||
      !/^[a-f0-9]{32}:[a-f0-9]{128}$/.test(owner.passwordHash) ||
      await verifyPassword({ hash: owner.passwordHash, password: '' })) {
    throw Error('必须提供用户名、已验证邮箱和非空密码的散列');
  }

  const issuer = origin + basePath;
  const subjects = new Map();
  const socialProviders = {};
  for (const [provider, settings] of Object.entries({ github, google })) {
    if (!settings) continue;
    const { subject } = settings;
    if (subject != null) {
      if (typeof subject !== 'string' || !subject || subject !== subject.trim() ||
          (provider === 'github' && !/^[1-9][0-9]*$/.test(subject))) {
        throw Error('需提供准确的外部主体标识');
      }
      subjects.set(provider, subject);
    }
    socialProviders[provider] = social(settings);
  }
  const db = new DatabaseSync(databasePath);
  try {
    const config = {
      baseURL: origin, basePath, database: db, secret, trustedOrigins: [origin],
      telemetry: { enabled: false }, logger: { disabled: true },
      advanced: {
        database: { generateId: 'uuid' }, useSecureCookies: true,
        // 单用户按路径统一限流，不读取请求方可伪造的转发地址。
        ipAddress: { ipAddressHeaders: [] },
      },
      rateLimit: {
        enabled: true, storage: 'database',
        customRules: {
          '/sign-in/username': { window: 60, max: 5 },
          '/sign-in/social': { window: 60, max: 12 },
          '/link-social': { window: 60, max: 6 },
        },
      },
      emailAndPassword: {
        enabled: true, disableSignUp: true,
        minPasswordLength: 1, maxPasswordLength: Number.MAX_SAFE_INTEGER,
      },
      account: {
        updateAccountOnSignIn: false,
        accountLinking: {
          enabled: true, disableImplicitLinking: true, allowDifferentEmails: true,
          updateUserInfoOnLink: false, trustedProviders: [],
        },
      },
      databaseHooks: {
        account: {
          create: {
            before(account) {
              // accountId 来自已验证的 GitHub id 或 Google sub，不能用邮箱或首个绑定者代替。
              if (account.providerId !== 'credential' &&
                  (!subjects.has(account.providerId) || subjects.get(account.providerId) !== account.accountId)) {
                return false;
              }
              return discardTokens();
            },
          },
          update: { before: discardTokens },
        },
      },
      socialProviders,
      plugins: [
        desktopSessions(() => ownerId),
        username({ immutableUsername: true }),
        jwt({ jwks: { keyPairConfig: { alg: 'RS256' } }, jwt: { issuer } }),
        oauthProvider({
          loginPage: '/login', consentPage: '/consent',
          scopes, grantTypes: ['authorization_code'], allowDynamicClientRegistration: false,
          storeClientSecret: 'hashed',
          customIdTokenClaims: ({ user, scopes }) => scopes.includes('email')
            ? { email: user.email, email_verified: user.emailVerified } : {},
        }),
      ],
    };
    const migration = await getMigrations(config);
    await migration.runMigrations();
    const auth = betterAuth(config);
    const { internalAdapter, authCookies } = await auth.$context;
    const desktop = desktopRoutes(auth, issuer, subjects, authCookies.sessionToken.name);
    const ownerId = await ensureOwner(db, internalAdapter, owner, callback, subjects);

    async function getOwnerSession(headers) {
      const result = await auth.api.getSession({
        headers, query: { disableCookieCache: true, disableRefresh: true },
      });
      if (!result || result.user.id !== ownerId || result.session.userId !== ownerId) return null;
      return { ownerId, sessionId: result.session.id };
    }

    // 仅供已校验设备凭据的服务端控制器使用，不注册公开路由。
    function getOwnerProfile() {
      const { username } = db.prepare('SELECT username FROM user WHERE id = ?').get(ownerId);
      const ids = db.prepare('SELECT providerId FROM account WHERE userId = ?').all(ownerId).map(r => r.providerId);
      return { ownerId, username, githubLinked: ids.includes('github'), googleLinked: ids.includes('google') };
    }

    async function getProfile(headers) {
      return await getOwnerSession(headers) ? getOwnerProfile() : null;
    }

    async function registerHeadscaleClient(headers) {
      if (!await getOwnerSession(headers)) throw Error('需先登录本人账号');
      if (db.prepare('SELECT 1 FROM oauthClient').get()) throw Error('Headscale 已登记');
      const client = await auth.api.adminCreateOAuthClient({
        headers,
        body: {
          client_name: 'Headscale', redirect_uris: [callback], scope: scopes.join(' '),
          token_endpoint_auth_method: 'client_secret_basic', application_type: 'web',
          grant_types: ['authorization_code'], response_types: ['code'],
          skip_consent: true, require_pkce: true,
        },
      });
      return { clientId: client.client_id, clientSecret: client.client_secret };
    }

    async function handler(request) {
      const url = new URL(request.url);
      const source = request.headers.get('origin');
      const browserPost = request.method === 'POST' && url.pathname !== basePath + '/oauth2/token';
      if (url.origin !== origin || ((source !== null || browserPost) && source !== origin)) {
        return new Response(null, { status: 403 });
      }
      if (request.method === 'GET' && url.pathname === '/login') {
        const oidc = url.searchParams.has('sig');
        if (oidc && !await verifyOAuthQueryParams(url.search.slice(1), secret)) {
          return new Response('登录请求已失效，请重新发起。', { status: 400 });
        }
        return loginPage({ profile: await getProfile(request.headers), subjects, oidc, error: url.searchParams.has('error') });
      }
      if ((request.method === 'GET' && url.pathname === '/desktop/start') ||
          (request.method === 'POST' && url.pathname === '/desktop/authorize')) {
        return desktop.start(request, url);
      }
      if (request.method === 'POST' && url.pathname === '/desktop/exchange') return desktop.exchange(request);

      const path = url.pathname.slice(basePath.length);
      const allowed = request.method === 'GET' ? getRoutes : request.method === 'POST' ? postRoutes : null;
      if (!url.pathname.startsWith(basePath) || !allowed?.has(path)) return new Response(null, { status: 404 });
      if (path === '/link-social' || path === '/sign-in/social') {
        const body = await request.clone().json().catch(() => null);
        if (!subjects.has(body?.provider) ||
            Object.keys(body).some(k => !['provider', 'callbackURL', 'errorCallbackURL', 'disableRedirect', 'oauth_query'].includes(k))) {
          return new Response(null, { status: 400 });
        }
      }
      const response = await auth.handler(request);
      if (path.startsWith('/callback/')) return desktop.finish(url, response);
      if (path === '/sign-in/username' && response.ok) {
        // Cookie 是唯一会话凭据，不把原始会话令牌发给页面脚本。
        const result = await response.json();
        const destination = result.redirect && result.url ? new URL(result.url, origin) : null;
        const next = destination && destination.origin + destination.pathname === callback ? destination.href : undefined;
        return Response.json({ ownerId, url: next }, { headers: response.headers });
      }
      return response;
    }

    const pending = new Set();
    let closing;
    function guard(operation) {
      return async (...args) => {
        if (closing) throw Error('身份服务已关闭');
        const work = operation(...args);
        pending.add(work);
        try { return await work; } finally { pending.delete(work); }
      };
    }
    return Object.freeze({
      ownerId, issuer, handler: guard(handler), getOwnerSession: guard(getOwnerSession), getProfile: guard(getProfile),
      isLinkedSubject(subject) {
        const match = /^(github|google):([^:]{1,255})$/.exec(subject);
        return !!match && subjects.get(match[1]) === match[2] &&
          !!db.prepare('SELECT 1 FROM account WHERE userId=? AND providerId=? AND accountId=?')
            .get(ownerId, match[1], match[2]);
      },
      getOwnerProfile() {
        if (closing) throw Error('身份服务已关闭');
        return getOwnerProfile();
      },
      registerHeadscaleClient: guard(registerHeadscaleClient),
      close() {
        return closing ??= Promise.allSettled(pending).then(() => db.close());
      },
    });
  } catch (error) {
    db.close();
    throw error;
  }
}
