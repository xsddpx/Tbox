# Tbox SSH 身份与设备服务

使用 Node.js 24.22 以上的 24.x 和内置 SQLite。一个进程只服务一个预置账号。通过 Caddy 提供 HTTPS，Node 只监听本机 IPv4 回环。设备通过本机 Headscale 管理接口领取短时、一次性入网凭据。浏览器 OIDC 授权是可单独启用的入口。

## 本地验证

在仓库根目录执行以下命令，跨语言契约测试使用项目固定的 .NET SDK。测试会创建临时数据库、临时回环监听和随机测试身份。第三方授权采用离线应答，Headscale 管理端采用本机替身，不访问真实账号。

```sh
npm --prefix src/Tbox.SshServer/identity ci --ignore-scripts --no-audit
node --test tests/Tbox.SshServer.Tests/*/*.test.mjs
```

测试包括浏览器回调、签名校验、桌面换票、登录限流、账号绑定和设备登记、撤销与重试。真实提供方、反代证书、实际 Headscale 组网及资源上限仍需在目标环境验收。

## 私有配置

使用无特权的专用服务用户。在源码目录外创建该用户持有的配置文件，如 `/etc/tbox-ssh/config.json`。配置文件必须是权限为 `0600` 的普通文件。以下为结构示意，`.invalid` 域名和尖括号占位项均需替换。

```json
{
  "port": 9371,
  "dataDirectory": "/var/lib/tbox-ssh",
  "origin": "https://login.example.invalid",
  "owner": {
    "username": "<本人用户名>",
    "email": "<已核实的本人邮箱>"
  },
  "headscale": {
    "endpoint": "http://127.0.0.1:8080",
    "apiKey": "<Headscale 管理密钥>",
    "userId": "<Headscale 本人数字用户 ID>",
    "controlUrl": "https://network.example.invalid"
  }
}
```

- `origin` 和 `controlUrl` 仅填 HTTPS 源，不带尾斜线。Headscale 管理接口仅允许 IPv4 回环，不能通过公网代理转发管理路径。
- 使用已有的专属 Headscale 用户，`userId` 为十进制字符串。它与本服务首建时生成的账号 UUID 分开管理。
- 本人邮箱由管理员事先核实。服务将其作为已验证邮箱提供给 OIDC 客户端。公开注册、自动合并账号和公开客户端注册均关闭。
- 数据目录使用绝对路径，权限 `0700`。服务用户须有权创建或使用该目录。数据库、初始化文件及 OIDC 客户端文件均使用 `0600`。

按需在配置顶层加入 `github`、`google`，每项均含 `clientId`、`clientSecret`、`subject` 三个字符串。GitHub 的 `subject` 是本人数字账号 ID，Google 使用已核验的 `sub` 原值。不提供主体标识时关闭对应入口。提供方回调地址分别为 `<origin>/api/auth/callback/github` 和 `<origin>/api/auth/callback/google`。

## 初始化与启动

在 `src/Tbox.SshServer/` 内以服务用户执行。初始化命令只从管道读取非空 UTF-8 密码，保留首尾空格和换行。下面的 Bash 函数在终端隐藏输入，且不会向管道添加换行。请关闭 shell 调试输出。

```bash
set +x
umask 077
config=/etc/tbox-ssh/config.json
read_tbox_password() {
    local password
    IFS= read -rs -p 'Tbox 密码 ' password || return 1
    printf '\n' >&2
    printf '%s' "$password"
}
read_tbox_password | node server.mjs init "$config"
```

首次初始化把随机服务密钥及密码散列写入 `bootstrap.json`，已存在则拒绝覆盖。首次启动在 `identity.sqlite` 保存唯一身份、绑定、OIDC 密钥、会话及限流数据，在 `devices.sqlite` 保存设备和撤销队列。保留配置与这三份文件的一致备份。重启时会核对本人账号、已绑定标识及已登记回调，发现冲突就停止启动。

生产机器安装固定依赖后启动单个进程。使用进程管理器时设置同样的工作目录、服务用户和 `UMask=0077`。小内存环境可先串行处理密码散列，观察实际 RSS 后再设置进程内存上限。

```sh
npm --prefix identity ci --omit=dev --ignore-scripts --no-audit
UV_THREADPOOL_SIZE=1 node server.mjs /etc/tbox-ssh/config.json
```

Caddy 可使用以下独立站点，仅允许受信任的本机进程访问回环端口。保持 Caddy 默认的 Host、X-Forwarded-Host 和 X-Forwarded-Proto 传递，不启用访问日志。服务不记录请求，限制整个请求体为 64 KiB，不另设密码长度或复杂度条件。浏览器和桌面客户端的 POST 均需发送与配置完全一致的 Origin，服务间 OIDC 换票可以省略。

```caddyfile
login.example.invalid {
    reverse_proxy 127.0.0.1:9371
}
```

访问 `<origin>/login`，先用预置用户名和密码登录，再单独点击关联 GitHub 或 Google。已允许但未关联的第三方账号也无法登录。服务不保存第三方访问令牌。用户名登录连续 60 秒窗口内最多尝试 5 次，限流按路径共享。待清理节点在启动时及每分钟重试。SIGINT 或 SIGTERM 会停止接收请求并关闭数据库。

## 授权接口

