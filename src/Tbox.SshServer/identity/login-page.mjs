import { randomBytes } from 'node:crypto';

const providers = { github: 'GitHub', google: 'Google' };

export function loginPage({ desktop, profile, subjects, error, oidc }) {
  const nonce = randomBytes(18).toString('base64');
  const active = profile && !oidc;
  const title = desktop ? '登录这台电脑' : active ? '我的账号' : '连接我的电脑';
  const detail = desktop ? '请确认你刚刚在这台电脑的 Tbox 中发起了登录。' :
    active ? '只关联你本人的账号。登录方式共用一份设备列表。' : '登录后，在已授权的电脑之间使用 SSH。';
  let content;
  if (desktop) {
    content = `<button class="primary" id="desktop">继续使用 ${providers[desktop]} 登录</button>`;
  } else {
    const socialButtons = [...subjects.keys()].map(id => {
      const name = providers[id];
      if (active && profile[id + 'Linked']) return `<div class="linked">${name}<span>已关联</span></div>`;
      const label = active ? '关联 ' + name : '使用 ' + name + ' 登录';
      return `<button data-provider="${id}">${label}</button>`;
    }).join('');
    content = active ? socialButtons + '<button id="logout">退出登录</button>' : `
      <form id="login" method="post">
        <label>Tbox 账号<input name="username" autocomplete="username" required></label>
        <label>密码<input type="password" name="password" autocomplete="current-password" required></label>
        <button class="primary">使用 Tbox 账号登录</button>
      </form>${socialButtons}`;
  }
  return new Response(`<!doctype html>
<html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>${title} · Tbox SSH</title>
<style nonce="${nonce}">
*{box-sizing:border-box}
body{margin:0;background:linear-gradient(135deg,#f4f6f8,#e6eaf0);min-height:100svh;display:grid;place-items:center;font:14px/1.5 -apple-system,BlinkMacSystemFont,"Segoe UI","PingFang SC","Microsoft YaHei",sans-serif;color:#191e26}
main{width:min(390px,94%);background:#fcfdfe;text-align:center;padding:34px;border:1px solid #e6eaf0;box-shadow:0 14px 44px #18243919;border-radius:16px}
svg{display:block;margin:0 auto 14px;background:#dfe6ef;color:#384456;padding:10px;border-radius:14px}
h1{font-size:19px;margin:0}p{color:#626c78;font-size:13px;margin:5px 0 20px}
button,input,.linked{display:block;width:100%;font:inherit;color:inherit;border:1px solid #17243821;background:white;padding:9px 12px;border-radius:9px}
label{text-align:left;display:block;margin-bottom:11px;font-size:13px}input{margin-top:4px;font-size:16px}
button,.linked{margin:10px 0 0}button{cursor:pointer}button:hover{background:#f0f3f7}
button:focus-visible,input:focus-visible{outline:2px solid #677ca6;outline-offset:2px}
.primary{background:#191e26;color:white}.primary:hover{background:#354254}button:disabled{opacity:.55;cursor:wait}
small{display:block;color:#626c78;margin-top:16px}.linked{display:flex;justify-content:space-between}.linked span{color:#177648}
#message{color:#ae343a;margin:13px 0 0}#message:empty{display:none}
</style></head><body><main>
<svg aria-hidden="true" viewBox="0 0 24 24" width="50" height="50" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"><path d="M5 4H19Q21 4 21 6V18Q21 20 19 20H5Q3 20 3 18V6Q3 4 5 4M7 9L10 12L7 15M13 15H17"/></svg>
<h1>${title}</h1><p>${detail}</p>${content}
<p id="message" role="alert">${error ? '授权未完成。请使用本人已关联的账号。' : ''}</p>
<small>${desktop ? '如果没有发起登录，请关闭此页。' : '仅限本人使用，未开放注册。'}</small></main>
<script nonce="${nonce}">
const el = id => document.getElementById(id);
const query = ${!!oidc} ? { oauth_query: location.search.slice(1) } : {};
const home = location.origin + '/login';
async function post(path, data) {
  const buttons = document.querySelectorAll('button');
  buttons.forEach(b => b.disabled = true);
  el('message').textContent = '';
  try {
    const res = await fetch(path, { method: 'POST', headers: {'content-type':'application/json'}, body: JSON.stringify(data) });
    if (!res.ok) {
      el('message').textContent = res.status === 429 ? '尝试过于频繁，请稍后再试。' : '操作未完成，请检查账号和登录信息。';
      return;
    }
    const result = await res.json();
    location.assign(result.url || home);
  } catch {
    el('message').textContent = '连接失败，请稍后重试。';
  } finally {
    buttons.forEach(b => b.disabled = false);
  }
}
el('login')?.addEventListener('submit', event => {
  event.preventDefault();
  post('/api/auth/sign-in/username', {...Object.fromEntries(new FormData(event.target)), ...query});
});
document.querySelectorAll('[data-provider]').forEach(b => b.onclick = () => post(
  el('logout') ? '/api/auth/link-social' : '/api/auth/sign-in/social',
  {provider:b.dataset.provider, callbackURL:home, errorCallbackURL:home, disableRedirect:true, ...query}
));
el('desktop')?.addEventListener('click', () => post('/desktop/authorize' + location.search, {}));
el('logout')?.addEventListener('click', () => post('/api/auth/sign-out', {}));
</script></body></html>`, { headers: {
    'content-type': 'text/html; charset=utf-8', 'cache-control': 'no-store',
    'referrer-policy': 'no-referrer', 'x-content-type-options': 'nosniff',
    'content-security-policy': `default-src 'none'; style-src 'nonce-${nonce}'; script-src 'nonce-${nonce}'; connect-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'`,
  } });
}
