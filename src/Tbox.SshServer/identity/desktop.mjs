import { createHash, randomBytes, timingSafeEqual } from 'node:crypto';
import { createAuthEndpoint } from 'better-auth/api';
import { setSessionCookie } from 'better-auth/cookies';
import { loginPage } from './login-page.mjs';

const reject = () => new Response(null, { status: 400 });
const sha256 = input => createHash('sha256').update(input).digest('base64url');

// 无公开 URL。一次性授权码验证后由服务端签发全新的桌面会话。
export function desktopSessions(getOwnerId) {
  return {
    id: 'tbox-desktop',
    endpoints: {
      issueDesktopSession: createAuthEndpoint.serverOnly({
        method: 'POST', metadata: { noStore: true },
      }, async ctx => {
        const ownerId = getOwnerId();
        const adapter = ctx.context.internalAdapter;
        const user = await adapter.findUserById(ownerId);
        const session = await adapter.createSession(ownerId);
        if (!session || !user) throw Error('无法创建桌面会话');
        await setSessionCookie(ctx, { user, session }, false);
        return ctx.json({ ownerId });
      }),
    },
  };
}

export function desktopRoutes(auth, issuer, subjects, sessionCookieName) {
  const { origin } = new URL(issuer);
  const pending = new Map();
  const codes = new Map();

  function prune() {
    for (const entries of [pending, codes]) {
      for (const [key, item] of entries) if (item.expires <= Date.now()) entries.delete(key);
    }
  }

  async function start(request, url) {
    const { provider, challenge, state, port } = Object.fromEntries(url.searchParams);
    if (url.searchParams.size !== 4 || !subjects.has(provider) ||
        !/^[\w-]{43}$/.test(challenge) || !/^[\w-]{22,128}$/.test(state) ||
        !/^\d{4,5}$/.test(port) || Number(port) < 1024 || Number(port) > 65535) return reject();
    if (request.method === 'GET') return loginPage({ desktop: provider });

    // 只有同源页面明确点击后才向提供方发起登录。复用 Better Auth 的 state、Cookie 和限流。
    prune();
    const headers = new Headers({ origin, 'content-type': 'application/json' });
    if (request.headers.has('cookie')) headers.set('cookie', request.headers.get('cookie'));
    const response = await auth.handler(new Request(issuer + '/sign-in/social', {
      method: 'POST', headers,
      body: JSON.stringify({
        provider, callbackURL: origin + '/login', errorCallbackURL: origin + '/login', disableRedirect: true,
      }),
    }));
    if (!response.ok) return response;
    const destination = new URL((await response.clone().json()).url);
    const providerState = destination.searchParams.get('state');
    if (!providerState) return reject();
    pending.set(providerState, { provider, challenge, port, state, expires: Date.now() + 300_000 });
    return response;
  }

  async function finish(url, response) {
    prune();
    const state = url.searchParams.get('state');
    const flow = pending.get(state);
    if (!flow) return response;
    pending.delete(state);
    // 必须是这次回调刚获得的登录会话。既有浏览器 Cookie 或失败回调均无效。
    if (url.pathname !== '/api/auth/callback/' + flow.provider || response.status !== 302 ||
        response.headers.get('location') !== origin + '/login') return response;
    const cookies = response.headers.getSetCookie();
    const issued = cookies.find(line => line.startsWith(sessionCookieName + '=') &&
      !line.startsWith(sessionCookieName + '=;'));
    if (!issued) return response;
    // 只消费本次 OAuth 回调签发的临时会话，浏览器原有的登录状态保持不变。
    const session = await auth.api.getSession({
      headers: new Headers({ cookie: issued.split(';', 1)[0] }),
      query: { disableCookieCache: true, disableRefresh: true },
    });
    if (!session?.session?.token) return reject();
    const { internalAdapter } = await auth.$context;
    await internalAdapter.deleteSession(session.session.token);
    const code = randomBytes(32).toString('base64url');
    codes.set(sha256(code), { challenge: flow.challenge, expires: Date.now() + 60_000 });
    const target = new URL('http://127.0.0.1:' + Number(flow.port) + '/tbox-callback');
    target.search = new URLSearchParams({ code, state: flow.state });
    const headers = new Headers(response.headers);
    headers.delete('set-cookie');
    for (const cookie of cookies) {
      if (!cookie.startsWith(sessionCookieName + '=')) headers.append('set-cookie', cookie);
    }
    headers.set('location', target.href);
    headers.set('referrer-policy', 'no-referrer');
    headers.set('cache-control', 'no-store');
    return new Response(null, { status: 302, headers });
  }

  async function exchange(request) {
    prune();
    const { code, verifier } = await request.json().catch(() => null) ?? {};
    if (typeof code !== 'string' || !/^[\w-]{43}$/.test(code) ||
        typeof verifier !== 'string' || !/^[\w.~\-]{43,128}$/.test(verifier)) return reject();
    const key = sha256(code);
    const grant = codes.get(key);
    codes.delete(key);
    if (!grant || grant.expires <= Date.now() ||
        !timingSafeEqual(Buffer.from(sha256(verifier)), Buffer.from(grant.challenge))) return reject();
    return auth.api.issueDesktopSession({ asResponse: true });
  }

  return { start, finish, exchange };
}