- 桌面端先在 `127.0.0.1` 监听随机非特权端口，生成 PKCE S256 验证器及至少 16 随机字节的 base64url 状态值。系统浏览器打开 `GET /desktop/start?provider=github&challenge=…&port=…&state=…`，也可选择 `google`。本人在页面点击继续后，服务才发起第三方登录。
- 授权完成仅跳回 `http://127.0.0.1:<port>/tbox-callback?code=…&state=…`。桌面端须核对状态，60 秒内把 `code` 和 `verifier` 作为 JSON 发送至 `POST /desktop/exchange`。授权码最多使用一次，服务重启会使待完成的桌面授权失效。
- 本地密码入口 `POST /api/auth/sign-in/username` 接收 JSON 的 `username` 和 `password`。两种桌面入口都返回 `ownerId` 和安全会话 Cookie。第三方桌面授权在回调时清除刚签发的临时网页会话，浏览器原有登录状态保持不变。通过 `POST /device/profile` 查询本人资料。服务内可调用 `getOwnerSession(headers)` 或 `getProfile(headers)`，未登录时返回 `null`。
- 如需 Headscale 浏览器 OIDC，在服务停止时使用同一 Bash 函数运行 `read_tbox_password | node server.mjs register-headscale "$config"`。本人密码验证成功后，仅将 `issuer`、`clientId` 和一次性生成的 `clientSecret` 写入私有文件 `headscale-oidc.json`。将它们通过受保护的配置交给 Headscale，启用授权码流程、PKCE S256、机密客户端 Basic 认证及 `openid profile email` 范围。唯一回调固定为 `<controlUrl>/oidc/callback`，issuer 为 `<origin>/api/auth`。不要打印客户端文件或将其纳入版本控制。

## 轻量自建部署

### NAV 设备管理

NAV Worker 只对主要站长开放 `/api/admin/subscriptions/tbox`。服务端按提供方和已关联的账号标识再次验证。使用独立的随机 32 字节 base64url 字符串作为 Worker Secret `TBOX_NAV_TOKEN`，在 Tbox 私有配置的 `navTokenHash` 写入该字符串的 SHA-256 小写十六进制摘要。不配置时管理入口和通道上报均关闭。回退前先禁用 Worker 入口，再移除摘要。禁止复用设备、组网管理或登录凭据。

只允许 Worker 调用 `POST /device/nav`。管理端可读设备和最近通道、撤销、暂停和恢复已有授权，无法设置本地登录用户或读写密钥。暂停和撤销通过接收端原有检查生效。1.1.211 起，发起端每 12 秒报告已建立的传输通道，确认断开后记录结束，超过 45 秒无更新则状态未知。历史限 30 天且最多 500 条。旧客户端仍可连接，不会补录历史。升级只新增两张表和索引，原设备与登录记录保留。

[部署样例](deploy/) 适用于单个本人账号和一台 Linux VPS。部署前备份原站点配置，确认新域名解析、端口和机器余量。两个域名分别对应登录和组网，不能都代理到同一个端口。组网域名仅允许转发协议路径，禁止转发管理面、调试和指标。只允许公网访问 HTTPS、证书验证以及自建 STUN 所需的 UDP 3478。

1. 使用经过发行方校验的 Headscale 0.29.9 和 Node.js 24.22.3。按上面的依赖安装命令准备服务，在仓库根目录用下面的命令生成单文件。将 node、headscale 和 server.mjs 放入由 root 管理的 `/opt/tbox-ssh`，服务账号只读。
2. 创建两个不能登录的服务用户 `tbox-headscale` 和 `tbox-ssh`，分别拥有同名的 `/var/lib` 子目录，权限 0700。使用 `/etc/tbox-headscale/config.yaml`，替换样例域名，确认没有公共中继表，再运行 `headscale -c /etc/tbox-headscale/config.yaml configtest`。
3. 使用样例中的 systemd slice 和两个服务，先启动组网服务。通过本机管理套接字建立专用用户和限期管理密钥，写入身份服务的私有配置。在到期前用本机命令生成替换密钥，更新私有配置并重启身份服务，确认设备列表可读后再吊销旧密钥。
4. 初始化并启动登录服务。确认回环登录页可读、未登录读取设备列表返回 401。合并两个独立站点，运行 Caddy 配置校验后平滑重载。验证原站点、两站证书、组网协议升级和中继探测，并确认公网访问组网管理 API 返回 404。
5. 观察 `tbox.slice` 的 MemoryPeak、memory.events 和已有业务的响应情况。样例将两个新增进程合计限制在 192 MiB，另有少量交换空间，不能用一次短测推断长期可用性。回退时恢复原 Caddy 配置，停用新增服务，保留私有配置和一致的数据库备份。

```sh
npx --yes esbuild@0.28.2 src/Tbox.SshServer/server.mjs \
  --bundle --format=esm --platform=node '--external:node:*' --minify --target=node24 \
  --banner:js='import { createRequire } from "node:module"; const require = createRequire(import.meta.url);' \
  --outfile=TEMP/ssh-server/server.mjs
```

登录会话每次只能完成一台设备登记。过期未完成的登记转入回收队列，只有本人、单次票据、创建时间、注册方式及节点编号均匹配，且再次核验未关联设备时，才会删除遗留的组网节点。正常撤销先使设备令牌失效，再重试清理网络节点。清理失败不能视为已删除。
